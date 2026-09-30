// PromptRenderer.cs · ShadowEmpire.AiFramework
//
// 职责：把 PerceptionView 渲染成 LLM 看得懂的文本，并套上 chat template。
//
// ⚠ 一个必须讲清楚的架构约束 ——
//   引擎的 <c>WorldView.AgentField(agentId, field)</c> 返回的是 <c>PayloadRef</c>，
//   只有 <c>(Schema, ContentId, SizeBytes)</c> 三个字段，**没有数值**。
//   这是引擎的刻意设计（CLAUDE.md：引擎只搬运不解释载荷）。
//   换句话说：**引擎这一侧，LLM 拿不到"兵力 12000"这种真实数值。**
//
//   引擎侧能直接读到的只有三类信息，本类把它们全部渲染出来：
//     1. tick / viewHash / eventCount
//     2. ObservedFrom —— 本 tick 发来消息的发件人 id 列表（已去重稳定序）
//     3. Relation(a, b).Kind —— 主体两两关系（字符串，如 "hostile" / "allied"）
//
//   要把真实数值喂给 LLM，游戏开发者必须实现 <see cref="IAgentStateProbe"/>
//   自己去他们自己的领域状态里读。这不是本库的缺陷，是引擎边界的必然结果 ——
//   但如果不讲清楚，开发者会以为"接上 LLM 就自动懂局势了"，那是错的。
//
// 纪律：
//   * 纯函数，无副作用，不消耗 PRNG。
//   * 一切集合遍历显式排序，不依赖字典/集合枚举序。

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using ShadowEmpire.Sim;

namespace ShadowEmpire.AiFramework.Prompts
{
    /// <summary>
    /// 主体状态探针 —— 由游戏开发者实现，把自己的领域状态翻译成一句话。
    ///
    /// <para>
    /// 存在的理由见本文件头注：引擎不解析载荷，所以真实数值只能由调用方提供。
    /// </para>
    ///
    /// <para>
    /// 实现示例：
    /// <code>
    /// sealed class MyProbe : IAgentStateProbe
    /// {
    ///     private readonly IMyWorld _world;
    ///     public MyProbe(IMyWorld world) { _world = world; }
    ///
    ///     public string DescribeSelf(PerceptionView v)
    ///     {
    ///         var me = _world.Nation(v.AgentId);
    ///         return $"兵力={me.Troops} 财政={me.Treasury} 稳定={me.Stability:F1}";
    ///     }
    ///
    ///     public string DescribeOther(int agentId, PerceptionView v) =&gt;
    ///         $"主体{agentId}";
    /// }
    /// </code>
    /// </para>
    /// </summary>
    public interface IAgentStateProbe
    {
        /// <summary>描述决策主体自己。返回 null/空则该段省略。</summary>
        string DescribeSelf(PerceptionView view);

        /// <summary>描述另一个主体（通常是发件人）。返回 null/空则该段省略。</summary>
        string DescribeOther(int agentId, PerceptionView view);
    }

    /// <summary>
    /// 提示词渲染器。
    /// </summary>
    public sealed class PromptRenderer
    {
        private readonly ActionSchema _schema;
        private readonly IAgentStateProbe _probe;
        private readonly string _systemPrelude;

        /// <param name="schema">动作词汇表（可为空，则不渲染动作清单）。</param>
        /// <param name="probe">主体状态探针；为 null 时只渲染引擎可见信息。</param>
        /// <param name="systemPrelude">system prompt 的开头段落（角色设定）。</param>
        public PromptRenderer(ActionSchema schema, IAgentStateProbe probe, string systemPrelude)
        {
            _schema = schema;
            _probe = probe;
            _systemPrelude = systemPrelude ?? "";
        }

        /// <summary>是否把 ObservedFrom 之外的关系也全量列出。</summary>
        public bool ListAllRelations { get; set; }

        /// <summary>渲染 system prompt。</summary>
        public string RenderSystemPrompt()
        {
            var sb = new StringBuilder();
            sb.AppendLine(_systemPrelude.TrimEnd());
            sb.AppendLine();

            if (_schema != null && _schema.Count > 0)
                sb.AppendLine(_schema.Render());

            return sb.ToString();
        }

