using MonsterV2.SocialSim.Engine;
using MonsterV2.SocialSim.Model;

namespace MonsterV2.SocialSim.Phases;

/// <summary>
/// 阶段 6：Political Response —— 领主（独立主体）对诉求的裁决与执行。
/// 硬规则：决定 ≠ 执行。同意发放但道路中断/库存不足时，实际送达为 0，
/// 村民不会有任何变化；只有真正送达的救济才进入世界状态、登记子组受援记忆，
/// 再经由 Assessment 转化为压力变化。
/// </summary>
public static class PoliticalResponsePhase
{
    public static void Run(SimState state)
    {
        RespondToInformalHelp(state);
        ContinueScheduledDeliveries(state);
        HandleLevyDueDay(state);
        DecidePendingPetitions(state);
    }

    // —— 零散求助的小额救济（无组织形式，规模小） ——

    private static void RespondToInformalHelp(SimState state)
    {
        var cfg = state.Config.Lord;
        if (state.PendingHelpRequests <= 0) return;

        if (!state.World.RoadPassable)
        {
            state.TickNotes.Add("道路中断，零散求助无法送达领主。");
            return;
        }
        state.HelpRequestsReachedLord = true;

        double available = state.Lord.GranaryFood - cfg.GranaryReserveFloor;
        double quota = Math.Min(cfg.SeekHelpReliefCapacityPerTick, Math.Max(0, available));
        double relief = Math.Min(state.PendingHelpRequests * cfg.SeekHelpSmallReliefPerRequest, quota);
        if (relief <= 0) return;

        Deliver(state, caId: null, caName: "零散求助", relief, state.Tick,
            $"零散求助 {state.PendingHelpRequests} 人，小额发放 {relief:F0}（无组织，规模有限）");
    }

    // —— 已承诺救济的逐日运输（决定只产生承诺；每天按运输能力实际起运） ——

    private static void ContinueScheduledDeliveries(SimState state)
    {
        var cfg = state.Config.Lord;
        foreach (var r in state.PoliticalResponses.Where(r =>
                     r.Objective == CaObjectiveType.FoodRelief && r.Delivered < r.Promised).ToList())
        {
            double remaining = r.Promised - r.Delivered;
            double transport = state.World.RoadPassable ? cfg.TransportCapacityPerDay : 0;
            double granaryAvailable = Math.Max(0, state.Lord.GranaryFood - cfg.GranaryReserveFloor);
            double deliver = Math.Min(remaining, Math.Min(transport, granaryAvailable));
            if (deliver <= 0)
            {
                if (state.World.RoadPassable && granaryAvailable <= 0)
                {
                    // 粮仓见底：领主只能把承诺修订为实际可送达之数（决定可以反悔，事实不能造假）
                    var ca = state.Cas.FirstOrDefault(c => c.CaId == r.CaId);
                    if (ca is not null)
                    {
                        ca.PromisedReliefTotal = Math.Max(0, ca.PromisedReliefTotal - remaining);
                        ca.AddHistory(state.Tick,
                            $"领主库存见底，救济承诺由 {r.Promised:F0} 修订为实际可送达 {r.Delivered:F0}。");
                    }
                    state.TickNotes.Add($"【承诺修订】{r.CaName}：粮仓见底，承诺由 {r.Promised:F0} 修订为 {r.Delivered:F0}（实际送达为准）。");
                    r.Promised = r.Delivered;
                }
                else
                {
                    state.TickNotes.Add(!state.World.RoadPassable
                        ? $"【执行受阻】{r.CaName} 的救济承诺（余 {remaining:F0}）因道路中断无法起运 —— 同意不等于送达。"
                        : $"【执行受阻】{r.CaName} 的救济承诺（余 {remaining:F0}）因粮仓不足无法起运。");
                }
                continue;
            }
            Deliver(state, r.CaId, r.CaName, deliver, state.Tick, $"救济承诺继续运输 {deliver:F0} / 余 {remaining:F0}");
            r.Delivered += deliver; // 累计进响应记录：承诺 vs 已送达必须可对账
        }
    }

    // —— 带征征收（当前利益事件的客观一侧） ——

