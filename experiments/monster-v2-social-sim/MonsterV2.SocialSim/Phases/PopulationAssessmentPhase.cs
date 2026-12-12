using MonsterV2.SocialSim.Engine;
using MonsterV2.SocialSim.Model;

namespace MonsterV2.SocialSim.Phases;

/// <summary>
/// 阶段 3：Population Assessment —— 根据客观世界状态推导各子组主观状态。
/// V0.2 双信号（§九.6）：当日实际短缺（急性，今天饿不饿）与储备安全垫（慢性，
/// 明天撑不撑得住）独立进压力模型；跨 Tick 记忆（挫败感）按子组更新（§九.2）。
/// 所有压力变化记入效果账本，State Settlement 统一入账。
/// </summary>
public static class PopulationAssessmentPhase
{
    public static void Run(SimState state)
    {
        var cfg = state.Config;
        double shortfall = state.World.DailyShortfall;   // 急性：当日实际短缺 [0,1]
        double cushion = state.World.ReserveCushion;     // 慢性：储备安全垫（天）

        foreach (var c in state.Cohorts)
        {
            if (c.PopulationCount <= 0) continue;

            // 急性：当日吃不上饭的部分（0 = 当天有饭，1 = 当天绝粮）
            if (shortfall > 0.01)
            {
                double acute = cfg.Pressure.ShortfallPressurePerFullShortfall * shortfall * c.EventSensitivity;
                state.Effects.Record(state.Tick, EffectSource.Event, EffectKind.PressureDelta,
                    c.CohortId, acute, $"当日短缺 {shortfall:P0} 急性压力");
            }

            // 慢性：安全垫不足 3 天即开始焦虑，零垫时满额（与急性独立采样）
            double cushionGap = Math.Clamp(1 - cushion / Math.Max(0.01, cfg.Pressure.CushionAnxietyThresholdDays), 0, 1);
            if (cushionGap > 0.01)
            {
                double chronic = cfg.Pressure.CushionPressureAtZeroCushion * cushionGap * c.EventSensitivity;
                state.Effects.Record(state.Tick, EffectSource.Event, EffectKind.PressureDelta,
                    c.CohortId, chronic, $"储备安全垫 {cushion:F1} 天 慢性焦虑");
            }

            // 债务烙印：每 Tick 基线压力注入（有债务者的日常重负；整组常数，分裂后各承全额）
            if (c.DebtPressure > 0)
            {
                state.Effects.Record(state.Tick, EffectSource.Event, EffectKind.PressureDelta,
                    c.CohortId, c.DebtPressure, "债务常年压力", perCapita: false);
            }

            // 缓解：口粮无虞（当天吃得饱 + 安全垫充足）时压力回落；超载回落更快
            if (shortfall <= 0.01 && cushion >= cfg.Pressure.CushionAnxietyThresholdDays)
            {
                double overload = Math.Max(0, c.Load - 1.0);
                double decay = cfg.Pressure.DecayPerTickWhenFed * (1 + overload * 1.0);
                state.Effects.Record(state.Tick, EffectSource.Event, EffectKind.PressureDelta,
                    c.CohortId, -decay, "口粮充足压力回落");
            }
        }

        // —— 挫败感（子组级，§九.2）：本子组连续求助而领主无实质回应 → 累积；
        //    本子组最近实际受援 → 归零；村中已无短缺而求助 → 衰减（诉求失去现实基础） ——
        foreach (var c in state.Cohorts)
        {
            bool personallyRelieved = c.LastReliefTick is int t && t >= state.Tick - 2;
            if (personallyRelieved)
            {
                c.Frustration = 0; // 受援即归零（记忆更新不需要单独的结构事件记录）
            }
            else if (c.SeekHelpStreak > 0 && shortfall > 0.05)
            {
                c.Frustration = Math.Min(3.0, c.Frustration + cfg.Actions.CollectiveAction.FrustrationFromFailedSeekHelp);
            }
            else if (shortfall <= 0.05)
            {
                c.Frustration = Math.Max(0, c.Frustration - 0.5);
            }
        }
    }
}
