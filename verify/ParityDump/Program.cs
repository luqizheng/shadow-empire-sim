using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using ShadowEmpire.Sim;

namespace ShadowEmpire.Tools.ParityDump
{
    /// <summary>
    /// 生成 C# ↔ Rust 逐位对拍黄金向量(真值源 = 引擎自身,本工具不复算任何算法)。
    /// 自检:同一份向量在进程内生成两遍逐字节比对 —— 采样过程自身必须确定。
    /// </summary>
    internal static class Program
    {
        private const int RawDrawsPerStream = 256;
        private const int WeightedPicksPerStream = 64;

        private static readonly MethodInfo NextRawMethod = typeof(SimRNG).GetMethod(
            "NextRaw", BindingFlags.NonPublic | BindingFlags.Instance);

        private static readonly MethodInfo MakeKeyMethod = typeof(SimRngWarmer).GetMethod(
            "MakeKey", BindingFlags.NonPublic | BindingFlags.Static);

        private static int Main()
        {
            string first = BuildVectors();
            if (first != BuildVectors())
            {
                Console.Error.WriteLine("ParityDump: 两次采样结果不一致 —— 采样过程引入了不确定性,拒绝落盘。");
                return 1;
            }

            string outPath = Path.Combine(
                FindRepoRoot(), "rust", "sim", "tests", "golden", "rng_vectors.txt");
            Directory.CreateDirectory(Path.GetDirectoryName(outPath));
            File.WriteAllText(outPath, first, new UTF8Encoding(false));

            Console.WriteLine($"written: {outPath}");
            return 0;
        }

        private static string BuildVectors()
        {
            AssertReflectionTargetsFound();

            var sb = new StringBuilder();
            AppendHeader(sb);

            // ---- q/r 段:NextRaw / NextFloat(-1,1) / NextInt(0,1000) / NextInt(MIN,MAX) ----
            // 用例覆盖:0 / 负 / int.MaxValue / int.MinValue / 空流名 / null 流名 /
            // 中文流名 / 引擎真实流名样式(tiebreak.* / agent.*)/ 长流名。
            var streamCases = new List<KeyValuePair<int, string>>
            {
                KeyValuePair.Create(42, "tiebreak.7"),
                KeyValuePair.Create(0, "zero-seed"),
                KeyValuePair.Create(-1, "negative-seed"),
                KeyValuePair.Create(int.MaxValue, "max-seed"),
                KeyValuePair.Create(int.MinValue, "min-seed"),
                KeyValuePair.Create(42, ""),
                KeyValuePair.Create(42, (string)null),
                KeyValuePair.Create(123456789, "agent.17.decision-tactical"),
                KeyValuePair.Create(42, "域.中文.流名"),
                KeyValuePair.Create(-99, new string('x', 4096)),
            };

            foreach (var c in streamCases)
            {
                var rng = new SimRNG(c.Key, c.Value);
                sb.AppendLine($"q {c.Key} {EncodeName(c.Value)} {RawDrawsPerStream}");
                for (int step = 0; step < RawDrawsPerStream; step++)
                {
                    uint raw = (uint)NextRawMethod.Invoke(rng, null);
                    float f = rng.NextFloat(-1.0f, 1.0f);
                    int i = rng.NextInt(0, 1000);
                    int j = rng.NextInt(int.MinValue, int.MaxValue);
                    sb.AppendLine(FormattableString.Invariant(
                        $"r {raw:x8} {BitConverter.SingleToInt32Bits(f):x8} {i} {j}"));
                }
            }

            // ---- p 段:weighted_random([a:1, b:3, c:0.5]) 逐次选取 ----
            // C# 版按 Dictionary 枚举序累加;无删除时 .NET 8 实际按插入序枚举
            // (实现细节,见 rust/PORTING.md 差异表 #1)。
            var weightedCases = new List<KeyValuePair<int, string>>
            {
                KeyValuePair.Create(42, "tiebreak.7"),
                KeyValuePair.Create(0, "zero-seed"),
                KeyValuePair.Create(-7, "w.中文"),
                KeyValuePair.Create(int.MaxValue, "max-seed"),
            };
            var weights = new Dictionary<char, float>
            {
                ['a'] = 1.0f,
                ['b'] = 3.0f,
                ['c'] = 0.5f,
            };
            foreach (var c in weightedCases)
            {
                var rng = new SimRNG(c.Key, c.Value);
                var picks = new StringBuilder(WeightedPicksPerStream);
                for (int k = 0; k < WeightedPicksPerStream; k++)
                    picks.Append(rng.WeightedRandom(weights));
                sb.AppendLine($"p {c.Key} {EncodeName(c.Value)} {picks}");
            }

            // ---- w 段:warmer 去重键(含负 agentId / 空名 / null 名) ----
            var warmCases = new List<KeyValuePair<int, string>>
            {
                KeyValuePair.Create(1, "decision-tactical"),
                KeyValuePair.Create(-5, "域"),
                KeyValuePair.Create(0, ""),
                KeyValuePair.Create(int.MaxValue, "x"),
                KeyValuePair.Create(42, (string)null),
            };
            foreach (var c in warmCases)
            {
                ulong key = (ulong)MakeKeyMethod.Invoke(null, new object[] { c.Key, c.Value });
                sb.AppendLine($"w {c.Key} {EncodeName(c.Value)} {key:x16}");
            }

            return sb.ToString();
        }

