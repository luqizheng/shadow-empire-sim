using MonsterV2.SocialSim.Engine;
using MonsterV2.SocialSim.Model;

namespace MonsterV2.SocialSim.Phases;

/// <summary>
/// 阶段 4：Action Selection —— 按阶层组计算八类行动的倾向权重，二项抽样分配置人数。
/// 权重同时考虑：当前压力、承压能力、阶层、可用资源、当前利益（缺粮/带征/修复需求）、
/// 可获得的信息（信息板）、行动风险（道路/迁徙成本）、可行替代选择（救济预期/互助）。
/// 同一阶层内部可以分化出不同行动；决策在此产生，成败在 Action Resolution 才结算。
/// CA 参与组不重新选择：他们随 CA 行动（报告中记为 CollectiveAction）。
/// </summary>
public static class ActionSelectionPhase
{
    /// <summary>固定行动枚举顺序（可复现排序纪律）。</summary>
    private static readonly PopulationActionType[] Order =
    {
        PopulationActionType.Stay,
        PopulationActionType.Work,
        PopulationActionType.SeekHelp,
        PopulationActionType.Petition,
        PopulationActionType.Migrate,
        PopulationActionType.MutualAid,
        PopulationActionType.Observe,
        PopulationActionType.CollectiveAction,
    };

    public static void Run(SimState state)
    {
        var intents = new TickIntents();
        state.Intents = intents;
        var cfg = state.Config;

        double relation = state.Lord.RelationToVillagers;
        // 救济预期（可行的替代选择）：只有实际送达过救济才形成强预期；
        // 仅知道粮仓存在时预期有限 —— 决定与承诺本身不算数。
        double aidExpectation = state.ReliefEverDelivered
            ? Math.Clamp(0.6 + relation / 100.0 * 0.4, 0, 1)
            : state.Info.LordGranaryKnown ? 0.35 : 0;
        double infoLevel = InfoLevel(state);
        double desperation = Math.Clamp(1 - aidExpectation, 0.15, 1);
        double repairNeed = 1 - state.World.FieldHealth;
        double roadFactor = !state.Info.RoadPassableKnown
            ? cfg.Actions.Migrate.RoadBlockedPenalty
            : 1.0;

        foreach (var g in state.Groups)
        {
            if (g.PopulationCount <= 0) continue;

            if (g.IsCaParticipant)
            {
                g.CurrentActions.Clear();
                g.CurrentActions[PopulationActionType.CollectiveAction] = g.PopulationCount;
                continue;
            }

            double load = g.Load;
            double urgency = Math.Min(load, 1.2); // 压力贡献饱和，防止负载 >1 时权重失控
            double resPer = g.ResourcesPerCapita;
            var st = g.Stratum;
            var ac = cfg.Actions;
            double othersLoad = OthersAverageLoad(state, g);

            // CA 已占全村人口比例越高，加入集体行动的社会摩擦越大（防一窝蜂）
            double caShare = state.Cas.Where(c => c.Status is CaStatus.Forming or CaStatus.Active or CaStatus.Paused)
                .Sum(c => c.ParticipantCount) / (double)Math.Max(1, state.Groups.Sum(g => g.PopulationCount));
            double crowdDamp = Math.Clamp(1 - 0.5 * caShare, 0.5, 1.0);

            double wStay = ac.Stay.Base * Math.Max(0.25, ac.Stay.LoadFactor - load);
            double wObserve = ac.Observe.Base * (1 - infoLevel);
            double wWork = ac.Work.Base * (0.5 + load * ac.Work.LoadFactor) * (0.3 + 0.7 * repairNeed);
            double wSeekHelp = state.Info.LordGranaryKnown
                ? ac.SeekHelp.Base * urgency * (0.5 + 0.5 * aidExpectation * ac.SeekHelp.AidExpectationFactor)
                : 0;

            // —— 请愿：需要求助积累（或带征怨气这类现实利益诱因），不是压力的直接函数 ——
            var petitionObjective = PetitionObjective(state, st);
            double wPetition = 0;
            if (petitionObjective is not null && PetitionGateOpen(state, st, petitionObjective.Value))
            {
                wPetition = ac.Petition.Base * urgency
                            * Math.Clamp(0.6 + 0.4 * Math.Min(state.Frustration[st], 2.0), 0.6, 1.4)
                            * ObjectiveGate(state, petitionObjective.Value)
                            * crowdDamp
                            * (st == SocialStratum.RichFarmer && !state.Info.LevyAnnounced ? 0.3 : 1.0);
            }

            // —— 迁徙：资源门槛（按可负担比例）、安土重迁（阶层）、道路风险、替代选择（救济预期） ——
            //    压力不大时迁徙只是边缘念头（×0.1）：离乡是重决定，不由低负载人群持续外流。
            double afford = resPer > 0 ? Math.Clamp(resPer / cfg.Strata[SimState.StratumKey(st)].MigrationCostPerCapita, 0, 1) : 0;
            double attachment = cfg.Strata[SimState.StratumKey(st)].MigrationAttachment;
            double wMigrate = ac.Migrate.Base * urgency * desperation * roadFactor * afford * attachment
                              * (state.Info.NeighborVillageKnown || load > 1 ? 1.0 : 0.3)
                              * (load > 0.6 ? 1.0 : 0.1);

            // —— 互助：有余力者优先施援，他人越苦动机越强 ——
            bool surplus = resPer >= ac.MutualAid.SurplusThresholdPerCapita;
            double wMutualAid = ac.MutualAid.Base * (surplus ? 1.0 : 0.3) * Math.Clamp(othersLoad, 0, 1.5);

            // —— 集体行动：需要共同目标可行 + 现实动员诱因（挫败或带征怨气），压力高本身永远不生成 CA ——
            var collectiveObjective = CollectiveObjective(state, st);
            double wCollective = 0;
            if (collectiveObjective is not null && CollectiveGateOpen(state, st, collectiveObjective.Value))
            {
                wCollective = ac.CollectiveAction.Base * urgency
                              * Math.Clamp(0.6 + 0.3 * state.Frustration[st], 0.6, 1.6)
                              * crowdDamp;
            }

            var weights = new Dictionary<PopulationActionType, double>
            {
                [PopulationActionType.Stay] = wStay,
                [PopulationActionType.Work] = wWork,
                [PopulationActionType.SeekHelp] = wSeekHelp,
                [PopulationActionType.Petition] = wPetition,
                [PopulationActionType.Migrate] = wMigrate,
                [PopulationActionType.MutualAid] = wMutualAid,
                [PopulationActionType.Observe] = wObserve,
                [PopulationActionType.CollectiveAction] = wCollective,
            };

            Allocate(state, g, weights);
        }

        CollectIntents(state, intents);
    }

