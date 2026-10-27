using System;
using System.Collections.Generic;

namespace ShadowEmpire.Sim
{
    // ============================================================================
    // 条件组合器（2026-09-21 新增 · 替代 BoolExprParser）
    //
    // 为什么废弃字符串表达式解析器（用户裁定 "2. 废弃"）：
    //   * BoolExprParser 只能表达 AND / OR / NOT，表达不了"至少 2 个满足"
    //     这类语义 —— 加需求就得改解析器语法，是扩展性天花板
    //   * 报错信息差（"位置 17 处语法错误"）
    //   * 组合器是纯 C# 对象：可嵌套、可单测、IDE 可跳转、编译期可查错
    //
    // 兼容性：ConditionSet.Mode = Custom 与 CustomExpression 字段保留，
    //   旧 JSON 仍可反序列化不报错。Custom 分支的求值改为
    //   "若 Conditions 中有组合器则用它；否则退化为 All"。
    // ============================================================================

    /// <summary>
    /// 组合器基类：持有一组子条件，提供统一的 Describe 与克隆。
    /// </summary>
    public abstract class CompositeCondition : ICondition, IClonableCondition, IConditionDetail
    {
        /// <summary>子条件列表（求值顺序 = 数组序，不得重排）。</summary>
        public List<ICondition> Children { get; set; } = new List<ICondition>();

        public string Id { get; set; }

        /// <summary>人类可读的操作名（AND / OR / NOT）。</summary>
        protected abstract string OperatorName { get; }

        public virtual string Describe()
        {
            var sb = new System.Text.StringBuilder();
            sb.Append('(');
            for (int i = 0; i < Children.Count; i++)
            {
                if (i > 0) sb.Append(' ').Append(OperatorName).Append(' ');
                sb.Append(Children[i] == null ? "<null>" : Children[i].Describe());
            }
            sb.Append(')');
            return sb.ToString();
        }

        public abstract bool IsMatch(WorldContext ctx);

        public abstract ConditionVerdict EvaluateDetail(WorldContext ctx);

        protected void RequireChildren()
        {
            if (Children == null) Children = new List<ICondition>();
        }

        public abstract ICondition CloneCondition();

        /// <summary>深拷贝子条件（统一走 PathCondition.CloneCondition 分派）。</summary>
        protected void CloneChildrenInto(CompositeCondition target)
        {
            target.Id = Id;
            target.Children = new List<ICondition>();
            if (Children != null)
            {
                for (int i = 0; i < Children.Count; i++)
                {
                    target.Children.Add(PathCondition.CloneCondition(Children[i]));
                }
            }
        }

        public CompositeCondition() { }

        protected CompositeCondition(string id, params ICondition[] children)
        {
            Id = id;
            Children = new List<ICondition>(children ?? new ICondition[0]);
        }

        /// <summary>
        /// 三态汇总：任一子条件返回 Unknown 且其余均未决定性满足 →
        /// 整体 Unknown（结构性破坏向上传播）。
        ///
        /// 规则（保守）：
        ///   * AllOf  —— 任一 Unknown 且无 Mismatch → Unknown；
        ///               有 Mismatch → Mismatch（已确定失败）
        ///   * AnyOf  —— 任一 Match → Match；
        ///               全 Mismatch → Mismatch；否则（有 Unknown） → Unknown
        /// </summary>
        protected static ConditionVerdict CombineUnknown(ConditionStatus aggregate, bool sawUnknown)
        {
            if (!sawUnknown) return new ConditionVerdict { Status = aggregate };
            return ConditionVerdict.Unknown("<子条件无法判定>");
        }
    }

    /// <summary>
    /// 全部满足（AND）。短路：遇 Mismatch 停。
    /// 语义等价于原 ConditionMode.All。
    /// </summary>
    public class AllOf : CompositeCondition
    {
        protected override string OperatorName { get { return "AND"; } }

        public AllOf() { }

        public AllOf(params ICondition[] children) : base(null, children) { }

        public AllOf(string id, params ICondition[] children) : base(id, children) { }

        public override bool IsMatch(WorldContext ctx)
        {
            return EvaluateDetail(ctx).Status == ConditionStatus.Match;
        }

