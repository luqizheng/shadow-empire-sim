using System;
using System.Collections.Generic;

namespace ShadowEmpire.Sim
{
    /// <summary>
    /// #34 R1 · **一个帮派的名册**（三层人口的一份）。
    ///
    /// <para>
    /// <b>惰性求值</b>：干部层开局即全预制（唯一进 P 合成与 #14 棋盘的层）；活跃层只登记
    /// **在场槽位**，卡在被 <see cref="Materialize"/> 唤醒（抽样或沿关系边）时才实例化——
    /// <see cref="MaterializedCount"/> 是这一惰性的观测点（仅测试 / 回归断言用，不进 UI）。
    /// </para>
    ///
    /// <para>
    /// <b>提拔</b>：背景层只有**可提拔计数**+**提拔序号游标**（<see cref="NextBackgroundIndex"/>，
    /// 自 0 起、**只增不减、永不复用**）。<see cref="DraftBackground"/> 按
    /// <c>social.roster.bg.&lt;faction_id&gt;.&lt;index&gt;</c> 确定性出卡——同 seed 同
    /// <c>(faction_id, index)</c> 必得同一张卡。
    /// </para>
    /// </summary>
    public sealed class FactionRoster
    {
        private readonly int _worldSeed;
        private readonly NpcRosterConfig _config;
        private readonly TuningParams _tuning;

        private readonly Dictionary<string, NpcCard> _materialized =
            new Dictionary<string, NpcCard>(StringComparer.Ordinal);

        /// <summary>初始干部层 id → 槽位序号（提拔进来的干部不在此表内）。</summary>
        private readonly Dictionary<string, int> _cadreIndex =
            new Dictionary<string, int>(StringComparer.Ordinal);

        /// <summary>活跃槽位 id → 槽位序号（**含未在场者**——沿关系边被唤醒时需实例化名册槽位）。</summary>
        private readonly Dictionary<string, int> _activeIndex =
            new Dictionary<string, int>(StringComparer.Ordinal);

        /// <summary>在册干部层 id（开局名册序；权力位兜底提拔会追加在末尾）。</summary>
        private readonly List<string> _cadreIds;

        /// <summary>初始干部层的职位（与 <see cref="_cadreIds"/> 的前 N 项同序）。</summary>
        private readonly List<FactionPosition> _cadrePositions;

        /// <summary>在场活跃卡 id（开局为字典序前 ActiveCount 个；活跃层回补追加在末尾）。</summary>
        private readonly List<string> _fieldActiveIds;

        /// <summary>
        /// 生活边环：干部层 + **全部**活跃槽位（含未在场者），Ordinal 排序。
        ///
        /// <para>
        /// 用全槽位而非在场集合，有两个理由：① 「沿生活边唤醒一个普通节点」要能命中**名册槽位**
        /// （R1 的惰性求值路径——被唤醒的卡此前不在场）；② 环不随 <c>ActiveCount</c> 变化，故
        /// MVP ↔ 完整档的**同卡边目标一致**，扩档只追加、不重采样（#34 Edge Cases）。
        /// </para>
        /// </summary>
        private readonly List<string> _edgeRingIds;

        internal FactionRoster(
            int worldSeed, NpcFactionSpec spec, NpcRosterConfig config, TuningParams tuning)
        {
            if (spec == null) throw new ArgumentNullException(nameof(spec));
            if (config == null) throw new ArgumentNullException(nameof(config));
            if (tuning == null) throw new ArgumentNullException(nameof(tuning));

            FactionId = spec.FactionId;
            _worldSeed = worldSeed;
            _config = config;
            _tuning = tuning;

            BackgroundAvailable = spec.BackgroundAvailable;
            NextBackgroundIndex = 0;

            _cadreIds = NpcRosterGenerator.CadreIds(spec);
            _cadrePositions = new List<FactionPosition>(spec.CadrePositions);
            _fieldActiveIds = NpcRosterGenerator.FieldActiveIds(spec);

            _edgeRingIds = new List<string>(_cadreIds.Count + spec.ActiveFull);
            _edgeRingIds.AddRange(_cadreIds);
            _edgeRingIds.AddRange(NpcRosterGenerator.ActiveSlotIds(spec));
            _edgeRingIds.Sort(StringComparer.Ordinal);

            for (int i = 0; i < _cadreIds.Count; i++) _cadreIndex[_cadreIds[i]] = i;
            for (int i = 0; i < spec.ActiveFull; i++)
                _activeIndex[NpcRosterGenerator.ActiveCardId(FactionId, i)] = i;

            // 干部层全预制（R1：干部层是唯一进 P 合成、唯一上棋盘的一层）
            for (int i = 0; i < _cadreIds.Count; i++) Materialize(_cadreIds[i]);
        }

