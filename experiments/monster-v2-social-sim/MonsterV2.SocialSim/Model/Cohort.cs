namespace MonsterV2.SocialSim.Model;

/// <summary>
/// 人口状态子组（Cohort）。同一地区、同一阶层、在关键行为状态上相似的一批人口。
/// 同一阶层可以存在多个 Cohort：处境（压力/资源）、信息、迁徙可负担性、
/// 起源烙印（亲属/债务/副业）与跨 Tick 行为记忆（求助连击/挫败感/最近受援）各自独立。
/// 聚合口径不变：组内无个体身份，人数按二项抽样分配。
/// </summary>
public sealed class Cohort
{
    public required string CohortId { get; init; }

    public required int RegionId { get; init; }
    public required SocialStratum Stratum { get; init; }

    /// <summary>是否为某 CA 的参与子组。</summary>
    public bool IsCaParticipant => CaId is not null;
    public string? CaId { get; set; }

    /// <summary>CA 参与子组的来源普通子组（退出时按谱系解析回归）。</summary>
    public string? OriginCohortId { get; init; }

    /// <summary>起源烙印（初始子组携带，分裂继承、合并要求相容）：
    /// Kin（有外部亲属）/ Debt（有债务负担）/ Extra（有其他收入来源）/ Plain（无特殊烙印）。</summary>
    public required string OriginTag { get; set; }

    public int PopulationCount { get; set; }

    /// <summary>当前压力（可超过容量，load 可 &gt;1）。</summary>
    public double CurrentPressure { get; set; }

    /// <summary>承压能力（子组可带阶层基础值的修正系数）。</summary>
    public double PressureCapacity { get; set; }

    /// <summary>事件敏感度。</summary>
    public double EventSensitivity { get; set; }

    /// <summary>组内总行动资源（抽象钱/物资）。</summary>
    public double AvailableResources { get; set; }

    /// <summary>
    /// 迁徙可负担性 [0,1]：组内按人均资源折算的可承担迁徙成本比例。
    /// 独立状态字段（随资源/成本变化在结算时重估），行动选择直接读取。
    /// </summary>
    public double MigrationAffordability { get; set; }

    /// <summary>副业收入系数（起源烙印 Extra 的量化，1.0 = 无副业）。</summary>
    public double WorkIncomeMult { get; set; } = 1.0;

    /// <summary>债务压力（起源烙印 Debt 的量化，每 Tick 注入的基线压力，0 = 无债）。</summary>
    public double DebtPressure { get; set; }

    // —— 信息状态（实际获得的信息；带征/道路为公共信息，见 InfoBoard） ——

    public bool GranaryKnown { get; set; }
    public bool NeighborKnown { get; set; }

    // —— 跨 Tick 行为记忆（V0.1 按阶层保存，V0.2 归子组） ——

    public int SeekHelpStreak { get; set; }
    public double Frustration { get; set; }

    /// <summary>最近一次实际获得救济的 Tick（null = 从未受援）。</summary>
    public int? LastReliefTick { get; set; }

    public double ResourcesPerCapita => PopulationCount > 0 ? AvailableResources / PopulationCount : 0;
    public double Load => PressureCapacity > 0 ? CurrentPressure / PressureCapacity : 0;

    public Dictionary<PopulationActionType, int> CurrentActions { get; } = new();

    public void AddPressure(double delta, PressureLimits limits)
    {
        CurrentPressure = Math.Clamp(CurrentPressure + delta, limits.MinPressure, limits.MaxPressure);
    }

    /// <summary>重估迁徙可负担性（结算时调用；公式集中于此，便于测试）。</summary>
    public void RefreshMigrationAffordability(double migrationCostPerCapita)
    {
        MigrationAffordability = migrationCostPerCapita <= 0
            ? 1.0
            : Math.Clamp(ResourcesPerCapita / migrationCostPerCapita, 0, 1);
    }

    /// <summary>起源烙印相容性：合并的前提条件之一（同阶层不等于可合并）。</summary>
    public bool CompatibleOriginWith(Cohort other) =>
        OriginTag == other.OriginTag
        && Math.Abs(DebtPressure - other.DebtPressure) < 1e-9
        && Math.Abs(WorkIncomeMult - other.WorkIncomeMult) < 1e-9;

    /// <summary>信息状态相容性：合并要求信息一致（认知差异不得被合并抹平）。</summary>
    public bool CompatibleInfoWith(Cohort other) =>
        GranaryKnown == other.GranaryKnown && NeighborKnown == other.NeighborKnown;
}

public readonly record struct PressureLimits(double MinPressure, double MaxPressure);
