namespace ShadowEmpire.Sim
{
    /// <summary>
    /// 世界状态抽象基类（**2026-XX 抽象清理版**）。
    ///
    /// <para>
    /// <b>为什么是 abstract</b>：引擎对世界状态的认知应该收敛到**三个机制契约**——
    /// 种子（决定性根基）、当前 tick（时间基元）、取势力（返回宿主对象）。
    /// </para>
    ///
    /// <list type="bullet">
    ///   <item><b><see cref="Seed"/></b> —— 一局游戏的 PRNG 种子（只读）。引擎按
    ///         <c>(seed, "tiebreak.&lt;pendingId&gt;")</c> 等域流派生 tiebreak 键。
    ///         宿主在构造期确定，引擎不再二次设置。</item>
    ///   <item><b><see cref="CurrentTick"/></b> —— 绝对 tick 计数。<c>WorldTick</c>
    ///         在 <c>ResolveTick(advanceTick: true)</c> 中 +1；其他代码读不写。
    ///         引擎不感知其物理时长（公理 5 / ADR-0001）。</item>
    ///   <item><b><see cref="GetNation(string)"/></b> —— 取势力的弱类型入口。
    ///         返回 <c>object</c>：引擎不 cast，由宿主层（如 <see cref="WorldStateReader"/>）
    ///         按 <see cref="NationField"/> 协议反射读取宿主 NationState 字段。</item>
    /// </list>
    ///
    /// <para>
    /// <b>引擎不关心的事</b>（由宿主实现自己管）：
    /// </para>
    /// <list type="bullet">
    ///   <item>Nations 字典的具体类型（<c>Dictionary&lt;string, object&gt;</c> /
    ///         <c>ImmutableDictionary</c> / 数据库连接 / 网络缓存 ……）</item>
    ///   <item>SimRNG 的持有与域注册（引擎按需自建 <c>new SimRNG(seed, "...")</c>）</item>
    ///   <item>历史快照 / 序列化 / 复制策略</item>
    ///   <item>任何游戏内容字段（如"三国""民国""朝代"——属 policy 端设定）</item>
    /// </list>
    ///
    /// <para>
    /// <b>迁移留痕</b>：本类 2026-XX 评审前为具体类（含 <c>Nations</c> 字典 +
    /// <c>RNG</c> 属性 + 构造参数 <c>seed=42</c> + <c>rngDomain</c>）。那些字段
    /// 全部为容器/便利属性，引擎实际只用了 <c>Seed</c> / <c>CurrentTick</c> /
    /// <c>GetNation</c> 三件事 —— 故收口为 abstract 强制宿主实现。
    /// </para>
    /// </summary>
    public abstract class WorldState
    {
        /// <summary>
        /// 世界种子（只读）。一局内不变；改种子 = 换一局 = 换 <see cref="WorldState"/> 实例。
        /// 引擎按 ADR-0001 D2 用此种子派生所有分域流（如
        /// <c>new SimRNG(Seed, "tiebreak.&lt;id&gt;")</c>）。
        /// </summary>
        public abstract int Seed { get; }

        /// <summary>
        /// 当前绝对 tick（<b>可写</b>：<see cref="WorldTick.ResolveTick(System.Collections.Generic.List{ImpactEvent},bool)"/>
        /// 在 <c>advanceTick=true</c> 时 <c>++</c>；其他场合只读）。
        ///
        /// <para>
        /// <b>为何不用 <c>private set</c></b>：WorldTick 是与 WorldState 平级的装配组件，
        /// 推进 tick 的归属落在 WorldTick（按 tick 结算器）。抽象基类不强制 setter
        /// 公开，但宿主实现若想限制外部修改，应在自家实现里设 <c>private set</c>。
        /// </para>
        /// </summary>
        public abstract int CurrentTick { get; set; }

        /// <summary>
        /// 取指定 id 的势力对象。
        ///
        /// <para>
        /// 返回 <c>object</c>：引擎不 cast，由 <see cref="WorldStateReader"/>
        /// 按 <see cref="NationField"/> 协议反射读取宿主 NationState 的字段。
        /// </para>
        ///
        /// <para>
        /// 势力不存在 = 返回 <c>null</c>（<see cref="WorldStateReader"/> 把它判为
        /// 结构性破坏 —— <c>TryGetNationValue</c> 返回 false）。
        /// </para>
        /// </summary>
        public abstract object GetNation(string nationId);
    }
}