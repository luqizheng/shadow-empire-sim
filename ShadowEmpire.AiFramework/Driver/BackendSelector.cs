// BackendSelector.cs · ShadowEmpire.AiFramework
//
// 职责：把 ComputeBackend 翻译成 LLamaSharp 的原生库选择配置，并报告机器上到底有什么。
//
// ── 真实 API（0.27.0 反射确认，勿凭记忆改）──
//
//   LLama.Native.NativeLibraryConfig.All            → NativeLibraryConfigContainer
//     .WithCuda(bool).WithVulkan(bool).WithAvx(AvxLevel).WithAutoFallback(bool)
//     .WithSearchDirectory(string) / .WithSelectingPolicy(...) / .SkipCheck(bool)
//
//   LLama.Native.SystemInfo.Get() → SystemInfo
//     .OSPlatform / .CudaMajorVersion(int) / .VulkanVersion(string)
//
//   LLama.Native.AvxLevel 枚举：None | Avx | Avx2 | Avx512
//
// ⚠ **没有** BackendConfig、没有 BackendId、没有运行时切后端。
//   NativeLibraryConfig.All 是**进程级一次性**的，库一旦加载就不能再改。
//   所以本类做幂等保护：重复调用同值静默通过，冲突则明确抛错而不是默默忽略。

using System;
using System.Text;
using LLama.Native;
using ShadowEmpire.Sim;

namespace ShadowEmpire.AiFramework.Driver
{
    /// <summary>
    /// 原生计算后端的选择与自检。
    ///
    /// <para>
    /// <b>何时调用</b>：在加载任何模型<b>之前</b>。本库已在你
    /// <c>LlamaSharpDecisionDriver.LoadShared</c> / <c>new LlamaSharpDecisionDriver</c>
    /// 时自动调用，通常你不需要手动碰它。
    /// </para>
    /// </summary>
    public static class BackendSelector
    {
        // NativeLibraryConfig 是一次性的，这里记住"已经定成什么了"，
        // 好在第二次调用时说人话，而不是默默改了没生效。
        private static readonly object Gate = new object();
        private static ComputeBackend? _applied;
        private static AvxLevel? _appliedAvx;

        // —— 实际落地探测 ——
        //
        // 光知道"配置要 Vulkan"没用：装了 CPU 原生包 + AllowCpuFallback=true，
        // llama.cpp 会安安静静退回 CPU，模型照样加载成功、跑得动，
        // 用户以为在用显卡，其实全程 CPU。这正是引擎禁止的静默降级。
        //
        // LLamaSharp 0.27.0 的 LLamaContext / LLamaWeights **不暴露**任何设备信息
        // （已反射确认：无 Device / BackendId / Offload 相关成员）。
        // 唯一可靠的事实来源是 llama.cpp 自己的日志：
        //     load_tensors: layer  0 assigned to device CPU
        //     load_tensors: layer  0 assigned to device GPU0
        // 所以这里挂一个日志回调，把层→设备的分配统计下来。
        private static int _cpuLayers;
        private static readonly System.Collections.Generic.Dictionary<string, int> GpuLayersByDevice =
            new System.Collections.Generic.Dictionary<string, int>(StringComparer.Ordinal);
        private static bool _watchingPlacement;

        /// <summary>本库实际观察到的"层→设备"统计是否已就绪（加载过模型才有）。</summary>
        public static bool PlacementKnown
        {
            get { lock (Gate) { return _cpuLayers + TotalGpuLayers() > 0; } }
        }

        private static int TotalGpuLayers()
        {
            int n = 0;
            foreach (var kv in GpuLayersByDevice) n += kv.Value;
            return n;
        }

        /// <summary>
        /// 描述模型各层**实际**跑在哪个设备上。
        ///
        /// <para>
        /// 必须在加载模型<b>之后</b>调用（数据来自加载期的日志）。
        /// 这是判断"我以为在用显卡，其实在用 CPU"的唯一可信手段。
        /// </para>
        /// </summary>
        public static string DescribeActualPlacement()
        {
            lock (Gate)
            {
                if (_cpuLayers == 0 && TotalGpuLayers() == 0)
                    return "实际设备  : （未加载过模型，暂无数据）";

                var sb = new StringBuilder();
                sb.Append("实际设备  : ");
                if (TotalGpuLayers() == 0)
                {
                    sb.Append("全部 ").Append(_cpuLayers).Append(" 层在 CPU");
                }
                else
                {
                    var parts = new System.Collections.Generic.List<string>();
                    foreach (var kv in GpuLayersByDevice) parts.Add(kv.Key + " " + kv.Value + " 层");
                    sb.Append(string.Join(" + ", parts));
                    if (_cpuLayers > 0) sb.Append(" + CPU ").Append(_cpuLayers).Append(" 层");
                }

                // 配置与实际不一致 —— 明确点出来，别让用户自己发现
                if (_applied.HasValue && _applied.Value != ComputeBackend.Cpu
                    && _applied.Value != ComputeBackend.Auto
                    && TotalGpuLayers() == 0)
                {
                    sb.Append("  ← 配的是 ")
                      .Append(ComputeBackendNames.ToConfigString(_applied.Value))
                      .Append("，实际全在 CPU！");
                }
                else if (_applied.HasValue && _applied.Value == ComputeBackend.Cpu && TotalGpuLayers() > 0)
                {
                    sb.Append("  ← 配的是 cpu，却有层跑到了 GPU？");
                }

                return sb.ToString();
            }
        }

