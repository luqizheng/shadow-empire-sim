using MonsterV2.SocialSim;
using MonsterV2.SocialSim.Config;
using MonsterV2.SocialSim.Engine;
using MonsterV2.SocialSim.Model;
using MonsterV2.SocialSim.Reporting;

// ============================================================================
// MONSTER V2 — 人口社会行为模拟器 V0.2（人口异质性与组织者机制 · 独立领域验证工具）
//
// 单次运行：
//   dotnet run --project MonsterV2.SocialSim -- [--days 30] [--seed 42]
//            [--config config/village-flood-scenario.json] [--json out/r.json]
//            [--log out/daily.log] [--quiet]
//
// 实验模式（§八）：
//   --seeds 42,43,44,45,46          多随机种子批量运行（指标含路径差异）
//   --set ca.minParticipants=20     配置覆写（可多次，等同手改配置）
//   --sweep ca.minParticipants=10,20,30   参数扫描（每个取值 × 全部种子）
//   --metrics out/metrics.csv       指标 CSV 输出（区分参数效应与种子路径差异）
//   --no-console                    静默（只产出 CSV/JSON）
// ============================================================================

double daysArg = 0;
var seeds = new List<int>();
var overrides = new List<(string Path, string Value)>();
string? sweepSpec = null;
string? configPath = null;
string? jsonPath = null;
string? logPath = null;
string? metricsPath = null;
bool quiet = false;

for (int i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--days" when i + 1 < args.Length: daysArg = int.Parse(args[++i]); break;
        case "--seed" when i + 1 < args.Length: seeds.Add(int.Parse(args[++i])); break;
        case "--seeds" when i + 1 < args.Length:
            foreach (var part in args[++i].Split(',', StringSplitOptions.RemoveEmptyEntries))
                seeds.Add(int.Parse(part.Trim()));
            break;
        case "--set" when i + 1 < args.Length:
        {
            var kv = args[++i].Split('=', 2);
            if (kv.Length != 2) { Console.Error.WriteLine($"--set 需要 key=value 形式：{args[i]}"); return 2; }
            overrides.Add((kv[0], kv[1]));
            break;
        }
        case "--sweep" when i + 1 < args.Length: sweepSpec = args[++i]; break;
        case "--config" when i + 1 < args.Length: configPath = args[++i]; break;
        case "--json" when i + 1 < args.Length: jsonPath = args[++i]; break;
        case "--log" when i + 1 < args.Length: logPath = args[++i]; break;
        case "--metrics" when i + 1 < args.Length: metricsPath = args[++i]; break;
        case "--quiet": quiet = true; break;
        case "--no-console": quiet = true; break;
        case "--help" or "-h": PrintHelp(); return 0;
        default:
            Console.Error.WriteLine($"未知参数：{args[i]}（--help 查看用法）");
            return 2;
    }
}

configPath ??= Path.Combine(AppContext.BaseDirectory, "config", "village-flood-scenario.json");
var baseConfig = ConfigLoader.LoadFromFile(configPath);

if (seeds.Count == 0) seeds.Add(baseConfig.Scenario.DefaultSeed);
int days = daysArg > 0 ? (int)daysArg : baseConfig.Scenario.DefaultDays;

// —— 参数扫描展开：每个扫描取值 × 全部种子 ——
var runs = new List<(int Seed, List<(string Path, string Value)> Overrides, string Label)>();
if (sweepSpec is not null)
{
    var kv = sweepSpec.Split('=', 2);
    if (kv.Length != 2) { Console.Error.WriteLine($"--sweep 需要 key=v1,v2,... 形式：{sweepSpec}"); return 2; }
    foreach (var value in kv[1].Split(',', StringSplitOptions.RemoveEmptyEntries))
    {
        foreach (var seed in seeds)
        {
            var ov = new List<(string, string)>(overrides) { (kv[0], value.Trim()) };
            runs.Add((seed, ov, $"[{kv[0]}={value.Trim()}]"));
        }
    }
}
else
{
    foreach (var seed in seeds)
        runs.Add((seed, overrides, overrides.Count > 0 ? "[+set]" : ""));
}

try { Console.OutputEncoding = System.Text.Encoding.UTF8; } catch { /* 重定向输出流时不支持，忽略 */ }

var metrics = new List<RunMetrics>();
string? lastJsonSource = null;

