// CourtWorld.cs · 煤山那一夜 · 世界状态（引擎 WorldState 的调用方实现）
//
// 引擎对世界状态的认知只有三件事（WorldState 抽象基类）：
//   Seed / CurrentTick / GetEntity。
// 字段名（秩序 / 民心 / 兵备 …）完全由本 demo 定义 —— 引擎不提供字段名表，
// WorldStateReader 靠反射按本项目给的名字读，所以下面这些属性同时也是
// 条件路径 entities.<factionId>.<field> 的右半边。
//
// 命名前约定：id 一律用拼音（beijing / ningyuan / …），因为它会出现在
// 条件路径字符串里；中文名放在 Name 上，只给人看。

using System;
using System.Collections.Generic;
using ShadowEmpire.Sim;

namespace ShadowEmpire.Demo.CoalHill
{
    /// <summary>一次数值变化（供当日「天下」段落渲染）。</summary>
    internal sealed class Change
    {
        public string Faction;
        public string Field;
        public double Before;
        public double After;
    }

    /// <summary>剧本里写的一次效果：<c>势力.字段 ±幅度</c>。</summary>
    internal sealed class Effect
    {
        public readonly string Faction;
        public readonly string Field;
        public readonly double Delta;

        public Effect(string faction, string field, double delta)
        {
            Faction = faction;
            Field = field;
            Delta = delta;
        }
    }

    /// <summary>一方势力的世界状态（引擎通过反射读它）。</summary>
    internal sealed class FactionState
    {
        public string Id { get; private set; }
        public string Name { get; private set; }

        /// <summary>秩序：城里还讲不讲道理（0-100）。</summary>
        public double Order { get; set; }

        /// <summary>民心：还信不信朝廷。</summary>
        public double Morale { get; set; }

        /// <summary>兵备：手里还有多少能打的人。</summary>
        public double Troops { get; set; }

        /// <summary>财赋：库房与可征发之物。</summary>
        public double Coin { get; set; }

        /// <summary>机心：进取 / 争权的念头。</summary>
        public double Plot { get; set; }

        /// <summary>惊惧：恐慌与谣言的烈度。</summary>
        public double Fear { get; set; }

        public FactionState(string id, string name, double order, double morale,
            double troops, double coin, double plot, double fear)
        {
            Id = id;
            Name = name;
            Order = order;
            Morale = morale;
            Troops = troops;
            Coin = coin;
            Plot = plot;
            Fear = fear;
        }

        /// <summary>按名字读字段（WorldStateReader 用反射，本 demo 自己渲染时用）。</summary>
        public double Read(string field)
        {
            switch (field)
            {
                case "Order": return Order;
                case "Morale": return Morale;
                case "Troops": return Troops;
                case "Coin": return Coin;
                case "Plot": return Plot;
                case "Fear": return Fear;
                default: return 0.0;
            }
        }

        public void Write(string field, double value)
        {
            switch (field)
            {
                case "Order": Order = Clamp(value); break;
                case "Morale": Morale = Clamp(value); break;
                case "Troops": Troops = Clamp(value); break;
                case "Coin": Coin = Clamp(value); break;
                case "Plot": Plot = Clamp(value); break;
                case "Fear": Fear = Clamp(value); break;
            }
        }

        private static double Clamp(double v)
        {
            return v < 0 ? 0 : (v > 100 ? 100 : v);
        }
    }

    /// <summary>demo 的世界状态：引擎三件套之一（另两件是 tick 与实体表）。</summary>
    internal sealed class CourtWorld : WorldState
    {
        private readonly Dictionary<string, FactionState> _factions =
            new Dictionary<string, FactionState>();

        private readonly List<string> _order = new List<string>();
        private readonly List<Change> _changes = new List<Change>();

        public CourtWorld(int seed)
        {
            Seed = seed;
            CurrentTick = 0;

            Add(new FactionState("beijing", "京师", 62, 55, 70, 60, 30, 15));
            Add(new FactionState("ningyuan", "宁远", 70, 60, 80, 45, 35, 10));
            Add(new FactionState("henan", "河南", 38, 30, 25, 20, 10, 45));
            Add(new FactionState("xian", "西安", 55, 50, 60, 35, 70, 20));
            Add(new FactionState("shenyang", "沈阳", 78, 72, 90, 60, 75, 5));
            Add(new FactionState("jiangnan", "江南", 75, 68, 40, 95, 20, 8));
            Add(new FactionState("nanjing", "南京", 80, 70, 55, 80, 25, 10));
        }

        private void Add(FactionState f)
        {
            _factions[f.Id] = f;
            _order.Add(f.Id);
        }

        // ---- 引擎要求的三个契约 ------------------------------------------

        public override int Seed { get; }

        public override int CurrentTick { get; set; }

        public override object GetEntity(string entityId)
        {
            FactionState f;
            return _factions.TryGetValue(entityId, out f) ? (object)f : null;
        }

        // ---- 调用方自己用的读法 ------------------------------------------

        public FactionState Faction(string id)
        {
            FactionState f;
            return _factions.TryGetValue(id, out f) ? f : null;
        }

        /// <summary>按登记序（不是字典序）遍历，供渲染用。</summary>
        public IEnumerable<FactionState> All()
        {
            for (int i = 0; i < _order.Count; i++) yield return _factions[_order[i]];
        }

        /// <summary>当日累积的变化（每 tick 开头清空）。</summary>
        public List<Change> TakeChanges()
        {
            var copy = new List<Change>(_changes);
            _changes.Clear();
            return copy;
        }

        /// <summary>事件落地时结算剧本里的效果。</summary>
        public void Apply(Effect[] effects)
        {
            if (effects == null) return;
            for (int i = 0; i < effects.Length; i++)
            {
                var e = effects[i];
                var f = Faction(e.Faction);
                if (f == null) continue;
                double before = f.Read(e.Field);
                double after = before + e.Delta;
                f.Write(e.Field, after);
                _changes.Add(new Change
                {
                    Faction = f.Name,
                    Field = e.Field,
                    Before = before,
                    After = f.Read(e.Field),
                });
            }
        }
    }
}
