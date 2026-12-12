namespace MonsterV2.SocialSim.Model;

/// <summary>
/// 领主主体（本阶段唯一独立模拟的重要 NPC）。
/// 领主的"决定"与"执行"分开：同意发放不等于送达；只有实际送达的救济才进入
/// 世界状态，并通过 Assessment 影响村民压力，绝不能把决定直接换算成压力下降。
/// </summary>
public sealed class LordState
{
    public required string Name { get; init; }

    /// <summary>可用粮食（粮仓，人日）。</summary>
    public double GranaryFood { get; set; }

    /// <summary>不愿动用的保底储备（决策参数）。</summary>
    public double GranaryReserveFloor { get; set; }

    /// <summary>可支配资源。</summary>
    public double Resources { get; set; }

    /// <summary>与村民的关系 [0,100]。</summary>
    public double RelationToVillagers { get; set; }

    /// <summary>对村庄的权柄（本阶段恒为 Full）。</summary>
    public string Authority { get; set; } = "Full";

    /// <summary>每日救济运输能力（道路中断时为 0）。</summary>
    public double TransportCapacityPerDay { get; set; }
}

/// <summary>一条政治响应记录：诉求 → 决定 → 实际执行 → 影响。</summary>
public sealed class PoliticalResponse
{
    public required int Tick { get; init; }
    public required string CaId { get; init; }
    public required string CaName { get; init; }
    public required CaObjectiveType Objective { get; init; }
    public int ParticipantCount { get; set; }

    public LordDecisionType Decision { get; set; }
    public string DecisionReason { get; set; } = "";

    /// <summary>决定承诺的数量（粮食或减免额度）。决定 ≠ 送达。</summary>
    public double Promised { get; set; }

    /// <summary>本 Tick 实际送达/生效的数量。只有这里才对世界生效。</summary>
    public double Delivered { get; set; }

    /// <summary>延迟到哪一天处理（Defer 时）。</summary>
    public int? DeferUntilTick { get; set; }

    public string ImpactNote { get; set; } = "";
}