        // ====================================================================
        // 只读查询
        // ====================================================================

        /// <summary>帮派 id。</summary>
        public string FactionId { get; private set; }

        /// <summary>背景层可提拔人数（提拔即扣减，#34 OQ-8：永久占用不回落）。</summary>
        public int BackgroundAvailable { get; private set; }

        /// <summary>背景层提拔序号游标（自 0 起、只增不减、永不复用）。</summary>
        public int NextBackgroundIndex { get; private set; }

        /// <summary>背景层是否还能提拔出人。</summary>
        public bool CanDraftBackground { get { return BackgroundAvailable > 0; } }

        /// <summary>在册干部层 id（含兜底提拔进来的权力位）。</summary>
        public IReadOnlyList<string> CadreIds { get { return _cadreIds; } }

        /// <summary>在场的活跃卡 id（开局为字典序前 ActiveCount 个）。</summary>
        public IReadOnlyList<string> FieldActiveIds { get { return _fieldActiveIds; } }

        /// <summary>已实例化的卡数——**惰性求值的观测点**（仅 AC 断言与回归测试用）。</summary>
        public int MaterializedCount { get { return _materialized.Count; } }

        /// <summary>已实例化的 <c>npc_id</c> 集合（Ordinal 升序，确定性迭代用）。</summary>
        public IReadOnlyList<string> MaterializedIds()
        {
            var ids = new List<string>(_materialized.Keys);
            ids.Sort(StringComparer.Ordinal);
            return ids;
        }

        /// <summary>已实例化的卡（按 <c>npc_id</c> Ordinal 升序）。</summary>
        public IEnumerable<NpcCard> MaterializedCards()
        {
            var ids = MaterializedIds();
            for (int i = 0; i < ids.Count; i++) yield return _materialized[ids[i]];
        }

        /// <summary>该 <c>npc_id</c> 是否已实例化。</summary>
        public bool IsMaterialized(string npcId)
        {
            return npcId != null && _materialized.ContainsKey(npcId);
        }

        /// <summary>
        /// 取卡；未实例化时生成并缓存（惰性求值的唯一入口）。
        /// </summary>
        /// <exception cref="ArgumentException">该 id 不属于本帮名册。</exception>
        public NpcCard Materialize(string npcId)
        {
            if (string.IsNullOrEmpty(npcId))
                throw new ArgumentException("npc_id 不得为空", nameof(npcId));

            NpcCard cached;
            if (_materialized.TryGetValue(npcId, out cached)) return cached;

            int index;
            NpcCard card;
            if (_cadreIndex.TryGetValue(npcId, out index))
            {
                card = NpcRosterGenerator.GenerateCard(
                    _worldSeed, npcId, FactionId, NpcTier.Cadre, _cadrePositions[index],
                    CadreStream(index), _config, _tuning,
                    _edgeRingIds, _cadreIds, _cadrePositions);
            }
            else if (_activeIndex.TryGetValue(npcId, out index))
            {
                card = NpcRosterGenerator.GenerateCard(
                    _worldSeed, npcId, FactionId, NpcTier.Active, null,
                    ActiveStream(index), _config, _tuning,
                    _edgeRingIds, _cadreIds, _cadrePositions);
            }
            else
            {
                throw new ArgumentException("不属于本帮名册的 npc_id：" + npcId, nameof(npcId));
            }

            _materialized[npcId] = card;
            return card;
        }

        /// <summary>已实例化时取卡，否则 null（不触发实例化）。</summary>
        public NpcCard Card(string npcId)
        {
            NpcCard card;
            return npcId != null && _materialized.TryGetValue(npcId, out card) ? card : null;
        }

        /// <summary>
        /// 某层的**在册且 alive** 人数。未实例化的活跃卡是「名册槽位」、视作 alive
        /// （这正是 #34 回补判据「活跃层 alive &lt; 目标」在开局成立的原因）。
        /// </summary>
        public int AliveCount(NpcTier tier)
        {
            IReadOnlyList<string> ids;
            switch (tier)
            {
                case NpcTier.Cadre: ids = _cadreIds; break;
                case NpcTier.Active: ids = _fieldActiveIds; break;
                default: return 0;   // 背景层是统计量、不持有卡
            }

            int alive = 0;
            for (int i = 0; i < ids.Count; i++)
            {
                NpcCard card;
                if (!_materialized.TryGetValue(ids[i], out card)) { alive++; continue; }
                if (card.Status == NpcStatus.Alive || card.Status == NpcStatus.Promoted) alive++;
            }
            return alive;
        }

