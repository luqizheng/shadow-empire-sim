using MonsterV2.SocialSim.Engine;
using MonsterV2.SocialSim.Model;

namespace MonsterV2.SocialSim.Phases;

/// <summary>
/// 阶段 5：CA Processing —— 组织者与集体行动主体。
/// V0.2 形成七步（§六）：① 子组间存在共同诉求（本 Tick 同目标的请愿/集体行动意向）
/// → ② 相关子组已获得足够信息（目标可行性按子组信息判定）
/// → ③ 组织者发起（有真实动因与能力的组织者存在，来源与阶层无关）
/// → ④ 子组表达参与意愿（意向池）→ ⑤ 组织者实际联络子组（每 Tick 联络数受社会联系限制，
/// 记录在案）→ ⑥ 参与规模与协调强度达标 → ⑦ CA 正式形成。
/// 压力、同阶层、同村、同时请愿本身都不是形成理由。
/// 参与者整块从来源子组分离进 CA 参与子组（带来源标记），任何时刻守恒。
/// </summary>
public static class CaPhase
{
    private static readonly CaObjectiveType[] ObjectiveOrder =
    {
        CaObjectiveType.FoodRelief,
        CaObjectiveType.TaxReduction,
        CaObjectiveType.RefuseLevy,
        CaObjectiveType.CollectiveMigration,
    };

    public static void Run(SimState state)
    {
        Emergence(state);   // 0) 组织者从真实动因中产生（与阶层无关）

        foreach (var objective in ObjectiveOrder)
        {
            var ca = state.Cas.FirstOrDefault(c =>
                c.Objective == objective && c.Status is CaStatus.Forming or CaStatus.Active or CaStatus.Paused);
            if (ca is not null)
                ProcessExistingCa(state, ca);
            else
                TryFormCa(state, objective);
        }

        MaintainOrganizers(state);
    }

    // ============================================================ 组织者产生

    /// <summary>
    /// 组织者涌现：来源子组有真实动因（挫败感 ≥ 阈值 或 负载 ≥ 阈值）时，
    /// 以确定性抽样产生一名组织者（能力与阶层无关，落在配置区间；联系数由动因决定）。
    /// 每 Tick 全村上限 + 每阶层冷却（防组织者通胀）。
    /// </summary>
    internal static void Emergence(SimState state)
    {
        var cfg = state.Config.Organizer;
        if (!cfg.EmergenceEnabled) return;
        if (state.Organizers.Count(o => o.Available && o.CreatedTick == state.Tick) >= cfg.EmergencePerTickCap) return;

        var candidates = state.Cohorts
            .Where(c => c.PopulationCount > 0 && !c.IsCaParticipant)
            .Where(c => c.Frustration >= cfg.EmergenceFrustrationThreshold)
            .OrderByDescending(c => c.Frustration)
            .ThenBy(c => c.CohortId, StringComparer.Ordinal)
            .ToList();
        if (candidates.Count == 0) return;

        // 冷却与活跃上限检查（按阶层；组织者不能通胀成"每 4 天一个代表"）
        foreach (var c in candidates)
        {
            var stratumKey = SimState.StratumKey(c.Stratum);
            int? last = state.Organizers
                .Where(o => SimState.StratumKey(o.Stratum) == stratumKey)
                .Select(o => (int?)o.CreatedTick)
                .DefaultIfEmpty(null).Max();
            if (last is not null && state.Tick - last.Value < cfg.EmergenceCooldownDays) continue;
            int activeInStratum = state.Organizers.Count(o =>
                SimState.StratumKey(o.Stratum) == stratumKey && o.Available);
            if (activeInStratum >= cfg.MaxActivePerStratum) continue;

            // 产生：能力与阶层无关地抽样；联系与动机由真实动因决定
            double capability = cfg.CapabilityMin
                                + state.Rng.NextDouble() * (cfg.CapabilityMax - cfg.CapabilityMin);
            var organizer = new Organizer
            {
                OrganizerId = state.NewOrganizerId(),
                GroupType = SocialGroupType.RuralHousehold,
                SocialCoverageRate = SocialCoverageModel.SampleRate(SocialGroupType.RuralHousehold, state.CoverageRng),
                RegionId = c.RegionId,
                Stratum = c.Stratum,
                SourceCohortId = c.CohortId,
                OriginTag = c.OriginTag,
                CoordinationCapability = capability,
                SocialConnections = cfg.ConnectionsBase + (int)(c.Frustration * cfg.ConnectionsPerFrustration),
                Motivation = Math.Clamp(cfg.MotivationBase + c.Frustration * cfg.MotivationPerFrustration, 0, 1),
                GranaryKnown = c.GranaryKnown,
                NeighborKnown = c.NeighborKnown,
                CreatedTick = state.Tick,
            };
            state.Organizers.Add(organizer);
            organizer.AddHistory(state.Tick,
                $"从子组 {c.CohortId}（{ModelNames.DisplayName(c.Stratum)}·{c.OriginTag}，{c.PopulationCount} 人）涌现：" +
                $"挫败 {c.Frustration:F1}/负载 {c.Load:F1}，能力 {capability:F2}，联系 {organizer.SocialConnections}。");
            state.RecordStructure(state.Tick, "OrganizerEmerge",
                $"{ModelNames.DisplayName(c.Stratum)} 子组 {c.CohortId} 涌现组织者 {organizer.OrganizerId}（挫败 {c.Frustration:F1}，能力 {capability:F2}）",
                c.CohortId);
            state.TickNotes.Add(
                $"【组织者涌现】{ModelNames.DisplayName(c.Stratum)}·{c.OriginTag} 的 {organizer.OrganizerId}（能力 {capability:F2}）开始联络乡邻。");
            return; // 每 Tick 至多一名
        }
    }

