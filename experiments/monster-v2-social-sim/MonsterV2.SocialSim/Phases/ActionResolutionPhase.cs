using MonsterV2.SocialSim.Engine;
using MonsterV2.SocialSim.Model;

namespace MonsterV2.SocialSim.Phases;

/// <summary>
/// 阶段 7：Action Resolution —— 结算本 Tick 已"实际发生"的行动结果。
/// 决定与成败分开：决定迁徙 ≠ 成功抵达（道路中断时大概率失败并损失盘缠）。
/// 产生的数值变化一律记入效果账本，不直接改状态；人口迁出是结构性变化，
/// 直接从人口组扣除并记入人口台账（守恒校验在阶段 9 强制执行）。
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

    // —— 个体迁徙：决定的人数按道路状态抽样成功与否 ——

    private static void ResolveIndividualMigration(SimState state)
    {
        var cfg = state.Config.Actions.Migrate;
        var intents = state.Intents;

        foreach (var stratum in CaPhase.StrataInOrder(state))
        {
            int decided = intents.MigrateChoosers.GetValueOrDefault(stratum);
            if (decided <= 0) continue;
            var g = state.FindGroup(SimState.NormalGroupId(stratum));
            if (g is null) continue;
            decided = Math.Min(decided, g.PopulationCount);
            double cost = state.Config.Strata[SimState.StratumKey(stratum)].MigrationCostPerCapita;

            double p = state.World.RoadPassable ? cfg.SuccessProbRoadPassable : cfg.SuccessProbRoadBlocked;
            int success = state.Rng.Binomial(decided, p);

            if (success > 0)
            {
                Depart(state, g, success, cost, $"个体迁徙成功（成功率 {p:P0}）");
            }
            int failed = decided - success;
            if (failed > 0)
            {
                state.Effects.Record(state.Tick, EffectSource.Action, EffectKind.ResourceDelta,
                    g.PopulationId, -failed * cost * 0.5,
                    !state.World.RoadPassable ? "道路中断迁徙失败，盘缠折损" : "迁徙受阻折返，盘缠折损");
                state.TickNotes.Add($"【迁徙受阻】{ModelNames.DisplayName(stratum)} {failed} 人决定迁徙但未成行（道路{(!state.World.RoadPassable ? "中断" : "受阻")}）—— 决定不等于抵达。");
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
            foreach (var g in state.Groups.Where(g => g.CaId == ca.CaId && g.PopulationCount > 0).ToList())
            {
                int success = state.Rng.Binomial(g.PopulationCount, p);
                if (success <= 0) continue;
                double cost = state.Config.Strata[SimState.StratumKey(g.Stratum)].MigrationCostPerCapita;
                Depart(state, g, success, cost, $"集体迁徙（CA {ca.CaId} 有组织，成功率 {p:P0}）");
                ca.ParticipantsByStratum[g.Stratum] = Math.Max(0, ca.ParticipantsByStratum.GetValueOrDefault(g.Stratum) - success);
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

    /// <summary>迁出 = 人口组扣减 + 人口台账记档（守恒靠台账闭合）。</summary>
    private static void Depart(SimState state, PopulationGroup g, int count, double migrationCost, string note)
    {
        if (g.IsCaParticipant)
        {
            // CA 参与者整组随组织离开：先把人移回普通组再走，保证台账来源单一
            var normal = state.FindGroup(SimState.NormalGroupId(g.Stratum));
            if (normal is null) throw new SimValidationException($"缺少 {g.Stratum} 普通组，无法登记迁出");
            GroupOps.MoveMembers(g, normal, count, "迁出前归并");
            g = normal;
        }
        count = Math.Min(count, g.PopulationCount);
        if (count <= 0) return;

        g.PopulationCount -= count;
        g.AvailableResources = Math.Max(0, g.AvailableResources - count * migrationCost);
        state.Ledger.RecordMigration(state.Tick, SimState.StratumKey(g.Stratum), count, true, note);
    }

    // —— 谋生：修田 + 挣钱（效果入账）；CA 参与者仍以半力照管自家田地 ——

    private static void ResolveWork(SimState state)
    {
        var cfg = state.Config;
        foreach (var (stratum, chosen) in state.Intents.WorkChoosers)
        {
            var g = state.FindGroup(SimState.NormalGroupId(stratum));
            if (g is null || chosen <= 0) continue;
            int count = Math.Min(chosen, g.PopulationCount);
            double repair = count * cfg.Village.FieldRepairPerHundredWorkers / 100.0;
            state.Effects.Record(state.Tick, EffectSource.Action, EffectKind.FieldHealthDelta,
                "World", repair, $"{ModelNames.DisplayName(stratum)} {count} 人修田");
            state.Effects.Record(state.Tick, EffectSource.Action, EffectKind.ResourceDelta,
                g.PopulationId, count * cfg.Village.WorkIncomePerCapita, "谋生所得");
        }

        // CA 参与者半天务农、半天奔走：按半人数折算修复投入
        int caParticipants = state.Groups.Where(g => g.IsCaParticipant).Sum(g => g.PopulationCount);
        if (caParticipants > 0)
        {
            double repair = caParticipants * 0.5 * cfg.Village.FieldRepairPerHundredWorkers / 100.0;
            state.Effects.Record(state.Tick, EffectSource.Action, EffectKind.FieldHealthDelta,
                "World", repair, $"CA 参与者 {caParticipants} 人半力照管田亩折算");
        }
    }

    // —— 互助：有余力的施援者把资源转给承压最重的贫苦组 ——

    private static void ResolveMutualAid(SimState state)
    {
        var cfg = state.Config;
        var aidCfg = cfg.Actions.MutualAid;

        // 施援池：选择互助且有余力的组
        double pool = 0;
        foreach (var (stratum, count) in state.Intents.MutualAidChoosers)
        {
            var g = state.FindGroup(SimState.NormalGroupId(stratum));
            if (g is null || count <= 0) continue;
            if (g.ResourcesPerCapita < aidCfg.SurplusThresholdPerCapita) continue;
            double share = Math.Min(count * cfg.Strata[SimState.StratumKey(stratum)].AidShareCapPerTick * g.ResourcesPerCapita,
                                     g.AvailableResources);
            if (share > 0)
            {
                pool += share;
                state.Effects.Record(state.Tick, EffectSource.Action, EffectKind.ResourceDelta,
                    g.PopulationId, -share, "互助捐出");
            }
        }
        if (pool <= 0) return;

        // 受援对象：承压最重的组优先（稳定排序：负载降序，再按 PopulationId）
        var recipients = state.Groups
            .Where(g => g.PopulationCount > 0 && g.Load > 0.4)
            .OrderByDescending(g => g.Load)
            .ThenBy(g => g.PopulationId, StringComparer.Ordinal)
            .ToList();
        if (recipients.Count == 0)
        {
            // 没有受压对象则不施援（取消捐出）
            foreach (var e in state.Effects.Pending.Where(e => e.Note == "互助捐出").ToList())
                state.Effects.Record(state.Tick, EffectSource.Action, EffectKind.ResourceDelta, e.TargetId, -e.Amount, "互助取消（无人需援）");
            return;
        }

        double sharePerRecipient = pool / recipients.Count;
        foreach (var r in recipients)
        {
            state.Effects.Record(state.Tick, EffectSource.Action, EffectKind.ResourceDelta,
                r.PopulationId, sharePerRecipient, "受援");
            state.Effects.Record(state.Tick, EffectSource.Action, EffectKind.PressureDelta,
                r.PopulationId, -cfg.Pressure.AidPressureReliefPerTick, "邻里互助安抚");
        }
        state.TickNotes.Add($"【互助】村民自发互助：转出资源 {pool:F0}，受援 {recipients.Count} 个承压群体。");
    }
}
