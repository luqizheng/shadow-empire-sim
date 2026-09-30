// AiFactory.cs · ShadowEmpire.AiFramework
//
// 职责：一行装配出一个可用的 IAiDriver。
//
// 存在的理由：引擎的接缝纪律是"必须注入、不给默认实现"（S-1/S-3）。
// 纪律本身是对的——它让引擎保持通用。但代价是每次接入都要手写 5~6 段样板：
// 找模型、建 renderer、建 parser、建 executor、包降级、接战术层。
// 本文件把那 6 段收成 1 个方法。
//
// ⚠ 但有一条纪律本库**不让步**：动作词汇表和状态探针**必须由游戏提供**。
// 本库不内置"外交/军事/经济"这类游戏词汇——那是游戏的事。
// 所以 CreateDriver 要求传入 schema 与 probe，不是可选参数。这是刻意的：
// 本库可以替你管模型、管线程、管降级，但不能替你决定游戏能做什么。

using System;
using System.Collections.Generic;
using System.Threading;
using ShadowEmpire.Sim;
using ShadowEmpire.AiFramework.Configuration;
using ShadowEmpire.AiFramework.Driver;
using ShadowEmpire.AiFramework.Models;
using ShadowEmpire.AiFramework.Prompts;

namespace ShadowEmpire.AiFramework
{
    /// <summary>
    /// AI 驱动装配入口。
    /// </summary>
    public static class AiFactory
    {
        /// <summary>
        /// 创建一个"LLM 优先、规则兜底"的驱动。
        ///
        /// <para>
        /// <b>典型用法</b>：
        /// <code>
        /// // 1) 定义你这个游戏能做的动作（一次投入，永久复用）
        /// var schema = new ActionSchema()
        ///     .Add("declare_war", "向主体宣战",  new ActionParameter("target", "目标主体 id"))
        ///     .Add("send_aid",    "向盟友输送物资", new ActionParameter("target", "目标主体 id"),
        ///                                              new ActionParameter("amount", "数量", false))
        ///     .Add("no_op",       "按兵不动");
        ///
        /// // 2) 提供状态探针（引擎不解析载荷，真实数值只能你来给）
        /// var probe = new MyProbe(myWorld);
        ///
        /// // 3) 装配
        /// var options = AiFrameworkOptions.Load("data/ai.json");
        /// var shared  = LlamaSharpDecisionDriver.LoadShared(options.Model, options.ToDriverOptions());
        ///
        /// IAiDriver driver = AiFactory.CreateDriver(
        ///     agentId: faction.Id,
        ///     seed:    (uint)worldSeed,
        ///     shared:  shared,
        ///     schema:  schema,
        ///     probe:   probe,
        ///     tacticalNodes: new IBehaviorNode[] { new RelationDrivenNode(), new IdleNode() },
        ///     options: options);
        /// </code>
        /// </para>
        /// </summary>
        /// <param name="agentId">主体 id。</param>
        /// <param name="seed">从 worldSeed 派生的确定性种子。</param>
        /// <param name="schema">动作词汇表（必填）。</param>
        /// <param name="probe">状态探针；可为 null（则 LLM 只看到关系，看不到数值）。</param>
        /// <param name="shared">已加载的共享模型。可为 null，此时本方法内部自建一个独占实例。</param>
        /// <param name="tacticalNodes">降级用的规则节点表；为 null 则不装降级。</param>
        /// <param name="options">配置；为 null 用默认值。</param>
        /// <param name="onFallback">降级回调，用于打日志。</param>
        public static IAiDriver CreateDriver(
            int agentId,
            uint seed,
            ActionSchema schema,
            IAgentStateProbe probe = null,
            LlamaSharpDecisionDriver.SharedModel shared = null,
            IEnumerable<IBehaviorNode> tacticalNodes = null,
            AiFrameworkOptions options = null,
            Action<FallbackEvent> onFallback = null)
        {
            if (schema == null) throw new ArgumentNullException(nameof(schema));
            if (schema.Count == 0)
                throw new SimConfigurationException(
                    "动作词汇表为空。LLM 没有可选项就只会编造动作名 —— 请先 ActionSchema.Add(...)。" +
                    "这是本库唯一强制要求你提供的东西。");

            var opts = options ?? new AiFrameworkOptions();
            var driverOptions = opts.ToDriverOptions();

            // ---- 构造 LLM 驱动 ----
            LlamaSharpDecisionDriver llm;
            if (shared != null)
            {
                llm = shared.CreateDriver(agentId, seed, schema, probe, opts.SystemPrelude, driverOptions);
            }
            else
            {
                llm = new LlamaSharpDecisionDriver(
                    agentId, seed, schema, probe, opts.SystemPrelude, driverOptions);
            }
            llm.MaxActions = opts.MaxActions;

            // ---- 不需要降级 → 直接返回 ----
            if (!opts.EnableFallback || tacticalNodes == null)
                return llm;

            // ---- 规则降级驱动 ----
            // 节点表里必须有 IdleNode，否则 BuiltinAiDriver 在"所有节点都不触发"时
            // 会抛 SimConfigurationException（引擎的既定契约，见 03-decision-system.md §5.6）。
            var tactical = new BuiltinAiDriver(agentId, tacticalNodes);

            return new FallbackAiDriver(llm, tactical, onFallback, opts.StrictFallback);
        }

        /// <summary>
        /// 诊断：跑一次模型，打印实际后端、延迟与 token 消耗，然后返回解析出的动作。
        ///
        /// <para>
        /// 接入新模型时的第一件事就该是跑这个 —— 它能立刻暴露
        /// "后端没生效 / 模板不匹配 / 模型不认这个动作格式 / 上下文装不下" 四类最常见的问题。
        /// </para>
        /// </summary>
        public static async System.Threading.Tasks.Task<IReadOnlyList<ResolvedAction>> DiagnoseAsync(
            LlamaSharpDecisionDriver driver,
            PerceptionView view,
            CancellationToken ct = default)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var actions = await driver.DecideAsync(view, ct).ConfigureAwait(false);
            sw.Stop();

            Console.WriteLine("── 诊断 ──────────────────────────────");
            Console.WriteLine("模型      : " + driver.Model.ModelName);
            Console.WriteLine("来源      : " + driver.Model.Source);
            Console.WriteLine("路径      : " + driver.Model.GgufPath);
            Console.WriteLine("耗时      : " + sw.ElapsedMilliseconds + " ms");
            Console.WriteLine("生成字符  : " + driver.TotalGeneratedChars);
            Console.WriteLine("动作数    : " + actions.Count);
            foreach (var a in actions)
                Console.WriteLine("  - " + a.Schema + "  " + a.Payload);
            Console.WriteLine(BackendSelector.DescribeEnvironment());
            return actions;
        }
    }
}
