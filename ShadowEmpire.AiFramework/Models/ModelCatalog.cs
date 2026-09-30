// ModelCatalog.cs · ShadowEmpire.AiFramework
//
// 职责：列出本机可用的模型 + 给出"这个游戏该用哪个"的建议。
//
// 立场说明 ——
//   本库**不内置**任何"推荐模型名单"的硬编码答案。原因有两个：
//     1. 模型迭代极快，写死的名单几个月就过时；
//     2. 更重要的是，**"哪个模型更适合"取决于你的游戏**，不是库能替你定的。
//   因此这里只做两件无争议的事：
//     * EnumerateLocal() —— 事实：列出本机确实装了哪些模型；
//     * DescribeFor() —— 规则：按参数量给一段基于已知特性的工程判断，并把
//       结论标为"建议"而非"承诺"。
//
//   参数规模是唯一能从本地 metadata 里客观读到的指标（general.parameter_count），
//   架构是第二个。上下文长度是第三个。这三个足以支撑一个诚实的建议区间。

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Json;

namespace ShadowEmpire.AiFramework.Models
{
    /// <summary>
    /// 本机模型的客观描述。
    /// </summary>
    public sealed class LocalModelInfo
    {
        public string ModelName { get; internal set; }
        public string Source { get; internal set; }
        public long SizeBytes { get; internal set; }

        /// <summary>从 Ollama metadata 读到的参数量；读不到为 0。</summary>
        public long ParameterCount { get; internal set; }

        /// <summary>架构标识，如 "qwen35" / "llama" / "gemma3"。读不到为 ""。</summary>
        public string Architecture { get; internal set; }

        /// <summary>训练/原生上下文长度；读不到为 0。</summary>
        public int ContextLength { get; internal set; }

        /// <summary>参数量缩写，如 "2.3B"。</summary>
        public string SizeLabel => ParameterCount > 0
            ? (ParameterCount / 1e9).ToString("0.0", CultureInfo.InvariantCulture) + "B"
            : (SizeBytes / (1024.0 * 1024 * 1024)).ToString("0.0", CultureInfo.InvariantCulture) + "GiB";

        public override string ToString()
        {
            return string.Format(CultureInfo.InvariantCulture,
                "{0}  [{1}, {2}, ctx={3}]", ModelName, Architecture, SizeLabel, ContextLength);
        }
    }

    /// <summary>
    /// 本机模型枚举。
    /// </summary>
    public static class ModelCatalog
    {
        /// <summary>
        /// 枚举本机所有可用模型：Ollama 仓库里的 + 搜索目录里的 .gguf。
        /// </summary>
        /// <param name="searchDirectories">额外的 .gguf 目录。</param>
        /// <param name="ollamaRoot">Ollama 仓库根；null = 默认。</param>
        public static IReadOnlyList<LocalModelInfo> EnumerateLocal(
            string[] searchDirectories = null, string ollamaRoot = null)
        {
            var result = new List<LocalModelInfo>();
            var root = string.IsNullOrEmpty(ollamaRoot) ? OllamaStore.DefaultRoot : ollamaRoot;

            // ---- Ollama 仓库 ----
            foreach (var name in OllamaStore.ListModelNames(root))
            {
                var resolved = OllamaStore.TryResolve(name, root);
                if (resolved == null) continue;

                var info = new LocalModelInfo
                {
                    ModelName = resolved.ModelName,
                    Source = "ollama",
                    SizeBytes = resolved.SizeBytes
                };
                ReadOllamaMetadata(root, resolved, info);
                result.Add(info);
            }

            // ---- 搜索目录里的 .gguf ----
            var dirs = searchDirectories ?? new string[0];
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var r in result) seen.Add(r.ModelName);

            foreach (var dir in dirs)
            {
                if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) continue;

                var files = new List<string>(Directory.GetFiles(dir, "*.gguf", SearchOption.AllDirectories));
                files.Sort(StringComparer.Ordinal);   // 显式稳定序

                foreach (var f in files)
                {
                    var full = Path.GetFullPath(f);
                    if (!seen.Add(full)) continue;
                    result.Add(new LocalModelInfo
                    {
                        ModelName = Path.GetFileNameWithoutExtension(f),
                        Source = "directory",
                        SizeBytes = new FileInfo(f).Length
                    });
                }
            }

            // 稳定序：按参数量降序 → 名字序数（不依赖文件系统枚举顺序）
            result.Sort((a, b) =>
            {
                int c = b.ParameterCount.CompareTo(a.ParameterCount);
                if (c != 0) return c;
                return string.CompareOrdinal(a.ModelName, b.ModelName);
            });

