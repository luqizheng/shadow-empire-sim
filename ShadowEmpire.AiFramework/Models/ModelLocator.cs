// ModelLocator.cs · ShadowEmpire.AiFramework
//
// 职责：**把「我想要哪个模型」翻译成一个磁盘上真实存在的 GGUF 路径**。
//
// 为什么要它 —— 这是本库对「游戏开发者不用管模型文件」这一诉求的主要兑现点。
// GGUF 的实际存放位置有三种常见形态，开发者通常不想知道是哪一种：
//
//   1. Ollama 模型仓库（本机 %USERPROFILE%\.ollama\models）
//        manifests\<registry>\<namespace>\<name>\:<tag>      ← 无扩展名的清单
//        blobs\sha256-<64hex>                                ← 真正的 GGUF，无扩展名
//      关键点：**blob 文件没有 .gguf 后缀**，直接 File.Exists("model.gguf") 一定失败。
//
//   2. 用户自己放的一个 .gguf 文件夹（HuggingFace 下载后解压）
//
//   3. 显式给绝对路径
//
// 本类按 1 → 2 → 3 的顺序解析，任一命中即返回；全部落空则抛 SimConfigurationException
// （**不静默降级**——引擎硬约束 5：找不到模型必须让开发者知道，而不是偷偷回退到别的模型）。
//
// 纪律：
//   * 只读文件系统，不写、不下载、不删。
//   * 不猜测架构兼容性 —— 找到就返回，是否能加载交给 LLamaSharp 抛错。
//   * 全程无 PRNG、无真实时钟依赖影响返回值的部分（排序用显式序数比较）。

using ShadowEmpire.Sim;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Json;

namespace ShadowEmpire.AiFramework.Models
{
    /// <summary>
    /// 一个已定位的模型文件。
    /// </summary>
    public sealed class ResolvedModel
    {
        /// <summary>GGUF 绝对路径（可直接喂给 <c>LLamaWeights.LoadFromFile</c>）。</summary>
        public string GgufPath { get; internal set; }

        /// <summary>模型名（Ollama 风格 "qwen3.5:2b"，或目录名，或文件名）。</summary>
        public string ModelName { get; internal set; }

        /// <summary>来源：<c>explicit</c> / <c>ollama</c> / <c>directory</c>。</summary>
        public string Source { get; internal set; }

        /// <summary>文件字节数；未知为 0。</summary>
        public long SizeBytes { get; internal set; }

        public override string ToString()
        {
            return string.Format(CultureInfo.InvariantCulture,
                "{0} <- {1} ({2:N0} bytes)", ModelName, Source, SizeBytes);
        }
    }

    /// <summary>
    /// Ollama 仓库布局常量与解析。
    ///
    /// <para>
    /// 布局（实测自 Ollama 0.34.x）：
    /// <code>
    /// %USERPROFILE%\.ollama\models\
    ///   manifests\registry.ollama.ai\library\qwen3.5\2b
    ///   blobs\sha256-b709d815...d297
    /// </code>
    /// manifest 是 JSON，<c>layers[]</c> 中 <c>mediaType</c> 为
    /// <c>application/vnd.ollama.image.model</c> 的那一层才是权重（其余是 license / params）。
    /// </para>
    /// </summary>
    public static class OllamaStore
    {
        /// <summary>Ollama 模型层的 mediaType。</summary>
        public const string ModelLayerMediaType = "application/vnd.ollama.image.model";

        /// <summary>默认模型仓库根目录（可用 <c>OLLAMA_MODELS</c> 环境变量覆盖）。</summary>
        public static string DefaultRoot
        {
            get
            {
                var env = Environment.GetEnvironmentVariable("OLLAMA_MODELS");
                if (!string.IsNullOrEmpty(env)) return env;

                var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                return Path.Combine(home, ".ollama", "models");
            }
        }

