// Program.cs · 煤山那一夜 · 入口
//
// 崇祯十七年三月十九，煤山。
// 消息不是同时到达的：它按渠道走、按机密拦、按保真度走样。
// 这个 demo 让引擎跑这件事，然后一天一天讲给你听。
//
//   dotnet run --project verify/ShadowEmpire.Demo.CoalHill
//   dotnet run --project verify/ShadowEmpire.Demo.CoalHill -- 1644     （指定种子）

using System;
using System.Collections.Generic;
using ShadowEmpire.Sim;

namespace ShadowEmpire.Demo.CoalHill
{
    internal static class Program
    {
        /// <summary>上限：九十日。崇祯十七年四月到五月，天下也该有个说法了。</summary>
        private const int MaxDays = 90;

        /// <summary>连续几日无事件即收卷（消息还在路上，不必硬撑）。</summary>
        private const int QuietDays = 8;

        private static int Main(string[] args)
        {
            TryUtf8();

            int seed = 1644;                       // 崇祯十七年的公历年份
            bool brief = false;

            foreach (var arg in args)
            {
                if (arg == "--brief" || arg == "-b") { brief = true; continue; }
                int parsed;
                if (int.TryParse(arg, out parsed)) seed = parsed;
            }

            var court = Court.Build(seed);
            court.Chronicle.Brief = brief;
            Prologue(court, seed, brief);

            int quiet = 0;
            int tick = 0;

            for (tick = 0; tick < MaxDays; tick++)
            {
                court.Chronicle.BeginDay();

                // 引擎只认 tick。「一日 = 一 tick」是本 demo 的派生约定，
                // 历法（崇祯十七年三月廿二）也由本层换算，引擎里没有 day。
                PerceptionDecisionResult result = court.RunDay(tick);
                court.Chronicle.Render(court, tick, result);

                quiet = court.Chronicle.TodayEvents > 0 ? 0 : quiet + 1;

                if (court.Ended) break;            // 终局落地，收卷
                if (quiet >= QuietDays) break;     // 天下无事，亦收卷
            }

            Epilogue(court, tick);
            return 0;
        }

        // ====================================================================
        // 卷首
        // ====================================================================

        private static void Prologue(Court court, int seed, bool brief)
        {
            Console.WriteLine();
            Line(ConsoleColor.White, "  煤  山  那  一 夜");
            Line(ConsoleColor.DarkGray,
                "  ────────────────────────────────────────────────────────────  ");
            Line(ConsoleColor.Gray, "  崇祯十七年三月十九，帝自缢于煤山。");
            Line(ConsoleColor.Gray, "  这件事发生在午时三刻，而它的影响要用一个月才说完。");
            Console.WriteLine();
            Line(ConsoleColor.DarkGray, "  此刻听得见它的，只有三类人：");
            Line(ConsoleColor.Gray, "    亲见者   —— 在煤山，在宫里，在丹墀之下");
            Line(ConsoleColor.Gray, "    内线     —— 闯军的死士在宫里，满洲的耳目也在宫里");
            Line(ConsoleColor.Gray, "    其余     —— 此刻什么都不知道，还在照常上朝");
            Console.WriteLine();
            Line(ConsoleColor.DarkGray, "  十二个 listener · seed = " + seed + " · 1 tick = 1 日"
                + (brief ? " · 精简模式（--brief）" : ""));
            Console.WriteLine();
        }

        // ====================================================================
        // 卷末
        // ====================================================================

