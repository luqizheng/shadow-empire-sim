namespace MonsterV2.SocialSim.Model;

/// <summary>
/// 客观世界状态（村庄尺度）。事件只改这里；人口压力等主观状态由 Assessment 阶段
/// 根据世界状态推导，二者不混写。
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

    /// <summary>道路中断剩余天数（洪水造成，递减至 0 后道路恢复）。</summary>
    public int RoadBlockedRemainingDays { get; set; }

    /// <summary>本 Tick 粮食产量（结算时写入，供报告）。</summary>
    public double LastFoodProduction { get; set; }

    /// <summary>本 Tick 口粮消耗（结算时写入，供报告）。</summary>
    public double LastFoodConsumption { get; set; }

    /// <summary>本 Tick 缺口比例 [0,1]（供 Assessment 使用）。</summary>
    public double LastDeficitRatio { get; set; }

    /// <summary>村庄整体状态。</summary>
    public VillageStatus Status => FoodPerCapitaRatio switch
    {
        >= 1.0 => VillageStatus.Normal,
        >= 0.5 => VillageStatus.Strained,
        _ => VillageStatus.Crisis,
    };

    /// <summary>储备可支撑天数（按总人口日需），供报告。</summary>
    public double ReserveDays(int population, double needPerCapita)
        => population * needPerCapita <= 0 ? 0 : FoodReserve / (population * needPerCapita);

    public double FoodPerCapitaRatio => LastFoodConsumption > 0 ? FoodReserve / LastFoodConsumption : 1.0;
}

public enum VillageStatus
{
    Normal,
    Strained,
    Crisis,
}

/// <summary>可获得的信息板。行动选择的"可获得的信息"输入。</summary>
public sealed class InfoBoard
{
    /// <summary>村民是否知道领主粮仓规模（洪水后第 N 天才知晓）。</summary>
    public bool LordGranaryKnown { get; set; }

    /// <summary>村民是否知道邻村愿意接收移民。</summary>
    public bool NeighborVillageKnown { get; set; }

    /// <summary>领主是否已宣布带征（影响税负怨气与目标可行性）。</summary>
    public bool LevyAnnounced { get; set; }

    /// <summary>最近一次道路状态为可通行的时间（信息滞后一 Tick）。</summary>
    public bool RoadPassableKnown { get; set; } = true;
}