        /// <summary>扫描模型仓库，返回所有 <c>name:tag</c>（如 <c>qwen3.5:2b</c>）。</summary>
        public static IReadOnlyList<string> ListModelNames(string root = null)
        {
            var r = string.IsNullOrEmpty(root) ? DefaultRoot : root;
            var result = new List<string>();

            var manifestRoot = Path.Combine(r, "manifests");
            if (!Directory.Exists(manifestRoot)) return result;

            // 稳定序：按路径序数排序，避免依赖文件系统枚举顺序（硬约束 6 的精神）
            var files = new List<string>(Directory.GetFiles(manifestRoot, "*", SearchOption.AllDirectories));
            files.Sort(StringComparer.Ordinal);

            foreach (var f in files)
            {
                // 路径 = manifests\<registry>\<ns>\<...>\<name>\<tag>
                //
                // 注意：必须**先**把 '\' 归一成 '/' 再切分。顺序反了会得到
                // "registry.ollama.ai:library:qwen3.5"（用 ':' 拼的），
                // 后面再 Replace('\\','/') 就没东西可替换，前缀剥离随之失效。
                var rel = f.Substring(manifestRoot.Length)
                           .TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                           .Replace('\\', '/');

                var segs = rel.Split('/');
                if (segs.Length < 2) continue;

                var tag = segs[segs.Length - 1];
                var name = string.Join("/", segs, 0, segs.Length - 1);

                // 剥掉官方源前缀，还原成用户熟悉的 "qwen3.5:2b" 写法
                const string OfficialPrefix = "registry.ollama.ai/library/";
                if (name.StartsWith(OfficialPrefix, StringComparison.Ordinal))
                    name = name.Substring(OfficialPrefix.Length);

                result.Add(name + ":" + tag);
            }

            return result;
        }

        /// <summary>
        /// 解析 <c>name:tag</c> → GGUF 绝对路径。失败返回 <c>null</c>（不抛错，由上层决定报什么）。
        /// </summary>
        public static ResolvedModel TryResolve(string modelName, string root = null)
        {
            if (string.IsNullOrEmpty(modelName)) return null;

            var r = string.IsNullOrEmpty(root) ? DefaultRoot : root;
            var manifestRoot = Path.Combine(r, "manifests");
            if (!Directory.Exists(manifestRoot)) return null;

            // 允许 "qwen3.5" 与 "qwen3.5:2b" 两种写法
            string name = modelName, tag = "latest";
            var colon = modelName.LastIndexOf(':');
            // 盘符冒号（"C:\..."）不当作 tag 分隔符
            if (colon > 1)
            {
                name = modelName.Substring(0, colon);
                tag = modelName.Substring(colon + 1);
            }

            var candidates = new List<string>();
            foreach (var prefix in new[] { "registry.ollama.ai/library/", "" })
            {
                candidates.Add(Path.Combine(manifestRoot,
                    (prefix + name).Replace('/', Path.DirectorySeparatorChar), tag));
            }

            string manifest = null;
            foreach (var c in candidates)
            {
                if (File.Exists(c)) { manifest = c; break; }
            }
            if (manifest == null) return null;

            var digest = ReadModelLayerDigest(manifest);
            if (digest == null) return null;

            var blob = Path.Combine(r, "blobs", "sha256-" + digest);
            if (!File.Exists(blob)) return null;

            return new ResolvedModel
            {
                GgufPath = blob,
                ModelName = name + ":" + tag,
                Source = "ollama",
                SizeBytes = new FileInfo(blob).Length
            };
        }

        /// <summary>
        /// 从 manifest JSON 里取出权重层的 sha256 摘要。
        /// 只认 <c>application/vnd.ollama.image.model</c> 那层 —— 取错层会拿到 license 文本。
        /// </summary>
        private static string ReadModelLayerDigest(string manifestPath)
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(manifestPath));
                if (!doc.RootElement.TryGetProperty("layers", out var layers)) return null;