    /// <summary>二项顺序抽样：把 n 人按归一化权重分配到各行动（聚合模拟，不逐人）。</summary>
    private static void Allocate(SimState state, PopulationGroup g, Dictionary<PopulationActionType, double> weights)
    {
        g.CurrentActions.Clear();
        int remaining = g.PopulationCount;
        double remainingWeight = weights.Values.Sum();

        foreach (var action in Order)
        {
            if (remaining <= 0) break;
            double w = weights[action];
            if (w <= 0 || remainingWeight <= 0) continue;
            double p = Math.Clamp(w / remainingWeight, 0, 1);
            int n = state.Rng.Binomial(remaining, p);
            if (n > 0)
            {
                g.CurrentActions[action] = n;
                remaining -= n;
            }
            remainingWeight -= w;
        }
        if (remaining > 0)
            g.CurrentActions[PopulationActionType.Stay] = g.CurrentActions.GetValueOrDefault(PopulationActionType.Stay) + remaining;
    }

    private static void CollectIntents(SimState state, TickIntents intents)
    {
        foreach (var g in state.Groups)
        {
            if (g.PopulationCount <= 0 || g.IsCaParticipant) continue;
            var st = g.Stratum;

            if (g.CurrentActions.TryGetValue(PopulationActionType.Petition, out var petition))
            {
                var obj = PetitionObjective(state, st) ?? CaObjectiveType.FoodRelief;
                intents.AddParticipant(intents.PetitionChoosers, obj, st, petition);
            }
            if (g.CurrentActions.TryGetValue(PopulationActionType.CollectiveAction, out var collective))
            {
                var obj = CollectiveObjective(state, st) ?? CaObjectiveType.FoodRelief;
                intents.AddParticipant(intents.CollectiveChoosers, obj, st, collective);
            }
            if (g.CurrentActions.TryGetValue(PopulationActionType.SeekHelp, out var help))
                intents.SeekHelpChoosers[st] = intents.SeekHelpChoosers.GetValueOrDefault(st) + help;
            if (g.CurrentActions.TryGetValue(PopulationActionType.Work, out var work))
                intents.WorkChoosers[st] = intents.WorkChoosers.GetValueOrDefault(st) + work;
            if (g.CurrentActions.TryGetValue(PopulationActionType.MutualAid, out var aid))
                intents.MutualAidChoosers[st] = intents.MutualAidChoosers.GetValueOrDefault(st) + aid;
            if (g.CurrentActions.TryGetValue(PopulationActionType.Migrate, out var mig))
                intents.MigrateChoosers[st] = intents.MigrateChoosers.GetValueOrDefault(st) + mig;
            if (g.CurrentActions.TryGetValue(PopulationActionType.Observe, out var obs))
                intents.ObserveTotal += obs;
        }

        // 求助连击（请愿/集体行动的前置条件）与观望信号
        foreach (var (stratum, _) in state.SeekHelpStreak)
        {
            int help = intents.SeekHelpChoosers.GetValueOrDefault(stratum);
            state.SeekHelpStreak[stratum] = help > 0 ? state.SeekHelpStreak[stratum] + 1 : 0;
        }
        int totalPop = state.Groups.Sum(g => g.PopulationCount);
        state.ObserveLastTick = totalPop > 0 && (double)intents.ObserveTotal / totalPop > 0.10;
        state.PendingHelpRequests = intents.SeekHelpChoosers.Values.Sum();
    }

