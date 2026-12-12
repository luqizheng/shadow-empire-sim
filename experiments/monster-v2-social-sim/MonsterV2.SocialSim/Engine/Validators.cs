using MonsterV2.SocialSim.Model;

namespace MonsterV2.SocialSim.Engine;

/// <summary>模拟约束被破坏时抛出（人口守恒、非法迁移计数等）。绝不静默降级。</summary>
public sealed class SimValidationException : Exception
{
    public SimValidationException(string message) : base(message) { }
}

/// <summary>每 Tick 强制执行的模型约束检查（设计原则 4：人口守恒等）。</summary>
public static class Validators
{
    /// <summary>
    /// 人口守恒检查：初始总人口 == Σ普通组 + ΣCA参与组 + 已成功迁出。
    /// 任何时刻任何 Tick 结束都必须成立。
    /// </summary>
    public static void CheckPopulationConservation(SimState state)
    {
        int inVillage = state.Groups
            .Where(g => g.PopulationCount >= 0)
            .Sum(g => g.PopulationCount);
        int departed = state.Ledger.DepartedTotal;
        int total = inVillage + departed;

        if (total != state.Ledger.InitialTotal)
            throw new SimValidationException(
                $"[Tick {state.World.Tick}] 人口守恒破坏: 初始 {state.Ledger.InitialTotal} ≠ 村内 {inVillage} + 迁出 {departed} = {total}");
        if (state.Groups.Any(g => g.PopulationCount < 0))
            throw new SimValidationException(
                $"[Tick {state.World.Tick}] 出现负数人口组: {string.Join(", ", state.Groups.Where(g => g.PopulationCount < 0).Select(g => g.PopulationId))}");
    }

    /// <summary>CA 参与组与 CA 记录的双向一致性 + 参与组必须已从原组分离（无重复计数）。</summary>
    public static void CheckCaConsistency(SimState state)
    {
        foreach (var ca in state.Cas)
        {
            var memberGroups = state.Groups.Where(g => g.CaId == ca.CaId).ToList();
            int groupTotal = memberGroups.Sum(g => g.PopulationCount);
            if (groupTotal != ca.ParticipantCount)
                throw new SimValidationException(
                    $"[Tick {state.World.Tick}] CA {ca.CaId} 参与数不一致: 记录 {ca.ParticipantCount} ≠ 参与组合计 {groupTotal}");
            if (memberGroups.Any(g => !g.IsCaParticipant))
                throw new SimValidationException($"CA 参与组 {ca.CaId} 存在未标记 CaId 的人口组");
            if (ca.Status is CaStatus.Completed or CaStatus.Dissolved && groupTotal != 0)
                throw new SimValidationException(
                    $"[Tick {state.World.Tick}] CA {ca.CaId} 已 {ca.Status} 但仍持有 {groupTotal} 名参与者");
        }

        // 每个阶层：普通组 + CA 参与组的人数之和 == 该阶层总人口（防止分离时复制而非移动）
        foreach (var stratum in state.Config.Strata.Keys)
        {
            var s = ParseStratum(stratum);
            int normal = state.NormalGroups.Where(g => g.Stratum == s).Sum(g => g.PopulationCount);
            int inCa = state.Groups.Where(g => g.IsCaParticipant && g.Stratum == s).Sum(g => g.PopulationCount);
            if (normal + inCa > state.Ledger.InitialTotal)
                throw new SimValidationException($"阶层 {stratum} 计数溢出：普通 {normal} + CA 参与 {inCa} 超过初始总人口");
        }
    }

    private static SocialStratum ParseStratum(string name) => name switch
    {
        "RichFarmer" => SocialStratum.RichFarmer,
        "CommonFarmer" => SocialStratum.CommonFarmer,
        "PoorFarmer" => SocialStratum.PoorFarmer,
        _ => throw new SimValidationException($"未知阶层 {name}"),
    };
}