        /// <summary>渲染 user prompt —— 严格只使用 <c>view</c> 里的信息。</summary>
        public string RenderUserPrompt(PerceptionView view)
        {
            var sb = new StringBuilder();

            sb.AppendLine("# 当前局势");
            sb.AppendLine();
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "- tick: {0}", view.Tick));
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "- 本 tick 事件数: {0}", view.EventCount));

            // ---- 自身状态（调用方提供）----
            if (_probe != null)
            {
                var self = SafeProbe(() => _probe.DescribeSelf(view));
                if (!string.IsNullOrEmpty(self))
                {
                    sb.AppendLine();
                    sb.AppendLine("## 我方状态");
                    sb.AppendLine(self);
                }
            }

            // ---- 关系（引擎可直接读）----
            var world = view.World;
            if (world != null)
            {
                var senders = view.ObservedFrom ?? Array.Empty<int>();
                RenderRelations(sb, world, view.AgentId, senders);
            }

            // ---- 发件人（引擎可直接读）----
            var observed = view.ObservedFrom;
            if (observed != null && observed.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("## 本 tick 收到消息的主体");
                foreach (var id in observed)
                {
                    var line = new StringBuilder();
                    line.Append(string.Format(CultureInfo.InvariantCulture, "- 主体 {0}", id));

                    if (world != null)
                    {
                        var rel = world.Relation(view.AgentId, id);
                        if (rel != null && !string.IsNullOrEmpty(rel.Kind))
                            line.Append(string.Format(CultureInfo.InvariantCulture, "（与我关系: {0}）", rel.Kind));
                    }

                    if (_probe != null)
                    {
                        var d = SafeProbe(() => _probe.DescribeOther(id, view));
                        if (!string.IsNullOrEmpty(d)) line.Append("  ").Append(d);
                    }

                    sb.AppendLine(line.ToString());
                }
            }

            // ---- 主体私有字段的存在性（只报 schema，不报值）----
            if (world != null)
                RenderAgentFields(sb, world, view.AgentId);

            sb.AppendLine();
            sb.AppendLine("请基于以上信息给出决策。");

            return sb.ToString();
        }

        private void RenderRelations(StringBuilder sb, WorldView world, int self, IReadOnlyList<int> senders)
        {
            sb.AppendLine();
            sb.AppendLine("## 关系");

            var keys = new List<int>();
            var seen = new HashSet<int>();

            // 关系是单向键存储的，(a,b) 与 (b,a) 都要试；两个方向都查才完整。
            void Consider(int other)
            {
                if (other == self) return;
                if (seen.Add(other)) keys.Add(other);
            }

            if (ListAllRelations)
            {
                // 全量模式：扫全部可能主体 id 不现实，改为只报已有关系里出现过的。
                // WorldView 不暴露键集合，因此全量模式退化为与观察列表同源。
                foreach (var s in senders) Consider(s);
            }
            else
            {
                foreach (var s in senders) Consider(s);
            }

            keys.Sort();   // 显式稳定序

            if (keys.Count == 0)
            {
                sb.AppendLine("（无）");
                return;
            }

            foreach (var other in keys)
            {
                var fwd = world.Relation(self, other);
                var rev = world.Relation(other, self);
                var parts = new List<string>();
                if (fwd != null && !string.IsNullOrEmpty(fwd.Kind))
                    parts.Add(string.Format(CultureInfo.InvariantCulture, "我看它={0}", fwd.Kind));
                if (rev != null && !string.IsNullOrEmpty(rev.Kind))
                    parts.Add(string.Format(CultureInfo.InvariantCulture, "它看我={0}", rev.Kind));

                if (parts.Count == 0) continue;
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "- 主体 {0}: {1}",
                    other, string.Join("，", parts)));
            }
        }

        private void RenderAgentFields(StringBuilder sb, WorldView world, int self)
        {
            // 引擎不暴露"有哪些字段名"，只能由调用方告知要探哪些 —— 但即使告知，
            // 引擎也只回 Schema/SizeBytes，不回数值。所以这里只报存在性，供 LLM 判断
            // "这个主体有 X 这类信息"，避免它凭空编造不存在的数据维度。
            sb.AppendLine();
            sb.AppendLine("## 我方已登记的状态维度");
            var any = false;
            foreach (var known in _knownSelfFields)
            {
                var f = world.AgentField(self, known);
                if (f.SizeBytes == 0 && string.IsNullOrEmpty(f.Schema)) continue;
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "- {0} (schema={1})", known, f.Schema ?? "?"));
                any = true;
            }
            if (!any) sb.AppendLine("（无）");
        }

        private readonly List<string> _knownSelfFields = new List<string>();

        /// <summary>登记"我方可能有哪些状态维度"，仅用于存在性提示（不含数值）。</summary>
        public PromptRenderer WithKnownSelfFields(params string[] fields)
        {
            if (fields != null)
                foreach (var f in fields)
                    if (!string.IsNullOrEmpty(f)) _knownSelfFields.Add(f);
            return this;
        }

        /// <summary>探针抛异常时不让整次决策崩掉 —— 退回"无该段"。</summary>
        private static string SafeProbe(Func<string> probe)
        {
            try
            {
                return probe();
            }
            catch (Exception)
            {
                return null;
            }
        }
    }
}
