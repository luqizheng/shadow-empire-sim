// ImpactPipeline.cs · ShadowEmpire.Sim · Impact 阶段桥接层
//
// 设计来源：docs/engine/05-sim-loop.md §2 阶段④ / ADR-0012 D1
//
// 本文件不重新定义 IImpactResolver / ImpactEvent / ImpactResult ——
// 那些都是引擎既有契约（IImpactResolver.cs / ImpactTypes.cs）。
// 本文件只做一件事：**把动作队列接到既有接缝上，并把结果写回事实流**。
//
// 关键不变量：
//   1. 引擎不提供 IImpactResolver 默认实现 —— 必须注入（README 硬约束 4/5）。
//   2. 决定与影响分离：动作先全部入队，Impact 阶段统一结算（ADR-0012 D1）。
//   3. 每个动作无论成败都产生一条 ActionResolvedFact —— 失败也进历史。
//   4. 结算顺序稳定：(seq asc, agentId asc, schema ordinal)（README 硬约束 6）。
//   5. 目标解析失败 → 动作标失败，不抛错中断整批结算（一个坏动作不该拖垮全批）。

using System;
using System.Collections.Generic;

namespace ShadowEmpire.Sim
{
    /// <summary>
    /// 动作 → <see cref="ImpactEvent"/> 的翻译接缝。
    ///
    /// <para>
    /// <b>为什么需要它</b>：<see cref="ResolvedAction.Payload"/> 是
    /// <b>引擎不解析</b> 的字符串载荷（硬约束：引擎不认游戏概念）。
    /// 但 <see cref="IImpactResolver"/> 要的是 <see cref="ImpactEvent"/>。
    /// 中间的翻译是**游戏知识**（"declare_war" 该变成哪个 TargetNationId + 什么 Intensity），
    /// 所以必须由调用方提供。
    /// </para>
    ///
    /// <para>
    /// 返回 <c>null</c> = 该动作不进入 Impact 结算（如纯 UI 操作 / 本地决策）。
    /// </para>
    /// </summary>
    public interface IActionTranslator
    {
        /// <summary>
        /// 把一个动作翻译成冲击事件。
        /// </summary>
        /// <param name="action">来自动作队列（已按稳定顺序排好）。</param>
        /// <param name="view">结算时刻的世界只读投影。</param>
        /// <returns>冲击事件；不需结算时返回 <c>null</c>。</returns>
        ImpactEvent Translate(ResolvedAction action, WorldView view);
    }

    /// <summary>
    /// 主体 id → <see cref="ITarget"/> 的解析接缝。
    ///
    /// <para>
    /// <see cref="IImpactResolver.ApplyImpact"/> 要 <see cref="ITarget"/>，
    /// 而动作里只有 <c>int AgentId</c>。int → ITarget 的映射由调用方决定。
    /// </para>
    ///
    /// <para>
    /// <b>命名留痕（2026-XX · HEAD 清洁性修正）</b>：本接口初版名为
    /// <c>ITargetLookup</c>，与引擎既有契约
    /// <c>ITargetLookup</c>（<c>TargetRetraction.cs</c>，撤回判定，
    /// <c>RetractionTrigger EvaluateTarget(TargetRef)</c>）<b>重名</b>。
    /// 两者语义正交：
    /// </para>
    /// <list type="bullet">
    ///   <item>既有 <c>ITargetLookup</c> —— <b>目标是否失效</b>（要不要撤回）</item>
    ///   <item>本接口 <c>ITargetLookup</c> —— <b>对象怎么拿到</b>（int → ITarget 解析）</item>
    /// </list>
    /// <para>
    /// 重名导致干净 HEAD 上 <c>CS0101</c> 编译失败，故改名。
    /// </para>
    /// </summary>
    public interface ITargetLookup
    {
        /// <summary>按 id 取目标；不存在返回 <c>null</c>（动作将标失败）。</summary>
        ITarget Get(int agentId);
    }

