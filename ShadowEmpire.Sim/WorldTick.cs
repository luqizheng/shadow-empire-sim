using System;
using System.Collections.Generic;

namespace ShadowEmpire.Sim
{
    public class WorldTick
    {
        private readonly WorldState _world;
        private readonly IImpactResolver _resolver;
        private readonly WorldHistory _history;

        /// <summary>
        /// 装配 tick 推进器。
        ///
        /// <para>
        /// <b>2026-09-25 · 判定权交接</b>：原实现内部硬编码构造具体 resolver，
        /// 游戏层换不掉数值核算与成败判定。现改为**必须注入</b> <see cref="IImpactResolver"/> ——
        /// 引擎不再选实现、不再算成败；不注入 = 编译不过，而非静默退化。
        /// </para>
        ///
        /// <para>
        /// <b>2026-09 · 调参整块移出引擎</b>：原 <c>TuningParams tuning</c> 参数已删除。
        /// 它有 119 个 public 字段，而本类**一个都不读** —— 只存进字段就再无引用。
        /// 调参数值属游戏内容，由调用方在自己的 <see cref="IImpactResolver"/>
        /// 实现里自行加载，引擎不持有也不解释。
        /// </para>
        /// </summary>
        public WorldTick(WorldState world, IImpactResolver resolver)
        {
            _world = world;
            _resolver = resolver ?? throw new System.ArgumentNullException(
                nameof(resolver),
                "必须注入 IImpactResolver —— 成败判定与数值核算由游戏层提供，"
                + "引擎不提供默认实现（见 IImpactResolver 头注）");
            _history = new WorldHistory();
        }

        public WorldHistory History => _history;

        /// <summary>
        /// 结算一批冲击事件（默认推进一 tick）。
        /// </summary>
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
        /// </summary>
        /// <param name="impacts">本批冲击事件。</param>
        /// <param name="advanceTick">是否推进 tick 计数。</param>
        public List<ImpactResult> ResolveTick(List<ImpactEvent> impacts, bool advanceTick)
        {
            if (advanceTick) _world.CurrentTick++;
            int tick = _world.CurrentTick;

            var results = new List<ImpactResult>();
            if (impacts == null) return results;

            foreach (var impact in impacts)
            {
                impact.TickNumber = tick;
                var nation = _world.GetNation(GetNationNameFromImpact(impact));
                if (nation == null) continue;

                // 引擎不解释调用方的状态对象，也不持有快照副本语义：
                // 结算前后的数值由调用方在 ImpactResult.Changes 里给出。
                // resolver.ApplyImpact 第一参数是 ITarget —— 引擎只读 Id。
                var result = _resolver.ApplyImpact(TargetAdapter.AsTarget(nation), impact);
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

        private string GetNationNameFromImpact(ImpactEvent impact)
        {
            // R-01 fix: prefer explicit TargetNationId field; fall back to Description parse.
            if (!string.IsNullOrEmpty(impact.TargetNationId)) return impact.TargetNationId;
            if (impact.Description == null) return null;
            var parts = impact.Description.Split('@');
            if (parts.Length < 2) return null;
            return parts[1].Trim();
        }
    }
}
