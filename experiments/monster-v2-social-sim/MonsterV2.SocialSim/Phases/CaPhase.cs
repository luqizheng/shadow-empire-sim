using MonsterV2.SocialSim.Engine;
using MonsterV2.SocialSim.Model;

namespace MonsterV2.SocialSim.Phases;

/// <summary>
/// 阶段 5：CA Processing —— 集体行动主体的形成、加入/退出与生命周期。
/// 硬规则：
///  * CA 需要共同目标（本 Tick 围绕同一目标选择请愿/集体行动的人群）、
///    实际参与（人数 ≥ minParticipants）、协调机制（具备协调能力的发起者）三者齐备；
///  * 压力再高，只要没有共同目标与协调，就绝不生成 CA；
///  * 参与者整块从原聚合组分离进 CA 参与组（GroupOps.MoveMembers，移动而非复制），
///    任何时刻总人口守恒。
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
        foreach (var objective in ObjectiveOrder)
        {
            var ca = state.Cas.FirstOrDefault(c =>
                c.Objective == objective && c.Status is CaStatus.Forming or CaStatus.Active or CaStatus.Paused);
            if (ca is not null)
                ProcessExistingCa(state, ca);
            else
                TryFormCa(state, objective);
        }
    }

    // —— 已有 CA：退出、加入、协调强度、生命周期推进 ——

    private static void ProcessExistingCa(SimState state, CollectiveActor ca)
    {
        var cfg = state.Config.Ca;
        var intents = state.Intents;

        // 1) 退出：按最近一次领主决定与本 CA 势头决定退出概率（二项抽样）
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

        foreach (var g in state.Groups.Where(g => g.CaId == ca.CaId && g.PopulationCount > 0).ToList())
        {
            int leavers = state.Rng.Binomial(g.PopulationCount, Math.Clamp(leaveProb, 0, 1));
            if (leavers > 0)
            {
                GroupOps.MoveToNormalGroup(state, g, leavers, $"退出 CA {ca.CaId}");
                ca.ParticipantsByStratum[g.Stratum] -= leavers;
                ca.AddHistory(state.Tick, $"{leavers} 人退出（概率 {leaveProb:F2}），回归普通聚合。");
            }
        }

        // 2) 加入：本 Tick 围绕同一目标选择请愿/集体行动的人整块并入
        int joinersTotal = 0;
        foreach (var stratum in StrataInOrder(state))
        {
            int joiners = intents.GetParticipants(intents.PetitionChoosers, ca.Objective, stratum)
                          + intents.GetParticipants(intents.CollectiveChoosers, ca.Objective, stratum);
            if (joiners <= 0) continue;
            var from = state.FindGroup(SimState.NormalGroupId(stratum));
            if (from is null || from.PopulationCount <= 0) continue;
            joiners = Math.Min(joiners, from.PopulationCount);

            var to = state.GetOrCreateCaGroup(ca, stratum);
            GroupOps.MoveMembers(from, to, joiners, $"加入 CA {ca.CaId}");
            ca.ParticipantsByStratum[stratum] = ca.ParticipantsByStratum.GetValueOrDefault(stratum) + joiners;
            joinersTotal += joiners;
        }
        if (joinersTotal > 0)
            ca.AddHistory(state.Tick, $"{joinersTotal} 人加入（本 Tick 请愿/集体行动选择者）。");

        // 3) 协调强度：达到法定人数才累积；有具备协调能力的阶层参与则加速
        int pool = ca.ParticipantCount + joinersTotal;
        bool hasOrganizer = ca.ParticipantsByStratum.Any(kv =>
            kv.Value > 0 && state.Config.Strata[SimState.StratumKey(kv.Key)].CanCoordinate);
        if (ca.ParticipantCount >= cfg.MinParticipants)
        {
            ca.CoordinationStrength += cfg.StrengthGainPerTickWithQuorum + (hasOrganizer ? cfg.OrganizerBonus : 0);
        }

        // 4) 生命周期推进
        if (ca.Status == CaStatus.Forming && ca.CoordinationStrength >= cfg.CoordinationThreshold)
        {
            ca.Status = CaStatus.Active;
            BeginAction(state, ca);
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
        bool activityThisTick = joinersTotal > 0 || madeProgress
                                || (ca.PetitionSubmittedTick == state.Tick);
        if (activityThisTick) ca.TicksWithoutAction = 0;
        else ca.TicksWithoutAction += 1;

        if (ca.Status is CaStatus.Forming or CaStatus.Active or CaStatus.Paused)
        {
            if (ca.ParticipantCount < cfg.DissolveFloor)
            {
                Dissolve(state, ca, $"参与人数 {ca.ParticipantCount} 跌破下限 {cfg.DissolveFloor}");
            }
            else if (ca.TicksWithoutAction > cfg.AbandonAfterTicksWithoutAction)
            {
                Dissolve(state, ca, $"连续 {ca.TicksWithoutAction} Tick 无实质行动，放弃");
            }
        }
    }

    /// <summary>形成转入活跃：发出第一次集体行动（请愿 / 筹备迁徙 / 抗缴宣言）。</summary>
    private static void BeginAction(SimState state, CollectiveActor ca)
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

        // 集体施压对领主关系的代价（决定后续政治响应的输入之一）
        double relationHit = -state.Config.Lord.RelationLossPerCollectiveAction
                             * Math.Min(3.0, ca.ParticipantCount / 100.0);
        if (relationHit < 0)
            state.Effects.Record(state.Tick, EffectSource.Ca, EffectKind.RelationDelta,
                "Lord", relationHit, $"CA {ca.CaId} 集体施压");
    }

    // —— 新 CA 形成 ——

    internal static void TryFormCa(SimState state, CaObjectiveType objective)
    {
        var cfg = state.Config.Ca;
        var intents = state.Intents;

        foreach (var stratum in StrataInOrder(state))
        {
            int petition = intents.GetParticipants(intents.PetitionChoosers, objective, stratum);
            int collective = intents.GetParticipants(intents.CollectiveChoosers, objective, stratum);
            if (petition + collective > 0)
            {
                // 有意向但不足法定人数：只留观察备注
                int total = ObjectivePool(intents, objective);
                if (total < cfg.MinParticipants)
                {
                    state.TickNotes.Add(
                        $"{ModelNames.DisplayName(objective)}：共同意向 {total} 人，未达法定人数 {cfg.MinParticipants}，未形成 CA。");
                    return;
                }

                // 共同目标人数足够 —— 检查协调机制（具备协调能力的发起者）
                if (!state.Config.Strata[SimState.StratumKey(stratum)].CanCoordinate)
                    continue; // 该阶层无人可牵头，看其他阶层
                if (!ActionSelectionPhase.HasMobilizationGrievance(state, stratum, objective))
                {
                    state.TickNotes.Add(
                        $"{ModelNames.DisplayName(objective)}：有 {total} 人意向，但诉求尚未受挫（未见真实动员动因），维持个体行动。");
                    return;
                }

                FormCa(state, objective, stratum, total);
                return;
            }
        }

        // 完全没有意向 —— 什么都不发生（压力高本身不形成 CA；每目标只提示一次）
        if (ObjectivePool(intents, objective) == 0 && AverageLoad(state) > 0.8)
        {
            state.NoteOnce(
                $"压力偏高但无人围绕“{ModelNames.DisplayName(objective)}”形成共同行动，未形成 CA（压力不直接生成 CA）。");
        }
    }

    private static void FormCa(SimState state, CaObjectiveType objective, SocialStratum coordinatorStratum, int total)
    {
        var cfg = state.Config;
        int nextId = state.Cas.Count + 1;
        var ca = new CollectiveActor
        {
            CaId = $"CA-{nextId}",
            Name = $"CA-{nextId}·{ModelNames.DisplayName(objective)}",
            RegionId = state.Config.Scenario.RegionId,
            Objective = objective,
            CreatedTick = state.Tick,
            Coordinator = $"{cfg.Strata[SimState.StratumKey(coordinatorStratum)].DisplayName}代表",
        };
        state.Cas.Add(ca);
        ca.CoordinationStrength = 0;

        // 参与者整块从原聚合组分离（移动而非复制）
        var intents = state.Intents;
        foreach (var stratum in StrataInOrder(state))
        {
            int n = intents.GetParticipants(intents.PetitionChoosers, objective, stratum)
                    + intents.GetParticipants(intents.CollectiveChoosers, objective, stratum);
            if (n <= 0) continue;
            var from = state.FindGroup(SimState.NormalGroupId(stratum));
            if (from is null) continue;
            n = Math.Min(n, from.PopulationCount);
            var to = state.GetOrCreateCaGroup(ca, stratum);
            GroupOps.MoveMembers(from, to, n, $"参与形成 {ca.CaId}");
            ca.ParticipantsByStratum[stratum] = n;
        }

        ca.AddHistory(state.Tick,
            $"形成：{ca.ParticipantCount} 人围绕“{ModelNames.DisplayName(objective)}”形成共同目标与协调（发起者：{ca.Coordinator}）。");
        state.TickNotes.Add(
            $"【CA 形成】{ca.Name}：{ca.ParticipantCount} 人（{StrataBreakdown(ca)}），协调者 {ca.Coordinator}。状态：酝酿（协调强度需达 {cfg.Ca.CoordinationThreshold}）。");
    }

    // —— 完成 / 解散 ——

    private static void CheckCompletion(SimState state, CollectiveActor ca)
    {
        var cfg = state.Config.Ca;
        if (ca.Status is not (CaStatus.Active or CaStatus.Paused or CaStatus.Forming)) return;

        bool objectiveMet = ca.Objective switch
        {
            // 救济：领主承诺的救济已足额送达，且灾情缺口收敛、参与者压力实质缓解
            CaObjectiveType.FoodRelief => ca.PromisedReliefTotal > 0
                                          && ca.ReliefDeliveredTotal >= ca.PromisedReliefTotal - 0.5
                                          && state.World.LastDeficitRatio <= cfg.CompleteDeficitThreshold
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
        ReturnAllParticipants(state, ca);
        if (ca.Objective == CaObjectiveType.FoodRelief)
            state.LastReliefCompletedTick = state.Tick;
        state.TickNotes.Add($"【CA 完成】{ca.Name} 于第 {state.Tick} 天完成目标并解散归组。");
    }

    private static void Dissolve(SimState state, CollectiveActor ca, string reason)
    {
        ca.Status = CaStatus.Dissolved;
        ca.DissolvedTick = state.Tick;
        ca.CurrentAction = $"解散（{reason}）";
        ca.AddHistory(state.Tick, $"解散：{reason}。");
        ReturnAllParticipants(state, ca);
        state.TickNotes.Add($"【CA 解散】{ca.Name}：{reason}。");
    }

    /// <summary>
    /// 所有参与者按原阶层回归普通聚合组。
    /// 空 CA 参与组保留（计数为 0）：本 Tick 早前阶段可能已有待结算效果指向这些组，
    /// 移除会让统一结算悬空 —— 空组上的效果是无害的空操作。
    /// </summary>
    private static void ReturnAllParticipants(SimState state, CollectiveActor ca)
    {
        foreach (var g in state.Groups.Where(g => g.CaId == ca.CaId && g.PopulationCount > 0).ToList())
        {
            GroupOps.MoveToNormalGroup(state, g, g.PopulationCount, $"回归（{ca.CaId} {ca.Status}）");
            ca.ParticipantsByStratum[g.Stratum] = 0;
        }
    }

    // —— 小工具 ——

    internal static int ObjectivePool(TickIntents intents, CaObjectiveType objective)
        => (intents.PetitionChoosers.TryGetValue(objective, out var p) ? p.Values.Sum() : 0)
           + (intents.CollectiveChoosers.TryGetValue(objective, out var c) ? c.Values.Sum() : 0);

    private static double AverageLoad(SimState state)
    {
        int pop = 0; double weighted = 0;
        foreach (var g in state.Groups.Where(g => !g.IsCaParticipant))
        {
            weighted += g.Load * g.PopulationCount;
            pop += g.PopulationCount;
        }
        return pop > 0 ? weighted / pop : 0;
    }

    internal static double ParticipantAverageLoad(SimState state, CollectiveActor ca)
    {
        var groups = state.Groups.Where(g => g.CaId == ca.CaId && g.PopulationCount > 0).ToList();
        if (groups.Count == 0) return 0;
        return groups.Sum(g => g.Load * g.PopulationCount) / groups.Sum(g => g.PopulationCount);
    }

    private static string StrataBreakdown(CollectiveActor ca)
        => string.Join("、", ca.ParticipantsByStratum.Where(kv => kv.Value > 0)
            .Select(kv => $"{ModelNames.DisplayName(kv.Key)} {kv.Value}"));

    internal static List<SocialStratum> StrataInOrder(SimState state) => new()
    {
        SocialStratum.RichFarmer,
        SocialStratum.CommonFarmer,
        SocialStratum.PoorFarmer,
    };
}
