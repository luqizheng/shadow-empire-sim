using MonsterV2.SocialSim.Model;

namespace MonsterV2.SocialSim.Engine;

/// <summary>效果来源，用于追溯每个变化是谁造成的。</summary>
public enum EffectSource
{
    Event,
    Action,
    Lord,
    Ca,
}

/// <summary>效果种类。所有"值变化"统一走效果账本，State Settlement 阶段一次性入账。</summary>
public enum EffectKind
{
    /// <summary>世界粮食储备变化（生产 +、消耗 −、救济送达 +、灾害 −）。</summary>
    WorldFoodDelta,
    /// <summary>农田健康度变化（修复 +、灾害 −）。</summary>
    FieldHealthDelta,
    /// <summary>人口组压力变化。</summary>
    PressureDelta,
    /// <summary>人口组资源变化。</summary>
    ResourceDelta,
    /// <summary>领主粮仓变化。</summary>
    LordGranaryDelta,
    /// <summary>领主可支配资源变化。</summary>
    LordResourceDelta,
    /// <summary>领主关系值变化。</summary>
    RelationDelta,
}

/// <summary>
/// 单条待结算效果。同一个 Tick 内事件效果与已实际生效的行动效果全部记到这里，
/// 在 State Settlement 阶段统一结算一次 —— 处理顺序不影响最终状态；
/// 未实际发生的效果（决定未执行、迁徙未成功）根本不会入账。
/// PerCapita：金额语义是否"按人头计"（true = 随子组人数等比缩放，分裂重定向按占比拆分；
/// false = 整组常数如债务压力，分裂后每部分各自承担全额）。
/// </summary>
public readonly record struct EffectEntry(
    int Tick,
    EffectSource Source,
    EffectKind Kind,
    string TargetId,
    double Amount,
    string Note,
    bool PerCapita = true)
{
    public override string ToString() =>
        $"[{Tick:D2}] {Source,-5} {Kind,-16} {TargetId,-18} {Amount,8:F2}  {Note}";
}

/// <summary>
/// 待结算效果账本。Record() 只登记；Apply() 在 State Settlement 统一执行且只执行一次。
/// </summary>
public sealed class EffectLedger
{
    private readonly List<EffectEntry> _pending = new();
    private readonly List<EffectEntry> _history = new();
    private readonly PressureLimits _pressureLimits;

    public EffectLedger(PressureLimits pressureLimits) => _pressureLimits = pressureLimits;

    public IReadOnlyList<EffectEntry> Pending => _pending;
    public IReadOnlyList<EffectEntry> History => _history;
    public int PendingCount => _pending.Count;

    public void Record(int tick, EffectSource source, EffectKind kind, string targetId, double amount, string note,
        bool perCapita = true)
    {
        if (amount == 0) return; // 零效果不记账，保持账本可读
        _pending.Add(new EffectEntry(tick, source, kind, targetId, amount, note, perCapita));
    }

    /// <summary>
    /// 子组分裂重定向：把所有指向 oldCohortId 的待结算效果改指到分裂后的各子组。
    /// 按人头计的效果按人口占比拆分（效果跟着人走）；整组常数效果每部分各自承担全额。
    /// 保证分裂后统一结算依然恰好一次。
    /// </summary>
    public void RetargetSplit(int tick, string oldCohortId, IReadOnlyList<(string CohortId, double Weight)> parts)
    {
        double weightSum = parts.Sum(p => p.Weight);
        if (weightSum <= 0) throw new SimValidationException("分裂重定向的权重合计必须 > 0");
        for (int i = _pending.Count - 1; i >= 0; i--)
        {
            var e = _pending[i];
            if (e.TargetId != oldCohortId) continue;
            _pending.RemoveAt(i);
            foreach (var (cohortId, weight) in parts)
            {
                double amount = e.PerCapita ? e.Amount * (weight / weightSum) : e.Amount;
                _pending.Add(new EffectEntry(e.Tick, e.Source, e.Kind, cohortId,
                    amount, e.PerCapita ? $"{e.Note}（分裂重定向 {weight / weightSum:P0}）" : $"{e.Note}（分裂各承全额）", e.PerCapita));
            }
        }
    }

    /// <summary>统一结算：按登记顺序逐条应用，随后清空待结算区（历史保留，只增不改）。</summary>
    public void Apply(SimState state)
    {
        foreach (var e in _pending)
        {
            switch (e.Kind)
            {
                case EffectKind.WorldFoodDelta:
                    state.World.FoodReserve = Math.Max(0, state.World.FoodReserve + e.Amount);
                    break;
                case EffectKind.FieldHealthDelta:
                    state.World.FieldHealth = Math.Clamp(state.World.FieldHealth + e.Amount, 0, 1);
                    break;
                case EffectKind.PressureDelta:
                {
                    var g = state.FindCohort(e.TargetId);
                    if (g is null) throw new SimValidationException($"压力效果指向不存在的子组 {e.TargetId}");
                    g.AddPressure(e.Amount, _pressureLimits);
                    break;
                }
                case EffectKind.ResourceDelta:
                {
                    var g = state.FindCohort(e.TargetId);
                    if (g is null) throw new SimValidationException($"资源效果指向不存在的子组 {e.TargetId}");
                    g.AvailableResources = Math.Max(0, g.AvailableResources + e.Amount);
                    break;
                }
                case EffectKind.LordGranaryDelta:
                    state.Lord.GranaryFood = Math.Max(0, state.Lord.GranaryFood + e.Amount);
                    break;
                case EffectKind.LordResourceDelta:
                    state.Lord.Resources = Math.Max(0, state.Lord.Resources + e.Amount);
                    break;
                case EffectKind.RelationDelta:
                    state.Lord.RelationToVillagers = Math.Clamp(state.Lord.RelationToVillagers + e.Amount, 0, 100);
                    break;
                default:
                    throw new SimValidationException($"未知效果类型 {e.Kind}");
            }
            _history.Add(e);
        }
        _pending.Clear();
    }
}
