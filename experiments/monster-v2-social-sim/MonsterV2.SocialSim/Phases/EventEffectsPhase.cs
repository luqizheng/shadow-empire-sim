using MonsterV2.SocialSim.Config;
using MonsterV2.SocialSim.Engine;
using MonsterV2.SocialSim.Model;

namespace MonsterV2.SocialSim.Phases;

/// <summary>
/// 阶段 2：Event Effects —— 事件只改客观世界状态；对人口的冲击按"差异化暴露"落到子组：
/// 同一场洪水在阶层内按暴露档（低洼/高处）造成不同的资源损失与压力冲击（§3.3 分裂动因）。
/// 洪水绝不直接指定任何行动。数值变化统一记入效果账本，待 State Settlement 统一入账。
/// </summary>
public static class EventEffectsPhase
{
    public static void Run(SimState state)
    {
        var cfg = state.Config;
        var flood = cfg.Flood;
        if (state.FloodOccurred || state.World.Tick != flood.Day) return;

        state.FloodOccurred = true;
        state.TickNotes.Add($"【事件】{flood.Name}：农田损毁 {flood.FieldDamageRatio:P0}，储备损失 {flood.ReserveLossRatio:P0}，道路中断 {flood.RoadBlockedDays} 天。");

        // —— 客观世界损伤（全村一体，值变化 → 效果账本） ——
        state.Effects.Record(state.Tick, EffectSource.Event, EffectKind.FieldHealthDelta,
            "World", -flood.FieldDamageRatio, "洪水损毁农田");
        state.Effects.Record(state.Tick, EffectSource.Event, EffectKind.WorldFoodDelta,
            "World", -state.World.FoodReserve * flood.ReserveLossRatio, "洪水浸泡损失粮食储备");

        // 道路中断是结构性事实，直接置位并记录
        state.World.RoadPassable = false;
        state.World.RoadBlockedRemainingDays = flood.RoadBlockedDays;

        // —— 差异化暴露：把每个普通子组按配置份额分成暴露档，分别承受损失与冲击 ——
        foreach (var cohort in state.Cohorts.Where(c => c.PopulationCount > 0 && !c.IsCaParticipant).ToList())
        {
            var classes = cfg.FloodExposure.Classes.GetValueOrDefault(SimState.StratumKey(cohort.Stratum));
            if (classes is null || classes.Count == 0)
                classes = [new ExposureClassConfig { Share = 1.0, LossMult = 1.0, ShockMult = 1.0, Label = "" }];

            int remaining = cohort.PopulationCount;
            for (int i = 0; i < classes.Count; i++)
            {
                var cls = classes[i];
                int count = i == classes.Count - 1
                    ? remaining
                    : Math.Clamp((int)Math.Round(cohort.PopulationCount * cls.Share), 0, remaining);
                remaining -= count;
                if (count <= 0) continue;

                // 分出暴露档子组（末档留在原子组），随后按档施损
                var part = i == classes.Count - 1
                    ? cohort
                    : CohortOps.Split(state, cohort, count, cls.Label, $"洪水暴露档“{cls.Label}”");

                double resourceLoss = cohort.Stratum == SocialStratum.PoorFarmer
                    ? flood.PoorResourceLossRatio * cls.LossMult
                    : 0;
                if (resourceLoss > 0)
                    state.Effects.Record(state.Tick, EffectSource.Event, EffectKind.ResourceDelta,
                        part.CohortId, -part.AvailableResources * resourceLoss,
                        $"洪水冲毁家存物资（暴露档 {cls.Label}，损失率 {resourceLoss:P0}）");

                double shock = flood.Severity * flood.PressureShockBase * part.EventSensitivity * cls.ShockMult;
                state.Effects.Record(state.Tick, EffectSource.Event, EffectKind.PressureDelta,
                    part.CohortId, shock, $"洪水冲击（敏感度 {part.EventSensitivity:F2} × 暴露 {cls.ShockMult:F2}）");
            }
        }
    }
}
