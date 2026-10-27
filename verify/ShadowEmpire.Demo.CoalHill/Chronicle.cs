// Chronicle.cs · 煤山那一夜 · 编年（记录 + 控制台渲染）
//
// 这个类做两件事：
//   1. 把「谁在第几日、经由哪条渠道、以多少保真度、听到了什么」记成一条 Learned；
//   2. 把当日的事件 / 消息 / 举措 / 在途 / 天下 画成控制台的一段。
//
// 保真度落到纸面上是这个 demo 的重点：
//   fidelity ≥ 0.70  实信      —— 听到的就是原话
//   0.40 ~ 0.70      半信半疑  —— 事件是真的，细节未必
//   < 0.40           谣言      —— 事情走了形（见 Rumour 表）
// 引擎只负责把 fidelity 算出来，0.70 / 0.40 这两条线是**本 demo**定的叙事口径。

using System;
using System.Collections.Generic;
using ShadowEmpire.Sim;

namespace ShadowEmpire.Demo.CoalHill
{
    /// <summary>一次「知道」。</summary>
    internal sealed class Learned
    {
        public int Tick;
        public string Who;
        public string Place;
        public string EventType;
        public int EventId;
        public int CausalNodeId;
        public DeliveryChannel Channel;
        public int Delay;
        public double Fidelity;
        public string Grade;         // 实信 / 半信半疑 / 谣言
        public string Truth;         // 真相（事件描述）
        public string Retold;        // 该主体听到的说法
        public bool Distorted;
        public bool SelfInvolved;    // 自己是肇事者 → 免受机密与时延之阻
    }

    /// <summary>谣言变体表：同一件事传到不同耳朵里会长成不同样子。</summary>
    internal static class Rumour
    {
        private static readonly Dictionary<string, string[]> Map =
            new Dictionary<string, string[]>
            {
                { Beats.EmperorDies, new[]
                    { "皇上被人逼死在煤山了", "宫里传：皇帝遭了毒手" } },
                { Beats.SealDeath, new[]
                    { "宫里抬出一具尸首，不许声张", "听说皇上没了，宫里都挂了白" } },
                { Beats.CourtTalk, new[]
                    { "阁老们在里头开了一夜会", "内廷关起门来议大事" } },
                { Beats.Martyr, new[]
                    { "秉笔太监一头撞死在阶前", "王公公殉了，尸首抬出去了" } },
                { Beats.GateShut, new[]
                    { "京营把城门都关了，说是有贼", "守军封了九门，街上冷清" } },
                { Beats.CapitalRiot, new[]
                    { "京营大掠，府库被搬空了", "守军的反了，把皇宫抢了个精光" } },
                { Beats.MutinyCry, new[]
                    { "京营满城鼓噪要饷，铺子都关了门", "兵大爷满街抢东西" } },
                { Beats.GuardFlee, new[]
                    { "神机营的兵一夜之间全散了", "守军跑了，没人肯留下" } },
                { Beats.MoveSouth, new[]
                    { "阁老们在商量往南边逃", "朝廷准备迁都了" } },
                { Beats.OfficersYield, new[]
                    { "满朝文武都跪了", "百官一齐降了" } },
                { Beats.SpyToWest, new[]
                    { "西边早知道了，城里藏着他们的人", "闯王那边探子满城都是" } },
                { Beats.SpyToNorth, new[]
                    { "关外来了探子，问京里的情形", "沈阳知道宫里出了事" } },
                { Beats.DashunThrone, new[]
                    { "闯王在西安称了皇帝", "西边立了个新朝" } },
                { Beats.DashunEdict, new[]
                    { "新朝说要免赋", "西边下了檄文，说的都是好处" } },
                { Beats.ThreeColumns, new[]
                    { "流寇三路人马往东来了", "西边的兵压境了" } },
                { Beats.DashunEnter, new[]
                    { "新军进城了", "闯王的人马进了北京" } },
                { Beats.ShanhaiOpen, new[]
                    { "关外放了清兵进来", "宁远那边开了口子" } },
                { Beats.QingEnvoy, new[]
                    { "关外来使，逼宁远开关", "沈阳派了使者过去" } },
                { Beats.RumorBrewing, new[]
                    { "皇后是被皇上害死的", "宫里杀了皇后，说是皇上的意思" } },
                { Beats.MobGathers, new[]
                    { "饥民聚起来抢粮了", "路上全是要饭的流民" } },
                { Beats.RefugeesNorth, new[]
                    { "饥民往关外去了", "有人带路，把流民引去了北边" } },
                { Beats.NanjingArm, new[]
                    { "南京在练兵", "南边看着像是另有打算" } },
                { Beats.Hongguang, new[]
                    { "南边立了个新皇帝", "南京出了个天子" } },
                { Beats.OpenGate, new[]
                    { "城门开了，外头的兵进来了", "说是奉了诏，可诏书是假的" } },
                { Beats.JiangnanYield, new[]
                    { "江南的官都跪了", "苏州、常州都换了旗" } },
                { Beats.NingyuanMourn, new[]
                    { "宁远那边哭了三天", "吴总兵在关外设了灵堂" } },
                { Beats.NingdongWithdraw, new[]
                    { "关宁的兵撤回山海关了", "宁远的人马一夜之间走光了" } },
                { Beats.InsiderPact, new[]
                    { "宫里有人要开城门", "太监里混着闯军的细作" } },
                { Beats.InsiderOpen, new[]
                    { "神机门夜里开了", "有人说炮响了三声" } },
                { Beats.BoardEmpty, new[]
                    { "兵部的堂上空了", "六部的人都跑了" } },
            };