    /// <summary>
    /// Impact 阶段管线（ADR-0012 阶段④）。
    ///
    /// <para>
    /// 流程：<c>ResolvedAction[]</c> → <see cref="IActionTranslator"/> →
    /// <see cref="ImpactEvent"/> → <see cref="IImpactResolver"/> →
    /// <see cref="ImpactResult"/> → <see cref="SimWorld"/> 事实流
    /// </para>
    ///
    /// <para>
    /// <b>引擎在这一步做的全部事</b>：排序、调接缝、把结果写成事实。
    /// <b>引擎不做的事</b>：不知道数值、不知道胜负、不知道派系名。
    /// </para>
    /// </summary>
    public sealed class ImpactPipeline
    {
        private readonly SimWorld _world;
        private readonly IActionTranslator _translator;
        private readonly IImpactResolver _resolver;
        private readonly ITargetLookup _targets;

        public ImpactPipeline(
            SimWorld world,
            IActionTranslator translator,
            IImpactResolver resolver,
            ITargetLookup targets)
        {
            _world = world ?? throw new ArgumentNullException(nameof(world));
            _translator = translator ?? throw new ArgumentNullException(nameof(translator));
            _resolver = resolver ?? throw new ArgumentNullException(nameof(resolver));
            _targets = targets ?? throw new ArgumentNullException(nameof(targets));
        }

        /// <summary>一次结算的产出。</summary>
        public sealed class ImpactBatchResult
        {
            /// <summary>每个动作对应一条事实（成功与失败都有）。</summary>
            public IReadOnlyList<ActionResolvedFact> Facts { get; internal set; }

            /// <summary>调用方 resolver 的原始结果，按动作顺序（跳过 null 事件）。</summary>
            public IReadOnlyList<ImpactResult> Results { get; internal set; }

            /// <summary>动作总数。</summary>
            public int ActionCount { get; internal set; }

            /// <summary>成功数。</summary>
            public int SucceededCount { get; internal set; }

            /// <summary>失败数（目标无效 / 事件为 null / 动作本身非法）。</summary>
            public int FailedCount { get; internal set; }
        }

        /// <summary>
        /// 结算一批动作。**不推进 tick**（那是 Decay 阶段的事）。
        /// </summary>
        public ImpactBatchResult ResolveBatch(IReadOnlyList<ResolvedAction> actions)
        {
            var facts = new List<ActionResolvedFact>();
            var results = new List<ImpactResult>();
            var batch = new ImpactBatchResult();

            if (actions == null || actions.Count == 0)
            {
                batch.Facts = facts; batch.Results = results;
                return batch;
            }

            // 稳定排序副本 —— 不改调用方的集合（硬约束 6）
            var sorted = new List<ResolvedAction>(actions);
            sorted.Sort(CompareActions);

            var view = _world.View;

            foreach (var action in sorted)
            {
                batch.ActionCount++;
                var factId = _world.NextFactId();
                var cause = CauseRef.FromAction(action.ActionId);

                // --- 1. 翻译 ---
                ImpactEvent impact = null;
                try
                {
                    impact = _translator.Translate(action, view);
                }
                catch (Exception ex)
                {
                    // 调用方翻译器抛错 → 该动作失败，但不中断整批
                    AppendFailure(facts, factId, action, cause, "translate: " + ex.Message);
                    batch.FailedCount++;
                    continue;
                }

                // 不需结算的动作
                if (impact == null)
                {
                    AppendSkipped(facts, factId, action, cause);
                    batch.SucceededCount++;
                    continue;
                }

                // --- 2. 解析目标 ---
                var targetId = impact.TargetNationId;
                var target = ResolveTarget(targetId, impact);
                if (target == null)
                {
                    AppendFailure(facts, factId, action, cause,
                        $"unknown target '{targetId}'");
                    batch.FailedCount++;
                    continue;
                }

                // --- 3. 裁决（调用方判定） ---
                ImpactResult result = null;
                try
                {
                    result = _resolver.ApplyImpact(target, impact);
                }
                catch (Exception ex)
                {
                    AppendFailure(facts, factId, action, cause, "resolve: " + ex.Message);
                    batch.FailedCount++;
                    continue;
                }

                if (result == null)
                {
                    AppendFailure(facts, factId, action, cause, "resolver returned null");
                    batch.FailedCount++;
                    continue;
                }

                // --- 4. 成功：写结果事实 ---
                batch.SucceededCount++;
                results.Add(result);

                _world.Append(new ActionResolvedFact(factId, _world.CurrentTick, cause,
                    action.ActionId, action.AgentId, action.Schema,
                    succeeded: true, reason: result.Verdict));
                facts.Add(FindFact(factId));

                // 结算产生的状态变化 → StateChangedFact（因果指向本动作）
                AppendStateChanges(result, factId);
            }

            batch.Facts = facts;
            batch.Results = results;
            return batch;
        }

