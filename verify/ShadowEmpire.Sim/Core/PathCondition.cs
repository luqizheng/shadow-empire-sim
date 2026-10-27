using System;
using System.Collections.Generic;
using System.Globalization;

namespace ShadowEmpire.Sim
{
    // ============================================================================
    // PathCondition · 存量路径式条件的兼容适配器（2026-09-21 重构）
    //
    // 定位：**唯一**认识路径字符串语法的数据类。
    //   * 条件语义层（ICondition）不认识路径
    //   * 查询层（WorldContext）不认识路径
    //   * 只有 PathResolver + PathCondition 认识
    //
    // 存在理由：sim/data/ 里的 seed / 剧本、以及既有场景测试，
    //   都以 "entities.<id>.<field>" 字符串形式写条件。
    //   把它们全部改成代码构造不现实，且未来的数据驱动剧本仍需要。
    //
    // 反设计警告：
    //   新写的条件**不必**用 PathCondition。需要新语义时，
    //   直接实现 ICondition 并在 WorldContext 上加一个查询方法即可——
    //   这不是"绕过 PathCondition"，而是推荐路径。
    // ============================================================================

    /// <summary>
    /// 路径式条件（原 Condition 数据类 · 2026-09-21 接口化改造）。
    ///
    /// 保留原名以兼容 JSON 反序列化与既有测试；行为等价于重构前的
    /// Condition + ConditionEvaluator.EvaluateSingle 组合。
    /// </summary>
    public class PathCondition : ICondition, IConditionDetail
    {
        /// <summary>条件 id（供 evidence 引用）。</summary>
        public string Id { get; set; }

        /// <summary>
        /// 世界状态路径。语法：
        ///   "tick"
        ///   "entities.&lt;entityId&gt;.&lt;fieldName&gt;"
        ///   "entities.&lt;entityId&gt;.exists" / "entities.&lt;entityId&gt;.alive"
        ///
        /// 具体势力名与人物 id 由游戏层提供，引擎不内置任何具体标识符。
        /// </summary>
        public string SubjectPath { get; set; }

        public ConditionOp Op { get; set; }

        /// <summary>比较值（数组以支持 In / NotIn）。</summary>
        public List<double> Operand { get; set; } = new List<double>();

        /// <summary>人类可读说明（供 UI 展示，不参与计算）。</summary>
        public string Note { get; set; }

        public PathCondition() { }

        public PathCondition(string id, string subjectPath, ConditionOp op, params double[] operand)
        {
            Id = id;
            SubjectPath = subjectPath;
            Op = op;
            Operand = new List<double>(operand ?? new double[0]);
        }

        // ---- ICondition ----

        /// <summary>
        /// 人类可读描述。优先用 Note（策划写的说明更贴近语义），
        /// 否则回退到"路径 + 算子 + 操作数"的机械描述。
        /// </summary>
        public string Describe()
        {
            if (!string.IsNullOrEmpty(Note)) return Note;
            return (SubjectPath ?? "<null>") + " " + PathResolver.OpSymbol(Op) + " " + DescribeOperand();
        }

        /// <summary>
        /// 求值。语法/路径无法解析 → false（与重构前行为一致）。
        /// 需要区分"读不到"与"不满足"的调用方，用 EvaluateDetail。
        /// </summary>
        public bool IsMatch(WorldContext ctx)
        {
            return EvaluateDetail(ctx).Status == ConditionStatus.Match;
        }

        // ---- IConditionDetail ----

        /// <summary>
        /// 带三态的求值。Unknown = 路径不可解析（势力不存在 / 字段名未知 /
        /// 实体未登记），上层据此判定结构性破坏。
        /// </summary>
        public ConditionVerdict EvaluateDetail(WorldContext ctx)
        {
            if (ctx == null) return ConditionVerdict.Unknown("<null context>");

            double actual;
            if (!PathResolver.TryResolve(SubjectPath, ctx, out actual))
            {
                return ConditionVerdict.Unknown("<无法读取: " + (SubjectPath ?? "<null>") + ">");
            }

            bool ok = PathResolver.Compare(actual, Op, Operand);
            if (ok) return ConditionVerdict.Match();

            return ConditionVerdict.Mismatch(
                actual.ToString("G6", CultureInfo.InvariantCulture),
                DescribeOperandWithOp());
        }

        private string DescribeOperand()
        {
            var ops = Operand ?? new List<double>();
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < ops.Count; i++)
            {
                if (i > 0) sb.Append(", ");
                sb.Append(ops[i].ToString("G6", CultureInfo.InvariantCulture));
            }
            return sb.ToString();
        }

        private string DescribeOperandWithOp()
        {
            return PathResolver.OpSymbol(Op) + " " + DescribeOperand();
        }

        public PathCondition Clone()
        {
            return new PathCondition
            {
                Id = Id,
                SubjectPath = SubjectPath,
                Op = Op,
                Note = Note,
                Operand = new List<double>(Operand ?? new List<double>()),
            };
        }

