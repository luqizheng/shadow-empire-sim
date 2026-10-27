// Program.cs · 界河 · 入口
//
// 这个程序想让人亲眼看见三件事：
//
//   ① 世界不会因为你发呆而停下。没有 pause 键，因为代码里没写过 pause。
//      你只能下指令，下完它就每刻兑现。
//
//   ② 「回合」是**输入权窗口**，不是世界暂停。
//      对方回合你改不了指令，但上一条持续指令照样每刻生效 —— 所以对方回合
//      不是白送的先手，这也正是"地图同时演进"的手感来源。
//
//   ③ 玩家的订单和 AI 的订单进**同一个队列、同一个 tick 的同一批结算**。
//      结算次序由 (seq, agentId, schema) 全序决定，与阵营无关。
//
//   dotnet run --project verify/ShadowEmpire.Demo.WarMap
//   dotnet run --project verify/ShadowEmpire.Demo.WarMap -- --auto          两边 AI，快进
//   dotnet run --project verify/ShadowEmpire.Demo.WarMap -- --verify        同种子跑两遍比世界史
//   dotnet run --project verify/ShadowEmpire.Demo.WarMap -- 1937 --speed 300

using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using ShadowEmpire.Sim;
using ShadowEmpire.WarCore;

namespace ShadowEmpire.Demo.WarMap
{
    internal static class Program
    {
        private const int MapW = 22;
        private const int MapH = 8;
        private const int DefaultSeed = 1937;

        private static int Main(string[] args)
        {
            TryUtf8();

            int seed = DefaultSeed;
            int tickMs = 550;
            int frames = 0;
            bool auto = false, verify = false, climate = false, color = true;

            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                int n;

                if (a == "--auto") { auto = true; continue; }
                if (a == "--verify") { verify = true; continue; }
                if (a == "--climate") { climate = true; continue; }
                if (a == "--trace") { Trace = true; continue; }
                if (a == "--no-color") { color = false; continue; }
                if (a == "--frames")
                {
                    if (i + 1 < args.Length && int.TryParse(args[++i], out n) && n > 0) frames = n;
                    continue;
                }
                if (a == "--speed")
                {
                    if (i + 1 < args.Length && int.TryParse(args[++i], out n) && n >= 0) tickMs = n;
                    continue;
                }
                if (int.TryParse(a, out n)) seed = n;
            }

            Ink.Enabled = color && !Console.IsOutputRedirected;

            if (verify) return RunVerify(seed);
            if (climate) return RunClimate();
            return RunBattle(seed, auto ? 0 : tickMs, humanPlayer: !auto, frames: frames);
        }

        // ===================================================================
        // 验证：同种子跑两遍，世界史必须逐条相同
        // ===================================================================

        private static int RunVerify(int seed)
        {
            var first = Simulate(seed);
            var second = Simulate(seed);

            var a = Dump(first);
            var b = Dump(second);

            Console.WriteLine();
            Console.WriteLine("  " + Ink.Of(ConsoleColor.White, "确  定  性  验  证"));
            Console.WriteLine("  " + Ink.Dim("同一颗种子，从头跑两遍，比较整条 append-only 世界史。"));
            Console.WriteLine("  " + Ink.Dim("A: " + a.Count + " 条 / " + first.Tick + " 刻 / " + first.Result
                + "     B: " + b.Count + " 条 / " + second.Tick + " 刻 / " + second.Result));

            if (SameHistory(a, b))
            {
                Console.WriteLine();
                Console.WriteLine("  " + Ink.Of(ConsoleColor.Green, "  ✓ 逐条相同")
                    + Ink.Dim("   " + a.Count + " 条事实 · " + first.Tick + " 刻 · " + first.Result));
                Console.WriteLine();
                return 0;
            }

            Console.WriteLine();
            Console.WriteLine("  " + Ink.Of(ConsoleColor.Red, "  ✗ 出现分歧"));
            int n = Math.Min(a.Count, b.Count);
            int shown = 0;
            for (int i = 0; i < n && shown < 5; i++)
            {
                if (a[i] == b[i]) continue;
                Console.WriteLine("      第 " + i + " 条：");
                Console.WriteLine("        A: " + a[i]);
                Console.WriteLine("        B: " + b[i]);
                shown++;
            }
            if (shown == 0)
            {
                Console.WriteLine("      前 " + n + " 条完全相同，长度却不同：");
                if (a.Count > n) Console.WriteLine("        A 多出: " + a[n]);
                if (b.Count > n) Console.WriteLine("        B 多出: " + b[n]);
            }
            Console.WriteLine();
            return 1;
        }

