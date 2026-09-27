namespace ShadowEmpire.Sim
{
    /// <summary>
    /// 动作数值核算与**成败判定**契约（引擎侧只定义接口，不提供判定）。
    ///
    /// <para>
    /// <b>为什么存在这条接缝（用户 2026-09-25 拍板）</b>：
    /// 用户裁定「**事件是否成功，应该由实际游戏层决定，因为数值核算应该有真正的
    /// 游戏实现机制决定**」。此前 <see cref="WorldTick"/> 内部是
    /// <c>_resolver = new ImpactResolver(tuning, kConfig)</c> —— **硬编码构造，
    /// 游戏层无法替换**，判定权事实上被引擎占住。
    /// </para>
    ///
    /// <para>
    /// <b>职责划分（本接缝的实质）</b>：
    /// </para>
    /// <list type="bullet">
    ///   <item><b>引擎</b>：只提供管道（什么时候结算、结算结果怎么入世界史、因果链怎么连）
    ///         + 本契约 + <see cref="ImpactResult"/> 这个**数据形状**。</item>
    ///   <item><b>游戏层</b>：决定"这个动作成不成功""数值怎么变"——
    ///         即提供 <see cref="IImpactResolver"/> 的实现。</item>
    /// </list>
    ///
    /// <para>
    /// <b>纪律</b>：
    /// </para>
    /// <list type="number">
    ///   <item>引擎侧的编排代码（<see cref="WorldTick"/> 等）**不得 <c>new</c> 任何具体实现**
    ///         —— 一律由调用方注入。这是本接缝可被 CI grep 检查的形态：
    ///         <c>rg "new ImpactResolver\(" sim/ShadowEmpire.Sim/WorldTick.cs</c> 必须 0 命中。</item>
    ///   <item>引擎**不提供默认实现**：不注入 = 编译不过，而不是静默退化到引擎自己的算法。</item>
    ///   <item><see cref="ImpactResolver"/> 目前仍留在引擎程序集内，它是
    ///         <b>引擎内的参考实现</b>（承 ADR-0003 D1.1 现行判据），
    ///         其下沉到游戏层属**结构迁移批次**（未决 · 见下方"未决"）。</item>
    /// </list>
    ///
    /// <para>
    /// <b>⚠️ 未决（登记待裁）</b>：<see cref="ImpactResolver"/> 与其余领域求解文件
    /// （<c>FactionPowerModel</c> / <c>PropagationEngine</c> / <c>ReactionMatrix</c> /
    /// <c>PersonGenerator</c> 等）是否整体下沉到游戏层。三方口径目前冲突：
    /// <c>control-manifest §二</c>（引擎 = 纯机制）vs <c>architecture.md §四.3</c>
    /// （L3 领域求解层在 sim 内）vs <c>ADR-0003 D1.1</c>（判据是"有无专有名"）。
    /// 本接缝**不改变任一口径**，只把"判定权可换人"这件事在代码上做实。
    /// </para>
    /// </summary>
    public interface IImpactResolver
    {
        /// <summary>
        /// 结算一次冲击，产出净结果与**成败判定**。
        ///
        /// <para>
        /// 实现方（游戏层）负责：数值怎么算、<see cref="ImpactResult.Verdict"/> /
        /// <see cref="ImpactResult.Outcome"/> / <see cref="ImpactResult.Prototype"/> 怎么定、
        /// 以及是否就地修改 <paramref name="nation"/> 的字段。
        /// </para>
        /// </summary>
        /// <param name="nation">承受冲击的势力当前状态（实现方可就地修改）。</param>
        /// <param name="impact">本批冲击事件之一。</param>
        ImpactResult ApplyImpact(NationState nation, ImpactEvent impact);
    }
}
