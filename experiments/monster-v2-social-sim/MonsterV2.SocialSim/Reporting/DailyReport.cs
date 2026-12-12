using MonsterV2.SocialSim.Model;

namespace MonsterV2.SocialSim.Reporting;

/// <summary>每日报告数据（控制台展示与 JSON 导出共用同一份数据源）。</summary>
public sealed class DailyReport
{
    public int Tick { get; set; }
    public string DateLabel { get; set; } = "";

    // 世界状态
    public double FoodReserve { get; set; }
    public double FoodProduction { get; set; }
    public double FoodConsumption { get; set; }
    public double DeficitRatio { get; set; }
    public double FieldHealth { get; set; }
    public bool RoadPassable { get; set; }
    public string VillageStatus { get; set; } = "";
    public double ReserveDays { get; set; }

    // 领主
    public double LordGranary { get; set; }
    public double LordResources { get; set; }
    public double LordRelation { get; set; }

    // 人口（按阶层汇总：普通组 + CA 参与组）
    public List<StratumReportRow> Strata { get; set; } = new();
    public int TotalPopulation { get; set; }
    public int DepartedTotal { get; set; }

    // 子组明细（V0.2：每个子组的状态与信息，按人数降序取前 N 个普通子组）
    public List<CohortReportRow> Cohorts { get; set; } = new();
    public int NormalCohortCount { get; set; }

    // 组织者（V0.2）
    public List<OrganizerReportRow> Organizers { get; set; } = new();

    // CA
    public List<CaReportRow> Cas { get; set; } = new();

    // 政治响应
    public List<PoliticalLine> Political { get; set; } = new();

    // 本 Tick 事件与备注
    public List<string> Notes { get; set; } = new();

    // 守恒
    public int ConservationInVillage { get; set; }
    public int ConservationDeparted { get; set; }
    public int ConservationTotal { get; set; }
}

public sealed class StratumReportRow
{
    public string Stratum { get; set; } = "";
    public int Population { get; set; }
    public double AvgPressure { get; set; }
    public double PressureCapacity { get; set; }
    public double Load { get; set; }
    public double ResourcesPerCapita { get; set; }
    public Dictionary<string, int> Actions { get; set; } = new();
    public int ActionPeople { get; set; }
    public int CohortCount { get; set; }
}

/// <summary>子组明细行（V0.2）。</summary>
public sealed class CohortReportRow
{
    public string CohortId { get; set; } = "";
    public string Stratum { get; set; } = "";
    public string Tag { get; set; } = "";
    public int Population { get; set; }
    public double Pressure { get; set; }
    public double Load { get; set; }
    public double ResourcesPerCapita { get; set; }
    public string Info { get; set; } = "";
    public string Memory { get; set; } = "";
    public string Actions { get; set; } = "";
    public bool IsCaParticipant { get; set; }
}

public sealed class OrganizerReportRow
{
    public string OrganizerId { get; set; } = "";
    public string Stratum { get; set; } = "";
    public string OriginTag { get; set; } = "";
    public double Capability { get; set; }
    public int Connections { get; set; }
    public double Motivation { get; set; }
    public bool Available { get; set; }
    public string? LeadingCaId { get; set; }
    public string LastAction { get; set; } = "";
}

public sealed class CaReportRow
{
    public string CaId { get; set; } = "";
    public string Name { get; set; } = "";
    public string Objective { get; set; } = "";
    public string Status { get; set; } = "";
    public int Participants { get; set; }
    public string Coordinator { get; set; } = "";
    public string CurrentAction { get; set; } = "";
    public double CoordinationStrength { get; set; }
    public string StrataBreakdown { get; set; } = "";
    public string LastHistory { get; set; } = "";
}

public sealed class PoliticalLine
{
    public int Tick { get; set; }
    public string CaName { get; set; } = "";
    public string Objective { get; set; } = "";
    public string Decision { get; set; } = "";
    public string Reason { get; set; } = "";
    public double Promised { get; set; }
    public double Delivered { get; set; }
    public string Impact { get; set; } = "";
}