    /// <summary>组织者维护：动机闲置衰减、低于下限退出、牵头 CA 结束后释放。</summary>
    private static void MaintainOrganizers(SimState state)
    {
        var cfg = state.Config.Organizer;
        foreach (var o in state.Organizers.Where(o => o.Available).ToList())
        {
            bool leading = o.LeadingCaId is not null;
            if (!leading)
            {
                o.Motivation = Math.Max(0, o.Motivation - cfg.MotivationDecayPerTick);
                o.IdleTicks = leading ? 0 : o.IdleTicks + 1;
            }
            if (!leading && o.Motivation <= cfg.MotivationFloor)
            {
                o.Available = false;
                o.WithdrawTick = state.Tick;
                o.WithdrawReason = $"动机耗尽（{o.Motivation:F2} ≤ {cfg.MotivationFloor:F2}），不再发起";
                o.AddHistory(state.Tick, o.WithdrawReason);
                state.RecordStructure(state.Tick, "OrganizerWithdraw", $"{o.OrganizerId} 退出：{o.WithdrawReason}", o.SourceCohortId);
            }
        }
    }

    // ============================================================ 已有 CA：退出/加入/强度/生命周期

    private static void ProcessExistingCa(SimState state, CollectiveActor ca)
    {
        var cfg = state.Config.Ca;
        var intents = state.Intents;
        var organizer = state.Organizers.FirstOrDefault(o => o.OrganizerId == ca.OrganizerId);

        // 1) 退出：按最近一次领主决定与 CA 势头决定退出概率（二项抽样，按来源子组分摊）
        double leaveProb = cfg.LeaveProbPerTickCalm;
        var lastDecision = state.PoliticalResponses
            .Where(r => r.CaId == ca.CaId && r.Tick == state.Tick - 1)
            .OrderByDescending(r => r.Tick)
            .FirstOrDefault();
        bool madeProgress = ca.ReliefDeliveredTotal > 0 || ca.LevyReliefTotal > 0;
        if (lastDecision is not null && lastDecision.Tick == state.Tick - 1)
        {
            leaveProb = lastDecision.Decision switch
            {
                LordDecisionType.Reject => cfg.LeaveProbOnRejection,
                LordDecisionType.Defer => cfg.LeaveProbOnDefer,
                LordDecisionType.CannotExecute => cfg.LeaveProbOnRejection * 0.6,
                _ => cfg.LeaveProbPerTickCalm * 0.5,
            };
        }
        if (madeProgress) leaveProb *= 0.5;

        foreach (var g in state.Cohorts.Where(c => c.CaId == ca.CaId && c.PopulationCount > 0).ToList())
        {
            int leavers = state.Rng.Binomial(g.PopulationCount, Math.Clamp(leaveProb, 0, 1));
            if (leavers <= 0) continue;
            ReturnMembers(state, ca, g, leavers, $"退出 CA {ca.CaId}（概率 {leaveProb:F2}）");
            ca.AddHistory(state.Tick, $"{leavers} 人退出（概率 {leaveProb:F2}），回归来源子组。");
        }

        // 2) 加入：组织者继续联络有意愿的子组（联络上限内的前 N 个），成员整块并入
        int joinersTotal = ContactAndJoin(state, ca, intents, organizer);

        // 3) 协调强度：达到法定人数才累积，速率受组织者能力加成（组织者现实地决定协调效率）
        if (ca.ParticipantCount >= cfg.MinParticipants)
        {
            double capability = organizer?.CoordinationCapability ?? state.Config.Organizer.CapabilityMin;
            ca.CoordinationStrength += cfg.StrengthGainPerTickWithQuorum * (0.5 + capability);
        }

        // 4) 生命周期推进
        if (ca.Status == CaStatus.Forming && ca.CoordinationStrength >= cfg.CoordinationThreshold)
        {
            ca.Status = CaStatus.Active;
            BeginAction(state, ca, organizer);
        }
        else if (ca.Status == CaStatus.Paused && ca.DeferUntilTick is int until && state.Tick >= until)
        {
            ca.Status = CaStatus.Active;
            ca.DeferUntilTick = null;
            ca.CurrentAction = $"期限已到，再次向领主陈情（{ModelNames.DisplayName(ca.Objective)}）";
            ca.AddHistory(state.Tick, "延期期满，重新陈情。");
        }

        CheckCompletion(state, ca);

        // 5) 解散判定：人数跌破下限或长期无实质行动
        bool activityThisTick = joinersTotal > 0 || madeProgress || ca.PetitionSubmittedTick == state.Tick;
        if (activityThisTick) ca.TicksWithoutAction = 0;
        else ca.TicksWithoutAction += 1;

        if (ca.Status is CaStatus.Forming or CaStatus.Active or CaStatus.Paused)
        {
            if (ca.ParticipantCount < cfg.DissolveFloor)
                Dissolve(state, ca, $"参与人数 {ca.ParticipantCount} 跌破下限 {cfg.DissolveFloor}");
            else if (ca.TicksWithoutAction > cfg.AbandonAfterTicksWithoutAction)
                Dissolve(state, ca, $"连续 {ca.TicksWithoutAction} Tick 无实质行动，放弃");
        }
    }