                foreach (var layer in layers.EnumerateArray())
                {
                    var mt = layer.TryGetProperty("mediaType", out var m) ? m.GetString() : null;
                    if (mt != ModelLayerMediaType) continue;

                    var dg = layer.TryGetProperty("digest", out var d) ? d.GetString() : null;
                    if (string.IsNullOrEmpty(dg)) return null;

                    // 摘要形如 "sha256:<hex>"
                    var idx = dg.IndexOf(':');
                    return idx >= 0 ? dg.Substring(idx + 1) : dg;
                }
            }
            catch (JsonException)
            {
                // manifest 损坏 —— 返回 null 让上层报「找不到」，不抛解析异常掩盖真正问题
            }
            catch (IOException)
            {
            }
            return null;
        }
    }

    /// <summary>
    /// GGUF 模型定位器。
    ///
    /// <para>
    /// 解析优先级：
    /// <list type="number">
    ///   <item><b>显式路径</b>（<c>ModelPath</c>）—— 直接用，不再搜</item>
    ///   <item><b>Ollama 仓库</b> —— 解析 <c>manifests</c> + <c>blobs</c></item>
    ///   <item><b>目录扫描</b> —— 在 <c>SearchDirectories</c> 里找 <c>*.gguf</c>（文件名包含关键字则优先）</item>
    /// </list>
    /// </para>
    /// </summary>
    public sealed class ModelLocator
    {
        private readonly List<string> _searchDirs = new List<string>();

        public ModelLocator()
        {
        }

        public ModelLocator(params string[] searchDirectories)
        {
            if (searchDirectories != null)
                foreach (var d in searchDirectories)
                    if (!string.IsNullOrEmpty(d)) _searchDirs.Add(d);
        }

        /// <summary>额外的 GGUF 搜索目录（不含 Ollama 仓库）。</summary>
        public IList<string> SearchDirectories => _searchDirs;

        /// <summary>覆盖 Ollama 仓库根目录；null = 用默认（<c>OLLAMA_MODELS</c> 或 ~/.ollama/models）。</summary>
        public string OllamaRoot { get; set; }

        /// <summary>
        /// 定位模型。找不到抛 <see cref="SimConfigurationException"/>——
        /// 理由同引擎硬约束 5：缺配置一律抛错，不静默降级。
        /// </summary>
        /// <param name="modelSpec">
        /// 三种写法都接受：绝对路径 / <c>name:tag</c>（Ollama 风格）/ 关键字（配合目录扫描）。
        /// </param>
        public ResolvedModel Locate(string modelSpec)
        {
            var model = TryLocate(modelSpec);
            if (model == null)
            {
                throw new SimConfigurationException(
                    "找不到模型 '" + (modelSpec ?? "<null>") + "'。" +
                    "已尝试：显式路径 → Ollama 仓库(" + OllamaStore.DefaultRoot + ") → 搜索目录[" +
                    string.Join(", ", _searchDirs) + "]。" +
                    "请先 `ollama pull <name:tag>`，或用 ModelLocator.SearchDirectories 指定 .gguf 所在目录。" +
                    CompatibilityHint);
            }
            return model;
        }

        /// <summary>
        /// 版本兼容提示。位置找到了但**加载不了**是另一类问题 —— 报同一个错会误导人去查路径。
        ///
        /// <para>
        /// 实测：LLamaSharp 0.27.0 内置的 llama.cpp 读不了 Ollama 0.34+ 产出的
        /// qwen3.5 系列 GGUF（<c>qwen35.rope.dimension_sections has wrong array length</c>）。
        /// </para>
        /// </summary>
        private const string CompatibilityHint =
            " 提示：若文件确实存在却报 'wrong array length' 之类的加载错误，" +
            "那是 GGUF 格式与 LLamaSharp 自带的 llama.cpp 版本不匹配（本项目锁定 0.27.0），" +
            "不是路径问题 —— 请换一个模型家族，例如 `ollama pull qwen2.5:3b`。";

        /// <summary>定位模型；找不到返回 <c>null</c>（调用方自行决定怎么报错）。</summary>
        public ResolvedModel TryLocate(string modelSpec)
        {
            if (string.IsNullOrEmpty(modelSpec)) return null;

            // ---- 1. 显式绝对/相对路径 ----
            if (File.Exists(modelSpec))
            {
                return new ResolvedModel
                {
                    GgufPath = Path.GetFullPath(modelSpec),
                    ModelName = Path.GetFileNameWithoutExtension(modelSpec),
                    Source = "explicit",
                    SizeBytes = new FileInfo(modelSpec).Length
                };
            }

            // ---- 2. Ollama 仓库 ----
            var fromOllama = OllamaStore.TryResolve(modelSpec, OllamaRoot);
            if (fromOllama != null) return fromOllama;

            // ---- 3. 目录扫描（关键字匹配）----
            return ScanDirectories(modelSpec);
        }

        private ResolvedModel ScanDirectories(string keyword)
        {
            string best = null;
            long bestSize = long.MaxValue;

            foreach (var dir in _searchDirs)
            {
                if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) continue;

                var files = new List<string>(Directory.GetFiles(dir, "*.gguf", SearchOption.AllDirectories));
                files.Sort(StringComparer.Ordinal);   // 显式稳定序

                foreach (var f in files)
                {
                    var name = Path.GetFileNameWithoutExtension(f);
                    var size = new FileInfo(f).Length;

                    if (name.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) < 0)
                    {
                        // 关键字不匹配的留作兜底候选，取最小文件（最可能是量化小模型）
                        if (best == null || size < bestSize) { best = f; bestSize = size; }
                        continue;
                    }

                    // 命中关键字：多个则取最小（量化等级更低、加载更快）
                    if (size < bestSize) { best = f; bestSize = size; }
                }
            }

            if (best == null) return null;

            return new ResolvedModel
            {
                GgufPath = Path.GetFullPath(best),
                ModelName = Path.GetFileNameWithoutExtension(best),
                Source = "directory",
                SizeBytes = bestSize
            };
        }
    }
}
