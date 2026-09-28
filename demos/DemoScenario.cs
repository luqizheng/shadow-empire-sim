// DemoScenario.cs · ShadowEmpire.Sim.Demos · 4 主体小世界（调用方层的全部游戏知识）
//
// 本文件里的一切 —— 首都坐标、战力、外交关系、"第几个 tick 谁发什么信" ——
// 都是**游戏知识**。引擎一条都不知道（硬约束：引擎不认识具体势力）。
// 这正是接缝存在的意义：把这堆知识放在调用方侧，引擎照跑不误。

using System;
using System.Collections.Generic;
using System.Globalization;
using ShadowEmpire.Sim;

namespace ShadowEmpire.Sim.Demos
{
    /// <summary>一个 demo 主体（调用方侧的"势力"）。</summary>
    public sealed class DemoHouse
    {
        public int AgentId { get; set; }
        public string Name { get; set; }
        public int X { get; set; }
        public int Y { get; set; }
        public int Power { get; set; }
        public bool IsPlayer { get; set; }
        public bool LlmCapable { get; set; }
    }

    /// <summary>外交关系初值（键为无序对）。</summary>
    public sealed class DemoRelationSeed
    {
        public int A { get; set; }
        public int B { get; set; }
        public string Kind { get; set; }
    }

    /// <summary>剧本里的一条"主动发信"节拍。</summary>
    public sealed class DemoBeat
    {
        public int AtTick { get; set; }
        public int Actor { get; set; }
        public string Kind { get; set; }
        public string PayloadSchema { get; set; }
        public string Note { get; set; }
    }

    /// <summary>一次运行里记录下来的断言（组 / 名称 / 是否通过 / 观察值）。</summary>
    public sealed class DemoCheck
    {
        public string Group { get; set; }
        public string Name { get; set; }
        public bool Ok { get; set; }
        public string Detail { get; set; }
    }

    /// <summary>
    /// 极小 JSON 读取器 —— demo 只用 .NET BCL，不用任何第三方 JSON 库，
    /// 也刻意不用 System.Text.Json（避免"引擎零依赖"的边界被含糊掉）。
    /// 载荷形状固定为 <c>{"target":&lt;int&gt;}</c>，扫描即可。
    /// </summary>
    internal static class DemoJson
    {
        private const string Key = "\"target\":";

        public static bool TryReadTarget(string payload, out int targetId)
        {
            targetId = 0;
            if (string.IsNullOrEmpty(payload)) return false;

            int i = payload.IndexOf(Key, StringComparison.Ordinal);
            if (i < 0) return false;
            i += Key.Length;

            int start = i;
            while (i < payload.Length && payload[i] >= '0' && payload[i] <= '9') i++;
            if (i == start) return false;

            return int.TryParse(payload.Substring(start, i - start),
                NumberStyles.Integer, CultureInfo.InvariantCulture, out targetId);
        }

        public static string Target(int agentId)
        {
            return "{\"target\":" +
                agentId.ToString(CultureInfo.InvariantCulture) + "}";
        }
    }

    /// <summary>
    /// demo 世界：一个可复现的 4 主体小世界 + 剧本节拍 + 结算数值状态。
    ///
    /// <para>
    /// <b>注意</b>：每次 <see cref="DemoRig.Build"/> 都会 new 一个实例 —— 可复现性
    /// 靠"同 seed → 同构造 → 同派生"，而不是靠共享单例。
    /// </para>
    /// </summary>
    public sealed class DemoScenario
    {
        /// <summary>世界种子 —— 全部随机流与消息 id 的根。</summary>
        public const int WorldSeed = 20260925;

        /// <summary>战术层跑的 tick 数（0..6），跑完 tick = 7 时开朝会。</summary>
        public const int LastTacticalTick = 6;

        private readonly Dictionary<int, DemoHouse> _byId;
        private readonly Dictionary<int, float> _hawk;
        private readonly Dictionary<int, float> _dove;
        private readonly List<DemoBeat> _beatsAt = new List<DemoBeat>();

