using MonsterV2.SocialSim.Model;
using MonsterV2.SocialSim.Reporting;

namespace MonsterV2.SocialSim.Phases;

/// <summary>
/// 阶段 10：Reporting —— 从已结算状态构建每日报告（展示层边界）。
/// 领域层不持有报告：报告由应用层（SimRunner）收集后交给控制台 / JSON 输出。
/// V0.2：人口按阶层汇总 + 子组明细 + 组织者状态。
/// </summary>
public static class ReportingPhase
{
    private const int MaxCohortRows = 12;

    /// <summary>构建本 Tick 报告并返回（不写入领域状态）。</summary>
    public static DailyReport Run(SimState state) => BuildReport(state);

    public static DailyReport BuildReport(SimState state)
    {
        var cfg = state.Config;
        var w = state.World;

        var report = new DailyReport
        {
            Tick = w.Tick,
            DateLabel = $"第 {w.Tick} 天",
            FoodReserve = w.FoodReserve,
            FoodProduction = w.LastFoodProduction,
            FoodConsumption = w.LastFoodConsumption,
            DeficitRatio = w.DailyShortfall,
            FieldHealth = w.FieldHealth,
            RoadPassable = w.RoadPassable,
            VillageStatus = w.Status switch
            {
                VillageStatus.Normal => "正常",
                VillageStatus.Strained => "紧张",
                _ => "危机",
            },
            ReserveDays = w.ReserveDays(TotalInVillage(state), cfg.Village.DailyFoodNeedPerCapita),
            LordGranary = state.Lord.GranaryFood,
            LordResources = state.Lord.Resources,
            LordRelation = state.Lord.RelationToVillagers,
            Notes = new List<string>(state.TickNotes),
        };

        // —— 人口按阶层汇总（普通子组 + CA 参与子组） ——
        foreach (var stratum in SimState.StrataInOrder())
        {
            var groups = state.Cohorts.Where(c => c.Stratum == stratum && c.PopulationCount > 0).ToList();
            if (groups.Count == 0) continue;
            int pop = groups.Sum(c => c.PopulationCount);

            var actions = new Dictionary<string, int>();
            int actionPeople = 0;
            double weightedPressure = 0;
            foreach (var c in groups)
            {
                weightedPressure += c.CurrentPressure * c.PopulationCount;
                foreach (var (action, n) in c.CurrentActions)
                {
                    actions[ModelNames.DisplayName(action)] = actions.GetValueOrDefault(ModelNames.DisplayName(action)) + n;
                    actionPeople += n;
                }
            }

            report.Strata.Add(new StratumReportRow
            {
                Stratum = cfg.Strata[SimState.StratumKey(stratum)].DisplayName,
                Population = pop,
                AvgPressure = pop > 0 ? weightedPressure / pop : 0,
                PressureCapacity = groups[0].PressureCapacity,
                Load = pop > 0 ? weightedPressure / pop / groups[0].PressureCapacity : 0,
                ResourcesPerCapita = pop > 0 ? groups.Sum(c => c.AvailableResources) / pop : 0,
                Actions = actions,
                ActionPeople = actionPeople,
                CohortCount = state.Cohorts.Count(c => c.Stratum == stratum && !c.IsCaParticipant && c.PopulationCount > 0),
            });
        }

        // —— 子组明细（普通子组按人数取前 N；CA 参与子组合计一行） ——
        var normalCohorts = state.Cohorts
            .Where(c => !c.IsCaParticipant && c.PopulationCount > 0)
            .OrderByDescending(c => c.PopulationCount)
            .ThenBy(c => c.CohortId, StringComparer.Ordinal)
            .ToList();
        report.NormalCohortCount = normalCohorts.Count;
        foreach (var c in normalCohorts.Take(MaxCohortRows))
        {
            report.Cohorts.Add(new CohortReportRow
            {
                CohortId = c.CohortId,
                Stratum = cfg.Strata[SimState.StratumKey(c.Stratum)].DisplayName,
                Tag = c.OriginTag,
                Population = c.PopulationCount,
                Pressure = c.CurrentPressure,
                Load = c.Load,
                ResourcesPerCapita = c.ResourcesPerCapita,
                Info = (c.GranaryKnown ? "粮✓" : "粮✗") + (c.NeighborKnown ? " 邻✓" : " 邻✗"),
                Memory = $"求{c.SeekHelpStreak} 挫{c.Frustration:F1}" + (c.LastReliefTick is int t ? $" 援@{t}" : ""),
                Actions = DescribeActions(c),
                IsCaParticipant = false,
            });
        }
        var caCohorts = state.Cohorts.Where(c => c.IsCaParticipant && c.PopulationCount > 0).ToList();
        if (caCohorts.Count > 0)
        {
            report.Cohorts.Add(new CohortReportRow
            {
                CohortId = string.Join(",", caCohorts.Select(c => c.CohortId)),
                Stratum = "CA 参与",
                Tag = string.Join(",", caCohorts.Select(c => c.OriginCohortId)),
                Population = caCohorts.Sum(c => c.PopulationCount),
                Pressure = caCohorts.Sum(c => c.CurrentPressure * c.PopulationCount) / Math.Max(1, caCohorts.Sum(c => c.PopulationCount)),
                Load = caCohorts.Average(c => c.Load),
                ResourcesPerCapita = caCohorts.Sum(c => c.AvailableResources) / Math.Max(1, caCohorts.Sum(c => c.PopulationCount)),
                Info = "—",
                Memory = "—",
                Actions = "随 CA 行动",
                IsCaParticipant = true,
            });
        }

        // —— 组织者 ——
        foreach (var o in state.Organizers)
        {
            report.Organizers.Add(new OrganizerReportRow
            {
                OrganizerId = o.OrganizerId,
                Stratum = cfg.Strata[SimState.StratumKey(o.Stratum)].DisplayName,
                OriginTag = o.OriginTag,
                Capability = o.CoordinationCapability,
                Connections = o.SocialConnections,
                Motivation = o.Motivation,
                Available = o.Available,
                LeadingCaId = o.LeadingCaId,
                LastAction = o.History.Count > 0 ? o.History[^1] : "",
            });
        }

        report.TotalPopulation = TotalInVillage(state);
        report.DepartedTotal = state.Ledger.DepartedTotal;

        foreach (var ca in state.Cas)
        {
            report.Cas.Add(new CaReportRow
            {
                CaId = ca.CaId,
                Name = ca.Name,
                Objective = ModelNames.DisplayName(ca.Objective),
                Status = ModelNames.DisplayName(ca.Status),
                Participants = ca.ParticipantCount,
                Coordinator = ca.Coordinator,
                CurrentAction = ca.CurrentAction,
                CoordinationStrength = ca.CoordinationStrength,
                StrataBreakdown = string.Join("、", ca.ParticipantsByOriginCohort
                    .Where(kv => kv.Value > 0)
                    .GroupBy(kv => StratumOfOrigin(state, kv.Key))
                    .Select(g => $"{ModelNames.DisplayName(g.Key)} {g.Sum(kv => kv.Value)}")),
                LastHistory = ca.ActionHistory.Count > 0 ? ca.ActionHistory[^1].Entry : "",
            });
        }

        foreach (var r in state.PoliticalResponses.Where(r => r.Tick == w.Tick))
        {
            report.Political.Add(new PoliticalLine
            {
                Tick = r.Tick,
                CaName = r.CaName,
                Objective = ModelNames.DisplayName(r.Objective),
                Decision = ModelNames.DisplayName(r.Decision),
                Reason = r.DecisionReason,
                Promised = r.Promised,
                Delivered = r.Delivered,
                Impact = r.ImpactNote,
            });
        }

        report.ConservationInVillage = report.TotalPopulation;
        report.ConservationDeparted = report.DepartedTotal;
        report.ConservationTotal = report.ConservationInVillage + report.ConservationDeparted;

        return report;
    }

    private static SocialStratum StratumOfOrigin(SimState state, string originId)
    {
        var c = state.FindCohort(originId) ?? state.FindCohort(state.ResolveLineage(originId));
        return c?.Stratum ?? throw new InvalidOperationException($"来源子组 {originId} 无法解析阶层");
    }

    private static string DescribeActions(Cohort c) => c.CurrentActions.Count == 0
        ? "—"
        : string.Join(" ", c.CurrentActions.Select(kv => $"{ActionAbbr(kv.Key)}{kv.Value}"));

    private static string ActionAbbr(PopulationActionType a) => a switch
    {
        PopulationActionType.Stay => "驻",
        PopulationActionType.Migrate => "迁",
        PopulationActionType.SeekHelp => "求",
        PopulationActionType.Work => "谋",
        PopulationActionType.MutualAid => "扶",
        PopulationActionType.Petition => "愿",
        PopulationActionType.Observe => "观",
        PopulationActionType.CollectiveAction => "集",
        _ => "?",
    };

    public static int TotalInVillage(SimState state) => state.Cohorts.Sum(c => c.PopulationCount);
}