            return result;
        }

        /// <summary>读 Ollama 的 metadata/*.json，补齐参数量/架构/上下文。</summary>
        private static void ReadOllamaMetadata(string root, ResolvedModel resolved, LocalModelInfo info)
        {
            var blobName = Path.GetFileName(resolved.GgufPath);      // sha256-<hex>
            var metaPath = Path.Combine(root, "metadata", blobName + ".json");
            if (!File.Exists(metaPath)) return;

            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(metaPath));
                if (!doc.RootElement.TryGetProperty("kv", out var kv)) return;

                if (kv.TryGetProperty("general.parameter_count", out var pc) && pc.TryGetInt64(out var p))
                    info.ParameterCount = p;
                if (kv.TryGetProperty("general.architecture", out var arch))
                    info.Architecture = arch.GetString() ?? "";
                if (kv.TryGetProperty("general.context_length", out var cl) && cl.TryGetInt32(out var c))
                    info.ContextLength = c;

                // 部分架构把上下文存在 "<arch>.context_length"
                if (info.ContextLength == 0 && !string.IsNullOrEmpty(info.Architecture))
                {
                    var alt = info.Architecture + ".context_length";
                    if (kv.TryGetProperty(alt, out var cl2) && cl2.TryGetInt32(out var c2))
                        info.ContextLength = c2;
                }
            }
            catch (JsonException)
            {
                // 元数据损坏不影响主流程：参数量读不到就退化成按文件大小估
            }
            catch (IOException)
            {
            }
        }

        /// <summary>
        /// 给一段"该用多大模型"的工程判断。
        ///
        /// <para>
        /// 判据只来自本文件顶部列出的三条**客观**指标 + 引擎的调用频率约束
        /// （见 docs/engine/03-decision-system.md §4.1：战略层每 tick 至多
        /// <c>MaxLlmCapableAgents</c> 次，默认 50）。
        /// </para>
        /// </summary>
        public static string DescribeFor(LocalModelInfo info, int concurrentLlmAgents, int gpuVramGb)
        {
            if (info == null) throw new ArgumentNullException(nameof(info));

            var sb = new System.Text.StringBuilder();
            sb.AppendLine("模型: " + info.ModelName);
            sb.AppendLine("  架构      : " + (string.IsNullOrEmpty(info.Architecture) ? "未知" : info.Architecture));
            sb.AppendLine("  参数量    : " + info.SizeLabel);
            sb.AppendLine("  上下文    : " + (info.ContextLength > 0 ? info.ContextLength.ToString(CultureInfo.InvariantCulture) : "未知"));
            sb.AppendLine("  磁盘占用  : " + (info.SizeBytes / (1024.0 * 1024 * 1024)).ToString("0.00", CultureInfo.InvariantCulture) + " GiB");
            sb.AppendLine();

            // ---- 显存 ----
            var needGb = info.SizeBytes / (1024.0 * 1024 * 1024);
            if (needGb > gpuVramGb * 0.7)
            {
                sb.AppendLine("⚠ 显存偏紧：模型约 " + needGb.ToString("0.0", CultureInfo.InvariantCulture) +
                              " GiB，按当前 " + gpuVramGb + " GiB 显存建议把 GpuLayers 调低，或换更小的模型。");
                sb.AppendLine();
            }

            // ---- 吞吐 ----
            sb.AppendLine("吞吐参考（战略层串行推理，20 个 LLM 主体一次全决策的估算）：");
            var perCall = EstimateSeconds(info, gpuVramGb);
            sb.AppendLine("  单次推理  : 约 " + perCall.ToString("0.0", CultureInfo.InvariantCulture) + " s（数量级估计，非实测）");
            sb.AppendLine("  " + concurrentLlmAgents + " 主体全量: 约 " +
                (perCall * concurrentLlmAgents).ToString("0", CultureInfo.InvariantCulture) + " s");
            if (perCall * concurrentLlmAgents > 30)
            {
                sb.AppendLine("  ⚠ 偏慢。建议：降低 IStrategicCadence.StrategicIntervalTicks 的触发频率，");
                sb.AppendLine("     或缩小 ISimLoopConfig.MaxLlmCapableAgents，或换更小的模型。");
            }

            return sb.ToString();
        }

        /// <summary>
        /// 单次推理耗时的数量级估计。**不是实测**——刻意用粗粒度区间而非精确值，
        /// 因为真实耗时受量化格式、上下文长度、GPU 型号、是否命中 prompt cache
        /// 影响极大，编一个精确数字反而误导。
        /// </summary>
        private static double EstimateSeconds(LocalModelInfo info, int gpuVramGb)
        {
            var paramsB = info.ParameterCount > 0
                ? info.ParameterCount / 1e9
                : info.SizeBytes / (1024.0 * 1024 * 1024) * 1.5;   // 无 metadata 时粗估

            // 经验区间：GPU 上约 8 tok/s per 1B 参数（Q4），CPU 上约 1.5
            double tokensPerSec = gpuVramGb > 0 ? 8.0 * paramsB : 1.5 * paramsB;
            tokensPerSec = Math.Max(1.0, tokensPerSec);

            const int assumedOutputTokens = 128;   // 一次决策的动作集不会很长
            return assumedOutputTokens / tokensPerSec;
        }
    }
}
