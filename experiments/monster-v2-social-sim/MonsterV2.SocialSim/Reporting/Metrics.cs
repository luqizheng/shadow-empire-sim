using System.Text;
using MonsterV2.SocialSim.Model;
using MonsterV2.SocialSim.Phases;

namespace MonsterV2.SocialSim.Reporting;

/// <summary>
/// 一次运行的实验指标（§八观察项），CSV 一行一个 run。
/// 指标设计原则：区分"参数导致的结果变化"与"种子导致的路径差异"
/// —— 同参数多种子给出分布，参数扫描给出均值位移。
/// </summary>
public sealed class RunMetrics
{
    public int Seed { get; set; }
    public string Overrides { get; set; } = "-";
    public int Days { get; set; }

    // 人口结构
    public int InitialPopulation { get; set; }
    public int FinalPopulation { get; set; }
    public int Departed { get; set; }
    public double MigrationAttempts { get; set; }
    public double MigrationSuccess { get; set; }
    public double MigrationSuccessRate => MigrationAttempts > 0 ? MigrationSuccess / MigrationAttempts : 0;
    public int FinalCohortsTotal { get; set; }
    public int FinalCohortsRich { get; set; }
    public int FinalCohortsCommon { get; set; }
    public int FinalCohortsPoor { get; set; }
    public int FinalRich { get; set; }
    public int FinalCommon { get; set; }
    public int FinalPoor { get; set; }

    // 组织者
    public int OrganizersTotal { get; set; }
    public int OrganizersRich { get; set; }
    public int OrganizersCommon { get; set; }
    public int OrganizersPoor { get; set; }
    public string OrganizerStrata { get; set; } = "";

    // CA
    public int CaFormed { get; set; }
    public int CaCompleted { get; set; }
    public int CaDissolved { get; set; }
    public int CaActive { get; set; }
    public string CaFormedTicks { get; set; } = "";
    public string CaParticipation { get; set; } = "";
    public string CaComposition { get; set; } = "";
    public string CaOrganizers { get; set; } = "";
    public double CaPeakParticipation { get; set; }

    // 行动（全期累计人数，按阶层）
    public string ActionShares { get; set; } = "";

    // 世界终态
    public double FinalShortfall { get; set; }
    public double FinalCushionDays { get; set; }
    public double FinalGranary { get; set; }
    public double FinalRelation { get; set; }

    public static string CsvHeader =>
        "seed,overrides,days,initialPop,finalPop,departed,migAttempts,migSuccess,migRate," +
        "cohortsTotal,cohortsRich,cohortsCommon,cohortsPoor," +
        "finalRich,finalCommon,finalPoor," +
        "organizers,orgRich,orgCommon,orgPoor,organizerStrata," +
        "caFormed,caCompleted,caDissolved,caActive,caFormedTicks,caParticipation,caComposition,caOrganizers,caPeak," +
        "actionShares,finalShortfall,finalCushionDays,finalGranary,finalRelation";

    public string ToCsv() => string.Join(',',
        Seed, Overrides.Replace(',', ';'), Days, InitialPopulation, FinalPopulation, Departed,
        MigrationAttempts, MigrationSuccess, MigrationSuccessRate.ToString("F3"),
        FinalCohortsTotal, FinalCohortsRich, FinalCohortsCommon, FinalCohortsPoor,
        FinalRich, FinalCommon, FinalPoor,
        OrganizersTotal, OrganizersRich, OrganizersCommon, OrganizersPoor,
        OrganizerStrata.Replace(',', ';'),
        CaFormed, CaCompleted, CaDissolved, CaActive,
        CaFormedTicks.Replace(',', ';'), CaParticipation.Replace(',', ';'),
        CaComposition.Replace(',', ';'), CaOrganizers.Replace(',', ';'), CaPeakParticipation,
        ActionShares.Replace(',', ';'),
        FinalShortfall.ToString("F3"), FinalCushionDays.ToString("F2"), FinalGranary, FinalRelation);