        /// <summary>
        /// 深拷贝（ICondition 视图）。供 ConditionSet.Clone 统一调用，
        /// 避免调用方为每种条件类型写 switch。
        /// </summary>
        public static ICondition CloneCondition(ICondition c)
        {
            if (c == null) return null;

            var pc = c as PathCondition;
            if (pc != null) return pc.Clone();

            // 组合器与自定义实现：走 IClonableCondition 协议
            var cc = c as IClonableCondition;
            if (cc != null) return cc.CloneCondition();

            // 无克隆协议的实现：按不可变对象处理，共享引用
            // （组合器若持有可变状态，应实现 IClonableCondition）
            return c;
        }
    }

    /// <summary>
    /// 可克隆条件协议（2026-09-21 新增）。
    ///
    /// ConditionSet.Clone 需要深拷贝条件列表，但 ICondition 本身
    /// 不强制 Clone（用户要求接口最小化）。需要深拷贝的实现可选实现本接口。
    /// </summary>
    public interface IClonableCondition
    {
        ICondition CloneCondition();
    }

    /// <summary>
    /// 路径解析器（2026-09-21 新增）。
    ///
    /// **全代码库唯一**认识 "entities.x.y" 这种路径语法的地方。
    /// 职责 = 把路径字符串翻译成 WorldContext 的强类型查询调用。
    ///
    /// 分层意义：路径知识集中一处，将来若要改路径语法或加路径别名，
    /// 只改这里；ICondition 实现与 WorldContext 都不受影响。
    /// </summary>
    public static class PathResolver
    {
        /// <summary>
        /// 解析路径并读取数值。
        /// 返回 false = 路径不可解析（势力/实体/字段不存在）。
        /// </summary>
        public static bool TryResolve(string subjectPath, WorldContext ctx, out double value)
        {
            value = 0.0;
            if (string.IsNullOrEmpty(subjectPath) || ctx == null) return false;

            var parts = subjectPath.Split('.');

            // 单段：全局量
            if (parts.Length == 1)
            {
                switch (parts[0])
                {
                    case "tick":
                        value = ctx.Tick;
                        return true;
                    default:
                        return false;
                }
            }

            // entities.<entityId>.exists / .alive —— 伪字段，**必须先判**
            //
            // 变更留痕：此前本块与下面的实体字段块守卫完全相同
            // （parts.Length == 3 && parts[0] == "entities"），实体字段块先行 return，
            // 于是本块恒不执行 —— "entities.x.exists" 会落到 TryGetEntityValue("x","exists")
            // → 反射找不到名为 exists 的属性 → false → ConditionStatus.Unknown
            // → 计划被判 Cancelled。文档化的伪字段语法静默失效。
            // 修法：把伪字段判定提到实体字段判定之前，而不是改守卫条件
            // （改守卫会让"字段真叫 exists"的调用方行为不可预期）。
            if (parts.Length == 3 && parts[0] == "entities")
            {
                if (parts[2] == EntityField.Exists)
                {
                    value = ctx.Exists(parts[1]) ? 1.0 : 0.0;
                    return true;
                }
                if (parts[2] == EntityField.Alive)
                {
                    value = ctx.IsAlive(parts[1]) ? 1.0 : 0.0;
                    return true;
                }
            }

            // entities.<entityId>.<field>
            if (parts.Length == 3 && parts[0] == "entities")
            {
                return ctx.TryGetEntityValue(parts[1], parts[2], out value);
            }

            return false;
        }

        /// <summary>
        /// 数值比较（原 ConditionEvaluator.Compare · 2026-09-21 迁入）。
        ///
        /// 反设计警告：**不要往这里加新算子**来表达新语义。
        /// 需要"字符串相等""集合包含""区间"等语义时，
        /// 写新的 ICondition 实现 —— 这才叫扩写可能性。
        /// </summary>
        public static bool Compare(double actual, ConditionOp op, List<double> operand)
        {
            var ops = operand ?? new List<double>();

            switch (op)
            {
                case ConditionOp.Gte:
                    return ops.Count > 0 && actual >= ops[0];

                case ConditionOp.Lte:
                    return ops.Count > 0 && actual <= ops[0];

                case ConditionOp.Eq:
                    return ops.Count > 0 && Math.Abs(actual - ops[0]) < 1e-9;

                case ConditionOp.Neq:
                    return ops.Count > 0 && Math.Abs(actual - ops[0]) >= 1e-9;

                case ConditionOp.In:
                    for (int i = 0; i < ops.Count; i++)
                    {
                        if (Math.Abs(actual - ops[i]) < 1e-9) return true;
                    }
                    return false;

                case ConditionOp.NotIn:
                    for (int i = 0; i < ops.Count; i++)
                    {
                        if (Math.Abs(actual - ops[i]) < 1e-9) return false;
                    }
                    return true;

                default:
                    return false;
            }
        }

        /// <summary>算子符号（供证据链人类可读输出）。</summary>
        public static string OpSymbol(ConditionOp op)
        {
            switch (op)
            {
                case ConditionOp.Gte: return ">=";
                case ConditionOp.Lte: return "<=";
                case ConditionOp.Eq: return "==";
                case ConditionOp.Neq: return "!=";
                case ConditionOp.In: return "IN";
                case ConditionOp.NotIn: return "NOT IN";
                default: return "?";
            }
        }
    }
}