    /// <summary>
    /// 七步之⑤：组织者实际联络。从未联络过且有本目标意向的来源子组中，
    /// 按意向人数降序（稳定排序）建立联系并接纳加入。每 Tick 联络数受 ContactCohortsPerTick
    /// 与 SocialConnections 限制；有组织者时另受其覆盖率换算的累计上限约束
    /// （按组织者整个模拟期间累计，跨 CA 不重置；无效联络对象不消耗名额）。
    /// 联络动作记录进 CA 历史与结构事件 —— 协调是逐子组建立的真实过程。
    /// </summary>
    private static int ContactAndJoin(SimState state, CollectiveActor ca, TickIntents intents, Organizer? organizer)
    {
        var cfg = state.Config.Organizer;
        int budget;
        if (organizer is null)
        {
            // 无组织者：保持 V0.2 行为（每 Tick 配额），不受任何覆盖率约束
            budget = cfg.ContactCohortsPerTick;
        }
        else
        {
            // 覆盖上限按组织者整个模拟期间累计记账（跨其先后牵头的所有 CA），不是每 Tick 重置的配额
            int eligibleCount = state.Cohorts.Count(c => !c.IsCaParticipant && c.RegionId == ca.RegionId && c.PopulationCount > 0);
            int coverageBase = organizer.SocialCoverageBaseCohortCount ?? eligibleCount;
            int reachLimit = SocialCoverageModel.ReachCount(coverageBase, organizer.SocialCoverageRate);
            int remainingReach = Math.Max(0, reachLimit - organizer.CumulativeContactedCohortIds.Count);
            budget = organizer.Available
                ? Math.Min(cfg.ContactCohortsPerTick, Math.Min(organizer.SocialConnections, remainingReach))
                : Math.Min(cfg.ContactCohortsPerTick, remainingReach); // 组织者退出后 CA 靠既有联系维持
        }

        var willing = WillingCohorts(state, intents, ca.Objective)
            .Where(kv => !ca.ContactedCohortIds.Contains(kv.Key, StringComparer.Ordinal))
            .OrderByDescending(kv => kv.Value)
            .ThenBy(kv => kv.Key, StringComparer.Ordinal)
            .ToList();

        int joinersTotal = 0;
        foreach (var (originId, willingCount) in willing)
        {
            if (budget <= 0) break;
            var origin = state.FindCohort(state.ResolveLineage(originId))
                         ?? state.FindCohort(originId);
            if (origin is null || origin.PopulationCount <= 0 || origin.IsCaParticipant)
                continue; // 无效联络对象：不记账、不消耗覆盖名额

            budget -= 1;
            ca.ContactedCohortIds.Add(originId);
            organizer?.CumulativeContactedCohortIds.Add(origin.CohortId); // 按实际联络的存活子组累计
            int joiners = Math.Min(willingCount, origin.PopulationCount);
            var to = state.GetOrCreateCaCohort(ca, origin);
            CohortOps.MoveMembers(origin, to, joiners, $"加入 CA {ca.CaId}");
            ca.ParticipantsByOriginCohort[originId] = ca.ParticipantsByOriginCohort.GetValueOrDefault(originId) + joiners;
            joinersTotal += joiners;
            state.RecordStructure(state.Tick, "CaContact",
                $"{ca.CaId} 联络子组 {originId}（意愿 {willingCount}），{joiners} 人加入",
                originId);
        }

        if (joinersTotal > 0)
        {
            ca.AddHistory(state.Tick, $"{joinersTotal} 人经组织者联络加入（本 Tick 请愿/集体行动者）。");
            ca.RefreshMembershipSnapshot(state);
        }
        return joinersTotal;
    }

