// ComputeBackend.cs · ShadowEmpire.AiFramework
//
// 职责：把"用哪个计算后端"表达成一个游戏开发者能在 JSON 里写出来的字符串。
//
// ── 必须先讲清楚的一件事 ──
//
// LLamaSharp 0.27.0 **没有运行时后端切换**（没有 BackendConfig / BackendId ——
// 已用反射确认这两个类型在本版本不存在）。真实机制是：
//
//   NativeLibraryConfig.All.WithCuda(true).WithVulkan(true)...
//
// 这是**进程级一次性**配置，在原生库被加载之前调用一次，之后不可更改。
// 所以"选后端"在 LLamaSharp 里是**启动期**的决定，不是每次推理的决定。
//
// 这不影响本库的配置体验：开发者仍然在 JSON 里写 "backend": "cuda"，
// 本库在第一次加载模型前替你把它翻译成上面这组调用，并把"后端没装/没得选"
// 的情况变成一条能照着做的错误信息（硬约束 5：不静默降级）。
//
// ── 另一个必须讲清楚的一件事 ──
//
// "能不能用 CUDA/Vulkan"取决于**游戏项目引用了哪个原生包**，不是本库的开关能凭空变出来的：
//
//   LLamaSharp.Backend.Cuda12.Windows   → 有 CUDA 才有 CUDA
//   LLamaSharp.Backend.Vulkan.Windows   → 有 Vulkan 才有 Vulkan
//   LLamaSharp.Backend.Cpu              → 只有 CPU
//
// 引用了 CPU 包却在配置里写 "backend": "vulkan" —— 本库会明确报错让你去装包，
// 而不是悄悄退回 CPU 让你以为在用显卡。

using System;
using ShadowEmpire.Sim;

namespace ShadowEmpire.AiFramework.Driver
{
    /// <summary>
    /// 计算后端。值即 JSON 里的写法（不区分大小写）。
    /// </summary>
    public enum ComputeBackend
    {
        /// <summary>
        /// 自动：同时放开 CUDA 与 Vulkan，让 LLamaSharp 按
        /// <c>DefaultNativeLibrarySelectingPolicy</c> 自己挑，挑不到再退 CPU。
        ///
        /// <para><b>这是默认值，也是最省心的选择。</b>它同时兼容 NVIDIA 与
        /// AMD/Intel 核显，代价是加载期多做一点探测。</para>
        /// </summary>
        Auto = 0,

        /// <summary>NVIDIA CUDA。需游戏项目引用 <c>LLamaSharp.Backend.Cuda12.Windows</c>（或 Cuda11）。最快。</summary>
        Cuda = 1,

        /// <summary>Vulkan。跨厂商（NVIDIA / AMD / Intel 核显）。需引用 <c>LLamaSharp.Backend.Vulkan.Windows</c>。</summary>
        Vulkan = 2,

        /// <summary>纯 CPU。任何机器都能跑，最慢。需引用 <c>LLamaSharp.Backend.Cpu</c>。</summary>
        Cpu = 3
    }

    /// <summary>后端字符串的解析与格式化（供 JSON 配置与命令行用）。</summary>
    public static class ComputeBackendNames
    {
        /// <summary>解析字符串；失败抛 <see cref="SimConfigurationException"/> 并列出全部合法值。</summary>
        public static ComputeBackend Parse(string text)
        {
            if (string.IsNullOrEmpty(text))
                throw new SimConfigurationException(
                    "backend 不能为空。合法值：" + LegalValuesHint);

            switch (text.Trim().ToLowerInvariant())
            {
                case "auto": return ComputeBackend.Auto;
                case "cuda": return ComputeBackend.Cuda;
                case "vulkan": return ComputeBackend.Vulkan;
                case "cpu": return ComputeBackend.Cpu;

                default:
                    throw new SimConfigurationException(
                        $"未知的 backend '{text}'。{LegalValuesHint}");
            }
        }

        /// <summary>反向格式化（写回 JSON / 打印诊断用）。</summary>
        public static string ToConfigString(ComputeBackend backend)
        {
            switch (backend)
            {
                case ComputeBackend.Auto: return "auto";
                case ComputeBackend.Cuda: return "cuda";
                case ComputeBackend.Vulkan: return "vulkan";
                case ComputeBackend.Cpu: return "cpu";
                default:
                    throw new SimConfigurationException($"未定义的 ComputeBackend 值 {(int)backend}。");
            }
        }

        /// <summary>对应游戏项目该引用的原生包名（错误提示与文档都用它）。</summary>
        public static string RequiredPackage(ComputeBackend backend)
        {
            switch (backend)
            {
                case ComputeBackend.Auto:
                    return "LLamaSharp.Backend.Cuda12.Windows 或 LLamaSharp.Backend.Vulkan.Windows（至少其一；" +
                           "也可以两个都装，LLamaSharp 会自动挑）";
                case ComputeBackend.Cuda:
                    return "LLamaSharp.Backend.Cuda12.Windows";
                case ComputeBackend.Vulkan:
                    return "LLamaSharp.Backend.Vulkan.Windows";
                case ComputeBackend.Cpu:
                    return "LLamaSharp.Backend.Cpu";
                default:
                    return "<未知后端>";
            }
        }

        private const string LegalValuesHint = "合法值：\"auto\"（默认，推荐）/ \"cuda\" / \"vulkan\" / \"cpu\"。";
    }
}
