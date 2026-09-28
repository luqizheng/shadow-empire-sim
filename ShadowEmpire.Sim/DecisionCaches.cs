// DecisionCaches.cs · ShadowEmpire.Sim · 决策缓存与目标画像缓存
//
// 设计来源：docs/engine/03-decision-system.md §6 / §7
//            docs/engine/adr-0010-decision-system.md D8 / D9
//
// 两个缓存的定位完全不同：
//   IDecisionCache      —— 跨 tick 复用「同一情境下的同一决策」，省 LLM 调用
//   ITargetProfileCache —— 单次战略决策内复用「目标画像」，省 prompt 组装
//
// 关键不变量：
//   1. 两者都是**派生数据**，丢了不影响真相（可从世界史重建）。
//   2. 缓存键必须含 worldSeed —— 防止跨存档污染。
//   3. 目标画像缓存是**一次性**的：跨 tick 丢弃（见 D8 理由）。
//   4. 缓存不参与可复现性判定 —— 命中与未命中必须产出**相同**结果。

using System;
using System.Collections.Generic;

namespace ShadowEmpire.Sim
{
    // ==================================================================
    // 决策缓存
    // ==================================================================

    /// <summary>决策缓存键（内容寻址）。</summary>
    public readonly struct DecisionCacheKey : IEquatable<DecisionCacheKey>
    {
        public readonly int AgentId;
        public readonly int Tick;
        public readonly ulong ViewHash;     // 世界投影哈希
        public readonly ulong PromptHash;   // prompt 内容哈希

        public DecisionCacheKey(int agentId, int tick, ulong viewHash, ulong promptHash)
        {
            AgentId = agentId;
            Tick = tick;
            ViewHash = viewHash;
            PromptHash = promptHash;
        }

        public bool Equals(DecisionCacheKey other)
        {
            return AgentId == other.AgentId
                && Tick == other.Tick
                && ViewHash == other.ViewHash
                && PromptHash == other.PromptHash;
        }

        public override bool Equals(object obj)
        {
            return obj is DecisionCacheKey k && Equals(k);
        }

        public override int GetHashCode()
        {
            unchecked
            {
                int h = AgentId;
                h = (h * 397) ^ Tick;
                h = (h * 397) ^ (int)(ViewHash ^ (ViewHash >> 32));
                h = (h * 397) ^ (int)(PromptHash ^ (PromptHash >> 32));
                return h;
            }
        }

        public override string ToString()
        {
            return string.Format(
                System.Globalization.CultureInfo.InvariantCulture,
                "agent={0} tick={1} view=0x{2:X16} prompt=0x{3:X16}",
                AgentId, Tick, ViewHash, PromptHash);
        }
    }

    /// <summary>
    /// 决策缓存接缝(ADR-0010 D9)。
    /// </summary>
    public interface IDecisionCache
    {
        /// <summary>命中返回 true。</summary>
        bool TryGet(DecisionCacheKey key, out IReadOnlyList<ResolvedAction> actions);

        /// <summary>写入（重复写覆盖 —— 同键结果必然相同，不构成不一致）。</summary>
        void Put(DecisionCacheKey key, IReadOnlyList<ResolvedAction> actions);
    }

    /// <summary>不缓存 —— 每次都重新决策（最安全，回放最可信）。</summary>
    public sealed class NullDecisionCache : IDecisionCache
    {
        public static readonly NullDecisionCache Instance = new NullDecisionCache();

        public bool TryGet(DecisionCacheKey key, out IReadOnlyList<ResolvedAction> actions)
        {
            actions = null;
            return false;
        }

        public void Put(DecisionCacheKey key, IReadOnlyList<ResolvedAction> actions) { }
    }

    /// <summary>
    /// 进程内决策缓存。
    ///
    /// <para>
    /// <b>不变量：命中与未命中必须产出相同结果</b>。因为
    /// <c>Temperature=0 + Seed=WorldSeed</c> 时，同键的 LLM 决策必然相同。
    /// 若调用方改了这两项，缓存就会撒谎 —— 所以键里必须含 <c>PromptHash</c>，
    /// 且 <c>Seed</c> 由引擎从 <c>WorldSeed</c> 派生（不可覆盖）。
    /// </para>
    /// </summary>
    public sealed class InMemoryDecisionCache : IDecisionCache
    {
        private readonly Dictionary<DecisionCacheKey, IReadOnlyList<ResolvedAction>> _map
            = new Dictionary<DecisionCacheKey, IReadOnlyList<ResolvedAction>>();

        private readonly int _maxEntries;

        /// <summary>命中次数（诊断用）。</summary>
        public int HitCount { get; private set; }

        /// <summary>未命中次数（诊断用）。</summary>
        public int MissCount { get; private set; }

        public int Count => _map.Count;

        public InMemoryDecisionCache(int maxEntries = 4096)
        {
            if (maxEntries <= 0)
                throw new SimConfigurationException(
                    $"InMemoryDecisionCache maxEntries must be positive, got {maxEntries}");
            _maxEntries = maxEntries;
        }

        public bool TryGet(DecisionCacheKey key, out IReadOnlyList<ResolvedAction> actions)
        {
            if (_map.TryGetValue(key, out actions))
            {
                HitCount++;
                return true;
            }
            MissCount++;
            actions = null;
            return false;
        }

        public void Put(DecisionCacheKey key, IReadOnlyList<ResolvedAction> actions)
        {
            // 简单容量控制：满了就清空（LRU 需要访问序，收益不抵复杂度）
            if (_map.Count >= _maxEntries) _map.Clear();
            _map[key] = actions ?? Array.Empty<ResolvedAction>();
        }

