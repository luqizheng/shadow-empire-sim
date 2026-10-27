// CourtRouting.cs · 煤山那一夜 · 地理、渠道路由与投递参数表
//
// 这是三个**调用方接缝**的实现：
//   IMessageRouting  —— 这条消息走哪条渠道（引擎不认地名，故由本层决定）
//   DeliveryTable    —— 各渠道的延迟 / 保真度（引擎只查表，不解析式）
//   ITarget          —— 机制中立的 id 载体（引擎只读 Id）
//
// 大明崇祯年间没有电报，所以 Telegraph 一条渠道都不登记：
// 路由若返回它，MessageBus.BuildMessage 里的 DeliveryTable.Get 会直接抛错 ——
// 这正是「缺表不静默降级」在 demo 里的可见后果。

using System;
using System.Collections.Generic;
using ShadowEmpire.Sim;

namespace ShadowEmpire.Demo.CoalHill
{
    /// <summary>机制中立的 id 载体：引擎只读 Id，不认识王承恩是谁。</summary>
    internal sealed class CourtRef : ITarget
    {
        public string Id { get; private set; }

        public CourtRef(string id)
        {
            Id = id;
        }
    }

    /// <summary>地名与距离档。距离只影响 delay，不影响可见性（ADR-0006 D3）。</summary>
    internal static class Geography
    {
        public const string Capital = "京师";
        public const string Ningyuan = "宁远";
        public const string Xian = "西安";
        public const string Shenyang = "沈阳";
        public const string Suzhou = "苏州";
        public const string Nanjing = "南京";
        public const string Ruzhou = "汝州";

        private static readonly Dictionary<string, Dictionary<string, int>> Table =
            new Dictionary<string, Dictionary<string, int>>();

        static Geography()
        {
            Link(Capital, Ningyuan, 1); Link(Capital, Xian, 1); Link(Capital, Shenyang, 3);
            Link(Capital, Suzhou, 2); Link(Capital, Nanjing, 2); Link(Capital, Ruzhou, 1);

            Link(Ningyuan, Shenyang, 3); Link(Ningyuan, Suzhou, 2);
            Link(Ningyuan, Nanjing, 2); Link(Ningyuan, Ruzhou, 1);

            Link(Xian, Shenyang, 2); Link(Xian, Suzhou, 2); Link(Xian, Nanjing, 1);
            Link(Xian, Ruzhou, 1);

            Link(Suzhou, Nanjing, 1); Link(Suzhou, Ruzhou, 2);

            Link(Nanjing, Ruzhou, 1);
        }

        private static void Link(string a, string b, int dist)
        {
            Get(a)[b] = dist;
            Get(b)[a] = dist;
        }

        private static Dictionary<string, int> Get(string place)
        {
            Dictionary<string, int> row;
            if (!Table.TryGetValue(place, out row))
            {
                row = new Dictionary<string, int>();
                Table[place] = row;
            }
            return row;
        }

        /// <summary>距离档：0 同城 / 1 近省 / 2 远省 / 3 塞外。</summary>
        public static int Distance(string from, string to)
        {
            if (string.Equals(from, to, StringComparison.Ordinal)) return 0;
            Dictionary<string, int> row;
            int d;
            if (Table.TryGetValue(from ?? "", out row) && row.TryGetValue(to ?? "", out d)) return d;
            return 2;
        }
    }

    /// <summary>
    /// 渠道路由：把「消息从哪儿发往哪儿 + 有多机密 + 收信人多大渗透度」
    /// 翻译成一条渠道。返回 null = 该渠道对这条听众不可达（这条消息不投递）。
    /// </summary>
    internal sealed class CourtRouting : IMessageRouting
    {
        public DeliveryChannel? ChannelFor(OccurredEvent ev, string listenerId, ListenerTier tier)
        {
            string from = ev.Geo != null ? ev.Geo.PlaceId : Geography.Capital;
            string to = ListenerPlace(listenerId);

            bool sameCity = string.Equals(from, to, StringComparison.Ordinal);
            int dist = Geography.Distance(from, to);

            // ---- 绝密（3 以上）：只走亲见与同城口耳，绝不出城 ----
            // 明代没有电报、没有邮局；绝密消息一旦出宫就等于公告，
            // 所以它只可能落在「同城的内线」手里。塞外的耳目也得等一条**公开**消息。
            if (ev.Secrecy >= 3)
            {
                if (!sameCity) return null;
                return tier >= ListenerTier.FactionCore
                    ? DeliveryChannel.Direct     // 亲见
                    : DeliveryChannel.WordOfMouth;
            }

            // ---- 机密（2）：同城口耳；关内近邻与塞外由密使单骑昼夜递送；
            //      江南（苏州 / 南京）不在驿路网之内 —— 密信出不了江南 ----
            if (ev.Secrecy == 2)
            {
                if (sameCity) return DeliveryChannel.WordOfMouth;
                if (to == Geography.Suzhou || to == Geography.Nanjing) return null;
                return DeliveryChannel.Courier;
            }

            // ---- 公开（0-1）：按距离走常路 ----
            if (sameCity) return DeliveryChannel.WordOfMouth;
            if (dist == 1) return DeliveryChannel.Courier;
            if (dist == 2) return DeliveryChannel.Newspaper;
            return DeliveryChannel.Courier;      // 塞外驿传
        }