    /// <summary>从模拟终态收集指标。</summary>
    public static RunMetrics Collect(SimState state, IReadOnlyList<DailyReport> reports, int seed, string overrides, int days)
    {
        var m = new RunMetrics { Seed = seed, Overrides = overrides, Days = days };
        m.InitialPopulation = state.Ledger.InitialTotal;
        m.FinalPopulation = ReportingPhase.TotalInVillage(state);
        m.Departed = state.Ledger.DepartedTotal;
        m.MigrationAttempts = state.Ledger.MigrationAttemptedPeople;
        m.MigrationSuccess = state.Ledger.Migrations.Where(x => x.Success).Sum(x => x.Count);

        var normals = state.Cohorts.Where(c => !c.IsCaParticipant && c.PopulationCount > 0).ToList();
        m.FinalCohortsTotal = normals.Count;
        m.FinalCohortsRich = normals.Count(c => c.Stratum == SocialStratum.RichFarmer);
        m.FinalCohortsCommon = normals.Count(c => c.Stratum == SocialStratum.CommonFarmer);
        m.FinalCohortsPoor = normals.Count(c => c.Stratum == SocialStratum.PoorFarmer);
        m.FinalRich = state.Cohorts.Where(c => c.Stratum == SocialStratum.RichFarmer).Sum(c => c.PopulationCount);
        m.FinalCommon = state.Cohorts.Where(c => c.Stratum == SocialStratum.CommonFarmer).Sum(c => c.PopulationCount);
        m.FinalPoor = state.Cohorts.Where(c => c.Stratum == SocialStratum.PoorFarmer).Sum(c => c.PopulationCount);

        m.OrganizersTotal = state.Organizers.Count;
        m.OrganizersRich = state.Organizers.Count(o => o.Stratum == SocialStratum.RichFarmer);
        m.OrganizersCommon = state.Organizers.Count(o => o.Stratum == SocialStratum.CommonFarmer);
        m.OrganizersPoor = state.Organizers.Count(o => o.Stratum == SocialStratum.PoorFarmer);
        m.OrganizerStrata = string.Join(",",
            new[] { ("富", m.OrganizersRich), ("普", m.OrganizersCommon), ("贫", m.OrganizersPoor) }
                .Where(x => x.Item2 > 0).Select(x => $"{x.Item1}{x.Item2}"));

        m.CaFormed = state.Cas.Count;
        m.CaCompleted = state.Cas.Count(c => c.Status == CaStatus.Completed);
        m.CaDissolved = state.Cas.Count(c => c.Status == CaStatus.Dissolved);
        m.CaActive = state.Cas.Count(c => c.Status is CaStatus.Active or CaStatus.Paused or CaStatus.Forming);
        m.CaFormedTicks = string.Join(",", state.Cas.Select(c => c.CreatedTick));
        m.CaParticipation = string.Join(",", state.Cas.Select(c => c.ParticipantPeak));
        m.CaPeakParticipation = state.Cas.Count == 0 ? 0 : state.Cas.Max(c => c.ParticipantPeak);
        m.CaComposition = string.Join("|", state.Cas.Select(c => string.Join(",",
            new[] { (SocialStratum.RichFarmer, "富"), (SocialStratum.CommonFarmer, "普"), (SocialStratum.PoorFarmer, "贫") }
                .Where(x => c.PeakStrata.GetValueOrDefault(x.Item1) > 0)
                .Select(x => $"{x.Item2}{c.PeakStrata[x.Item1]}"))));
        m.CaOrganizers = string.Join("|", state.Cas.Select(c =>
        {
            var o = state.Organizers.FirstOrDefault(x => x.OrganizerId == c.OrganizerId);
            return o is null ? "?" : ModelNames.DisplayName(o.Stratum)[..1];
        }));

        // 全期行动份额（按阶层聚合所有日报的行动人数 ÷ 累计应选人数）
        m.ActionShares = BuildActionShares(reports);

        m.FinalShortfall = state.World.DailyShortfall;
        m.FinalCushionDays = state.World.ReserveCushion;
        m.FinalGranary = state.Lord.GranaryFood;
        m.FinalRelation = state.Lord.RelationToVillagers;
        return m;
    }

    private static string StrataOf(SimState state, CollectiveActor ca)
    {
        var counts = new Dictionary<SocialStratum, int>();
        foreach (var (originId, n) in ca.ParticipantsByOriginCohort)
        {
            var c = state.FindCohort(originId) ?? state.FindCohort(state.ResolveLineage(originId));
            if (c is null) continue;
            counts[c.Stratum] = counts.GetValueOrDefault(c.Stratum) + n;
        }
        return string.Join(",",
            new[] { (SocialStratum.RichFarmer, "富"), (SocialStratum.CommonFarmer, "普"), (SocialStratum.PoorFarmer, "贫") }
                .Where(x => counts.GetValueOrDefault(x.Item1) > 0)
                .Select(x => $"{x.Item2}{counts[x.Item1]}"));
    }

    /// <summary>按阶层聚合全期行动占比：action / 该阶层累计人口日。</summary>
    private static string BuildActionShares(IReadOnlyList<DailyReport> reports)
    {
        var totals = new Dictionary<string, Dictionary<string, double>>();
        var denominators = new Dictionary<string, double>();
        foreach (var r in reports)
        {
            foreach (var s in r.Strata)
            {
                if (s.Population <= 0) continue;
                denominators[s.Stratum] = denominators.GetValueOrDefault(s.Stratum) + s.Population;
                foreach (var (action, n) in s.Actions)
                {
                    if (!totals.TryGetValue(s.Stratum, out var bag))
                        totals[s.Stratum] = bag = new Dictionary<string, double>(StringComparer.Ordinal);
                    bag[action] = bag.GetValueOrDefault(action) + n;
                }
            }
        }
        var parts = new List<string>();
        foreach (var (stratum, bag) in totals)
        {
            double denom = Math.Max(1, denominators.GetValueOrDefault(stratum));
            parts.Add($"{stratum}:" + string.Join("/",
                bag.OrderBy(kv => kv.Key, StringComparer.Ordinal)
                   .Select(kv => $"{kv.Key}{kv.Value / denom:P0}")));
        }
        return string.Join("|", parts);
    }
}

/// <summary>指标 CSV 输出。</summary>
public static class MetricsWriter
{
    public static void Write(string path, IReadOnlyList<RunMetrics> rows)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var sb = new StringBuilder();
        sb.AppendLine(RunMetrics.CsvHeader);
        foreach (var r in rows) sb.AppendLine(r.ToCsv());
        File.WriteAllText(path, sb.ToString());
    }
}
