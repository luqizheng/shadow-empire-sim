// LlamaSharpDecisionDriver.cs · ShadowEmpire.AiFramework
//
// 职责：把 LLamaSharp 注入引擎的 LlmDecisionDriverBase 接缝。
//
// 这是整个库里唯一出现 LLamaSharp 类型的文件。引擎侧仍然满足「零 vendor 类型」
// —— vendor 类型止步于本类方法体内，引擎公开 API 不受影响。
//
// ── LLamaSharp 0.27.0 的真实 API（实测确认，勿凭记忆改）──
//   var mp      = new ModelParams(path);                 // LLama.Common
//   var weights = LLamaWeights.LoadFromFile(mp);         // 收 IModelParams，不是 string!
//   var ctx     = new LLamaContext(weights, mp, null);   // ModelParams 同时实现 IContextParams
//   var exec    = new InstructExecutor(ctx, "", "", null);   // LLama 命名空间，非 LLama.Common
//   var ip      = new InferenceParams { MaxTokens, AntiPrompts, SamplingPipeline };
//   await foreach (var chunk in exec.InferAsync(prompt, ip, ct))  // IAsyncEnumerable<string>
//
// ── 三个必须做对的地方 ──
//
// 1. 串行化。LLamaContext / InstructExecutor 不是线程安全的，而 SimLoop 的战略层
//    是多主体并发跑 LLM 的（docs/engine/03-decision-system.md §4）。这里用
//    SemaphoreSlim 把所有主体排成一条队。代价是 N 个 LLM 主体串行 = N 倍单次延迟；
//    省的是显存（20 份 weights 必然 OOM）。策略游戏 LLM 调用频率低，串行可接受。
//
// 2. 确定性（引擎硬要求）。引擎文档明确：Temperature 与 Seed 被覆盖会让
//    InMemoryDecisionCache 撒谎、回放不可信。所以本类不接受外部传这两项，
//    构造时固定，内部映射到 DefaultSamplingPipeline。
//
// 3. 0.27.0 的 InferAsync 是真异步，不需要 Task.Run 包一层。

using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LLama;
using LLama.Common;
using LLama.Sampling;
using ShadowEmpire.Sim;
using ShadowEmpire.AiFramework.Models;
using ShadowEmpire.AiFramework.Prompts;

namespace ShadowEmpire.AiFramework.Driver
{
    /// <summary>驱动配置。</summary>
    public sealed class LlamaDriverOptions
    {
        /// <summary>模型：绝对路径 / "name:tag"（Ollama 风格）/ 关键字。交给 ModelLocator 解析。</summary>
        public string Model { get; set; } = "qwen3.5:2b";

        /// <summary>推理上下文窗口（token）。0 = 用模型默认值。</summary>
        public int ContextSize { get; set; } = 4096;

        /// <summary>GPU 卸载层数。0 = 全部；-1 = 全部留 CPU。</summary>
        public int GpuLayers { get; set; } = 0;

        /// <summary>CPU 线程数。0 = 由 LLamaSharp 自行决定。</summary>
        public int Threads { get; set; } = 0;

        /// <summary>
        /// 计算后端。默认 <see cref="ComputeBackend.Auto"/>（CUDA/Vulkan 都放开，让 LLamaSharp 自己挑）。
        ///
        /// <para>
        /// 切换它**不会**凭空获得某个后端 —— 还得游戏项目引用对应的原生包，
        /// 见 <see cref="ComputeBackendNames.RequiredPackage"/>。
        /// 本库只在加载前把它翻译成 <c>NativeLibraryConfig</c>，并在硬件/配置对不上时明确报错。
        /// </para>
        /// </summary>
        public ComputeBackend Backend { get; set; } = ComputeBackend.Auto;

        /// <summary>CPU 指令集级别。默认 Avx2。</summary>
        public LLama.Native.AvxLevel Avx { get; set; } = LLama.Native.AvxLevel.Avx2;

        /// <summary>
        /// GPU 后端加载失败时是否允许退回 CPU。默认 true ——
        /// 玩家机器千奇百怪，宁可慢也不该开天窗。
        /// </summary>
        public bool AllowCpuFallback { get; set; } = true;

