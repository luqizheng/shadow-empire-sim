using MonsterV2.SocialSim.Model;
using MonsterV2.SocialSim.Phases;
using MonsterV2.SocialSim.Reporting;

namespace MonsterV2.SocialSim;

/// <summary>
/// 模拟执行器：按任务书 §8 的十个阶段推进每个 Tick。
/// 1 World Update → 2 Event Effects → 3 Population Assessment → 4 Action Selection
/// → 5 CA Processing → 6 Political Response → 7 Action Resolution → 8 State Settlement
/// → 9 Validation → 10 Reporting
/// </summary>
public sealed class SimRunner
{
    public SimState State { get; }

    /// <summary>每日报告（应用层收集，领域层不持有展示数据）。</summary>
    public List<DailyReport> Reports { get; } = new();

    public SimRunner(SimState state) => State = state;

    public void Run(int days, Action<string>? write = null)
    {
        write ??= Console.Write;

        write($"════ MONSTER V2 人口社会行为模拟 · {State.Config.Scenario.Name} ════\n");
        write($"初始人口 {State.Ledger.InitialTotal}（{StrataSummary()}）· 粮食储备 {State.World.FoodReserve:F0} · 种子驱动确定性模拟\n");

        for (int day = 1; day <= days; day++)
        {
            RunTick();
            write(ConsoleFormatter.FormatDaily(Reports[^1]));
        }

        write(ConsoleFormatter.FormatSummary(State, Reports));
    }

    /// <summary>推进一个 Tick（1 Tick = 1 天）。阶段顺序即上表。</summary>
    public void RunTick()
    {
        WorldUpdatePhase.Run(State);           // 1 客观世界
        EventEffectsPhase.Run(State);          // 2 事件效果
        PopulationAssessmentPhase.Run(State);  // 3 人口评估（压力推导）
        ActionSelectionPhase.Run(State);       // 4 行动选择（决策）
        CaPhase.Run(State);                    // 5 CA 处理
        PoliticalResponsePhase.Run(State);     // 6 政治响应（决定 + 执行尝试）
        ActionResolutionPhase.Run(State);      // 7 行动结算（成败分开）
        StateSettlementPhase.Run(State);       // 8 统一结算
        ValidationPhase.Run(State);            // 9 守恒与约束校验
        Reports.Add(ReportingPhase.Run(State)); // 10 报告（应用层收集）
    }

    private string StrataSummary() => string.Join("，", State.Config.Village.InitialPopulation
        .Select(kv => $"{State.Config.Strata[kv.Key].DisplayName} {kv.Value}"));
}
