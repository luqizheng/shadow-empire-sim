// Program.cs · ShadowEmpire.Sim.Demos · 入口 + 六段输出 + 断言汇总
//
// 本 demo 证明一件事：**引擎的接缝可以在不改引擎一行代码的前提下，
// 装出一个能跑、能复现、能通过断言的世界。**
//
// 跑法：
//   dotnet build ShadowEmpire.Sim.sln
//   dotnet build demos\ShadowEmpire.Sim.Demos.csproj
//   dotnet run --project demos\ShadowEmpire.Sim.Demos.csproj
//
// 退出码 0 = 全部断言通过；1 = 有断言失败。

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using ShadowEmpire.Sim;

namespace ShadowEmpire.Sim.Demos
{
    public static class Program
    {
        public static int Main(string[] args)
        {
            try { Console.OutputEncoding = new UTF8Encoding(false); }
            catch (IOException) { /* 无控制台时忽略 */ }
            catch (PlatformNotSupportedException) { }

            return MainAsync(args).GetAwaiter().GetResult();
        }

        private static async Task<int> MainAsync(string[] args)
        {
            int seed = DemoScenario.WorldSeed;
            if (args != null && args.Length >= 2 &&
                string.Equals(args[0], "--seed", StringComparison.Ordinal) &&
                int.TryParse(args[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out seed))
            {
                // 换种子只换随机流与 id 派生；剧本与断言不变。
            }

            // 断言 C：同 seed 跑两遍，文本必须逐字节相同。
            // 两次运行都在内存里完成，第二次**不打印**，只比对。
            var first = await DemoRig.ExecuteAsync(seed).ConfigureAwait(false);
            var second = await DemoRig.ExecuteAsync(seed).ConfigureAwait(false);

            Console.Out.Write(first.Text);

            bool textSame = string.Equals(first.Text, second.Text, StringComparison.Ordinal);
            bool sigSame = first.Signature == second.Signature;

            var outp = Console.Out;
            outp.WriteLine();
            outp.WriteLine("=== 附 · 断言汇总 ===");
            outp.WriteLine();

            int passed = 0;
            var groups = new List<string> { "装配", "A", "B", "结算" };
            foreach (var g in groups)
            {
                bool any = false;
                foreach (var c in first.Checks)
                {
                    if (!string.Equals(c.Group, g, StringComparison.Ordinal)) continue;
                    if (!any) { outp.WriteLine("  [{0}]", g); any = true; }
                    if (c.Ok) passed++;
                    outp.WriteLine("    {0}  {1,-52} {2}", c.Ok ? "PASS" : "FAIL", c.Name, c.Detail);
                }
            }

            outp.WriteLine();
            outp.WriteLine("=== 附 · 断言 C · 复现性自检（同 seed={0} 跑两遍） ===", seed);
            outp.WriteLine("  两次运行的输出文本逐字节相同 : {0}", textSame ? "PASS ✓" : "FAIL ✗");
            outp.WriteLine("  两次运行的世界史签名相同     : {0}   (0x{1:X16} / 0x{2:X16})",
                sigSame ? "PASS ✓" : "FAIL ✗", first.Signature, second.Signature);
            outp.WriteLine("  事实条数                     : {0} / {1}",
                first.FactCount, second.FactCount);
            outp.WriteLine("  结束 tick                    : {0} / {1}",
                first.FinalTick, second.FinalTick);
            outp.WriteLine("  事实序列（前 10 条 FactId）  : {0}",
                DemoRig.FactSequence(first.History, 10));
            outp.WriteLine("  （FactId 由 (worldSeed, tick, seq) 确定性派生 —— 同 seed 必得同序列）");

            int total = first.Checks.Count;
            outp.WriteLine();
            outp.WriteLine("=== 结论 ===");
            outp.WriteLine("  装配（接缝 / 缓存自检）  : {0}", GroupVerdict(first.Checks, "装配"));
            outp.WriteLine("  断言 A（延迟投递）       : {0}", GroupVerdict(first.Checks, "A"));
            outp.WriteLine("  断言 B（朝会四条）       : {0}", GroupVerdict(first.Checks, "B"));
            outp.WriteLine("  结算（6 条 / 成功 5）    : {0}", GroupVerdict(first.Checks, "结算"));
            outp.WriteLine("  断言 C（复现性）         : {0}", (textSame && sigSame) ? "PASS" : "FAIL");
            outp.WriteLine("  合计 {0}/{1} 通过         : {2}", passed, total,
                (passed == total && textSame && sigSame) ? "PASS" : "FAIL");

            bool all = passed == total && textSame && sigSame;
            return all ? 0 : 1;
        }

        private static string GroupVerdict(List<DemoCheck> checks, string group)
        {
            int ok = 0, n = 0;
            foreach (var c in checks)
            {
                if (!string.Equals(c.Group, group, StringComparison.Ordinal)) continue;
                n++;
                if (c.Ok) ok++;
            }
            if (n == 0) return "FAIL (无该组断言)";
            return ok + "/" + n + (ok == n ? " PASS ✓" : " FAIL ✗");
        }
    }
}
