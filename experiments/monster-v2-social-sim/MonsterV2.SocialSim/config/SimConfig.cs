namespace MonsterV2.SocialSim.Config;

/// <summary>集中配置总根。全部可调参数来自 config/*.json，代码中不得散落数值。</summary>
public sealed class SimConfig
{
    public ScenarioConfig Scenario { get; set; } = new();
    public VillageConfig Village { get; set; } = new();
    public PressureConfig Pressure { get; set; } = new();
    public FloodConfig Flood { get; set; } = new();
    public LevyConfig Levy { get; set; } = new();
    public Dictionary<string, StratumConfig> Strata { get; set; } = new();
    public ActionsConfig Actions { get; set; } = new();
    public CaConfig Ca { get; set; } = new();
    public LordConfig Lord { get; set; } = new();
    public MigrationConfig Migration { get; set; } = new();

    // —— V0.2 新增 ——

    /// <summary>初始人口子组方案（阶层内异质性的来源）。</summary>
    public CohortInitConfig CohortInit { get; set; } = new();
    /// <summary>洪水差异化损失（同一事件在阶层内的不同暴露）。</summary>
    public FloodExposureConfig FloodExposure { get; set; } = new();
    /// <summary>私有信息传播（粮仓/邻村等，逐子组获得 → 认知差异）。</summary>
    public InfoConfig Info { get; set; } = new();
    /// <summary>组织者（产生/能力/联络/退出）。</summary>
    public OrganizerConfig Organizer { get; set; } = new();
    /// <summary>子组合并判定。</summary>
    public MergeConfig Merge { get; set; } = new();
}

public sealed class ScenarioConfig
{
    public string Name { get; set; } = "";
    public int RegionId { get; set; }
    public int DefaultDays { get; set; }
    public int DefaultSeed { get; set; }
}

public sealed class VillageConfig
{
    public Dictionary<string, int> InitialPopulation { get; set; } = new();
    public double InitialFoodReserve { get; set; }
    public double InitialFieldHealth { get; set; }
    public double DailyFoodNeedPerCapita { get; set; }
    public double BaseProductionPerCapita { get; set; }
    public double FieldRepairPerHundredWorkers { get; set; }
    public double WorkIncomePerCapita { get; set; }
}

public sealed class PressureConfig
{
    public double MaxPressure { get; set; }
    public double DecayPerTickWhenFed { get; set; }

    /// <summary>急性压力：当日实际短缺 100% 时的一次性压力（当天的饥饿）。</summary>
    public double ShortfallPressurePerFullShortfall { get; set; }
    /// <summary>慢性压力：储备安全垫归零（手停口停）时的持续性压力（对明天的恐惧）。</summary>
    public double CushionPressureAtZeroCushion { get; set; }
    /// <summary>安全垫低于该天数时开始累积慢性压力（线性升至零垫满额）。</summary>
    public double CushionAnxietyThresholdDays { get; set; }

    public double ResourceLossSensitivity { get; set; }
    public double ReliefPressureReliefPerFood { get; set; }
    public double AidPressureReliefPerTick { get; set; }
    public double LevyPressureRich { get; set; }
    public double LevyPressureCommon { get; set; }
    public double LevyPressurePoor { get; set; }
}

public sealed class FloodConfig
{
    public int Day { get; set; }
    public string Name { get; set; } = "";
    public double Severity { get; set; }
    public double PressureShockBase { get; set; }
    public double FieldDamageRatio { get; set; }
    public double ReserveLossRatio { get; set; }
    public double PoorResourceLossRatio { get; set; }
    public int RoadBlockedDays { get; set; }
}

/// <summary>洪水差异化暴露：把每个子组按份额分成若干暴露档（同事件、不同损失）。</summary>
public sealed class FloodExposureConfig
{
    /// <summary>key = 阶层键；value = 暴露档列表（份额和为 1）。</summary>
    public Dictionary<string, List<ExposureClassConfig>> Classes { get; set; } = new();
}

public sealed class ExposureClassConfig
{
    /// <summary>该档人口占比（0..1，末档兜底）。</summary>
    public double Share { get; set; }
    /// <summary>资源/储备损失乘数（1 = 全村均值）。</summary>
    public double LossMult { get; set; } = 1.0;
    /// <summary>压力冲击乘数。</summary>
    public double ShockMult { get; set; } = 1.0;
    /// <summary>档名（写进子组 tag 尾缀，便于报告区分，如 "低洼"/"高处"）。</summary>
    public string Label { get; set; } = "";
}

