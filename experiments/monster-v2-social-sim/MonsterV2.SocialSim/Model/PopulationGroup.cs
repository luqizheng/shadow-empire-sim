namespace MonsterV2.SocialSim.Model;

/// <summary>
/// 聚合人口组。普通人口不逐个模拟；一个组 = 同地区同阶层的一群人。
/// CA 参与者从原聚合组中整块分离进独立的 CA 参与组（带 CaId），避免重复计数；
/// 退出/解散时按原阶层回归。
/// </summary>
public sealed class PopulationGroup
{
    public required string PopulationId { get; init; }
    public required int RegionId { get; init; }
    public required SocialStratum Stratum { get; init; }

    /// <summary>是否为某 CA 的参与人口组。</summary>
    public bool IsCaParticipant => CaId is not null;
    public string? CaId { get; set; }

    public int PopulationCount { get; set; }

    /// <summary>当前压力（可增长到超过容量的程度，load 可 >1）。</summary>
    public double CurrentPressure { get; set; }

    /// <summary>承压能力，来自阶层基础值，本阶段不变。与当前压力是两个概念。</summary>
    public double PressureCapacity { get; set; }

    /// <summary>事件敏感度，来自阶层基础值。决定事件冲击幅度，不直接决定行动。</summary>
    public double EventSensitivity { get; set; }

    /// <summary>组内总行动资源（抽象钱/物资）。</summary>
    public double AvailableResources { get; set; }

    public double ResourcesPerCapita => PopulationCount > 0 ? AvailableResources / PopulationCount : 0;

    /// <summary>本 Tick 各行动的人数分布（Action Selection 阶段填写，Reporting 展示）。</summary>
    public Dictionary<PopulationActionType, int> CurrentActions { get; } = new();

    /// <summary>压力负载 = 当前压力 / 承压能力。行为倾向的主要输入之一，但不是唯一输入。</summary>
    public double Load => PressureCapacity > 0 ? CurrentPressure / PressureCapacity : 0;

    public void AddPressure(double delta, PressureLimits limits)
    {
        CurrentPressure = Math.Clamp(CurrentPressure + delta, 0, limits.MaxPressure);
    }
}

public readonly record struct PressureLimits(double MaxPressure);
