// BehaviorNodes.cs · ShadowEmpire.Sim · 内置 AI 行为节点
//
// 设计来源：docs/engine/03-decision-system.md §3.3 / §5
//
// 核心思想（RelationDrivenNode）：
//   战略层 LLM **写**关系 → 世界史 RelationChangedFact
//   战术层节点 **读**关系 → 直接产动作，零 LLM
//   这把"AI 是否聪明"与"AI 是否调用 LLM"完全解耦。
//
// 关键不变量：
//   1. 战术层**绝不**调 LLM —— 本文件所有节点都是纯函数。
//   2. 节点按 (Priority asc, Id asc) 稳定排序（README 硬约束 6）。
//   3. 关系为"中立"时不产动作，让后续节点处理（不强行决策）。
//   4. 节点不消耗 PRNG，除非显式声明需要。

using System;
using System.Collections.Generic;

namespace ShadowEmpire.Sim
{
    /// <summary>
    /// 行为节点契约(ADR-0010 D3)。
    /// </summary>
    public interface IBehaviorNode
    {
        /// <summary>节点 id(同层排序用)。</summary>
        string Id { get; }

        /// <summary>优先级 —— 数字小者先试。</summary>
        int Priority { get; }

        /// <summary>
        /// 尝试触发。返回 true 表示已决策（<paramref name="actions"/> 有效）；
        /// 返回 false 表示本节点不适用，交由后续节点。
        /// </summary>
        bool TryFire(PerceptionView view, int agentId, IReadOnlyList<int> observedFrom,
                     out IReadOnlyList<ResolvedAction> actions);
    }

    /// <summary>
    /// 关系驱动节点(ADR-0010 D6)—— 战术层的核心。
    ///
    /// <para>
    /// 一句话：<b>依据"我对眼前这个主体的关系"直接产出动作，零 LLM。</b>
    /// </para>
    ///
    /// <example>
    /// 眼前的事：A 看见 B 攻击了 A 的盟友
    ///   ↓
    /// A 查 (A, B) 关系 = hostile
    ///   ↓
    /// 本节点命中 → 输出 "攻击 B"
    /// </example>
    /// </summary>
    public sealed class RelationDrivenNode : IBehaviorNode
    {
        private readonly string _hostileAction;
        private readonly string _alliedAction;
        private readonly string _tradeAction;

        public RelationDrivenNode(
            string hostileAction = "declare_war",
            string alliedAction = "send_aid",
            string tradeAction = "open_trade")
        {
            _hostileAction = hostileAction;
            _alliedAction = alliedAction;
            _tradeAction = tradeAction;
        }

        public string Id => "relation_driven";
        public int Priority => 100;

        public bool TryFire(PerceptionView view, int agentId, IReadOnlyList<int> observedFrom,
                            out IReadOnlyList<ResolvedAction> actions)
        {
            actions = null;

            var world = view.World;
            if (world == null) return false;         // 无世界投影 → 不适用
            if (observedFrom == null || observedFrom.Count == 0) return false;

            // 取最近一个能查到关系的主体
            for (int i = observedFrom.Count - 1; i >= 0; i--)
            {
                int other = observedFrom[i];
                if (other == agentId) continue;      // 自己的信,跳过

                var rel = world.Relation(agentId, other);
                if (rel == null) continue;          // 没记录关系 → 让其他节点

                switch (rel.Kind)
                {
                    case "hostile":
                        actions = new[] { MakeReply(agentId, other, _hostileAction) };
                        return true;

                    case "allied":
                        actions = new[] { MakeReply(agentId, other, _alliedAction) };
                        return true;

                    case "trade":
                        actions = new[] { MakeReply(agentId, other, _tradeAction) };
                        return true;

                    default:
                        // 中立 / 未知 → 不产动作,让后续节点处理
                        continue;
                }
            }

            return false;
        }

        private static ResolvedAction MakeReply(int from, int to, string schema)
        {
            return new ResolvedAction
            {
                AgentId = from,
                Schema = schema,
                Payload = string.Format(
                    System.Globalization.CultureInfo.InvariantCulture,
                    "{{\"target\":{0}}}", to),
            };
        }
    }

    /// <summary>自身濒危节点 —— 调用方标记"in_danger"时撤退。</summary>
    public sealed class ReactiveDefendNode : IBehaviorNode
    {
        private readonly int _selfAgentId;

        public ReactiveDefendNode(int selfAgentId)
        {
            _selfAgentId = selfAgentId;
        }

        public string Id => "reactive_defend";
        public int Priority => 10;              // 最高优先 —— 活着最重要