        private static void Epilogue(Court court, int lastTick)
        {
            Console.WriteLine();
            Line(ConsoleColor.DarkGray,
                "  ════════════════════════════════════════════════════════════════");

            if (court.Ended)
            {
                Line(ConsoleColor.White, "  终局 · 第 " + court.EndTick + " 日");
                Line(ConsoleColor.Gray, "  " + court.EndLine);
            }
            else
            {
                Line(ConsoleColor.White, "  收卷 · 第 " + lastTick + " 日（未见终局）");
                Line(ConsoleColor.Gray, "  史书至此中断——消息还在路上。");
            }

            Console.WriteLine();
            Line(ConsoleColor.DarkCyan, "  〔帝崩之信：谁在第几日听见〕");
            Line(ConsoleColor.DarkGray, "   " + Fmt.PadRight("主体", 13) + Fmt.PadRight("地", 8)
                + Fmt.PadRight("直闻帝崩", 12) + Fmt.PadRight("闻京城之变", 14) + "他听到的说法");
            Console.WriteLine();

            var agents = new List<CourtAgent>(court.Agents);
            agents.Sort((a, b) =>
            {
                int byDay = a.FirstKnownTick(Beats.EmperorDies)
                    .CompareTo(b.FirstKnownTick(Beats.EmperorDies));
                return byDay != 0 ? byDay : string.CompareOrdinal(a.Name, b.Name);
            });

            foreach (var a in agents)
            {
                int day = a.FirstKnownTick(Beats.EmperorDies);
                int aware = Court.FirstAwareTick(a);

                string when = day < 0 ? "始终未闻" : "第 " + day + " 日";
                string awareWhen = aware < 0 ? "始终未闻" : "第 " + aware + " 日";

                // 「他听到的说法」：亲历者讲帝崩本身，其余讲最早听到的「京城完了」。
                string what = "到最后一刻，他还活在另一个世界里";
                Learned first = a.First(Beats.EmperorDies);
                if (first != null)
                {
                    what = first.Fidelity >= 0.99 && first.Delay == 0
                        ? "亲见 · " + Fmt.Cut(first.Retold, 18)
                        : first.Distorted ? "「" + first.Retold + "」（谣言）"
                        : Fmt.Cut(first.Retold, 20);
                }
                else
                {
                    first = a.First(Beats.CapitalRiot);
                    if (first != null)
                    {
                        what = first.Distorted ? "「" + first.Retold + "」（谣言）"
                            : Fmt.Cut(first.Retold, 20);
                    }
                }

                Line(ConsoleColor.DarkGray, "   " + Fmt.PadRight(a.Name, 13)
                    + Fmt.PadRight(a.Place, 8)
                    + Fmt.PadRight(when, 12)
                    + Fmt.PadRight(awareWhen, 14)
                    + what);
            }

            Console.WriteLine();
            Line(ConsoleColor.DarkCyan, "  〔天下之局〕");
            Console.WriteLine();

            foreach (var f in court.World.All())
            {
                Console.WriteLine();
                Line(ConsoleColor.White, "   " + Fmt.PadRight(f.Name, 8));
                Line(ConsoleColor.Gray, "        " + GaugeLine("秩序", f.Order)
                    + "   " + GaugeLine("民心", f.Morale));
                Line(ConsoleColor.Gray, "        " + GaugeLine("兵备", f.Troops)
                    + "   " + GaugeLine("财赋", f.Coin));
                Line(ConsoleColor.Gray, "        " + GaugeLine("机心", f.Plot)
                    + "   " + GaugeLine("惊惧", f.Fear));
            }

            Console.WriteLine();
            Line(ConsoleColor.DarkCyan, " 〔消息账〕");
            var messages = court.History.GetAllMessages();
            int delivered = 0;
            foreach (var m in messages)
                if (court.History.IsMessageDelivered(m.EventId, m.ListenerId)) delivered++;

            Line(ConsoleColor.Gray, "   世界史节点  " + court.History.GetAllNodes().Count
                + "（append-only，不删不改）");
            Line(ConsoleColor.Gray, "   消息副本    " + messages.Count + " 条，已抵达 " + delivered + " 条");
            Line(ConsoleColor.Gray, "   谣言变形    " + court.Chronicle.RumourCount + " 次"
                + "（保真度 < 0.40 时，故事会走形）");
            Line(ConsoleColor.Gray, "   仍未抵达    " + (messages.Count - delivered) + " 条（在途投影里，"
                + "它们仍在路上）");

            Console.WriteLine();
            Line(ConsoleColor.DarkGray,
                "  ────────────────────────────────────────────────────────────────");
            Line(ConsoleColor.DarkGray, "  同一种子必得同一局：随机只走 SimRNG 分域流，无真实时钟。");
            Console.WriteLine();
        }

        private static string GaugeLine(string label, double value)
        {
            return Fmt.PadRight(label, 3) + " " + Fmt.Gauge(value, 10)
                + " " + Fmt.PadLeft(Math.Round(value).ToString("0"), 3);
        }

        private static void Line(ConsoleColor color, string text)
        {
            ConsoleColor before = Console.ForegroundColor;
            Console.ForegroundColor = color;
            Console.WriteLine(text);
            Console.ForegroundColor = before;
        }

        /// <summary>控制台默认代码页在中文 Windows 上是 GBK，画框线会花；先尽量切 UTF-8。</summary>
        private static void TryUtf8()
        {
            try
            {
                Console.OutputEncoding = new System.Text.UTF8Encoding(false);
            }
            catch (Exception)
            {
                // 重定向或不支持时忽略 —— 排版已按显示宽度算，不会崩。
            }
        }
    }
}
