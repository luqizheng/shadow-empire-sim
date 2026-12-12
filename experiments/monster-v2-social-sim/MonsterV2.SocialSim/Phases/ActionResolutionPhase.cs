using MonsterV2.SocialSim.Engine;
using MonsterV2.SocialSim.Model;

namespace MonsterV2.SocialSim.Phases;

/// <summary>
/// 阶段 7：Action Resolution —— 结算本 Tick 已"实际发生"的行动结果。
/// 决定与成败分开：决定迁徙 ≠ 成功抵达；失败者以"折返子组"分离存活（处境真实分化，
/// §3.3 分裂动因），成功者按台账迁出。迁徙成功/失败造成的待结算效果按占比重定向，
/// 保证统一结算恰好一次。人口迁出是结构性变化，直接扣减并记入人口台账。
/// </summary>
public static class ActionResolutionPhase
{
    public static void Run(SimState state)
    {
        ResolveIndividualMigration(state);
        ResolveCollectiveMigration(state);
        ResolveWork(state);
        ResolveMutualAid(state);
    }

    // —— 个体迁徙：按子组决定，成功者迁出、失败者折返成分裂子组 ——

    private static void ResolveIndividualMigration(SimState state)
    {
        var cfg = state.Config.Actions.Migrate;
        var intents = state.Intents;

        foreach (var (cohortId, decidedRaw) in intents.MigrateChoosers)
        {
            var cohort = state.FindCohort(cohortId);
            if (cohort is null || cohort.PopulationCount <= 0) continue;
            int decided = Math.Min(decidedRaw, cohort.PopulationCount);
            if (decided <= 0) continue;
            double cost = state.Config.Strata[SimState.StratumKey(cohort.Stratum)].MigrationCostPerCapita;

            double p = state.World.RoadPassable ? cfg.SuccessProbRoadPassable : cfg.SuccessProbRoadBlocked;
            int success = state.Rng.Binomial(decided, p);
            int failed = decided - success;
            state.Ledger.RecordAttempt(decided);

            // 迁徙相关效果先按（成功/折返）占比记录目标——迁出者不消耗村资源效果，效果全部落在留在村内的部分。
            // 成功者：扣减人口（结构性）+ 台账
            if (success > 0)
                Depart(state, cohort, success, cost, $"个体迁徙成功（成功率 {p:P0}）");

            if (failed > 0)
            {
                // 失败者分化为"迁徙折返"子组：盘缠折损 + 挫败 +1（真实处境分化）。
                // 折返者优先并入既有的同阶层"·折返"子组（经历相同的人抱团，防子组爆炸）；
                // 折返者即全组时无需分裂，整组就地成为折返子组。
                Cohort? returnees = null;
                if (failed >= cohort.PopulationCount)
                {
                    returnees = cohort;
                    returnees.OriginTag = $"{cohort.OriginTag}·折返";
                }
                else
                {
                    var existingReturnee = state.Cohorts.FirstOrDefault(c =>
                        !c.IsCaParticipant && c.PopulationCount > 0
                        && c.Stratum == cohort.Stratum && c.OriginTag.EndsWith("·折返", StringComparison.Ordinal));
                    if (existingReturnee is not null)
                    {
                        CohortOps.MoveMembers(cohort, existingReturnee, failed, "迁徙折返并入折返子组");
                        returnees = existingReturnee;
                    }
                    else
                    {
                        returnees = CohortOps.Split(state, cohort, failed, "折返",
                            $"{failed} 人迁徙未成行（道路{(!state.World.RoadPassable ? "中断" : "受阻")}），折返分化");
                    }
                }
                state.Effects.Record(state.Tick, EffectSource.Action, EffectKind.ResourceDelta,
                    returnees.CohortId, -failed * cost * 0.5,
                    !state.World.RoadPassable ? "道路中断迁徙失败，盘缠折损" : "迁徙受阻折返，盘缠折损");
                returnees.Frustration = Math.Min(3.0, returnees.Frustration + 1.0);
                state.TickNotes.Add($"【迁徙受阻】{ModelNames.DisplayName(cohort.Stratum)} {failed} 人决定迁徙但未成行（子组 {returnees.CohortId}）—— 决定不等于抵达。");
            }
        }
    }

    /// <summary>集体迁徙 CA：有组织迁徙成功率更高；失败者留在 CA 下次再试。</summary>
    private static void ResolveCollectiveMigration(SimState state)
    {
        var cfg = state.Config.Actions.Migrate;
        foreach (var ca in state.Cas.Where(c =>
                     c.Objective == CaObjectiveType.CollectiveMigration &&
                     c.Status == CaStatus.Active).ToList())
        {
            double p = state.World.RoadPassable
                ? Math.Min(1.0, cfg.SuccessProbRoadPassable + 0.10)
                : Math.Min(1.0, cfg.SuccessProbRoadBlocked + 0.05);

            int totalSuccess = 0;
            foreach (var g in state.Cohorts.Where(c => c.CaId == ca.CaId && c.PopulationCount > 0).ToList())
            {
                int success = state.Rng.Binomial(g.PopulationCount, p);
                if (success <= 0) continue;
                double cost = state.Config.Strata[SimState.StratumKey(g.Stratum)].MigrationCostPerCapita;
                Depart(state, g, success, cost, $"集体迁徙（CA {ca.CaId} 有组织，成功率 {p:P0}）");
                ca.ParticipantsByOriginCohort[g.OriginCohortId ?? g.CohortId] =
                    Math.Max(0, ca.ParticipantsByOriginCohort.GetValueOrDefault(g.OriginCohortId ?? g.CohortId) - success);
                totalSuccess += success;
            }
            if (totalSuccess > 0)
            {
                ca.AddHistory(state.Tick, $"{totalSuccess} 人随组织迁出村庄。");
                ca.TicksWithoutAction = 0;
                state.TickNotes.Add($"【集体迁徙】{ca.Name}：{totalSuccess} 人成行。");
            }
            else
            {
                ca.CurrentAction = "筹备迁徙，等待道路通行";
            }
        }
    }