        private static Battle Simulate(int seed)
        {
            var b = new Battle(seed, MapW, MapH, humanPlayer: false);
            int guard = Rules.MaxTicks + 4;
            while (b.Result == Outcome.Undecided && guard-- > 0) b.Step();
            return b;
        }

        private static List<string> Dump(Battle b)
        {
            var list = new List<string>();
            foreach (var f in b.History)
                list.Add("t" + f.At.ToString("D5") + " " + f.Id + " " + f.Describe());
            return list;
        }

        /// <summary>逐条逐位比较。<c>List&lt;T&gt;</c> 的 <c>==</c> 是引用比较，别用。</summary>
        private static bool SameHistory(List<string> a, List<string> b)
        {
            if (a.Count != b.Count) return false;
            for (int i = 0; i < a.Count; i++)
                if (!string.Equals(a[i], b[i], StringComparison.Ordinal)) return false;
            return true;
        }

        // ===================================================================
        // 气候自检：多种子双跑对拍 + 天气事实断言 + 复盘折叠还原
        // ===================================================================

        private static readonly int[] ClimateSeeds = { 1937, 7, 42, 999, 20261027 };

        private static int RunClimate()
        {
            Console.WriteLine();
            Console.WriteLine("  " + Ink.Of(ConsoleColor.White, "气  候  自  检"));
            Console.WriteLine("  " + Ink.Dim("多种子双跑对拍世界史 · 天气事实「变了才入史、条数不超窗口数」· 复盘折叠还原天色。"));
            Console.WriteLine();

            int failed = 0;
            foreach (int seed in ClimateSeeds)
            {
                var a = SimulateForClimate(seed);
                var b = SimulateForClimate(seed);

                bool same = SameHistory(Dump(a), Dump(b));

                string timeline = WeatherTimeline(a, out int weatherFacts);
                int windowCap = a.Tick / ClimateRules.WindowTicks + 1;
                bool sane = weatherFacts >= 1 && weatherFacts <= windowCap;

                // 复盘：把世界史从头叠回去，天色必须和模拟终态一致（Current 已全部 Commit）。
                var replay = new ReplayState(GameMap.Build(MapW, MapH));
                foreach (var f in a.History)
                {
                    var s = f as StateChangedFact;
                    if (s != null) replay.Apply(s.SubjectPath, s.Value);
                }
                bool folded = replay.Weather == a.WeatherNow;

                if (same && sane && folded)
                {
                    Console.WriteLine("  " + Ink.Of(ConsoleColor.Green, "  ✓")
                        + Ink.Dim("  种子 " + seed + " · " + a.Tick + " 刻 · 天气翻转 " + weatherFacts + "/" + windowCap + " 窗 · 复盘一致"));
                    Console.WriteLine("  " + Ink.Dim("      " + timeline));
                }
                else
                {
                    failed++;
                    Console.WriteLine("  " + Ink.Of(ConsoleColor.Red, "  ✗")
                        + Ink.Dim("  种子 " + seed + " · 双跑一致=" + same
                        + " · 事实 sane=" + sane + " · 复盘一致=" + folded));
                }
            }

            Console.WriteLine();
            return failed == 0 ? 0 : 1;
        }

        /// <summary>
        /// 气候自检专用：不随胜负收卷，硬跑满一年（320 刻）——
        /// 战斗可能 29 刻就完，那样的局里"一场雨都没下"是正常的；
        /// 气候要验的是四季全覆盖，胜负收卷留给 --verify。
        /// </summary>
        private static Battle SimulateForClimate(int seed)
        {
            var b = new Battle(seed, MapW, MapH, humanPlayer: false);
            while (b.Tick < Rules.MaxTicks) b.Step();
            return b;
        }

