namespace ShadowEmpire.Sim
{
    /// <summary>
    /// <see cref="ITarget"/> 的内联适配器 —— 把任意对象"包"成一个 ITarget(只看 Id)。
    ///
    /// <para>
    /// <b>用途</b>：调用方把 <c>NationState</c> 实例塞进 <see cref="WorldState"/> 时,引擎
    /// 拿到的只是 <c>object</c>(无 game-rule 字段)。当引擎要把 nation 传给
    /// <see cref="IImpactResolver.ApplyImpact"/> 时,先用本适配器把 <c>object</c>
    /// 翻译为 <see cref="ITarget"/>(只取 <c>Id</c> 字段,其余零知识)。
    /// </para>
    ///
    /// <para>
    /// <b>Id 来源</b>：
    /// </para>
    /// <list type="bullet">
    ///   <item>调用方 NationState 若实现了 <see cref="ITarget"/> —— 直接 cast</item>
    ///   <item>否则 —— 引擎抛 <see cref="System.InvalidOperationException"/>，
    ///         要求调用方在自家 NationState 上实现 <see cref="ITarget"/></item>
    /// </list>
    ///
    /// <para>
    /// <b>零侵入保证</b>：调用方 NationState 加 <c>: ITarget</c> + 实现 <c>Id { get; }</c>
    /// 即可，引擎侧零改动。
    /// </para>
    /// </summary>
    public static class TargetAdapter
    {
        /// <summary>把任意 object 包成 ITarget（强制调用方 NationState 实现 ITarget）。</summary>
        public static ITarget AsTarget(object o)
        {
            if (o == null) return null;
            if (o is ITarget t) return t;
            throw new System.InvalidOperationException(
                "对象 " + o.GetType().FullName + " 未实现 ITarget —— 调用方 NationState 必须 : ITarget"
                + "（实现 Id { get; } 即可，引擎只读 Id，零 game-rule 字段依赖）");
        }
    }
}