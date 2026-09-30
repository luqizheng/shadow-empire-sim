// Board.cs · 界河 · 控制台渲染
//
// 两条纪律在画面上都能看见：
//   ① 视野外画成雾 —— 玩家看到的永远不超过他的兵的眼睛。
//   ② 敌情分「新鲜」与「已过时」—— 因为报告在路上要 1~3 刻，那时人已经动了。

using System;
using System.Collections.Generic;
using System.Text;
using ShadowEmpire.Sim;
using ShadowEmpire.WarCore;

namespace ShadowEmpire.Demo.WarMap
{
    internal static class Board
    {
        // ------------------------------------------------------------------
        // 主渲染
        // ------------------------------------------------------------------

        public static void Draw(Battle b, int selectedIndex, string hint)
        {
            Console.WriteLine();
            Header(b);
            Map(b, selectedIndex);
            Roster(b, selectedIndex);
            Belief(b);
            EventLine(b, hint);
        }

        private static void Header(Battle b)
        {
            string phase = b.PlayerHasInput
                ? Ink.Of(ConsoleColor.Green, "我方输入")
                : Ink.Of(ConsoleColor.Yellow, "对方回合");

            string note = b.PlayerHasInput
                ? "空格 = 停住【选中这一个兵】，不是停世界"
                : "改不了指令，但上一条持续指令仍然每刻生效";

            Console.WriteLine("  " + Ink.Of(ConsoleColor.White, "界  河")
                + "  " + Ink.Dim("界河自走 · 本局没有暂停键"));

            string left = "t" + Fmt.PadLeft(Fmt.Num(b.Tick), 4) + " /"
                + Fmt.PadLeft(Fmt.Num(Rules.MaxTicks), 5)
                + "   回合 " + Fmt.PadLeft(Fmt.Num(b.Turn), 2) + "  " + phase;

            Console.WriteLine("  " + Fmt.PadRight(left, 36) + Ink.Dim(note));
        }

        public static void Map(Battle b, int selectedIndex)
        {
            var vis = PlayerVisibility(b);
            var known = PlayerKnown(b);
            var mine = PlayerUnits(b);
            Unit selected = (selectedIndex >= 0 && selectedIndex < mine.Count) ? mine[selectedIndex] : null;

            var sb = new StringBuilder();
            sb.Append("     ");
            for (int x = 0; x < b.Map.Width; x++) sb.Append(Fmt.PadLeft(Fmt.Num(x % 10), 3));
            sb.AppendLine();

            for (int y = 0; y < b.Map.Height; y++)
            {
                sb.Append("   ").Append(Fmt.PadLeft(Fmt.Num(y), 2)).Append(' ');

                for (int x = 0; x < b.Map.Width; x++)
                {
                    var unit = UnitAt(b, x, y);
                    bool seen = vis[x, y];

                    if (unit != null && unit.Side == Side.Player)
                    {
                        bool isSel = selected != null && selected.NumberId == unit.NumberId;
                        sb.Append(Ink.Of(isSel ? ConsoleColor.White : ConsoleColor.Cyan,
                            Fmt.PadLeft((isSel ? "[" : " ") + unit.Kind.Name(), 3)));
                        continue;
                    }
                    if (unit != null && seen)
                    {
                        // 敌人只用颜色区分，不加额外字形 —— 山丘也是 ▲，撞了就分不清了。
                        sb.Append(Ink.Of(ConsoleColor.Red, Fmt.PadLeft(" " + unit.Kind.Name(), 3)));
                        continue;
                    }
                    if (!seen)
                    {
                        sb.Append(known.Contains(Code(x, y))
                            ? Ink.Of(ConsoleColor.DarkRed, " ? ")
                            : Ink.Dim("░░░"));
                        continue;
                    }
                    sb.Append(Ink.Of(ConsoleColor.DarkCyan,
                        Fmt.PadLeft(Tiles.Glyph(b.Map.At(x, y)).ToString(), 3)));
                }
                sb.AppendLine();
            }
            Console.Write(sb.ToString());
        }

        public static List<Unit> PlayerUnits(Battle b)
        {
            var list = new List<Unit>();
            for (int i = 0; i < b.AllUnits.Count; i++)
                if (b.AllUnits[i].Side == Side.Player) list.Add(b.AllUnits[i]);
            list.Sort((a, c) => a.NumberId.CompareTo(c.NumberId));
            return list;
        }