        /// <summary>
        /// 加载完成后若发现"配置的后端没真正用上"（层全落在 CPU），是否抛错。
        ///
        /// <para>
        /// 默认 false：只警告不中断（<see cref="BackendSelector.DescribeActualPlacement"/>
        /// 会把不一致点出来）。开发期把它设成 true，可以避免
        /// "以为在用显卡、其实全程 CPU"这种难查的性能问题溜到线上。
        /// </para>
        /// </summary>
        public bool StrictBackend { get; set; } = false;

        /// <summary>额外的 GGUF 搜索目录。</summary>
        public string[] SearchDirectories { get; set; } = new string[0];

        /// <summary>覆盖 Ollama 仓库根；null = 用默认。</summary>
        public string OllamaRoot { get; set; }

        /// <summary>
        /// 闭合标签。默认是 &lt;/tool_call&gt; —— 与 qwen3.5 训练时见过的
        /// XML 函数调用形状一致；小模型对见过的格式明显更稳。
        /// 换模型族（如 Mistral）时覆写本项。
        /// </summary>
        public string StopSequence { get; set; } = "</tool_call>";

        /// <summary>单次决策最多接受几个动作（防止 2B 模型一次吐 20 个）。</summary>
        public int MaxActions { get; set; } = 4;

        /// <summary>
        /// 单次推理超时（秒）。0 = 不限。
        /// 超时通过 CancellationToken 传给 InferAsync 触发；
        /// 抛出 TimeoutException，由 FallbackAiDriver 决定是否降级。
        /// </summary>
        public int TimeoutSeconds { get; set; } = 120;
    }

    /// <summary>
    /// 基于 LLamaSharp 的 LLM 战略决策驱动。
    ///
    /// <para>用法见 <c>AiFactory.CreateDriver</c>，或直接构造：</para>
    /// <code>
    /// var shared = LlamaSharpDecisionDriver.LoadShared("qwen3.5:2b");
    /// var driver = shared.CreateDriver(1, (uint)worldSeed, myActions, myProbe);
    /// </code>
    /// </summary>
    public class LlamaSharpDecisionDriver : LlmDecisionDriverBase, IDisposable
    {
        private readonly ActionSchema _schema;
        private readonly PromptRenderer _renderer;
        private readonly ActionParser _parser;
        private readonly LlamaDriverOptions _options;
        private readonly uint _seed;
        private readonly SemaphoreSlim _gate = new SemaphoreSlim(1, 1);
        private readonly SharedModel _shared;

        private LLamaWeights _weights;
        private ModelParams _modelParams;
        private bool _disposed;

        /// <summary>实际加载的模型信息（构造后可见）。</summary>
        public ResolvedModel Model { get; private set; }

        /// <summary>累计生成字符数（成本核算的粗略指标）。</summary>
        public long TotalGeneratedChars { get; private set; }

        /// <summary>累计推理次数。</summary>
        public int CallCount { get; private set; }

        /// <summary>
        /// 最近一次 LLM 的**原始输出**。诊断用：接新模型时先看它到底吐了什么，
        /// 再决定是改 prompt 模板还是改解析器。
        /// </summary>
        public string LastRawReply { get; private set; }

        /// <summary>最近一次发给模型的完整 prompt（诊断用）。</summary>
        public string LastPrompt { get; private set; }

        /// <summary>单次决策最多接受几个动作。</summary>
        public int MaxActions
        {
            get { return _parser.MaxActions; }
            set { _parser.MaxActions = value; }
        }

