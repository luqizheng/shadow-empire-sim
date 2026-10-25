//! C# BCL 行为的 Rust 对应物(BCL = C# 的"标准库",Rust 侧允许自实现等价物)。
//!
//! 只收**语义对齐**所需的最小面:
//! * [`ordinal_cmp`] —— `StringComparer.Ordinal`(UTF-16 码元序)。
//!   Rust 字符串 `Ord` 是 UTF-8 字节序(= 码点序),与 UTF-16 序在增补平面
//!   字符(U+10000+)上不同;涉及调用方自定义 id / 字段名的排序一律走这里。
//! * [`format_g6`] —— `double.ToString("G6", InvariantCulture)`。
//!   仅用于证据链等**人类可读**输出,不参与任何判定/排序(见 PORTING.md 差异表)。

/// `StringComparer.Ordinal`:按 UTF-16 码元逐位比较。
#[must_use]
pub fn ordinal_cmp(a: &str, b: &str) -> std::cmp::Ordering {
    a.encode_utf16().cmp(b.encode_utf16())
}

/// FNV-1a(32 位)over `(world_seed 小端字节, stream_name UTF-8 字节)`。
///
/// C# 侧在 SimRNG / FactId / MessageId 三处各有一份私有实现;Rust 侧收敛到
/// 这里 —— 算法逐位一致(黄金向量锁死)。`None` 流名 ≡ C# null(跳过该段)。
#[must_use]
pub fn fnv1a16(world_seed: i32, stream_name: Option<&str>) -> u32 {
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
    h
}

/// 近似 `double.ToString("G6")`:6 位有效数字;指数域 `[-5, 6)` 用定点,
/// 否则用科学计数(`E±nn`,指数至少 2 位)。与 .NET 的差别仅可能出现在
/// 极端边界的舍入表示上 —— 证据文本是给人看的,不进任何机制分支。
#[must_use]
pub fn format_g6(v: f64) -> String {
    if v == 0.0 {
        return "0".to_string();
    }
    // 6 位有效数字:"{:.5e}" 给出形如 "d.ddddde±x"
    let sci = format!("{:.5e}", v);
    let (mant, exp_str) = sci.split_once('e').expect("e-notation 必含 e");
    let exp: i32 = exp_str.parse().expect("e-notation 指数可解析");
    let mant = strip_trailing_zeros(mant);

    if (-5..6).contains(&exp) {
        // 定点:小数点右移 exp 位。
        // "{:.5e}" 的尾数恒为 D.DDDD 形态 → 小数点固定在第 1 位数字后,
        // 符号单独处理(否则负号会污染位置计算)。
        let neg = mant.starts_with('-');
        let digits: String = mant.chars().filter(|c| c.is_ascii_digit()).collect();
        let int_len = 1i32 + exp;
        let mut out = String::new();
        if neg {
            out.push('-');
        }
        if int_len <= 0 {
            out.push_str("0.");
            for _ in 0..-int_len {
                out.push('0');
            }
            out.push_str(digits.trim_end_matches('0'));
            if out.ends_with('.') {
                out.pop();
            }
        } else {
            let int_len = int_len as usize;
            if digits.len() <= int_len {
                out.push_str(&digits);
                let zeros = int_len - digits.len();
                for _ in 0..zeros {
                    out.push('0');
                }
            } else {
                out.push_str(&digits[..int_len]);
                let frac = digits[int_len..].trim_end_matches('0');
                if !frac.is_empty() {
                    out.push('.');
                    out.push_str(frac);
                }
            }
        }
        out
    } else {
        // 科学计数:C# 风格 "1.23457E+08"
        let sign = if exp < 0 { '-' } else { '+' };
        format!("{mant}E{sign}{:02}", exp.abs())
    }
}

fn strip_trailing_zeros(mant: &str) -> String {
    if !mant.contains('.') {
        return mant.to_string();
    }
    let trimmed = mant.trim_end_matches('0').trim_end_matches('.');
    trimmed.to_string()
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn ordinal_matches_utf16_order() {
        // ASCII 与 Rust 默认序一致
        assert_eq!(ordinal_cmp("a", "b"), std::cmp::Ordering::Less);
        assert_eq!(ordinal_cmp("Alpha", "alpha"), std::cmp::Ordering::Less);
        // 增补平面字符:UTF-16 序里代理区(0xD800+)排在 U+E000..U+FFFF 之前
        assert_eq!(
            ordinal_cmp("\u{10000}", "\u{FFFD}"),
            std::cmp::Ordering::Less
        );
    }

    #[test]
    fn g6_fixed_and_scientific() {
        assert_eq!(format_g6(0.0), "0");
        assert_eq!(format_g6(1.0), "1");
        assert_eq!(format_g6(2.5), "2.5");
        assert_eq!(format_g6(1234567.0), "1.23457E+06");
        // C# G 规则:exp ∈ [-5, 6) 用定点 → 1.23e-5 走定点;exp < -5 才科学计数
        assert_eq!(format_g6(0.0000123456789), "0.0000123457");
        assert_eq!(format_g6(0.000000123456789), "1.23457E-07");
        assert_eq!(format_g6(-42.0), "-42");
    }
}
