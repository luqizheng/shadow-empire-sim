using System;
using System.Collections.Generic;
using System.Globalization;

namespace ShadowEmpire.Sim
{
    /// <summary>
    /// 条件求值结果（ADR-0008 D6）。
    /// 含证据链，供因果链 UI 与 bug 复现。
    /// </summary>
    public class ConditionResult
    {
        /// <summary>整体是否通过。</summary>
        public bool Passed { get; set; }

        /// <summary>结构性破坏（目标不存在等）→ 上层应判 Cancelled 而非 Waiting。</summary>
        public bool StructurallyBroken { get; set; }

        /// <summary>导致失败/破坏的条件 id。</summary>
        public string FailedConditionId { get; set; }

        /// <summary>失败时的实际值（人类可读）。</summary>
        public string ActualValue { get; set; }

        /// <summary>失败条件的期望值（人类可读）。</summary>
        public string ExpectedValue { get; set; }

        /// <summary>逐条条件的结果（供 UI 展开）。</summary>
        public List<ConditionTrace> Traces { get; set; } = new List<ConditionTrace>();

        public ConditionEvidence ToEvidence()
        {
            return new ConditionEvidence
            {
                ConditionId = FailedConditionId,
                Expected = ExpectedValue,
                Actual = ActualValue,
            };
        }
    }

    /// <summary>
    /// 单条条件的求值轨迹（2026-09-21 接口化改造）。
    ///
    /// 变更留痕：原 SubjectPath 字段改为 Description。
    ///   原设计假定"条件必然有路径"，接口化后条件可以没有路径
    ///   （组合器、代码条件、未来的情报可见性条件等）。
    ///   改为存 ICondition.Describe() 的输出，语义更普适，
    ///   且对 PathCondition 而言内容仍包含路径信息（不丢诊断能力）。
    /// </summary>
    public class ConditionTrace
    {
        public string ConditionId { get; set; }

        /// <summary>
        /// 条件的人类可读描述（ICondition.Describe() 的输出）。
        /// 对 PathCondition 而言即"路径 + 算子 + 操作数"。
        /// </summary>
        public string Description { get; set; }

        /// <summary>是否可判定（false = Unknown / 结构性破坏）。</summary>
        public bool Resolved { get; set; }

        /// <summary>
        /// 数值型实际值。非数值条件（如纯布尔组合器）保持 NaN——
        /// 这类条件的证据走 ActualText 字段。
        /// </summary>
        public double Actual { get; set; } = double.NaN;

        /// <summary>实际值的人类可读形式（非数值条件用）。</summary>
        public string ActualText { get; set; }

        public bool Passed { get; set; }

        public string Note { get; set; }
    }

    /// <summary>
    /// 条件求值器（ADR-0008 D6 · 2026-09-21 接口化重构）。
    ///
    /// 变更概要：
    ///   * 依赖从 IWorldStateReader 改为 WorldContext
    ///   * 条件从数据类 Condition 改为接口 ICondition
    ///   * Custom 模式的字符串表达式解析（BoolExprParser）已废弃，
    ///     改由组合器（AllOf / AnyOf / Not）表达
    ///
    /// 求值纪律（硬约束，不得因重构而放松）：
    ///   1. 纯函数：无副作用
    ///   2. 不消耗 PRNG（确定性 · ADR-0001）
    ///   3. 短路求值：All 遇 false 停 / Any 遇 true 停
    ///   4. 求值顺序 = conditions 数组序
    ///   5. 公理 2：求值不得引入玩家未探知的信息（实现方负责）
    /// </summary>
    public class ConditionEvaluator
    {
        private readonly WorldContext _ctx;

        public ConditionEvaluator(WorldContext ctx)
        {
            _ctx = ctx ?? throw new ArgumentNullException(nameof(ctx));
        }

        /// <summary>当前查询上下文（供上层复用，只读语义）。</summary>
        public WorldContext Context { get { return _ctx; } }

