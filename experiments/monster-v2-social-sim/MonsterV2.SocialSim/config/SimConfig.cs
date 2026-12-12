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
    public double ScarcityPressurePerFullDeficit { get; set; }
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
    public int LordGranaryInfoRevealDay { get; set; }
    public int NeighborVillageInfoRevealDay { get; set; }
}

public sealed class LevyConfig
{
    public int DueDay { get; set; }
    public string Name { get; set; } = "";
    public Dictionary<string, double> PerCapita { get; set; } = new();
    public double CollectionRate { get; set; }
}

/// <summary>单个社会阶层的静态参数。阶层间互不可比、不可合并成分数。</summary>
public sealed class StratumConfig
{
    public string DisplayName { get; set; } = "";
    public double BasePressureCapacity { get; set; }
    public double InitialResourcesPerCapita { get; set; }
    public double FloodSensitivity { get; set; }
    public double MigrationCostPerCapita { get; set; }

    /// <summary>迁徙安土重迁系数（阶层行动条件差异：富农最不易离土，贫农最易被逼走）。</summary>
    public double MigrationAttachment { get; set; } = 1.0;
    public bool CanCoordinate { get; set; }
    public double AidShareCapPerTick { get; set; }
}

public sealed class ActionWeightConfig
{
    public double Base { get; set; }
    public double LoadFactor { get; set; } = 1.0;
    public double RepairNeedFactor { get; set; } = 1.0;
    public double AidExpectationFactor { get; set; } = 1.0;
    public int GateSeekHelpTicks { get; set; }
    public double RoadBlockedPenalty { get; set; } = 1.0;
    public double SuccessProbRoadPassable { get; set; }
    public double SuccessProbRoadBlocked { get; set; }
    public double ResourceLossOnFailurePerCapita { get; set; }
    public double SurplusThresholdPerCapita { get; set; }
    public int RevealAccelerationTicks { get; set; }
    public double FrustrationFromFailedSeekHelp { get; set; }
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
    public double OrganizerBonus { get; set; }
    public List<string> HalfWeightObjectiveTypes { get; set; } = new();
    public int AbandonAfterTicksWithoutAction { get; set; }
    public double LeaveProbOnRejection { get; set; }
    public double LeaveProbOnDefer { get; set; }
    public double LeaveProbPerTickCalm { get; set; }
    public double CompletePressureLoadThreshold { get; set; }

    /// <summary>救济类 CA 完成所需的缺口上限（缺口收敛到该值以下才算达成）。</summary>
    public double CompleteDeficitThreshold { get; set; }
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

    /// <summary>抗缴/减税诉求领主让步所需的最低参与率。</summary>
    public double LevyConcedeParticipationThreshold { get; set; } = 0.15;
    public double PartialReliefRatioWhenStressed { get; set; }
    public double RelationGainPer100FoodDelivered { get; set; }
    public double RelationLossPerRejection { get; set; }
    public double RelationLossPerCollectiveAction { get; set; }
    public double RelationLossPerRefusedLevy { get; set; }
    public double SeekHelpSmallReliefPerRequest { get; set; }
    public double SeekHelpReliefCapacityPerTick { get; set; }
}

public sealed class MigrationConfig
{
    public double NeighborVillageCapacity { get; set; }
}
