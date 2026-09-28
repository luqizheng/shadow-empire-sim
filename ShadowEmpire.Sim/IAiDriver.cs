// IAiDriver.cs · ShadowEmpire.Sim · 决策驱动抽象接口
//
// 设计来源：docs/engine/03-decision-system.md §3 / §3.2 / §4
//
// 关键决策：
//   * **引擎不绑 LLamaSharp NuGet** —— 保持 README 硬约束 1 (零反向依赖)
//   * 引擎只暴露接口契约 IAiDriver + LlmCallOptions 数据形状
//   * 宿主层 (Nirvana.Core / NeoHarbor.Game) 引用 LLamaSharp 并实现具体驱动
//   * 引擎侧 LlmDecisionDriver 抽象基类**不引用** LLamaContext,仅定义协议
//
// 设计纪律：
//   * 不依赖任何宿主项目
//   * 不引用 LLamaSharp / OpenAI / Anthropic 等任何 vendor SDK
//   * 提供给宿主的实现自由度 —— 不同游戏可以选不同 vendor

using System.Threading;
using System.Threading.Tasks;

namespace ShadowEmpire.Sim
{
    /// <summary>
    /// 战略层 LLM 调用选项（2026-XX · 引擎契约）。
    ///
    /// <para>
    /// 引擎只声明**数据形状**，不引用任何 vendor SDK。具体实现在宿主层
    /// （Nirvana.Core / NeoHarbor.Game）注入 —— 它们引用 LLamaSharp NuGet。
    /// </para>
    /// </summary>
    public sealed class LlmCallOptions
    {
        public int     MaxTokens     { get; set; } = 1024;
        public float   Temperature   { get; set; } = 0f;     // 回放要求严格 = 0
        public uint    Seed          { get; set; }            // 派生自 worldSeed
        public string[] StopSequences { get; set; } = new[] { "</actions>" };
    }

    /// <summary>
    /// LLM 文本响应（2026-XX · 引擎契约）。
    /// </summary>
    public sealed class LlmReply
    {
        public string Text   { get; set; }
        public int    Tokens { get; set; }
    }

    /// <summary>
    /// 决策驱动接口（2026-XX · 引擎契约）。
    ///
    /// <para>
    /// 引擎侧两个内置实现：
    /// <list type="bullet">
    ///   <item><c>BuiltinAiDriver</c> —— 战术层用，纯规则（零 LLM）</item>
    ///   <item><c>LlmDecisionDriverBase</c> —— 战略层用，宿主实现 LLM 调用</item>
    /// </list>
    /// </para>
    /// </summary>
    public interface IAiDriver
    {
        /// <summary>该驱动所属主体（仅用于日志 / 调试）。</summary>
        int OwningAgentId { get; }

        /// <summary>
        /// 异步决策 —— 给定主体 + view, 返回动作列表。
        /// 战术层返回 Task.FromResult (零 LLM)。
        /// 战略层 await LLamaSharp 调用。
        /// </summary>
        Task<System.Collections.Generic.IReadOnlyList<ResolvedAction>> DecideAsync(
            PerceptionView view,
            CancellationToken ct);
    }

    /// <summary>
    /// LLM 决策驱动抽象基类（2026-XX · 引擎契约）。
    ///
    /// <para>
    /// <b>为什么是 abstract 而非 sealed</b>：LLM SDK 选择是宿主责任 —— 引擎不绑
    /// LLamaSharp 也不绑 OpenAI。宿主层派生本类,在子类里调用具体 SDK。
    /// </para>
    ///
    /// <para>
    /// <b>协议</b>：<see cref="CallLlmAsync"/> 由宿主实现;引擎侧保证调用前后
    /// <see cref="BeginCall"/> / <see cref="EndCall"/> 配对（用于日志 + 性能监控）。
    /// </para>
    /// </summary>
    public abstract class LlmDecisionDriverBase : IAiDriver
    {
        public int OwningAgentId { get; protected set; }

        protected LlmDecisionDriverBase(int owningAgentId)
        {
            OwningAgentId = owningAgentId;
        }

        /// <summary>渲染系统 prompt —— 由派生类按 view.Self.Archetype 实现。</summary>
        protected abstract string RenderSystemPrompt();

        /// <summary>渲染用户 prompt —— 派生类把 view 翻译成 LLM 看得懂的格式。</summary>
        protected abstract string RenderUserPrompt(PerceptionView view);

        /// <summary>
        /// 调用 LLM —— **派生类在此注入具体 SDK** (LLamaSharp / OpenAI / ...)。
        /// 引擎不调任何 LLM SDK; 它只等宿主实现返回文本。
        /// </summary>
        protected abstract Task<LlmReply> CallLlmAsync(
            string systemPrompt,
            string userPrompt,
            LlmCallOptions opts,
            CancellationToken ct);

        /// <summary>把 LLM 回复解析为 ResolvedAction 列表 —— 由派生类实现。</summary>
        protected abstract System.Collections.Generic.IReadOnlyList<ResolvedAction> ParseActions(
            LlmReply reply, PerceptionView view);

        public async Task<System.Collections.Generic.IReadOnlyList<ResolvedAction>> DecideAsync(
            PerceptionView view,
            CancellationToken ct)
        {
            BeginCall();
            try
            {
                var sys = RenderSystemPrompt();
                var usr = RenderUserPrompt(view);
                var reply = await CallLlmAsync(sys, usr, new LlmCallOptions(), ct);
                return ParseActions(reply, view);
            }
            finally
            {
                EndCall();
            }
        }

        /// <summary>调用前 hook —— 默认无操作,宿主可重写以记录日志。</summary>
        protected virtual void BeginCall() { }

        /// <summary>调用后 hook —— 默认无操作。</summary>
        protected virtual void EndCall() { }
    }
}