        // ------------------------------------------------------------------

        private ITarget ResolveTarget(string targetNationId, ImpactEvent impact)
        {
            if (string.IsNullOrEmpty(targetNationId)) return null;

            // 按 AgentId 解析（ImpactPipeline 的快路径）
            int agentId;
            if (int.TryParse(targetNationId, System.Globalization.NumberStyles.Integer,
                    System.Globalization.CultureInfo.InvariantCulture, out agentId))
                return _targets.Get(agentId);

            return null;
        }

        private void AppendFailure(List<ActionResolvedFact> facts, FactId factId,
            ResolvedAction action, CauseRef cause, string reason)
        {
            _world.Append(new ActionResolvedFact(factId, _world.CurrentTick, cause,
                action.ActionId, action.AgentId, action.Schema,
                succeeded: false, reason: reason));
            facts.Add(FindFact(factId));
        }

        private void AppendSkipped(List<ActionResolvedFact> facts, FactId factId,
            ResolvedAction action, CauseRef cause)
        {
            // 不需结算 ≠ 失败：标为"已受理但无冲击"
            _world.Append(new ActionResolvedFact(factId, _world.CurrentTick, cause,
                action.ActionId, action.AgentId, action.Schema,
                succeeded: true, reason: "no-impact"));
            facts.Add(FindFact(factId));
        }

        private void AppendStateChanges(ImpactResult result, FactId actionFactId)
        {
            var cause = CauseRef.FromFact(actionFactId);
            int at = _world.CurrentTick;

            // 净结果变化 → StateChangedFact（Set 语义：结算后的绝对值）
            if (result.DeltaHawk != 0f)
                AppendState(at, cause, FieldPath(result.NationName, "hawk"), result.NewHawk);

            if (result.DeltaDove != 0f)
                AppendState(at, cause, FieldPath(result.NationName, "dove"), result.NewDove);

            if (result.PhysicalLoss != 0f)
                AppendState(at, cause, FieldPath(result.NationName, "physical_loss"),
                    result.PhysicalLoss);
        }

        /// <summary>
        /// 写一条 f32 状态变更事实。
        ///
        /// <para>
        /// <b>注意</b>：<see cref="PayloadRef.ContentId"/> 是 <c>long</c>，不承载浮点值。
        /// 这里用 <see cref="BitConverter.SingleToInt32Bits"/> 把 f32 的位模式放进
        /// <c>ContentId</c> —— 位模式无损，调用方可逆回原值。引擎**不解释**这个数值
        /// （硬约束：引擎不解析载荷），它只是一个稳定的、内容寻址的槽位。
        /// </para>
        /// </summary>
        private void AppendState(int at, CauseRef cause, string path, float value)
        {
            int bits = BitConverter.SingleToInt32Bits(value);
            _world.Append(new StateChangedFact(_world.NextFactId(), at, cause,
                path, MutationOp.Set,
                new PayloadRef("f32.v1", bits, 4)));
        }

        private static string FieldPath(string nationName, string field)
        {
            return "nations." + (nationName ?? "") + "." + field;
        }

        private ActionResolvedFact FindFact(FactId id)
        {
            var h = _world.History;
            for (int i = h.Count - 1; i >= 0; i--)
                if (h[i].Id.Equals(id))
                    return h[i] as ActionResolvedFact;
            return null;
        }

        /// <summary>稳定排序：seq asc → agentId asc → schema ordinal。</summary>
        internal static int CompareActions(ResolvedAction a, ResolvedAction b)
        {
            int c = a.Seq.CompareTo(b.Seq);
            if (c != 0) return c;
            c = a.AgentId.CompareTo(b.AgentId);
            if (c != 0) return c;
            return string.CompareOrdinal(a.Schema ?? "", b.Schema ?? "");
        }
    }
}