        /// <summary>
        /// 权力位（<see cref="FactionPosition.Leader"/>）在册且 alive 的人数——结构上恒 ≤ 1
        /// （R2b；由 <see cref="NpcRosterConfig.Validate"/> 的「恰好一个 Leader」保证）。
        /// #36 F1 的 <c>leaders_alive</c> 即读此值。
        /// </summary>
        public int LeadersAlive
        {
            get
            {
                int n = 0;
                for (int i = 0; i < _cadreIds.Count; i++)
                {
                    NpcCard card;
                    if (!_materialized.TryGetValue(_cadreIds[i], out card)) continue;
                    if (card.Position == FactionPosition.Leader && card.Status == NpcStatus.Alive) n++;
                }
                return n;
            }
        }

        // ====================================================================
        // 写入口（状态迁移与提拔）
        // ====================================================================

        /// <summary>写一张卡的状态（死亡 / 逮捕 / 变节 / 回归 alive）。未实例化时先实例化。</summary>
        public NpcCard SetStatus(string npcId, NpcStatus status)
        {
            var card = Materialize(npcId);
            card.Status = status;
            return card;
        }

        /// <summary>
        /// 把一名成员升入干部层占据给定职位。
        ///
        /// <para>
        /// 这是 #34 R1「`tier: cadre` 槽位禁止提拔」的**唯一例外**的执行入口，且**只为权力位
        /// （<see cref="FactionPosition.Leader"/>）开口**：#36 的继位者必在真空窗口内被填上，
        /// 而功能位（军师 / 财务 / 打手头子 / 外围联络）与 #35 剧本选角**不享受**此例外——
        /// 「财务死了就是空缺，不能凭空长出一个财务」依然成立。
        /// </para>
        ///
        /// <para>
        /// 升层**不撑大名册**：该 id 退出活跃层在场集合、追加进干部层名册，两处计数各自守恒。
        /// 已是干部层时只改职位。
        /// </para>
        /// </summary>
        public NpcCard PromoteToCadre(string npcId, FactionPosition position)
        {
            var card = Materialize(npcId);

            if (card.Tier != NpcTier.Cadre)
            {
                card.Tier = NpcTier.Cadre;
                _fieldActiveIds.Remove(npcId);
                if (!_cadreIds.Contains(npcId)) _cadreIds.Add(npcId);
            }

            card.Position = position;
            return card;
        }

        /// <summary>
        /// 从**背景层确定性提拔**一人（#34 活跃层回补 / #36 权力位兜底）。
        ///
        /// <para>
        /// 提出来的人升入 <paramref name="targetTier"/> 层并成为在册成员（活跃层回补追加进
        /// 在场集合；权力位兜底追加进干部层名册）；其 <c>tier</c> 记为新层、**无任何关系边**、
        /// <c>personal_h = 0</c>。可提拔人数耗尽后本方法抛异常——调用方应先读
        /// <see cref="CanDraftBackground"/>（#34 执行序① 的「先回补、再判不足 2 张」）。
        /// </para>
        /// </summary>
        /// <exception cref="InvalidOperationException">背景层已无可提拔者。</exception>
        public NpcCard DraftBackground(NpcTier targetTier, FactionPosition? position = null)
        {
            if (BackgroundAvailable <= 0)
            {
                throw new InvalidOperationException(
                    FactionId + " 背景层已无可提拔者（可提拔人数耗尽；#34 OQ-8 永久占用不回落）");
            }

            int index = NextBackgroundIndex;
            var card = NpcRosterGenerator.GenerateDraftedCard(
                _worldSeed, FactionId, index, targetTier, position, _config);

            NextBackgroundIndex = index + 1;
            BackgroundAvailable--;
            _materialized[card.NpcId] = card;

            if (targetTier == NpcTier.Cadre) _cadreIds.Add(card.NpcId);
            else if (targetTier == NpcTier.Active) _fieldActiveIds.Add(card.NpcId);

            return card;
        }

        // ====================================================================

        private string CadreStream(int index)
        {
            return "social.roster." + FactionId + "." + index.ToString(
                System.Globalization.CultureInfo.InvariantCulture);
        }

        private string ActiveStream(int index)
        {
            return "social.active." + FactionId + "." + index.ToString(
                System.Globalization.CultureInfo.InvariantCulture);
        }
    }
}