        public DemoScenario()
        {
            var houses = new List<DemoHouse>
            {
                new DemoHouse { AgentId = 1, Name = "暗潮",   X = 0, Y = 0, Power = 100, IsPlayer = true,  LlmCapable = false },
                new DemoHouse { AgentId = 2, Name = "铁盟",   X = 2, Y = 0, Power = 120, IsPlayer = false, LlmCapable = true  },
                new DemoHouse { AgentId = 3, Name = "碎星团", X = 0, Y = 3, Power = 80,  IsPlayer = false, LlmCapable = true  },
                new DemoHouse { AgentId = 4, Name = "自由城", X = 5, Y = 5, Power = 60,  IsPlayer = false, LlmCapable = false },
            };
            houses.Sort((a, b) => a.AgentId.CompareTo(b.AgentId));
            Houses = houses;

            _byId = new Dictionary<int, DemoHouse>();
            foreach (var h in houses) _byId[h.AgentId] = h;

            Relations = new List<DemoRelationSeed>
            {
                new DemoRelationSeed { A = 1, B = 2, Kind = "neutral" },
                new DemoRelationSeed { A = 1, B = 3, Kind = "neutral" },
                new DemoRelationSeed { A = 1, B = 4, Kind = "neutral" },
                new DemoRelationSeed { A = 2, B = 3, Kind = "hostile" },
                new DemoRelationSeed { A = 2, B = 4, Kind = "neutral" },
                new DemoRelationSeed { A = 3, B = 4, Kind = "neutral" },
            };

            Beats = new List<DemoBeat>
            {
                new DemoBeat { AtTick = 0, Actor = 1, Kind = "edict",
                               PayloadSchema = "edict.v1",     Note = "玩家发诏书（传令渠道 · 即时）" },
                new DemoBeat { AtTick = 1, Actor = 2, Kind = "ultimatum",
                               PayloadSchema = "ultimatum.v1", Note = "铁盟向碎星团发最后通牒（信使速度 2）" },
            };

            _hawk = new Dictionary<int, float>();
            _dove = new Dictionary<int, float>();
            foreach (var h in houses)
            {
                _hawk[h.AgentId] = 50f;
                _dove[h.AgentId] = 50f;
            }

            // 节拍索引（按 tick 分桶；桶内再按 Actor 升序 —— 显式稳定排序）
            foreach (var b in Beats) _beatsAt.Add(b);
            _beatsAt.Sort((x, y) =>
            {
                int c = x.AtTick.CompareTo(y.AtTick);
                return c != 0 ? c : x.Actor.CompareTo(y.Actor);
            });

            SendLog = new List<string>();
        }

        public IReadOnlyList<DemoHouse> Houses { get; private set; }
        public IReadOnlyList<DemoRelationSeed> Relations { get; private set; }
        public IReadOnlyList<DemoBeat> Beats { get; private set; }

        /// <summary>调用方侧的发信流水（由 DemoAgent.TickIntent 追加）—— 供打印。</summary>
        public List<string> SendLog { get; private set; }

        public DemoHouse House(int agentId)
        {
            DemoHouse h;
            return _byId.TryGetValue(agentId, out h) ? h : null;
        }

        public string NameOf(int agentId)
        {
            var h = House(agentId);
            return h == null ? ("agent" + agentId.ToString(CultureInfo.InvariantCulture)) : h.Name;
        }

        /// <summary>
        /// 切比雪夫距离（方格地图上的"同区域"度量）—— demo 的空间语义。
        /// 引擎完全不知道距离是什么。
        /// </summary>
        public static int Chebyshev(DemoHouse a, DemoHouse b)
        {
            int dx = Math.Abs(a.X - b.X);
            int dy = Math.Abs(a.Y - b.Y);
            return dx > dy ? dx : dy;
        }

        public int Distance(int a, int b)
        {
            return Chebyshev(House(a), House(b));
        }

        /// <summary>取本 tick 的节拍（按 Actor 升序 —— 显式稳定排序）。</summary>
        public List<DemoBeat> BeatsAt(int tick)
        {
            var list = new List<DemoBeat>();
            foreach (var b in _beatsAt) if (b.AtTick == tick) list.Add(b);
            return list;
        }