        /// <summary>从世界史抽出天气翻转序列（天色 晴 → 雨@t16 → …），顺带数出事实条数。</summary>
        private static string WeatherTimeline(Battle b, out int weatherFacts)
        {
            var sb = new StringBuilder("天色 晴");
            weatherFacts = 0;
            string path = "entities." + Rules.MapAgentId.ToString(System.Globalization.CultureInfo.InvariantCulture)
                        + "." + Field.Weather;

            foreach (var f in b.History)
            {
                var s = f as StateChangedFact;
                if (s == null) continue;
                if (!string.Equals(s.SubjectPath, path, StringComparison.Ordinal)) continue;

                weatherFacts++;
                float v = BitConverter.Int32BitsToSingle(unchecked((int)s.Value.ContentId));
                sb.Append(" → ").Append(((WeatherKind)(int)v).Name())
                  .Append('@').Append('t').Append(f.At);
            }
            return sb.ToString();
        }

        // ===================================================================
        // 战斗
        // ===================================================================

        private static int RunBattle(int seed, int tickMs, bool humanPlayer, int frames = 0)
        {
            var b = new Battle(seed, MapW, MapH, humanPlayer);

            bool interactive = humanPlayer && !Console.IsInputRedirected;
            bool draw = interactive || frames > 0;

            Prologue(b, interactive, tickMs, frames);

            int selected = 0;
            int lastTurn = -1;
            bool inputLocked = false;
            bool quit = false;
            string hint = "";

            while (b.Result == Outcome.Undecided)
            {
                // 回合边界 —— 注意：这里只改「能不能改指令」，不改世界。
                if (b.Turn != lastTurn)
                {
                    lastTurn = b.Turn;
                    inputLocked = false;
                    hint = "";
                    if (interactive)
                        Console.WriteLine("  " + Ink.Of(ConsoleColor.DarkCyan,
                            "── 回合 " + b.Turn + " · " + b.Season.Name() + "·" + b.WeatherNow.Name()
                            + " · " + (b.PlayerHasInput ? "你的输入窗口" : "对方回合（你的指令仍在生效）") + " ──"));
                }

                if (interactive)
                {
                    var unit = SelectedUnit(b, selected);
                    if (unit == null || !unit.Alive) selected = NextLiving(b, selected);
                    hint = PumpKeys(b, ref selected, ref inputLocked, out quit);
                }

                int now = b.Tick;
                b.Step();

                if (draw) Board.Draw(b, selected, hint);
                else AutoLine(b, now);

                if (quit) break;
                if (b.Tick >= Rules.MaxTicks) break;
                if (tickMs > 0) Thread.Sleep(tickMs);
            }

            Epilogue(b);
            Board.Replay(b, seed, MapW, MapH, stride: b.Tick >= 160 ? 40 : 20);
            return b.Result == Outcome.PlayerWins ? 0 : 1;
        }

        // ------------------------------------------------------------------

        private static Unit SelectedUnit(Battle b, int index)
        {
            var mine = Board.PlayerUnits(b);
            return (index >= 0 && index < mine.Count) ? mine[index] : null;
        }

        private static int NextLiving(Battle b, int from)
        {
            var mine = Board.PlayerUnits(b);
            if (mine.Count == 0) return 0;
            for (int i = 1; i <= mine.Count; i++)
            {
                var u = mine[(from + i) % mine.Count];
                if (u.Alive) return (from + i) % mine.Count;
            }
            return from;
        }

