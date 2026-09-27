using System;

namespace ShadowEmpire.Sim
{
    /// <summary>
    /// 封圣系数 k 三档枚举（R5-C 计划 §4.1 S-7 · 2026-09-22）。
    ///
    /// <para>
    /// 三档 k 值映射 §16.5 封圣公式（见 <see cref="ImpactResolver"/> 的暗杀分支）
    /// 的前置封圣系数，与 §十六 §16.5 公理口径一致：
    /// </para>
    /// <list type="bullet">
    ///   <item><see cref="Low"/>  = 0.3  — 封圣效应弱化（保守场观）</item>
    ///   <item><see cref="Mid"/>  = 0.6  — 封圣效应中度（基线场观）</item>
    ///   <item><see cref="High"/> = 1.0  — 封圣效应强化（激进场观）</item>
    /// </list>
    /// <para>
    /// k 值仅服务端可见（公理 1 + R5-C §3.2 不可见性原则）。
    /// 客户端仅收到计算后的 fengSheng 数值，不返回 k 值与公式。
    /// </para>
    /// </summary>
    public enum KBracket
    {
        /// <summary>低封圣档（k=0.3）— 保守场观配置。</summary>
        Low = 0,

        /// <summary>中封圣档（k=0.6）— 基线场观配置（默认值）。</summary>
        Mid = 1,

        /// <summary>高封圣档（k=1.0）— 激进场观配置。</summary>
        High = 2,
    }

    /// <summary>
    /// 封圣系数 K 三档可配置容器（R5-C 路径升级项目计划 §4.1 S-7 · 2026-09-22）。
    ///
    /// <para>
    /// <b>设计背景（§十六 §16.5）：</b>
    /// 封圣公式 = k × 民粹敏感性 × 民意好战度 × 恐惧值 × 单一族体系数。
    /// k 三档（0.3 / 0.6 / 1.0）由服务端按场次配置，跨场不混用（H30 盲测纪律）。
    /// </para>
    ///
    /// <para>
    /// <b>承重墙（公理 5 历史不可撤销）：</b>
    /// 本类型为 <c>record</c>，自带不可变语义；构造后 <see cref="Bracket"/> /
    /// <see cref="Value"/> / <see cref="Frozen"/> 均不可改写。
    /// <see cref="Frozen"/> 字段为 R5-C §六 风险 R-2（跨场 k 污染）的运行时防线：
    /// 场次构造时 <c>Frozen=true</c>，跨场须 new SimRuntime。
    /// </para>
    ///
    /// <para>
    /// <b>不可见性原则（§3.2）：</b>
    /// KConfig 是 in-memory 配置容器（不参与 JSON 序列化、不写 `.csproj`）。
    /// 客户端永不接收本对象；服务端按场次注入，按场次销毁。
    /// </para>
    ///
    /// <para>
    /// <b>优先级：</b>
    /// 注入的 KConfig.Value 优先于 <see cref="TuningParams.FengShengK"/> fallback。
    /// 注入路径：<c>SimRuntime → ImpactResolver</c>。
    /// **⚠️ 2026-09-25 修订留痕**：原写 <c>SimRuntime → WorldTick → ImpactResolver</c>。
    /// 判定接缝落地后 <c>WorldTick</c> **不再持有 kConfig、也不再构造 resolver**
    /// （它自身对 k 零消费），故链路少一跳 —— 游戏层在装配
    /// <c>new ImpactResolver(Tuning, kConfig)</c> 时注入，见
    /// <c>IImpactResolver</c> 头注与 <c>WorldTick</c> 构造注释。
    /// </para>
    /// </summary>
    public record KConfig(KBracket Bracket, float Value, bool Frozen = true)
    {
        /// <summary>
        /// 低封圣档预设（k = 0.3，保守场观）。
        /// R5-A 场次使用，跨场盲测第一档。
        /// </summary>
        public static readonly KConfig Low = new KConfig(KBracket.Low, 0.3f, Frozen: true);

        /// <summary>
        /// 中封圣档预设（k = 0.6，基线场观）。
        /// R5-B 场次使用，跨场盲测第二档。
        /// </summary>
        public static readonly KConfig Mid = new KConfig(KBracket.Mid, 0.6f, Frozen: true);

        /// <summary>
        /// 高封圣档预设（k = 1.0，激进场观）。
        /// R5-C 场次使用，跨场盲测第三档。
        /// </summary>
        public static readonly KConfig High = new KConfig(KBracket.High, 1.0f, Frozen: true);

        /// <summary>
        /// 返回冻结副本（深拷贝语义：record with 表达式）。
        ///
        /// <para>
        /// 默认 <see cref="Frozen"/> = true；本方法仅在显式 <c>Frozen = false</c> 构造后
        /// 用于"再冻结"场景——正常用法是直接使用三档静态预设。
        /// </para>
        /// </summary>
        /// <returns>同 Bracket / Value 的 frozen 副本。</returns>
        public KConfig Freeze() => this with { Frozen = true };

        /// <summary>
        /// 场次序号 → k 档（R5 三场固定顺序：1 → Low / 2 → Mid / 3 → High）。
        ///
        /// <para>
        /// <b>为什么不允许倒序</b>：R5-C §六 风险 R-2 —— 倒序会让玩家察觉 k 梯度，
        /// 破坏 H30 盲测（场际 k 感知污染）。序号越界直接抛错，不做静默兜底。
        /// </para>
        /// </summary>
        /// <param name="scenarioIndex">场次序号（1 / 2 / 3）。</param>
        public static KConfig FromScenarioIndex(int scenarioIndex)
        {
            return scenarioIndex switch
            {
                1 => Low,
                2 => Mid,
                3 => High,
                _ => throw new ArgumentOutOfRangeException(
                        nameof(scenarioIndex),
                        scenarioIndex,
                        "R5 场次序号只有 1 / 2 / 3（A → B → C · 禁止倒序 / 越界）"),
            };
        }

        /// <summary>
        /// 档位名 → k 档（服务端 GM 接口的分类入参 · 不面向玩家）。
        /// 接受 low / mid / high（大小写不敏感）与 0.3 / 0.6 / 1.0 的字符串形式。
        /// </summary>
        /// <param name="name">档位标识。</param>
        /// <param name="config">解析结果。</param>
        /// <returns>是否解析成功。</returns>
        public static bool TryParse(string name, out KConfig config)
        {
            config = null;
            if (string.IsNullOrWhiteSpace(name)) return false;

            switch (name.Trim().ToLowerInvariant())
            {
                case "low":
                case "k0.3":
                case "0.3":
                case "a":
                    config = Low;
                    return true;
                case "mid":
                case "k0.6":
                case "0.6":
                case "b":
                    config = Mid;
                    return true;
                case "high":
                case "k1.0":
                case "1.0":
                case "1":
                case "c":
                    config = High;
                    return true;
                default:
                    return false;
            }
        }
    }
}
