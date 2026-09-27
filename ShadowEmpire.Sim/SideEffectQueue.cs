using System;
using System.Collections.Generic;

namespace ShadowEmpire.Sim
{
    /// <summary>
    /// D11 副作用队列（2026-09-23 §14 评审单 Q5-A + Q8-A 拍板）
    ///
    /// <para>
    /// Q5-A 拍板：副作用队列封顶 = 15 条
    /// Q8-A 拍板：副作用揭示 = 只走 feedbackQueue（不走 OccurredEvent）
    /// </para>
    /// </summary>
    public static class SideEffectQueue
    {
        public const int MaxQueueSize = 15;  // Q5-A 拍板

        /// <summary>副作用记录（累积后果）。</summary>
        public sealed class SideEffect
        {
            public int Id { get; set; }
            public string Action { get; set; }
            public string SourceId { get; set; }  // 源自哪个 tick
            public float ImpactValue { get; set; }
            public int CreatedTick { get; set; }
        }

        /// <summary>
        /// 副作用队列（Q5-A · 15 条封顶 · FIFO 溢出策略）。
        /// </summary>
        public sealed class Queue
        {
            private readonly Queue<SideEffect> _queue = new Queue<SideEffect>();

            public int Count => _queue.Count;
            public bool IsFull => _queue.Count >= MaxQueueSize;

            /// <summary>
            /// 入队（FIFO 溢出 · 溢出时立即揭示最早的）。
            /// </summary>
            public void Enqueue(SideEffect effect)
            {
                if (_queue.Count >= MaxQueueSize)
                {
                    // FIFO: 移除最早的副作用并立即揭示
                    var oldest = _queue.Dequeue();
                    OnReveal(oldest);
                }
                _queue.Enqueue(effect);
            }

            /// <summary>
            /// 揭示最早的副作用（Q5-A · 溢出策略）。
            /// </summary>
            public SideEffect Dequeue()
            {
                return _queue.Count > 0 ? _queue.Dequeue() : null;
            }

            /// <summary>
            /// 揭示回调（Q8-A · 通过 feedbackQueue 揭示）。
            /// </summary>
            public event Action<SideEffect> OnReveal;

            /// <summary>
            /// 清空队列。
            /// </summary>
            public void Clear() => _queue.Clear();
        }

        /// <summary>
        /// 副作用是否应该入队（Q5-A · 封顶判定）。
        /// </summary>
        public static bool ShouldEnqueue(int currentCount, int maxSize = MaxQueueSize)
        {
            return currentCount < maxSize;
        }
    }
}
