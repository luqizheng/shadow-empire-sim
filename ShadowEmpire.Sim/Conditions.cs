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

        /// <summary>当前绝对 tick（单调递增，无物理时长；历法由宿主层负责）。</summary>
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

        // ---- 势力 ----

        /// <summary>势力是否存在。</summary>
        public abstract bool NationExists(string nationId);

        /// <summary>
        /// 读取势力的一个数值字段。
        /// 返回 false = 势力或字段不存在（无法判定 → 结构性破坏信号）。
        /// 字段名由游戏层定义（见引擎侧 NationField 常量）。
        /// </summary>
        public abstract bool TryGetNationValue(string nationId, string field, out double value);

        // ---- 特殊条件源（投票 / 玩家确认）----

        /// <summary>投票是否已通过（承 §15.10.3 的 7 票制）。</summary>
        public abstract bool HasPassedVote(VoteRequirement req);

        /// <summary>玩家是否已确认。</summary>
        public abstract bool HasPlayerConfirmation(PlayerConfirmation req);

        // ---- 便利封装（基于上面的抽象方法，非抽象）----

        /// <summary>势力 + 数值门槛的常用断言。</summary>
        public bool NationValueAtLeast(string nationId, string field, double threshold)
        {
            double v;
            if (!TryGetNationValue(nationId, field, out v)) return false;
            return v >= threshold;
        }

        /// <summary>势力 + 数值门槛的常用断言（小于等于）。</summary>
        public bool NationValueAtMost(string nationId, string field, double threshold)
        {
            double v;
            if (!TryGetNationValue(nationId, field, out v)) return false;
            return v <= threshold;
        }
    }

    /// <summary>
    /// 势力字段名常量（2026-09-21 新增）。
    ///
    /// 把路径字符串里的字段名集中到一处，使：
    ///   * 引擎侧不认识"哪个势力"，但认识"有哪些字段"
    ///   * PathResolver 与强类型查询方法共用同一份字段名表
    ///
    /// 说明：字段名属于**数据模型**（引擎侧），势力名属于**游戏数据**（游戏层）。
    /// 这个划分与"枚举留在引擎侧"的裁定一致。
    /// </summary>
    public static class NationField
    {
        public const string FactionHawkPower = "factionHawkPower";
        public const string FactionDovePower = "factionDovePower";
        public const string MinPopSensitivity = "minPopSensitivity";
        public const string PublicWarSupport = "publicWarSupport";
        public const string FearLevel = "fearLevel";
        public const string Stability = "stability";
        public const string VacHawkSide = "vacHawkSide";
        public const string VacDoveSide = "vacDoveSide";
        public const string TotalForces = "totalForces";
        public const string SupplyBurden = "supplyBurden";
        public const string Debt = "debt";
        public const string ThreatPerception = "threatPerception";
        public const string PlayerCredibility = "playerCredibility";
        public const string DecisionTendency = "decisionTendency";
    }

    /// <summary>
    /// 实体字段名常量（2026-09-21 新增）。
    /// </summary>
    public static class EntityField
    {
        public const string Exists = "exists";
        public const string Alive = "alive";
    }
}