        /// <summary>
        /// 求值条件集。纯函数，可重复调用得到相同结果（同一世界状态下）。
        /// </summary>
        public ConditionResult Evaluate(ConditionSet set)
        {
            var result = new ConditionResult { Passed = true };

            if (set == null) return result;

            // 无普通条件 + 无特殊条件 = 恒真
            var conditions = set.Conditions ?? new List<ICondition>();
            if (conditions.Count == 0 && set.VoteReq == null && set.PlayerReq == null)
            {
                return result;
            }

            // 特殊条件先判（投票与玩家确认的代价高于状态读取）
            if (set.VoteReq != null && set.VoteReq.VoteOnResolve)
            {
                var voteOk = _ctx.HasPassedVote(set.VoteReq);
                if (!voteOk)
                {
                    result.Passed = false;
                    result.FailedConditionId = "__vote__";
                    result.ExpectedValue = ">= " + set.VoteReq.PassingThreshold + " / " + set.VoteReq.TotalVotes;
                    result.ActualValue = "投票未通过";
                    return result;
                }
            }

            if (set.PlayerReq != null)
            {
                var confirmed = _ctx.HasPlayerConfirmation(set.PlayerReq);
                if (!confirmed)
                {
                    result.Passed = false;
                    result.FailedConditionId = "__player_confirm__";
                    result.ExpectedValue = "玩家确认";
                    result.ActualValue = confirmed ? "已确认" : "未确认";
                    return result;
                }
            }

            switch (set.Mode)
            {
                case ConditionMode.Any:
                    return EvaluateAny(conditions, result);

                case ConditionMode.Custom:
                    return EvaluateCustom(conditions, result);

                case ConditionMode.All:
                default:
                    return EvaluateAll(conditions, result);
            }
        }

        private ConditionResult EvaluateAll(List<ICondition> conditions, ConditionResult result)
        {
            // 短路：遇 false 停
            for (int i = 0; i < conditions.Count; i++)
            {
                var c = conditions[i];
                var trace = EvaluateSingle(c);
                result.Traces.Add(trace);

                if (!trace.Resolved)
                {
                    // 无法判定 = 结构性破坏（如目标 NPC 已不存在 / 情报未探知）
                    result.Passed = false;
                    result.StructurallyBroken = true;
                    result.FailedConditionId = c == null ? null : c.Id;
                    result.ActualValue = trace.ActualText ?? "<无法判定>";
                    result.ExpectedValue = trace.Description;
                    return result;
                }

                if (!trace.Passed)
                {
                    result.Passed = false;
                    result.FailedConditionId = c == null ? null : c.Id;
                    result.ActualValue = FormatActual(trace);
                    result.ExpectedValue = trace.Description;
                    return result;
                }
            }
            result.Passed = true;
            return result;
        }

        private ConditionResult EvaluateAny(List<ICondition> conditions, ConditionResult result)
        {
            // 短路：遇 true 停
            bool anyResolved = false;

            for (int i = 0; i < conditions.Count; i++)
            {
                var c = conditions[i];
                var trace = EvaluateSingle(c);
                result.Traces.Add(trace);

                if (trace.Resolved)
                {
                    anyResolved = true;
                    if (trace.Passed)
                    {
                        result.Passed = true;
                        return result;
                    }
                }
            }

            result.Passed = false;
            if (!anyResolved)
            {
                result.StructurallyBroken = true;
                result.FailedConditionId = conditions.Count > 0 && conditions[0] != null
                    ? conditions[0].Id : null;
                result.ActualValue = "<全部条件无法判定>";
                result.ExpectedValue = "任一满足";
                return result;
            }

            // 记录第一条失败条件作为证据
            for (int i = 0; i < result.Traces.Count && i < conditions.Count; i++)
            {
                if (result.Traces[i].Resolved && !result.Traces[i].Passed)
                {
                    var c = conditions[i];
                    result.FailedConditionId = c == null ? null : c.Id;
                    result.ActualValue = FormatActual(result.Traces[i]);
                    result.ExpectedValue = result.Traces[i].Description;
                    break;
                }
            }
            return result;
        }