        private static void AppendHeader(StringBuilder sb)
        {
            sb.AppendLine("# shadow-empire-sim golden vectors · 由 verify/ParityDump 生成 · 请勿手改");
            sb.AppendLine("# 重新生成: dotnet run --project verify/ParityDump  (须在仓库根目录)");
            sb.AppendLine("# 行格式:");
            sb.AppendLine("#   q <worldSeed> <streamName> <count>  开始一段序列;流名: '-'=null '+'=空串 其余=十六进制 UTF-8");
            sb.AppendLine("#   r <NextRaw hex8> <NextFloat(-1,1) 的 f32 位型 hex8> <NextInt(0,1000)> <NextInt(MIN,MAX)>");
            sb.AppendLine("#   p <worldSeed> <streamName> <字母串>  weighted_random([a:1,b:3,c:0.5]) 逐次选取结果");
            sb.AppendLine("#   w <agentId> <streamName> <warmer 去重键 hex16>");
            sb.AppendLine();
        }

        private static string EncodeName(string name)
        {
            if (name == null) return "-";
            if (name.Length == 0) return "+";
            byte[] bytes = Encoding.UTF8.GetBytes(name);
            var sb = new StringBuilder(bytes.Length * 2);
            foreach (byte b in bytes)
                sb.Append(b.ToString("x2", CultureInfo.InvariantCulture));
            return sb.ToString();
        }

        private static void AssertReflectionTargetsFound()
        {
            if (NextRawMethod == null || MakeKeyMethod == null)
                throw new InvalidOperationException(
                    "SimRNG.NextRaw / SimRngWarmer.MakeKey 反射定位失败 —— 引擎源码已改名,请同步本工具。");
        }

        private static string FindRepoRoot()
        {
            // 探测 .git 而不是 .sln —— 引擎搬进 verify/ 后 sln 不再是根的标志物,
            // 按旧逻辑会把 verify/ 误当仓库根,golden 会写进 verify/rust/...。
            // (.git 在 worktree 里是文件,所以 Directory.Exists || File.Exists 双查。)
            DirectoryInfo dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, ".git"))
                               && !File.Exists(Path.Combine(dir.FullName, ".git")))
                dir = dir.Parent;
            if (dir == null)
                throw new InvalidOperationException(
                    "找不到仓库根(向上找不到 .git)。请在仓库内运行。");
            return dir.FullName;
        }
    }
}