    /// <summary>迁出 = 人口子组扣减 + 人口台账记档（守恒靠台账闭合）。CA 参与者先归并再迁出。</summary>
    private static void Depart(SimState state, Cohort cohort, int count, double migrationCost, string note)
    {
        if (cohort.IsCaParticipant)
        {
            // CA 参与者整组随组织离开：先把人移回来源子组再走，保证台账来源单一
            var originId = cohort.OriginCohortId
                           ?? throw new SimValidationException($"CA 参与子组 {cohort.CohortId} 缺少来源标记");
            var normal = state.FindCohort(state.ResolveLineage(originId))
                         ?? throw new SimValidationException($"来源子组 {originId} 无法解析，无法登记迁出");
            CohortOps.MoveMembers(cohort, normal, count, "迁出前归并");
            cohort = normal;
        }
        count = Math.Min(count, cohort.PopulationCount);
        if (count <= 0) return;

        cohort.PopulationCount -= count;
        cohort.AvailableResources = Math.Max(0, cohort.AvailableResources - count * migrationCost);
        cohort.RefreshMigrationAffordability(migrationCost);
        state.Ledger.RecordMigration(state.Tick, SimState.StratumKey(cohort.Stratum), count, true, note);
    }

    // —— 谋生：修田 + 挣钱（按子组；CA 参与者以半力照管自家田亩） ——

    private static void ResolveWork(SimState state)
    {
        var cfg = state.Config;
        foreach (var (cohortId, chosen) in state.Intents.WorkChoosers)
        {
            var c = state.FindCohort(cohortId);
            if (c is null || chosen <= 0 || c.PopulationCount <= 0) continue;
            int count = Math.Min(chosen, c.PopulationCount);
            double repair = count * cfg.Village.FieldRepairPerHundredWorkers / 100.0;
            state.Effects.Record(state.Tick, EffectSource.Action, EffectKind.FieldHealthDelta,
                "World", repair, $"{ModelNames.DisplayName(c.Stratum)}（{cohortId}）{count} 人修田");
            state.Effects.Record(state.Tick, EffectSource.Action, EffectKind.ResourceDelta,
                cohortId, count * cfg.Village.WorkIncomePerCapita * c.WorkIncomeMult,
                c.WorkIncomeMult > 1.0 ? "谋生所得（副业加成）" : "谋生所得");
        }

        int caParticipants = state.Cohorts.Where(c => c.IsCaParticipant).Sum(c => c.PopulationCount);
        if (caParticipants > 0)
        {
            double repair = caParticipants * 0.5 * cfg.Village.FieldRepairPerHundredWorkers / 100.0;
            state.Effects.Record(state.Tick, EffectSource.Action, EffectKind.FieldHealthDelta,
                "World", repair, $"CA 参与者 {caParticipants} 人半力照管田亩折算");
        }
    }

    // —— 互助：有余力的子组把资源转给承压最重的子组 ——

    private static void ResolveMutualAid(SimState state)
    {
        var cfg = state.Config;
        var aidCfg = cfg.Actions.MutualAid;

        double pool = 0;
        foreach (var (cohortId, count) in state.Intents.MutualAidChoosers)
        {
            var c = state.FindCohort(cohortId);
            if (c is null || count <= 0 || c.PopulationCount <= 0) continue;
            if (c.ResourcesPerCapita < aidCfg.SurplusThresholdPerCapita) continue;
            double share = Math.Min(count * cfg.Strata[SimState.StratumKey(c.Stratum)].AidShareCapPerTick * c.ResourcesPerCapita,
                                     c.AvailableResources);
            if (share > 0)
            {
                pool += share;
                state.Effects.Record(state.Tick, EffectSource.Action, EffectKind.ResourceDelta,
                    cohortId, -share, "互助捐出");
            }
        }
        if (pool <= 0) return;

        var recipients = state.Cohorts
            .Where(c => c.PopulationCount > 0 && c.Load > 0.4)
            .OrderByDescending(c => c.Load)
            .ThenBy(c => c.CohortId, StringComparer.Ordinal)
            .ToList();
        if (recipients.Count == 0)
        {
            foreach (var e in state.Effects.Pending.Where(e => e.Note == "互助捐出").ToList())
                state.Effects.Record(state.Tick, EffectSource.Action, EffectKind.ResourceDelta,
                    e.TargetId, -e.Amount, "互助取消（无人需援）");
            return;
        }

        double sharePerRecipient = pool / recipients.Count;
        foreach (var r in recipients)
        {
            state.Effects.Record(state.Tick, EffectSource.Action, EffectKind.ResourceDelta,
                r.CohortId, sharePerRecipient, "受援");
            state.Effects.Record(state.Tick, EffectSource.Action, EffectKind.PressureDelta,
                r.CohortId, -cfg.Pressure.AidPressureReliefPerTick, "邻里互助安抚");
        }
        state.TickNotes.Add($"【互助】村民自发互助：转出资源 {pool:F0}，受援 {recipients.Count} 个承压子组。");
    }
}
