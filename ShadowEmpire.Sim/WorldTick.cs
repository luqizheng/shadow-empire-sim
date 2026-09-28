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

                // 2026-XX 抽象清理：原 nation.Clone() + snapshot.FactionHawkPower 等都依赖
                // game-rule 类型 NationState。sim 引擎改用 ICloneable 协议 + 让
                // ImpactResult 自带的 PrevHawk/NewHawk 字段承担"数值变化入史"职责。
                //
                // 2026-XX 进一步：resolver.ApplyImpact 第一参数改为 ITarget —— 引擎不再
                // 接受 object。NationAdapter 把调用方对象包成 ITarget(只取 Id)。
                var snapshot = nation is ICloneable clonable ? clonable.Clone() : nation;
                var result = _resolver.ApplyImpact(TargetAdapter.AsTarget(nation), impact);
                results.Add(result);

                var stateChanges = new Dictionary<string, string>
                {
                    { "hawk", $"{result.PrevHawk:F1} -> {result.NewHawk:F1}" },
                    { "dove", $"{result.PrevDove:F1} -> {result.NewDove:F1}" },
                    { "tendency", $"{result.PrevTendency:F3} -> {result.NewTendency:F3}" },
                    { "fengsheng", $"{result.FengSheng:F1} (triggered={result.FengShengTriggered})" },
                    { "prototype", result.Prototype },
                    { "outcome", result.Outcome },
                };

                _history.RecordEvent(
                    tick,
                    impact.Type.ToString(),
                    impact.Description,
                    stateChanges: stateChanges);
            }

            return results;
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