        /// <summary>
        /// 构造并同步加载模型。加载耗时数秒到数十秒（Vulkan 后端首次还要编译 shader），
        /// 因此请在加载界面构造，不要放进第一个 tick。
        /// </summary>
        public LlamaSharpDecisionDriver(
            int agentId,
            uint seed,
            ActionSchema schema,
            IAgentStateProbe probe,
            string systemPrelude = "你是一个策略游戏中的势力决策者。根据给定的局势选择行动。",
            LlamaDriverOptions options = null)
            : base(agentId)
        {
            _schema = schema ?? throw new ArgumentNullException(nameof(schema));
            _options = options ?? new LlamaDriverOptions();
            _seed = seed;
            _renderer = new PromptRenderer(_schema, probe, systemPrelude);
            _parser = new ActionParser(_schema, agentId) { MaxActions = _options.MaxActions };

            // 定位模型：失败即抛 SimConfigurationException（不静默降级）
            var locator = new ModelLocator(_options.SearchDirectories ?? new string[0])
            {
                OllamaRoot = _options.OllamaRoot
            };
            Model = locator.Locate(_options.Model);

            // prefix/suffix 传 null 会让 InstructExecutor 在构造时 Tokenize(null) 直接炸；
            // 本库自己拼 ChatML，所以给空串表示不额外包裹。
            ConfigureBackend(_options);          // ← 必须早于 BuildModelParams（见其文档）
            _modelParams = BuildModelParams(Model.GgufPath);
            _weights = LoadWeights(_modelParams, Model, _options);
            VerifyPlacement(_options.Backend, _options.StrictBackend);
        }

        private LlamaSharpDecisionDriver(SharedModel shared, int agentId, uint seed,
            ActionSchema schema, IAgentStateProbe probe, string systemPrelude, LlamaDriverOptions options)
            : base(agentId)
        {
            _schema = schema ?? throw new ArgumentNullException(nameof(schema));
            _options = options ?? new LlamaDriverOptions();
            _seed = seed;
            _renderer = new PromptRenderer(_schema, probe, systemPrelude ??
                "你是一个策略游戏中的势力决策者。根据给定的局势选择行动。");
            _parser = new ActionParser(_schema, agentId) { MaxActions = _options.MaxActions };
            _shared = shared;
            Model = shared.Model;
        }

        private ModelParams BuildModelParams(string path)
        {
            var mp = new ModelParams(path) { GpuLayerCount = _options.GpuLayers };
            if (_options.ContextSize > 0) mp.ContextSize = (uint)_options.ContextSize;
            if (_options.Threads > 0) mp.Threads = _options.Threads;
            return mp;
        }

        /// <summary>
        /// 选定原生后端。
        ///
        /// <para>
        /// ⚠ <b>调用时机极其敏感，必须早于任何 <c>new ModelParams(...)</c>。</b>
        /// ModelParams 的构造函数会触发 <c>NativeApi</c> 静态初始化，从而**立刻加载原生库**；
        /// 而原生库一旦加载，后端配置就再也改不动了。顺序反了的话，
        /// 配置里的 backend 会被静默忽略 —— 用户选了 CUDA 却跑在 CPU 上还不知道。
        /// </para>
        /// </summary>
        private static void ConfigureBackend(LlamaDriverOptions options)
        {
            BackendSelector.Configure(options.Backend, options.Avx, options.AllowCpuFallback);
        }

        /// <summary>
        /// 加载权重，并把失败翻译成开发者看得懂的 <see cref="SimConfigurationException"/>。
        ///
        /// <para>
        /// 裸抛 <c>LoadWeightsFailedException</c> 对使用者毫无信息量 ——
        /// 是包没装、驱动没装、还是模型格式不兼容，从异常类型完全看不出来。
        /// 这里把三种情况分别说清楚（硬约束 5：不静默降级，也不能丢诊断信息）。
        /// </para>
        /// </summary>
        private static LLamaWeights LoadWeights(
            ModelParams mp, ResolvedModel model, LlamaDriverOptions options)
        {
            try
            {
                return LLamaWeights.LoadFromFile(mp);
            }
            catch (Exception ex)
            {
                var backend = ComputeBackendNames.ToConfigString(options.Backend);
                var sb = new StringBuilder();
                sb.Append("模型加载失败：").Append(model.ModelName).Append("（").Append(model.GgufPath).Append("）\n");
                sb.Append("已配置后端：").Append(backend).Append('\n');
                sb.Append(BackendSelector.DescribeEnvironment()).Append('\n');
                sb.Append('\n');

                var msg = ex.Message ?? "";
                if (msg.Contains("wrong array length") || msg.Contains("error loading model hyperparameters"))
                {
                    // 实测：LLamaSharp 0.27.0 读不了 Ollama 0.34+ 产出的 qwen3.5 系列
                    sb.Append("→ 原因：**GGUF 格式与 LLamaSharp 0.27.0 内置的 llama.cpp 版本不匹配**（不是路径问题）。\n");
                    sb.Append("  解法：换一个模型家族，例如 `ollama pull qwen2.5:3b`。\n");
                }
                else if (msg.Contains("cannot be correctly loaded") || msg.Contains("No LLamaSharp backend"))
                {
                    sb.Append("→ 原因：**原生后端库没装上，或装的是非本机平台变体**。\n");
                    sb.Append("  在游戏项目执行：dotnet add package ")
                      .Append(ComputeBackendNames.RequiredPackage(options.Backend)).Append('\n');
                }
                else
                {
                    var hint = BackendSelector.ExplainMismatch(options.Backend);
                    sb.Append("→ 可能是硬件不具备该后端。");
                    if (hint != null) sb.Append('\n').Append(hint).Append('\n');
                    else
                        sb.Append("请确认游戏项目已引用：")
                          .Append(ComputeBackendNames.RequiredPackage(options.Backend)).Append('\n');
                }

                sb.Append("原始异常：").Append(ex.GetType().Name).Append(": ").Append(msg);
                throw new SimConfigurationException(sb.ToString(), ex);
            }
        }

