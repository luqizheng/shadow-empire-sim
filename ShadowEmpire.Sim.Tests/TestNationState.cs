// TestNationState.cs · ShadowEmpire.Sim.Tests · 引擎测试侧的势力状态测试桩。
//
// 它扮演"调用方的势力状态对象"：引擎侧 NationState 已删除（那是游戏内容类型），
// 但 WorldState.Nations 的 value 类型是 object，条件求值要反射读它的数值字段。
// 因此测试需要一份形状合适的对象，用于：
//   * WorldState.Nations 的占位
//   * 验证 WorldStateReader 的反射读字段契约（PathCondition / 条件求值）
//   * 演示 IImpactResolver.ApplyImpact 的 object 接缝
//
// 2026-09 抽象清理：字段名改为中性值。此前这些字段名逐字对齐引擎侧的
// NationField 常量（factionHawkPower / vacHawkSide / playerCredibility …），
// 而该常量表已随 NationField 一并删除 —— 字段名属**调用方的数据模型**，
// 引擎不提供字段名表（见 Conditions.WorldContext.TryGetNationValue 头注）。
// 改成 alpha/beta/gamma/delta 正是为了证明这一点：引擎按**调用方给的任意名字**
// 反射，不要求任何预设词汇。

namespace ShadowEmpire.Sim.Tests
{
    /// <summary>
    /// 引擎测试侧的势力状态测试桩。
    ///
    /// <para>
    /// <b>字段命名契约</b>：字段名<b>由调用方自定</b>，引擎侧没有常量表。
    /// 引擎的 <c>WorldStateReader</c> 按传入的字符串去本对象上找同名 public
    /// 属性或字段（大小写敏感）。条件求值传入什么名字，就读什么名字。
    /// </para>
    ///
    /// <para>
    /// <b>只保留 4 个字段</b>：引擎测试只验证机制（反射能读、读不到就报结构性破坏），
    /// 不验证调用方的数据模型长什么样。本桩原先有 14 个字段，其中 10 个从未被任何
    /// 测试或 demos 引用，已删除。
    /// </para>
    /// </summary>
    public sealed class TestNationState : ITarget
    {
        // 字段名是**调用方选的**。引擎不认识这些名字，只按字符串反射查找。
        // TargetAdapter.AsTarget() 通过 cast 提取 Id。
        public string Id { get; set; }
        public string Name { get => Id; set => Id = value; }

        public float alpha { get; set; }
        public float beta { get; set; }
        public float gamma { get; set; }
        public float delta { get; set; }
    }
}
