// IAgentRegistry.cs · ShadowEmpire.Sim · 主体注册表
//
// 设计来源：docs/engine/03-decision-system.md §2.1.3 / §4.3.1 / §8
//
// 关键设计：
//   * 装配期一次性校验 LlmCapable=true 数量 ≤ MaxLlmCapableAgents
//   * 运行时提供 LlmCandidates() 迭代器 —— 战略 tick 直接 foreach
//   * 不动现有 IAgent / BehaviorCatalog —— 现有契约保留
//   * 稳定排序：LlmCandidates() 按 (AgentId asc) 字典序返回（README 硬约束 6）
//
// 设计纪律：
//   * 不依赖任何调用方项目
//   * 注册表是 readonly —— 装配后不可改（避免 LlmCapable 在 tick 中漂移）

using System;
using System.Collections.Generic;

namespace ShadowEmpire.Sim
{
    /// <summary>
    /// 主体注册表（2026-XX · 性能基线版）。
    ///
    /// <para>
    /// 引擎只观察主体的 id 与 LLM 资格；具体内容由调用方实现决定。
    /// </para>
    ///
    /// <para>
    /// <b>装配期校验</b>：构造时静态校验 <c>LlmCapable=true</c> 的主体数
    /// ≤ <see cref="ISimLoopConfig.MaxLlmCapableAgents"/>；超出抛
    /// <see cref="SimConfigurationException"/>。这是防止调用方误把 500 个主体
    /// 标 <c>LlmCapable=true</c> 导致单 tick LLM 调用 = 1000+ 的护栏。
    /// </para>
    /// </summary>
    public sealed class AgentRegistry
    {
        private readonly Dictionary<int, IAgent> _byId;
        private readonly List<IAgent> _llmCapable;
        private readonly ISimLoopConfig _config;

        public AgentRegistry(IEnumerable<IAgent> agents, ISimLoopConfig config)
        {
            if (agents == null) throw new ArgumentNullException(nameof(agents));
            if (config == null) throw new ArgumentNullException(nameof(config));

            _config = config;
            _byId = new Dictionary<int, IAgent>();
            _llmCapable = new List<IAgent>();

            foreach (var a in agents)
            {
                if (a == null) continue;
                if (_byId.ContainsKey(a.Id))
                    throw new SimConfigurationException(
                        $"Duplicate agent id {a.Id} in registry");

                _byId.Add(a.Id, a);

                // 提取 LLM 候选 (通过可选接口 ILlmCapableAgent)
                if (a is ILlmCapableAgent lca && lca.LlmCapable)
                {
                    if (lca.IsPlayer)
                    {
                        // 玩家不能进 LLM 候选 —— 玩家决策由人类驱动
                        continue;
                    }
                    _llmCapable.Add(a);
                }
            }

            // 性能护栏：硬上限校验
            if (_llmCapable.Count > _config.MaxLlmCapableAgents)
            {
                throw new SimConfigurationException(
                    $"Too many LLM-capable agents: {_llmCapable.Count} > {_config.MaxLlmCapableAgents}. " +
                    $"Reduce LlmCapable=true subjects or raise MaxLlmCapableAgents.");
            }

            // 稳定排序：按 AgentId asc
            _llmCapable.Sort((a, b) => a.Id.CompareTo(b.Id));
        }

        /// <summary>所有主体的稳定序列 (id asc)。</summary>
        public IEnumerable<IAgent> All()
        {
            var ids = new List<int>(_byId.Keys);
            ids.Sort();
            foreach (var id in ids) yield return _byId[id];
        }

        /// <summary>
        /// LLM 候选主体 (LlmCapable=true 且 IsPlayer=false)，已按 id 排序。
        /// 战略层并行调度直接 foreach 本集合 —— 性能基线 2000→~20。
        /// </summary>
        public IReadOnlyList<IAgent> LlmCandidates() => _llmCapable;

        /// <summary>取指定 id 的主体；不存在返回 null。</summary>
        public IAgent Get(int agentId)
        {
            return _byId.TryGetValue(agentId, out var a) ? a : null;
        }

        public int Count => _byId.Count;
        public int LlmCapableCount => _llmCapable.Count;
    }
}