        /// <summary>
        /// 收键盘。**它改的只是「选中谁、这条持续指令是什么」** ——
        /// 世界本身一秒也没有停过。
        /// </summary>
        private static string PumpKeys(Battle b, ref int selected, ref bool inputLocked, out bool quit)
        {
            quit = false;
            var keys = new List<ConsoleKeyInfo>();

            try
            {
                while (Console.KeyAvailable) keys.Add(Console.ReadKey(true));
            }
            catch (InvalidOperationException)
            {
                // 输入被重定向 —— 当作没按键。
            }

            string hint = "";
            var mine = Board.PlayerUnits(b);

            foreach (var k in keys)
            {
                // 收兵 / 认输在任何时候都有效（它也不停世界，它是不玩了）
                if (k.Key == ConsoleKey.Q)
                {
                    quit = true;
                    return "";
                }

                bool mineNow = b.PlayerHasInput && !inputLocked;
                if (!mineNow)
                {
                    hint = b.PlayerHasInput
                        ? "你已交出本回合 —— 上一条指令仍在生效，但改不了了。"
                        : "对方回合：改不了指令，但你的持续指令照旧每刻兑现。";
                    continue;
                }

                if (k.Key == ConsoleKey.D1 || k.Key == ConsoleKey.NumPad1) selected = 0;
                else if (k.Key == ConsoleKey.D2 || k.Key == ConsoleKey.NumPad2) selected = 1;
                else if (k.Key == ConsoleKey.D3 || k.Key == ConsoleKey.NumPad3) selected = 2;
                else if (k.Key == ConsoleKey.D4 || k.Key == ConsoleKey.NumPad4) selected = 3;
                else if (k.Key == ConsoleKey.Tab) selected = (selected + 1) % Math.Max(1, mine.Count);
                else if (k.Key == ConsoleKey.Enter)
                {
                    inputLocked = true;
                    hint = "本回合输入权已交出。世界照走。";
                }
                else if (k.Key == ConsoleKey.Spacebar)
                {
                    var u = SelectedUnit(b, selected);
                    if (u != null && u.Alive)
                    {
                        u.StanceSchema = Schema.Brace;
                        u.StancePayload = "";
                        hint = u.Name + " 原地整备 —— 停的是【它】，不是这盘棋。";
                    }
                }
                else
                {
                    int dx, dy;
                    if (!TryStep(k.Key, out dx, out dy)) continue;
                    var u = SelectedUnit(b, selected);
                    if (u == null || !u.Alive) { hint = "这个兵已经不在了。"; continue; }
                    u.StanceSchema = Schema.March;
                    u.StancePayload = Payload.Step(dx, dy);
                    hint = u.Name + " 转向 " + (dx > 0 ? "东" : dx < 0 ? "西" : "") + (dy > 0 ? "南" : dy < 0 ? "北" : "")
                        + "，直到你改它为止。";
                }
            }

            return hint;
        }

        private static bool TryStep(ConsoleKey key, out int dx, out int dy)
        {
            dx = 0; dy = 0;
            switch (key)
            {
                case ConsoleKey.LeftArrow:
                case ConsoleKey.A: dx = -1; return true;
                case ConsoleKey.RightArrow:
                case ConsoleKey.D: dx = 1; return true;
                case ConsoleKey.UpArrow:
                case ConsoleKey.W: dy = -1; return true;
                case ConsoleKey.DownArrow:
                case ConsoleKey.S: dy = 1; return true;
                default: return false;
            }
        }

        // ------------------------------------------------------------------

        private static void AutoLine(Battle b, int tick)
        {
            var sb = new StringBuilder();
            sb.Append("  t").Append(Fmt.PadLeft(Fmt.Num(tick), 4))
              .Append("  ").Append(Ink.Dim("西 " + b.AliveCount(Side.Player) + " · 东 " + b.AliveCount(Side.Enemy)))
              .Append("  ").Append(Ink.Of(ConsoleColor.Blue, "〔" + b.Season.Name() + "·" + b.WeatherNow.Name() + "〕"))
              .Append("   ");

            foreach (var v in b.VerdictsAt(tick)) sb.Append(v).Append("   ");

            if (!string.IsNullOrEmpty(b.ClimateEvent))
                sb.Append(Ink.Of(ConsoleColor.Blue, "〔天候〕" + b.ClimateEvent + "   "));

            if (!string.IsNullOrEmpty(b.WorldEvent))
                sb.Append(Ink.Of(ConsoleColor.Magenta, "〔界河〕" + b.WorldEvent));

            Console.WriteLine(sb.ToString());
            if (Trace) Console.WriteLine(Ink.Dim(b.Trace()));
        }

        private static bool Trace;

        // ===================================================================
        // 卷首 / 卷末
        // ===================================================================