        private static void Roster(Battle b, int selectedIndex)
        {
            var mine = PlayerUnits(b);

            Console.WriteLine("  " + Ink.Of(ConsoleColor.White, "西军（你）")
                + "  " + Ink.Dim("1-4 选兵   WASD/方向键 推进   空格 整备（只停这一个兵）   Enter 交出本回合   Q 收兵"));

            for (int i = 0; i < mine.Count; i++)
            {
                var u = mine[i];
                bool dead = !u.Alive;
                bool isSel = i == selectedIndex && !dead;

                string head = (isSel ? "▸" : " ") + " "
                    + Fmt.PadRight(u.Name + "·" + u.Kind.Full(), 9)
                    + Fmt.PadLeft("(" + u.X + "," + u.Y + ")", 8)
                    + "  血" + Fmt.PadLeft(Fmt.Num(u.Hp), 3)
                    + "  气" + Fmt.PadLeft(Fmt.Num(u.Morale), 4)
                    + "  补" + Fmt.PadLeft(Fmt.Num(u.Supply), 4) + "  ";

                string tail = dead ? Ink.Dim("已不存在")
                    : u.Routed ? Ink.Of(ConsoleColor.DarkRed, "溃散中 · 只顾回跑")
                    : Ink.Dim(StanceOf(u));

                Console.WriteLine("    "
                    + Ink.Of(dead ? ConsoleColor.DarkGray : (isSel ? ConsoleColor.White : ConsoleColor.Cyan), head)
                    + tail);
            }
            Console.WriteLine();
        }

        private static string StanceOf(Unit u)
        {
            if (u.StanceSchema != Schema.March) return "整备（原地不动）";
            int dx, dy;
            if (!Payload.TryParseStep(u.StancePayload, out dx, out dy)) return "推进";
            string s = "";
            if (dx > 0) s += "→";
            else if (dx < 0) s += "←";
            if (dy > 0) s += "↓";
            else if (dy < 0) s += "↑";
            return "推进 " + (s == "" ? "原地" : s);
        }