    private static void HandleLevyDueDay(SimState state)
    {
        var cfg = state.Config;
        if (state.World.Tick != cfg.Levy.DueDay) return;

        double totalPaid = 0;
        foreach (var c in state.Cohorts.Where(c => c.PopulationCount > 0))
        {
            double perCapita = cfg.Levy.PerCapita.GetValueOrDefault(SimState.StratumKey(c.Stratum));
            double pay = c.PopulationCount * perCapita;
            if (pay <= 0) continue;
            totalPaid += pay;
            state.Effects.Record(state.Tick, EffectSource.Event, EffectKind.ResourceDelta,
                c.CohortId, -pay, $"{cfg.Levy.Name}征收");
            state.Effects.Record(state.Tick, EffectSource.Event, EffectKind.PressureDelta,
                c.CohortId, LevyPressureFor(cfg, c.Stratum), $"{cfg.Levy.Name}怨气");
        }
        double lordTake = totalPaid * cfg.Levy.CollectionRate;
        state.Effects.Record(state.Tick, EffectSource.Event, EffectKind.LordResourceDelta,
            "Lord", lordTake, $"{cfg.Levy.Name}入库（征收率 {cfg.Levy.CollectionRate:P0}）");
        state.Effects.Record(state.Tick, EffectSource.Event, EffectKind.RelationDelta,
            "Lord", -1.0, "灾年带征引怨");
        state.LevyGrievance = 1.0;
        state.TickNotes.Add($"【带征】{cfg.Levy.Name}共征 {totalPaid:F0}，领主入库 {lordTake:F0}。村民怨气上升，减免赋税成为可讨论的共同议题。");
    }

    private static double LevyPressureFor(Config.SimConfig cfg, SocialStratum st) => st switch
    {
        SocialStratum.RichFarmer => cfg.Pressure.LevyPressureRich,
        SocialStratum.CommonFarmer => cfg.Pressure.LevyPressureCommon,
        SocialStratum.PoorFarmer => cfg.Pressure.LevyPressurePoor,
        _ => 0,
    };

    // —— 请愿裁决 ——

    private static void DecidePendingPetitions(SimState state)
    {
        foreach (var ca in state.Cas.Where(c =>
                     c.Status == CaStatus.Active &&
                     c.PetitionSubmittedTick is not null &&
                     c.Objective is CaObjectiveType.FoodRelief or CaObjectiveType.TaxReduction).ToList())
        {
            var lastResponse = state.PoliticalResponses.LastOrDefault(r => r.CaId == ca.CaId);
            if (lastResponse is not null)
            {
                if (lastResponse.Decision != LordDecisionType.Defer) continue;
                if (ca.DeferUntilTick is int until && state.Tick < until) continue;
                if (lastResponse.Tick == state.Tick) continue;
            }

            Decide(state, ca);
        }
    }

    private static void Decide(SimState state, CollectiveActor ca)
    {
        var cfg = state.Config.Lord;
        double relation = state.Lord.RelationToVillagers;

        PoliticalResponse response;
        if (ca.Objective == CaObjectiveType.FoodRelief)
        {
            // CA 的共同诉求按"3 天口粮窗口"估算申请量
            double requested = Math.Ceiling(state.World.DailyShortfall *
                                             state.Cohorts.Sum(c => c.PopulationCount) *
                                             state.Config.Village.DailyFoodNeedPerCapita * 3);
            response = DecideFoodRelief(state, ca, requested, relation);
        }
        else
        {
            response = DecideLevyDemand(state, ca, relation);
        }

        state.PoliticalResponses.Add(response);
        ca.LastDecisionTick = state.Tick;
        if (ca.Objective == CaObjectiveType.FoodRelief && response.Promised > 0)
            ca.PromisedReliefTotal += response.Promised;
        ca.AddHistory(state.Tick,
            $"领主{ModelNames.DisplayName(response.Decision)}：{response.DecisionReason}（承诺 {response.Promised:F0}，当日实际送达 {response.Delivered:F0}）");

        if (response.Decision == LordDecisionType.Defer)
        {
            ca.DeferUntilTick = response.DeferUntilTick;
            ca.Status = CaStatus.Paused;
            ca.CurrentAction = $"等待领主第 {response.DeferUntilTick} 天答复";
        }
        if (ca.Objective is CaObjectiveType.TaxReduction or CaObjectiveType.RefuseLevy)
        {
            ca.LevyReliefTotal = response.Delivered; // 减免当场退还、即时生效（无需运输）
        }
    }