        public override ConditionVerdict EvaluateDetail(WorldContext ctx)
        {
            RequireChildren();

            bool sawUnknown = false;
            for (int i = 0; i < Children.Count; i++)
            {
                var child = Children[i];
                if (child == null) continue;

                var v = EvaluateChild(child, ctx);
                if (v.Status == ConditionStatus.Mismatch) return v;   // 短路
                if (v.Status == ConditionStatus.Unknown) sawUnknown = true;
            }

            return CombineUnknown(ConditionStatus.Match, sawUnknown);
        }

        internal static ConditionVerdict EvaluateChild(ICondition child, WorldContext ctx)
        {
            var detail = child as IConditionDetail;
            if (detail != null) return detail.EvaluateDetail(ctx);

            // 只有 bool 的实现：Unknown 无从表达，按 Match/Mismatch 处理
            return child.IsMatch(ctx)
                ? ConditionVerdict.Match()
                : ConditionVerdict.Mismatch("<不可判定细节>", child.Describe());
        }

        public override ICondition CloneCondition()
        {
            var c = new AllOf();
            CloneChildrenInto(c);
            return c;
        }
    }

    /// <summary>
    /// 任一满足（OR）。短路：遇 Match 停。
    /// 语义等价于原 ConditionMode.Any。
    /// </summary>
    public class AnyOf : CompositeCondition
    {
        protected override string OperatorName { get { return "OR"; } }

        public AnyOf() { }

        public AnyOf(params ICondition[] children) : base(null, children) { }

        public AnyOf(string id, params ICondition[] children) : base(id, children) { }

        public override bool IsMatch(WorldContext ctx)
        {
            return EvaluateDetail(ctx).Status == ConditionStatus.Match;
        }

        public override ConditionVerdict EvaluateDetail(WorldContext ctx)
        {
            RequireChildren();

            bool sawUnknown = false;
            for (int i = 0; i < Children.Count; i++)
            {
                var child = Children[i];
                if (child == null) continue;

                var v = AllOf.EvaluateChild(child, ctx);
                if (v.Status == ConditionStatus.Match) return v;      // 短路
                if (v.Status == ConditionStatus.Unknown) sawUnknown = true;
            }

            if (sawUnknown) return ConditionVerdict.Unknown("<任一子条件无法判定>");
            return ConditionVerdict.Mismatch("<全部子条件均不满足>", Describe());
        }

        public override ICondition CloneCondition()
        {
            var c = new AnyOf();
            CloneChildrenInto(c);
            return c;
        }
    }

    /// <summary>
    /// 取反（NOT）。持有一个子条件。
    /// 语义等价于原表达式里的 NOT。
    /// </summary>
    public class Not : CompositeCondition
    {
        protected override string OperatorName { get { return "NOT"; } }

        public Not() { }

        public Not(ICondition child) { Children = new List<ICondition> { child }; }

        public Not(string id, ICondition child) : base(id, child) { }

        public override string Describe()
        {
            var c = Children != null && Children.Count > 0 ? Children[0] : null;
            return "NOT " + (c == null ? "<null>" : c.Describe());
        }

        public override bool IsMatch(WorldContext ctx)
        {
            return EvaluateDetail(ctx).Status == ConditionStatus.Match;
        }

        public override ConditionVerdict EvaluateDetail(WorldContext ctx)
        {
            RequireChildren();
            if (Children.Count == 0) return ConditionVerdict.Unknown("<NOT 无子条件>");

            var v = AllOf.EvaluateChild(Children[0], ctx);

            switch (v.Status)
            {
                case ConditionStatus.Match:
                    return ConditionVerdict.Mismatch("满足", "不满足");
                case ConditionStatus.Mismatch:
                    return ConditionVerdict.Match();
                default:
                    // 子条件 Unknown → 取反仍 Unknown（不得把"不知道"变成"知道")
                    return ConditionVerdict.Unknown("<子条件无法判定，取反亦无法判定>");
            }
        }

        public override ICondition CloneCondition()
        {
            var c = new Not();
            CloneChildrenInto(c);
            return c;
        }
    }
}
