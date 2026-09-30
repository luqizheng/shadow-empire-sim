// ActionParser.cs · ShadowEmpire.AiFramework
//
// 职责：把模型输出解析成 <c>ResolvedAction[]</c>，并在解析失败时**不炸**。
//
// 为什么需要这么多防御 ——
//   2B~3B 小模型在结构化输出上的失败模式是**可预测**的，逐一针对性兜底：
//     1. 漏闭合标签     —— 截断在 </tool_call> 之前（AntiPrompt 触发）
//     2. 标签名大小写漂移 —— <Action=x> / <ACTION=X>
//     3. 参数用 = 还是 : —— <target=3> / <target:3>
//     4. 参数写成自闭合 —— <target=3 />
//     5. 整段包在 ```xml 代码块里
//     6. 前面带了一段自然语言思考 —— 先扫到第一个 <tool_call> 再开始解析
//     7. 用了引擎默认的 </actions> 而不是 </tool_call>
//   以上任一出现，解析器都要能捞回动作；全都捞不回才回退到 FallbackSchema。
//
// 纪律：解析失败**不抛错**。战略层一次 LLM 失败不该让整局 sim 崩掉 ——
// 真要严格，交给 FallbackAiDriver + 引擎的 SimConfigurationException 路径。

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using ShadowEmpire.Sim;

namespace ShadowEmpire.AiFramework.Prompts
{
    /// <summary>
    /// 模型输出解析器。
    /// </summary>
    public sealed class ActionParser
    {
        private readonly ActionSchema _schema;
        private readonly int _agentId;

        /// <param name="schema">动作白名单；决定哪些输出被接受。</param>
        /// <param name="agentId">产出的动作归属主体 id。</param>
        public ActionParser(ActionSchema schema, int agentId)
        {
            _schema = schema ?? throw new ArgumentNullException(nameof(schema));
            _agentId = agentId;
        }

        /// <summary>最多接受几个动作。超出截断 —— 防止小模型一次吐 20 个动作把下游打爆。</summary>
        public int MaxActions { get; set; } = 4;

        /// <summary>
        /// 解析。**永不返回 null**，最差返回单个 fallback 动作 —— 战术层契约要求
        /// 每个主体每个 tick 都有动作产出，否则 <c>BuiltinAiDriver</c> 之外的
        /// 调度路径会出现空转。
        /// </summary>
        public IReadOnlyList<ResolvedAction> Parse(string text)
        {
            var result = new List<ResolvedAction>();

            if (!string.IsNullOrEmpty(text))
            {
                var body = StripCodeFence(text);
                foreach (var (schema, parameters) in ScanActions(body))
                {
                    if (result.Count >= MaxActions) break;

                    if (_schema.TryNormalize(schema, parameters, out var payload))
                    {
                        result.Add(new ResolvedAction
                        {
                            AgentId = _agentId,
                            Schema = schema,
                            Payload = payload
                        });
                    }
                    // schema 不在白名单 / 必填参数缺失 → 静默丢弃该动作，继续看下一个。
                    // 这是刻意的：2B 模型偶尔会编动作名，丢掉比抛错好。
                }
            }

            if (result.Count == 0)
                result.Add(new ResolvedAction
                {
                    AgentId = _agentId,
                    Schema = _schema.FallbackSchema,
                    Payload = "{}"
                });

            return result;
        }

        /// <summary>剥掉 ```xml ... ``` 包裹。</summary>
        private static string StripCodeFence(string s)
        {
            var fence = s.IndexOf("```", StringComparison.Ordinal);
            if (fence < 0) return s;

            var afterTicks = fence + 3;
            // 跳过 ```xml / ```json 这类语言标注
            while (afterTicks < s.Length && s[afterTicks] != '\n') afterTicks++;
            if (afterTicks < s.Length) afterTicks++;   // 跳过换行

            var close = s.LastIndexOf("```", StringComparison.Ordinal);
            if (close > afterTicks)
                return s.Substring(afterTicks, close - afterTicks);

            return s.Substring(afterTicks);
        }

