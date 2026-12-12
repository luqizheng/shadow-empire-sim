using System.Text.Json;
using System.Text.Json.Serialization;
using MonsterV2.SocialSim.Model;
using MonsterV2.SocialSim.Phases;

namespace MonsterV2.SocialSim.Reporting;

/// <summary>关键模拟状态导出 JSON（稳定序列化；含每 Tick 效果流水与结构事件，保证可追溯）。</summary>
public static class JsonExporter
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    public static void Export(SimState state, IReadOnlyList<DailyReport> reports, string path)
    {
        var dto = BuildDto(state, reports);
        var dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.WriteAllText(path, JsonSerializer.Serialize(dto, Options));
    }

    public static string ToJson(SimState state, IReadOnlyList<DailyReport> reports) =>
        JsonSerializer.Serialize(BuildDto(state, reports), Options);

    private static object BuildDto(SimState state, IReadOnlyList<DailyReport> reports) => new
    {
        scenario = state.Config.Scenario.Name,
        config = state.Config,
        finalTick = state.World.Tick,
        conservation = new
        {
            initialTotal = state.Ledger.InitialTotal,
            finalInVillage = ReportingPhase.TotalInVillage(state),
            departed = state.Ledger.DepartedTotal,
            balanced = state.Ledger.InitialTotal == ReportingPhase.TotalInVillage(state) + state.Ledger.DepartedTotal,
            migrations = state.Ledger.Migrations,
        },
        world = new
        {
            foodReserve = state.World.FoodReserve,
            fieldHealth = state.World.FieldHealth,
            roadPassable = state.World.RoadPassable,
            dailyShortfall = state.World.DailyShortfall,
            reserveCushionDays = state.World.ReserveCushion,
            status = state.World.Status.ToString(),
        },
        lord = new
        {
            state.Lord.Name,
            granaryFood = state.Lord.GranaryFood,
            resources = state.Lord.Resources,
            relation = state.Lord.RelationToVillagers,
        },
        cohorts = state.Cohorts.Select(c => new
        {
            c.CohortId,
            stratum = SimState.StratumKey(c.Stratum),
            c.OriginTag,
            c.PopulationCount,
            c.CurrentPressure,
            c.PressureCapacity,
            c.EventSensitivity,
            resourcesPerCapita = c.ResourcesPerCapita,
            c.MigrationAffordability,
            info = new { c.GranaryKnown, c.NeighborKnown },
            memory = new { c.SeekHelpStreak, c.Frustration, c.LastReliefTick },
            c.OriginCohortId,
            caId = c.CaId,
        }),
        cohortLineage = state.CohortLineage,
        organizers = state.Organizers.Select(o => new
        {
            o.OrganizerId,
            stratum = SimState.StratumKey(o.Stratum),
            o.SourceCohortId,
            o.OriginTag,
            o.CoordinationCapability,
            o.SocialConnections,
            o.Motivation,
            o.Available,
            o.LeadingCaId,
            o.CreatedTick,
            o.WithdrawTick,
            o.WithdrawReason,
            history = o.History,
        }),
        cas = state.Cas.Select(ca => new
        {
            ca.CaId,
            ca.Name,
            ca.RegionId,
            objective = ca.Objective.ToString(),
            status = ca.Status.ToString(),
            ca.OrganizerId,
            ca.Coordinator,
            ca.ParticipantCount,
            ca.ParticipantPeak,
            peakStrata = ca.PeakStrata.ToDictionary(kv => kv.Key.ToString(), kv => kv.Value),
            participantsByOriginCohort = ca.ParticipantsByOriginCohort,
            contactedCohorts = ca.ContactedCohortIds,
            ca.CreatedTick,
            completedTick = ca.CompletedTick,
            dissolvedTick = ca.DissolvedTick,
            ca.CurrentAction,
            ca.CoordinationStrength,
            promisedReliefTotal = ca.PromisedReliefTotal,
            reliefDeliveredTotal = ca.ReliefDeliveredTotal,
            levyReliefTotal = ca.LevyReliefTotal,
            actionHistory = ca.ActionHistory.Select(h => new { h.Tick, h.Entry }),
        }),
        politicalResponses = state.PoliticalResponses.Select(r => new
        {
            r.Tick,
            r.CaId,
            r.CaName,
            objective = r.Objective.ToString(),
            decision = r.Decision.ToString(),
            r.DecisionReason,
            r.Promised,
            r.Delivered,
            r.DeferUntilTick,
            r.ImpactNote,
        }),
        structureEvents = state.StructureEvents.Select(e => new
        {
            e.Tick,
            e.Type,
            e.Detail,
            cohortIds = e.CohortIds,
        }),
        // 每个 Tick 的状态变化与原因（效果流水，append-only）
        effectLedger = state.Effects.History.Select(e => new
        {
            e.Tick,
            source = e.Source.ToString(),
            kind = e.Kind.ToString(),
            e.TargetId,
            e.Amount,
            e.Note,
        }),
        dailyReports = reports,
    };
}