        /// <summary>
        /// 自定义模式（2026-09-21 重构）。
        ///
        /// 变更留痕：
        ///   原实现解析 CustomExpression 字符串（AND/OR/NOT + 条件 id），
        ///   由 BoolExprParser 完成。用户裁定"2. 废弃"——
        ///   理由：表达式解析器只能表达 AND/OR/NOT，加新语义就要改语法，
        ///   且报错信息差。现改由组合器（AllOf / AnyOf / Not）表达。
        ///
        /// 现行为：
        ///   * Custom 模式下，Conditions 列表中**直接放一个组合器**
        ///     （如 new AllOf(new AnyOf(c1, c2), new Not(c3))），
        ///     求值器把它当作一个条件求值。
        ///   * 若列表里没有组合器（旧数据），退化为 All 语义。
        ///   * CustomExpression 字段保留仅为兼容反序列化，**不再参与求值**。
        ///     若检测到非空表达式且无组合器，记一条告警 trace 便于定位旧数据。
        /// </summary>
        private ConditionResult EvaluateCustom(List<ICondition> conditions, ConditionResult result)
        {
            // 情况 1：列表本身就是一个组合器（推荐用法）
            if (conditions.Count == 1)
            {
                var trace = EvaluateSingle(conditions[0]);
                result.Traces.Add(trace);
                result.Passed = trace.Passed;

                if (!trace.Passed)
                {
                    result.StructurallyBroken = !trace.Resolved;
                    result.FailedConditionId = conditions[0] == null ? null : conditions[0].Id;
                    result.ExpectedValue = trace.Description;
                    result.ActualValue = trace.Resolved ? FormatActual(trace) : (trace.ActualText ?? "<无法判定>");
                }
                return result;
            }

            // 情况 2：多个条件 = 隐式 AllOf（组合器未显式包装）
            if (conditions.Count > 1)
            {
                return EvaluateAll(conditions, result);
            }

            // 情况 3：无普通条件（旧数据可能只有 CustomExpression）
            //   表达式解析器已废弃 → 无法求值。保守取 false 并留下清晰证据。
            result.Passed = false;
            result.FailedConditionId = "__custom__";
            result.ExpectedValue = "组合器条件（AllOf / AnyOf / Not）";
            result.ActualValue = "旧式字符串表达式已废弃，请改用组合器构造";
            return result;
        }

        private ConditionTrace EvaluateSingle(ICondition c)
        {
            if (c == null)
            {
                return new ConditionTrace
                {
                    ConditionId = null,
                    Description = "<null condition>",
                    Resolved = false,
                    Passed = false,
                    ActualText = "<null condition>",
                };
            }

            var trace = new ConditionTrace
            {
                ConditionId = c.Id,
                Description = SafeDescribe(c),
            };

            // 优先走可报告细节的实现（PathCondition / 组合器都实现了）
            var detail = c as IConditionDetail;
            if (detail != null)
            {
                var v = detail.EvaluateDetail(_ctx);
                trace.Resolved = v.Status != ConditionStatus.Unknown;
                trace.Passed = v.Status == ConditionStatus.Match;
                trace.ActualText = v.Actual;

                double parsed;
                if (v.Actual != null &&
                    double.TryParse(v.Actual, NumberStyles.Float, CultureInfo.InvariantCulture, out parsed))
                {
                    trace.Actual = parsed;
                }
                return trace;
            }

            // 只实现 ICondition 的：bool 结果，无细节
            // 注意：此路径无法表达 Unknown，Resolved 恒为 true
            trace.Resolved = true;
            trace.Passed = c.IsMatch(_ctx);
            return trace;
        }

        private static string SafeDescribe(ICondition c)
        {
            try
            {
                return c.Describe();
            }
            catch (Exception)
            {
                // Describe 是实现方提供的，不得让其异常破坏求值主流程
                return "<describe failed>";
            }
        }

        private static string FormatActual(ConditionTrace trace)
        {
            if (!double.IsNaN(trace.Actual))
            {
                return trace.Actual.ToString("G6", CultureInfo.InvariantCulture);
            }
            return trace.ActualText ?? "<无实际值>";
        }
    }
}