        // ---- 结算数值（只有 IImpactResolver 才会改）----

        public float HawkOf(int agentId) { return _hawk[agentId]; }
        public float DoveOf(int agentId) { return _dove[agentId]; }

        public void AddHawk(int agentId, float delta) { _hawk[agentId] += delta; }
        public void AddDove(int agentId, float delta) { _dove[agentId] += delta; }

        /// <summary>把主体私有的 "power" 字段投影进 WorldView（调用方自己的字段语义）。</summary>
        public static PayloadRef PowerField(DemoHouse h)
        {
            return new PayloadRef("f32.v1", BitConverter.SingleToInt32Bits(h.Power), 4);
        }
    }

    /// <summary>
    /// 调用方侧的 <see cref="ITarget"/>：引擎只读 <see cref="Id"/>，其余零知识。
    /// </summary>
    public sealed class DemoTarget : ITarget
    {
        public DemoTarget(int agentId, string displayName)
        {
            Id = agentId.ToString(CultureInfo.InvariantCulture);
            DisplayName = displayName;
        }

        public string Id { get; private set; }
        public string DisplayName { get; private set; }

        public override string ToString() { return DisplayName + "(#" + Id + ")"; }
    }

    /// <summary>
    /// 恰好一次投递账本（**调用方的责任**）。
    ///
    /// <para>
    /// 引擎的 <c>InFlightQueue.Pull</c> 是**投影**：凡是 <c>ArrivesAt &lt;= at</c>
    /// 的副本每 tick 都会被重新捞出来（append-only 世界史的必然结果）。
    /// "同一条消息只投递一次"因此必须由调用方记账 —— demo 就在这里补上。
    /// </para>
    ///
    /// <para>
    /// 注意本类**不改**引擎的 ArrivesAt 过滤：延迟断言验的仍然是引擎那道过滤，
    /// 本类只去掉"同一副本的重复投递"。
    /// </para>
    /// </summary>
    public sealed class DemoDeliveryLedger
    {
        private readonly HashSet<ulong> _delivered = new HashSet<ulong>();
        private readonly Dictionary<int, Dictionary<int, int>> _perTick =
            new Dictionary<int, Dictionary<int, int>>();

        public int TotalAccepted { get; private set; }
        public int TotalSuppressed { get; private set; }

        /// <summary>引擎的 <c>Pull</c> 结果 → 只保留首次送达的副本（稳定排序）。</summary>
        public IReadOnlyDictionary<int, IReadOnlyList<MessageEnvelope>> Filter(
            IReadOnlyDictionary<int, IReadOnlyList<MessageEnvelope>> projected, int at)
        {
            var outMap = new SortedDictionary<int, IReadOnlyList<MessageEnvelope>>();
            foreach (var kv in projected)          // SortedDictionary → agentId 升序
            {
                var accepted = new List<MessageEnvelope>();
                foreach (var env in kv.Value)
                {
                    if (!_delivered.Add(CopyKey(env.Id, env.To)))
                    {
                        TotalSuppressed++;
                        continue;
                    }
                    accepted.Add(env);
                    TotalAccepted++;
                }
                if (accepted.Count > 0) outMap[kv.Key] = accepted;
            }

            var row = new Dictionary<int, int>();
            foreach (var kv in outMap) row[kv.Key] = kv.Value.Count;
            _perTick[at] = row;
            return outMap;
        }

        /// <summary>某主体在指定 tick 首次收到的消息条数。</summary>
        public int ReceivedAt(int tick, int agentId)
        {
            Dictionary<int, int> row;
            if (!_perTick.TryGetValue(tick, out row)) return 0;
            int n;
            return row.TryGetValue(agentId, out n) ? n : 0;
        }

        // 与引擎 InFlightQueue.MakeCopyKey 同形：(MessageId 低 48 位) | (收件人 << 48)
        private static ulong CopyKey(MessageId id, int recipient)
        {
            unchecked
            {
                return (id.Value & 0xFFFFFFFFFFFFUL) | ((ulong)(ushort)recipient << 48);
            }
        }
    }
}
