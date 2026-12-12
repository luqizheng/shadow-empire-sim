using MonsterV2.SocialSim.Config;
using MonsterV2.SocialSim.Engine;
using MonsterV2.SocialSim.Model;

namespace MonsterV2.SocialSim.Phases;

/// <summary>
/// 阶段 8：State Settlement —— 统一结算本 Tick 已实际生效的全部变化。
/// 事件效果（阶段 2/3）、行动效果（阶段 7）、领主执行效果（阶段 6）全部记在效果账本，
/// 这里一次性按登记顺序应用 —— 处理顺序不影响最终状态；未实际发生的效果不在账上。
/// 结算后计算双粮食信号（当日短缺 / 储备安全垫），并执行子组合并维护（§3.4）。
/// </summary>
public static class StateSettlementPhase
{
    public static void Run(SimState state)
    {
        var cfg = state.Config;
        var w = state.World;

        // —— 口粮生产与消耗（村庄尺度，客观世界） ——
        int presentPop = state.Cohorts.Sum(c => c.PopulationCount);
        double production = presentPop * cfg.Village.BaseProductionPerCapita * w.FieldHealth;
        double consumption = presentPop * cfg.Village.DailyFoodNeedPerCapita;

        state.Effects.Record(state.Tick, EffectSource.Action, EffectKind.WorldFoodDelta,
            "World", production, $"农田产出（健康度 {w.FieldHealth:P0} × 人口 {presentPop}）");
        state.Effects.Record(state.Tick, EffectSource.Action, EffectKind.WorldFoodDelta,
            "World", -consumption, $"全村口粮消耗（{presentPop} 人）");

        // 当日实际短缺：结算前的可动用（期初储备 + 本日送达救济）+ 产出 对 消耗 的缺口
        double availableToday = Math.Max(0, w.FoodReserve) + w.LastReliefDelivered + production;
        w.DailyShortfall = consumption > 0
            ? Math.Clamp(1 - availableToday / consumption, 0, 1)
            : 0;

        // —— 统一结算：本 Tick 所有已生效效果一次入账 ——
        state.Effects.Apply(state);

        w.LastFoodProduction = production;
        w.LastFoodConsumption = consumption;
        w.LastReliefDelivered = 0; // 本 Tick 计数已入账，清零待下 Tick

        // 储备安全垫：结算后储备 / 日消耗（天）
        w.ReserveCushion = consumption > 0 ? w.FoodReserve / consumption : 0;

        // —— 子组合并维护（§3.4：状态足够接近才合并；合并是移动，不复制） ——
        MergeCohorts(state);

        // 子组状态重估（迁徙可负担性随资源/成本变化）
        foreach (var c in state.Cohorts.Where(c => c.PopulationCount > 0 && !c.IsCaParticipant))
            c.RefreshMigrationAffordability(cfg.Strata[SimState.StratumKey(c.Stratum)].MigrationCostPerCapita);

        state.Intents = new TickIntents();
    }

    /// <summary>
    /// 合并判定：同地区 + 同阶层 + 同 CA 归属状态 + 起源烙印相容 + 信息一致 +
    /// 压力/人均资源/行为记忆足够接近 → 合并（人数加权，谱系记录）。
    /// 贪心两两扫描（列表固定顺序），每 Tick 一轮。
    /// </summary>
    internal static void MergeCohorts(SimState state)
    {
        var cfg = state.Config.Merge;
        bool mergedAny = true;
        while (mergedAny)
        {
            mergedAny = false;
            var normals = state.Cohorts
                .Where(c => !c.IsCaParticipant && c.PopulationCount > 0)
                .OrderBy(c => c.CohortId, StringComparer.Ordinal)
                .ToList();

            for (int i = 0; i < normals.Count && !mergedAny; i++)
            {
                for (int j = i + 1; j < normals.Count && !mergedAny; j++)
                {
                    var a = normals[i];
                    var b = normals[j];
                    if (!CanMerge(state, a, b, cfg)) continue;

                    // 存活者 = id 较小者（确定性）
                    var (survivor, absorbed) = string.CompareOrdinal(a.CohortId, b.CohortId) < 0 ? (a, b) : (b, a);
                    CohortOps.Merge(state, survivor, absorbed,
                        $"压力差 {Math.Abs(a.CurrentPressure - b.CurrentPressure):F1} ≤ {cfg.PressureTolerance} 且资源/记忆接近");
                    mergedAny = true;
                }
            }
        }
    }

    internal static bool CanMerge(SimState state, Cohort a, Cohort b, MergeConfig cfg)
    {
        if (a.RegionId != b.RegionId || a.Stratum != b.Stratum) return false;
        if (a.IsCaParticipant != b.IsCaParticipant) return false;
        if (cfg.RequireCompatibleOrigin && !a.CompatibleOriginWith(b)) return false;
        if (cfg.RequireSameInformation && !a.CompatibleInfoWith(b)) return false;
        if (Math.Abs(a.CurrentPressure - b.CurrentPressure) > cfg.PressureTolerance) return false;
        if (Math.Abs(a.ResourcesPerCapita - b.ResourcesPerCapita) > cfg.ResourcePerCapitaTolerance) return false;
        if (Math.Abs(a.SeekHelpStreak - b.SeekHelpStreak) > 0
            || Math.Abs(a.Frustration - b.Frustration) > cfg.MemoryTolerance) return false;
        // 来源账不同的 CA 参与子组不在此合并（普通子组专属流程）
        return true;
    }
}
