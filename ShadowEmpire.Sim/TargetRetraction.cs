using System.Collections.Generic;

namespace ShadowEmpire.Sim
{
    /// <summary>
    /// 目标撤回触发（**ADR-0019 D2 逐字落地** · 5 类）。
    ///
    /// <para>
    /// <b>归属</b>：本枚举是**机制维度**（"目标为什么不再有效"的抽象分类，不含任何
    /// 势力名 / 人名 / 剧本数值）→ 依 `ADR-0003 D1.1 v0.2.1 判据细化` **允许留引擎**。
    /// **判定本身**（"甲现在到底算不算有效"）由游戏层给出，见 <see cref="ITargetStateProvider"/>。
    /// </para>
    /// </summary>
    public enum RetractionTrigger
    {
        /// <summary>0 · 目标**仍然有效**（不撤回）。其余值均为"无效"的具体成因。</summary>
        None = 0,

        /// <summary>1 · 目标死亡（**完全自动**撤回）。</summary>
        TargetDeath = 1,

        /// <summary>2 · 目标被驱逐（**玩家选择**：Aborted / Partial / Retargeted）。</summary>
        TargetExpelled = 2,

        /// <summary>3 · 目标出走（**玩家选择**）。</summary>
        TargetFled = 3,

        /// <summary>4 · 目标完全消失（**完全自动**撤回）。</summary>
        TargetDisappeared = 4,

        /// <summary>5 · 决策前提条件失效（**完全自动**撤回）。</summary>
        PrerequisiteInvalid = 5,
    }

    /// <summary>
    /// **目标状态**契约 —— 用户 2026-09-25 拍板：「**这是实际游戏必须返回的**，如目标有效/无效」。
    ///
    /// <para>
    /// <b>为什么必须由游戏层返回</b>：与 <see cref="IImpactResolver"/> 同源 ——
    /// "甲还算不算有效目标"要读游戏的实体状态（谁死了、谁出走了、谁被驱逐了），
    /// 引擎对这些**零知识**。引擎只负责：拿这个答案 → 走 ADR-0019 的处理分支 → 留痕。
    /// </para>
    ///
    /// <para>
    /// <b>⚠️ 三条边界（用户口述的承重墙）</b>：
    /// </para>
    /// <list type="number">
    ///   <item><b>无效 → "实际事件"无效</b>：目标无效时，后继对该目标的**实际事件**不得发生
    ///         （见 ADR-0019 D4 的 Aborted 分支）。</item>
    ///   <item><b>但消息可以传</b>：本契约**只**作用于"实际事件"的落地判定，
    ///         **不得**被 <see cref="MessageBus"/> 用来阻断投递 —— 目标死了，
    ///         关于他的消息（含假消息）照样传。两者**零耦合**。</item>
    ///   <item><b>不得用真值校正消息</b>：玩家散布"甲已离开海外"这类**假消息**时，
    ///         世界真值不变（本契约照旧返回 <see cref="RetractionTrigger.None"/>）——
    ///         假消息只是让**接收者相信**，不改世界（公理 2 + P1 的机械形态）。</item>
    /// </list>
    ///
    /// <para>
    /// <b>纪律</b>：引擎不得 <c>new</c> 任何具体实现，也不提供默认实现 ——
    /// 不注入 = 编译不过（承 <see cref="IImpactResolver"/> 同款接缝纪律）。
    /// </para>
    /// </summary>
    public interface ITargetStateProvider
    {
        /// <summary>
        /// 返回该目标的状态：<see cref="RetractionTrigger.None"/> = **有效**（照常执行）；
        /// 其余值 = **无效**，并给出成因（决定走自动撤回还是交玩家选择）。
        /// </summary>
        RetractionTrigger EvaluateTarget(TargetRef target);
    }

    /// <summary>
    /// ADR-0019 D4 的分支语义（**机制** · 属引擎）：把 5 类触发归到两条路径上。
    ///
    /// <code>
    ///   Death / Disappeared / PrerequisiteInvalid  → 完全自动撤回（Aborted）
    ///   Expelled / Fled                            → 玩家选择（Aborted / Partial / Retargeted）
    ///   None                                       → 照常执行（Executed）
    /// </code>
    /// </summary>
    public static class RetractionPolicy
    {
        /// <summary>完全自动撤回（无需征求玩家）。</summary>
        public static bool IsAutomatic(RetractionTrigger trigger)
        {
            return trigger == RetractionTrigger.TargetDeath
                || trigger == RetractionTrigger.TargetDisappeared
                || trigger == RetractionTrigger.PrerequisiteInvalid;
        }

