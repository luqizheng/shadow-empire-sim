using MonsterV2.SocialSim.Engine;
using MonsterV2.SocialSim.Model;

namespace MonsterV2.SocialSim.Phases;

/// <summary>
/// 阶段 4：Action Selection —— 以子组自身状态（压力/承压/资源/迁徙可负担性/信息/记忆/
/// 起源烙印）计算八类行动权重，二项抽样分配人数。同阶层不同子组因处境不同而行动不同；
/// 权重由状态与可行选项计算，不做任何"指定分化"。决策在此产生，成败在阶段 7 才结算。
/// CA 参与子组不重新选择：随 CA 行动（报告中记为 CollectiveAction）。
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

    /// <summary>行动选择的环境输入（村尺度，每 Tick 计算一次）。</summary>
    public sealed class EnvironmentInputs
    {
        public double RepairNeed;         // 修田需求
        public double RoadFactor;         // 道路风险
        public double CrowdDamp;          // CA 已占人口比例的社会摩擦
        public double ObserveShare;       // 观望占比（信息传播加速用）
        public double LevyGrievance;      // 带征怨气
    }

    public static void Run(SimState state)
    {
        var intents = new TickIntents();
        state.Intents = intents;
        var env = BuildEnvironment(state);

        foreach (var c in state.Cohorts)
        {
            if (c.PopulationCount <= 0) continue;

            if (c.IsCaParticipant)
            {
                c.CurrentActions.Clear();
                c.CurrentActions[PopulationActionType.CollectiveAction] = c.PopulationCount;
                continue;
            }

            var weights = ComputeWeights(state, c, env, out var petitionObjective, out var collectiveObjective);
            Allocate(state, c, weights);
        }

        CollectIntents(state, intents, env);
    }

    /// <summary>
    /// 权重计算（internal 供测试直测：同阶层不同状态的子组权重必须可区分）。
    /// 全部因子可见：压力、承压、资源、迁徙可负担性、信息、记忆、起源烙印、风险、替代选择。
    /// </summary>
    internal static Dictionary<PopulationActionType, double> ComputeWeights(
        SimState state, Cohort c, EnvironmentInputs env,
        out CaObjectiveType? petitionObjective, out CaObjectiveType? collectiveObjective)
    {
        var cfg = state.Config;
        var ac = cfg.Actions;
        var sc = cfg.Strata[SimState.StratumKey(c.Stratum)];
        double load = c.Load;
        double urgency = Math.Min(load, 1.2); // 压力贡献饱和
        double desperation = Math.Clamp(1 - AidExpectationOf(state, c), 0.15, 1)
                             * (c.OriginTag.StartsWith("Kin") ? ac.Migrate.KinshipDesperationMult : 1.0);
        double othersLoad = OthersAverageLoad(state, c);

        double wStay = ac.Stay.Base * Math.Max(0.25, ac.Stay.LoadFactor - load);
        double wObserve = ac.Observe.Base * (1 - InfoLevel(c));
        double workBonus = c.WorkIncomeMult > 1.0 ? ac.Work.ExtraIncomeWorkBonus : 1.0;
        double wWork = ac.Work.Base * (0.5 + load * ac.Work.LoadFactor) * (0.3 + 0.7 * env.RepairNeed) * workBonus;

        // 求助：需要本子组已知粮仓信息（信息差异 → 行动差异）
        double wSeekHelp = c.GranaryKnown
            ? ac.SeekHelp.Base * urgency
              * (0.5 + 0.5 * AidExpectationOf(state, c) * ac.SeekHelp.AidExpectationFactor)
            : 0;

        // 请愿：求助积累（子组自己的记忆）或带征怨气；目标按子组利益与信息决定
        petitionObjective = PetitionObjective(state, c);
        double wPetition = 0;
        if (petitionObjective is not null && PetitionGateOpen(state, c, petitionObjective.Value))
        {
            wPetition = ac.Petition.Base * urgency
                        * Math.Clamp(0.6 + 0.4 * Math.Min(c.Frustration, 2.0), 0.6, 1.4)
                        * ObjectiveGate(state, c, petitionObjective.Value)
                        * env.CrowdDamp
                        * (c.Stratum == SocialStratum.RichFarmer && !state.Info.LevyAnnounced ? 0.3 : 1.0);
        }

        // 迁徙：可负担性（子组独立状态字段）、亲属退路、道路风险、救济预期
        double wMigrate = ac.Migrate.Base * urgency * desperation * env.RoadFactor
                          * c.MigrationAffordability
                          * (c.NeighborKnown || load > 1 ? 1.0 : 0.3)
                          * (load > 0.6 ? 1.0 : 0.1);

        // 互助：有余力者施援，他人越苦动机越强
        bool surplus = c.ResourcesPerCapita >= ac.MutualAid.SurplusThresholdPerCapita;
        double wMutualAid = ac.MutualAid.Base * (surplus ? 1.0 : 0.3) * Math.Clamp(othersLoad, 0, 1.5);

        // 集体行动：需要共同目标可行 + 本子组的真实动员动因（挫败或带征怨气）
        collectiveObjective = CollectiveObjective(state, c);
        double wCollective = 0;
        if (collectiveObjective is not null && CollectiveGateOpen(state, c, collectiveObjective.Value))
        {
            wCollective = ac.CollectiveAction.Base * urgency
                          * Math.Clamp(0.6 + 0.3 * c.Frustration, 0.6, 1.6)
                          * env.CrowdDamp;
        }

        return new Dictionary<PopulationActionType, double>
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
    }

    /// <summary>二项顺序抽样：把 n 人按归一化权重分配到各行动（聚合模拟，不逐人）。</summary>
    private static void Allocate(SimState state, Cohort c, Dictionary<PopulationActionType, double> weights)
    {
        c.CurrentActions.Clear();
        int remaining = c.PopulationCount;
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
                c.CurrentActions[action] = n;
                remaining -= n;
            }
            remainingWeight -= w;
        }
        if (remaining > 0)
            c.CurrentActions[PopulationActionType.Stay] = c.CurrentActions.GetValueOrDefault(PopulationActionType.Stay) + remaining;
    }

    private static void CollectIntents(SimState state, TickIntents intents, EnvironmentInputs env)
    {
        foreach (var c in state.Cohorts)
        {
            if (c.PopulationCount <= 0 || c.IsCaParticipant) continue;

            if (c.CurrentActions.TryGetValue(PopulationActionType.Petition, out var petition))
            {
                var obj = PetitionObjective(state, c) ?? CaObjectiveType.FoodRelief;
                intents.AddCohortChoosers(intents.PetitionChoosers, obj, c.CohortId, petition);
            }
            if (c.CurrentActions.TryGetValue(PopulationActionType.CollectiveAction, out var collective))
            {
                var obj = CollectiveObjective(state, c) ?? CaObjectiveType.FoodRelief;
                intents.AddCohortChoosers(intents.CollectiveChoosers, obj, c.CohortId, collective);
            }
            if (c.CurrentActions.TryGetValue(PopulationActionType.SeekHelp, out var help))
                intents.SeekHelpChoosers[c.CohortId] = intents.SeekHelpChoosers.GetValueOrDefault(c.CohortId) + help;
            if (c.CurrentActions.TryGetValue(PopulationActionType.Work, out var work))
                intents.WorkChoosers[c.CohortId] = intents.WorkChoosers.GetValueOrDefault(c.CohortId) + work;
            if (c.CurrentActions.TryGetValue(PopulationActionType.MutualAid, out var aid))
                intents.MutualAidChoosers[c.CohortId] = intents.MutualAidChoosers.GetValueOrDefault(c.CohortId) + aid;
            if (c.CurrentActions.TryGetValue(PopulationActionType.Migrate, out var mig))
                intents.MigrateChoosers[c.CohortId] = intents.MigrateChoosers.GetValueOrDefault(c.CohortId) + mig;
            if (c.CurrentActions.TryGetValue(PopulationActionType.Observe, out var obs))
                intents.ObserveTotal += obs;
        }

        // 求助连击（请愿/集体行动的前置）按子组记忆更新
        foreach (var c in state.Cohorts)
        {
            if (c.PopulationCount <= 0 || c.IsCaParticipant) continue;
            int help = intents.SeekHelpChoosers.GetValueOrDefault(c.CohortId);
            c.SeekHelpStreak = help > 0 ? c.SeekHelpStreak + 1 : 0;
        }

        int totalPop = state.Cohorts.Sum(c => c.PopulationCount);
        env.ObserveShare = totalPop > 0 ? (double)intents.ObserveTotal / totalPop : 0;
        state.ObserveLastTick = env.ObserveShare > 0.10;
        state.PendingHelpRequests = intents.SeekHelpChoosers.Values.Sum();
    }

    /// <summary>村尺度环境输入（每 Tick 一次，与子组状态区分开）。</summary>
    internal static EnvironmentInputs BuildEnvironment(SimState state)
    {
        var cfg = state.Config;
        double repairNeed = 1 - state.World.FieldHealth;
        double roadFactor = !state.Info.RoadPassableKnown
            ? cfg.Actions.Migrate.RoadBlockedPenalty
            : 1.0;
        double caShare = state.Cas.Where(x => x.Status is CaStatus.Forming or CaStatus.Active or CaStatus.Paused)
            .Sum(x => x.ParticipantCount) / (double)Math.Max(1, state.Cohorts.Sum(c => c.PopulationCount));
        double crowdDamp = Math.Clamp(1 - 0.5 * caShare, 0.5, 1.0);

        return new EnvironmentInputs
        {
            RepairNeed = repairNeed,
            RoadFactor = roadFactor,
            CrowdDamp = crowdDamp,
            LevyGrievance = state.LevyGrievance,
        };
    }

    /// <summary>
    /// 救济预期（可行替代选择）——按子组自身信息与受援史：
    /// 实际送达过救济 → 强预期；仅听说粮仓 → 有限预期；一无所知 → 近乎为零。
    /// 决定与承诺本身不算数。
    /// </summary>
    internal static double AidExpectationOf(SimState state, Cohort c)
    {
        if (!c.GranaryKnown) return 0.05;
        double relation = state.Lord.RelationToVillagers;
        return state.ReliefEverDelivered
            ? Math.Clamp(0.6 + relation / 100.0 * 0.4, 0, 1)
            : 0.35;
    }

    // —— 目标可行性（子组自己的信息与利益） ——

    /// <summary>子组信息水平 [0,1]：私有信息 + 公共信息。</summary>
    public static double InfoLevel(Cohort c) =>
        ((c.GranaryKnown ? 1 : 0) + (c.NeighborKnown ? 1 : 0)
         + (1) /*道路公共已知*/ + (0)) / 4.0;

    /// <summary>目标对子组是否可行：信息在子组手里，不在村手里。</summary>
    public static double ObjectiveGate(SimState state, Cohort c, CaObjectiveType objective) => objective switch
    {
        CaObjectiveType.FoodRelief =>
            c.GranaryKnown && state.World.DailyShortfall > 0.05
            && (state.LastReliefCompletedTick is null || state.Tick > state.LastReliefCompletedTick + 5)
                ? 1.0 : 0.0,
        CaObjectiveType.TaxReduction or CaObjectiveType.RefuseLevy => state.LevyGrievance > 0 ? 1.0 : 0.0,
        CaObjectiveType.CollectiveMigration => c.NeighborKnown ? 1.0 : 0.0,
        _ => 0.0,
    };

    /// <summary>请愿目标按子组利益：带征怨气起 → 税；否则 → 粮食救济。</summary>
    public static CaObjectiveType? PetitionObjective(SimState state, Cohort c)
    {
        if (state.LevyGrievance > 0 && c.Stratum is SocialStratum.RichFarmer or SocialStratum.CommonFarmer)
            return CaObjectiveType.TaxReduction;
        return CaObjectiveType.FoodRelief;
    }

    /// <summary>集体行动目标按子组利益与信息。</summary>
    public static CaObjectiveType? CollectiveObjective(SimState state, Cohort c)
    {
        if (state.LevyGrievance > 0 && c.Stratum is SocialStratum.RichFarmer or SocialStratum.CommonFarmer)
            return CaObjectiveType.TaxReduction;
        if (c.Stratum == SocialStratum.PoorFarmer &&
            c.NeighborKnown &&
            state.World.DailyShortfall > 0.2 &&
            state.Lord.RelationToVillagers < 40)
            return CaObjectiveType.CollectiveMigration;
        return CaObjectiveType.FoodRelief;
    }

    /// <summary>请愿门槛：本子组求助积累达标 / 同类 CA 存在 / 带征怨气（现实利益诱因）。</summary>
    private static bool PetitionGateOpen(SimState state, Cohort c, CaObjectiveType objective)
        => c.SeekHelpStreak >= state.Config.Actions.Petition.GateSeekHelpTicks
           || state.Cas.Any(ca => ca.Objective == objective && ca.Status is CaStatus.Active or CaStatus.Forming or CaStatus.Paused)
           || (objective is CaObjectiveType.TaxReduction or CaObjectiveType.RefuseLevy && state.LevyGrievance > 0);

    /// <summary>集体行动门槛：本子组挫败 + 求助积累，或带征怨气。</summary>
    private static bool CollectiveGateOpen(SimState state, Cohort c, CaObjectiveType objective)
        => (c.Frustration >= 1 && c.SeekHelpStreak >= state.Config.Actions.Petition.GateSeekHelpTicks)
           || (objective is CaObjectiveType.TaxReduction or CaObjectiveType.RefuseLevy && state.LevyGrievance > 0);

    /// <summary>动员诱因：挫败感（子组自己的）或带征怨气。</summary>
    internal static bool HasMobilizationGrievance(SimState state, Cohort c, CaObjectiveType objective)
        => c.Frustration >= 1.0
           || (objective is CaObjectiveType.TaxReduction or CaObjectiveType.RefuseLevy && state.LevyGrievance > 0);

    private static double OthersAverageLoad(SimState state, Cohort self)
    {
        var others = state.Cohorts
            .Where(o => !o.IsCaParticipant && o.PopulationCount > 0 && o.Stratum != self.Stratum)
            .ToList();
        if (others.Count == 0) return 0;
        double weighted = others.Sum(o => o.Load * o.PopulationCount);
        int pop = others.Sum(o => o.PopulationCount);
        return pop > 0 ? weighted / pop : 0;
    }
}
