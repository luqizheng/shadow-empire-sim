using MonsterV2.SocialSim;
using MonsterV2.SocialSim.Config;
using MonsterV2.SocialSim.Engine;
using MonsterV2.SocialSim.Model;
using MonsterV2.SocialSim.Reporting;

// ============================================================================
// MONSTER V2 — 人口社会行为模拟器 V0.1（独立领域验证工具）
//
// 用法：
//   dotnet run --project MonsterV2.SocialSim -- [--days 30] [--seed 42]
//            [--config config/village-flood-scenario.json] [--json 结果.json]
//            [--log 每日日志.txt] [--quiet]
//
// 相同 days + seed + config 必须得到完全可复现的结果（含 JSON 字节级一致）。
// ============================================================================

int days = 0;
int? seed = null;
string? configPath = null;
string? jsonPath = null;
string? logPath = null;
bool quiet = false;

for (int i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--days" when i + 1 < args.Length:
            days = int.Parse(args[++i]);
            break;
        case "--seed" when i + 1 < args.Length:
            seed = int.Parse(args[++i]);
            break;
        case "--config" when i + 1 < args.Length:
            configPath = args[++i];
            break;
        case "--json" when i + 1 < args.Length:
            jsonPath = args[++i];
            break;
        case "--log" when i + 1 < args.Length:
            logPath = args[++i];
            break;
        case "--quiet":
            quiet = true;
            break;
        case "--help" or "-h":
            PrintHelp();
            return 0;
        default:
            Console.Error.WriteLine($"未知参数：{args[i]}（--help 查看用法）");
            return 2;
    }
}

// 配置默认路径：exe 同目录 config/ 下
configPath ??= Path.Combine(AppContext.BaseDirectory, "config", "village-flood-scenario.json");
SimConfig config;
try
{
    config = ConfigLoader.LoadFromFile(configPath);
}
catch (ConfigException e)
{
    Console.Error.WriteLine($"配置错误：{e.Message}");
    return 2;
}

days = days > 0 ? days : config.Scenario.DefaultDays;
int effectiveSeed = seed ?? config.Scenario.DefaultSeed;

// 控制台 UTF-8（中文表格在 Windows 控制台正确显示）
try { Console.OutputEncoding = System.Text.Encoding.UTF8; } catch { /* 重定向输出流时不支持，忽略 */ }

var state = new SimState(config, effectiveSeed);
var runner = new SimRunner(state);

TextWriter? logWriter = null;
if (logPath is not null)
{
    var dir = Path.GetDirectoryName(Path.GetFullPath(logPath));
    if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
    logWriter = new StreamWriter(logPath, append: false) { AutoFlush = true };
}

try
{
    void Sink(string s)
    {
        if (!quiet) Console.Write(s);
        logWriter?.Write(s);
    }

    runner.Run(days, Sink);

    if (jsonPath is not null)
    {
        JsonExporter.Export(state, runner.Reports, jsonPath);
        Sink($"\nJSON 模拟结果已导出：{jsonPath}\n");
    }

    // 最终统计（即使 quiet 也输出摘要）
    Console.Write(ConsoleFormatter.FormatSummary(state, runner.Reports));
    logWriter?.Write(ConsoleFormatter.FormatSummary(state, runner.Reports));

    return 0;
}
catch (SimValidationException e)
{
    Console.Error.WriteLine($"\n【模拟终止】约束校验失败：{e.Message}");
    return 1;
}
catch (ConfigException e)
{
    Console.Error.WriteLine($"配置错误：{e.Message}");
    return 2;
}
finally
{
    logWriter?.Dispose();
}

static void PrintHelp()
{
    Console.WriteLine("""
        MONSTER V2 人口社会行为模拟器 V0.1

        用法:
          dotnet run --project MonsterV2.SocialSim -- [选项]

        选项:
          --days N     模拟天数（默认取配置 scenario.defaultDays）
          --seed N     随机种子（默认取配置 scenario.defaultSeed；同种子结果可复现）
          --config P   配置文件路径（默认 config/village-flood-scenario.json）
          --json P     关键模拟状态导出 JSON 路径（可选）
          --log P      每日日志文件路径（可选）
          --quiet      不打印每日报告，只输出总结
          --help       显示本帮助
        """);
}