    /// <summary>本目标下有参与意愿（请愿+集体行动）的来源子组 → 人数。</summary>
    internal static Dictionary<string, int> WillingCohorts(SimState state, TickIntents intents, CaObjectiveType objective)
    {
        var result = new Dictionary<string, int>(StringComparer.Ordinal);
        if (intents.PetitionChoosers.TryGetValue(objective, out var petitions))
            foreach (var (cohortId, n) in petitions)
                result[cohortId] = result.GetValueOrDefault(cohortId) + n;
        if (intents.CollectiveChoosers.TryGetValue(objective, out var collectives))
            foreach (var (cohortId, n) in collectives)
                result[cohortId] = result.GetValueOrDefault(cohortId) + n;
        return result;
    }

    /// <summary>转活跃：发出第一次集体行动；集体施压对领主关系造成代价。</summary>
    private static void BeginAction(SimState state, CollectiveActor ca, Organizer? organizer)
    {
        ca.CurrentAction = ca.Objective switch
        {
            CaObjectiveType.FoodRelief => $"向领主递交请愿：共同要求粮食救济（{ca.ParticipantCount} 人）",
            CaObjectiveType.TaxReduction => $"向领主递交请愿：共同要求减免带征（{ca.ParticipantCount} 人）",
            CaObjectiveType.RefuseLevy => $"公开宣言：共同拒缴带征（{ca.ParticipantCount} 人）",
            CaObjectiveType.CollectiveMigration => $"组织集体迁徙（{ca.ParticipantCount} 人）",
            _ => ca.CurrentAction,
        };
        ca.PetitionSubmittedTick = state.Tick;
        ca.TicksWithoutAction = 0;
        ca.AddHistory(state.Tick, $"转入活跃并行动：{ca.CurrentAction}");

        double relationHit = -state.Config.Lord.RelationLossPerCollectiveAction
                             * Math.Min(3.0, ca.ParticipantCount / 100.0);
        if (relationHit < 0)
            state.Effects.Record(state.Tick, EffectSource.Ca, EffectKind.RelationDelta,
                "Lord", relationHit, $"CA {ca.CaId} 集体施压");
        if (organizer is not null)
            organizer.AddHistory(state.Tick, $"牵头 CA {ca.CaId} 转入活跃。");
    }

    // ============================================================ 新 CA 形成（七步判定）