        /// <summary>
        /// 加载后核对后端是否真的用上了。
        ///
        /// <para>
        /// 存在的理由：<c>AllowCpuFallback = true</c> 时，llama.cpp 会在 GPU 后端
        /// 不可用的情况下安安静静退回 CPU，模型照常加载、照常跑，
        /// 使用者完全看不出异常 —— 这就是静默降级。
        /// <see cref="StrictBackend"/> 让它变成显式失败。
        /// </para>
        /// </summary>
        private static void VerifyPlacement(ComputeBackend requested, bool strict)
        {
            if (requested == ComputeBackend.Auto || requested == ComputeBackend.Cpu) return;
            if (!BackendSelector.PlacementKnown) return;      // 没有观测数据就不下结论
            if (BackendSelector.DescribeActualPlacement().IndexOf("层在 CPU", StringComparison.Ordinal) < 0) return;

            var message =
                "后端未生效：" + ComputeBackendNames.ToConfigString(requested) +
                " 未真正启用，模型全部落在 CPU 上。" + Environment.NewLine +
                BackendSelector.DescribeEnvironment() + Environment.NewLine +
                "常见原因（按可能性排序）：" + Environment.NewLine +
                "  1. 游戏项目没引用对应的原生包 —— " +
                    ComputeBackendNames.RequiredPackage(requested) + Environment.NewLine +
                "  2. 装了包但 AllowCpuFallback=true 让它悄悄退回了 CPU" + Environment.NewLine +
                "  3. 硬件/驱动不满足" + Environment.NewLine +
                "解法：装上原生包；或设 \"allowCpuFallback\": false 让问题当场暴露；" +
                "或设 \"strictBackend\": false 只收警告（本项即该开关）。";

            if (strict)
                throw new SimConfigurationException(message);

            Console.Error.WriteLine("[ShadowEmpire.AiFramework] 警告：" + message);
        }

        // ---------------- 共享模型 ----------------

        /// <summary>
        /// 共享一份已加载的模型给多个主体 —— 强烈建议。
        ///
        /// <para>
        /// 2000 主体里哪怕只有 20 个走 LLM，20 份 weights 就是 20 乘 2.5GB 显存，必然 OOM。
        /// 权重是只读的，共享完全安全。
        /// </para>
        ///
        /// <para>
        /// <b>共享的是 weights，不是 context。</b> 每次决策新建一个 context
        /// （见 <see cref="CreateContext"/>）：这是确定性的必要代价。
        /// </para>
        /// </summary>
        public sealed class SharedModel : IDisposable
        {
            internal readonly LLamaWeights Weights;
            internal readonly ModelParams Params;
            internal readonly SemaphoreSlim Gate = new SemaphoreSlim(1, 1);
            internal readonly LlamaDriverOptions Options;

            /// <summary>已定位的模型信息。</summary>
            public ResolvedModel Model { get; private set; }

            private bool _disposed;