    // —— 目标可行性（可获得的信息 / 当前利益） ——

    /// <summary>
    /// 请愿门槛：求助积累达标（有组织化前史），或带征怨气这类现实利益诱因已经存在。
    /// 压力本身永远不构成门槛的充分条件。
    /// </summary>
    private static bool PetitionGateOpen(SimState state, SocialStratum st, CaObjectiveType objective)
        => state.SeekHelpStreak[st] >= state.Config.Actions.Petition.GateSeekHelpTicks
           || state.Cas.Any(ca => ca.Objective == objective && ca.Status is CaStatus.Active or CaStatus.Forming or CaStatus.Paused)
           || (objective is CaObjectiveType.TaxReduction or CaObjectiveType.RefuseLevy && state.LevyGrievance > 0);

    /// <summary>
    /// 集体行动门槛：挫败 + 求助积累（诉求曾求助无门），或带征怨气（现实利益受损）。
    /// </summary>
    private static bool CollectiveGateOpen(SimState state, SocialStratum st, CaObjectiveType objective)
        => (state.Frustration[st] >= 1 && state.SeekHelpStreak[st] >= state.Config.Actions.Petition.GateSeekHelpTicks)
           || (objective is CaObjectiveType.TaxReduction or CaObjectiveType.RefuseLevy && state.LevyGrievance > 0);

    /// <summary>动员诱因：集体行动/CA 形成的现实动因检查（挫败感或带征怨气）。</summary>
    internal static bool HasMobilizationGrievance(SimState state, SocialStratum st, CaObjectiveType objective)
        => state.Frustration[st] >= 1.0
           || (objective is CaObjectiveType.TaxReduction or CaObjectiveType.RefuseLevy && state.LevyGrievance > 0);

    /// <summary>
    /// 目标是否当前可行：FoodRelief 需已知领主粮仓且灾情缺口仍存在（缺口消失则诉求失效，
    /// 不会产生"僵尸 CA"）；TaxReduction 需带征怨气已生；CollectiveMigration 需知邻村收留。
    /// </summary>
    public static double ObjectiveGate(SimState state, CaObjectiveType objective) => objective switch
    {
        // 缺口存在 + 已知粮仓 + 救济诉求近期未被满足过（满足后冷却 5 天）
        CaObjectiveType.FoodRelief =>
            state.Info.LordGranaryKnown
            && state.World.LastDeficitRatio > 0.05
            && (state.LastReliefCompletedTick is null || state.Tick > state.LastReliefCompletedTick + 5)
                ? 1.0 : 0.0,
        CaObjectiveType.TaxReduction or CaObjectiveType.RefuseLevy => state.LevyGrievance > 0 ? 1.0 : 0.0,
        CaObjectiveType.CollectiveMigration => state.Info.NeighborVillageKnown ? 1.0 : 0.0,
        _ => 0.0,
    };

    /// <summary>请愿目标按阶层当前利益决定：带征怨气起 → 税；否则 → 粮食救济。</summary>
    public static CaObjectiveType? PetitionObjective(SimState state, SocialStratum st)
    {
        if (state.LevyGrievance > 0 && st is SocialStratum.RichFarmer or SocialStratum.CommonFarmer)
            return CaObjectiveType.TaxReduction;
        return CaObjectiveType.FoodRelief;
    }

    /// <summary>集体行动目标按阶层当前利益与信息决定。</summary>
    public static CaObjectiveType? CollectiveObjective(SimState state, SocialStratum st)
    {
        if (state.LevyGrievance > 0 && st is SocialStratum.RichFarmer or SocialStratum.CommonFarmer)
            return CaObjectiveType.TaxReduction;
        if (st == SocialStratum.PoorFarmer &&
            state.Info.NeighborVillageKnown &&
            state.World.LastDeficitRatio > 0.2 &&
            state.Lord.RelationToVillagers < 40)
            return CaObjectiveType.CollectiveMigration;
        return CaObjectiveType.FoodRelief;
    }

    private static double InfoLevel(SimState state)
    {
        var known = new[]
        {
            state.Info.LordGranaryKnown,
            state.Info.NeighborVillageKnown,
            state.Info.LevyAnnounced,
            state.Info.RoadPassableKnown,
        };
        return known.Count(b => b) / (double)known.Length;
    }

    private static double OthersAverageLoad(SimState state, PopulationGroup self)
    {
        var others = state.Groups
            .Where(o => !o.IsCaParticipant && o.PopulationCount > 0 && o.Stratum != self.Stratum)
            .ToList();
        if (others.Count == 0) return 0;
        double weighted = others.Sum(o => o.Load * o.PopulationCount);
        int pop = others.Sum(o => o.PopulationCount);
        return pop > 0 ? weighted / pop : 0;
    }
}
