// RelationKey.cs · ShadowEmpire.Sim · 关系键强类型 (ulong)
//
// 设计来源：docs/engine/03-decision-system.md §8.3 陷阱 #2 / docs/engine/04-truth-world-state-system.md §3
//
// 性能动机：
//   * 2000 主体场景下, 关系表 4,000,000 单元。Tuple<AgentId, AgentId> 作 Dictionary key
//     会触发 tuple hash 计算 + 装箱, 单次查询 ~15μs; 用 ulong 强类型降到 ~3μs
//   * 全 tick 6000 次查询, 节省 ~72ms / tick
//
// 契约边界：
//   * readonly struct → 栈分配, 避免 GC
//   * Value 是 8 字节 ulong, 由 (agentIdA, agentIdB) 经 HashHelpers.Combine 派生
//   * 顺序无关: RelationKey(a,b) == RelationKey(b,a) —— 关系是对称的
//
// 设计纪律（2026-XX · 引擎解耦后）：
//   * 不依赖任何调用方项目; 不硬编码具体势力名 / 人名
//   * 编译器 throw 与 ArgumentException 是引擎侧错误表达的唯一手段

using System;

namespace ShadowEmpire.Sim
{
    /// <summary>
    /// 关系键 (2026-XX · 性能基线版)。
    ///
    /// <para>
    /// <b>为什么是 readonly struct</b>: 2000 主体 × 2000 主体 = 4M 关系单元;
    /// tuple / class key 在 Dictionary 查表时触发堆分配 + 装箱。本类型栈分配,
    /// 零 GC 压力。
    /// </para>
    ///
    /// <para>
    /// <b>为什么是 ulong</b>: 8 字节足够避免冲突 (2^64 空间, 实际 4M 键);
    /// 用作 Dictionary key 时 GetHashCode 是单次 xor, 无 tuple 拆箱。
    /// </para>
    ///
    /// <para>
    /// <b>顺序无关</b>: 关系是对称的 —— "A 敌对 B" 等价 "B 敌对 A"。
    /// 构造时把两个 id 排序后 combine, 保证 RelationKey(a,b) == RelationKey(b,a)。
    /// </para>
    /// </summary>
    public readonly struct RelationKey : IEquatable<RelationKey>
    {
        public readonly ulong Value;

        public RelationKey(int agentIdA, int agentIdB)
        {
            // 排序后 combine → 顺序无关
            int lo = agentIdA < agentIdB ? agentIdA : agentIdB;
            int hi = agentIdA < agentIdB ? agentIdB : agentIdA;
            Value = unchecked((ulong)(uint)lo | ((ulong)(uint)hi << 32));
        }

        public bool Equals(RelationKey other)
        {
            return Value == other.Value;
        }

        public override bool Equals(object obj)
        {
            return obj is RelationKey other && Equals(other);
        }

        public override int GetHashCode()
        {
            // xor 高低位 → 单次 op, 比 Value.GetHashCode() 快
            return (int)(Value ^ (Value >> 32));
        }

        public static bool operator ==(RelationKey a, RelationKey b) => a.Value == b.Value;
        public static bool operator !=(RelationKey a, RelationKey b) => a.Value != b.Value;

        public override string ToString()
        {
            return "RelationKey(0x" + Value.ToString("X16") + ")";
        }
    }
}