            private SharedModel(string ggufPath, ResolvedModel model, LlamaDriverOptions options)
            {
                Options = options;
                Model = model;

                ConfigureBackend(options);         // ← 必须早于 new ModelParams（见其文档）
                var mp = new ModelParams(ggufPath) { GpuLayerCount = options.GpuLayers };
                if (options.ContextSize > 0) mp.ContextSize = (uint)options.ContextSize;
                if (options.Threads > 0) mp.Threads = options.Threads;

                Params = mp;
                Weights = LoadWeights(mp, model, options);
                VerifyPlacement(options.Backend, options.StrictBackend);
            }

            /// <summary>
            /// 基于共享 weights 新建一个**干净**的推理 context。
            ///
            /// <para>
            /// 为什么不用长驻 context：InstructExecutor 继承 StatefulExecutorBase，
            /// 会把上一轮的 prompt/回复累积进会话，而 0.27.0 没有 Reset()。
            /// 复用会让同 seed 的两次决策给出不同结果 —— 实测确实如此，
            /// 表现为回放不可复现。重建 context 换来的干净上下文，是引擎确定性要求的底线。
            /// </para>
            ///
            /// <para>
            /// 代价可接受：weights（2.5GB）只加载一次，context 只是 KV cache。
            /// 调用方**必须**在用完后 Dispose 它 —— 本库的驱动已自动处理。
            /// </para>
            /// </summary>
            internal LLamaContext CreateContext()
            {
                return new LLamaContext(Weights, Params, null);
            }

            /// <summary>加载一次模型，供多个主体复用。</summary>
            public static SharedModel Load(string modelSpec, LlamaDriverOptions options = null)
            {
                var opts = options ?? new LlamaDriverOptions();
                var locator = new ModelLocator(opts.SearchDirectories ?? new string[0])
                {
                    OllamaRoot = opts.OllamaRoot
                };
                var model = locator.Locate(string.IsNullOrEmpty(modelSpec) ? opts.Model : modelSpec);
                return new SharedModel(model.GgufPath, model, opts);
            }

            /// <summary>用这份共享模型创建一个主体的驱动（零额外显存）。</summary>
            public LlamaSharpDecisionDriver CreateDriver(
                int agentId, uint seed, ActionSchema schema, IAgentStateProbe probe,
                string systemPrelude = null, LlamaDriverOptions options = null)
            {
                return new LlamaSharpDecisionDriver(this, agentId, seed, schema, probe, systemPrelude, options);
            }

            public void Dispose()
            {
                if (_disposed) return;
                _disposed = true;
                if (Weights != null) Weights.Dispose();
            }
        }

        /// <summary>加载一次模型，供多个 LLM 主体复用。</summary>
        public static SharedModel LoadShared(string modelSpec, LlamaDriverOptions options = null)
        {
            return SharedModel.Load(modelSpec, options);
        }

        // ---------------- 引擎接缝实现 ----------------

        protected override string RenderSystemPrompt() { return _renderer.RenderSystemPrompt(); }

        protected override string RenderUserPrompt(PerceptionView view) { return _renderer.RenderUserPrompt(view); }

