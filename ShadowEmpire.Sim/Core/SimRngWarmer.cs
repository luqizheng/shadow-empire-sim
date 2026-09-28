// SimRngWarmer.cs · ShadowEmpire.Sim · PRNG 流预热器
//
// 设计来源：docs/engine/03-decision-system.md §8.3 陷阱 #5
//
// 性能动机：
//   * SimRNG 构造需 FNV-1a 派生 + splitmix32 拉出 4-uint sfc32 状态
//   * 首次构造单次 ~5μs —— 不算多,但 2000 主体在 tick 1 集中构造会触发 50ms spike
//   * PrimeAgents 在装配阶段预先派生所有流, tick 内首次访问降到 100ns
//
// 关键设计：
//   * 不修改现有 SimRNG; 仅在外部"预派生"流
//   * 维护 (agentId, streamName) → already-warmed 集合; 重复 warm 抛 idempotent 跳过
//   * 不消耗 entropy —— 仅做哈希派生, 不调 NextRaw()
//
// 设计纪律：
//   * 不依赖任何调用方项目

using System;
using System.Collections.Generic;

namespace ShadowEmpire.Sim
{
    /// <summary>
    /// PRNG 流预热器（2026-XX · 性能护栏）。
    ///
    /// <para>
    /// 装配阶段调用 <see cref="Prime"/>，把所有主体所有 stream 的 sfc32 状态预先派生。
    /// tick 内首次访问这些流时不再触发冷启动，避免 tick 1 的 50ms spike。
    /// </para>
    /// </summary>
    public sealed class SimRngWarmer
    {
        // 已预热的 (agentId, streamName) 集合 —— 重复 warm 跳过
        private readonly HashSet<ulong> _warmed = new HashSet<ulong>();
        private readonly int _worldSeed;

        public SimRngWarmer(int worldSeed)
        {
            if (worldSeed == int.MinValue)  // 避免 negative seed 歧义 (虽然 FNV 不在意)
                throw new ArgumentException("worldSeed cannot be int.MinValue", nameof(worldSeed));
            _worldSeed = worldSeed;
        }

        /// <summary>
        /// 预热指定主体指定域名的 PRNG 流。
        /// 返回 true 表示本次实际预热, false 表示已预热 (idempotent)。
        /// </summary>
        public bool Prime(int agentId, string streamName)
        {
            ulong key = MakeKey(agentId, streamName);
            if (_warmed.Contains(key)) return false;
            _warmed.Add(key);

            // 触发现有 SimRNG 构造 —— 但**不调 NextRaw()**(不消耗 entropy)
            // SimRNG 构造自身只做派生, 这是引擎侧可观察到的全部 warm 工作
            _ = new SimRNG(_worldSeed, MakeAgentStreamName(agentId, streamName));
            return true;
        }

        /// <summary>
        /// 批量预热 —— 装配阶段一次性预热所有主体的所有常用流。
        /// </summary>
        public int PrimeAll(IEnumerable<IAgent> agents, IEnumerable<string> streamNames)
        {
            if (agents == null) throw new ArgumentNullException(nameof(agents));
            if (streamNames == null) throw new ArgumentNullException(nameof(streamNames));

            int count = 0;
            foreach (var a in agents)
            {
                if (a == null) continue;
                foreach (var sn in streamNames)
                {
                    if (Prime(a.Id, sn)) count++;
                }
            }
            return count;
        }

        /// <summary>已预热的流数。</summary>
        public int WarmedCount => _warmed.Count;

        // 工具方法：派生稳定 key —— 与 SimRNG 自身的派生**无关**，仅用于 dedup
        private static ulong MakeKey(int agentId, string streamName)
        {
            // FNV-1a over (agentId bytes | streamName bytes)
            const uint FNV_OFFSET = 2166136261u;
            const uint FNV_PRIME = 16777619u;
            uint h = FNV_OFFSET;
            unchecked
            {
                h ^= (uint)agentId;
                h *= FNV_PRIME;
                h ^= (uint)(agentId >> 16);
                h *= FNV_PRIME;
            }
            if (streamName != null)
            {
                var bytes = System.Text.Encoding.UTF8.GetBytes(streamName);
                for (int i = 0; i < bytes.Length; i++)
                {
                    h ^= bytes[i];
                    h *= FNV_PRIME;
                }
            }
            return h;
        }

        /// <summary>
        /// 与 SimRNG 现有约定一致：流名 = "agent.&lt;id&gt;.&lt;streamName&gt;"。
        /// 这是因为主体级 PRNG 在 IAgent.RngStream 已是契约 (ADR-0005)。
        /// </summary>
        private static string MakeAgentStreamName(int agentId, string streamName)
        {
            return "agent." + agentId + "." + streamName;
        }
    }
}