public sealed class LevyConfig
{
    public int DueDay { get; set; }
    public string Name { get; set; } = "";
    public Dictionary<string, double> PerCapita { get; set; } = new();
    public double CollectionRate { get; set; }
}

/// <summary>单个社会阶层的静态参数。阶层间互不可比、不可合并成分数。
/// V0.2 起不再含 canCoordinate —— 组织者资格与阶层脱钩（§五）。</summary>
public sealed class StratumConfig
{
    public string DisplayName { get; set; } = "";
    public double BasePressureCapacity { get; set; }
    public double InitialResourcesPerCapita { get; set; }
    public double FloodSensitivity { get; set; }
    public double MigrationCostPerCapita { get; set; }
    public double AidShareCapPerTick { get; set; }
}

/// <summary>初始人口子组方案：一个阶层按份额分成若干初始子组。</summary>
public sealed class CohortInitConfig
{
    /// <summary>key = 阶层键。</summary>
    public Dictionary<string, List<InitialCohortConfig>> Plans { get; set; } = new();
}

public sealed class InitialCohortConfig
{
    /// <summary>人口占比（0..1，末档兜底）。</summary>
    public double Share { get; set; }
    /// <summary>起源烙印标签：Kin（外部亲属）/ Debt（债务）/ Extra（副业）/ Plain。</summary>
    public string Tag { get; set; } = "Plain";
    public double ResourcesMult { get; set; } = 1.0;
    public double CapacityMult { get; set; } = 1.0;
    public double SensitivityMult { get; set; } = 1.0;
    /// <summary>初始压力基数（如债务带来的常年忧虑）。</summary>
    public double PressureSeed { get; set; }
    /// <summary>债务压力（每 Tick 注入，量化 Debt 烙印）。</summary>
    public double DebtPressure { get; set; }
    /// <summary>副业收入系数（量化 Extra 烙印）。</summary>
    public double WorkIncomeMult { get; set; } = 1.0;
}

/// <summary>私有信息传播参数（带征/道路为公共信息，不走这里）。</summary>
public sealed class InfoConfig
{
    /// <summary>领主粮仓信息开始传播的天（洪水后消息才存在）。</summary>
    public int GranaryRevealDay { get; set; }
    /// <summary>邻村收留信息开始传播的天。</summary>
    public int NeighborRevealDay { get; set; }
    /// <summary>每 Tick 基础传播覆盖率（0..1）。</summary>
    public double PropagationBasePerTick { get; set; }
    /// <summary>观望人群对传播的加成（占人口比例 × 该值）。</summary>
    public double ObserverBonus { get; set; }
}

public sealed class OrganizerConfig
{
    /// <summary>初始组织者（明确来源：如村中素有名望者）。</summary>
    public List<InitialOrganizerConfig> InitialOrganizers { get; set; } = new();

    /// <summary>新组织者协调能力抽样区间（与阶层无关）。</summary>
    public double CapabilityMin { get; set; }
    public double CapabilityMax { get; set; }
    /// <summary>牵头 CA 所需最低能力。</summary>
    public double CapabilityMinToLead { get; set; }
    /// <summary>产生动因阈值：来源子组挫败感 / 负载。</summary>
    public double EmergenceFrustrationThreshold { get; set; }
    public double EmergenceLoadThreshold { get; set; }
    /// <summary>每 Tick 新组织者上限（防组织者通胀）。</summary>
    public int EmergencePerTickCap { get; set; }
    /// <summary>每阶层同时活跃的组织者上限。</summary>
    public int MaxActivePerStratum { get; set; } = 1;
    /// <summary>每阶层连续产生组织者的冷却天数。</summary>
    public int EmergenceCooldownDays { get; set; }
    /// <summary>社会联系基数 + 按挫败感加成。</summary>
    public int ConnectionsBase { get; set; }
    public int ConnectionsPerFrustration { get; set; }
    /// <summary>每 Tick 实际联络的子组数上限（协调是逐子组建立的现实过程）。</summary>
    public int ContactCohortsPerTick { get; set; }
    /// <summary>动机闲置衰减 /Tick；低于则退出。</summary>
    public double MotivationDecayPerTick { get; set; }
    public double MotivationFloor { get; set; }
    /// <summary>动机点燃基数（产生时）与受挫加成。</summary>
    public double MotivationBase { get; set; }
    public double MotivationPerFrustration { get; set; }
    /// <summary>关闭后组织者不再产生（测试"无组织者不形成 CA"用）。</summary>
    public bool EmergenceEnabled { get; set; } = true;
}

