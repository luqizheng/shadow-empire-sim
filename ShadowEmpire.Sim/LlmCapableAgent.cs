// LlmCapableAgent.cs · ShadowEmpire.Sim · 主体 LLM 能力可选契约
//
// 设计来源：docs/engine/03-decision-system.md §2.1 / §2.1.1 / §2.1.2 / §2.1.3
//
// 关键决策：
//   * **不修改现有 IAgent** —— 它在 2026-XX 评审后已收口为最小集 (Id / Catalog /
//     RngStream / OnPerception / TickIntent)。再加属性违反"最小面"纪律。
//   * 用 **可选接口** (optional interface) 模式: 想跑 LLM 的主体额外实现本接口;
//     不实现 = 默认走战术层 BuiltinAiDriver (零 LLM)。
//   * 性能基线 (2000 主体 / ~20 LLM) 由 ILlmCapableAgent.LlmCapable 在战略 tick
//     做 O(1) 过滤; 引擎装配期做硬上限校验 (MaxLlmCapableAgents, 默认 50)。
//
// 设计纪律（2026-XX · 引擎解耦后）：
//   * 不依赖任何调用方项目; 不硬编码具体势力名 / 人名
//   * 不实现 IDecisionDriver 等"如何决策"的契约 —— 那仍是调用方的事; 引擎只问
//     "这个主体能否进入 LLM 候选集"。

using System;

namespace ShadowEmpire.Sim
{
    /// <summary>
    /// LLM 能力主体契约（2026-XX · 可选接口）。
    ///
    /// <para>
    /// <b>为什么是可选接口而不是 IAgent 上的字段</b>：现有 <see cref="IAgent"/>
    /// 在 2026-XX 评审后已收口为最小集；强行加 <c>LlmCapable</c> 字段会重新引入
    /// "层化子接口"的历史包袱。用可选接口让调用方**按需实现**：
    /// </para>
    /// <list type="bullet">
    ///   <item>想跑 LLM 的主体（主势力 / 关键 NPC）：<c>class MyAgent : IAgent, ILlmCapableAgent { ... }</c></item>
    ///   <item>普通主体（小兵 / 野兽）：<c>class MyAgent : IAgent { }</c></item>
    /// </list>
    ///
    /// <para>
    /// <b>引擎保证</b>：<see cref="LlmCapable"/> 为 <c>true</c> 的主体才有资格进入
    /// 战略层 LLM 候选集；为 <c>false</c>（或不实现本接口）的主体**永不**调 LLM，
    /// 即使其 <c>ILlmStrategicTrigger.ShouldRunStrategic</c> 返回 <c>true</c>。
    /// </para>
    /// </summary>
    public interface ILlmCapableAgent
    {
        /// <summary>
        /// 该主体是否允许进入 LLM 候选集。
        ///
        /// <para>
        /// 真实场景：2000 个主体中约 20 个勾选 true；其余 ~1980 个 false（走战术层）。
        /// 引擎据此过滤 LLM 候选，避免"小兵也跑 LLM"的灾难。
        /// </para>
        /// </summary>
        bool LlmCapable { get; }

        /// <summary>
        /// 该主体是否是玩家。战略层并行调度时排除玩家 —— 玩家决策由 UI / 人类驱动。
        /// </summary>
        bool IsPlayer { get; }
    }

    /// <summary>
    /// SimLoop 配置（2026-XX · 性能护栏）。
    ///
    /// <para>
    /// <b>装配阶段硬校验</b>：<see cref="MaxLlmCapableAgents"/> 是 <c>ILlmCapableAgent.LlmCapable=true</c>
    /// 主体数量的硬上限；超出抛 <see cref="SimConfigurationException"/>。
    /// </para>
    /// </summary>
    public interface ISimLoopConfig
    {
        /// <summary>
        /// LLM 候选主体硬上限。默认 50。装配阶段静态校验：
        /// <code>
        /// if (registry.Count(a =&gt; a.LlmCapable) &gt; MaxLlmCapableAgents)
        ///     throw new SimConfigurationException(...);
        /// </code>
        /// </summary>
        int MaxLlmCapableAgents { get; }

        /// <summary>
        /// 战略层触发节奏（每 N tick 一次）。由游戏制作者注入 —— 不写死。
        /// 例：回合制 = ticksPerDay * 7
        /// </summary>
        int StrategicIntervalTicks { get; }
    }

    /// <summary>
    /// 默认 SimLoop 配置。性能护栏的保守默认值 —— 游戏制作者按需替换。
    /// </summary>
    public sealed class DefaultSimLoopConfig : ISimLoopConfig
    {
        public int MaxLlmCapableAgents { get; set; } = 50;
        public int StrategicIntervalTicks { get; set; } = 7;

        public DefaultSimLoopConfig() { }
        public DefaultSimLoopConfig(int maxLlm, int strategicInterval)
        {
            MaxLlmCapableAgents = maxLlm;
            StrategicIntervalTicks = strategicInterval;
        }
    }

    /// <summary>
    /// 装配期配置错误（2026-XX · 命名统一）。
    /// </summary>
    public class SimConfigurationException : Exception
    {
        public SimConfigurationException(string message) : base(message) { }
        public SimConfigurationException(string message, Exception inner) : base(message, inner) { }
    }
}