        /// <summary>
        /// 扫描出所有 (action名, 参数表)。
        /// 用逐字符状态机而不是正则 —— 正则在 2B 输出里遇到轻微畸形会整体失配，
        /// 状态机能"跳过坏标签继续扫下一个"。
        /// </summary>
        private static IEnumerable<(string Schema, Dictionary<string, string> Parameters)> ScanActions(string body)
        {
            var openTag = "<tool_call>";
            var closeTag = "</tool_call>";
            var actionOpen = "<action=";
            var actionClose = "</action>";
            var paramOpen = "<";

            int pos = 0;
            while (pos < body.Length)
            {
                // 1) 找 <tool_call>。
                //
                //    ⚠ 找不到**不直接放弃** —— 实测 2B/3B 模型经常只吐
                //    <action=xxx>...</action> 而漏掉外层 <tool_call>。
                //    （qwen2.5:3b 实测：44 字符里开头就是 <action=...>）
                //    漏掉开标签时退化为"全篇扫 <action=>"，动作照样捞得回来。
                int callStart = IndexOfIgnoreCase(body, openTag, pos);
                int segEnd;
                if (callStart >= 0)
                {
                    pos = callStart + openTag.Length;
                    int callEnd = IndexOfIgnoreCase(body, closeTag, pos);
                    segEnd = callEnd < 0 ? body.Length : callEnd;
                }
                else
                {
                    segEnd = body.Length;
                }

                // 2) 在本段内逐个抓 <action=...>
                while (pos < segEnd)
                {
                    int actStart = IndexOfIgnoreCase(body, actionOpen, pos);
                    if (actStart < 0) break;

                    int nameStart = actStart + actionOpen.Length;
                    int nameEnd = body.IndexOf('>', nameStart);
                    if (nameEnd < 0) break;

                    var rawName = body.Substring(nameStart, nameEnd - nameStart).Trim();
                    // 容忍自闭合 <action=x />
                    var schema = rawName.TrimEnd('/').Trim();
                    pos = nameEnd + 1;

                    // 3) 抓参数直到 </action>（但不越过本段末尾）
                    var parameters = new Dictionary<string, string>(StringComparer.Ordinal);
                    int actionEnd = IndexOfIgnoreCase(body, actionClose, pos);
                    int limit = actionEnd < 0 ? segEnd : Math.Min(actionEnd, segEnd);

                    while (pos < limit)
                    {
                        int pOpen = body.IndexOf(paramOpen, pos, limit - pos);
                        if (pOpen < 0) break;
                        if (pOpen + 1 >= limit) break;

                        // 参数名读到 '>' / '=' / ':' / 空白
                        int k = pOpen + 1;
                        while (k < limit && body[k] != '>' && body[k] != '='
                               && body[k] != ':' && !char.IsWhiteSpace(body[k])) k++;
                        if (k >= limit) break;

                        var pName = body.Substring(pOpen + 1, k - pOpen - 1).Trim();
                        string pValue;

                        if (k < limit && (body[k] == '=' || body[k] == ':'))
                        {
                            // 形式 A：<target=3>  /  <target: 3>
                            k++;
                            // 值止于下一个 '<' 或 '>'。
                            // 只认 '<' 会把闭合标签的 '>' 一起吞进去
                            //（实测 qwen2.5:3b 吐 <target=5> 会解析成 "5>"）。
                            int vEnd = -1;
                            for (int vi = k; vi < limit; vi++)
                            {
                                if (body[vi] == '<' || body[vi] == '>') { vEnd = vi; break; }
                            }
                            if (vEnd < 0) vEnd = limit;
                            pValue = body.Substring(k, vEnd - k).Trim();
                            pos = vEnd;
                        }
                        else if (k < limit && body[k] == '>')
                        {
                            // 形式 B：<target>3</target> —— 2B 模型很爱这么写
                            int after = k + 1;
                            var paramCloseTag = "</" + pName + ">";
                            int closeAt = body.IndexOf(paramCloseTag, after, StringComparison.OrdinalIgnoreCase);

                            if (closeAt >= 0 && closeAt <= limit)
                            {
                                pValue = body.Substring(after, closeAt - after).Trim();
                                pos = closeAt + paramCloseTag.Length;
                            }
                            else
                            {
                                // 形式 C：<name>（无值标记）
                                pValue = "";
                                pos = after;
                            }
                        }
                        else
                        {
                            pos = k;
                            continue;
                        }

                        if (pName.Length == 0) continue;
                        // 去掉 <target=3 /> 的尾部斜杠
                        pValue = pValue.TrimEnd('/').Trim();
                        parameters[pName] = pValue;
                    }

                    if (schema.Length > 0)
                        yield return (schema, parameters);

                    if (actionEnd < 0) { pos = segEnd; break; }
                    pos = actionEnd + actionClose.Length;
                }

                // 4) 无开标签（已全篇扫过）或缺闭合标签 → 收工
                if (callStart < 0) yield break;
                int tail = IndexOfIgnoreCase(body, closeTag, pos);
                if (tail < 0) yield break;
                pos = tail + closeTag.Length;
            }
        }

        private static int IndexOfIgnoreCase(string haystack, string needle, int start)
        {
            if (start < 0) start = 0;
            if (start >= haystack.Length) return -1;
            return haystack.IndexOf(needle, start, StringComparison.OrdinalIgnoreCase);
        }
    }
}