    private static PoliticalResponse DecideFoodRelief(SimState state, CollectiveActor ca, double requested, double relation)
    {
        var cfg = state.Config.Lord;
        double available = Math.Max(0, state.Lord.GranaryFood - cfg.GranaryReserveFloor);
        var participants = ca.ParticipantCount;

        var response = BaseResponse(state, ca, requested);

        if (requested <= 0)
        {
            response.Decision = LordDecisionType.Reject;
            response.Promised = 0;
            response.DecisionReason = "村庄当日口粮无缺，驳回请愿";
        }
        else if (relation < cfg.AcceptRelationThreshold - 20)
        {
            response.Decision = LordDecisionType.Reject;
            response.DecisionReason = $"与村民关系恶劣({relation:F0})，认定灾情被夸大";
            response.Promised = 0;
            state.Effects.Record(state.Tick, EffectSource.Lord, EffectKind.RelationDelta,
                "Lord", -cfg.RelationLossPerRejection, $"拒绝 {ca.CaId} 请愿");
        }
        else if (available <= 0)
        {
            response.Decision = LordDecisionType.CannotExecute;
            response.DecisionReason = "粮仓仅够保底储备，无粮可放";
            response.Promised = 0;
        }
        else if (relation >= cfg.AcceptRelationThreshold && available >= requested)
        {
            response.Decision = LordDecisionType.Accept;
            response.Promised = requested;
            response.DecisionReason = $"关系尚可({relation:F0})且粮仓可支({available:F0})，全额批准（申请 {requested:F0}）";
        }
        else if (relation < cfg.AcceptRelationThreshold && available < requested)
        {
            response.Decision = LordDecisionType.Defer;
            response.Promised = 0;
            response.DeferUntilTick = state.Tick + cfg.DeferTicks;
            response.DecisionReason = $"关系一般({relation:F0})且申请 {requested:F0} 超出可支 {available:F0}，核灾后再议";
        }
        else
        {
            response.Decision = LordDecisionType.PartialAccept;
            response.Promised = Math.Floor(Math.Min(requested * cfg.PartialReliefRatioWhenStressed, available));
            response.DecisionReason = relation >= cfg.AcceptRelationThreshold
                ? $"粮仓吃紧(可支 {available:F0} < 申请 {requested:F0})，先批可支部分"
                : $"关系一般({relation:F0})，酌情先批 {response.Promised:F0}";
        }

        response.ParticipantCount = participants;
        int villagePopNow = state.Cohorts.Sum(c => c.PopulationCount);
        response.ImpactNote = villagePopNow > 0
            ? $"参与率 {participants / (double)villagePopNow:P1}"
            : "";

        if (response.Promised > 0)
        {
            double transport = state.World.RoadPassable ? cfg.TransportCapacityPerDay : 0;
            double deliver = Math.Min(response.Promised, Math.Min(transport, available));
            if (deliver > 0)
            {
                Deliver(state, ca.CaId, ca.Name, deliver, state.Tick, "决定当日首批起运");
                response.Delivered += deliver;
            }
            else
            {
                response.ImpactNote += "；当日未能起运（" + (!state.World.RoadPassable ? "道路中断" : "库存不足") + "）";
            }
        }
        return response;
    }

    private static PoliticalResponse DecideLevyDemand(SimState state, CollectiveActor ca, double relation)
    {
        var lord = state.Config.Lord;
        int villagePop = Math.Max(1, state.Cohorts.Sum(c => c.PopulationCount));

        var priorConcession = state.PoliticalResponses.Any(r =>
            r.Objective is CaObjectiveType.TaxReduction or CaObjectiveType.RefuseLevy && r.Promised > 0);

        var response = BaseResponse(state, ca, 0);

        double participation = ca.ParticipantCount / (double)villagePop;
        if (priorConcession)
        {
            double levyPool = state.Lord.Resources * 0.25;
            response.Decision = LordDecisionType.PartialAccept;
            response.Promised = levyPool;
            response.Delivered = levyPool;
            response.DecisionReason = "已有减免先例，维持一致";
            state.Effects.Record(state.Tick, EffectSource.Lord, EffectKind.LordResourceDelta,
                "Lord", -levyPool, $"减免 {ca.CaId} 带征退还");
            RefundLevy(state, levyPool);
        }
        else if (!state.PoliticalResponses.Any(r => r.CaId == ca.CaId))
        {
            response.Decision = LordDecisionType.Defer;
            response.Promised = 0;
            response.DeferUntilTick = state.Tick + lord.DeferTicks;
            response.DecisionReason = "带征已解入库，需呈报上峰再定";
        }
        else if (participation >= lord.LevyConcedeParticipationThreshold && relation >= lord.AcceptRelationThreshold)
        {
            double levyPool = state.Lord.Resources * 0.25;
            response.Decision = LordDecisionType.PartialAccept;
            response.Promised = levyPool;
            response.Delivered = levyPool; // 减免当场退还、即时生效（无需运输）
            response.DecisionReason = $"参与者众({participation:P0})且关系尚可({relation:F0})，退还部分带征以安民";
            state.Effects.Record(state.Tick, EffectSource.Lord, EffectKind.LordResourceDelta,
                "Lord", -levyPool, $"减免 {ca.CaId} 带征退还");
            RefundLevy(state, levyPool);
            state.Effects.Record(state.Tick, EffectSource.Lord, EffectKind.RelationDelta,
                "Lord", +2.0, "减免带征安民");
            state.LevyGrievance = 0; // 带征争议了结
            state.TickNotes.Add("带征退还到位，带征怨气平息。");
        }
        else
        {
            response.Decision = LordDecisionType.Reject;
            response.Promised = 0;
            response.DecisionReason = participation < lord.LevyConcedeParticipationThreshold
                ? $"参与仅 {participation:P0}，不成声势，驳回"
                : $"关系恶劣({relation:F0})，强行催征";
            state.Effects.Record(state.Tick, EffectSource.Lord, EffectKind.RelationDelta,
                "Lord", -lord.RelationLossPerRejection, $"驳回 {ca.CaId}");
        }

        response.ParticipantCount = ca.ParticipantCount;
        response.ImpactNote = $"参与率 {participation:P1}";
        return response;
    }

