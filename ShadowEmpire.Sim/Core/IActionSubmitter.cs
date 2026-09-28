// IActionSubmitter.cs · ShadowEmpire.Sim · 决策 → 影响动作提交器
//
// 设计来源：docs/engine/03-decision-system.md §3.4 / §8.3 陷阱 #4
//
// 性能动机：
//   * 战术层 2000 主体平均产 2 动作 = 4000 个 ResolvedAction 入队
//   * 单条 Submit 锁争用 ~1μs; 4000 × 1μs = 4ms / tick (可接受)
//   * 但若每条都做 List.Add 触发 capacity 翻倍: 多 5ms / tick
//   * SubmitRange 批量: 1 次锁 + 1 次 capacity 扩容 = 节省 ~5ms
//
// 关键设计：
//   * ActionQueue 是 append-only list, 按入队序 seq 排序
//   * 同一 tick 内 seq 单调递增; tick 切换重置 seq
//   * 不解析 Action 内容 —— 那是 IImpactResolver 的事
//
// 设计纪律：
//   * 不依赖任何调用方项目

using System;
using System.Collections.Generic;

namespace ShadowEmpire.Sim
{
    /// <summary>
    /// 决议动作（2026-XX · 引擎契约）。
    ///
    /// <para>
    /// <b>Schema 字符串</b>：引擎不解析具体动作内容。"order.v1" / "move.v2"
    /// / "no_op" 都是字符串 —— 实际翻译由调用方的 <c>IImpactResolver</c> 决定。
    /// </para>
    /// </summary>
    public sealed class ResolvedAction
    {
        public int     ActionId   { get; set; }
        public int     AgentId    { get; set; }
        public int     Seq        { get; set; }      // 同 tick 内入队序
        public string  Schema     { get; set; }      // "order.v1" / "move.v2" / ...
        public string  Payload    { get; set; }      // JSON 或调用方自定义格式
    }

    /// <summary>
    /// 决策系统 → 影响系统的动作提交器（2026-XX · 引擎契约）。
    ///
    /// <para>
    /// 决策阶段只**收集**动作；"真改世界"统一在 Impact 阶段做。这是
    /// 设计文档 §3.4 "决定 → 影响必须可分离"原则的契约落点。
    /// </para>
    ///
    /// <para>
    /// <b>批量 API</b>：<see cref="SubmitRange"/> 用于战术层 2000 主体
    /// 的批量提交 —— 1 次锁 + 1 次 capacity 扩容, 节省 ~5ms / tick。
    /// </para>
    /// </summary>
    public interface IActionSubmitter
    {
        /// <summary>提交单个动作（决策驱动循环中调用）。</summary>
        void Submit(ResolvedAction action);

        /// <summary>
        /// 批量提交 —— 战术层 2000 主体最常用。实现应:1 次锁 + 1 次 capacity 扩容。
        /// </summary>
        void SubmitRange(IEnumerable<ResolvedAction> actions);

        /// <summary>当前 tick 已提交的动作数。</summary>
        int Count { get; }

        /// <summary>取当前 tick 的动作快照（按入队序）—— Impact 阶段使用。</summary>
        IReadOnlyList<ResolvedAction> DrainForImpact();
    }

    /// <summary>
    /// 默认动作提交器（2026-XX · 简单 append-only list）。
    ///
    /// <para>
    /// <b>线程模型</b>:决策层通常单线程跑（每个 tick 顺序遍历主体）,
    /// 因此本类**不持锁**。如调用方用并行决策,需自己注入同步版本。
    /// </para>
    ///
    /// <para>
    /// <b>DrainForImpact</b>:返回内部 list 的快照（拷贝）并清空;
    /// 调用方拿到稳定快照,后续 Submit 不影响已取出快照。
    /// </para>
    /// </summary>
    public sealed class ActionSubmitter : IActionSubmitter
    {
        private readonly List<ResolvedAction> _queue = new List<ResolvedAction>(4096);
        private int _seq;
        private int _currentTick = -1;

        public int Count => _queue.Count;

        /// <summary>设置当前 tick —— seq 在 tick 切换时重置。</summary>
        public void BeginTick(int tick)
        {
            if (tick == _currentTick) return;
            if (_queue.Count > 0)
                throw new SimConfigurationException(
                    $"ActionSubmitter.BeginTick({tick}) called with {Count} unflushed actions");
            _currentTick = tick;
            _seq = 0;
        }

        public void Submit(ResolvedAction action)
        {
            if (action == null) throw new ArgumentNullException(nameof(action));
            action.Seq = _seq++;
            _queue.Add(action);
        }

        public void SubmitRange(IEnumerable<ResolvedAction> actions)
        {
            if (actions == null) throw new ArgumentNullException(nameof(actions));

            // 预估容量 —— 避免 List.Add 频繁扩容
            if (actions is ICollection<ResolvedAction> col)
                _queue.Capacity = Math.Max(_queue.Capacity, _queue.Count + col.Count);

            foreach (var a in actions)
            {
                if (a == null) continue;
                a.Seq = _seq++;
                _queue.Add(a);
            }
        }

        public IReadOnlyList<ResolvedAction> DrainForImpact()
        {
            var snapshot = _queue.ToArray();
            _queue.Clear();
            return snapshot;
        }
    }
}