        public static string For(string eventType, string truth, SimRNG rng)
        {
            string[] variants;
            if (!Map.TryGetValue(eventType, out variants) || variants.Length == 0)
                return "（听不真切）" + Fmt.Cut(truth, 18);

            return variants[rng.NextInt(0, variants.Length)];
        }
    }

    /// <summary>当日发生的大事。</summary>
    internal sealed class EventBeat
    {
        public OccurredEvent Ev;
        public Step Step;
        public string FromEventType;     // 因果：这件事是谁引发的
    }

    /// <summary>当日各部做出的决策。</summary>
    internal sealed class IntentBeat
    {
        public string Who;
        public Step Step;
        public bool Accepted;
        public int DueTick;
        public string RejectReason;
    }

    internal sealed class Chronicle
    {
        private readonly WorldHistory _history;

        private readonly List<Learned> _today = new List<Learned>();
        private readonly List<EventBeat> _events = new List<EventBeat>();
        private readonly List<IntentBeat> _intents = new List<IntentBeat>();

        /// <summary>eventId → EventType，供「在途」那几行显示消息内容。</summary>
        private readonly Dictionary<int, string> _eventTypes = new Dictionary<int, string>();

        /// <summary>全场的「知道」，按日累积（用于尾声与统计）。</summary>
        private readonly List<Learned> _all = new List<Learned>();

        public Chronicle(WorldHistory history)
        {
            _history = history;
        }

        /// <summary>精简模式：每天只印一行摘要 + 大事。</summary>
        public bool Brief { get; set; }

        /// <summary>本日落地的大事件数（用于「几日无事」的判定）。</summary>
        public int TodayEvents
        {
            get { return _events.Count; }
        }

        /// <summary>全场谣言变形次数。</summary>
        public int RumourCount
        {
            get
            {
                int n = 0;
                for (int i = 0; i < _all.Count; i++) if (_all[i].Distorted) n++;
                return n;
            }
        }

        // ====================================================================
        // 记录
        // ====================================================================

        public void BeginDay()
        {
            _today.Clear();
            _events.Clear();
            _intents.Clear();
        }

