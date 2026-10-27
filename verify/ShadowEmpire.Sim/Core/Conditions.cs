using System;
using System.Collections.Generic;

namespace ShadowEmpire.Sim
{
    // ============================================================================
    // 条件系统 · 接口驱动层（ADR-0008 D6 · 2026-09-21 重构）
    //
    // 重构动机（用户裁定）：
    //   "Condition 应该是一个接口，就提供 IsMatch，返回 true or false 方法就可以。
    //    同时提供一个 WorldContext，提供一些方法用于查询游戏中任意东西。
    //    这样 condition 提供扩写最大可能性。"
    //
    // 分层纪律（硬约束）：
    //   * ICondition       —— 条件语义。不含路径字符串。
    //   * WorldContext     —— 强类型世界查询。**不含 TryRead / 路径字符串**。
    //   * PathCondition    —— 存量 JSON 的适配器。路径字符串**只在这里**。
    //   * PathResolver     —— 路径 → 强类型查询的翻译。只有这一处认识路径语法。
    //
    // 反设计警告：
    //   * 不得往 WorldContext 加 TryRead(string) —— 那会把扩展性锁死在
    //     "路径字符串 + double" 的天花板下，等于回到重构前的状态。
    //   * 不得往 PathCondition.Compare 加新算子来表达新语义（字符串比较、
    //     集合包含等）—— 新语义应当是**新的 ICondition 实现**。
    // ============================================================================

    /// <summary>
    /// 条件接口（ADR-0008 D6 · 2026-09-21 接口化）。
    ///
    /// 求值纪律（硬约束，所有实现必须遵守）：
    ///   1. 纯函数：IsMatch 无副作用，不得修改 ctx / 世界状态
    ///   2. 不消耗 PRNG（确定性 · ADR-0001）
    ///   3. 同一世界状态下重复调用结果一致
    ///   4. 引用的状态必须可被至少一个情报渠道探知（公理 2）
    ///
    /// 扩写指引：新增条件 = 新增一个 ICondition 实现类，
    /// 而不是往枚举 / 解析器里加分支。
    /// </summary>
    public interface ICondition
    {
        /// <summary>
        /// 条件标识。用于证据链留痕（ConditionResult.FailedConditionId）
        /// 与失败定位。同一 ConditionSet 内应唯一。
        /// </summary>
        string Id { get; }

        /// <summary>
        /// 人类可读描述（进证据链 / 因果链 UI）。
        /// 只描述玩家该看到的（公理 2）——不得泄漏未探知的世界真相。
        /// </summary>
        string Describe();

        /// <summary>
        /// 求值。返回 true = 满足。
        /// 纯函数：可重复调用、无副作用、不消耗 PRNG。
        /// </summary>
        bool IsMatch(WorldContext ctx);
    }

    /// <summary>
    /// 条件求值结果的三态（2026-09-21 新增）。
    ///
    /// 为什么需要三态：
    ///   旧实现里"路径读不到"与"读到 0 但条件不满足"都返回 false，
    ///   上层无法区分"目标不存在（结构性破坏）"与"目标存在但不达标"。
    ///   三态把这个区分显式化，且**不依赖路径概念**——
    ///   任何实现都可以报告 Unknown（如"该情报尚未探知"）。
    /// </summary>
    public enum ConditionStatus
    {
        /// <summary>可判定且满足。</summary>
        Match,

        /// <summary>可判定但不满足。</summary>
        Mismatch,

        /// <summary>
        /// 无法判定（引用的目标不存在 / 情报未探知 / 数据缺失）。
        /// 语义 = 结构性破坏信号，上层应判 Cancelled 而非 Waiting。
        /// </summary>
        Unknown,
    }

    /// <summary>
    /// 带状态的求值结果（2026-09-21 新增）。
    /// ICondition 只有 bool IsMatch，本结构供需要区分三态的实现使用。
    /// </summary>
    public struct ConditionVerdict
    {
        public ConditionStatus Status;

        /// <summary>实际值的人类可读形式（Mismatch 时填，供证据链）。</summary>
        public string Actual;

        /// <summary>期望值的人类可读形式（Mismatch 时填，供证据链）。</summary>
        public string Expected;

        public static ConditionVerdict Match()
        {
            return new ConditionVerdict { Status = ConditionStatus.Match };
        }

        public static ConditionVerdict Mismatch(string actual, string expected)
        {
            return new ConditionVerdict
            {
                Status = ConditionStatus.Mismatch,
                Actual = actual,
                Expected = expected,
            };
        }

        public static ConditionVerdict Unknown(string note)
        {
            return new ConditionVerdict
            {
                Status = ConditionStatus.Unknown,
                Actual = note,
                Expected = null,
            };
        }
    }

    /// <summary>
    /// 可报告求值细节的条件（2026-09-21 新增 · 可选实现）。
    ///
    /// ICondition.IsMatch 只需返回 bool；但证据链需要"实际值 / 期望值"。
    /// 实现本接口的条件能给出完整证据；未实现的条件只留 Id + Describe。
    ///
    /// 为什么不把三态塞进 ICondition：
    ///   用户明确要求 ICondition 只有 IsMatch，
    ///   保持接口最小 = 扩展成本最低。需要细节时按需实现本接口。
    /// </summary>
    public interface IConditionDetail
    {
        ConditionVerdict EvaluateDetail(WorldContext ctx);
    }