    internal static void TryFormCa(SimState state, CaObjectiveType objective)
    {
        var cfg = state.Config;
        var oCfg = cfg.Organizer;
        var intents = state.Intents;

        // ①④ 共同诉求与参与意愿（原始意向池）
        int rawPool = intents.ObjectivePool(intents.PetitionChoosers, objective)
                      + intents.ObjectivePool(intents.CollectiveChoosers, objective);
        if (rawPool == 0)
        {
            if (AverageLoad(state) > 0.8)
                state.NoteOnce($"压力偏高但无人围绕“{ModelNames.DisplayName(objective)}”形成共同行动，未形成 CA（压力不直接生成 CA）。");
            return;
        }

        // ② 信息：相关子组须已获得足够信息（按子组信息判定，而非全村）
        var willing = WillingCohorts(state, intents, objective);
        var informedWilling = willing
            .Where(kv => state.FindCohort(kv.Key) is { } c && ObjectiveGateInformed(c, objective))
            .ToList();

        // 参与子组须有动员动因（挫败或带征怨气）—— 组织者也不能无中生有
        var withGrievance = informedWilling
            .Where(kv => state.FindCohort(kv.Key) is { } c && ActionSelectionPhase.HasMobilizationGrievance(state, c, objective))
            .ToList();

        // 法定人数按"知情且有真实动因"的参与池判定（任何意向总和都不算数）
        int pool = withGrievance.Sum(kv => kv.Value);
        if (pool < cfg.Ca.MinParticipants)
        {
            state.TickNotes.Add(
                $"{ModelNames.DisplayName(objective)}：意向 {rawPool} 人，其中知情且有真实动员动因的 {pool} 人 < 法定人数 {cfg.Ca.MinParticipants}，未形成 CA。");
            return;
        }

        // ③ 组织者发起：必须有具备能力、动机与可用性的组织者（任何阶层皆可）
        var leader = PickLeader(state, objective, withGrievance);
        if (leader is null)
        {
            state.TickNotes.Add(
                $"{ModelNames.DisplayName(objective)}：有 {pool} 人具备意向与动因，但暂无可用组织者发起协调（无组织者不成 CA），维持个体行动。");
            return;
        }

        // ⑤⑥⑦ 成立前置条件：首批至少有一个真实、有效且可联络的子组。
        // 覆盖余量或联系能力为 0 时，不创建空转 CA。
        if (!HasValidInitialContact(state, leader, withGrievance))
        {
            state.TickNotes.Add(
                $"{ModelNames.DisplayName(objective)}：组织者 {leader.OrganizerId} 没有剩余覆盖额度或有效首批联络对象，未形成 CA。");
            return;
        }

        // ⑤⑥⑦ 成立：组织者确立，进入酝酿（协调强度按组织者能力逐 Tick 积累）
        FormCa(state, objective, leader, withGrievance);
    }

    /// <summary>
    /// 新 CA 必须能在形成当 Tick 建立至少一条真实联系；没有首批有效联络时不创建空转 CA。
    /// 这里的预算计算与 FormCa 的首批联络保持一致。
    /// </summary>
    private static bool HasValidInitialContact(
        SimState state,
        Organizer leader,
        List<KeyValuePair<string, int>> withGrievance)
    {
        int eligibleCount = state.Cohorts.Count(c =>
            !c.IsCaParticipant && c.RegionId == leader.RegionId && c.PopulationCount > 0);
        int coverageBase = leader.SocialCoverageBaseCohortCount ?? eligibleCount;
        int reachLimit = SocialCoverageModel.ReachCount(coverageBase, leader.SocialCoverageRate);
        int remainingReach = Math.Max(0, reachLimit - leader.CumulativeContactedCohortIds.Count);
        int budget = Math.Min(
            state.Config.Organizer.ContactCohortsPerTick,
            Math.Min(leader.SocialConnections, remainingReach));
        if (budget <= 0) return false;

        return withGrievance
            .OrderByDescending(kv => kv.Value)
            .ThenBy(kv => kv.Key, StringComparer.Ordinal)
            .Any(kv =>
            {
                var origin = state.FindCohort(kv.Key);
                return origin is not null
                       && origin.RegionId == leader.RegionId
                       && origin.PopulationCount > 0
                       && !origin.IsCaParticipant
                       && !leader.CumulativeContactedCohortIds.Contains(origin.CohortId);
            });
    }

