# PERF-ROUTING-03-R1 —— 消息路由索引优化性能对照报告

- 分支:`perf/routing-index-r1`(基于 main @ ec0afe6)
- 基准件:`rust/sim/examples/routing_bench.rs`(零依赖,`cargo run --release -p shadow-empire-sim --example routing_bench`)
- 原始输出:[results/full-run.txt](results/full-run.txt) · [results/env.txt](results/env.txt)
- 日期:2026-12-09

## 0. 变更摘要

| 项 | 旧实现 | 新实现 |
|---|---|---|
| 主索引 | `BTreeMap<u64, Vec<Envelope>>`,键 = recipient(32)\|arrivesAt(16)\|msgId 低 16 位 | `BTreeMap<(i32, i32, MessageId), Rc<MessageEnvelope>>` |
| Pull | 全索引逐条扫描 O(N),按位段提取过滤 | 有界区间查询 `range((r, MIN, 0) ..= (r, at, MAX))`,O(log N + 命中数) |
| 副本键 | `msgId(48) \| recipient(16)` 位打包 | `(MessageId, i32)` 元组 |
| append 去重 | contains_key + insert(两次哈希) | entry API(一次哈希) |

**顺带修复的两个正确性缺陷**(详见 PR 描述):
- 旧副本键把 recipient 截到 u16 → `-1`↔`65535`、`1`↔`65537` 碰撞,越界收件人误判重复/台账串号;
- 旧主键把 arrivesAt 截到 u16 → ≥65536 回绕(65536→0),Pull 的到期过滤跨 65536 tick 失效;同桶排序退化为插入序,违反文档不变量 6(messageId asc)。

## 1. 环境

- CPU: AMD Ryzen 9 9950X(16 核);内存 31.1 GB;Windows 11 专业版 (10.0.26300) x64
- rustc 1.100.0 (0ef1bc386 2026-11-09),`--release`(opt-level=3)
- 无 pin/降频控制,单轮数值受系统噪声影响(见 §5 方差注记)

## 2. 测量口径

1. **同进程交错**:旧位打包实现的忠实拷贝(`LegacyPackedQueue`)与新实现编进同一二进制,同场景同输入(确定性 LCG,seed 0xBACC5EED)交错测量 —— 消除跨构建漂移。
2. **指标**:
   - *append*:冷建整个队列 → ns/副本;
   - *pull*:交付轮(每个收件人 1 次 Pull)→ ns/次;
3. **REPS=5,预热 1 轮**,表中取中位数(括注最小值见原始输出)。
4. **命中校验**:每场景记录新旧实现的命中副本总数,不一致即中止(本轮全部一致);表中"命中/次"列用于核对场景形状。
5. 取消集合为空(新旧过滤路径代码相同,仅扫描结构不同,不影响对照)。

## 3. 结果总表(中位数,ns)

| 场景 | 副本数 | pull/轮 | 命中/次 | append 新 | append 旧 | append | pull 新 | pull 旧 | pull 加速 |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| S1a 主体 N=100 | 300 | 100 | 3 | 351 | 246 | 0.70x | 58 | 121 | **2.1x** |
| S1b 主体 N=500 | 1 500 | 500 | 3 | 340 | 238 | 0.70x | 73 | 448 | **6.2x** |
| S1c 主体 N=2000 | 6 000 | 2 000 | 3 | 373 | 246 | 0.66x | 90 | 1 772 | **19.6x** |
| S2a 总量 C=1万 | 10 000 | 200 | 50 | 402 | 245 | 0.61x | 398 | 430 | 1.1x |
| S2b 总量 C=5万 | 50 000 | 200 | 250 | 475 | 240 | 0.51x | 1 514 | 1 212 | 0.8x |
| S2c 总量 C=20万 | 200 000 | 200 | 1 000 | 730 | 366 | 0.50x | 24 336 | 12 614 | 0.5x |
| S3a 稀疏(6000 收件域) | 60 000 | 6 000 | 10 | 588 | 294 | 0.50x | 561 | 6 496 | **11.6x** |
| S3b 稠密(200 收件域) | 60 000 | 200 | 300 | 564 | 252 | 0.45x | 2 536 | 1 642 | 0.6x |
| S3c 单点热(1 收件域) | 60 000 | 1 | 60 000 | 565 | 250 | 0.44x | 243 000 | 143 200 | 0.6x |
| S4 无匹配收件人 | 60 000 | 300 | 0 | 611 | 267 | 0.44x | 30 | 168 | **5.6x** |
| S5 90% 远期消息 | 60 000 | 200 | 30 | 516 | 237 | 0.46x | 349 | 578 | **1.7x** |
| S6a fanout=1 | 60 000 | 60 000 | 1 | 506 | 331 | 0.66x | 163 | 70 766 | **434x** |
| S6b fanout=5 | 60 000 | 12 000 | 5 | 571 | 316 | 0.55x | 292 | 14 477 | **49.5x** |
| S6c fanout=20 | 60 000 | 3 000 | 20 | 536 | 267 | 0.50x | 307 | 3 087 | **10.1x** |

