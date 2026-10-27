// HudView.cs · 界河 · 侧栏与底栏
//
// 640x360 基准画布（图块 16px 原尺寸，窗口整数放大 2 倍）。
//
// 版面：
//     ┌───────────────────────┬──────────────┐
//     │                       │  西军花名册  │  4 张卡
//     │       战场 22×8       ├──────────────┤
//     │                       │  你听到的    │  敌情 + 时刻
//     ├───────────────────────┤              │
//     │  界河自治 / 提示 / 按键 │              │
//     └───────────────────────┴──────────────┘
//
// 侧栏是这个游戏的**说明书**：花名册告诉你四个兵的状态与持续指令，
// 敌情表告诉你每条情报**几刻前的** —— 你得自己判断还信不信。

using System;
using System.Collections.Generic;
using Godot;
using ShadowEmpire.WarCore;
using Side = ShadowEmpire.WarCore.Side;

namespace ShadowEmpire.WarGodot
{
    public partial class HudView : Node2D
    {
        public Battle Sim;
        public int SelectedNumberId = -1;
        public int TurnNumber;
        public string PhaseText = "";
        public bool InputOpen;
        public string Hint = "";
        public string ResultLine = "";

        // 640x360 版面常量
        private const int RosterX = 368, RosterY = 26, RosterW = 264, RosterH = 202;
        private const int BeliefY = 234, BeliefH = 118;
        private const int FootX = 8, FootY = 162, FootW = 352, FootH = 190;

        private Font _font;

        public override void _Draw()
        {
            _font = Art.UiFont();
            if (Sim == null) return;

            DrawPanel(new Rect2(RosterX, RosterY, RosterW, RosterH));
            DrawRoster();

            DrawPanel(new Rect2(RosterX, BeliefY, RosterW, BeliefH));
            DrawBeliefs();

            DrawPanel(new Rect2(FootX, FootY, FootW, FootH));
            DrawFooter();
        }

        // ------------------------------------------------------------------

        private void DrawPanel(Rect2 r)
        {
            DrawRect(r, Pal.Night);
            DrawRect(r, Pal.Panel, false, 1f);
        }

        private void Text(string s, Vector2 at, int size, Color c)
        {
            DrawString(_font, at, s, HorizontalAlignment.Left, -1, size, c);
        }

        private void Bar(Rect2 r, float ratio, Color fill)
        {
            ratio = Mathf.Clamp(ratio, 0f, 1f);
            DrawRect(r, new Color(0, 0, 0, 0.55f));
            if (ratio > 0f) DrawRect(new Rect2(r.Position, new Vector2(r.Size.X * ratio, r.Size.Y)), fill);
        }

        // ---- 花名册 ----

        private void DrawRoster()
        {
            int x = RosterX + 8;
            Text("西  军", new Vector2(x, RosterY + 16), 12, Pal.Text);
            DrawString(_font, new Vector2(RosterX + RosterW - 66, RosterY + 16),
                Sim.Result != Outcome.Undecided ? "已分胜负"
                : InputOpen ? "等你下令" : "结算中",
                HorizontalAlignment.Left, -1, 11,
                Sim.Result != Outcome.Undecided ? Pal.TextDim : InputOpen ? Pal.West : Pal.Warn);

            int inTurn = Sim.Tick % Rules.TurnLength;
            Bar(new Rect2(x, RosterY + 21, RosterW - 16, 2),
                Sim.Result != Outcome.Undecided ? 0f : inTurn / (float)Rules.TurnLength, Pal.Warn);
            Text($"回合 {TurnNumber} · 本回合第 {inTurn}/{Rules.TurnLength} 刻",
                new Vector2(x, RosterY + 34), 10, Pal.TextDim);

            var mine = new List<Unit>();
            for (int i = 0; i < Sim.AllUnits.Count; i++)
                if (Sim.AllUnits[i].Side == Side.Player) mine.Add(Sim.AllUnits[i]);
            mine.Sort((a, b) => a.NumberId.CompareTo(b.NumberId));

            for (int i = 0; i < mine.Count; i++)
            {
                var u = mine[i];
                int y = RosterY + 48 + i * 38;
                bool sel = u.NumberId == SelectedNumberId && u.Alive;

                var card = new Rect2(x - 3, y - 3, RosterW - 10, 34);
                if (sel) DrawRect(card, new Color(Pal.West, 0.16f));
                DrawRect(card, sel ? Pal.West : Pal.Panel, false, 1f);

                if (!u.Alive)
                {
                    Text($"{u.Name} · {u.Kind.Full()}    已不存在", new Vector2(x + 2, y + 12), 11, Pal.TextDim);
                    continue;
                }

                string head = u.Routed ? $"{u.Name}  溃散" : $"{u.Name} · {u.Kind.Full()}";
                Text(head, new Vector2(x + 2, y + 12), 11, u.Routed ? Pal.Bad : Pal.Text);
                DrawString(_font, new Vector2(RosterX + RosterW - 52, y + 12), $"({u.X},{u.Y})",
                    HorizontalAlignment.Left, -1, 10, Pal.TextDim);

                float hpR = u.Hp / (float)u.Kind.Hp();
                Bar(new Rect2(x + 2, y + 17, 96, 3), hpR, Pal.Hp(hpR));
                Bar(new Rect2(x + 2, y + 22, 96, 2), u.Morale / (float)Rules.MaxMorale, Pal.Warn);
                Bar(new Rect2(x + 2, y + 26, 96, 2), u.Supply / (float)Rules.MaxSupply, Pal.Good);

                DrawString(_font, new Vector2(x + 104, y + 26), StanceOf(u),
                    HorizontalAlignment.Left, RosterW - 120, 10, Pal.TextDim);
            }
        }

