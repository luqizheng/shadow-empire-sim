namespace MonsterV2.SocialSim.Model;

/// <summary>
/// 客观世界状态（村庄尺度）。事件只改这里；人口主观状态由 Assessment 阶段
/// 根据世界状态推导。V0.2 起粮食信号拆分为两个独立量（§九.6 修正）：
///   * DailyShortfall —— 当日实际短缺：当日可供（产出+送达）对当日消耗的缺口比例；
///   * ReserveCushion —— 储备安全垫：储备可支撑的日数（>1 即有缓冲，0 = 手停口停）。
/// 两者不可互相替代：前者决定"今天饿不饿"，后者决定"明天还撑不撑得住"。
/// </summary>
public sealed class WorldState
{
    public int Tick { get; set; }
    public int RegionId { get; set; }

    /// <summary>村庄粮食储备（人日）。</summary>
    public double FoodReserve { get; set; }

    /// <summary>农田健康度 [0,1]。</summary>
    public double FieldHealth { get; set; }

    /// <summary>道路是否可通行（决定救济运输与迁徙成功率）。</summary>
    public bool RoadPassable { get; set; } = true;

    /// <summary>道路中断剩余天数。</summary>
    public int RoadBlockedRemainingDays { get; set; }

    /// <summary>本 Tick 粮食产量。</summary>
    public double LastFoodProduction { get; set; }

    /// <summary>本 Tick 口粮消耗。</summary>
    public double LastFoodConsumption { get; set; }

    /// <summary>本 Tick 实际送达的救济粮（含零散求助）。</summary>
    public double LastReliefDelivered { get; set; }

    /// <summary>
    /// 当日实际短缺 [0,1]：max(0, 1 − (产出+送达+期初可动用) / 消耗)。
    /// =0 表示当天吃得上饭；=1 表示当天绝粮。决定"急性生存压力"。
    /// </summary>
    public double DailyShortfall { get; set; }

    /// <summary>
    /// 储备安全垫（天）：结算后储备 / 日消耗。&lt;1 表示撑不到一天，=0 表示无隔夜粮。
    /// 决定"慢性焦虑压力"，与 DailyShortfall 独立采样进压力模型。
    /// </summary>
    public double ReserveCushion { get; set; }

    /// <summary>储备可支撑天数（= ReserveCushion，供报告直接读）。</summary>
    public double ReserveDays(int population, double needPerCapita)
        => population * needPerCapita <= 0 ? 0 : FoodReserve / (population * needPerCapita);

    public VillageStatus Status => (DailyShortfall, ReserveCushion) switch
    {
        ( <= 0.02, >= 1.0) => VillageStatus.Normal,
        ( <= 0.30, >= 0.5) => VillageStatus.Strained,
        _ => VillageStatus.Crisis,
    };
}

public enum VillageStatus
{
    Normal,
    Strained,
    Crisis,
}

/// <summary>
/// 公共信息板：全村可见的事实（官府布告、道路状态）。
/// 私有信息（领主粮仓、邻村收留）不再放在这里 —— V0.2 起按 Cohort 的
/// InformationState 逐子组传播（存在认知差异，可造成子组分裂）。
/// </summary>
public sealed class InfoBoard
{
    /// <summary>领主是否已宣布带征（公共布告）。</summary>
    public bool LevyAnnounced { get; set; }

    /// <summary>道路状态（公共可见，滞后一 Tick）。</summary>
    public bool RoadPassableKnown { get; set; } = true;
}