        /// <summary>把一次投递翻译成「某主体听到的版本」。</summary>
        public static Learned Make(string who, string place, PerceptionEvent evt,
            OccurredEvent ev, bool selfInvolved, SimRNG rng)
        {
            var msg = evt.Message;
            // 先取两位小数再定档：纸面上印的是 0.40，档位就不能写「谣言」——
            // 否则读者会觉得引擎算错了。
            double fidelity = Math.Round(msg != null ? msg.Fidelity : 1.0, 2);
            string grade = fidelity >= 0.70 ? "实信"
                : fidelity >= 0.40 ? "半信半疑" : "谣言";

            bool distorted = grade == "谣言";

            return new Learned
            {
                Tick = evt.Tick,
                Who = who,
                Place = place,
                EventType = ev.EventType,
                EventId = ev.Id,
                CausalNodeId = ev.HistoryNodeId,
                Channel = msg != null ? msg.Channel : DeliveryChannel.Direct,
                Delay = msg != null ? msg.TArrive - msg.TOccur : 0,
                Fidelity = fidelity,
                Grade = grade,
                Truth = ev.Description,
                Retold = distorted ? Rumour.For(ev.EventType, ev.Description, rng) : ev.Description,
                Distorted = distorted,
                SelfInvolved = selfInvolved,
            };
        }

        public void RecordLearning(Learned learned)
        {
            _today.Add(learned);
            _all.Add(learned);
        }

        public void RecordEvent(OccurredEvent ev, Step step)
        {
            // 只认「已发生事件」这一类因果节点；决议记录 / 计划撤销不是故事的因。
            string from = null;
            if (ev.Causes != null && ev.Causes.Count > 0)
            {
                var node = _history.GetNode(ev.Causes[0]);
                if (node != null && node.EventType.StartsWith("Occurred:", StringComparison.Ordinal))
                    from = node.EventType.Substring("Occurred:".Length);
            }

            _eventTypes[ev.Id] = ev.EventType;
            _events.Add(new EventBeat { Ev = ev, Step = step, FromEventType = from });
        }

        public void RecordIntent(CourtAgent agent, Step step,
            PendingOccurrence pending, int tick, int resolutionId)
        {
            var beat = new IntentBeat
            {
                Who = agent.Name,
                Step = step,
                Accepted = pending != null,
                DueTick = tick + step.LeadDays,
            };

            if (pending == null)
            {
                // 决议被引擎当场撤下（条件不满足 / 配额已满）。
                // 原因不在返回值里，去世界史的最后一个节点找 —— 它已经 append-only 留痕。
                // 引擎写的行长这样：「决议条件不满足: <决议描述> · <未满足的条件 id>」，
                // 有用的是最后那一段。
                var nodes = _history.GetAllNodes();
                if (nodes.Count > 0)
                {
                    string d = nodes[nodes.Count - 1].Description ?? "";
                    int cut = d.LastIndexOf("· ");
                    string reason = cut >= 0 ? d.Substring(cut + 2) : d;
                    if (reason.StartsWith("决议条件不满足:", StringComparison.Ordinal))
                        reason = "条件不满足：" + reason.Substring("决议条件不满足:".Length).Trim();
                    beat.RejectReason = Fmt.Cut(reason.Trim(), 30);
                }
            }

            _intents.Add(beat);
        }

        // ====================================================================
        // 渲染
        // ====================================================================

        private const int Width = 74;

