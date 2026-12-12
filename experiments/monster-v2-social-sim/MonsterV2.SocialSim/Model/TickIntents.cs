using MonsterV2.SocialSim.Model;

namespace MonsterV2.SocialSim.Model;

/// <summary>一个 Tick 的行动选择产物：群体行动分布 + 供 CA/结算阶段使用的意向清单。</summary>
public sealed class TickIntents
{
    /// <summary>请愿者：目标 → 阶层 → 人数（CA 候选参与者）。</summary>
    public Dictionary<CaObjectiveType, Dictionary<SocialStratum, int>> PetitionChoosers { get; } = new();

    /// <summary>集体行动者：目标 → 阶层 → 人数（CA 候选参与者）。</summary>
    public Dictionary<CaObjectiveType, Dictionary<SocialStratum, int>> CollectiveChoosers { get; } = new();

    /// <summary>求助人数（按阶层；FoodRelief 协调强度的半权重信号）。</summary>
    public Dictionary<SocialStratum, int> SeekHelpChoosers { get; } = new();

    /// <summary>谋生/务工人数（按阶层，修复投入）。</summary>
    public Dictionary<SocialStratum, int> WorkChoosers { get; } = new();

    /// <summary>互助人数（按阶层）。</summary>
    public Dictionary<SocialStratum, int> MutualAidChoosers { get; } = new();

    /// <summary>决定迁徙人数（按阶层；结算阶段才决定成败）。</summary>
    public Dictionary<SocialStratum, int> MigrateChoosers { get; } = new();

    public int ObserveTotal { get; set; }

    public void AddParticipant(
        Dictionary<CaObjectiveType, Dictionary<SocialStratum, int>> bag,
        CaObjectiveType objective, SocialStratum stratum, int count)
    {
        if (count <= 0) return;
        if (!bag.TryGetValue(objective, out var byStratum))
            bag[objective] = byStratum = new Dictionary<SocialStratum, int>();
        byStratum[stratum] = byStratum.GetValueOrDefault(stratum) + count;
    }

    public int GetParticipants(Dictionary<CaObjectiveType, Dictionary<SocialStratum, int>> bag, CaObjectiveType objective, SocialStratum stratum)
        => bag.TryGetValue(objective, out var byStratum) ? byStratum.GetValueOrDefault(stratum) : 0;
}
