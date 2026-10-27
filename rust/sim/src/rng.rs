//! `SimRNG` 的逐位一致移植(sfc32 + FNV-1a 派生)。
//!
//! 源文件:`ShadowEmpire.Sim/Core/SimRNG.cs`(ADR-0001 D1/D2/D7)。
//!
//! **逐位一致是本模块的第一优先级**,高于 Rust 惯用法:
//! * C# `unchecked` 溢出 → 全部显式 `wrapping_*`,debug/release 均与 C# 一致,
//!   不依赖 overflow-checks 开关;
//! * C# `uint >>` 是逻辑移位 → `u32 >>` 天然一致;
//! * `(_c << 21) | (_c >> 11)` → [`u32::rotate_left`] 恒等;
//! * `BitConverter.GetBytes(int)` 按 little-endian 展开 → 显式 [`i32::to_le_bytes`];
//! * 已知的模偏置与 `NextInt` 越界回绕**按原样保留**(port bugs as bugs):
//!   单独修任何一侧都会与 C# 回放序列断裂,要修必须两侧同步改并重新生成 golden。

/// 自包含私有 PRNG(ADR-0001 D1:sfc32)。
///
/// 本类型是引擎内**唯一**随机入口(硬约束 2 的 Rust 侧对应物)。
/// 流按 `(world_seed, stream_name)` 派生:同输入恒同序列,跨语言逐位一致
/// (黄金向量见 `tests/parity.rs`)。
pub struct SimRng {
    a: u32,
    b: u32,
    c: u32,
    d: u32,
}

impl SimRng {
    /// 构造一条分域流。
    ///
    /// C# 侧 `streamName` 可为 `null`(跳过名字哈希段);Rust 用 [`Option`]
    /// 显式表达 —— `None` 是 "C# null" 的忠实翻译(`Some("")` 与 `None`
    /// 哈希结果相同,但语义有别)。
    #[must_use]
    pub fn new(world_seed: i32, stream_name: Option<&str>) -> Self {
        let [a, b, c, d] = derive_seed(world_seed, stream_name);
        SimRng { a, b, c, d }
    }

    /// 从已派生的 4-uint 状态直接构造 —— `SimRngWarmer` 预热缓存的消费接口
    /// (PORTING.md 差异表 #4):装配期 warm 出的状态在 tick 内零成本还原,
    /// 等价于 C# 的"构造即 warm、首次访问命中"。
    #[must_use]
    pub fn from_state(state: [u32; 4]) -> Self {
        SimRng {
            a: state[0],
            b: state[1],
            c: state[2],
            d: state[3],
        }
    }

    /// sfc32 步进(与 C# `NextRaw` 逐行对应)。
    fn next_raw(&mut self) -> u32 {
        let t = self.a.wrapping_add(self.b);
        self.a = self.b ^ (self.b >> 9);
        self.b = self.c.wrapping_add(self.c << 3);
        self.c = self.c.rotate_left(21);
        self.d = self.d.wrapping_add(1);
        let t = t.wrapping_add(self.d);
        self.c = self.c.wrapping_add(t);
        t
    }

    /// 映射到 `[min, max)` 的 f32。
    ///
    /// 与 C# 一致:先在 f32 里算 `max - min`,再提升到 f64 做插值,
    /// 最后一步才转回 f32 —— 两段舍入都不可省,否则位型漂移。
    #[must_use]
    pub fn next_float(&mut self, min: f32, max: f32) -> f32 {
        let u = f64::from(self.next_raw()) / 4_294_967_296.0; // 2^32
        (u * f64::from(max - min) + f64::from(min)) as f32
    }

    /// 半开区间 `[min, max)` 的整数。**保真保留**:C# 用取模(有模偏置),
    /// `max - min` 沿用 unchecked 回绕,越界加法同样回绕。
    #[must_use]
    pub fn next_int(&mut self, min: i32, max: i32) -> i32 {
        let range = max.wrapping_sub(min) as u32;
        let picked = (self.next_raw() % range) as i32;
        picked.wrapping_add(min)
    }