        private static void Belief(Battle b)
        {
            Console.WriteLine("  " + Ink.Of(ConsoleColor.White, "你听到的")
                + "  " + Ink.Dim("报告在路上要 1~3 刻。等你听到，人已经动了。"));

            var pool = new List<Contact>();
            foreach (var u in b.AllUnits)
            {
                if (u.Side != Side.Player || !u.Alive) continue;
                for (int i = 0; i < u.Contacts.Count; i++) pool.Add(u.Contacts[i]);
            }

            if (pool.Count == 0)
            {
                Console.WriteLine("    " + Ink.Dim("—— 前线一片漆黑。地图只会画出你的兵眼睛看得见的那几格。"));
                Console.WriteLine();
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

            for (int i = 0; i < pool.Count && i < 6; i++)
            {
                var c = pool[i];
                bool fresh = c.IsFresh(b.Tick);
                int age = c.Age(b.Tick);

                string row = (fresh ? Ink.Of(ConsoleColor.DarkRed, "●") : Ink.Dim("○"))
                    + " (" + Fmt.PadLeft(Fmt.Num(c.X), 2) + "," + Fmt.PadLeft(Fmt.Num(c.Y), 2) + ")"
                    + "  " + Fmt.PadRight(BandName(c.Band), 10)
                    + (fresh
                        ? Ink.Of(ConsoleColor.Yellow, Fmt.PadLeft("新鲜 · " + Fmt.Num(age) + " 刻前", 20))
                        : Ink.Dim(Fmt.PadLeft("已过时 " + Fmt.Num(age) + " 刻，多半没人了", 20)))
                    + "  由 " + UnitName(b, c.Reporter) + " 目击"
                      + (c.Trust == TrustLevel.High ? "（近）" : "（远）");

                Console.WriteLine("    " + row);
            }
            Console.WriteLine();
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

        private static string UnitName(Battle b, int id)
        {
            var u = b.FindUnit(id);
            return u != null ? u.Name : "?";
        }

        private static void EventLine(Battle b, string hint)
        {
            if (!string.IsNullOrEmpty(b.WorldEvent))
                Console.WriteLine("  " + Ink.Of(ConsoleColor.Magenta, "界河自走： " + b.WorldEvent));
            if (!string.IsNullOrEmpty(hint))
                Console.WriteLine("  " + Ink.Of(ConsoleColor.Yellow, hint));
            Console.WriteLine();
        }

        // ------------------------------------------------------------------
        // 视野
        // ------------------------------------------------------------------

        public static bool[,] PlayerVisibility(Battle b)
        {
            var vis = new bool[b.Map.Width, b.Map.Height];
            foreach (var u in b.AllUnits)
            {
                if (u.Side != Side.Player || !u.Alive) continue;
                int x0 = Math.Max(0, u.X - u.Sight), x1 = Math.Min(b.Map.Width - 1, u.X + u.Sight);
                int y0 = Math.Max(0, u.Y - u.Sight), y1 = Math.Min(b.Map.Height - 1, u.Y + u.Sight);
                for (int y = y0; y <= y1; y++)
                    for (int x = x0; x <= x1; x++)
                        if (b.Map.HasLineOfSight(u.X, u.Y, x, y)) vis[x, y] = true;
            }
            return vis;
        }

        public static HashSet<int> PlayerKnown(Battle b)
        {
            var set = new HashSet<int>();
            foreach (var u in b.AllUnits)
            {
                if (u.Side != Side.Player || !u.Alive) continue;
                for (int i = 0; i < u.Contacts.Count; i++)
                    set.Add(Code(u.Contacts[i].X, u.Contacts[i].Y));
            }
            return set;
        }

        private static int Code(int x, int y) => y * 1000 + x;

        private static Unit UnitAt(Battle b, int x, int y)
        {
            for (int i = 0; i < b.AllUnits.Count; i++)
            {
                var u = b.AllUnits[i];
                if (u.Alive && u.X == x && u.Y == y) return u;
            }
            return null;
        }

        // ------------------------------------------------------------------
        // 战后复盘 —— 直接折叠 append-only 世界史，不另存录像
        // ------------------------------------------------------------------

        public static void Replay(Battle finished, int seed, int width, int height, int stride)
        {
            var fresh = new Battle(seed, width, height);
            var state = new ReplayState(GameMap.Build(width, height));

            foreach (var u in fresh.AllUnits)
                state.Put(u.NumberId, new ReplayUnit
                {
                    Name = u.Name,
                    Side = u.Side,
                    Kind = u.Kind,
                    X = u.X,
                    Y = u.Y,
                    Hp = u.Hp,
                    Morale = u.Morale,
                    Supply = u.Supply,
                    Alive = u.Alive,
                });

            Console.WriteLine();
            Console.WriteLine(Ink.Dim("  ════════════════════════════════════════════════════════════════════"));
            Console.WriteLine(Ink.Of(ConsoleColor.White, "  战 后 复 盘"));
            Console.WriteLine(Ink.Dim("  ────────────────────────────────────────────────────────────────────"));
            Console.WriteLine(Ink.Dim("  没有录像文件。下面每一帧，都是把 append-only 世界史里的"));
            Console.WriteLine(Ink.Dim("  StateChangedFact 从头叠出来的 —— 引擎只增不改，所以叠得回去。"));
            Console.WriteLine(Ink.Dim("  ────────────────────────────────────────────────────────────────────"));

            int lastTick = -1;
            foreach (var f in finished.History)
            {
                var sc = f as StateChangedFact;
                if (sc == null) continue;

                state.Apply(sc.SubjectPath, sc.Value);
                if (f.At == lastTick || f.At % stride != 0) continue;
                lastTick = f.At;
                Frame(state, f.At);
            }

            int tail = finished.EndTick < 0 ? finished.Tick : finished.EndTick;
            if (lastTick != tail) Frame(state, tail);
        }

        private static void Frame(ReplayState state, int tick)
        {
            Console.WriteLine();
            Console.WriteLine("  " + Ink.Of(ConsoleColor.DarkCyan,
                "── t" + Fmt.PadLeft(Fmt.Num(tick), 4) + " ───────────────────────────────────"));

            var map = state.Map;
            var sb = new StringBuilder();
            sb.Append("     ");
            for (int x = 0; x < map.Width; x++) sb.Append(Fmt.PadLeft(Fmt.Num(x % 10), 3));
            sb.AppendLine();

            for (int y = 0; y < map.Height; y++)
            {
                sb.Append("   ").Append(Fmt.PadLeft(Fmt.Num(y), 2)).Append(' ');
                for (int x = 0; x < map.Width; x++)
                {
                    var u = state.At(x, y);
                    sb.Append(u != null && u.Alive
                        ? Ink.Of(u.Side.Color(), Fmt.PadLeft(u.Kind.Name(), 3))
                        : Ink.Of(ConsoleColor.DarkCyan, Fmt.PadLeft(Tiles.Glyph(map.At(x, y)).ToString(), 3)));
                }
                sb.AppendLine();
            }
            Console.Write(sb.ToString());

            var alive = new List<ReplayUnit>(state.Units.Values);
            alive.RemoveAll(u => !u.Alive);
            alive.Sort((a, c) =>
            {
                int bySide = ((int)a.Side).CompareTo((int)c.Side);
                return bySide != 0 ? bySide : a.Id.CompareTo(c.Id);
            });

            var line = new StringBuilder("     ");
            foreach (var u in alive)
                line.Append(Ink.Of(u.Side.Color(),
                        Fmt.PadRight(u.Name + "·" + u.Kind.Full(), 9) + "血" + Fmt.PadLeft(Fmt.Num(u.Hp), 3)))
                    .Append(' ');
            Console.WriteLine(line.ToString());
        }
    }
}