        private static void Prologue(Battle b, bool interactive, int tickMs, int frames)
        {
            Console.WriteLine();
            Console.WriteLine("  " + Ink.Of(ConsoleColor.White, "  界    河"));
            Console.WriteLine("  " + Ink.Dim("  ──────────────────────────────────────────────────────────────"));
            Console.WriteLine("  " + Ink.Dim("  两岸隔一条界河，河上只有一处渡口，河两边各有一座砦。"));
            Console.WriteLine("  " + Ink.Dim("  谁先占住对面的砦，谁的兵就断补给；谁把对方打光，谁就赢。"));
            Console.WriteLine();
            Console.WriteLine("  " + Ink.Of(ConsoleColor.Cyan, "  你不会暂停这个世界。"));
            Console.WriteLine("  " + Ink.Dim("  这套代码里没有 pause —— 引擎没有暂停点，本 demo 也没有往里写。"));
            Console.WriteLine("  " + Ink.Dim("  你能做的只有：改一个兵的持续指令。空格停的是【那一个兵】。"));
            Console.WriteLine();
            Console.WriteLine("  " + Ink.Of(ConsoleColor.Yellow, "  三件要知道的事："));
            Console.WriteLine("  " + Ink.Dim("   ① 回合是输入窗口，不是世界暂停。对方回合你的指令照旧每刻生效。"));
            Console.WriteLine("  " + Ink.Dim("   ② 目击报告在路上要走 1~3 刻。等你听见，人已经动了 —— 打的就是这个时间差。"));
            Console.WriteLine("  " + Ink.Dim("   ③ 天有自己的节奏：80 刻一季，夏汛冬枯。雨雪蔽目、弓弦受潮 —— 谁也停不了它。"));
            Console.WriteLine();

            if (interactive)
            {
                Console.WriteLine("  " + Ink.Dim("  1-4 选兵   WASD/方向 推进   空格 整备   Enter 交出本回合   Q 收兵"));
                Console.WriteLine("  " + Ink.Dim("  一刻 " + tickMs + " 毫秒，一个回合 " + Rules.TurnLength + " 刻。"));
            }
            else if (frames > 0)
            {
                Console.WriteLine("  " + Ink.Dim("  （逐帧演示模式：没有键盘，西军的持续指令保持默认整备）"));
            }
            else
            {
                Console.WriteLine("  " + Ink.Dim("  （自动推演模式：两边都由 AI 指挥）"));
            }

            Console.WriteLine("  " + Ink.Dim("  种子 " + b.Seed + " · 地形 " + MapW + "×" + MapH
                + " · 同种子必得同一局（随机只走 SimRNG 分域流，不用真实时钟）"));
            Console.WriteLine();
        }

        private static void Epilogue(Battle b)
        {
            Console.WriteLine();
            Console.WriteLine("  " + Ink.Dim("  ════════════════════════════════════════════════════════════════"));

            switch (b.Result)
            {
                case Outcome.PlayerWins:
                    Console.WriteLine("  " + Ink.Of(ConsoleColor.Green, "  西 军 胜  ·  第 " + b.EndTick + " 刻"));
                    break;
                case Outcome.EnemyWins:
                    Console.WriteLine("  " + Ink.Of(ConsoleColor.Red, "  东 军 胜  ·  第 " + b.EndTick + " 刻"));
                    break;
                default:
                    Console.WriteLine("  " + Ink.Of(ConsoleColor.Yellow, "  未  决  ·  第 " + b.EndTick + " 刻"));
                    break;
            }

            if (!string.IsNullOrEmpty(b.ResultLine))
                Console.WriteLine("  " + Ink.Dim("  " + b.ResultLine));

            Console.WriteLine();
            Console.WriteLine("  " + Ink.Dim("  世 界 史  " + b.History.Count + " 条事实（append-only，不删不改）"
                + "   其中 StateChangedFact "
                + CountState(b) + " 条 —— 复盘就是把它们叠回去"));
            Console.WriteLine();
        }

        private static int CountState(Battle b)
        {
            int n = 0;
            foreach (var f in b.History) if (f is StateChangedFact) n++;
            return n;
        }

        private static void TryUtf8()
        {
            try { Console.OutputEncoding = new UTF8Encoding(false); }
            catch (Exception) { /* 重定向或不支持时忽略 */ }
        }
    }
}