    /// <summary>按各子组缴税额占比把退还资源发回各子组。</summary>
    private static void RefundLevy(SimState state, double pool)
    {
        var cfg = state.Config;
        double totalWeight = state.Cohorts.Where(c => c.PopulationCount > 0).Sum(c =>
            c.PopulationCount * cfg.Levy.PerCapita.GetValueOrDefault(SimState.StratumKey(c.Stratum)));
        if (totalWeight <= 0) return;
        foreach (var c in state.Cohorts.Where(c => c.PopulationCount > 0))
        {
            double weight = c.PopulationCount * cfg.Levy.PerCapita.GetValueOrDefault(SimState.StratumKey(c.Stratum));
            double share = pool * weight / totalWeight;
            state.Effects.Record(state.Tick, EffectSource.Lord, EffectKind.ResourceDelta,
                c.CohortId, share, "带征减免退还");
        }
    }

    // —— 执行：真正把粮食从粮仓送进村庄 ——

    private static void Deliver(SimState state, string? caId, string caName, double amount, int tick, string note)
    {
        var cfg = state.Config.Lord;
        amount = Math.Min(amount, Math.Max(0, state.Lord.GranaryFood - cfg.GranaryReserveFloor));
        if (amount <= 0) return;

        state.Effects.Record(tick, EffectSource.Lord, EffectKind.LordGranaryDelta, "Lord", -amount,
            $"{caName} 实际起运（{note}）");
        state.Effects.Record(tick, EffectSource.Lord, EffectKind.WorldFoodDelta, "World", amount,
            $"{caName} 救济送达入村 —— 只有这一步才改变村民客观生存条件");
        state.Effects.Record(tick, EffectSource.Lord, EffectKind.RelationDelta, "Lord",
            cfg.RelationGainPer100FoodDelivered * amount / 100.0, "救济送达提升声望");

        // —— 送达的救济按承压人口分配压力缓解；受援子组登记救济记忆（挫败感归零的依据） ——
        var needy = state.Cohorts
            .Where(c => c.PopulationCount > 0 && c.Load > 0.30)
            .OrderByDescending(c => c.Load)
            .ThenBy(c => c.CohortId, StringComparer.Ordinal)
            .ToList();
        double weightSum = needy.Sum(c => (double)c.PopulationCount * c.Load);
        if (weightSum > 0)
        {
            foreach (var c in needy)
            {
                double share = amount * (c.PopulationCount * c.Load) / weightSum;
                double perCapitaFood = share / c.PopulationCount;
                state.Effects.Record(tick, EffectSource.Lord, EffectKind.PressureDelta,
                    c.CohortId, -state.Config.Pressure.ReliefPressureReliefPerFood * perCapitaFood,
                    "救济送达缓解生存压力（按承压比例分配）");
            }
            // 记忆：只有人均拿到有意义份额（≥0.1 人日）的子组登记"本 Tick 受援"
            foreach (var c in needy)
            {
                double share = amount * (c.PopulationCount * c.Load) / weightSum;
                if (share / c.PopulationCount >= 0.10)
                    c.LastReliefTick = tick;
            }
        }

        var ca = caId is null ? null : state.Cas.FirstOrDefault(c => c.CaId == caId);
        if (ca is not null)
        {
            ca.ReliefDeliveredTotal += amount;
            ca.AddHistory(tick, $"实际送达 {amount:F0}（累计 {ca.ReliefDeliveredTotal:F0}）。");
        }
        state.TickNotes.Add($"【执行】{caName}：粮食 {amount:F0} 实际送达村庄。");
        state.ReliefEverDelivered = true;
    }

    private static PoliticalResponse BaseResponse(SimState state, CollectiveActor ca, double requested) => new()
    {
        Tick = state.Tick,
        CaId = ca.CaId,
        CaName = ca.Name,
        Objective = ca.Objective,
        ParticipantCount = ca.ParticipantCount,
        Promised = requested,
    };
}
