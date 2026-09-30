// ActionSchema.cs · ShadowEmpire.AiFramework
//
// 职责：**声明"这个游戏允许 LLM 下哪些动作"**，并把声明渲染成 prompt、
// 把模型输出校验回 ResolvedAction。
//
// 设计立场（重要）——
//   引擎的通用性纪律（CLAUDE.md）规定：动作 schema 字符串属**调用方**语义，
//   引擎只搬运不解释。本库是**调用方侧**的库，因此可以有词汇表，
//   但**本库不内置任何具体游戏的词汇**。ActionSchema 一开始是空的，
//   由游戏开发者 Add(...) 填入。这样同一个库能配任何游戏。
//
// 输出格式选型 ——
//   引擎 LlmCallOptions.StopSequences 默认是 <c>["&lt;/actions&gt;"]</c>，
//   且本地 qwen3.5:2b 的 chat template 原生带 XML 函数调用范式
//   （<c>&lt;tool_call&gt;&lt;function=...&gt;&lt;parameter=...&gt;</c>）。
//   两者形状一致，因此本库采用同一套 XML 形状，StopSequences 直接生效：
//
//    <tool_call>
//     <action=declare_war>
//     <target=3>
//     </action>
//     <action=send_aid>
//     <target=7>
//     </action>
//     </tool_call>
//
//   生成到 </tool_call> 即被 llama.cpp 截断 —— 既省 token，又天然保证输出是完整动作集。
//   注意：闭合标签用 </tool_call> 而非引擎默认的 </actions>，因为前者才是
//   qwen3.5 chat template 在训练时见过的形状。LlamaSharpDecisionDriver 会相应
//   覆写 LlmCallOptions.StopSequences —— 该字段本就是为调用方准备的。

