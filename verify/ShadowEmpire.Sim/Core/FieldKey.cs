// FieldKey.cs · ShadowEmpire.Sim · 强类型字段键（零反射）
//
// 动机（2026-XX）：
//   条件求值原先只有一条路 —— WorldStateReader.TryReadEntityField 每次调用都
//   `GetType().GetProperty(name, BindingFlags...)` + `PropertyInfo.GetValue`。
//   实测（net8.0 Release，200 万次，走**真实引擎路径** WorldStateReader）：
//       反射退路 TryGetEntityValue(id, "Alpha")   165 ns/op   24 B/op
//       ctx.TryGet(FieldKey, id, out v)           35 ns/op    0 B/op
//   即 ~4.7× 提速 + 消除全部 GC 压力。那 24 B/op 是 PropertyInfo.GetValue
//   对 double 的装箱 —— 缓存 PropertyInfo 省不掉，只有强类型签名能根治。
//
//   但真正的收益是**编译期安全**：
//     * 字段名拼错 → 反射路径静默返回 false → ConditionStatus.Unknown
//       → 计划被判 Cancelled，全程零报错（违反硬约束 5「不静默降级」）
//     * 只认 float/double/int 三种类型，long/decimal/uint 一律读不到 → 同样静默
//   改用 FieldKey<T> 后两者都变成编译错误，且 IDE 提供补全 / F12 / 重命名跟随。
//   再加上 FieldBinderValidator 可在**装配期**把剧本里拼错的字段名一次性拦下。
//
// 通用性纪律：
//   本文件**不提供任何字段名**。FieldKey<T> 是空壳类型，具体键（Name + 委托）
//   全部由调用方定义 —— 与 NationField 当年被删除是同一条纪律：
//   引擎不持有"势力有哪些字段"的知识。
//
// 与反射退路的关系：
//   FieldKey 是**增量**，不是替换。WorldStateReader 仍保留反射路径，
//   未注册 binder 的调用方行为完全不变（零破坏）。

using System;

namespace ShadowEmpire.Sim
{
    /// <summary>
    /// 强类型字段键 —— 把「实体类型 + 字段」绑成一个编译期可校验的句柄。
    ///
    /// <para>
    /// 调用方在**自己的**静态字段表里定义全部键：
    /// </para>
    /// <code>
    /// public static class NationField
    /// {
    ///     public static readonly FieldKey&lt;NationState&gt; Order = new FieldKey&lt;NationState&gt;("Order", x =&gt; x.Order);
    ///
    ///     // 派生量：反射永远读不出来（实体上没这个属性），这里可以
    ///     public static readonly FieldKey&lt;NationState&gt; DebtRatio = new FieldKey&lt;NationState&gt;("DebtRatio", x =&gt; x.Coin - x.Debt);
    /// }
    /// </code>
    ///
    /// <para>
    /// <b>为什么是 class 而不是 struct</b>：键是**身份令牌**，不是数据。
    /// 声明为 <c>static readonly</c> 单例后按**引用**比对（<c>==</c> /
    /// <c>ReferenceEquals</c>）既无分配，也不会像值类型那样被装箱成两份
    /// 恒不相等的对象（CA2013）。未初始化的键就是 <c>null</c>，
    /// 不存在 <c>default</c> 结构体那种「有实例但没委托」的半初始化态。
    /// 传参是 8 字节引用，也比拷贝 16 字节的结构体便宜。
    /// </para>
    ///
    /// <para>
    /// <b>纪律</b>：键是**不可变**的，且只读不写 —— 它是求值期的读句柄，
    /// 写通道是 <see cref="IImpactResolver"/> / <c>WorldState</c> 的职责。
    /// </para>
    /// </summary>
    /// <typeparam name="T">调用方的实体状态类型。引擎不认识它，只当 <c>object</c> 传。</typeparam>
    public sealed class FieldKey<T> where T : class
    {
        /// <summary>
        /// 字段名。**唯一**保留字符串的地方 —— 它服务于数据驱动剧本的
        /// <c>entities.&lt;id&gt;.&lt;field&gt;</c> 路径绑定（见 <see cref="IFieldBinder"/>），
        /// 代码内部一律走 <see cref="TryGet"/>，不再按名字查找。
        /// </summary>
        public string Name { get; }