        public void Render(Court court, int tick, PerceptionDecisionResult result)
        {
            int heard = court.HeardCount();
            int aware = court.AwareCount();
            int total = court.RosterSize();

            Rule(Width, '━');
            Write(ConsoleColor.White, Fmt.PadLeft("第 " + tick + " 日 · " + Fmt.Calendar(tick), Width / 2 - 4) + "  ");
            Console.WriteLine();
            Write(ConsoleColor.DarkGray, " 直闻帝崩 ");
            Write(ConsoleColor.DarkRed, Fmt.PadLeft(heard + "/" + total, 5));
            Write(ConsoleColor.DarkGray, " " + Fmt.Gauge(100.0 * heard / total, 10));
            Write(ConsoleColor.DarkGray, "   闻京城之变 ");
            Write(ConsoleColor.Yellow, Fmt.PadLeft(aware + "/" + total, 5));
            Write(ConsoleColor.DarkGray, " " + Fmt.Gauge(100.0 * aware / total, 10));
            Console.WriteLine();
            Write(ConsoleColor.DarkGray, "   本日：事件 " + _events.Count
                + " · 抵达 " + _today.Count
                + " · 在途 " + court.Bus.InFlight(tick).Count);
            Console.WriteLine();
            Rule(Width, '━');

            if (Brief) { RenderBrief(court, tick); return; }

            if (_events.Count == 0 && _today.Count == 0 && _intents.Count == 0)
            {
                Console.WriteLine();
                Write(ConsoleColor.DarkGray, "   （天下无事。只是消息在路上。）");
                Console.WriteLine();
                return;
            }

            Section("大事");
            if (_events.Count == 0) { Write(ConsoleColor.DarkGray, "   ——"); Console.WriteLine(); }
            for (int i = 0; i < _events.Count; i++) RenderEvent(_events[i]);

            // 抵达可能一拥几十条（一个事件对每个可见听众各一条副本）。
            // 只列最走样、最值得看的八条：保真度低的排前面。
            Section("消息抵达");
            if (_today.Count == 0) { Write(ConsoleColor.DarkGray, "   ——"); Console.WriteLine(); }
            var shown = new List<Learned>(_today);
            shown.Sort((a, b) => a.Fidelity.CompareTo(b.Fidelity));
            int cap = Math.Min(shown.Count, 8);
            for (int i = 0; i < cap; i++) RenderLearning(shown[i]);
            if (shown.Count > cap)
            {
                Write(ConsoleColor.DarkGray, "   …另 " + (shown.Count - cap) + " 条抵达");
                Console.WriteLine();
            }

            Section("各部举措");
            if (_intents.Count == 0) { Write(ConsoleColor.DarkGray, "   ——"); Console.WriteLine(); }
            for (int i = 0; i < _intents.Count; i++) RenderIntent(_intents[i]);

            RenderInFlight(court, tick);

            List<Change> changes = court.World.TakeChanges();
            Section("天下");
            if (changes.Count == 0) { Write(ConsoleColor.DarkGray, "   ——"); Console.WriteLine(); }
            RenderChanges(changes);

            Console.WriteLine();
        }

        private void RenderBrief(Court court, int tick)
        {
            if (_events.Count == 0 && _today.Count == 0 && _intents.Count == 0)
            {
                Write(ConsoleColor.DarkGray, "    （无事。消息在路上。）");
                Console.WriteLine();
                return;
            }

            for (int i = 0; i < _events.Count; i++)
            {
                var ev = _events[i].Ev;
                Write(ConsoleColor.DarkGray, "    ● ");
                Write(ev.Secrecy >= 3 ? ConsoleColor.DarkRed : ConsoleColor.Gray,
                    Fmt.PadRight(ev.EventType, 12));
                Write(ConsoleColor.White, Fmt.Cut(ev.Description ?? "", 44));
                Console.WriteLine();
            }

            for (int i = 0; i < _today.Count && i < 3; i++)
            {
                var l = _today[i];
                Write(ConsoleColor.DarkGray, "    · ");
                Write(l.Distorted ? ConsoleColor.Magenta : ConsoleColor.DarkGray,
                    Fmt.PadRight(l.Who, 10) + Fmt.PadRight(ChannelName.Of(l.Channel), 4)
                    + " " + Fmt.Cut(l.Retold, 40));
                Console.WriteLine();
            }
            if (_today.Count > 3)
                Write(ConsoleColor.DarkGray, "    · …另 " + (_today.Count - 3) + " 条抵达");
            Console.WriteLine();
            Console.WriteLine();
        }

