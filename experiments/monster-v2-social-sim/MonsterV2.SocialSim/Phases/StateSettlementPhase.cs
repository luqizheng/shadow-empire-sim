using MonsterV2.SocialSim.Engine;
using MonsterV2.SocialSim.Model;

namespace MonsterV2.SocialSim.Phases;

/// <summary>
/// 阶段 8：State Settlement —— 统一结算本 Tick 已实际生效的全部变化。
/// 本 Tick 内事件效果（阶段 2/3）、行动效果（阶段 7）、领主执行效果（阶段 6）
/// 全部记在效果账本里，这里一次性按登记顺序应用 —— 处理顺序不影响最终状态，
/// 未实际发生的效果（未送达、未成行）根本不在账上，也不会被提前计算。
/// </summary>
public static class StateSettlementPhase
{
    public static void Run(SimState state)
    {
        var cfg = state.Config;
        var w = state.World;

        // —— 口粮生产与消耗（村庄尺度，客观世界） ——
        int presentPop = state.Groups.Sum(g => g.PopulationCount);
        double production = presentPop * cfg.Village.BaseProductionPerCapita * w.FieldHealth;
        double consumption = presentPop * cfg.Village.DailyFoodNeedPerCapita;

        state.Effects.Record(state.Tick, EffectSource.Action, EffectKind.WorldFoodDelta,
            "World", production, $"农田产出（健康度 {w.FieldHealth:P0} × 人口 {presentPop}）");
        state.Effects.Record(state.Tick, EffectSource.Action, EffectKind.WorldFoodDelta,
            "World", -consumption, $"全村口粮消耗（{presentPop} 人）");

        // —— 统一结算：本 Tick 所有已生效效果一次入账 ——

        state.Effects.Apply(state);

        w.LastFoodProduction = production;
        w.LastFoodConsumption = consumption;
        w.LastDeficitRatio = consumption > 0
            ? Math.Clamp(1 - w.FoodReserve / consumption, 0, 1)
            : 0;

        state.Intents = new TickIntents();
    }
}