        private static void OnLlamaLog(LLamaLogLevel level, string message)
        {
            if (string.IsNullOrEmpty(message)) return;
            lock (Gate)
            {
                if (!_watchingPlacement) return;

                // "load_tensors: layer  0 assigned to device CPU, is_swa = 0"
                //   "load_tensors: layer  0 assigned to device GPU0, is_swa = 0"
                // 注意设备名后面跟的是**逗号**（", is_swa = 0"），不是空格。
                // 不裁掉的话 "CPU," 会被当成一个 GPU 设备名，
                // 结果就是"全部 37 层在 GPU"这种完全错误的结论。
                const string Marker = "assigned to device ";
                int at = message.IndexOf(Marker, StringComparison.Ordinal);
                if (at < 0) return;
                int start = at + Marker.Length;
                int end = start;
                while (end < message.Length && (char.IsLetterOrDigit(message[end]) || message[end] == '_')) end++;
                var device = message.Substring(start, end - start);
                if (device.Length == 0) return;

                if (string.Equals(device, "CPU", StringComparison.OrdinalIgnoreCase)) _cpuLayers++;
                else
                {
                    int cur;
                    GpuLayersByDevice.TryGetValue(device, out cur);
                    GpuLayersByDevice[device] = cur + 1;
                }
            }
        }

        /// <summary>已生效的后端；尚未配置返回 null。</summary>
        public static ComputeBackend? Applied
        {
            get { lock (Gate) { return _applied; } }
        }

        /// <summary>原生库是否已经加载（加载后不能再改配置）。</summary>
        public static bool LibraryLoaded
        {
            get { return NativeLibraryConfig.LLama.LibraryHasLoaded; }
        }

        /// <summary>
        /// 按配置选定后端。幂等：同值重复调用安全；与已生效值冲突则抛错。
        /// </summary>
        /// <param name="backend">期望的后端。</param>
        /// <param name="avx">CPU 指令集。默认 <see cref="AvxLevel.Avx2"/>（现代 x86 都有）。</param>
        /// <param name="autoFallback">
        /// 允许 GPU 后端加载失败时退回 CPU。<b>建议保持 true</b> ——
        /// 玩家机器千奇百怪，宁可慢也不该开天窗。
        /// 注意这只影响**原生库加载**阶段；本库不做"偷偷换后端"（硬约束 5）。
        /// </param>
        public static void Configure(ComputeBackend backend, AvxLevel avx = AvxLevel.Avx2, bool autoFallback = true)
        {
            lock (Gate)
            {
                if (_applied.HasValue)
                {
                    if (_applied.Value != backend)
                        throw new SimConfigurationException(
                            $"原生后端已在本次进程中固定为 '{ComputeBackendNames.ToConfigString(_applied.Value)}'，" +
                            $"现在又要求 '{ComputeBackendNames.ToConfigString(backend)}'。\n" +
                            "原因：LLamaSharp 0.27.0 的后端选择是**进程级一次性**的，原生库一旦加载就不能改。\n" +
                            "解法：把 backend 统一从一个配置源读取，别让不同代码各写各的。");

                    if (_appliedAvx.HasValue && _appliedAvx.Value != avx)
                        throw new SimConfigurationException(
                            $"AvxLevel 已固定为 {_appliedAvx.Value}，现又要求 {avx}。" +
                            "同上：进程级一次性配置，不能中途改。");

                    return;   // 同值重复调用 —— 静默通过
                }

                // 原生库若已加载却还没走过本类，说明调用方绕过本库自己加载过。
                // 此时改配置不会生效，必须报错而不是假装设上了。
                if (LibraryLoaded)
                    throw new SimConfigurationException(
                        "原生库已被加载，但后端尚未经 BackendSelector 配置。" +
                        "此刻再调 NativeLibraryConfig 不会生效。请在程序启动、加载任何模型之前调用 " +
                        "BackendSelector.Configure(...)。（本库的所有加载入口都会自动调用，一般无需手动处理。）");

                var c = NativeLibraryConfig.All;
                switch (backend)
                {
                    case ComputeBackend.Auto:
                        c.WithCuda(true).WithVulkan(true);
                        break;
                    case ComputeBackend.Cuda:
                        c.WithCuda(true).WithVulkan(false);
                        break;
                    case ComputeBackend.Vulkan:
                        c.WithVulkan(true).WithCuda(false);
                        break;
                    case ComputeBackend.Cpu:
                        c.WithCuda(false).WithVulkan(false);
                        break;
                    default:
                        throw new SimConfigurationException($"未定义的 ComputeBackend 值 {(int)backend}。");
                }

                c.WithAvx(avx);
                c.WithAutoFallback(autoFallback);

                // 挂日志回调以观测"层实际落在哪个设备"（见字段注释）
                if (!_watchingPlacement)
                {
                    c.WithLogCallback(new NativeLogConfig.LLamaLogCallback(OnLlamaLog));
                    _watchingPlacement = true;
                }

                _applied = backend;
                _appliedAvx = avx;
            }
        }