using ShadowEmpire.Sim;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace ShadowEmpire.AiFramework.Prompts
{
    /// <summary>
    /// 单个动作的参数声明。
    /// </summary>
    public sealed class ActionParameter
    {
        public ActionParameter(string name, string description, bool required = true)
        {
            if (string.IsNullOrEmpty(name)) throw new ArgumentNullException(nameof(name));
            Name = name;
            Description = description ?? "";
            Required = required;
        }

        public string Name { get; }
        public string Description { get; }
        public bool Required { get; }
    }

    /// <summary>
    /// 单个动作的声明。
    /// </summary>
    public sealed class ActionDefinition
    {
        public ActionDefinition(string schema, string description, params ActionParameter[] parameters)
        {
            if (string.IsNullOrEmpty(schema)) throw new ArgumentNullException(nameof(schema));
            Schema = schema;
            Description = description ?? "";
            Parameters = new List<ActionParameter>(parameters ?? new ActionParameter[0]);
        }

        /// <summary>动作 schema 字符串，会原样写进 <c>ResolvedAction.Schema</c>。</summary>
        public string Schema { get; }

        public string Description { get; }
        public IList<ActionParameter> Parameters { get; }

        /// <summary>没有参数的动作用 "no_op" 之类 —— 由调用方自己命名，这里不内置。</summary>
        public bool IsNoParameter => Parameters.Count == 0;
    }

    /// <summary>
    /// 动作词汇表 —— 渲染进 system prompt，也是解析输出时的白名单。
    ///
    /// <para>
    /// 解析时对不在表内的 schema 一律丢弃：这是本库**唯一**的输出净化点，
    /// 防止 2B 小模型编造不存在的动作名。
    /// </para>
    /// </summary>
    public sealed class ActionSchema
    {
        private readonly List<ActionDefinition> _actions = new List<ActionDefinition>();
        private readonly Dictionary<string, ActionDefinition> _bySchema =
            new Dictionary<string, ActionDefinition>(StringComparer.Ordinal);

        /// <summary>没有任何动作时的兜底 schema 名。默认 "no_op"（可改）。</summary>
        public string FallbackSchema { get; set; } = "no_op";

        /// <summary>已登记的动作数。</summary>
        public int Count => _actions.Count;

        /// <summary>按登记顺序的只读视图（稳定序，不随字典枚举变化）。</summary>
        public IReadOnlyList<ActionDefinition> Actions => _actions;

        /// <summary>
        /// 登记一个动作。重复 schema 抛错 —— 不静默覆盖（硬约束 5）。
        /// </summary>
        public ActionSchema Add(ActionDefinition def)
        {
            if (def == null) throw new ArgumentNullException(nameof(def));
            if (_bySchema.ContainsKey(def.Schema))
                throw new SimConfigurationException(
                    $"动作 schema '{def.Schema}' 重复登记。动作名必须唯一，否则模型输出无法确定对应哪个动作。");
            _bySchema.Add(def.Schema, def);
            _actions.Add(def);
            return this;
        }

        /// <summary>登记一个无参动作（最常见的"表态"类动作）。</summary>
        public ActionSchema Add(string schema, string description)
        {
            return Add(new ActionDefinition(schema, description));
        }

        /// <summary>登记一个带参动作。</summary>
        public ActionSchema Add(string schema, string description, params ActionParameter[] parameters)
        {
            return Add(new ActionDefinition(schema, description, parameters));
        }

        /// <summary>按名查动作；未登记返回 null。</summary>
        public ActionDefinition Find(string schema)
        {
            if (string.IsNullOrEmpty(schema)) return null;
            return _bySchema.TryGetValue(schema, out var d) ? d : null;
        }

        /// <summary>schema 是否已登记（解析白名单判定）。</summary>
        public bool Contains(string schema) => Find(schema) != null;

        /// <summary>
        /// 渲染成 system prompt 里的"可用动作"清单。
        /// </summary>
        public string Render()
        {
            var sb = new StringBuilder();
            sb.AppendLine("# 可用动作");
            sb.AppendLine();
            sb.AppendLine("严格使用以下 XML 格式输出，**不要输出任何其它文字**：");
            sb.AppendLine();
            sb.AppendLine("<tool_call>");
            foreach (var a in _actions)
            {
                if (a.IsNoParameter)
                {
                    sb.AppendLine($"<action={a.Schema}>");
                    sb.AppendLine($"说明：{a.Description}");
                    sb.AppendLine("</action>");
                }
                else
                {
                    sb.AppendLine($"<action={a.Schema}>");
                    sb.AppendLine($"说明：{a.Description}");
                    foreach (var p in a.Parameters)
                    {
                        sb.AppendLine($"  <{p.Name}={a.Schema} 的取值>   // {(p.Required ? "必填" : "可选")}：{p.Description}");
                    }
                    sb.AppendLine("</action>");
                }
            }
            sb.AppendLine("</tool_call>");
            sb.AppendLine();
            sb.AppendLine("**完整示例**（请严格照此形状输出）：");
            ActionDefinition firstWithParams = null;
            for (int i = 0; i < _actions.Count; i++)
                if (!_actions[i].IsNoParameter) { firstWithParams = _actions[i]; break; }

            if (firstWithParams != null)
            {
                sb.Append("<tool_call>").Append('\n');
                sb.Append($"<action={firstWithParams.Schema}>").Append('\n');
                foreach (var p in firstWithParams.Parameters)
                    sb.Append($"<{p.Name}=示例值>").Append('\n');
                sb.Append("</action>").Append('\n');
                sb.Append("</tool_call>");
            }
            else if (_actions.Count > 0)
            {
                sb.Append("<tool_call>").Append('\n');
                sb.Append($"<action={_actions[0].Schema}>").Append('\n');
                sb.Append("</action>").Append('\n');
                sb.Append("</tool_call>");
            }
            return sb.ToString();
        }

        /// <summary>
        /// 校验并规范化模型给出的 (schema, 参数) 对。
        /// schema 不在表内 → 返回 false（调用方丢弃该动作）。
        /// </summary>
        public bool TryNormalize(string schema, IReadOnlyDictionary<string, string> parameters,
            out string normalizedPayload)
        {
            normalizedPayload = null;
            var def = Find(schema);
            if (def == null) return false;

            var sb = new StringBuilder();
            sb.Append('{');

            var first = true;
            var params2 = def.Parameters;
            for (int i = 0; i < params2.Count; i++)
            {
                var p = params2[i];
                string value = null;
                if (parameters != null && parameters.TryGetValue(p.Name, out var v))
                    value = v;

                if (string.IsNullOrEmpty(value))
                {
                    if (p.Required) return false;    // 必填缺失 → 整个动作作废
                    continue;                        // 可选缺失 → 省略
                }

                if (!first) sb.Append(',');
                first = false;
                sb.Append(JsonQuote(p.Name));
                sb.Append(':');
                sb.Append(Coerce(value));
            }

            sb.Append('}');
            normalizedPayload = sb.ToString();
            return true;
        }

        /// <summary>
        /// 参数值定型：能当数字就当数字，其余当字符串。
        /// 避免 2B 模型把 <c>&lt;target=3&gt;</c> 变成 <c>"3"</c> 而下游期望 int。
        /// </summary>
        private static string Coerce(string raw)
        {
            var t = raw.Trim();
            if (t.Length == 0) return "\"\"";
            if (int.TryParse(t, NumberStyles.Integer, CultureInfo.InvariantCulture, out _)) return t;
            if (double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out _)) return t;
            if (t == "true" || t == "false") return t;
            return JsonQuote(t);
        }

        private static string JsonQuote(string s)
        {
            var sb = new StringBuilder(s.Length + 2);
            sb.Append('"');
            foreach (var c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default: sb.Append(c); break;
                }
            }
            sb.Append('"');
            return sb.ToString();
        }
    }
}
