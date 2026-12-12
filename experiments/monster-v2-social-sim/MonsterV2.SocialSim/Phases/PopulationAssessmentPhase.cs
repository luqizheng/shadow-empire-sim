using MonsterV2.SocialSim.Engine;
using MonsterV2.SocialSim.Model;

namespace MonsterV2.SocialSim.Phases;

/// <summary>
/// 阶段 3：Population Assessment —— 根据客观世界状态推导各人口组主观状态。
/// 压力变化记入效果账本（State Settlement 统一入账）。
/// 领土/救济等客观条件的改善只会通过这条推导路径降低压力，
/// 领主的"决定"本身在这里没有效果（决定 ≠ 执行）。
/// </summary>
public static class PopulationAssessmentPhase
{
    public static void Run(SimState state)
    {
        var cfg = state.Config;
        double deficit = state.World.LastDeficitRatio; // 上一 Tick 结算出的缺口比例

        foreach (var g in state.Groups)
        {
            if (g.PopulationCount <= 0) continue;

            // 缺粮压力：缺口越大、阶层事件敏感度越高（贫农家底薄，同一缺口更痛）
            if (deficit > 0.005)
            {
                double scarcity = cfg.Pressure.ScarcityPressurePerFullDeficit * deficit * g.EventSensitivity;
                state.Effects.Record(state.Tick, EffectSource.Event, EffectKind.PressureDelta,
                    g.PopulationId, scarcity, $"缺粮(缺口 {deficit:P0})压力上升");
            }
            else if (deficit < 0.005 && state.World.FoodReserve >= g.PopulationCount * cfg.Village.DailyFoodNeedPerCapita)
            {
                // 口粮充足时压力自然消退；超载越高回落越快（恐慌随条件正常化消退）
                double overload = Math.Max(0, g.Load - 1.0);
                double decay = cfg.Pressure.DecayPerTickWhenFed * (1 + overload * 1.0);
                state.Effects.Record(state.Tick, EffectSource.Event, EffectKind.PressureDelta,
                    g.PopulationId, -decay, "口粮充足压力回落");
            }
        }

        // —— 挫败感更新：上 Tick 求助/请愿而领主无实质回应 → 挫败感累积（集体行动动员因子之一）。
        //    挫败感必须有现实诉求基础：缺口消失后求助无门不再累积挫败，反而逐步消退。 ——
        foreach (var (stratum, streak) in state.SeekHelpStreak)
        {
            var responded = state.PoliticalResponses.Any(r =>
                r.Tick == state.World.Tick - 1 && (r.Delivered > 0 || r.Decision is LordDecisionType.Accept or LordDecisionType.PartialAccept));
            if (responded)
            {
                state.Frustration[stratum] = 0;
            }
            else if (streak > 0 && state.World.LastDeficitRatio > 0.05)
            {
                state.Frustration[stratum] = Math.Min(3.0,
                    state.Frustration[stratum] + cfg.Actions.CollectiveAction.FrustrationFromFailedSeekHelp);
            }
            else if (state.World.LastDeficitRatio <= 0.05)
            {
                state.Frustration[stratum] = Math.Max(0, state.Frustration[stratum] - 0.5);
            }
        }
    }
}