    /// 按权重随机选取。**与 C# 的显式差异**(rust/PORTING.md 差异表 #1):
    /// C# 收 `Dictionary<T,float>` 并按其枚举序累加 —— 依赖实现细节枚举序,
    /// 与硬约束 6 冲突(引擎内当前零调用,属潜伏债务)。Rust 改收**调用方
    /// 排好序的切片**,顺序责任显式化;空输入返回 `None`(C# 返回
    /// `default(T)`,硬约束 5 意义上的静默降级,借移植消除)。
    ///
    /// 权重求和在 f32、累计与比较在 f64,均与 C# 逐位一致。
    #[must_use]
    pub fn weighted_random<K: Copy>(&mut self, items: &[(K, f32)]) -> Option<K> {
        if items.is_empty() {
            return None;
        }
        let mut total = 0f32;
        for (_, w) in items {
            total += w;
        }
        let pick = f64::from(self.next_raw()) / 4_294_967_296.0 * f64::from(total);
        let mut acc = 0f64;
        for (k, w) in items {
            acc += f64::from(*w);
            if pick < acc {
                return Some(*k);
            }
        }
        items.last().map(|(k, _)| *k)
    }
}

/// 种子派生:FNV-1a(32 位)吃 `(world_seed 小端字节, stream_name UTF-8 字节)`,
/// 再用 splitmix32 链拉成 sfc32 的 4-uint 状态。
///
/// pub 供 `warmer` 预热缓存复用;逐位对拍值由 golden 文件锁死。
#[must_use]
pub fn derive_seed(world_seed: i32, stream_name: Option<&str>) -> [u32; 4] {
    const FNV_OFFSET: u32 = 2_166_136_261;
    const FNV_PRIME: u32 = 16_777_619;

    let mut h = FNV_OFFSET;
    for byte in world_seed.to_le_bytes() {
        h ^= u32::from(byte);
        h = h.wrapping_mul(FNV_PRIME);
    }
    if let Some(name) = stream_name {
        for byte in name.as_bytes() {
            h ^= u32::from(*byte);
            h = h.wrapping_mul(FNV_PRIME);
        }
    }

    // 4-uint 状态(sfc32)。32 位哈希经 splitmix32 链拉伸。
    let mut state = [h, 0, 0, 0];
    state[1] = splitmix32(&mut state[0]);
    state[2] = splitmix32(&mut state[1]);
    state[3] = splitmix32(&mut state[2]);
    state
}