        /// <summary>listenerId 就是主体名（本 demo 的命名空间约定）。</summary>
        public static string ListenerPlace(string listenerId)
        {
            switch (listenerId)
            {
                case Roles.Wang: return Geography.Capital;
                case Roles.Shenji: return Geography.Capital;
                case Roles.Shoufu: return Geography.Capital;
                case Roles.Bingbu: return Geography.Capital;
                case Roles.DashunSpy: return Geography.Capital;
                case Roles.QingSpy: return Geography.Capital;
                case Roles.Wusangui: return Geography.Ningyuan;
                case Roles.Dashun: return Geography.Xian;
                case Roles.Qing: return Geography.Shenyang;
                case Roles.Jiangnan: return Geography.Suzhou;
                case Roles.Nanjing: return Geography.Nanjing;
                case Roles.Liumin: return Geography.Ruzhou;
                default: return Geography.Capital;
            }
        }
    }

    /// <summary>渠道的中文说法（只给人看）。</summary>
    internal static class ChannelName
    {
        public static string Of(DeliveryChannel c)
        {
            switch (c)
            {
                case DeliveryChannel.Direct: return "亲见";
                case DeliveryChannel.WordOfMouth: return "口耳";
                case DeliveryChannel.Courier: return "驿马";
                case DeliveryChannel.Newspaper: return "邸报";
                case DeliveryChannel.Telegraph: return "电报";
                default: return c.ToString();
            }
        }
    }

    /// <summary>投递参数表：明末崇祯年间的四档渠道。</summary>
    internal static class DeliveryRules
    {
        /// <summary>
        /// 延迟一律以 tick 计，本 demo 规定 <b>1 tick = 1 日</b>（日是调用方派生量，
        /// 引擎里没有 day 这个概念）。
        /// </summary>
        public static DeliveryTable Build()
        {
            var t = new DeliveryTable();

            // 亲见：就在眼前，不耗日子。
            t.Add(new DeliveryChannelRule(DeliveryChannel.Direct, 0, 0, 1.00));

            // 口耳：茶楼酒肆，一天到三天，越传越像话本。
            t.Add(new DeliveryChannelRule(DeliveryChannel.WordOfMouth, 1, 3, 0.62));

            // 驿马 / 密使：六百里加急，三到七日。
            t.Add(new DeliveryChannelRule(DeliveryChannel.Courier, 3, 7, 0.80));

            // 邸报 / 檄文 / 抄传：江南与北地隔绝，六到十四日。
            t.Add(new DeliveryChannelRule(DeliveryChannel.Newspaper, 6, 14, 0.88));

            // 机密消息走内线，路上时间打个对折。
            // 注意：DeliveryTable 存的是**倍率本身**（delay = base × 该值），
            // 不是「1 + slowdown」里的 slowdown —— 填 -0.5 会把延迟算成负数（钳到 0），
            // 消息当天就到了。
            t.SecrecyDelayMul[0] = 1.00;
            t.SecrecyDelayMul[1] = 1.00;
            t.SecrecyDelayMul[2] = 0.60;
            t.SecrecyDelayMul[3] = 0.45;
            t.SecrecyDelayMul[4] = 0.30;

            // 渗透度越高，离真相越近：平民层拿到的每条消息都要打折。
            t.TierFidelityMul[0] = 0.45;
            t.TierFidelityMul[1] = 0.60;
            t.TierFidelityMul[2] = 0.80;
            t.TierFidelityMul[3] = 0.92;
            t.TierFidelityMul[4] = 1.00;

            return t;
        }
    }
}