        private void RenderEvent(EventBeat beat)
        {
            var ev = beat.Ev;
            string secrecy = SecrecyName(ev.Secrecy);
            ConsoleColor color = ev.Secrecy >= 3 ? ConsoleColor.DarkRed
                : ev.Secrecy >= 2 ? ConsoleColor.DarkYellow : ConsoleColor.Gray;

            Write(color, "   ● ");
            Write(ConsoleColor.White, ev.EventType);
            Write(color, "  〔" + secrecy + " · " + (ev.Initiator != null ? ev.Initiator.Id : "?")
                + " · " + PlaceOf(ev) + "〕");

            if (beat.FromEventType != null)
                Write(ConsoleColor.DarkGray, "  ← " + Fmt.Cut(beat.FromEventType, 8));

            Console.WriteLine();
            Write(ConsoleColor.Gray, "     " + Fmt.Cut(ev.Description ?? "", Width - 8));
            Console.WriteLine();
        }

        private void RenderLearning(Learned l)
        {
            ConsoleColor gc = l.Distorted ? ConsoleColor.Magenta
                : l.Grade == "半信半疑" ? ConsoleColor.DarkYellow : ConsoleColor.White;

            Write(ConsoleColor.DarkGray, "   ▸ ");
            Write(ConsoleColor.Cyan, Fmt.PadRight(l.Who, 10));
            Write(ConsoleColor.DarkGray, Fmt.PadRight(l.Place, 6));
            Write(ConsoleColor.Gray, Fmt.PadRight(ChannelName.Of(l.Channel), 4));
            Write(ConsoleColor.DarkGray, Fmt.PadLeft(l.Delay == 0 ? "即时" : l.Delay + "日", 5));
            Write(ConsoleColor.DarkGray, "  保真 ");
            Write(gc, Fmt.PadRight(l.Fidelity.ToString("0.00"), 5) + l.Grade);
            if (l.SelfInvolved) Write(ConsoleColor.DarkGray, "  〔肇事者自闻〕");
            Console.WriteLine();

            Write(ConsoleColor.DarkGray, "      「");
            Write(gc, Fmt.Cut(l.Retold, Width - 14));
            Console.WriteLine("」");
        }

        private void RenderIntent(IntentBeat beat)
        {
            Write(ConsoleColor.DarkGray, "   ▸ ");
            Write(ConsoleColor.Cyan, Fmt.PadRight(beat.Who, 10));
            Write(ConsoleColor.Gray, Fmt.Cut(beat.Step.Title, Width - 22));
            Console.WriteLine();

            if (beat.Accepted)
                Write(ConsoleColor.DarkGray, "     └ 定于第 " + beat.DueTick + " 日兑现　");
            else
                Write(ConsoleColor.DarkRed, "     └ 议而未决（" + beat.RejectReason + "）");

            Console.WriteLine();
        }

        private void RenderInFlight(Court court, int tick)
        {
            var flight = court.Bus.InFlight(tick);
            Section("在途");
            if (flight.Count == 0)
            {
                Write(ConsoleColor.DarkGray, "   ——");
                Console.WriteLine();
                return;
            }

            // 在途是 WorldHistory 的投影（tOccur ≤ tick < tArrive），按抵达日排序取最近几条。
            flight.Sort((a, b) =>
            {
                int byDay = a.TArrive.CompareTo(b.TArrive);
                return byDay != 0 ? byDay : string.CompareOrdinal(a.ListenerId, b.ListenerId);
            });

            Write(ConsoleColor.DarkGray, "   共 " + flight.Count + " 条，最近抵达：");
            Console.WriteLine();

            int shown = Math.Min(4, flight.Count);
            for (int i = 0; i < shown; i++)
            {
                var m = flight[i];
                Write(ConsoleColor.DarkGray, "     第 ");
                Write(ConsoleColor.Gray, Fmt.PadLeft(m.TArrive + " 日", 4));
                Write(ConsoleColor.DarkGray, " · ");
                Write(ConsoleColor.Cyan, Fmt.PadRight(m.ListenerId, 12));
                Write(ConsoleColor.DarkGray, "← " + Fmt.PadRight(ChannelName.Of(m.Channel), 4)
                    + " 保真 " + m.Fidelity.ToString("0.00") + "  ");

                string type;
                Write(ConsoleColor.DarkGray, Fmt.Cut(
                    _eventTypes.TryGetValue(m.EventId, out type) ? type : "?", 10));
                Console.WriteLine();
            }
            if (flight.Count > shown)
                Write(ConsoleColor.DarkGray, "     …另 " + (flight.Count - shown) + " 条在路上");
            Console.WriteLine();
        }

