using MonsterV2.SocialSim.Model;
using MonsterV2.SocialSim.Reporting;

namespace MonsterV2.SocialSim.Phases;

/// <summary>
/// 阶段 10：Reporting —— 从已结算状态构建每日报告（展示层边界）。
/// 领域层不持有报告：报告由应用层（SimRunner）收集后交给控制台/JSON 输出。
/// </summary>
public static class ReportingPhase
{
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
            DeficitRatio = w.LastDeficitRatio,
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

        // —— 人口按阶层汇总（普通组 + CA 参与组），行动分布附 CA 参与人数 ——
        foreach (var stratum in CaPhase.StrataInOrder(state))
        {
            var groups = state.Groups.Where(g => g.Stratum == stratum && g.PopulationCount > 0).ToList();
            int pop = groups.Sum(g => g.PopulationCount);
            if (pop <= 0 && !groups.Any()) continue;

            var actions = new Dictionary<string, int>();
            int actionPeople = 0;
            double weightedPressure = 0;
            foreach (var g in groups)
            {
                weightedPressure += g.CurrentPressure * g.PopulationCount;
                foreach (var (action, n) in g.CurrentActions)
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
                PressureCapacity = groups.FirstOrDefault()?.PressureCapacity ?? cfg.Strata[SimState.StratumKey(stratum)].BasePressureCapacity,
                Load = pop > 0 ? weightedPressure / pop / groups.First().PressureCapacity : 0,
                ResourcesPerCapita = pop > 0 ? groups.Sum(g => g.AvailableResources) / pop : 0,
                Actions = actions,
                ActionPeople = actionPeople,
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
                StrataBreakdown = string.Join("、", ca.ParticipantsByStratum.Where(kv => kv.Value > 0)
                    .Select(kv => $"{ModelNames.DisplayName(kv.Key)} {kv.Value}")),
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

    public static int TotalInVillage(SimState state) => state.Groups.Sum(g => g.PopulationCount);
}
