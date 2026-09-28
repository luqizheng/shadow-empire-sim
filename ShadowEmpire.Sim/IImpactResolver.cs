namespace ShadowEmpire.Sim
{
    /// <summary>
    /// 动作数值核算与**成败判定**契约（引擎侧只定义接口，不提供判定）。
    ///
    /// <para>
    /// <b>为什么存在这条接缝（用户 2026-09-25 拍板）</b>：
    /// 用户裁定「**事件是否成功，应该由实际游戏层决定，因为数值核算应该有真正的
    /// 游戏实现机制决定**」。此前 <see cref="WorldTick"/> 内部是
    /// 硬编码构造具体实现 —— **游戏层无法替换**，判定权事实上被引擎占住。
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
    ///   <item>引擎侧的编排代码（<see cref="WorldTick"/> 等）**不得构造任何具体实现**
    ///         —— 一律由调用方注入。这是本接缝可被 CI grep 检查的形态。</item>
    ///   <item>引擎**不提供默认实现**：不注入 = 编译不过，而不是静默退化到引擎自己的算法。</item>
    /// </list>
    ///
    /// <para>
    /// <b>✅ 已收口（2026-09-27 · 承 ADR-0002）</b>：本接缝的参考实现与其余领域求解
    /// 文件已**整体下沉**到宿主域层 <c>Nirvana.Core.Domain</c>
    /// （落点 <c>policy/sim/Nirvana.Core/Domain/</c>）。收口凭据 =
    /// <c>aaa/docs/architecture/adr-0002-engine-public-surface-pure-mechanism.md</c>。
    /// 引擎侧只保留本接缝与 <see cref="ImpactEvent"/> / <see cref="ImpactResult"/> 数据形状。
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
        /// <param name="nation">
        /// 承受冲击的势力当前状态（实现方可就地修改）。
        /// <para>
        /// <b>2026-XX 评审</b>：原签名 <c>NationState</c> 依赖 game-rule 类型，已下沉到
        /// policy 项目 <c>Nirvana.Core/Domain/NationState.cs</c>。sim 引擎接缝改用
        /// <c>object</c>，由游戏层实现做类型转换 —— 这是"sim 不持有 game 内容类型"
        /// 原则下的最小破坏形式。sim 引擎侧不做 cast、不访问任何 game-rule 字段。
        /// </para>
        /// </param>
        /// <param name="impact">本批冲击事件之一。</param>
        ImpactResult ApplyImpact(object nation, ImpactEvent impact);
    }
}