        protected override async Task<LlmReply> CallLlmAsync(
            string systemPrompt, string userPrompt, LlmCallOptions opts, CancellationToken ct)
        {
            // 确定性纪律：温度与种子由本类掌控，不接受外部覆盖
            opts.Temperature = 0f;
            opts.Seed = _seed;
            if (!string.IsNullOrEmpty(_options.StopSequence))
                opts.StopSequences = new[] { _options.StopSequence };

            // Temperature=0 + 固定 Seed 走 argmax，确定性回放成立
            var sampling = new DefaultSamplingPipeline
            {
                Temperature = opts.Temperature,
                Seed = opts.Seed,
                TopK = 1
            };

            var inferParams = new InferenceParams
            {
                MaxTokens = opts.MaxTokens,
                AntiPrompts = opts.StopSequences,
                SamplingPipeline = sampling
            };

            var prompt = BuildChatml(systemPrompt, userPrompt);
            LastPrompt = prompt;
            var gate = _shared != null ? _shared.Gate : _gate;
            if (_shared == null && _weights == null)
                throw new InvalidOperationException("模型未加载：驱动已被 Dispose。");

            await gate.WaitAsync(ct).ConfigureAwait(false);
            CancellationTokenSource timeoutCts = null;
            LLamaContext ctx = null;
            InstructExecutor executor = null;
            try
            {
                CancellationToken runToken = ct;
                if (_options.TimeoutSeconds > 0)
                {
                    timeoutCts = new CancellationTokenSource(
                        TimeSpan.FromSeconds(_options.TimeoutSeconds));
                    runToken = CancellationTokenSource
                        .CreateLinkedTokenSource(ct, timeoutCts.Token).Token;
                }

                // —— 确定性关键 ——
                // InstructExecutor 继承 StatefulExecutorBase，会**累积对话历史**，
                // 且 0.27.0 没有 Reset()。复用同一个 executor 时，第二次决策的
                // prompt 里会多出上一轮的内容 —— 实测同 seed 两次给出不同目标。
                //
                // 解法：**共享 weights（2.5GB，重头），但每次决策新建 context**。
                // context 只含 KV cache，2K 窗口下开销远小于 weights，
                // 建完即弃换来"每次都是干净上下文"的确定性。
                ctx = CreateContext();
                executor = new InstructExecutor(ctx, "", "", null);

                var sb = new StringBuilder();
                var stream = executor.InferAsync(prompt, inferParams, runToken);
                await foreach (var chunk in stream.ConfigureAwait(false))
                {
                    ct.ThrowIfCancellationRequested();
                    if (!string.IsNullOrEmpty(chunk)) sb.Append(chunk);
                }

                if (timeoutCts != null && timeoutCts.IsCancellationRequested && !ct.IsCancellationRequested)
                    throw new TimeoutException(
                        $"LLM 推理超过 {_options.TimeoutSeconds}s 未完成（主体 {OwningAgentId}）。");

                var text = sb.ToString();
                LastRawReply = text;
                TotalGeneratedChars += text.Length;
                CallCount++;
                return new LlmReply { Text = text, Tokens = 0 };
            }
            finally
            {
                if (timeoutCts != null) timeoutCts.Dispose();

                // context 与 executor 是每次决策临时建的，必须当场释放，
                // 否则 20 个主体轮着来会把内存吃光。
                var ed = executor as IDisposable;
                if (ed != null) ed.Dispose();
                if (ctx != null) ctx.Dispose();

                gate.Release();
            }
        }

        /// <summary>基于共享 weights 新建一个干净的推理 context。</summary>
        private LLamaContext CreateContext()
        {
            if (_shared != null) return _shared.CreateContext();
            return new LLamaContext(_weights, _modelParams, null);
        }

        protected override IReadOnlyList<ResolvedAction> ParseActions(LlmReply reply, PerceptionView view)
        {
            return _parser.Parse(reply == null ? null : reply.Text);
        }

        /// <summary>
        /// 渲染 ChatML —— qwen3.x / llama3 系列的通用格式。
        ///
        /// <para>
        /// 刻意做成 virtual：不同模型族模板不同（Mistral 用 [INST]…[/INST]，
        /// GLM/DeepSeek 各有差异）。换模型时派生本类覆写本方法即可，其余代码不动。
        /// </para>
        /// </summary>
        protected virtual string BuildChatml(string systemPrompt, string userPrompt)
        {
            var sb = new StringBuilder();
            sb.Append("<|im_start|>system\n");
            sb.Append(systemPrompt == null ? "" : systemPrompt.TrimEnd());
            sb.Append("<|im_end|>\n");
            sb.Append("<|im_start|>user\n");
            sb.Append(userPrompt == null ? "" : userPrompt.TrimEnd());
            sb.Append("<|im_end|>\n");
            sb.Append("<|im_start|>assistant\n");
            return sb.ToString();
        }

        protected override void BeginCall()
        {
            // 预留：接日志 / 性能探针
        }

        protected override void EndCall()
        {
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            // 共享模式：weights 归 SharedModel 管，这里不能动。
            // 临时的 context / executor 已在每次调用的 finally 里就地释放。
            if (_shared != null) return;

            if (_weights != null) _weights.Dispose();
            _weights = null;
        }
    }
}