        public void Clear()
        {
            _map.Clear();
            HitCount = 0;
            MissCount = 0;
        }
    }

    /// <summary>决策缓存键构造器（FNV-1a 64）。</summary>
    public static class DecisionCacheKeys
    {
        /// <summary>
        /// 构造决策缓存键。
        /// </summary>
        /// <param name="worldSeed">世界种子 —— 防止跨存档污染。</param>
        public static DecisionCacheKey Build(
            int worldSeed, int agentId, int tick, ulong viewHash, string systemPrompt,
            string userPrompt)
        {
            // promptHash 混入 worldSeed —— 同一 prompt 在不同存档里是不同决策
            ulong h = Fnv1a64((ulong)(uint)worldSeed, systemPrompt);
            h = Fnv1a64(h, userPrompt);
            return new DecisionCacheKey(agentId, tick, viewHash, h);
        }

        internal static ulong Fnv1a64(ulong seed, string s)
        {
            unchecked
            {
                ulong h = seed == 0 ? 14695981039346656037UL : seed;
                if (s == null) return h;
                for (int i = 0; i < s.Length; i++)
                {
                    h ^= s[i];
                    h *= 1099511628211UL;
                }
                return h;
            }
        }
    }

    // ==================================================================
    // 目标画像缓存
    // ==================================================================

    /// <summary>
    /// 目标画像 —— 主体对某个目标的**认知摘要**（LLM prompt 的原料）。
    ///
    /// <para>
    /// 构造公开，因为**调用方**要造它（引擎不知道画像由什么字段构成）。
    /// <see cref="SourceViewHash"/> 由缓存填写，构造者不用管。
    /// </para>
    /// </summary>
    public sealed class TargetProfile
    {
        public int TargetId { get; set; }

        /// <summary>主体对该目标的关系标签（来自 RelationChangedFact）。</summary>
        public string Relation { get; set; }

        /// <summary>已知的势力字段（路径 → PayloadRef），由调用方提供。</summary>
        public IReadOnlyDictionary<string, PayloadRef> Fields { get; set; }

        /// <summary>最近互动摘要（自由文本，由调用方渲染）。</summary>
        public string RecentHistory { get; set; }

        /// <summary>画像构造时的世界哈希 —— 世界变了画像即失效。由缓存填写。</summary>
        public ulong SourceViewHash { get; internal set; }
    }

    /// <summary>
    /// 目标画像提供者（接缝）。
    ///
    /// <para>
    /// 引擎不知道"画像"由什么字段构成 —— 调用方按自己的游戏语义提供。
    /// </para>
    /// </summary>
    public interface ITargetProfileProvider
    {
        /// <summary>为 (观察者, 目标) 构造画像；无信息返回 <c>null</c>。</summary>
        TargetProfile Build(int observerId, int targetId, WorldView view);
    }

    /// <summary>
    /// 目标画像缓存（ADR-0010 D8）—— **一次性**。
    ///
    /// <para>
    /// <b>为什么一次性</b>：跨 tick 复用画像 = LLM 拿着过期认知决策 =
    /// "AI 记得三年前的事"。画像是<b>派生数据</b>，可从世界史重建；
    /// LLM 决策本就低频（每 N tick），重建成本可接受。
    /// </para>
    ///
    /// <para>
    /// <b>失效条件</b>：世界哈希变化（任何事实追加）→ 整个缓存作废。
    /// 这比"按 tick 失效"更严 —— 同一 tick 内若主体间的决策落地了事实，
    /// 后续主体也不该看到过期画像（否则主体间互相偷看）。
    /// </para>
    /// </summary>
    public sealed class DisposableTargetProfileCache : ITargetProfileProvider
    {
        private readonly ITargetProfileProvider _inner;
        private readonly WorldView _view;
        private readonly ulong _viewHash;
        private readonly Dictionary<long, TargetProfile> _map =
            new Dictionary<long, TargetProfile>();

        /// <summary>已构造的画像数（含重复请求）。</summary>
        public int BuildCount { get; private set; }

        /// <summary>缓存命中数。</summary>
        public int HitCount { get; private set; }

        public DisposableTargetProfileCache(ITargetProfileProvider inner, WorldView view)
        {
            _inner = inner ?? throw new ArgumentNullException(nameof(inner));
            _view = view ?? throw new ArgumentNullException(nameof(view));
            _viewHash = view.ComputeHash();
        }

        public TargetProfile Build(int observerId, int targetId, WorldView view)
        {
            // 世界变了 → 画像作废
            if (view == null) view = _view;
            var currentHash = view.ComputeHash();
            if (currentHash != _viewHash)
                throw new SimConfigurationException(
                    "World changed while using DisposableTargetProfileCache — " +
                    "a fresh cache is required per decision (see ADR-0010 D8).");

            long key = ((long)(uint)observerId << 32) | (uint)targetId;
            if (_map.TryGetValue(key, out var cached))
            {
                HitCount++;
                return cached;
            }

            BuildCount++;
            var profile = _inner.Build(observerId, targetId, view);
            if (profile == null) return null;

            profile.SourceViewHash = currentHash;
            _map[key] = profile;
            return profile;
        }

        /// <summary>丢弃全部画像（朝会结束 / 战略决策完成时调用）。</summary>
        public void Dispose()
        {
            _map.Clear();
        }
    }
}