        /// <summary>
        /// 探测本机实际具备的计算能力。
        ///
        /// <para>
        /// 注意区分两件事：
        /// <list type="bullet">
        /// <item><b>硬件有没有</b>（这张卡、这个驱动）—— 本方法看的是这个。</item>
        /// <item><b>原生包装没装</b>（编译时引用了哪个 Backend 包）—— 本方法看不到，
        /// 只能靠"配置的后端 vs 探测到的硬件"给出建议，真失败会在加载时报错。</item>
        /// </list>
        /// </para>
        /// </summary>
        public static string DescribeEnvironment()
        {
            var sb = new StringBuilder();
            sb.Append("── 计算后端 ──────────────────────────");
            sb.Append('\n');
            sb.Append("已配置    : ").Append(Applied.HasValue
                ? ComputeBackendNames.ToConfigString(Applied.Value)
                : "(尚未配置)").Append('\n');
            sb.Append("原生库    : ").Append(LibraryLoaded ? "已加载" : "未加载").Append('\n');

            try
            {
                var info = SystemInfo.Get();
                sb.Append("操作系统  : ").Append(info.OSPlatform).Append('\n');
                sb.Append("CUDA 驱动 : ").Append(info.CudaMajorVersion > 0
                    ? "已检测到（主版本 " + info.CudaMajorVersion + "）"
                    : "未检测到").Append('\n');

                // ⚠ VulkanVersion 不是版本号，而是一整块多设备转储文本
                //   （实测：Intel 核显 + NVIDIA 独显全在里面，还有 UUID 等几十行）。
                //   直接打印会刷屏，所以只取 API 版本 + 设备名。
                var vk = ParseVulkan(info.VulkanVersion);
                if (vk == null)
                {
                    sb.Append("Vulkan    : 未检测到").Append('\n');
                }
                else
                {
                    sb.Append("Vulkan    : ").Append(vk.ApiVersion)
                      .Append("，").Append(vk.Devices.Count).Append(" 个设备").Append('\n');
                    for (int i = 0; i < vk.Devices.Count; i++)
                    {
                        var d = vk.Devices[i];
                        sb.Append("            [").Append(i).Append("] ").Append(d.Name);
                        if (!string.IsNullOrEmpty(d.Kind)) sb.Append("  (").Append(d.Kind).Append(')');
                        sb.Append('\n');
                    }
                }

                // 把"配置想要的"和"硬件有的"摆在一起对照，省得用户自己比
                if (Applied.HasValue)
                {
                    sb.Append("硬件匹配  : ")
                      .Append(IsHardwareCapable(Applied.Value, info) ? "是" : "否 ← 配置的后端本机不具备")
                      .Append('\n');
                }
            }
            catch (Exception ex)
            {
                // 探测失败不该拖垮诊断流程本身，如实说明即可
                sb.Append("探测失败  : ").Append(ex.Message).Append('\n');
            }

            // 硬件 ≠ 实际落地。装了 CPU 包 + 允许回退时，两者是会分家的。
            sb.Append(DescribeActualPlacement()).Append('\n');
            sb.Append("──────────────────────────────────────");
            return sb.ToString();
        }

        private static bool IsHardwareCapable(ComputeBackend backend, SystemInfo info)
        {
            bool cuda = info.CudaMajorVersion > 0;
            bool vulkan = ParseVulkan(info.VulkanVersion) != null;
            switch (backend)
            {
                case ComputeBackend.Auto: return cuda || vulkan;
                case ComputeBackend.Cuda: return cuda;
                case ComputeBackend.Vulkan: return vulkan;
                case ComputeBackend.Cpu: return true;   // CPU 永远"有"
                default: return false;
            }
        }