    /// <summary>
    /// 世界查询上下文（ADR-0008 D6 · 2026-09-21 新增）。
    ///
    /// 这是条件与游戏世界之间的**唯一**通道。
    /// 设计纪律：
    ///   * 只暴露强类型查询方法，**不暴露路径字符串解析**
    ///   * "查询游戏中任意东西" = 需要新查询时**新增方法**，
    ///     而不是扩展一个字符串解析器
    ///   * 方法名表达语义，不表达存储路径
    ///
    /// 当前为 v1 最小集（用户裁定"方法暂时待定"）——
    /// 后续按实际条件需求增量扩充；扩充 = 加方法，不改已有方法签名。
    /// </summary>
    public abstract class WorldContext
    {
        // ---- 时间 ----

        /// <summary>当前绝对 tick（单调递增，无物理时长；历法由调用方层负责）。</summary>
        public abstract int Tick { get; }

        // ---- 实体 ----

        /// <summary>实体是否曾登记过（死亡后仍为 true）。</summary>
        public abstract bool Exists(string entityId);

        /// <summary>
        /// 实体是否存活（未死亡、未解散）。
        /// 注意：这是"现在还在不在"的正确判定入口——
        /// Exists 只表示"曾登记过"。
        /// </summary>
        public abstract bool IsAlive(string entityId);

        /// <summary>实体是否已解散。</summary>
        public abstract bool IsDissolved(string entityId);

        // ---- 实体值查询 ----

        /// <summary>实体是否存在。</summary>
        public abstract bool EntityExists(string entityId);

        /// <summary>
        /// 读取实体的一个数值字段。
        /// 返回 false = 实体或字段不存在（无法判定 → 结构性破坏信号）。
        /// <paramref name="field"/> 是**调用方自定义的字段名**，引擎不提供字段名表：
        /// <see cref="WorldStateReader"/> 按名字反射调用方状态对象的同名 public 属性，
        /// 引擎对具体字段名零知识。
        /// </summary>
        public abstract bool TryGetEntityValue(string entityId, string field, out double value);

        // ---- 强类型查询（2026-XX 新增 · 零反射 · 无破坏）----
        //
        // 本段全部是**非抽象**成员：既有 WorldContext 子类（含 WorldStateReader
        // 与任何外部实现）不需改动即可编译。WorldContext 本身不做泛型参数化 ——
        // 那样会把 ICondition / ConditionEvaluator / PathResolver / EventEngine
        // 全链泛型化，且 C# 泛型参数运行时擦除，引擎侧零收益。
        // 泛型只落在**方法**上：类型参数由调用点提供，传染成本为零。

        /// <summary>
        /// 取实体对象，供上面的强类型查询做 <c>as T</c> 转换。
        ///
        /// <para>
        /// 默认返回 <c>null</c> —— 即"本实现不支持泛型查询"。
        /// <see cref="WorldStateReader"/> 覆写为 <c>_world.GetEntity(entityId)</c>。
        /// 保持非抽象是为了不破坏既有子类。
        /// </para>
        /// </summary>
        public virtual object GetEntityObject(string entityId) { return null; }

        /// <summary>
        /// 强类型取实体。返回 null = 实体不存在或类型不匹配。
        ///
        /// <code>
        /// var nation = ctx.Get&lt;NationState&gt;("beijing");
        /// </code>
        /// </summary>
        public T Get<T>(string entityId) where T : class
        {
            if (string.IsNullOrEmpty(entityId)) return null;
            return GetEntityObject(entityId) as T;
        }

        /// <summary>
        /// 强类型读字段（零反射）。这是 <see cref="TryGetEntityValue"/> 的编译期安全替代：
        /// 字段名由 <see cref="FieldKey{T}"/> 在调用方侧定义，拼错编译不过。
        ///
        /// <para>
        /// 返回 false = 实体不存在 / 类型不匹配 / 键未初始化（<c>default</c>）。
        /// 调用方据此报 <see cref="ConditionStatus.Unknown"/>。
        /// </para>
        /// </summary>
        /// <code>
        /// public bool IsMatch(WorldContext ctx)
        ///     =&gt; ctx.TryGet(NationField.Order, "beijing", out var v) &amp;&amp; v &gt;= 60;
        /// </code>
        public bool TryGet<T>(FieldKey<T> field, string entityId, out double value) where T : class
        {
            value = 0.0;
            if (field == null || string.IsNullOrEmpty(entityId)) return false;
            return field.TryGet(GetEntityObject(entityId) as T, out value);
        }

        /// <summary>强类型读取 + 门槛断言（对应 <see cref="EntityValueAtLeast"/> 的强类型版）。</summary>
        public bool ValueAtLeast<T>(FieldKey<T> field, string entityId, double threshold) where T : class
        {
            double v;
            if (field == null || !TryGet(field, entityId, out v)) return false;
            return v >= threshold;
        }

        /// <summary>强类型读取 + 上限断言（对应 <see cref="EntityValueAtMost"/> 的强类型版）。</summary>
        public bool ValueAtMost<T>(FieldKey<T> field, string entityId, double threshold) where T : class
        {
            double v;
            if (field == null || !TryGet(field, entityId, out v)) return false;
            return v <= threshold;
        }

        // ---- 便利封装（基于上面的抽象方法，非抽象）----

        /// <summary>实体 + 数值门槛的常用断言。</summary>
        public bool EntityValueAtLeast(string entityId, string field, double threshold)
        {
            double v;
            if (!TryGetEntityValue(entityId, field, out v)) return false;
            return v >= threshold;
        }

        /// <summary>实体 + 数值门槛的常用断言（小于等于）。</summary>
        public bool EntityValueAtMost(string entityId, string field, double threshold)
        {
            double v;
            if (!TryGetEntityValue(entityId, field, out v)) return false;
            return v <= threshold;
        }
    }

    /// <summary>
    /// 实体字段名常量。
    /// </summary>
    public static class EntityField
    {
        public const string Exists = "exists";
        public const string Alive = "alive";
    }
}