        public bool TryFire(PerceptionView view, int agentId, IReadOnlyList<int> observedFrom,
                            out IReadOnlyList<ResolvedAction> actions)
        {
            actions = null;
            if (agentId != _selfAgentId) return false;

            var world = view.World;
            if (world == null) return false;

            // 引擎不解释 HP 数值(硬约束:引擎不解析载荷)。
            // 调用方把"濒危"判定结果写进 AgentField("in_danger"),本节点只读这个标记。
            if (world.AgentField(agentId, "in_danger").SizeBytes == 0) return false;

            actions = new[]
            {
                new ResolvedAction
                {
                    AgentId = agentId,
                    Schema = "retreat",
                    Payload = "{\"reason\":\"in_danger\"}",
                }
            };
            return true;
        }
    }

    /// <summary>威胁响应节点 —— 收到攻击类事件就反击。</summary>
    public sealed class ThreatResponseNode : IBehaviorNode
    {
        public string Id => "threat_response";
        public int Priority => 50;

        public bool TryFire(PerceptionView view, int agentId, IReadOnlyList<int> observedFrom,
                            out IReadOnlyList<ResolvedAction> actions)
        {
            actions = null;
            if (observedFrom == null || observedFrom.Count == 0) return false;

            // 无条件反击"最近一个发来消息的主体" —— 具体是否攻击由 ImpactResolver 判
            int last = observedFrom[observedFrom.Count - 1];
            if (last == agentId) return false;

            actions = new[]
            {
                new ResolvedAction
                {
                    AgentId = agentId,
                    Schema = "counter_attack",
                    Payload = string.Format(
                        System.Globalization.CultureInfo.InvariantCulture,
                        "{{\"target\":{0}}}", last),
                }
            };
            return true;
        }
    }

    /// <summary>闲置节点 —— 兜底，永远触发，产出 NoOp。</summary>
    public sealed class IdleNode : IBehaviorNode
    {
        public string Id => "idle";
        public int Priority => int.MaxValue;     // 最后

        public bool TryFire(PerceptionView view, int agentId, IReadOnlyList<int> observedFrom,
                            out IReadOnlyList<ResolvedAction> actions)
        {
            actions = new[]
            {
                new ResolvedAction
                {
                    AgentId = agentId,
                    Schema = "no_op",
                    Payload = "{}",
                }
            };
            return true;
        }
    }

    /// <summary>
    /// 内置 AI 驱动(ADR-0010 D4)—— 战术层默认实现，**零 LLM**。
    ///
    /// <para>
    /// 节点按 <c>(Priority asc, Id asc)</c> 稳定排序后依次尝试；
    /// 第一个返回 true 的节点胜出。全部不适用时抛错（不静默产出 NoOp）——
    /// 除非调用方显式包含 <see cref="IdleNode"/>。
    /// </para>
    /// </summary>
    public sealed class BuiltinAiDriver : IAiDriver
    {
        private readonly List<IBehaviorNode> _nodes;

        public int OwningAgentId { get; private set; }

        public BuiltinAiDriver(int owningAgentId, IEnumerable<IBehaviorNode> nodes)
        {
            if (nodes == null) throw new ArgumentNullException(nameof(nodes));

            _nodes = new List<IBehaviorNode>(nodes);
            if (_nodes.Count == 0)
                throw new SimConfigurationException(
                    $"BuiltinAiDriver for agent {owningAgentId} requires at least one behavior node");

            OwningAgentId = owningAgentId;

            // 稳定排序：Priority asc, Id asc（README 硬约束 6）
            _nodes.Sort((a, b) =>
            {
                int c = a.Priority.CompareTo(b.Priority);
                if (c != 0) return c;
                return string.CompareOrdinal(a.Id, b.Id);
            });
        }

        public int NodeCount => _nodes.Count;

        public System.Threading.Tasks.Task<IReadOnlyList<ResolvedAction>> DecideAsync(
            PerceptionView view, System.Threading.CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();

            var observed = view.ObservedFrom ?? System.Array.Empty<int>();
            foreach (var node in _nodes)
            {
                if (ct.IsCancellationRequested)
                    return System.Threading.Tasks.Task.FromCanceled<IReadOnlyList<ResolvedAction>>(ct);

                IReadOnlyList<ResolvedAction> actions;
                if (node.TryFire(view, OwningAgentId, observed, out actions))
                    return System.Threading.Tasks.Task.FromResult(actions);
            }

            throw new SimConfigurationException(
                $"No behavior node fired for agent {OwningAgentId} " +
                $"(viewHash=0x{view.ViewHash:X16}). Add an IdleNode for fallback.");
        }
    }
}