## 4. 分场景解读

### 4.1 Pull 收益(任务主目标:消除全索引扫描)

- **收益随主体数增长**(S1:2.1x → 19.6x):旧 Pull 固定扫全队列,新实现 O(log N + 命中)。
- **fanout 越低收益越大**(S6:434x / 49.5x / 10.1x):副本分散在更多收件人时,旧实现的全扫描浪费与收件人数成正比。
- **稀疏收件域**(S3a:11.6x)与**无匹配 Pull**(S4:5.6x,30ns vs 168ns)—— 无匹配是旧实现的最差路径(全扫空手而归),新实现只做一次区间定位。
- **大量远期消息**(S5:1.7x):同收件人的远期记录落在区间外,直接被键序排除。

### 4.2 代价一:append 1.5~2.3x 回退(0.44x~0.70x)

来源:① 元组键 20 字节 vs 打包 u64 8 字节(BTree 节点与哈希键的内存流量);② 每副本一次树插入(旧实现同键副本走 `Vec::push`)。
量化影响(以 S1c 形状折算一轮):append 6 000 副本 新 2.24ms vs 旧 1.48ms(+0.76ms);全量交付 2 000 次 Pull 新 0.18ms vs 旧 3.54ms(−3.36ms)→ **单 tick 净收益仍 ≈ 2.1x**。交付频次越高于发送频次,净收益越大。

### 4.3 代价二:极端稠密桶 Pull 0.5x~0.8x

S2b/S2c/S3b/S3c 的输入把同一 (recipient, arrivesAt) 挤进大量副本、且 id 低 16 位恒定 → 旧实现恰好退化成"一键一连续 Vec"(碰撞桶),享受顺序内存扫描;新实现每副本一个树节点。注意:**这个"优势"正是被本任务判定为缺陷的低 16 位碰撞桶** —— 桶内顺序是插入序而非 messageId 序(违反不变量 6);真实负载中 arrives_at 分散于不同 tick,同键巨型桶并不成立。若未来出现真实稠密热点,可再评估二级结构,本报告不据此改方案。

## 5. 方差注记

稠密场景两轮运行间波动可达 ±15%(S3b pull 新 2 536 vs 2 757 ns),稀疏/无匹配场景 <5%。结论只引用方向性倍率区间,不引用单值精确数。

## 6. 正确性证据(与性能同 PR 交付)

| 项 | Rust | C# 镜像 |
|---|---|---|
| 存量测试 | 76 unit + 6 integration + 1 doc 全绿 | 158 全绿 |
| 新增边界/差分测试 | `tests/routing_index.rs` 15 项 | `TestRoutingIndex.cs` 15 项 |
| clippy | `--all-targets` 0 警告 | 编译 0 警告(TreatWarningsAsErrors) |

差分测试构成:
1. **随机差分 vs 朴素参考**(2 000 步 × 追加/记账/取消/混抽 Pull):结果集合与顺序全等,域覆盖负 recipient、>u16 recipient、>u16 arrivesAt、低 16 位碰撞 id;
2. **旧实现在合法域内的集合回归**:800 条随机副本 × 全域 Pull,新旧集合逐项相等(无行为回归);
3. **缺陷钉死用例**:旧实现在 recipient 碰撞对(1, 65537)、arrivesAt 回绕(65 536→0)、同桶插入序三处的错误行为被断言固定,防回归。

## 7. C# 镜像

同方案同步落 `verify/ShadowEmpire.Sim`(主从纪律):`SortedSet<(int, int, MessageId)>.GetViewBetween` + `Dictionary` 取回,台账 `HashSet<(MessageId, int)>`;`MessageId` 补 `IComparable<MessageId>`(Rust 侧已派生 `Ord`)。两侧 Pull 排序均为 `(recipientId asc, arrivesAt asc, messageId asc)`,15 项镜像测试逐项对应。性能口径以 Rust 主实现为准,C# 未单独基准。

## 8. 复现

```bash
cd rust
cargo run --release -p shadow-empire-sim --example routing_bench   # 表 3
cargo test -p shadow-empire-sim                                     # §6
cd .. && dotnet test verify/ShadowEmpire.Sim.sln                    # §6/§7
```
