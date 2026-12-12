namespace MonsterV2.SocialSim.Model;

/// <summary>社会阶层。第一阶段只有三个，属性互不合并。</summary>
public enum SocialStratum
{
    RichFarmer,
    CommonFarmer,
    PoorFarmer,
}

/// <summary>八类基础人口行动。属性/压力不直接决定行动，行动由选择管线给出。</summary>
public enum PopulationActionType
{
    Stay,
    Migrate,
    SeekHelp,
    Work,
    MutualAid,
    Petition,
    Observe,
    CollectiveAction,
}

/// <summary>CA 生命周期状态。</summary>
public enum CaStatus
{
    Forming,
    Active,
    Paused,
    Completed,
    Dissolved,
}

/// <summary>CA 共同目标类型。</summary>
public enum CaObjectiveType
{
    FoodRelief,
    TaxReduction,
    CollectiveMigration,
    RefuseLevy,
}

/// <summary>领主对诉求的裁决类型。决定不等于执行。</summary>
public enum LordDecisionType
{
    Accept,
    PartialAccept,
    Reject,
    Defer,
    CannotExecute,
}

public static class ModelNames
{
    public static string DisplayName(SocialStratum stratum) => stratum switch
    {
        SocialStratum.RichFarmer => "富农",
        SocialStratum.CommonFarmer => "普通农民",
        SocialStratum.PoorFarmer => "贫农",
        _ => stratum.ToString(),
    };

    public static string DisplayName(PopulationActionType action) => action switch
    {
        PopulationActionType.Stay => "驻留",
        PopulationActionType.Migrate => "迁徙",
        PopulationActionType.SeekHelp => "求助",
        PopulationActionType.Work => "谋生",
        PopulationActionType.MutualAid => "互助",
        PopulationActionType.Petition => "请愿",
        PopulationActionType.Observe => "观望",
        PopulationActionType.CollectiveAction => "集体行动",
        _ => action.ToString(),
    };

    public static string DisplayName(CaObjectiveType objective) => objective switch
    {
        CaObjectiveType.FoodRelief => "要求粮食救济",
        CaObjectiveType.TaxReduction => "要求减免赋税",
        CaObjectiveType.CollectiveMigration => "组织集体迁徙",
        CaObjectiveType.RefuseLevy => "拒绝缴纳带征",
        _ => objective.ToString(),
    };

    public static string DisplayName(CaStatus status) => status switch
    {
        CaStatus.Forming => "酝酿",
        CaStatus.Active => "活跃",
        CaStatus.Paused => "暂停",
        CaStatus.Completed => "已完成",
        CaStatus.Dissolved => "已解散",
        _ => status.ToString(),
    };

    public static string DisplayName(LordDecisionType decision) => decision switch
    {
        LordDecisionType.Accept => "接受",
        LordDecisionType.PartialAccept => "部分接受",
        LordDecisionType.Reject => "拒绝",
        LordDecisionType.Defer => "延迟处理",
        LordDecisionType.CannotExecute => "无法执行",
        _ => decision.ToString(),
    };
}
