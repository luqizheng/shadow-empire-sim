using MonsterV2.SocialSim.Model;

namespace MonsterV2.SocialSim.Model;

/// <summary>一个 Tick 的行动选择产物：子组行动分布 + 供 CA/结算阶段使用的意向清单。</summary>
public sealed class TickIntents
{
    /// <summary>请愿者：目标 → 来源子组 → 人数（CA 候选参与者）。</summary>
    public Dictionary<CaObjectiveType, Dictionary<string, int>> PetitionChoosers { get; } = new();

    /// <summary>集体行动者：目标 → 来源子组 → 人数（CA 候选参与者）。</summary>
    public Dictionary<CaObjectiveType, Dictionary<string, int>> CollectiveChoosers { get; } = new();

    /// <summary>求助人数（按子组）。</summary>
    public Dictionary<string, int> SeekHelpChoosers { get; } = new();

    /// <summary>谋生/务工人数（按子组）。</summary>
    public Dictionary<string, int> WorkChoosers { get; } = new();

    /// <summary>互助人数（按子组）。</summary>
    public Dictionary<string, int> MutualAidChoosers { get; } = new();

    /// <summary>决定迁徙人数（按子组；结算阶段才决定成败）。</summary>
    public Dictionary<string, int> MigrateChoosers { get; } = new();

    public int ObserveTotal { get; set; }

    public void AddCohortChoosers(
        Dictionary<CaObjectiveType, Dictionary<string, int>> bag,
        CaObjectiveType objective, string cohortId, int count)
    {
        if (count <= 0) return;
        if (!bag.TryGetValue(objective, out var byCohort))
            bag[objective] = byCohort = new Dictionary<string, int>(StringComparer.Ordinal);
        byCohort[cohortId] = byCohort.GetValueOrDefault(cohortId) + count;
    }

    public int GetCohortChoosers(Dictionary<CaObjectiveType, Dictionary<string, int>> bag,
        CaObjectiveType objective, string cohortId)
        => bag.TryGetValue(objective, out var byCohort) ? byCohort.GetValueOrDefault(cohortId) : 0;

    public int ObjectivePool(Dictionary<CaObjectiveType, Dictionary<string, int>> bag, CaObjectiveType objective)
        => bag.TryGetValue(objective, out var byCohort) ? byCohort.Values.Sum() : 0;
}
