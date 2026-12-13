namespace MonsterV2.SocialSim.Model;

/// <summary>
/// 组织者（聚合候选，不逐人模拟）。V0.2 起，组织能力不再由社会阶层决定：
/// 任何阶层的 Cohort 在真实动因（挫败/重负）下都可能产生组织者，
/// 能力值由确定性抽样落在配置区间内，财富只影响可动用资源，不出席"资格"。
/// </summary>
public sealed class Organizer
{
    public required string OrganizerId { get; init; }
    public required SocialGroupType GroupType { get; init; }
    public double SocialCoverageRate { get; init; }

    /// <summary>首次建立有效联络前的可联络 Cohort 基数；首次有效联络时固定，之后不随 CA 成员转移而变化。</summary>
    public int? SocialCoverageBaseCohortCount { get; set; }
    public required int RegionId { get; init; }

    /// <summary>来源阶层与来源子组（组织者始终带着出处，不代表整个阶层）。</summary>
    public required SocialStratum Stratum { get; init; }
    public required string SourceCohortId { get; init; }
    public required string OriginTag { get; init; }

    /// <summary>协调能力 [capabilityMin, capabilityMax]，产生时抽样定值。</summary>
    public double CoordinationCapability { get; init; }

    /// <summary>社会联系（可触达的子组数量上限的来源之一）。</summary>
    public int SocialConnections { get; set; }

    /// <summary>
    /// 整个模拟期间累计联络过的实际子组（按谱系解析后的存活子组记录）。
    /// 覆盖率换算的累计上限按组织者记账、跨其先后牵头的所有 CA 累计；
    /// 集合语义保证重复联络同一子组不重复计入，无效联络尝试不计入。
    /// </summary>
    public HashSet<string> CumulativeContactedCohortIds { get; } = new(StringComparer.Ordinal);

    /// <summary>动机 [0,1]：由挫败感/负载点燃，闲置衰减；低于阈值则失去发起能力。</summary>
    public double Motivation { get; set; }

    /// <summary>可用性：同一时刻只牵头一个 CA；子组消亡或动机耗尽则退出。</summary>
    public bool Available { get; set; } = true;

    /// <summary>信息（产生时的公共/私有信息快照，随传播更新私有部分）。</summary>
    public bool GranaryKnown { get; set; }
    public bool NeighborKnown { get; set; }

    public int CreatedTick { get; init; }
    public int? WithdrawTick { get; set; }
    public string WithdrawReason { get; set; } = "";

    /// <summary>当前牵头的 CA（null = 未牵头）。</summary>
    public string? LeadingCaId { get; set; }

    public int IdleTicks { get; set; }
    public List<string> History { get; } = new();

    public void AddHistory(int tick, string entry) => History.Add($"[第 {tick} 天] {entry}");
}