        private sealed class VulkanDeviceInfo
        {
            public string Name;
            public string Kind;
        }

        private sealed class VulkanInfo
        {
            public string ApiVersion;
            public readonly System.Collections.Generic.List<VulkanDeviceInfo> Devices =
                new System.Collections.Generic.List<VulkanDeviceInfo>();
        }

        /// <summary>
        /// 解析 <c>SystemInfo.VulkanVersion</c> 那块转储文本。
        ///
        /// <para>
        /// 它的实际形状（实测于 Intel 核显 + NVIDIA 独显的机器）：
        /// <code>
        /// 1.3.295\tdriverVersion = 101.6129\t...\tdeviceType = PHYSICAL_DEVICE_TYPE_INTEGRATED_GPU
        /// \tdeviceName = Intel(R) Iris(R) Xe Graphics\t...\tdriverUUID = ...000000
        /// GPU1:\tapiVersion = 1.3.289\t...\tdeviceName = NVIDIA GeForce RTX 4060 Laptop GPU\t...
        /// </code>
        /// <b>关键：整块是单行、字段用制表符 \t 分隔</b>（换行只出现在设备块之间）。
        /// 所以必须按 '\t' 切分再逐字段解析 —— 用行/正则按行匹配会把整块吞成一行。
        /// 只有第一个 token 是真正的 API 版本号。
        /// </para>
        /// </summary>
        private static VulkanInfo ParseVulkan(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return null;

            var tokens = raw.Split('\t');
            var info = new VulkanInfo { ApiVersion = tokens[0].Trim() };

            // ⚠ 字段顺序是 **deviceType 在 deviceName 之前**。
            //   直接"把 deviceType 挂到最近一个设备"会整体错位一位
            //   （实测：Intel 核显被标成 DISCRETE，NVIDIA 4060 被标成 INTEGRATED）。
            //   所以先暂存 type，遇到 name 时配对。
            string pendingType = null;

            for (int i = 0; i < tokens.Length; i++)
            {
                var tok = tokens[i];
                int eq = tok.IndexOf('=');
                if (eq <= 0) continue;
                var key = tok.Substring(0, eq).Trim();
                var val = tok.Substring(eq + 1).Trim();

                if (key == "deviceType")
                {
                    pendingType = val.StartsWith("PHYSICAL_DEVICE_TYPE_", StringComparison.Ordinal)
                        ? val.Substring("PHYSICAL_DEVICE_TYPE_".Length)
                        : val;
                }
                else if (key == "deviceName")
                {
                    // 开头有一段"概要"，后面才是 GPU0/GPU1/GPU2 的逐卡详情，
                    // 概要会与某张详情卡重复。按名字去重，后出现的（更详细的）覆盖前者。
                    info.Devices.RemoveAll(d => string.Equals(d.Name, val, StringComparison.OrdinalIgnoreCase));
                    info.Devices.Add(new VulkanDeviceInfo { Name = val, Kind = pendingType });
                    pendingType = null;
                }
            }

            return info.Devices.Count > 0 ? info : new VulkanInfo { ApiVersion = info.ApiVersion };
        }

        /// <summary>
        /// 校验"配置的后端"与"硬件"是否对得上；对不上时给出**可照着做**的修复建议。
        /// 供驱动在加载失败时把这句话附在异常里。
        /// </summary>
        public static string ExplainMismatch(ComputeBackend backend)
        {
            var need = ComputeBackendNames.RequiredPackage(backend);
            try
            {
                var info = SystemInfo.Get();
                bool cuda = info.CudaMajorVersion > 0;
                var vk = ParseVulkan(info.VulkanVersion);
                bool vulkan = vk != null && vk.Devices.Count > 0;

                switch (backend)
                {
                    case ComputeBackend.Cuda when !cuda:
                        return $"配置要 CUDA，但本机没检测到 CUDA 运行时（SystemInfo.CudaMajorVersion = " +
                               $"{info.CudaMajorVersion}）。可能没装 CUDA Toolkit / 驱动不在 PATH；" +
                               $"确认无误后在游戏项目执行：dotnet add package {need}";
                    case ComputeBackend.Vulkan when !vulkan:
                        return "配置要 Vulkan，但本机没检测到 Vulkan 设备。多数情况是显卡驱动没装或没启用 Vulkan；" +
                               $"确认无误后在游戏项目执行：dotnet add package {need}";
                    default:
                        // 硬件是有的 —— 失败多半是原生包没装 / 架构不匹配
                        return "本机硬件支持该后端。失败通常因为游戏项目没引用对应的原生包，" +
                               $"或引用了非本机平台变体（Linux 的包在 Windows 上不会生效）。" +
                               $"请在游戏项目执行：dotnet add package {need}";
                }
            }
            catch
            {
                return null;
            }
        }
    }
}
