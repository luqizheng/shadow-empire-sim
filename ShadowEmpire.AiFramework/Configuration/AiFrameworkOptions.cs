// AiFrameworkOptions.cs · ShadowEmpire.AiFramework
//
// 职责：一份 JSON 配置文件 → 驱动全部参数。让游戏开发者改模型不用重新编译。
//
// 配置文件长这样（放在游戏目录 data/ai.json）：
// {
//   "model": "qwen2.5:3b",
//   "backend": "auto",
//   "searchDirectories": ["D:\\models"],
//   "contextSize": 4096,
//   "gpuLayers": 0,
//   "threads": 0,
//   "timeoutSeconds": 60,
//   "maxActions": 4,
//   "systemPrelude": "你是……",
//   "enableFallback": true,
//   "strictFallback": false
// }
//
// 注意：**动作词汇表不进配置文件**。原因是它含游戏专有词汇，
// 应当写在代码里（能被类型检查、能被复用），而不是散落在 JSON 里。

using ShadowEmpire.Sim;
using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ShadowEmpire.AiFramework.Configuration
{
    /// <summary>
    /// AI 框架配置。
    /// </summary>
    public sealed class AiFrameworkOptions
    {
        /// <summary>模型：绝对路径 / "name:tag" / 关键字。</summary>
        public string Model { get; set; } = "qwen2.5:3b";

        /// <summary>
        /// 计算后端：<c>auto</c>（默认，CUDA/Vulkan 都放开）/ <c>cuda</c> / <c>vulkan</c> / <c>cpu</c>。
        ///
        /// <para>
        /// 切后端**不等于**装上后端 —— 还得游戏项目引用对应的原生包
        /// （<c>LLamaSharp.Backend.Cuda12.Windows</c> / <c>.Vulkan.Windows</c> / <c>.Cpu</c>）。
        /// 配了但没装会明确报错，不会悄悄退回 CPU。
        /// </para>
        /// </summary>
        public string Backend { get; set; } = "auto";

        /// <summary>CPU 指令集级别：<c>none</c> / <c>avx</c> / <c>avx2</c>（默认） / <c>avx512</c>。</summary>
        public string Avx { get; set; } = "avx2";

        /// <summary>GPU 后端加载失败时允许退回 CPU（默认 true，宁慢勿崩）。</summary>
        public bool AllowCpuFallback { get; set; } = true;

        /// <summary>
        /// 后端没真正用上（层全落 CPU）时直接抛错，而不是只警告。默认 false。
        ///
        /// <para>
        /// 开发期建议开：能立刻抓住"以为在用显卡、其实全程 CPU"这类难查的性能问题。
        /// 发行版建议关：玩家机器千奇百怪，中途抛错会直接让游戏开不了。
        /// 无论开关如何，实际设备都会记进 <c>BackendSelector.DescribeActualPlacement()</c>。
        /// </para>
        /// </summary>
        public bool StrictBackend { get; set; } = false;

        /// <summary>额外的 GGUF 搜索目录。</summary>
        public string[] SearchDirectories { get; set; } = new string[0];

        /// <summary>覆盖 Ollama 仓库根；null = 用默认（OLLAMA_MODELS 或 ~/.ollama/models）。</summary>
        public string OllamaRoot { get; set; }

        /// <summary>推理上下文窗口（token）。</summary>
        public int ContextSize { get; set; } = 4096;

        /// <summary>GPU 卸载层数。0 = 全部；-1 = 全 CPU。</summary>
        public int GpuLayers { get; set; } = 0;

        /// <summary>CPU 线程数。0 = 自动。</summary>
        public int Threads { get; set; } = 0;

        /// <summary>单次推理超时（秒）。</summary>
        public int TimeoutSeconds { get; set; } = 60;

        /// <summary>单次决策最多接受几个动作。</summary>
        public int MaxActions { get; set; } = 4;

        /// <summary>角色设定段落。</summary>
        public string SystemPrelude { get; set; } =
            "你是一个策略游戏中的势力决策者。根据给定的局势选择行动。";

        /// <summary>是否在 LLM 失败时自动降级到规则驱动。</summary>
        public bool EnableFallback { get; set; } = true;

        /// <summary>true = 降级即抛异常（正式版建议开）。</summary>
        public bool StrictFallback { get; set; } = false;

        /// <summary>
        /// 从 JSON 载入。文件不存在抛 <see cref="SimConfigurationException"/>
        /// —— 不静默用默认值（硬约束 5 的同一条纪律在调用方侧同样成立）。
        /// </summary>
        public static AiFrameworkOptions Load(string path)
        {
            if (string.IsNullOrEmpty(path)) throw new ArgumentNullException(nameof(path));
            if (!File.Exists(path))
                throw new SimConfigurationException(
                    $"AI 配置文件不存在: {path}。请创建该文件，或不调用 Load() 直接用 new AiFrameworkOptions()。");

            try
            {
                var json = File.ReadAllText(path);
                var opts = JsonSerializer.Deserialize<AiFrameworkOptions>(json, new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true,
                    ReadCommentHandling = JsonCommentHandling.Skip,
                    AllowTrailingCommas = true
                });

                if (opts == null)
                    throw new SimConfigurationException($"AI 配置文件解析结果为 null: {path}");

                opts.Validate();
                return opts;
            }
            catch (JsonException ex)
            {
                throw new SimConfigurationException($"AI 配置文件格式错误: {path} —— {ex.Message}", ex);
            }
        }

        /// <summary>保存为 JSON（供游戏设置界面"导出配置"用）。</summary>
        public void Save(string path)
        {
            var json = JsonSerializer.Serialize(this, new JsonSerializerOptions
            {
                WriteIndented = true
            });
            File.WriteAllText(path, json);
        }

        /// <summary>参数合法性校验。越界一律抛错，不做钳制。</summary>
        public void Validate()
        {
            if (string.IsNullOrEmpty(Model))
                throw new SimConfigurationException("AiFrameworkOptions.Model 不能为空。");
            if (ContextSize <= 0)
                throw new SimConfigurationException($"ContextSize 必须为正数，got {ContextSize}。");
            if (TimeoutSeconds <= 0)
                throw new SimConfigurationException($"TimeoutSeconds 必须为正数，got {TimeoutSeconds}。");
            if (MaxActions <= 0)
                throw new SimConfigurationException($"MaxActions 必须为正数，got {MaxActions}。");
            if (GpuLayers < -1)
                throw new SimConfigurationException($"GpuLayers 不能小于 -1，got {GpuLayers}。");

            // 后端与指令集：解析失败在这里就抛，错误信息给出全部合法值
            ParseBackend();
            ParseAvx();
        }

        /// <summary>解析 <see cref="Backend"/>（非法值带完整合法清单）。</summary>
        public Driver.ComputeBackend ParseBackend()
        {
            return Driver.ComputeBackendNames.Parse(Backend);
        }

        /// <summary>解析 <see cref="Avx"/>（非法值带完整合法清单）。</summary>
        public LLama.Native.AvxLevel ParseAvx()
        {
            if (string.IsNullOrEmpty(Avx)) return LLama.Native.AvxLevel.Avx2;
            switch (Avx.Trim().ToLowerInvariant())
            {
                case "none": return LLama.Native.AvxLevel.None;
                case "avx": return LLama.Native.AvxLevel.Avx;
                case "avx2": return LLama.Native.AvxLevel.Avx2;
                case "avx512": return LLama.Native.AvxLevel.Avx512;
                default:
                    throw new SimConfigurationException(
                        $"未知的 avx '{Avx}'。合法值：\"none\" / \"avx\" / \"avx2\"（默认） / \"avx512\"。");
            }
        }

        /// <summary>转成驱动用的配置对象。</summary>
        public Driver.LlamaDriverOptions ToDriverOptions()
        {
            Validate();
            return new Driver.LlamaDriverOptions
            {
                Model = Model,
                Backend = ParseBackend(),
                Avx = ParseAvx(),
                AllowCpuFallback = AllowCpuFallback,
                StrictBackend = StrictBackend,
                SearchDirectories = SearchDirectories ?? new string[0],
                OllamaRoot = OllamaRoot,
                ContextSize = ContextSize,
                GpuLayers = GpuLayers,
                Threads = Threads,
                MaxActions = MaxActions,
                TimeoutSeconds = TimeoutSeconds
            };
        }
    }
}
