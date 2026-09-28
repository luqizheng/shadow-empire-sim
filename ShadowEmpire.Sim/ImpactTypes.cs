using System.Collections.Generic;

namespace ShadowEmpire.Sim
{
    /// <summary>
    /// Phase 3 stub (R-01): explicit target nation (was parsed from Description string).
    /// Phase 3 stub: Source is still recorded but not differentiated (planned for later).
    /// </summary>
    public class ImpactEvent
    {
        /// <summary>
        /// 冲击类型（接缝协议字段）。
        ///
        /// <para>
        /// 原本为引擎侧枚举（9 档事件分类），该枚举已随「公共面纯化」迁出引擎
        /// （属游戏内容），字段类型改为 <c>int</c>（枚举序数值），
        /// 与 <see cref="ImpactResult.Type"/> 同款接缝改造。
        /// </para>
        ///
        /// <para>
        /// <b>引擎对 <c>Type</c> 的取值零知识</b>：它只把数值原样回显到
        /// <see cref="WorldHistory"/> 的事件键上，不解释、不校验、不分支。
        /// 每个数值对应什么事件，由调用方在自己的代码里定义。
        /// </para>
        /// </summary>
        public int Type { get; set; }

        /// <summary>
        /// 目标派系倾向标签（接缝协议字段）。
        ///
        /// <para>
        /// <b>2026-XX 评审</b>：原本字段类型为 <c>FactionType</c>（鹰/鸽 2 档），
        /// 该枚举已随「公共面纯化」迁出引擎（属游戏内容）。
        /// sim 引擎侧不再持有，字段类型改为 <c>int</c>（枚举序数值）：
        /// <c>0 = Hawk</c> / <c>1 = Dove</c>，由 policy 端实现做类型转换。
        /// sim 引擎本身不消费此字段（仅数据形状持有）。
        /// </para>
        /// </summary>
        public int TargetFaction { get; set; }

        public string TargetNationId { get; set; } = "";   // [R-01] was: parsed from Description
        public float Intensity { get; set; } = 100f;
        public EventSource Source { get; set; } = EventSource.Player;
        public int TickNumber { get; set; }
        public string Description { get; set; }   // kept for human-readable logging only
    }

    /// <summary>
    /// 一次字段变化（接缝数据形状）。
    ///
    /// <para>
    /// <b>字段名由调用方自定</b>：<see cref="Field"/> 只是调用方状态对象上的
    /// 一个属性名。引擎把它拼成 <c>势力名.字段名</c> 的事实路径写进世界史，
    /// 但**不解释、不校验、不分支**——换一套词汇引擎照跑。
    /// </para>
    ///
    /// <para>
    /// 取值用 <c>float</c> 而非 <c>double</c>：世界史事实以 f32 位模式存储
    /// （见 <c>ImpactPipeline.AppendState</c>），保持同精度可避免二次舍入。
    /// </para>
    /// </summary>
    public struct FieldChange
    {
        /// <summary>调用方自定义的字段名。</summary>
        public string Field { get; set; }

        /// <summary>结算前的取值。</summary>
        public float Before { get; set; }

        /// <summary>结算后的取值（写进世界史的就是这个）。</summary>
        public float After { get; set; }

        /// <summary>
        /// 可选的展示文本。为 <c>null</c> 时，引擎按 <c>"前 -&gt; 后"</c> 自行格式化。
        /// 需要特殊格式（如带单位、带符号）时由调用方给定。
        /// </summary>
        public string Text { get; set; }

        public FieldChange(string field, float before, float after, string text = null)
        {
            Field = field;
            Before = before;
            After = after;
            Text = text;
        }

        /// <summary>是否发生了实际变化。未变化时引擎不写事实。</summary>
        public bool Changed => Before != After;
    }

    /// <summary>
    /// 一次冲击的结算结果（接缝数据形状）。
    ///
    /// <para>
    /// <b>2026-09 · 通用化</b>：原类持有 14 个具名字段
    /// （<c>PrevHawk</c> / <c>NewDove</c> / <c>VacHawkGain</c> / <c>FengSheng</c> /
    /// <c>PhysicalLoss</c> / <c>DeltaHawk</c> / <c>PrevTendency</c> …），
    /// 编码的是某一款游戏的"鹰/鸽二元党派 + 封圣 + 继位空位"政治模型。
    /// 更糟的是 <c>WorldTick</c> 与 <c>ImpactPipeline</c> 把这些字段名
    /// **硬编码成世界史事实键**（<c>hawk</c> / <c>dove</c> / <c>tendency</c> /
    /// <c>fengsheng</c> / <c>physical_loss</c>）——那意味着任何游戏接进来，
    /// 它的 append-only 世界史里都会出现这些不属于该世界的行。
    /// </para>
    ///
    /// <para>
    /// 现改为：变化以 <see cref="Changes"/> 承载，<b>键完全由调用方定义</b>；
    /// 引擎只负责"按键写事实 + 按键写历史行"，不产生任何预设词汇。
    /// </para>
    /// </summary>
    public class ImpactResult
    {
        /// <summary>承受本次冲击的主体 id（仅用作事实路径前缀，引擎不解释其含义）。</summary>
        public string NationName { get; set; }

        /// <summary>
        /// 本次冲击造成的字段变化。键由调用方定义；未变化（<c>Before == After</c>）
        /// 的项不会写进世界史。
        /// </summary>
        public IReadOnlyList<FieldChange> Changes { get; set; } = new FieldChange[0];

        /// <summary>
        /// 判定语：本次冲击为何成功/失败的一句话说明。
        /// <c>ImpactPipeline</c> 把它作为 <c>ActionResolvedFact.Reason</c> 写入——
        /// 这是引擎唯一真正需要知道的概念（动作成败的理由）。
        /// </summary>
        public string Verdict { get; set; }

        /// <summary>
        /// 冲击类型回写（接缝协议字段）。与 <see cref="ImpactEvent.Type"/> 同款
        /// <c>int</c> 改造，引擎原样透传，不解释取值。
        /// </summary>
        public int Type { get; set; }

        /// <summary>
        /// 调用方自定义的形态标签（纯字符串，非空时入史）。
        /// 引擎不知道、也不关心它的取值域。
        /// </summary>
        public string Prototype { get; set; }

        /// <summary>
        /// 调用方自定义的结果标签（纯字符串，非空时入史）。
        /// </summary>
        public string Outcome { get; set; }
    }
}