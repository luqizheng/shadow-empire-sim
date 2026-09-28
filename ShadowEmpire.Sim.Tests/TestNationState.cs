// TestNationState.cs · ShadowEmpire.Sim.Tests · 引擎测试侧 NationState 测试桩。
//
// 2026-XX 抽象清理：引擎侧 NationState 已被删除（它是游戏内容类型，应由宿主层
// 提供 —— 见 policy/sim/Nirvana.Core/Domain/NationState.cs）。引擎测试需要
// 一份"长得像宿主 NationState"的对象，用于：
//   * WorldState.Nations 的占位（首部字典的 value 类型是 object）
//   * 验证 WorldStateReader 的反射读字段契约（PathCondition / 条件求值）
//   * ScriptedResolver 强转演示 IImpactResolver.ApplyImpact 的 object 接缝
//
// 本测试桩字段名严格对齐引擎侧的 NationField 常量（Conditions.cs）—— 这确保：
//   * 引擎反射读字段契约被验证（字段名 = 协议名）
//   * 宿主 NationState 字段名变迁时，本测试桩若不同步会立即报错
//   * 引擎测试不读数据文件 / 不引用宿主层（承 control-manifest §二）

namespace ShadowEmpire.Sim.Tests
{
    /// <summary>
    /// 引擎测试侧的 NationState 测试桩。
    ///
    /// <para>
    /// <b>字段命名契约</b>：字段名必须与引擎侧 <see cref="NationField"/> 常量值
    /// 完全一致（大小写敏感）。这是引擎与宿主之间的协议 —— 引擎的反射读字段
    /// （<c>WorldStateReader.TryReadNationField</c>）按字段名查找属性。
    /// </para>
    ///
    /// <para>
    /// <b>不实现的字段</b>：宿主 NationState 的字段可能比本测试桩多
    /// （如 SemiColonialIndex / Npcs / MedianStance 等游戏专有字段）。
    /// 引擎测试不验证这些字段 —— 它们属游戏层。
    /// </para>
    /// </summary>
    public sealed class TestNationState : ITarget
    {
        // 字段名严格按引擎侧 NationField 协议值(camelCase) ——
        // 引擎 WorldStateReader 用反射按字段名查找宿主 NationState 的属性。
        // 这是引擎与宿主之间的协议契约。
        //
        // 2026-XX 抽象清理：实现 ITarget (Id) —— 真实宿主 NationState 应同样实现。
        // TargetAdapter.AsTarget() 通过 cast 提取 Id。
        public string Id { get; set; }
        public string Name { get => Id; set => Id = value; }   // Name 与 Id 同义,方便现有 demo
        public float minPopSensitivity { get; set; }
        public float factionHawkPower { get; set; }
        public float factionDovePower { get; set; }
        public float publicWarSupport { get; set; }
        public float fearLevel { get; set; }
        public float stability { get; set; }
        public float vacHawkSide { get; set; }
        public float vacDoveSide { get; set; }
        public float totalForces { get; set; }
        public float supplyBurden { get; set; }
        public float debt { get; set; }
        public float threatPerception { get; set; }
        public float playerCredibility { get; set; }
        public float decisionTendency => (factionHawkPower - factionDovePower) / 100f;
    }
}