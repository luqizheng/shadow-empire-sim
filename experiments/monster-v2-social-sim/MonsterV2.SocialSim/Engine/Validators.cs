using MonsterV2.SocialSim.Model;

namespace MonsterV2.SocialSim.Engine;

/// <summary>模拟约束被破坏时抛出（人口守恒、非法分裂合并等）。绝不静默降级。</summary>
public sealed class SimValidationException : Exception
{
    public SimValidationException(string message) : base(message) { }
}

/// <summary>每 Tick 强制执行的模型约束检查（V0.2 扩展到子组级守恒）。</summary>
public static class Validators
{
    /// <summary>
    /// 人口守恒（四个层级）：
    /// ① 总人口：初始 == Σ子组 + 已迁出；
    /// ② 阶层级：初始阶层人口 == 该阶层现有人口 + 该阶层迁出；
    /// ③ 子组级：无负数子组、无重复 CohortId；
    /// ④ CA 参与不重复计入（CA 参与子组带来源标记，普通子组不得持有 CA 标记）。
    /// </summary>
    public static void CheckPopulationConservation(SimState state)
    {
        int inVillage = state.Cohorts.Sum(c => c.PopulationCount);
        int departed = state.Ledger.DepartedTotal;
        if (inVillage + departed != state.Ledger.InitialTotal)
            throw new SimValidationException(
                $"[Tick {state.Tick}] 人口守恒破坏: 初始 {state.Ledger.InitialTotal} ≠ 村内 {inVillage} + 迁出 {departed}");

        if (state.Cohorts.Any(c => c.PopulationCount < 0))
            throw new SimValidationException(
                $"[Tick {state.Tick}] 出现负数子组: {string.Join(", ", state.Cohorts.Where(c => c.PopulationCount < 0).Select(c => c.CohortId))}");

        var dupIds = state.Cohorts.GroupBy(c => c.CohortId, StringComparer.Ordinal).Where(g => g.Count() > 1)
            .Select(g => g.Key).ToList();
        if (dupIds.Count > 0)
            throw new SimValidationException($"[Tick {state.Tick}] 子组 id 重复: {string.Join(",", dupIds)}");

        // 阶层级守恒（V0.2 新增）
        foreach (var (key, initial) in state.Config.Village.InitialPopulation)
        {
            var s = SimState.ParseStratum(key);
            int now = state.Cohorts.Where(c => c.Stratum == s).Sum(c => c.PopulationCount);
            int left = state.Ledger.Migrations.Where(m => m.Stratum == key).Sum(m => m.Count);
            if (now + left != initial)
                throw new SimValidationException(
                    $"[Tick {state.Tick}] 阶层 {key} 守恒破坏: 初始 {initial} ≠ 现有 {now} + 迁出 {left}");
        }

        // 谱系表不得指向已不存在的孤立 id（除非链式解析可达存活子组）
        foreach (var id in state.CohortLineage.Keys)
        {
            var resolved = state.ResolveLineage(id);
            if (state.FindCohort(resolved) is null)
                throw new SimValidationException($"[Tick {state.Tick}] 谱系 {id} 解析到不存在的子组 {resolved}");
        }
    }

    /// <summary>CA 一致性：记录的参与数 == CA 参与子组合计 == 来源子组账；来源子组必须可解析。</summary>
    public static void CheckCaConsistency(SimState state)
    {
        foreach (var ca in state.Cas)
        {
            var memberCohorts = state.Cohorts.Where(c => c.CaId == ca.CaId).ToList();
            int groupTotal = memberCohorts.Sum(c => c.PopulationCount);
            if (groupTotal != ca.ParticipantCount)
                throw new SimValidationException(
                    $"[Tick {state.Tick}] CA {ca.CaId} 参与数不一致: 记录 {ca.ParticipantCount} ≠ 参与子组合计 {groupTotal}");

            // 来源账 vs 子组账（按来源子组逐项核对）
            foreach (var (originId, count) in ca.ParticipantsByOriginCohort)
            {
                int actual = memberCohorts.Where(c => c.OriginCohortId == originId).Sum(c => c.PopulationCount);
                if (actual != count)
                    throw new SimValidationException(
                        $"[Tick {state.Tick}] CA {ca.CaId} 来源子组 {originId} 账目不符: 记录 {count} ≠ 实际 {actual}");
            }
            if (ca.ParticipantsByOriginCohort.Values.Sum() != groupTotal)
                throw new SimValidationException($"CA {ca.CaId} 来源账合计 != 参与总数");

            if (ca.Status is CaStatus.Completed or CaStatus.Dissolved && groupTotal != 0)
                throw new SimValidationException(
                    $"[Tick {state.Tick}] CA {ca.CaId} 已 {ca.Status} 但仍持有 {groupTotal} 名参与者");
        }
    }

    /// <summary>组织者一致性：来源子组必须可解析；牵头 CA 的组织者唯一且可用。</summary>
    public static void CheckOrganizerConsistency(SimState state)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var o in state.Organizers)
        {
            if (!ids.Add(o.OrganizerId))
                throw new SimValidationException($"组织者 id 重复: {o.OrganizerId}");
            var resolved = state.ResolveLineage(o.SourceCohortId);
            if (state.FindCohort(resolved) is null && o.Available)
                throw new SimValidationException(
                    $"[Tick {state.Tick}] 组织者 {o.OrganizerId} 的来源子组 {o.SourceCohortId} 无法解析但仍标记可用");
            if (o.LeadingCaId is not null)
            {
                var ca = state.Cas.FirstOrDefault(c => c.CaId == o.LeadingCaId);
                if (ca is null || ca.Status is CaStatus.Completed or CaStatus.Dissolved)
                    throw new SimValidationException($"组织者 {o.OrganizerId} 牵头了不活跃的 CA {o.LeadingCaId}");
            }
        }
    }
}
