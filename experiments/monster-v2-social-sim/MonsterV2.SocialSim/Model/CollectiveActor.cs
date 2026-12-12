namespace MonsterV2.SocialSim.Model;

/// <summary>
/// 集体行动主体（CA）。V0.2：CA 由"共同诉求 → 信息 → 组织者发起 → 联络子组 →
/// 参与意愿 → 协调条件达标"七步过程形成；压力/阶层/同村/同请愿本身都不构成形成理由。
/// 参与者按"来源普通子组"记账，退出时按谱系回归，不新增人口。
/// </summary>
public sealed class CollectiveActor
{
    public required string CaId { get; init; }
    public required string Name { get; init; }
    public required int RegionId { get; init; }
    public required CaObjectiveType Objective { get; init; }

    /// <summary>发起组织者（组织者与 CA 一一牵头；CA 记录组织者出处）。</summary>
    public required string OrganizerId { get; init; }
    public required string Coordinator { get; init; }

    public CaStatus Status { get; set; } = CaStatus.Forming;
    public int CreatedTick { get; init; }
    public int? CompletedTick { get; set; }
    public int? DissolvedTick { get; set; }

    /// <summary>当前集体行动。</summary>
    public string CurrentAction { get; set; } = "";

    /// <summary>行动历史（append-only，含每次状态变化的原因）。</summary>
    public List<CaHistoryEntry> ActionHistory { get; } = new();

    /// <summary>协调积累强度（达到法定人数才累积，速率受组织者能力加成）。</summary>
    public double CoordinationStrength { get; set; }

    /// <summary>已建立联系的来源子组（组织者逐 Tick 联络的记录，append）。</summary>
    public List<string> ContactedCohortIds { get; } = new();

    /// <summary>参与者按来源普通子组计数（来源 id 经谱系解析到当前存活子组）。</summary>
    public Dictionary<string, int> ParticipantsByOriginCohort { get; } = new();

    /// <summary>诉求受挫度（请愿受挫时累积）。</summary>
    public double Frustration { get; set; }

    public int? PetitionSubmittedTick { get; set; }
    public int? DeferUntilTick { get; set; }
    public int? LastDecisionTick { get; set; }
    public int TicksWithoutAction { get; set; }

    public double PromisedReliefTotal { get; set; }
    public double ReliefDeliveredTotal { get; set; }
    public double LevyReliefTotal { get; set; }

    public int ParticipantCount => ParticipantsByOriginCohort.Values.Sum();

    /// <summary>历史峰值参与规模与其阶层构成（成员变动时快照，供报告/指标）。</summary>
    public int ParticipantPeak { get; private set; }
    public Dictionary<SocialStratum, int> PeakStrata { get; } = new();

    /// <summary>成员账变动后调用：刷新峰值快照（幂等）。</summary>
    public void RefreshMembershipSnapshot(SimState state)
    {
        if (ParticipantCount <= ParticipantPeak) return;
        ParticipantPeak = ParticipantCount;
        PeakStrata.Clear();
        foreach (var (originId, n) in ParticipantsByOriginCohort)
        {
            var c = state.FindCohort(originId) ?? state.FindCohort(state.ResolveLineage(originId));
            if (c is null) continue;
            PeakStrata[c.Stratum] = PeakStrata.GetValueOrDefault(c.Stratum) + n;
        }
    }

    public void AddHistory(int tick, string entry) => ActionHistory.Add(new CaHistoryEntry(tick, entry));
}

public readonly record struct CaHistoryEntry(int Tick, string Entry);
