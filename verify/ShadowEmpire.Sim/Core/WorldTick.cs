using System;
using System.Collections.Generic;

namespace ShadowEmpire.Sim
{
    /// <summary>
    /// ⚠ **已作废（2026-09-30 · ADR-0015）—— 按 tick 的冲击结算器，全仓孤儿。**
    ///
    /// <para>
    /// <b>为什么作废</b>：本类同时踩中两件事——
    /// </para>
    /// <list type="number">
    ///   <item><b>无人调用</b>：全仓（引擎 / 测试 / demos / games）没有任何一处
    ///         <c>new WorldTick(...)</c> 参与实际推进。原先 <c>docs/engine/README.md</c>
    ///         的最小装配里有一行，但它建出来之后<b>从未被使用</b>。</item>
    ///   <item><b>它属于「栈一」，而栈一没有影响阶段接线</b>：
    ///         <c>PerceptionDecisionLoop</c> 里没有任何东西调用
    ///         <see cref="IImpactResolver"/>。走栈一的调用方会得到一个
    ///         <b>能产出事件、世界史有记录、而世界不变</b>的循环——
    ///         <b>静默失败</b>。详见 <c>docs/engine/adr-0015-two-parallel-stacks.md</c>。</item>
    /// </list>
    ///
    /// <para>
    /// <b>该用什么</b>：<see cref="ImpactPipeline"/>（栈二）。
    /// 装配形状见 <c>docs/engine/seams.md</c> §4.1；
    /// 活体调用方见 <c>verify/ShadowEmpire.WarCore/Battle.cs</c>。
    /// <c>IImpactResolver</c> 这条<b>接缝本身没死</b>——它只是不再经由本类注入。
    /// </para>
    ///
    /// <para>
    /// <b>保留而不删除</b>：本类仍在 <c>public</c> 面上，删除会破坏下游引用。
    /// 它会在下一个大版本移除。
    /// </para>
    /// </summary>
    [Obsolete("WorldTick 是全仓孤儿，且其所属的 WorldState 栈没有影响阶段接线（ADR-0015）。" +
              "要结算冲击请改用 ImpactPipeline，装配形状见 docs/engine/seams.md §4.1。" +
              "本类将在下一个大版本删除。")]
    public class WorldTick
    {
        private readonly WorldState _world;
        private readonly IImpactResolver _resolver;
        private readonly WorldHistory _history;

        /// <summary>
        /// 装配 tick 推进器。⚠ **已作废** —— 见类头注与 <c>ADR-0015</c>。
        /// </summary>
        [Obsolete("见 WorldTick 类头注。改用 ImpactPipeline(world, translator, resolver, targets)。")]
        public WorldTick(WorldState world, IImpactResolver resolver)
        {
            _world = world;
            _resolver = resolver ?? throw new System.ArgumentNullException(
                nameof(resolver),
                "必须注入 IImpactResolver —— 成败判定与数值核算由游戏层提供，"
                + "引擎不提供默认实现（见 IImpactResolver 头注）");
            _history = new WorldHistory();
        }

        [Obsolete("见 WorldTick 类头注。影响阶段请读 ImpactPipeline 的 FactCount，勿依赖本属性。")]
        public WorldHistory History => _history;

        /// <summary>
        /// 结算一批冲击事件（默认推进一 tick）。⚠ **已作废** —— 见类头注。
        /// </summary>
        [Obsolete("见 WorldTick 类头注。改用 ImpactPipeline.ResolveBatch(actions).Results。")]
        public List<ImpactResult> ResolveTick(List<ImpactEvent> impacts)
        {
            return ResolveTick(impacts, advanceTick: true);
        }

        /// <summary>
        /// 结算一批冲击事件。
        ///
        /// <para>
        /// <paramref name="advanceTick"/> = false 用于**同一 tick 内的多次行动**：
        /// 玩家在同一 tick 里可以有多个行动（AP 池约束数量），
        /// tick 计数只在"开新 tick"时 +1。
        /// </para>
        ///
        /// <para>⚠ <b>已作废</b> —— 见类头注。</para>
        /// </summary>
        /// <param name="impacts">本批冲击事件。</param>
        /// <param name="advanceTick">是否推进 tick 计数。</param>
        [Obsolete("见 WorldTick 类头注。改用 ImpactPipeline.ResolveBatch(actions).Results。")]
        public List<ImpactResult> ResolveTick(List<ImpactEvent> impacts, bool advanceTick)
        {
            if (advanceTick) _world.CurrentTick++;
            int tick = _world.CurrentTick;

            var results = new List<ImpactResult>();
            if (impacts == null) return results;

            foreach (var impact in impacts)
            {
                impact.TickNumber = tick;
                var targetId = impact.TargetId;
                var entity = _world.GetEntity(targetId);
                if (entity == null) continue;

                // 引擎不解释调用方的状态对象，也不持有快照副本语义：
                // 结算前后的数值由调用方在 ImpactResult.Changes 里给出。
                // resolver.ApplyImpact 第一参数是 ITarget —— 引擎只读 Id。
                var result = _resolver.ApplyImpact(TargetAdapter.AsTarget(entity), impact);
                results.Add(result);

                _history.RecordEvent(
                    tick,
                    impact.Type.ToString(),
                    impact.Description,
                    stateChanges: BuildStateChanges(result));
            }

            return results;
        }

        /// <summary>
        /// 把结算结果摊成世界史的状态变化行。
        ///
        /// <para>
        /// <b>2026-09 · 通用化</b>：原实现在此硬编码
        /// <c>hawk</c> / <c>dove</c> / <c>tendency</c> / <c>fengsheng</c> 四个键，
        /// 取值来自 <c>ImpactResult</c> 的具名字段。后果是任何游戏接进来，
        /// 它的 append-only 世界史里都会出现这些不属于该世界的行。
        /// 现改为：键全部来自 <see cref="ImpactResult.Changes"/>（调用方自定义），
        /// 引擎不产生任何预设词汇；未提供 <c>Text</c> 时按 <c>"前 -&gt; 后"</c> 格式化。
        /// </para>
        /// </summary>
        private static Dictionary<string, string> BuildStateChanges(ImpactResult r)
        {
            var map = new Dictionary<string, string>();

            if (r.Changes != null)
            {
                foreach (var c in r.Changes)
                {
                    if (string.IsNullOrEmpty(c.Field)) continue;
                    map[c.Field] = c.Text
                        ?? (c.Before.ToString("0.###") + " -> " + c.After.ToString("0.###"));
                }
            }

            // 这三个是引擎真正认识的"角色"概念（判定语 / 形态标签 / 结果标签），
            // 取值仍是调用方给的任意字符串；为空则不写行，避免历史里堆空键。
            if (!string.IsNullOrEmpty(r.Verdict))   map["verdict"]   = r.Verdict;
            if (!string.IsNullOrEmpty(r.Prototype)) map["prototype"] = r.Prototype;
            if (!string.IsNullOrEmpty(r.Outcome))   map["outcome"]   = r.Outcome;

            return map;
        }
    }
}
