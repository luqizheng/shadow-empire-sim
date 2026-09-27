using System;
using System.Collections.Generic;

namespace ShadowEmpire.Sim
{
    /// <summary>
    /// #34 R1 · **世界级名册容器**：一人一份 <see cref="FactionRoster"/>（六帮 = 六份）。
    ///
    /// <para>
    /// 它是 #34 对外提供名册读口的唯一入口（下游 #14 棋盘 / #36 继位 / #35 选角都从这里取卡），
    /// 也是存档的边界对象：<see cref="FactionRoster"/> 的**可变增量**（<c>status</c>、
    /// <see cref="NpcCard.PersonalH"/>、关系边、提拔游标）由它持有，#34 的 seed 派生只负责初始生成。
    /// </para>
    ///
    /// <para>
    /// **引擎不内置任何帮派**：帮派清单、街区表、谋生表一律由
    /// <see cref="NpcRosterConfig"/> 注入（引擎 csproj 硬约束）。
    /// </para>
    /// </summary>
    public sealed class NpcRoster
    {
        private readonly Dictionary<string, FactionRoster> _factions =
            new Dictionary<string, FactionRoster>(StringComparer.Ordinal);

        private readonly List<string> _factionOrder = new List<string>();

        /// <summary>
        /// 构造并生成全场合名册。干部层卡在此刻**全部实例化**；活跃层只登记在场槽位
        /// （惰性），背景层只有计数与游标。
        /// </summary>
        /// <param name="worldSeed">世界种子（一局不变）。</param>
        /// <param name="config">名册配置（自洽性由 <see cref="NpcRosterConfig.Validate"/> 校验）。</param>
        /// <param name="tuning">调参；省略时用引擎默认值（只用于干部层职位的权重序）。</param>
        public NpcRoster(int worldSeed, NpcRosterConfig config, TuningParams tuning = null)
        {
            if (config == null) throw new ArgumentNullException(nameof(config));
            config.Validate();

            WorldSeed = worldSeed;
            Config = config;
            Tuning = tuning ?? new TuningParams();

            for (int i = 0; i < config.Factions.Count; i++)
            {
                var spec = config.Factions[i];
                _factions[spec.FactionId] = new FactionRoster(worldSeed, spec, config, Tuning);
                _factionOrder.Add(spec.FactionId);
            }
        }

        /// <summary>世界种子。</summary>
        public int WorldSeed { get; private set; }

        /// <summary>本局名册配置。</summary>
        public NpcRosterConfig Config { get; private set; }

        /// <summary>生效的调参对象。</summary>
        public TuningParams Tuning { get; private set; }

        /// <summary>已登记帮派 id（配置序，确定性迭代）。</summary>
        public IReadOnlyList<string> FactionIds { get { return _factionOrder; } }

        /// <summary>是否登记了该帮。</summary>
        public bool HasFaction(string factionId)
        {
            return factionId != null && _factions.ContainsKey(factionId);
        }

        /// <summary>取某帮名册。</summary>
        /// <exception cref="KeyNotFoundException">未登记该帮。</exception>
        public FactionRoster Faction(string factionId)
        {
            FactionRoster roster;
            if (factionId == null || !_factions.TryGetValue(factionId, out roster))
                throw new KeyNotFoundException("未登记帮派：" + factionId);
            return roster;
        }

        /// <summary>全场已实例化卡数（含干部层全部）。</summary>
        public int MaterializedCount
        {
            get
            {
                int n = 0;
                for (int i = 0; i < _factionOrder.Count; i++)
                    n += _factions[_factionOrder[i]].MaterializedCount;
                return n;
            }
        }

        /// <summary>全场已实例化的卡（帮派序 + 帮内 <c>npc_id</c> 升序，确定性迭代）。</summary>
        public IEnumerable<NpcCard> MaterializedCards()
        {
            for (int i = 0; i < _factionOrder.Count; i++)
            {
                var roster = _factions[_factionOrder[i]];
                foreach (var card in roster.MaterializedCards()) yield return card;
            }
        }
    }
}