    /// <summary>② 的信息判定（供 TryFormCa 与测试使用）。</summary>
    internal static bool ObjectiveGateInformed(Cohort c, CaObjectiveType objective) => objective switch
    {
        CaObjectiveType.FoodRelief => c.GranaryKnown,
        CaObjectiveType.TaxReduction or CaObjectiveType.RefuseLevy => true, // 带征是公共布告
        CaObjectiveType.CollectiveMigration => c.NeighborKnown,
        _ => false,
    };

    /// <summary>
    /// ③ 挑选发起组织者：可用、能力 ≥ 牵头门槛、信息对口、动机达标；
    /// 同 Tick 多人候选时按（能力，id）稳定排序 —— 组织者之间是"谁先站出来"的确定秩序。
    /// </summary>
    internal static Organizer? PickLeader(SimState state, CaObjectiveType objective, List<KeyValuePair<string, int>> informedWilling)
    {
        var cfg = state.Config.Organizer;
        return state.Organizers
            .Where(o => o.Available && o.LeadingCaId is null && o.Motivation > cfg.MotivationFloor)
            .Where(o => o.CoordinationCapability >= cfg.CapabilityMinToLead)
            // 组织者必须自己掌握目标所需信息。参与子组知情不能自动转移给组织者；
            // 本实验尚未实现组织者与参与子组之间的消息传递，因此不在此处隐式推定已获知。
            .Where(o => objective != CaObjectiveType.FoodRelief || o.GranaryKnown)
            .OrderByDescending(o => o.CoordinationCapability)
            .ThenBy(o => o.OrganizerId, StringComparer.Ordinal)
            .FirstOrDefault();
    }

    private static void FormCa(SimState state, CaObjectiveType objective, Organizer leader,
        List<KeyValuePair<string, int>> withGrievance)
    {
        var cfg = state.Config;
        int nextId = state.Cas.Count + 1;
        var ca = new CollectiveActor
        {
            CaId = $"CA-{nextId}",
            Name = $"CA-{nextId}·{ModelNames.DisplayName(objective)}",
            RegionId = cfg.Scenario.RegionId,
            Objective = objective,
            OrganizerId = leader.OrganizerId,
            Coordinator = $"{leader.OrganizerId}（{ModelNames.DisplayName(leader.Stratum)}·{leader.OriginTag}）",
            CreatedTick = state.Tick,
        };
        state.Cas.Add(ca);
        leader.LeadingCaId = ca.CaId;
        leader.AddHistory(state.Tick, $"发起 CA {ca.CaId}（{ModelNames.DisplayName(objective)}）。");
        state.RecordStructure(state.Tick, "CaForm",
            $"{ca.CaId} 由组织者 {leader.OrganizerId}（{ModelNames.DisplayName(leader.Stratum)}·{leader.OriginTag}，能力 {leader.CoordinationCapability:F2}）发起",
            leader.SourceCohortId);

        // ⑤ 首批联络：意向最大的子组先建立联系并入伙（参与者整块分离；按意向人数降序）
        // 在首次有效联络前固定覆盖基数，避免 Cohort 转入 CA 后分母随联络行为本身缩小。
        // 后续 CA 复用同一基数；覆盖上限按组织者累计记账，跨其先后牵头的所有 CA。
        int eligibleCount = state.Cohorts.Count(c => !c.IsCaParticipant && c.RegionId == leader.RegionId && c.PopulationCount > 0);
        int coverageBase = leader.SocialCoverageBaseCohortCount ?? eligibleCount;
        leader.SocialCoverageBaseCohortCount = coverageBase;
        int reachLimit = SocialCoverageModel.ReachCount(coverageBase, leader.SocialCoverageRate);
        int remainingReach = Math.Max(0, reachLimit - leader.CumulativeContactedCohortIds.Count);
        int budget = Math.Min(cfg.Organizer.ContactCohortsPerTick, Math.Min(leader.SocialConnections, remainingReach));
        foreach (var (originId, willingCount) in withGrievance
                     .OrderByDescending(kv => kv.Value)
                     .ThenBy(kv => kv.Key, StringComparer.Ordinal)
                     .ToList())
        {
            if (budget <= 0) break;
            var origin = state.FindCohort(originId);
            if (origin is null || origin.RegionId != leader.RegionId
                || origin.PopulationCount <= 0 || origin.IsCaParticipant
                || leader.CumulativeContactedCohortIds.Contains(origin.CohortId))
                continue;
            budget -= 1;
            ca.ContactedCohortIds.Add(originId);
            leader.CumulativeContactedCohortIds.Add(origin.CohortId);
            int n = Math.Min(willingCount, origin.PopulationCount);
            var to = state.GetOrCreateCaCohort(ca, origin);
            CohortOps.MoveMembers(origin, to, n, $"参与形成 {ca.CaId}");
            ca.ParticipantsByOriginCohort[originId] = n;
            state.RecordStructure(state.Tick, "CaContact",
                $"{ca.CaId} 联络子组 {originId}（意愿 {willingCount}），{n} 人加入", originId);
        }
        ca.RefreshMembershipSnapshot(state);

        ca.AddHistory(state.Tick,
            $"形成：{ca.ParticipantCount} 人（{StrataBreakdown(state, ca)}）围绕“{ModelNames.DisplayName(objective)}”形成共同目标；" +
            $"组织者 {leader.OrganizerId}（{ModelNames.DisplayName(leader.Stratum)}·{leader.OriginTag}）已联络 {ca.ContactedCohortIds.Count} 个子组。");
        state.TickNotes.Add(
            $"【CA 形成】{ca.Name}：{ca.ParticipantCount} 人（{StrataBreakdown(state, ca)}），组织者 {leader.OrganizerId}（{ModelNames.DisplayName(leader.Stratum)}·{leader.OriginTag}，能力 {leader.CoordinationCapability:F2}）。状态：酝酿（协调强度需达 {cfg.Ca.CoordinationThreshold}）。");
    }