/// splitmix32。C# 版通过 `ref x` 连带推进输入,Rust 用 `&mut` 同构。
fn splitmix32(x: &mut u32) -> u32 {
    *x = x.wrapping_add(0x9E37_79B9);
    let mut z = *x;
    z = (z ^ (z >> 16)).wrapping_mul(0x85EB_CA6B);
    z = (z ^ (z >> 13)).wrapping_mul(0xC2B2_AE35);
    z ^ (z >> 16)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn same_seed_same_stream_same_sequence() {
        let mut r1 = SimRng::new(42, Some("tiebreak.7"));
        let mut r2 = SimRng::new(42, Some("tiebreak.7"));
        for _ in 0..1000 {
            assert_eq!(r1.next_raw(), r2.next_raw());
        }
    }

    #[test]
    fn different_stream_or_seed_diverge() {
        let mut base = SimRng::new(42, Some("tiebreak.7"));
        let mut other_stream = SimRng::new(42, Some("tiebreak.8"));
        let mut other_seed = SimRng::new(43, Some("tiebreak.7"));
        assert_ne!(base.next_raw(), other_stream.next_raw());
        assert_ne!(base.next_raw(), other_seed.next_raw());
    }

    #[test]
    fn none_and_empty_stream_name_hash_alike() {
        // C# null = 跳过名字哈希段;空串 = 0 字节 —— 哈希等价。
        // 语义上 None 才是 "C# null" 的忠实翻译(见 PORTING.md 映射表)。
        let mut a = SimRng::new(1, None);
        let mut b = SimRng::new(1, Some(""));
        assert_eq!(a.next_raw(), b.next_raw());
    }

    #[test]
    fn next_int_stays_in_range() {
        let mut rng = SimRng::new(7, Some("test.range"));
        for _ in 0..10_000 {
            let v = rng.next_int(3, 7);
            assert!((3..7).contains(&v));
        }
    }

    #[test]
    fn next_int_extreme_range_wraps_like_csharp_unchecked() {
        // C#: unchecked 下 max-min 回绕,取模、强转、加法均 unchecked ——
        // 不崩、确定性。此测试锁住"不 panic + 两侧一致"。
        let mut a = SimRng::new(9, Some("wrap"));
        let mut b = SimRng::new(9, Some("wrap"));
        for _ in 0..1000 {
            assert_eq!(
                a.next_int(i32::MIN, i32::MAX),
                b.next_int(i32::MIN, i32::MAX)
            );
        }
    }

    #[test]
    fn weighted_random_respects_zero_weight() {
        let mut rng = SimRng::new(5, Some("w"));
        // pick ∈ [0,1) 恒 < 1.0 = "a" 的累计权重 → 恒选 "a"。
        for _ in 0..100 {
            assert_eq!(
                rng.weighted_random(&[("a", 1.0f32), ("b", 0.0f32)]),
                Some("a")
            );
        }
    }

    #[test]
    fn weighted_random_empty_input_is_none() {
        // C# 对空表返回 default(T) —— 静默降级;Rust 显式 None(差异表 #1)。
        let mut rng = SimRng::new(5, Some("w"));
        let empty: [(&str, f32); 0] = [];
        assert_eq!(rng.weighted_random(&empty), None);
    }

    #[test]
    fn weighted_random_all_zero_weights_falls_back_to_last() {
        // 与 C# 一致的 wart:全零权重时 pick < acc 永不成立,回落到末项。
        // (保真保留;修它必须两侧同步 + 重新生成 golden)
        let mut rng = SimRng::new(5, Some("w"));
        assert_eq!(
            rng.weighted_random(&[("a", 0.0f32), ("b", 0.0f32)]),
            Some("b")
        );
    }

    #[test]
    fn known_answer_locked_from_csharp_golden() {
        // 已知答案取自 verify/ParityDump 生成向量的第一条(42 / "tiebreak.7"),
        // 在 golden 文件之外额外锁一道,防止无意改动派生或步进。
        let mut rng = SimRng::new(42, Some("tiebreak.7"));
        assert_eq!(rng.next_raw(), 0x64A6_5C8A, "NextRaw 首值与 C# 不一致");
        assert_eq!(rng.next_float(-1.0, 1.0).to_bits(), 0xBE0B_E311);
        assert_eq!(rng.next_int(0, 1000), 458);
        assert_eq!(rng.next_int(i32::MIN, i32::MAX), -2_133_925_617);
    }
}

/// C# ↔ Rust 逐位对拍(黄金向量),放本 crate 内部的原因:
/// `NextRaw` 在 C# 侧就是 private,对拍工具(verify/ParityDump)在 C# 侧靠
/// 反射读取;Rust 侧的等价物是 `#[cfg(test)]` 单元测试直接访问私有方法 ——
/// 不为测试扩大公共 API 面。
///
/// 真值源是 C# 引擎:`verify/ParityDump` 用引擎自身的 SimRNG / SimRngWarmer
/// 采样生成 `tests/golden/rng_vectors.txt`,本测试逐位复算并断言一致。
/// 纪律:golden 文件缺失 = 直接失败(不静默跳过 —— 硬约束 5)。
/// 该文件是引擎机制自身的位型,不是游戏数据 —— 「删掉调用方数据目录
/// 仍须全绿」的判据依然成立(见 rust/PORTING.md)。
///
/// 重新生成(在仓库根目录):`dotnet run --project verify/ParityDump`
#[cfg(test)]
mod golden_parity {
    use super::*;
    use std::fs;
    use std::path::Path;

