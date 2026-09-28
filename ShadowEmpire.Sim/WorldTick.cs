using System;
using System.Collections.Generic;

namespace ShadowEmpire.Sim
{
    public class WorldTick
    {
        private readonly WorldState _world;
        private readonly IImpactResolver _resolver;
        private readonly WorldHistory _history;
        private readonly TuningParams _tuning;

        /// <summary>
        /// 装配 tick 推进器。
        ///
        /// <para>
        /// <b>2026-09-25 · 判定权交接（用户拍板「事件是否成功应由游戏层决定」）</b>：
        /// 原实现内部硬编码构造具体 resolver，游戏层换不掉
        /// 数值核算与成败判定。现改为**必须注入</b> <see cref="IImpactResolver"/> ——
        /// 引擎不再选实现、不再算成败；不注入 = 编译不过，而非静默退化。
        /// </para>
        ///
        /// <para>
        /// <b>⚠️ R5-C S-7 接线点位移（留痕）</b>：原 <paramref name="kConfig"/> 参数
        /// **只为构造 resolver 而存在**（<see cref="WorldTick"/> 自身对 k 零消费），
        /// 故随本改动移出本类 —— 封圣 k 三档现在的注入点在调用方的
        /// 判定接缝实现里。
        /// 漏传 k 的症状与从前一致（k 落在 tuning 单点值上，H30 无法定位 k*），
        /// 只是位置从引擎内挪到了游戏层。
        /// </para>
        /// </summary>
        public WorldTick(WorldState world, TuningParams tuning, IImpactResolver resolver)
        {
            _world = world;
            _tuning = tuning;
            _resolver = resolver ?? throw new System.ArgumentNullException(
                nameof(resolver),
                "必须注入 IImpactResolver —— 成败判定与数值核算由游戏层提供，"
                + "引擎不提供默认实现（2026-09-25 用户拍板 · 见 IImpactResolver 头注）");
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
                // 接受 object。NationAdapter 把宿主对象包成 ITarget(只取 Id)。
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