    // ============================================================ 完成 / 解散 / 回归

    private static void CheckCompletion(SimState state, CollectiveActor ca)
    {
        var cfg = state.Config.Ca;
        if (ca.Status is not (CaStatus.Active or CaStatus.Paused or CaStatus.Forming)) return;

        bool objectiveMet = ca.Objective switch
        {
            // 救济：承诺足额送达 + 当日短缺收敛 + 安全垫恢复 + 参与者压力实质缓解（V0.2 双信号）
            CaObjectiveType.FoodRelief => ca.PromisedReliefTotal > 0
                                          && ca.ReliefDeliveredTotal >= ca.PromisedReliefTotal - 0.5
                                          && state.World.DailyShortfall <= cfg.CompleteShortfallThreshold
                                          && state.World.ReserveCushion >= cfg.CompleteCushionThresholdDays
                                          && ParticipantAverageLoad(state, ca) <= cfg.CompletePressureLoadThreshold,
            CaObjectiveType.TaxReduction or CaObjectiveType.RefuseLevy => ca.LevyReliefTotal > 0,
            CaObjectiveType.CollectiveMigration => ca.ParticipantCount == 0
                                                   && ca.ActionHistory.Any(h => h.Entry.Contains("迁出")),
            _ => false,
        };
        if (!objectiveMet) return;

        Complete(state, ca);
    }

    private static void Complete(SimState state, CollectiveActor ca)
    {
        ca.Status = CaStatus.Completed;
        ca.CompletedTick = state.Tick;
        ca.CurrentAction = "目标达成，行动结束";
        ca.AddHistory(state.Tick, $"目标达成，CA 完成（参与 {ca.ParticipantCount} 人）。");
        ReturnAllParticipants(state, ca, $"目标达成（{ca.CaId} 完成）");
        if (ca.Objective == CaObjectiveType.FoodRelief)
            state.LastReliefCompletedTick = state.Tick;
        ReleaseOrganizer(state, ca);
        state.TickNotes.Add($"【CA 完成】{ca.Name} 于第 {state.Tick} 天完成目标并解散归组。");
    }

    private static void Dissolve(SimState state, CollectiveActor ca, string reason)
    {
        ca.Status = CaStatus.Dissolved;
        ca.DissolvedTick = state.Tick;
        ca.CurrentAction = $"解散（{reason}）";
        ca.AddHistory(state.Tick, $"解散：{reason}。");
        ReturnAllParticipants(state, ca, $"回归（{ca.CaId} 解散：{reason}）");
        ReleaseOrganizer(state, ca);
        state.TickNotes.Add($"【CA 解散】{ca.Name}：{reason}。");
    }

