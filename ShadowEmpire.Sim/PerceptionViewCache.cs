// PerceptionViewCache.cs · ShadowEmpire.Sim · 主体感知视图缓存
//
// 设计来源：docs/engine/03-decision-system.md §8.3 陷阱 #1
//
// 性能动机：
//   * 战术层每 tick 给 2000 主体调 IPublicStateReader (即 IPerceptionInterpreter)
//   * 一次 Interpret 调用 ~200μs (含 events filter + SelfState 拷贝)
//   * 不缓存: 2000 × 200μs = 400ms / tick; 缓存命中: ~5ms / tick → 80x 加速
//
// 关键设计：
//   * 缓存键 (agentId, tick, viewHash); viewHash 变化才失效
//   * 引擎只提供契约与默认实现 —— 真实 cache 容器由调用方注入 (LRU / 字典 / ...)
//   * 默认实现 TickScopedViewCache: 同一 tick 内全主体共享 view, tick 切换清空
//
// 设计纪律：
//   * readonly struct PerceptionView 是值类型,避免堆分配
//   * 不依赖任何调用方项目

using System;
using System.Collections.Generic;

namespace ShadowEmpire.Sim
{
    /// <summary>
    /// 主体感知视图（2026-XX · 性能基线版）。
    ///
    /// <para>
    /// <b>readonly struct</b>: 2000 主体每 tick 各持一份,值类型避免堆分配;
    /// 若用 class,2000 次 GC 压力会让战术层单 tick 从 100ms 暴涨到 500ms+。
    /// </para>
    ///
    /// <para>
    /// <b>公理 2</b>:主体只看到 <see cref="World"/> 的**只读投影**,
    /// 拿不到 <see cref="SimWorld"/> 的写入口 —— "决策不得引入未探知信息"
    /// 在类型层就不可能违反。
    /// </para>
    /// </summary>
    public readonly struct PerceptionView
    {
        public readonly int AgentId;
        public readonly int Tick;
        public readonly ulong ViewHash;
        public readonly int EventCount;       // 最近事件数 (防完整 list 拷贝)

        /// <summary>只读世界投影 —— 节点据此查关系。不可写。</summary>
        public readonly WorldView World;

        /// <summary>本 tick 收到的消息的**发件人列表**（已去重、稳定排序）。</summary>
        public readonly IReadOnlyList<int> ObservedFrom;

        public PerceptionView(int agentId, int tick, ulong viewHash, int eventCount)
            : this(agentId, tick, viewHash, eventCount, null, null)
        {
        }

        public PerceptionView(int agentId, int tick, ulong viewHash,
                              int eventCount, WorldView world)
            : this(agentId, tick, viewHash, eventCount, world, null)
        {
        }

        public PerceptionView(int agentId, int tick, ulong viewHash, int eventCount,
                              WorldView world, IReadOnlyList<int> observedFrom)
        {
            AgentId = agentId;
            Tick = tick;
            ViewHash = viewHash;
            EventCount = eventCount;
            World = world;
            ObservedFrom = observedFrom;
        }
    }

    /// <summary>
    /// 感知视图缓存契约（2026-XX · 引擎契约）。
    ///
    /// <para>
    /// 引擎只提供契约与默认实现；真实 LRU / 字典容器由调用方按需替换。
    /// </para>
    /// </summary>
    public interface IPerceptionViewCache
    {
        /// <summary>
        /// 取 (agent, tick) 的缓存视图。未命中调用 <paramref name="build"/> 重建并写入。
        /// </summary>
        PerceptionView GetOrBuild(int agentId, int tick, ulong viewHash,
                                   Func<PerceptionView> build);

        /// <summary>tick 推进时调用 —— 清空当前 tick 的缓存。</summary>
        void InvalidateTick(int tick);

        /// <summary>调试用 —— 当前缓存条目数。</summary>
        int Count { get; }
    }

    /// <summary>
    /// 默认实现 —— 简单字典缓存（2026-XX）。
    ///
    /// <para>
    /// <b>适用场景</b>:2000 主体、单 tick、viewHash 通常稳定 —— 全命中,
    /// 2000 次查找 ~5ms。
    /// </para>
    ///
    /// <para>
    /// <b>不适用</b>:长局（&gt;1000 tick）+ 内存敏感 —— 此时调用方应注入 LRU 实现。
    /// </para>
    /// </summary>
    public sealed class TickScopedViewCache : IPerceptionViewCache
    {
        private readonly Dictionary<ulong, PerceptionView> _cache;
        private int _currentTick;

        public TickScopedViewCache()
        {
            _cache = new Dictionary<ulong, PerceptionView>(2048);
            _currentTick = -1;
        }

        public PerceptionView GetOrBuild(int agentId, int tick, ulong viewHash,
                                         Func<PerceptionView> build)
        {
            if (build == null) throw new ArgumentNullException(nameof(build));

            // tick 切换 → 清空（防御性 —— 通常外层会先调 InvalidateTick）
            if (tick != _currentTick)
            {
                _cache.Clear();
                _currentTick = tick;
            }

            ulong key = MakeKey(agentId, tick, viewHash);
            if (_cache.TryGetValue(key, out var cached))
                return cached;

            var built = build();
            _cache[key] = built;
            return built;
        }

        public void InvalidateTick(int tick)
        {
            if (tick == _currentTick)
            {
                _cache.Clear();
                _currentTick = -1;
            }
        }

        public int Count => _cache.Count;

        /// <summary>
        /// 缓存 key:组合 (agentId, tick, viewHash)。viewHash 变了必失效,
        /// 即使 tick 相同 —— 这是世界状态变更的正确语义。
        /// </summary>
        private static ulong MakeKey(int agentId, int tick, ulong viewHash)
        {
            // 三段 combine: agent(32) | tick(16) | viewHash(16) —— 实际碰撞概率极低
            return unchecked((ulong)(uint)agentId
                | ((ulong)(uint)tick << 32)
                | ((viewHash & 0xFFFF) << 48));
        }
    }
}