        private void RenderChanges(List<Change> changes)
        {
            // 按势力分组（保持世界状态里的登记序，不依赖字典枚举序）；
            // 同一势力同一字段当天可能被两条事件各动一次 —— 合并成一条，
            // 否则「民心 20 -10  民心 32 +12」这种同名字段会连着出现两遍。
            var order = new List<string>();
            var grouped = new Dictionary<string, Dictionary<string, Change>>();
            for (int i = 0; i < changes.Count; i++)
            {
                var c = changes[i];
                Dictionary<string, Change> fields;
                if (!grouped.TryGetValue(c.Faction, out fields))
                {
                    fields = new Dictionary<string, Change>();
                    grouped[c.Faction] = fields;
                    order.Add(c.Faction);
                }

                Change prev;
                if (fields.TryGetValue(c.Field, out prev))
                {
                    prev.After = c.After;               // 累积：保留最初的值与最终的值
                    fields[c.Field] = prev;
                }
                else
                {
                    fields[c.Field] = c;
                }
            }

            for (int i = 0; i < order.Count; i++)
            {
                var fields = grouped[order[i]];
                Console.WriteLine();
                Write(ConsoleColor.White, "   " + order[i]);

                foreach (var kvp in fields)
                {
                    var c = kvp.Value;
                    double d = c.After - c.Before;
                    ConsoleColor color = d > 0 ? ConsoleColor.Green
                        : d < 0 ? ConsoleColor.DarkRed : ConsoleColor.DarkGray;

                    Write(color, "  " + FieldName(c.Field) + " ");
                    Write(ConsoleColor.Gray, Fmt.PadLeft(Math.Round(c.After).ToString("0"), 3));
                    Write(color, Fmt.PadLeft(Fmt.Delta(d), 4));
                }
                Console.WriteLine();
            }
        }

        private static string PlaceOf(OccurredEvent ev)
        {
            return ev.Geo != null ? ev.Geo.PlaceId : "?";
        }

        private static string SecrecyName(int secrecy)
        {
            switch (secrecy)
            {
                case 0: return "公开";
                case 1: return "公然";
                case 2: return "机密";
                case 3: return "秘密";
                case 4: return "绝密";
                default: return secrecy.ToString();
            }
        }

        private static string FieldName(string field)
        {
            switch (field)
            {
                case "Order": return "秩序";
                case "Morale": return "民心";
                case "Troops": return "兵备";
                case "Coin": return "财赋";
                case "Plot": return "机心";
                case "Fear": return "惊惧";
                default: return field;
            }
        }

        // ---- 小工具 ----

        private static void Section(string title)
        {
            Console.WriteLine();
            Write(ConsoleColor.DarkCyan, " 〔" + title + "〕");
            Console.WriteLine();
        }

        private static void Rule(int width, char c)
        {
            Write(ConsoleColor.DarkGray, Fmt.Repeat(c, width));
            Console.WriteLine();
        }

        private static void Write(ConsoleColor color, string text)
        {
            ConsoleColor before = Console.ForegroundColor;
            Console.ForegroundColor = color;
            Console.Write(text);
            Console.ForegroundColor = before;
        }
    }
}
