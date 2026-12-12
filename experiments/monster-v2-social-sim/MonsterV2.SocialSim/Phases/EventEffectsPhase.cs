using MonsterV2.SocialSim.Engine;
using MonsterV2.SocialSim.Model;

namespace MonsterV2.SocialSim.Phases;

/// <summary>
/// 阶段 2：Event Effects —— 事件只改客观世界状态，并按阶层事件敏感度冲击主观压力。
/// 洪水绝不直接指定任何行动（逃亡/请愿/起义一律不由事件指定）。
/// 数值变化统一记入效果账本，待 State Settlement 统一入账。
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

        // —— 客观世界损伤（值变化 → 效果账本） ——
        state.Effects.Record(state.Tick, EffectSource.Event, EffectKind.FieldHealthDelta,
            "World", -flood.FieldDamageRatio, "洪水损毁农田");
        state.Effects.Record(state.Tick, EffectSource.Event, EffectKind.WorldFoodDelta,
            "World", -state.World.FoodReserve * flood.ReserveLossRatio, "洪水浸泡损失粮食储备");

        // 道路中断是结构性事实，直接置位并记录
        state.World.RoadPassable = false;
        state.World.RoadBlockedRemainingDays = flood.RoadBlockedDays;

        // —— 贫农私存损失（阶层敏感度差异之一：家底薄、受淹重） ——
        foreach (var g in state.Groups)
        {
            if (g.Stratum == SocialStratum.PoorFarmer && g.PopulationCount > 0)
            {
                state.Effects.Record(state.Tick, EffectSource.Event, EffectKind.ResourceDelta,
                    g.PopulationId, -g.AvailableResources * flood.PoorResourceLossRatio, "洪水冲毁贫农家存物资");
            }
        }

        // —— 压力冲击 = severity × 事件敏感度（不同阶层产生不同压力变化，测试 §12-1） ——
        //    只冲击主观压力，不指定任何行动。
        foreach (var g in state.Groups)
        {
            double shock = flood.Severity * flood.PressureShockBase * g.EventSensitivity;
            state.Effects.Record(state.Tick, EffectSource.Event, EffectKind.PressureDelta,
                g.PopulationId, shock, $"洪水冲击(敏感度 {g.EventSensitivity:F2})");
        }
    }
}
