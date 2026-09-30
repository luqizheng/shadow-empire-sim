// FallbackAiDriver.cs · ShadowEmpire.AiFramework
//
// 职责：LLM 不可用时**自动**切回规则驱动，并让"切过几次"变成可观测事实。
//
// 引擎侧立场（03-decision-system.md §3.4）——
//   草案里有过 FallbackAiDriver，**但没有进入引擎**。引擎的硬约束 5 是
//   「不静默降级」：引擎宁可抛错也不自己吞掉一次 LLM 失败。
//   切换逻辑明确留给调用方。本库就是那个"调用方"。
//
//   注意本库采取的是**折中**而不是纯抛错：
//     * 默认**记录**每次降级（降级计数 + 最后一次原因），可通过 Fallbacked 事件观测；
//     * 但**不静默**—— 降级时触发 onFallback 回调，宿主可以打日志 / 弹提示；
//     * 提供 Strict 模式：一旦降级就抛异常，适合对局内一致性要求高的正式版本。
//   换句话说：降级是**显式声明的**行为，不是伪装成成功的行为。
//
// 纪律：
//   * 不吞异常细节 —— 每次降级把异常原样带出，供上层判定是否需要中止。
//   * 降级后的动作由规则驱动产出，语义与 LLM 路径无关，调用方无需特判。

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using ShadowEmpire.Sim;

namespace ShadowEmpire.AiFramework.Driver
{
    /// <summary>一次降级事件。</summary>
    public sealed class FallbackEvent
    {
        public int AgentId { get; internal set; }
        public int Tick { get; internal set; }
        public string Reason { get; internal set; }
        public Exception Exception { get; internal set; }
    }

    /// <summary>
    /// 降级包装器：优先用 LLM，失败则用规则驱动。
    ///
    /// <para>
    /// 用法：
    /// <code>
    /// var tactical = new BuiltinAiDriver(agentId, new IBehaviorNode[]
    /// {
    ///     new ReactiveDefendNode(agentId),
    ///     new RelationDrivenNode(),   // 动作名由游戏自己定
    ///     new IdleNode(),             // 兜底必须有，否则引擎抛 SimConfigurationException
    /// });
    /// IAiDriver safe = new FallbackAiDriver(llmDriver, tactical, e =&gt; log.Warn(e.Reason));
    /// </code>
    /// </para>
    /// </summary>
    public sealed class FallbackAiDriver : IAiDriver
    {
        private readonly IAiDriver _primary;
        private readonly IAiDriver _secondary;
        private readonly bool _strict;
        private int _fallbackCount;

        /// <param name="primary">首选（通常是 LLM 驱动）。</param>
        /// <param name="secondary">降级目标（通常是 BuiltinAiDriver）。</param>
        /// <param name="onFallback">降级回调，可为 null。</param>
        /// <param name="strict">true = 降级即抛异常，不吞。</param>
        public FallbackAiDriver(IAiDriver primary, IAiDriver secondary,
            Action<FallbackEvent> onFallback = null, bool strict = false)
        {
            _primary = primary ?? throw new ArgumentNullException(nameof(primary));
            _secondary = secondary ?? throw new ArgumentNullException(nameof(secondary));
            _strict = strict;
            OnFallback = onFallback;
        }

        /// <summary>降级回调。宿主应在此打日志——降级是异常状态，不是正常路径。</summary>
        public Action<FallbackEvent> OnFallback { get; set; }

        /// <summary>累计降级次数。</summary>
        public int FallbackCount => Volatile.Read(ref _fallbackCount);

        public int OwningAgentId => _primary.OwningAgentId;

        public async Task<IReadOnlyList<ResolvedAction>> DecideAsync(
            PerceptionView view, CancellationToken ct)
        {
            try
            {
                return await _primary.DecideAsync(view, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // 取消是调用方的意图，不是故障 —— 原样上抛
                throw;
            }
            catch (Exception ex)
            {
                Interlocked.Increment(ref _fallbackCount);

                var evt = new FallbackEvent
                {
                    AgentId = OwningAgentId,
                    Tick = view.Tick,
                    Reason = ex.Message,
                    Exception = ex
                };

                if (_strict)
                {
                    throw new SimConfigurationException(
                        $"主体 {OwningAgentId} 在 tick {view.Tick} 的 LLM 决策失败，且 FallbackAiDriver 处于 Strict 模式。" +
                        $"原始错误: {ex.Message}", ex);
                }

                OnFallback?.Invoke(evt);
                return await _secondary.DecideAsync(view, ct).ConfigureAwait(false);
            }
        }
    }
}