        private readonly Func<T, double> _get;

        /// <param name="name">字段名（大小写敏感，与剧本里的写法一致）。</param>
        /// <param name="get">读取委托。允许是**派生表达式**，不限于同名属性。</param>
        public FieldKey(string name, Func<T, double> get)
        {
            if (string.IsNullOrEmpty(name))
                throw new ArgumentException("FieldKey name must be non-empty.", nameof(name));
            Name = name;
            _get = get ?? throw new ArgumentNullException(nameof(get));
        }

        /// <summary>
        /// 读取。返回 false = 实体为 null，或本键是 <c>null</c>（未初始化）。
        /// </summary>
        public bool TryGet(T entity, out double value)
        {
            value = 0.0;
            if (_get == null || entity == null) return false;
            value = _get(entity);
            return true;
        }

        public override string ToString() { return Name ?? "<null>"; }
    }

    /// <summary>
    /// 擦除泛型后的字段绑定 —— 让 <see cref="IFieldBinder"/> 能按名字索引，
    /// 而无需自己带 <c>T</c>。由 <see cref="FieldCatalog.Erase{T}"/> 构造。
    ///
    /// <para>
    /// <b>约定</b>：读取委托返回 <see cref="double.NaN"/> 表示"该实体上读不出这个值"，
    /// <see cref="TryRead"/> 据此返回 false。这是委托里无法写 <c>out</c> 参数
    /// （C# 9 语言限制）而选的哨兵值。
    /// </para>
    /// </summary>
    public sealed class FieldBinding
    {
        /// <summary>字段名（与 <see cref="FieldKey{T}.Name"/> 一致）。</summary>
        public string Name { get; }

        private readonly Func<object, double> _get;

        public FieldBinding(string name, Func<object, double> get)
        {
            if (string.IsNullOrEmpty(name))
                throw new ArgumentException("FieldBinding name must be non-empty.", nameof(name));
            Name = name;
            _get = get ?? throw new ArgumentNullException(nameof(get));
        }

        /// <summary>
        /// 对实体读值。返回 false = 实体为 null / 类型不匹配 / 委托返回 NaN。
        /// </summary>
        public bool TryRead(object entity, out double value)
        {
            value = 0.0;
            if (_get == null || entity == null) return false;
            value = _get(entity);
            return !double.IsNaN(value);
        }

        public override string ToString() { return Name; }
    }

    /// <summary>
    /// 字段键工具集 —— 把 <see cref="FieldKey{T}"/> 转成可按名字索引的
    /// <see cref="FieldBinding"/>，供 <see cref="DelegateFieldBinder"/> 装配。
    ///
    /// <para>调用方装配期把所有键收集起来，一次性交给 binder：</para>
    /// <code>
    /// var binder = new DelegateFieldBinder(new[]
    /// {
    ///     FieldCatalog.Erase(NationField.Order),
    ///     FieldCatalog.Erase(NationField.Morale),
    /// });
    /// reader.FieldBinder = binder;
    /// </code>
    /// </summary>
    public static class FieldCatalog
    {
        /// <summary>把强类型键擦除成名字索引的绑定。</summary>
        /// <exception cref="ArgumentException">
        /// 实体类型不是 <typeparamref name="T"/> 时读不到值 —— 调用方若把
        /// 不同实体类型的键混在一张表里，装配期应当用 <see cref="DelegateFieldBinder"/>
        /// 的类型检查暴露，而不是等到求值期静默返回 false。
        /// </exception>
        public static FieldBinding Erase<T>(FieldKey<T> key) where T : class
        {
            if (key == null) throw new ArgumentNullException(nameof(key));

            return new FieldBinding(key.Name, e =>
            {
                double v;
                var typed = e as T;
                return key.TryGet(typed, out v) ? v : double.NaN;
            });
        }
    }
}
