using MonsterV2.SocialSim.Model;

namespace MonsterV2.SocialSim.Engine;

/// <summary>
/// 子组操作：成员在子组之间"移动"（带走按比例的资源，人数加权压力与记忆），
/// 绝不复制 —— 这是分裂/合并/CA 分离回归不破坏守恒的关键操作。
/// </summary>
public static class CohortOps
{
    public static void MoveMembers(Cohort from, Cohort to, int count, string note)
    {
        if (count <= 0) return;
        if (count > from.PopulationCount)
            throw new SimValidationException(
                $"成员迁移溢出: {from.CohortId}({from.PopulationCount}) → {to.CohortId} 请求 {count} ({note})");

        double resPerCapita = from.ResourcesPerCapita;
        double movedResources = resPerCapita * count;

        double mergedPressure = WeightedAverage(to.PopulationCount, to.CurrentPressure, count, from.CurrentPressure);
        int mergedStreak = WeightedInt(to.PopulationCount, to.SeekHelpStreak, count, from.SeekHelpStreak);
        double mergedFrustration = WeightedAverage(to.PopulationCount, to.Frustration, count, from.Frustration);
        var mergedRelief = WeightedNullable(to.PopulationCount, to.LastReliefTick, count, from.LastReliefTick);

        from.PopulationCount -= count;
        from.AvailableResources = Math.Max(0, from.AvailableResources - movedResources);
        to.PopulationCount += count;
        to.AvailableResources += movedResources;
        if (to.PopulationCount > 0)
        {
            to.CurrentPressure = mergedPressure;
            to.SeekHelpStreak = mergedStreak;
            to.Frustration = mergedFrustration;
            to.LastReliefTick = mergedRelief;
        }
        if (from.PopulationCount == 0) from.CurrentPressure = 0;
    }

    /// <summary>
    /// 子组分裂：从 source 分出 count 人到新子组（新子组继承来源的全部状态——
    /// 同质分裂下行为记忆与信息按人口整体继承，随后各自演化）。
    /// 记录结构事件（带原因）。
    /// </summary>
    public static Cohort Split(SimState state, Cohort source, int count, string newTagSuffix, string reason)
    {
        if (count <= 0 || count >= source.PopulationCount)
            throw new SimValidationException(
                $"子组分裂规模非法: {source.CohortId}({source.PopulationCount}) 请求分出 {count} ({reason})");

        var child = new Cohort
        {
            CohortId = state.NewCohortId(),
            RegionId = source.RegionId,
            Stratum = source.Stratum,
            OriginTag = newTagSuffix.Length > 0 ? $"{source.OriginTag}·{newTagSuffix}" : source.OriginTag,
            PopulationCount = 0,
            PressureCapacity = source.PressureCapacity,
            EventSensitivity = source.EventSensitivity,
            WorkIncomeMult = source.WorkIncomeMult,
            DebtPressure = source.DebtPressure,
            GranaryKnown = source.GranaryKnown,
            NeighborKnown = source.NeighborKnown,
            SeekHelpStreak = source.SeekHelpStreak,
            Frustration = source.Frustration,
            LastReliefTick = source.LastReliefTick,
            MigrationAffordability = source.MigrationAffordability,
        };
        state.Cohorts.Add(child);
        string sourceIdBeforeMove = source.CohortId;
        MoveMembers(source, child, count, reason);

        // 分裂重定向：早前阶段已登记、指向原子组的待结算效果跟着人走
        //（按人头计的按占比拆分；整组常数如债务压力各承全额）—— §九.4
        state.Effects.RetargetSplit(state.Tick, sourceIdBeforeMove, new List<(string, double)>
        {
            (source.CohortId, source.PopulationCount),
            (child.CohortId, child.PopulationCount),
        });

        state.RecordStructure(state.Tick, "Split",
            $"{sourceIdBeforeMove} 分出 {count} 人 → {child.CohortId}（{reason}）",
            sourceIdBeforeMove, child.CohortId);
        return child;
    }

    /// <summary>
    /// 子组合并：absorbed 并入 survivor（谱系记录 absorbed → survivor）。
    /// 压力/记忆按人数加权；资源求和；标签用 survivor 的（相容性由调用方判定）。
    /// </summary>
    public static void Merge(SimState state, Cohort survivor, Cohort absorbed, string reason)
    {
        if (absorbed.PopulationCount <= 0)
            throw new SimValidationException($"合并的子组 {absorbed.CohortId} 人数为 0（应由清理阶段移除）");
        var absorbedId = absorbed.CohortId;
        MoveMembers(absorbed, survivor, absorbed.PopulationCount, $"合并入 {survivor.CohortId}");
        state.Cohorts.Remove(absorbed);
        state.CohortLineage[absorbedId] = survivor.CohortId;
        state.RecordStructure(state.Tick, "Merge",
            $"{absorbedId}（{absorbed.PopulationCount} 人）并入 {survivor.CohortId}（{reason}）",
            absorbedId, survivor.CohortId);
    }

    private static double WeightedAverage(int n1, double v1, int n2, double v2)
        => (n1 + n2) > 0 ? (n1 * v1 + n2 * v2) / (n1 + n2) : 0;

    private static int WeightedInt(int n1, int v1, int n2, int v2)
        => (n1 + n2) > 0 ? (int)Math.Round((n1 * (double)v1 + n2 * (double)v2) / (n1 + n2)) : 0;

    private static int? WeightedNullable(int n1, int? v1, int n2, int? v2)
    {
        if (v1 is null) return v2;
        if (v2 is null) return v1;
        return Math.Min(v1.Value, v2.Value); // 取更早的受援记录（更保守的"记忆新鲜度"）
    }
}