public sealed class InitialOrganizerConfig
{
    public string Stratum { get; set; } = "";
    public string Tag { get; set; } = "Plain";
    public double Capability { get; set; }
    public int Connections { get; set; }
    public double Motivation { get; set; }
    public bool KnowsGranary { get; set; }
}

public sealed class MergeConfig
{
    /// <summary>压力差容限（加权平均后差异更小的才可合并）。</summary>
    public double PressureTolerance { get; set; }
    /// <summary>人均资源差容限。</summary>
    public double ResourcePerCapitaTolerance { get; set; }
    /// <summary>要求起源烙印相容（Kin/Debt/Extra 不同不得合并）。</summary>
    public bool RequireCompatibleOrigin { get; set; } = true;
    /// <summary>要求信息状态一致（认知差异不得被合并抹平）。</summary>
    public bool RequireSameInformation { get; set; } = true;
    /// <summary>行为记忆（求助连击/挫败感）差异容限（合并后按人数加权平均）。</summary>
    public double MemoryTolerance { get; set; }
}

public sealed class ActionWeightConfig
{
    public double Base { get; set; }
    public double LoadFactor { get; set; } = 1.0;
    public double AidExpectationFactor { get; set; } = 1.0;
    public int GateSeekHelpTicks { get; set; }
    public double RoadBlockedPenalty { get; set; } = 1.0;
    public double SuccessProbRoadPassable { get; set; }
    public double SuccessProbRoadBlocked { get; set; }
    public double ResourceLossOnFailurePerCapita { get; set; }
    public double SurplusThresholdPerCapita { get; set; }
    public double ObserveBonus { get; set; }
    public double FrustrationFromFailedSeekHelp { get; set; }
    /// <summary>亲属烙印对绝望感的折减（有外部亲属 = 有退路）。</summary>
    public double KinshipDesperationMult { get; set; } = 1.0;
    /// <summary>副业烙印对谋生权重的加成。</summary>
    public double ExtraIncomeWorkBonus { get; set; } = 1.0;
}

public sealed class ActionsConfig
{
    public ActionWeightConfig Stay { get; set; } = new();
    public ActionWeightConfig Work { get; set; } = new();
    public ActionWeightConfig SeekHelp { get; set; } = new();
    public ActionWeightConfig Petition { get; set; } = new();
    public ActionWeightConfig Migrate { get; set; } = new();
    public ActionWeightConfig MutualAid { get; set; } = new();
    public ActionWeightConfig Observe { get; set; } = new();
    public ActionWeightConfig CollectiveAction { get; set; } = new();
}

public sealed class CaConfig
{
    public int MinParticipants { get; set; }
    public int DissolveFloor { get; set; }
    public double CoordinationThreshold { get; set; }
    public double StrengthGainPerTickWithQuorum { get; set; }
    public List<string> HalfWeightObjectiveTypes { get; set; } = new();
    public int AbandonAfterTicksWithoutAction { get; set; }
    public double LeaveProbOnRejection { get; set; }
    public double LeaveProbOnDefer { get; set; }
    public double LeaveProbPerTickCalm { get; set; }
    public double CompletePressureLoadThreshold { get; set; }

    /// <summary>救济类 CA 完成所需的当日短缺上限（V0.2 双信号之一）。</summary>
    public double CompleteShortfallThreshold { get; set; }

    /// <summary>救济类 CA 完成所需的储备安全垫下限（天）（V0.2 双信号之二）。</summary>
    public double CompleteCushionThresholdDays { get; set; }
}

public sealed class LordConfig
{
    public string Name { get; set; } = "";
    public double GranaryFood { get; set; }
    public double GranaryReserveFloor { get; set; }
    public double Resources { get; set; }
    public double RelationToVillagers { get; set; }
    public string Authority { get; set; } = "Full";
    public double TransportCapacityPerDay { get; set; }
    public int DeferTicks { get; set; }
    public double AcceptRelationThreshold { get; set; }
    public double LevyConcedeParticipationThreshold { get; set; }
    public double PartialReliefRatioWhenStressed { get; set; }
    public double RelationGainPer100FoodDelivered { get; set; }
    public double RelationLossPerRejection { get; set; }
    public double RelationLossPerCollectiveAction { get; set; }
    public double SeekHelpSmallReliefPerRequest { get; set; }
    public double SeekHelpReliefCapacityPerTick { get; set; }
}

public sealed class MigrationConfig
{
    public double NeighborVillageCapacity { get; set; }
}