    const GOLDEN: &str = concat!(env!("CARGO_MANIFEST_DIR"), "/tests/golden/rng_vectors.txt");

    /// 流名 token:C# null → `None`;C# 空串 → `Some("")`;其余为十六进制 UTF-8。
    fn decode_token(token: &str) -> Option<String> {
        match token {
            "-" => None,
            "+" => Some(String::new()),
            hex => Some(decode_hex(hex)),
        }
    }

    fn decode_hex(hex: &str) -> String {
        let bytes: Vec<u8> = (0..hex.len())
            .step_by(2)
            .map(|i| u8::from_str_radix(&hex[i..i + 2], 16).expect("golden 文件含非十六进制字符"))
            .collect();
        String::from_utf8(bytes).expect("golden 文件流名不是合法 UTF-8")
    }

    #[test]
    fn rng_vectors_match_csharp_bit_for_bit() {
        let text = fs::read_to_string(Path::new(GOLDEN))
            .expect("golden 文件缺失:先在仓库根目录执行 dotnet run --project verify/ParityDump");

        let mut lines = text
            .lines()
            .filter(|l| !l.starts_with('#') && !l.is_empty());

        while let Some(line) = lines.next() {
            let f: Vec<&str> = line.split_whitespace().collect();
            match f[0] {
                // q <seed> <name> <count> + count 条 r 行
                "q" => {
                    let seed: i32 = f[1].parse().unwrap();
                    let name = decode_token(f[2]);
                    let count: usize = f[3].parse().unwrap();
                    let mut rng = SimRng::new(seed, name.as_deref());
                    for _ in 0..count {
                        let r: Vec<&str> = lines
                            .next()
                            .unwrap_or_else(|| panic!("q(seed={seed}) 的 r 行缺失"))
                            .split_whitespace()
                            .collect();
                        assert_eq!(r[0], "r", "q 段内出现非 r 行");
                        assert_eq!(
                            rng.next_raw(),
                            u32::from_str_radix(r[1], 16).unwrap(),
                            "NextRaw 位型不一致(seed={seed})"
                        );
                        assert_eq!(
                            rng.next_float(-1.0, 1.0).to_bits(),
                            u32::from_str_radix(r[2], 16).unwrap(),
                            "NextFloat(-1,1) 位型不一致(seed={seed})"
                        );
                        assert_eq!(
                            rng.next_int(0, 1000),
                            r[3].parse::<i32>().unwrap(),
                            "NextInt(0,1000) 不一致(seed={seed})"
                        );
                        assert_eq!(
                            rng.next_int(i32::MIN, i32::MAX),
                            r[4].parse::<i32>().unwrap(),
                            "NextInt(MIN,MAX) 不一致(seed={seed})"
                        );
                    }
                }
                // p <seed> <name> <字母串>:weighted_random([a:1, b:3, c:0.5]) 逐次选取
                "p" => {
                    let seed: i32 = f[1].parse().unwrap();
                    let name = decode_token(f[2]);
                    let expected = f[3];
                    let items = [("a", 1.0f32), ("b", 3.0f32), ("c", 0.5f32)];
                    let mut rng = SimRng::new(seed, name.as_deref());
                    let mut picks = String::new();
                    for _ in 0..expected.len() {
                        picks.push_str(rng.weighted_random(&items).unwrap());
                    }
                    assert_eq!(picks, expected, "weighted_random 序列不一致(seed={seed})");
                }
                // w <agentId> <name> <key hex16>:warmer 去重键(C# MakeKey 反射读取)
                "w" => {
                    let agent_id: i32 = f[1].parse().unwrap();
                    // C# null 流名与空串在 make_key 哈希上等价(零字节)。
                    let name = decode_token(f[2]).unwrap_or_default();
                    assert_eq!(
                        crate::warmer::make_key(agent_id, &name),
                        u64::from_str_radix(f[3], 16).unwrap(),
                        "warmer 去重键不一致(agent={agent_id})"
                    );
                }
                other => panic!("未知 golden 行类型:{other}"),
            }
        }
    }
}
