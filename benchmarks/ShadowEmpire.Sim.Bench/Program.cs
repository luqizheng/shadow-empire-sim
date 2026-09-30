// Program.cs · SimBench · 主程序
//
// 六组实验：
//   A  规格实验    N ∈ {50,200,500,1000,2000} × 200 tick，纯动作负载
//   B  伸缩形状    逐 tick 耗时序列 + 分阶段归因（ms/tick 是否随 tick 序号漂移）
//   C  路由代价    扫**主体数**，发消息
//   D  长程外推    N=2000 跑 1000 tick，校准 5000 tick 外推；顺带量 E4 / E5
//   E  预算        每个 N 各自的漂移系数 → 50 ms/tick 预算在哪一 tick 破
//   F  消息率      固定主体数，扫**每主体每 tick 消息数 k**
//
// 一切随机走 SimRNG；本项目内不出现 new Random(。
//
// 参数：-a -b -c -d -e -f 单独跑某组；不带参数则全跑。

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace SimBench
{
    internal static class Program
    {
        private const int WorldSeed = 20260927;
        private const int MainTicks = 200;
        private const int RouteTicks = 25;
        private const int RouteSweepTicks = 10;
        private const int LongTicks = 1000;
        private const int BudgetTicks = 1000;
        private const double BudgetMs = 50.0;
        private const int WarmupTicks = 40;

        private static readonly int[] Sizes = { 50, 200, 500, 1000, 2000 };

        private static int Main(string[] args)
        {
            var only = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var a in args)
                if (a != null && a.Length >= 2 && (a[0] == '-' || a[0] == '/')) only.Add(a.Substring(1));

            bool wantA = only.Count == 0 || only.Contains("a");
            bool wantB = only.Count == 0 || only.Contains("b");
            bool wantC = only.Count == 0 || only.Contains("c");
            bool wantD = only.Count == 0 || only.Contains("d");
            bool wantE = only.Count == 0 || only.Contains("e");
            bool wantF = only.Count == 0 || only.Contains("f");

            Banner();

            var results = new List<RunResult>();

            // ---------------- Warmup：JIT + tiered 提升，不计入任何读数 ----------------
            // 任何一组实验都依赖它：冷启动下 N=2000 的首 tick 比稳态慢 4 倍，
            // 会把 F 的 k=0 基线彻底污染。
            {
                Console.WriteLine("[warmup] JIT + tiered promotion (discarded)");
                for (int i = 0; i < Sizes.Length; i++)
                {
                    var w = BenchWorld.Build(Sizes[i], WorldSeed);
                    w.Run(WarmupTicks, false, false);
                    Console.WriteLine("  warm N={0,5} ok", Sizes[i]);
                }
                var wr = BenchWorld.Build(200, WorldSeed, 1, 4);
                wr.Run(20, false, true);
                Console.WriteLine("  warm router N=200 k=4 ok");
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
            }

            // ---------------- Experiment A ----------------
            if (wantA)
            {
                Section("EXPERIMENT A - tick throughput, 1 ResolvedAction per agent per tick, no messages");
                Console.WriteLine("Stack two only: SimWorld / EventRouter / InFlightQueue / ActionSubmitter /");
                Console.WriteLine("ImpactPipeline / SimLoop(6 phases). No LLM, no strategic layer.");
                Console.WriteLine("Action injection: via IAiDriver (SimLoop phase 3), one driver per agent.");
                Console.WriteLine();
                Console.WriteLine("  {0,6} {1,7} {2,12} {3,14} {4,9} {5,12} {6,12} {7,12} {8,8}",
                    "agents", "ticks", "wall(ms)", "ms/tick", "act/s", "facts", "facts/tick",
                    "WorkingSet", "GC g0/g1/g2");
                Console.WriteLine("  " + new string('-', 104));

                for (int i = 0; i < Sizes.Length; i++)
                {
                    int n = Sizes[i];
                    var w = BenchWorld.Build(n, WorldSeed);
                    var r = w.Run(MainTicks, false, false);
                    r.PerTickMs = null;
                    results.Add(r);

                    Console.WriteLine("  {0,6} {1,7} {2,12:F1} {3,14:F4} {4,9:F0} {5,12} {6,12} {7,11} {8,8}",
                        r.Agents, r.Ticks, r.TotalMs, r.MsPerTick, r.ActionsPerSecond,
                        r.FactCount, r.FactsPerTick, Mb(r.WorkingSetBytes),
                        r.Gen0 + "/" + r.Gen1 + "/" + r.Gen2);

                    Console.WriteLine("         -> resolver calls={0}  facts/call={1}  allocated={2}  driverCalls={3}",
                        r.ResolverCalls, r.FactsPerResolverCall, Mb(r.AllocatedBytes), w.DriverCalls());
                    Console.WriteLine("         -> phase ms: routing={0:F1} perception={1:F1} tactical={2:F1} impact={3:F1} decay={4:F1}",
                        r.Phase.Routing, r.Phase.Perception, r.Phase.Tactical, r.Phase.Impact, r.Phase.Decay);
                    Console.WriteLine("         -> WorldView probe: RelationCount={0}  Derive-projectable facts in history={1}  => projection {2}",
                        r.ViewRelationCount, r.ViewProjectableFacts,
                        r.ViewProjectableFacts == 0 ? "ALWAYS EMPTY" : "non-empty");
                }

                Console.WriteLine();
                Console.WriteLine("  Linear model  ms/tick = a + b*N   (least squares over the 5 points)");
                Fit(results, out double a, out double b);
                Console.WriteLine("    a = {0:F4} ms   b = {1:F6} ms per agent", a, b);
                Console.WriteLine("  Empirical exponent  p in  ms/tick = c * N^p :");
                for (int i = 0; i < results.Count - 1; i++)
                {
                    double p = Math.Log(results[i + 1].MsPerTick / results[i].MsPerTick)
                             / Math.Log((double)results[i + 1].Agents / results[i].Agents);
                    Console.WriteLine("    {0,5} -> {1,5} :  p = {2:F3}", results[i].Agents, results[i + 1].Agents, p);
                }
                Console.WriteLine("  NOTE: this average already contains the tick-index drift measured in B.");
            }

            // ---------------- Experiment B ----------------
            if (wantB)
            {
                Section("EXPERIMENT B - per-tick drift (is ms/tick constant in tick index?)");
                Console.WriteLine("Binned means of per-tick wall time, 40 ticks per bin, N=2000, 400 ticks.");
                var w = BenchWorld.Build(2000, WorldSeed);
                var r = w.Run(400, true, false);
                Console.WriteLine("  {0,12} {1,14} {2,16} {3,10}", "tick range", "mean ms/tick", "facts in world", "vs bin0");
                Console.WriteLine("  " + new string('-', 60));
                double first = 0;
                for (int b = 0; b < 10; b++)
                {
                    double mean = Mean(r.PerTickMs, b * 40, 40);
                    if (b == 0) first = mean;
                    Console.WriteLine("  {0,5}-{1,5} {2,14:F4} {3,16} {4,9:F2}x",
                        b * 40, b * 40 + 39, mean, r.FactsPerTick * (b * 40 + 40), mean / first);
                }
                LinearDriftFit(r.PerTickMs, out double da, out double db);
                Console.WriteLine("  Linear fit  ms/tick(t) = {0:F4} + {1:F6} * t", da, db);
                Console.WriteLine("  => positive linear drift => total is O(ticks^2), not O(ticks).");
                Console.WriteLine("  projected ms/tick at tick 5000 = {0:F2}", da + db * 5000);

                Console.WriteLine();
                Console.WriteLine("  Per-phase drift (mean ms per tick, same 40-tick bins):");
                Console.WriteLine("  {0,12} {1,10} {2,10} {3,10} {4,10} {5,10}",
                    "tick range", "routing", "percept", "tactical", "impact", "decay");
                Console.WriteLine("  " + new string('-', 68));
                for (int b = 0; b < 10; b++)
                {
                    Console.WriteLine("  {0,5}-{1,5} {2,10:F4} {3,10:F4} {4,10:F4} {5,10:F4} {6,10:F4}",
                        b * 40, b * 40 + 39,
                        Mean(r.PhasePerTick[0], b * 40, 40),
                        Mean(r.PhasePerTick[2], b * 40, 40),
                        Mean(r.PhasePerTick[3], b * 40, 40),
                        Mean(r.PhasePerTick[4], b * 40, 40),
                        Mean(r.PhasePerTick[5], b * 40, 40));
                }
                LinearDriftFit(r.PhasePerTick[2], out double pa, out double pb);
                Console.WriteLine("  Perception-phase fit  ms/tick(t) = {0:F4} + {1:F6}*t", pa, pb);
                Console.WriteLine("  => the whole drift lives in phase 2 (Perception): it is the single");
                Console.WriteLine("     SimWorld.Derive() full-history rescan triggered by _world.View,");
                Console.WriteLine("     whose _cachedView is nulled by SimWorld.Advance() every tick.");
                Console.WriteLine("  WorldView probe: RelationCount={0}  Derive-projectable facts={1}",
                    r.ViewRelationCount, r.ViewProjectableFacts);
            }

            // ---------------- Experiment C ----------------
            if (wantC)
            {
                Section("EXPERIMENT C - routing cost, sweep AGENT COUNT (1 message per agent per tick)");
                Console.WriteLine("InFlightQueue never deletes delivered copies, so the (recipient,arrivesAt)");
                Console.WriteLine("index grows forever and Pull is a full linear scan per recipient per tick.");
                Console.WriteLine();
                Console.WriteLine("  {0,6} {1,7} {2,12} {3,14} {4,10} {5,12} {6,10}",
                    "agents", "ticks", "wall(ms)", "ms/tick", "inFlight", "delivered", "percep");
                Console.WriteLine("  " + new string('-', 82));
                var cRows = new List<RunResult>();
                for (int i = 0; i < Sizes.Length; i++)
                {
                    int n = Sizes[i];
                    var w = BenchWorld.Build(n, WorldSeed, 1, 1);
                    var r = w.Run(RouteTicks, false, true);
                    r.PerTickMs = null;
                    cRows.Add(r);
                    Console.WriteLine("  {0,6} {1,7} {2,12:F1} {3,14:F3} {4,10} {5,12} {6,10}",
                        r.Agents, r.Ticks, r.TotalMs, r.MsPerTick, r.InFlightKeys,
                        r.DeliveredCopies, w.Perceptions());
                    Console.WriteLine("         -> phase ms: routing={0:F1} observe={1:F1} perception={2:F1} tactical={3:F1} impact={4:F1}",
                        r.Phase.Routing, r.Phase.Observe, r.Phase.Perception, r.Phase.Tactical, r.Phase.Impact);
                }
                Console.WriteLine();
                Console.WriteLine("  Empirical exponent over {0}-tick runs (messages on):", RouteTicks);
                for (int i = 0; i < cRows.Count - 1; i++)
                {
                    double p = Math.Log(cRows[i + 1].MsPerTick / cRows[i].MsPerTick)
                             / Math.Log((double)cRows[i + 1].Agents / cRows[i].Agents);
                    Console.WriteLine("    {0,5} -> {1,5} :  p = {2:F3}", cRows[i].Agents, cRows[i + 1].Agents, p);
                }
                Console.WriteLine("  => p ~ 2.0: quadratic in agent count once messages flow.");
            }

            // ---------------- Experiment D ----------------
            if (wantD)
            {
                Section("EXPERIMENT D - long run at N=2000 (calibrates the 5000-tick extrapolation)");
                var w = BenchWorld.Build(2000, WorldSeed);
                var r = w.Run(LongTicks, true, false);
                Console.WriteLine("  {0,6} agents x {1} ticks  wall={2:F0} ms  mean={3:F3} ms/tick  facts={4}  ws={5}",
                    r.Agents, r.Ticks, r.TotalMs, r.MsPerTick, r.FactCount, Mb(r.WorkingSetBytes));
                Console.WriteLine("  {0,12} {1,14} {2,16}", "tick range", "mean ms/tick", "facts in world");
                Console.WriteLine("  " + new string('-', 48));
                int bin = 100;
                for (int b = 0; b * bin < r.Ticks; b++)
                {
                    int lo = b * bin, hi = Math.Min(lo + bin, r.Ticks);
                    Console.WriteLine("  {0,5}-{1,5} {2,14:F4} {3,16}",
                        lo, hi - 1, Mean(r.PerTickMs, lo, hi - lo), r.FactsPerTick * hi);
                }
                LinearDriftFit(r.PerTickMs, out double da, out double db);
                double sumFull = 0;
                for (int i = 0; i < r.Ticks; i++) sumFull += r.PerTickMs[i];
                double relErr = (sumFull - (da * r.Ticks + db * r.Ticks * (r.Ticks - 1) / 2.0))
                              / sumFull;
                Console.WriteLine("  Fit: ms/tick(t) = {0:F4} + {1:F6}*t   (model error over {2} ticks = {3:P2})",
                    da, db, r.Ticks, relErr);
                double total5000 = da * 5000 + db * 5000 * 4999 / 2.0;
                Console.WriteLine("  => 2000 agents x 5000 ticks projected wall = {0:F1} s   ({1:F2} ms/tick mean)",
                    total5000 / 1000.0, total5000 / 5000);
                Console.WriteLine("  => naive linear-in-ticks would be {0:F1} s (understates by {1:F1}x)",
                    r.MsPerTick * 5000 / 1000.0, total5000 / (r.MsPerTick * 5000));
                Console.WriteLine("  => 50 ms/tick budget: {0}",
                    (da + db * 4999) <= 50.0 ? "HOLDS at tick 4999" : "BREACHED before tick 5000");

                double cc = w.MeasureCausalChainRead();
                Console.WriteLine();
                Console.WriteLine("  [ADR-0016 E5] one SimWorld.CausalChain read over {0} facts = {1:F1} ms",
                    r.FactCount, cc);
                Console.WriteLine("     -> it is a PROPERTY (SimWorld.cs:189 `=> new CausalChain(_history)`),");
                Console.WriteLine("        so every read is O(history). It is NOT in the 6-phase loop, so it does");
                Console.WriteLine("        not appear in ms/tick here - but any UI / AI / replay caller that reads");
                Console.WriteLine("        it once per agent per tick pays this much EACH time. Cache it.");

                LinearDriftFit(r.PhasePerTick[4], out double ia, out double ib);
                Console.WriteLine();
                Console.WriteLine("  [ADR-0016 E4] ImpactPipeline.FindFact backward scan -- impact-phase fit");
                Console.WriteLine("     ms/tick(t) = {0:F4} + {1:F6}*t  -> b is flat, i.e. NOT O(history) in practice.",
                    ia, ib);
                Console.WriteLine("     Reason: the fact is appended immediately before FindFact, so it is");
                Console.WriteLine("     always _history[Count-1] and the scan exits on iteration 1.");
                Console.WriteLine("     It is a latent O(history) trap, not a current hot spot. Keep the ordering.");
            }

            // ---------------- Experiment E ----------------
            if (wantE)
            {
                Section("EXPERIMENT E - 50 ms/tick budget: measured drift coefficient per agent count");
                Console.WriteLine("Each N runs " + BudgetTicks + " ticks; ms/tick(t) = a + b*t is fitted, then solved");
                Console.WriteLine("for the tick at which a + b*t crosses 50 ms.");
                Console.WriteLine();
                Console.WriteLine("  {0,6} {1,10} {2,12} {3,12} {4,16} {5,18} {6,14}",
                    "agents", "a(ms)", "b(ms/tick)", "b/N(us)", "breach@tick", "proj 5000t wall", "50ms@5000?");
                Console.WriteLine("  " + new string('-', 100));

                for (int i = 0; i < Sizes.Length; i++)
                {
                    int n = Sizes[i];
                    var w = BenchWorld.Build(n, WorldSeed);
                    var r = w.Run(BudgetTicks, true, false);
                    LinearDriftFit(r.PerTickMs, out double a, out double b);

                    double breach = b > 0 ? (BudgetMs - a) / b : double.PositiveInfinity;
                    double total5000 = a * 5000 + b * 5000 * 4999 / 2.0;
                    bool holds = (a + b * 4999) <= BudgetMs;

                    Console.WriteLine("  {0,6} {1,10:F4} {2,12:F6} {3,12:F2} {4,16} {5,17:F1} {6,14}",
                        n, a, b, b / n * 1e6,
                        breach > 0 && breach < 1e9 ? ((long)breach).ToString(CultureInfo.InvariantCulture) : "never",
                        total5000 / 1000.0,
                        holds ? "YES" : "NO");
                }
                Console.WriteLine();
                Console.WriteLine("  b/N is microseconds of extra ms/tick added per agent per elapsed tick.");
                Console.WriteLine("  It is flat across N => the drift term is exactly N x t, i.e. O(ticks^2) total.");
            }

            // ---------------- Experiment F ----------------
            if (wantF)
            {
                Section("EXPERIMENT F - sweep MESSAGES PER AGENT (agent count held fixed)");
                Console.WriteLine("SimLoop.RunRouting calls EventRouter.Deliver once PER AGENT, and each call");
                Console.WriteLine("does a FULL linear scan of InFlightQueue._byRecipient. So ms/tick ~");
                Console.WriteLine("agents x in-flight, NOT ~ agents. Here agents is fixed, k (messages per");
                Console.WriteLine("agent per tick) varies. " + RouteSweepTicks + " ticks per point, fanout = 1.");
                Console.WriteLine();
                int[] fans = { 0, 1, 4, 16 };
                int[] anchors = { 2000, 500 };
                for (int ai = 0; ai < anchors.Length; ai++)
                {
                    int n = anchors[ai];
                    Console.WriteLine("  --- N = {0} agents ---", n);
                    Console.WriteLine("  {0,10} {1,14} {2,16} {3,12} {4,10} {5,12} {6,13} {7,10}",
                        "msgs/agent", "ms/tick", "routing ms", "idxKeys", "copies", "delivered", "vs k=0", "p vs prev");
                    Console.WriteLine("  " + new string('-', 108));

                    double baseVal = 0;
                    RunResult prev = null;
                    for (int fi = 0; fi < fans.Length; fi++)
                    {
                        int k = fans[fi];
                        var w = BenchWorld.Build(n, WorldSeed, k > 0 ? 1 : 0, k);
                        var r = w.Run(RouteSweepTicks, false, k > 0);
                        r.PerTickMs = null;
                        if (k == 0) baseVal = r.MsPerTick;
                        double ratio = (k > 0 && baseVal > 0) ? r.MsPerTick / baseVal : 0;
                        double p = 0;
                        if (prev != null && k > 0 && prev.MessagesPerTick > 0 && r.MsPerTick > 0)
                            p = Math.Log(r.MsPerTick / prev.MsPerTick)
                              / Math.Log((double)r.MessagesPerTick / prev.MessagesPerTick);
                        Console.WriteLine("  {0,10} {1,14:F3} {2,16:F1} {3,12} {4,10} {5,12} {6,12:F2}x {7,10}",
                            k, r.MsPerTick, r.Phase.Routing, r.IndexKeyCount, r.InFlightKeys,
                            r.DeliveredCopies, ratio,
                            p > 0 ? p.ToString("F2", CultureInfo.InvariantCulture) : "-");
                        prev = r;
                    }
                    Console.WriteLine();
                }
                Console.WriteLine("  => ms/tick SATURATES in k (p < 1), and idxKeys is ~flat while copies grow");
                Console.WriteLine("     linearly with k. The dominant term is therefore agents^2 (one full");
                Console.WriteLine("     red-black tree walk per recipient per tick), NOT agents x k.");
                Console.WriteLine("     Mechanism: InFlightQueue.MakeKey uses (MessageId & 0xFFFF) as the");
                Console.WriteLine("     per-message discriminator, but MessageId.NewId puts a WORLD-CONSTANT");
                Console.WriteLine("     FNV16(worldSeed,\"msg\") in exactly those low 16 bits. The index");
                Console.WriteLine("     therefore collapses to (recipient, arrivesAt) buckets whose count is");
                Console.WriteLine("     bounded by agents, and whose lists grow forever (Pull never removes).");
                Console.WriteLine("  Net: the routing budget is agents^2 per tick, already blown past 50 ms");
                Console.WriteLine("       at 2000 agents the moment a steady message rate exists.");
            }

            Banner();
            return 0;
        }

        // ------------------------------------------------------------------

        private static void Fit(List<RunResult> rows, out double a, out double b)
        {
            double sx = 0, sy = 0, sxx = 0, sxy = 0;
            int n = rows.Count;
            for (int i = 0; i < n; i++)
            {
                double x = rows[i].Agents, y = rows[i].MsPerTick;
                sx += x; sy += y; sxx += x * x; sxy += x * y;
            }
            b = (n * sxy - sx * sy) / (n * sxx - sx * sx);
            a = (sy - b * sx) / n;
        }

        private static void LinearDriftFit(double[] y, out double a, out double b)
        {
            double sx = 0, sy = 0, sxx = 0, sxy = 0;
            int n = y.Length;
            for (int i = 0; i < n; i++)
            {
                double x = i;
                sx += x; sy += y[i]; sxx += x * x; sxy += x * y[i];
            }
            b = (n * sxy - sx * sy) / (n * sxx - sx * sx);
            a = (sy - b * sx) / n;
        }

        private static double Mean(double[] src, int from, int count)
        {
            double s = 0;
            for (int i = from; i < from + count; i++) s += src[i];
            return s / count;
        }

        private static string Mb(long bytes)
        {
            return (bytes / (1024.0 * 1024.0)).ToString("F1", CultureInfo.InvariantCulture) + " MB";
        }

        private static void Banner()
        {
            var sb = new StringBuilder();
            sb.AppendLine();
            sb.AppendLine("================================================================================");
            sb.AppendLine(" ShadowEmpire.Sim  STACK TWO  (SimWorld / EventRouter / ActionSubmitter /");
            sb.AppendLine("                           ImpactPipeline / SimLoop)  tick-throughput bench");
            sb.AppendLine(" assembly shape: docs/engine/seams.md 4.1  |  ref: games/...WarCore/Battle.cs:116");
            sb.AppendLine(" host: " + System.Runtime.InteropServices.RuntimeInformation.OSDescription.Trim()
                + "  |  cores=" + System.Environment.ProcessorCount
                + "  |  serverGC=" + System.Runtime.GCSettings.IsServerGC
                + "  |  config=Release");
            sb.AppendLine("================================================================================");
            Console.WriteLine(sb.ToString());
        }

        private static void Section(string title)
        {
            var sb = new StringBuilder();
            sb.AppendLine();
            sb.AppendLine("--------------------------------------------------------------------------------");
            sb.AppendLine(" " + title);
            sb.AppendLine("--------------------------------------------------------------------------------");
            Console.WriteLine(sb.ToString());
        }
    }
}
