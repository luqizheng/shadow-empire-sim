namespace MonsterV2.SocialSim.Model;

/// <summary>
/// 集体行动主体（CA）。CA 必须由真实的共同目标、实际参与和协调机制形成，
/// 不能由压力阈值直接生成。参与者是普通总人口的一部分（分离计数，不新增人口）。
/// </summary>
public sealed class CollectiveActor
{
    public required string CaId { get; init; }
    public required string Name { get; init; }
    public required int RegionId { get; init; }
    public required CaObjectiveType Objective { get; init; }

    public CaStatus Status { get; set; } = CaStatus.Forming;
    public int CreatedTick { get; init; }
    public int? CompletedTick { get; set; }
    public int? DissolvedTick { get; set; }

    /// <summary>协调者描述（本阶段：协调阶层代表，如"富农代表"）。</summary>
    public string Coordinator { get; set; } = "";

    /// <summary>当前集体行动（如：向领主请愿 / 组织迁徙 / 拒缴带征）。</summary>
    public string CurrentAction { get; set; } = "";

    /// <summary>行动历史（append-only）。</summary>
    public List<CaHistoryEntry> ActionHistory { get; } = new();

    /// <summary>协调积累强度。只有反复出现达到法定人数的共同协调行动才会累积。</summary>
    public double CoordinationStrength { get; set; }

    /// <summary>诉求受挫度（求助/请愿失败后累积，是集体行动的动员因素之一）。</summary>
    public double Frustration { get; set; }

    /// <summary>已向领主提交请愿的 Tick（null = 尚未提交）。</summary>
    public int? PetitionSubmittedTick { get; set; }

    /// <summary>领主 Defer 的处理期限。</summary>
    public int? DeferUntilTick { get; set; }

    /// <summary>最后收到领主决定的 Tick。</summary>
    public int? LastDecisionTick { get; set; }

    /// <summary>无实质行动连续 Tick 数（用于放弃判定）。</summary>
    public int TicksWithoutAction { get; set; }

    /// <summary>领主累计承诺救济量（FoodRelief 完成度分母）。</summary>
    public double PromisedReliefTotal { get; set; }

    /// <summary>承诺救济已送达数量（FoodRelief 目标完成度跟踪）。</summary>
    public double ReliefDeliveredTotal { get; set; }

    /// <summary>减税/免征生效额度（TaxReduction / RefuseLevy 完成度跟踪）。</summary>
    public double LevyReliefTotal { get; set; }

    public int ParticipantCount => ParticipantsByStratum.Values.Sum();

    /// <summary>参与人口按阶层分组的计数。真正的计数主体是对应的 CA 参与人口组。</summary>
    public Dictionary<SocialStratum, int> ParticipantsByStratum { get; } = new();

    public void AddHistory(int tick, string entry) => ActionHistory.Add(new CaHistoryEntry(tick, entry));
}

public readonly record struct CaHistoryEntry(int Tick, string Entry);