    private static void ReleaseOrganizer(SimState state, CollectiveActor ca)
    {
        var organizer = state.Organizers.FirstOrDefault(o => o.OrganizerId == ca.OrganizerId);
        if (organizer?.LeadingCaId == ca.CaId)
        {
            organizer.LeadingCaId = null;
            organizer.AddHistory(state.Tick, $"CA {ca.CaId} 收尾，组织者身份释放。");
        }
    }

    /// <summary>
    /// 参与者按来源子组谱系回归（§九.3：退出必须恢复原始子组状态）。
    /// 来源子组若已合并，解析到存活子组；状态（压力/记忆）随人移动。
    /// 空 CA 子组保留（计数 0）：本 Tick 早前阶段可能已有待结算效果指向它们。
    /// </summary>
    private static void ReturnAllParticipants(SimState state, CollectiveActor ca, string reason)
    {
        foreach (var g in state.Cohorts.Where(c => c.CaId == ca.CaId && c.PopulationCount > 0).ToList())
        {
            ReturnMembers(state, ca, g, g.PopulationCount, reason);
        }
    }

    /// <summary>把 CA 参与子组的成员送回来源子组（经谱系解析），并同步来源账。</summary>
    private static void ReturnMembers(SimState state, CollectiveActor ca, Cohort participantCohort, int count, string reason)
    {
        var originId = participantCohort.OriginCohortId
                       ?? throw new SimValidationException($"CA 参与子组 {participantCohort.CohortId} 缺少来源标记");
        var resolvedId = state.ResolveLineage(originId);
        var target = state.FindCohort(resolvedId);
        if (target is null || target.IsCaParticipant)
        {
            // 来源子组整体消亡（例如全体迁出）：回落到同阶层任一存活普通子组；没有则按台账迁出处理
            target = state.Cohorts.FirstOrDefault(c => !c.IsCaParticipant && c.Stratum == participantCohort.Stratum && c.PopulationCount > 0);
            if (target is null)
            {
                // 人口不能凭空消失 —— 无处回归属于模型约束破坏，抛错交由设计修正
                throw new SimValidationException($"[Tick {state.Tick}] CA 回归无目标子组：{participantCohort.CohortId} → {resolvedId}（来源子组消亡且同阶层无存活普通子组）");
            }
        }
        count = Math.Min(count, participantCohort.PopulationCount);
        CohortOps.MoveMembers(participantCohort, target, count, reason);
        ca.ParticipantsByOriginCohort[originId] = Math.Max(0,
            ca.ParticipantsByOriginCohort.GetValueOrDefault(originId) - count);
    }

    // ============================================================ 小工具

    internal static double AverageLoad(SimState state)
    {
        int pop = 0; double weighted = 0;
        foreach (var c in state.Cohorts.Where(c => !c.IsCaParticipant))
        {
            weighted += c.Load * c.PopulationCount;
            pop += c.PopulationCount;
        }
        return pop > 0 ? weighted / pop : 0;
    }

    internal static double ParticipantAverageLoad(SimState state, CollectiveActor ca)
    {
        var groups = state.Cohorts.Where(c => c.CaId == ca.CaId && c.PopulationCount > 0).ToList();
        if (groups.Count == 0) return 0;
        return groups.Sum(c => c.Load * c.PopulationCount) / groups.Sum(c => c.PopulationCount);
    }

    internal static string StrataBreakdown(SimState state, CollectiveActor ca)
        => string.Join("、", ca.ParticipantsByOriginCohort
            .Where(kv => kv.Value > 0)
            .GroupBy(kv => SimState.StratumKey(FindStratum(state, kv.Key)))
            .Select(g => $"{ModelNames.DisplayName(SimState.ParseStratum(g.Key))} {g.Sum(kv => kv.Value)}"));

    private static SocialStratum FindStratum(SimState state, string cohortId)
        => state.FindCohort(cohortId)?.Stratum
           ?? state.FindCohort(state.ResolveLineage(cohortId))?.Stratum
           ?? throw new SimValidationException($"无法确定子组 {cohortId} 的阶层");
}