        private static string StanceOf(Unit u)
        {
            if (u.StanceSchema != Schema.March) return "整备";
            if (!Payload.TryParseStep(u.StancePayload, out int dx, out int dy)) return "推进";
            string s = "";
            if (dx > 0) s += "→";
            else if (dx < 0) s += "←";
            if (dy > 0) s += "↓";
            else if (dy < 0) s += "↑";
            return "推进 " + (s == "" ? "原地" : s);
        }

        // ---- 敌情 ----

        private void DrawBeliefs()
        {
            int x = RosterX + 8;
            Text("你 听 到 的", new Vector2(x, BeliefY + 16), 12, Pal.Text);
            DrawString(_font, new Vector2(RosterX + RosterW - 84, BeliefY + 16), "路上 1~3 刻",
                HorizontalAlignment.Left, -1, 10, Pal.TextDim);

            var pool = new List<Contact>();
            for (int i = 0; i < Sim.AllUnits.Count; i++)
            {
                var u = Sim.AllUnits[i];
                if (u.Side != Side.Player || !u.Alive) continue;
                for (int c = 0; c < u.Contacts.Count; c++) pool.Add(u.Contacts[c]);
            }

            if (pool.Count == 0)
            {
                Text("前线一片漆黑。", new Vector2(x, BeliefY + 38), 11, Pal.TextDim);
                Text("地图只画你的兵眼睛看得见的那几格。", new Vector2(x, BeliefY + 54), 11, Pal.TextDim);
                return;
            }

            // 稳定序：新的在前 → x → y。与插入序无关。
            pool.Sort((a, c) =>
            {
                int byAge = a.ReportedAt - c.ReportedAt;
                if (byAge != 0) return byAge > 0 ? -1 : 1;
                if (a.X != c.X) return a.X.CompareTo(c.X);
                return a.Y.CompareTo(c.Y);
            });

            for (int i = 0; i < pool.Count && i < 4; i++)
            {
                var c = pool[i];
                bool fresh = c.IsFresh(Sim.Tick);
                int age = c.Age(Sim.Tick);
                int y = BeliefY + 36 + i * 19;

                // 新鲜画实心点，过期画空心点 —— 一眼看出该信哪条
                DrawRect(new Rect2(x, y - 7, 5, 5), fresh ? Pal.East : new Color(Pal.East, 0.3f));

                Text($"({c.X},{c.Y})", new Vector2(x + 10, y), 11, fresh ? Pal.Text : Pal.TextDim);
                Text(BandName(c.Band), new Vector2(x + 58, y), 11, fresh ? Pal.Text : Pal.TextDim);
                DrawString(_font, new Vector2(x + 128, y), fresh ? $"{age} 刻前" : $"过时 {age} 刻",
                    HorizontalAlignment.Left, -1, 10, fresh ? Pal.Warn : Pal.TextDim);
            }
        }

        private static string BandName(int band)
        {
            switch (band)
            {
                case 0: return "似是弱旅";
                case 2: return "似有重骑";
                default: return "敌情不明";
            }
        }

        // ---- 底栏 ----

        private void DrawFooter()
        {
            int x = FootX + 8;
            int y = FootY + 18;

            if (Sim.Result != Outcome.Undecided)
            {
                Text(ResultLine, new Vector2(x, y), 13, Sim.Result == Outcome.PlayerWins ? Pal.Good : Pal.Bad);
                Text("按 R 重开（同种子必得同一局）", new Vector2(x, y + 22), 11, Pal.TextDim);
                return;
            }

            if (!string.IsNullOrEmpty(Sim.WorldEvent))
                Text("界河自走：" + Sim.WorldEvent, new Vector2(x, y), 11, Pal.Warn);

            if (!string.IsNullOrEmpty(Hint))
                Text(Hint, new Vector2(x, y + 20), 11, Pal.West);

            Text("左键点兵=选中   点地图/WASD=推进", new Vector2(x, y + 46), 10, Pal.TextDim);
            Text("右键=整备   Tab=下一个   空格=交令", new Vector2(x, y + 60), 10, Pal.TextDim);
            Text("F=快进   R=重开", new Vector2(x, y + 74), 10, Pal.TextDim);
        }
    }
}