foreach (var (seed, runOverrides, label) in runs)
{
    var config = baseConfig;
    if (runOverrides.Count > 0)
    {
        config = CloneConfig(baseConfig);
        foreach (var (path, value) in runOverrides)
            ApplyOverride(config, path, value, seed);
    }

    var state = new SimState(config, seed);
    var runner = new SimRunner(state);

    TextWriter? logWriter = null;
    string? runLog = logPath is null ? null : (runs.Count > 1
        ? logPath.Replace(".log", $"{label.Replace('[', '_').Replace(']', '_').Replace('=', '-').Replace('.', '-')}_s{seed}.log")
        : logPath);
    if (runLog is not null)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(runLog));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        logWriter = new StreamWriter(runLog, append: false) { AutoFlush = true };
    }

    try
    {
        void Sink(string s)
        {
            if (!quiet) Console.Write(s);
            logWriter?.Write(s);
        }

        if (runs.Count > 1) Sink($"\n>>> run seed={seed} {label}\n");
        runner.Run(days, Sink);

        if (jsonPath is not null)
        {
            string runJson = runs.Count > 1
                ? jsonPath.Replace(".json", $"{label.Replace('[', '_').Replace(']', '_').Replace('=', '-').Replace('.', '-')}_s{seed}.json")
                : jsonPath;
            JsonExporter.Export(state, runner.Reports, runJson);
            lastJsonSource = runJson;
            Sink($"\nJSON 模拟结果已导出：{runJson}\n");
        }
    }
    finally
    {
        logWriter?.Dispose();
    }

    metrics.Add(RunMetrics.Collect(state, runner.Reports, seed,
        runOverrides.Count == 0 ? "-" : string.Join(";", runOverrides.Select(o => $"{o.Path}={o.Value}")), days));

    // 最终统计（即使 quiet 也输出摘要；批量模式逐 run 摘要）
    var summary = ConsoleFormatter.FormatSummary(state, runner.Reports);
    if (runs.Count > 1)
    {
        // 批量模式压缩摘要：只保留人口与 CA 收尾行
        foreach (var line in summary.Split('\n'))
        {
            if (line.Contains("模拟天数") || line.Contains("迁出合计") || line.Contains("CA 全记录") || line.Contains("世界终态"))
                Console.Write(line.TrimEnd() + "\n");
        }
    }
    else
    {
        Console.Write(summary);
    }
}

if (metricsPath is not null)
{
    MetricsWriter.Write(metricsPath, metrics);
    Console.Write($"\n指标 CSV 已写出：{metricsPath}（{metrics.Count} 个 run）\n");
}

return 0;

// —— 配置覆写（路径点语法，仅白名单参数；全部写明——不静默） ——
static SimConfig CloneConfig(SimConfig c) =>
    System.Text.Json.JsonSerializer.Deserialize<SimConfig>(
        System.Text.Json.JsonSerializer.Serialize(c),
        new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? c;

static void ApplyOverride(SimConfig c, string path, string value, int seed)
{
    // 白名单内的实验参数（§八 1-6 对应）；路径大小写不敏感
    switch (path.ToLowerInvariant())
    {
        case "actions.migrate.base":
            c.Actions.Migrate.Base = double.Parse(value); break;
        case "strata.poorfarmer.initialresourcespercapita":
        case "poor.resources":
            c.Strata["PoorFarmer"].InitialResourcesPerCapita = double.Parse(value); break;
        case "strata.richfarmer.basepressurecapacity":
        case "common.capacity":
            c.Strata[path.StartsWith("strata.rich", StringComparison.OrdinalIgnoreCase)
                ? "RichFarmer" : "CommonFarmer"].BasePressureCapacity = double.Parse(value);
            break;
        case "organizer.emergencefrustrationthreshold":
            c.Organizer.EmergenceFrustrationThreshold = double.Parse(value); break;
        case "organizer.capabilitymin":
            c.Organizer.CapabilityMin = double.Parse(value); break;
        case "organizer.capabilitymax":
            c.Organizer.CapabilityMax = double.Parse(value); break;
        case "organizer.emergenceenabled":
            c.Organizer.EmergenceEnabled = bool.Parse(value); break;
        case "ca.minparticipants":
            c.Ca.MinParticipants = int.Parse(value); break;
        case "ca.coordinationthreshold":
            c.Ca.CoordinationThreshold = double.Parse(value); break;
        case "ca.strengthgainpertickwithquorum":
            c.Ca.StrengthGainPerTickWithQuorum = double.Parse(value); break;
        case "info.propagationbasepertick":
            c.Info.PropagationBasePerTick = double.Parse(value); break;
        case "merge.pressuretolerance":
            c.Merge.PressureTolerance = double.Parse(value); break;
        default:
            throw new ConfigException(
                $"--set/--sweep 不支持参数 {path}（白名单见 --help；避免黑盒覆写任意配置）");
    }
}

static void PrintHelp()
{
    Console.WriteLine("""
        MONSTER V2 人口社会行为模拟器 V0.2（人口异质性与组织者机制）

        单次运行:
          dotnet run --project MonsterV2.SocialSim -- [选项]

        选项:
          --days N        模拟天数（默认取配置 scenario.defaultDays）
          --seed N        随机种子（可多次）
          --seeds A,B,C   多种子批量（§八）
          --set k=v       配置覆写（可多次）
          --sweep k=v1,v2,v3  参数扫描（每值 × 全部种子）
          --config P      配置文件（默认 config/village-flood-scenario.json）
          --json P        JSON 导出（批量模式按 seed 分文件）
          --log P         每日日志（批量模式按 seed 分文件）
          --metrics P     指标 CSV 输出
          --quiet         不打印每日报告
          --help          本帮助

        支持覆写的参数（白名单）:
          actions.migrate.base, poor.resources,
          common.capacity / strata.richfarmer.basepressurecapacity,
          organizer.emergencefrustrationthreshold, organizer.capabilitymin,
          organizer.capabilitymax, organizer.emergenceenabled,
          ca.minparticipants, ca.coordinationthreshold,
          ca.strengthgainpertickwithquorum, info.propagationbasepertick,
          merge.pressuretolerance
        """);
}