        /// <summary>
        /// 需要征求玩家意见（"人都跑了/被赶走了，还杀不杀"）。
        ///
        /// <para>
        /// <b>⚠️ 本批次范围</b>：引擎只把计划**挂起**并交给玩家作答
        /// （撤回 = Aborted · 同意 = 继续原计划）。ADR-0019 D4 的
        /// <b>Partial（部分调整）/ Retargeted（重新定向）两条出口尚未实现</b>
        /// —— 它们需要新状态位 + 交互流程，登记为待补。
        /// </para>
        /// </summary>
        public static bool RequiresPlayerChoice(RetractionTrigger trigger)
        {
            return trigger == RetractionTrigger.TargetExpelled
                || trigger == RetractionTrigger.TargetFled;
        }

        /// <summary>
        /// 目标的**撤回判定作用面**：只有**首要目标**（<see cref="TargetRole.Primary"/>）
        /// 被消灭才构成撤回理由。
        ///
        /// <para>
        /// 依据：ADR-0019 D1「每个决策只有一个目标（不能多目标），简化撤回判定」；
        /// 而 <see cref="TargetRole.Bystander"/> 的语义本就是"只被投递、不受直接效果"
        /// （ADR-0008 D5），故旁观者死亡**不**使决策失效。
        /// </para>
        /// </summary>
        public static bool IsRetractionScope(TargetRole role)
        {
            return role == TargetRole.Primary;
        }

        /// <summary>
        /// 决议的**撤回触发**（ADR-0019 D6 的"检查点"共用）。
        /// 按 <paramref name="targets"/> 的**列表序**取第一个无效的首要目标 ——
        /// 列表序即策划声明序，稳定且不依赖集合插入序（承 ADR-0006 D8）。
        ///
        /// <para>
        /// <b>🗓️ 2026-09-25 · T50 前半（用户拍板 B）：复合目标**任一方失效即失效**（对称）。</b>
        /// 对称性由**本方法**保证 —— 引擎对复合目标**两方都问一遍 provider**。
        /// </para>
        ///
        /// <para>
        /// <b>为什么对称性必须在这里、而不是在各 provider 里</b>：它是
        /// 「**复合目标**」这个概念的属性。若交给 provider，则**每个实现都得自己记得看两方** ——
        /// 实测正是这么漏的（首版只看第一方 → 甲死会挡、某人死不挡）。
        /// 把不变量放在**概念的引入者**这一侧，provider 就只需回答"**这一个主体现在有效吗**"，
        /// 语义单一、不可能漏。承本项目一贯做法：**让错误写法做不到**。
        /// </para>
        /// </summary>
        public static TargetRetraction Evaluate(
            IList<TargetRef> targets, ITargetStateProvider provider)
        {
            if (targets == null || provider == null) return TargetRetraction.Valid();

            for (int i = 0; i < targets.Count; i++)
            {
                var t = targets[i];
                if (t == null) continue;
                if (!IsRetractionScope(t.Role)) continue;

                // 第一方
                var trigger = provider.EvaluateTarget(t);
                string failedId = t.Id;
                RefKind failedKind = t.Kind;

                // 第二方（复合目标 · 对称：任一方失效即失效）
                if (trigger == RetractionTrigger.None && t.IsComposite)
                {
                    trigger = provider.EvaluateTarget(SecondPartyAsSingle(t));
                    failedId = t.SecondaryId;
                    failedKind = t.SecondaryKind;
                }

                if (trigger == RetractionTrigger.None) continue;

                return new TargetRetraction
                {
                    Trigger = trigger,
                    TargetId = failedId,
                    TargetKind = failedKind,
                };
            }

            return TargetRetraction.Valid();
        }

        /// <summary>把复合目标的第二方单独包成一个 ref，好让 provider 按单一语义回答。</summary>
        private static TargetRef SecondPartyAsSingle(TargetRef t)
        {
            return new TargetRef(t.SecondaryKind, t.SecondaryId, t.Role, t.Weight);
        }
    }

    /// <summary>一次目标状态判定的结果（供留痕与归因 · P4）。</summary>
    public sealed class TargetRetraction
    {
        /// <summary>判定有效（<see cref="RetractionTrigger.None"/>）。每次新建，避免共享可变实例。</summary>
        public static TargetRetraction Valid()
        {
            return new TargetRetraction { Trigger = RetractionTrigger.None };
        }

        public RetractionTrigger Trigger { get; set; }
        public string TargetId { get; set; }
        public RefKind TargetKind { get; set; }

        public bool IsValid { get { return Trigger == RetractionTrigger.None; } }

        /// <summary>人类可读（进世界史与 ClosedBy · 使"为何没发生"可归因）。</summary>
        public override string ToString()
        {
            if (IsValid) return "目标有效";
            return "目标无效（" + Trigger + " · " + TargetKind + ":" + TargetId + "）";
        }
    }
}
