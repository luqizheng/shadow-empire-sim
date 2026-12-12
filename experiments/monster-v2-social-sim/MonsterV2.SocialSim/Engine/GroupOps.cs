using MonsterV2.SocialSim.Model;

namespace MonsterV2.SocialSim.Engine;

/// <summary>
/// 人口组成员迁移：在人口组之间"移动"人（带走按比例的资源，按人数加权压力），
/// 绝不复制 —— 这是 CA 参与者分离/回归不破坏人口守恒的关键操作。
/// </summary>
public static class GroupOps
{
    public static void MoveMembers(PopulationGroup from, PopulationGroup to, int count, string note)
    {
        if (count <= 0) return;
        if (count > from.PopulationCount)
            throw new SimValidationException(
                $"成员迁移溢出: {from.PopulationId}({from.PopulationCount}) → {to.PopulationId} 请求 {count} ({note})");

        double resPerCapita = from.ResourcesPerCapita;
        double movedResources = resPerCapita * count;

        double mergedPressure = (to.PopulationCount * to.CurrentPressure + count * from.CurrentPressure)
                                / (to.PopulationCount + count);

        from.PopulationCount -= count;
        from.AvailableResources = Math.Max(0, from.AvailableResources - movedResources);
        to.PopulationCount += count;
        to.AvailableResources += movedResources;
        if (to.PopulationCount > 0) to.CurrentPressure = mergedPressure;

        if (from.PopulationCount == 0) from.CurrentPressure = 0;
    }

    /// <summary>按阶层把人移回（或移出）对应组；目标组惰性创建。</summary>
    public static void MoveToNormalGroup(SimState state, PopulationGroup from, int count, string note)
    {
        var target = state.FindGroup(SimState.NormalGroupId(from.Stratum))
                     ?? throw new SimValidationException($"缺少 {from.Stratum} 普通聚合组");
        MoveMembers(from, target, count, note);
    }
}
