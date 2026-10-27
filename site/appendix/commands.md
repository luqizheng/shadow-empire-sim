---
title: 常见命令
---

# 常见命令

## 构建与测试

```powershell
# 在仓库根目录执行
dotnet build verify/ShadowEmpire.Sim.sln
dotnet test  verify/ShadowEmpire.Sim.sln
```

`dotnet test` 会自动先构建，改完代码不必手动 `build`。期望输出 `Failed: 0`。

::: warning 用例总数随迭代变化
请以**实际运行输出**为准——`docs/engine/` 里的计数可能滞后（当前 110 个 `[Fact]`，0 个 `[Theory]`）。
:::

### 按主题筛

```powershell
dotnet test ShadowEmpire.Sim.Tests --filter "FullyQualifiedName~ImpactResolverSeamTests"
dotnet test ShadowEmpire.Sim.Tests --filter "FullyQualifiedName~PerceptionDecisionBridgeTests"
dotnet test ShadowEmpire.Sim.Tests --filter "FullyQualifiedName~SameTickOrderingTests"
```

::: danger 不要用 `--filter "DisplayName~中文"`
本项目**没有任何** `[Fact(DisplayName=…)]`，xUnit 回落到 `命名空间.类.方法`。

中文关键字过滤会**静默匹配 0 个用例**然后「通过」——你以为测过了，其实什么都没跑。
:::

### 还原失败

```powershell
dotnet test verify/ShadowEmpire.Sim.sln -p:NuGetAudit=false
```

## 跑 Demo

```powershell
dotnet run --project verify/ShadowEmpire.Demo.CoalHill              # 完整模式（每天一段）
dotnet run --project verify/ShadowEmpire.Demo.CoalHill -- --brief   # 精简模式（每天一行）
dotnet run --project verify/ShadowEmpire.Demo.CoalHill -- 1644      # 指定种子
dotnet run --project verify/ShadowEmpire.Demo.CoalHill -- -b 1644   # 标志与种子可混传
```

CLI 规则（`Program.cs:31-36`）：任意**裸整数** → `seed`；`--brief` 或 `-b` → 精简模式；未知标志被忽略。默认 `seed = 1644`。

最大天数 `MaxDays = 90`；连续 `QuietDays = 8` 日无事件落地即收卷；终局事件落地即结束。

## 本教学文档站点

```powershell
cd site
npm install                 # 已装过可跳过
npm run dev                 # 本地预览（默认 http://localhost:5173）
npm run build               # 构建到 .vitepress/dist
npm run preview             # 预览构建产物
npm run clean               # 清 dist 与 cache
```

::: tip 换端口
```powershell
npm run dev -- --port 5174
```
:::

## 边界自检

```powershell
$e = "ShadowEmpire.Sim"
# -H 强制输出路径前缀（单文件时 ripgrep 默认省略）
# 第二段 rg 剔除纯注释行 —— 必须剔除，否则大量误报
function Ck($pattern, $path = $e) {
  @(rg -nH --no-heading $pattern $path | rg -v '^\S+:\d+:\s*(///|//|\*)')
}

Ck '^\s*using\s+[A-Za-z0-9_.]+\.' | rg -v 'using System'   # 外部命名空间  → 应 0
Ck 'new Random\('                                            # 唯一随机源   → 应 0
Ck 'DateTime\.(Now|UtcNow)|Environment\.TickCount'           # 真实时钟     → 应 0
Ck 'Update|Delete|Clear|Remove' "$e/WorldHistory.cs"          # append-only  → 应 0
Ck 'new ImpactResolver\(' "$e/Core/WorldTick.cs"               # 接缝不 new   → 应 0
```

### 为什么必须剔除注释行

| 模式 | 直接 rg | 剔除注释后 |
| --- | --- | --- |
| `new Random\(` | 1 处（`SimRNG.cs` 注释里写「禁止 `new Random(`」） | **0** |
| `Update\|Delete\|Clear\|Remove` in `WorldHistory.cs` | 2 处（都是「不得出现…」的注释） | **0** |
| `data/(seed\|tuning)` | 7 处 | **1** |

那 1 处真实命中是 `MessageDelivery.cs:227` 的异常文案：

```text
"投递参数表缺渠道 … 请检查 data/tuning 的 delivery 段"
```

它是给运维看的报错信息，**不用于读写文件**，与硬约束 5「不静默降级」一致。若将来收紧判据，优先改这一处。

## 复现性检查

改动之后按这个跑一遍：

```text
□ 同 seed 跑两次 → 控制台输出逐字符相同？
□ 换个 seed 跑 → 输出必须不同（否则随机根本没生效）
□ ★ 进程重启后再跑一次同 seed → 仍然相同？
□ 新增/删除一个 listener → 其余消息处理序不变？
□ 新增一条同 tick 计划 → 其余计划相对序不变？
□ 关掉决策缓存 → 输出仍然相同？
□ dotnet test → Failed: 0
```

::: danger 第三条最容易漏
`.NET Core` 里 `string.GetHashCode()` **每进程随机化**。只在同一进程内对比相同，是发现不了这类问题的。
:::

## 常见构建失败

| 症状 | 原因 | 处理 |
| --- | --- | --- |
| `CS0414` 字段已赋值但从未使用 | 加了接缝参数但暂不消费 | 显式消费，或改 `_` 前缀 |
| `CS0168` 参数已声明但从未使用 | 同上 | 同上 |
| `CS0101` 类型名冲突 | 新类型名与引擎已有类型重名（`WorldContext` / `ITargetLookup` 都踩过） | 换名 |
| `CS1591` 缺少 XML 注释 | `NoWarn` 里已抑制，正常不会出 | — |
| 任何警告直接失败 | `TreatWarningsAsErrors=true` | 按警告逐个修，不要绕过 |
| 用了 `record struct` / file-scoped namespace / `required` / `[]` 集合表达式 | `LangVersion=9` | 换 C# 9 写法 |
| 用了 `string?` / `!` | `Nullable=disable` | 去掉 |
| NuGet 审核错误 | 环境策略 | 加 `-p:NuGetAudit=false` |

## 编译上限速查

| 项 | 值 | 后果 |
| --- | --- | --- |
| `TargetFramework` | `net8.0` | — |
| `LangVersion` | **9** | 禁 C# 10+ 语法 |
| `Nullable` | **disable** | 禁可空标注与抑制符 |
| `TreatWarningsAsErrors` | **true** | 任何警告都让构建失败 |
| `NoWarn` | `CS1591` | 仅抑制「缺少 XML 注释」 |
| 外部依赖 | **无** | 不得添加 `PackageReference` |

> `ShadowEmpire.AiFramework` 是**调用方侧库**，允许有 `PackageReference`——硬约束只约束 `ShadowEmpire.Sim`。

---

返回：[课程导引](/) ｜ [术语表](/appendix/glossary) ｜ [接缝速查表](/appendix/seams)
