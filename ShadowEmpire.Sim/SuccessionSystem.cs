using System;
using System.Collections.Generic;

namespace ShadowEmpire.Sim
{
    /// <summary>#36 F2 · 一名继位候选（池内元素）。</summary>
    public sealed class SuccessionCandidate
    {
        /// <summary>候选的 <c>npc_id</c>。</summary>
        public string NpcId { get; set; }

        /// <summary>是否来自干部层（段 1）；否则来自活跃层（段 2）或兜底提拔（段 3）。</summary>
        public bool FromCadre { get; set; }

        /// <summary>是否为背景层兜底提拔的「无名之辈」（段 3）。</summary>
        public bool Drafted { get; set; }

        /// <summary>F2 的 `authority_i`（四项加权 + 玩家 `boost`）。</summary>
        public float Authority { get; set; }

        /// <summary>声望 0–100。</summary>
        public float Prestige { get; set; }

        /// <summary>关系网度中心性 ≥ 0。</summary>
        public float Centrality { get; set; }

        /// <inheritdoc/>
        public override string ToString()
        {
            return NpcId;
        }
    }

    /// <summary>
    /// #36 F2 · **候选池**（构造时即按 `authority` 降序、并列 `npc_id` 字典序排定——确定性排序）。
    /// </summary>
    public sealed class CandidatePool
    {
        private readonly List<SuccessionCandidate> _candidates;
        private readonly List<string> _ids;

        /// <summary>构造（**自动排序**，传入顺序不影响结果）。</summary>
        public CandidatePool(string factionId, IList<SuccessionCandidate> candidates)
        {
            if (string.IsNullOrEmpty(factionId))
                throw new ArgumentException("factionId 不得为空", nameof(factionId));

            FactionId = factionId;
            _candidates = candidates == null
                ? new List<SuccessionCandidate>()
                : new List<SuccessionCandidate>(candidates);

            _candidates.Sort((a, b) =>
            {
                int byAuthority = b.Authority.CompareTo(a.Authority);
                if (byAuthority != 0) return byAuthority;
                return string.CompareOrdinal(a.NpcId, b.NpcId);
            });

            _ids = new List<string>(_candidates.Count);
            for (int i = 0; i < _candidates.Count; i++) _ids.Add(_candidates[i].NpcId);
        }

        /// <summary>所属帮派。</summary>
        public string FactionId { get; private set; }

        /// <summary>候选（已排序）。</summary>
        public IReadOnlyList<SuccessionCandidate> Candidates { get { return _candidates; } }

        /// <summary>候选 id（同序）。</summary>
        public IReadOnlyList<string> CandidateIds { get { return _ids; } }

        /// <summary>候选数。</summary>
        public int Count { get { return _candidates.Count; } }

        /// <summary>
        /// 池是否为空。**空不是停机理由**——F2 的兜底段（背景层提拔）保证正常局面下
        /// `|pool| ≥ 1`；唯一的例外是背景层可提拔数也已耗尽（转 `extinction`）。
        /// </summary>
        public bool IsEmpty { get { return _candidates.Count == 0; } }

        /// <summary>池内是否含该 id。</summary>
        public bool Contains(string npcId)
        {
            for (int i = 0; i < _ids.Count; i++)
            {
                if (string.Equals(_ids[i], npcId, StringComparison.Ordinal)) return true;
            }
            return false;
        }
    }

    /// <summary>#36 · 单帮一次 tick 的推进结果。</summary>
    public sealed class SuccessionStepResult
    {
        /// <summary>帮派。</summary>
        public string FactionId { get; set; }

        /// <summary>本次 tick。</summary>
        public int Tick { get; set; }

        /// <summary>推进结束后的状态。</summary>
        public SuccessionState State { get; set; }

        /// <summary>本 tick 是否**进入**真空（`stable → vacant → contest`，同 tick 完成）。</summary>
        public bool EnteredVacancy { get; set; }

        /// <summary>前老大在定鼎前回归，继位取消。</summary>
        public bool LeaderReturned { get; set; }

        /// <summary>本 tick 是否完成定鼎。</summary>
        public bool Settled { get; set; }

        /// <summary>名册耗尽、转 #18 覆灭（`destroyed_by = extinction`）。</summary>
        public bool Extinction { get; set; }

        /// <summary>定鼎上位者的 id（<see cref="Settled"/> 为真时有值）。</summary>
        public string SettledLeaderId { get; set; }

        /// <summary>当前窗口长度（回合）。</summary>
        public int DeadlineTurns { get; set; }

        /// <summary>累计候选折损次数。</summary>
        public int ExtendCount { get; set; }

        /// <summary>`deadline_turns > window_turns`（「这道真空比正常久」）。</summary>
        public bool Prolonged { get; set; }
    }

    /// <summary>
    /// #36 F4 · **真空期惩罚**（纯函数输出，本系统不写台账）。
    ///
    /// <para>
    /// 三项都不新增掷骰、不新增公式管线——真空只是一组**输入修正**，世界的反应仍由既有系统
    /// 算出来（R6）。
    /// </para>
    /// </summary>
    public sealed class VacancyPenalty
    {
        /// <summary>议程数组里 `warfare` 的下标（`μ_vac` 只施于它）。</summary>
        public const int WarfareAgendaIndex = 1;

        /// <summary>帮派。</summary>
        public string FactionId { get; set; }

        /// <summary>战力折减系数 `κ_vac`（0.55–0.80，分族）。</summary>
        public float KappaVac { get; set; }

        /// <summary>warfare 议程乘数 `μ_vac`（&lt; 1 = 内斗↑）。</summary>
        public float MuVac { get; set; }

        /// <summary>邻居趁虚的闸门加成。</summary>
        public float NeighborGateBonus { get; set; }

        /// <summary>`P_vac = P_recompute × κ_vac`（R6 ①；#4 台账只接受写入后的结果）。</summary>
        public float PowerFromRecompute(float powerRecompute)
        {
            return powerRecompute * KappaVac;
        }

        /// <summary>邻居对该帮 `expansion` / `warfare` 意图的闸门乘数 `1 + bonus`（R6 ③）。</summary>
        public float NeighborGateMultiplier
        {
            get { return 1f + NeighborGateBonus; }
        }

        /// <summary>
        /// 玩家对该帮行动时的 `a` / `E` 抗性折减（R7① **复用同一 κ_vac**，不新增常量）。
        /// </summary>
        public float PlayerResistMultiplier
        {
            get { return KappaVac; }
        }

        /// <summary>
        /// 议程重归一化（F4）：`μ_vac` 只施于 `warfare`，其余系数为 1，
        /// `w'_k = m_k · w_k / Σ_j (m_j · w_j)`。返回新数组，**不改入参**。
        /// </summary>
        public float[] RenormalizeAgendas(float[] agendas)
        {
            if (agendas == null) throw new ArgumentNullException(nameof(agendas));
            if (agendas.Length <= WarfareAgendaIndex)
                throw new ArgumentException(
                    "议程数组长度必须 > " + WarfareAgendaIndex + "：" + agendas.Length);

            float denominator = 0f;
            for (int i = 0; i < agendas.Length; i++)
            {
                float m = i == WarfareAgendaIndex ? MuVac : 1f;
                denominator += m * agendas[i];
            }

            var result = new float[agendas.Length];
            if (denominator <= 0f)
            {
                // 全零议程：不做静默修复，保持全零（调用方应断言 Σw = 1）
                for (int i = 0; i < agendas.Length; i++) result[i] = 0f;
                return result;
            }

            for (int i = 0; i < agendas.Length; i++)
            {
                float m = i == WarfareAgendaIndex ? MuVac : 1f;
                result[i] = m * agendas[i] / denominator;
            }
            return result;
        }
    }

    /// <summary>
    /// #36 权力真空与继位 · **状态机与六条公式**。
    ///
    /// <para>
    /// <b>状态机</b>（GDD「States and Transitions」）：<c>stable → vacant → contest → settled → stable</c>。
    /// <see cref="SuccessionState.Vacant"/> 与 <see cref="SuccessionState.Settled"/> 都**不在 tick
    /// 间存活**——前者是判定成立的那一 tick（同 tick 即转 contest），后者是定鼎的瞬态（即刻转
    /// stable）。tick 之间唯一存活的是 <see cref="SuccessionState.Contest"/>。
    /// </para>
    ///
    /// <para>
    /// <b>职责边界</b>：本系统只持有 `vacancy` / `contest` / `deadline` / `puppet` 四组字段与
    /// 状态机，以及 `Leader` 位的增删写权限（#34 只读名册、#4 只重算 P）。台账 `P` / `w`、
    /// 指挥官效忠、覆灭流程一律走 <see cref="ISuccessionHost"/> 与 <see cref="VacancyPenalty"/>。
    /// </para>
    /// </summary>
    public sealed class SuccessionSystem
    {
        private readonly NpcRoster _roster;
        private readonly SuccessionConfig _config;
        private readonly ISuccessionHost _host;
        private readonly int _worldSeed;
        private readonly TuningParams _tuning;

        private readonly List<string> _factionOrder = new List<string>();
        private readonly Dictionary<string, FactionVacancy> _vacancies =
            new Dictionary<string, FactionVacancy>(StringComparer.Ordinal);

        /// <summary>构造。</summary>
        /// <param name="roster">#34 名册（`Leader` 位的增删由本系统写）。</param>
        /// <param name="config">配置（分族表必须覆盖名册的每一个帮派）。</param>
        /// <param name="host">外部状态宿主；省略时用 <see cref="NullSuccessionHost"/>。</param>
        /// <param name="worldSeed">世界种子。</param>
        /// <param name="tuning">调参（只用于 `position_weight`）；省略时取名册的。</param>
        public SuccessionSystem(
            NpcRoster roster,
            SuccessionConfig config,
            ISuccessionHost host,
            int worldSeed,
            TuningParams tuning = null)
        {
            if (roster == null) throw new ArgumentNullException(nameof(roster));
            if (config == null) throw new ArgumentNullException(nameof(config));

            _roster = roster;
            _config = config;
            _host = host ?? NullSuccessionHost.Instance;
            _worldSeed = worldSeed;
            _tuning = tuning ?? roster.Tuning ?? new TuningParams();

            config.Validate(roster.FactionIds);

            var ids = roster.FactionIds;
            for (int i = 0; i < ids.Count; i++)
            {
                _factionOrder.Add(ids[i]);
                _vacancies[ids[i]] = new FactionVacancy(ids[i]);
            }
        }

        /// <summary>世界种子。</summary>
        public int WorldSeed { get { return _worldSeed; } }

        /// <summary>配置。</summary>
        public SuccessionConfig Config { get { return _config; } }

        /// <summary>名册。</summary>
        public NpcRoster Roster { get { return _roster; } }

        /// <summary>帮派（配置序，确定性迭代）。</summary>
        public IReadOnlyList<string> FactionIds { get { return _factionOrder; } }

        /// <summary>取某帮的真空记录。</summary>
        /// <exception cref="KeyNotFoundException">名册里没有该帮。</exception>
        public FactionVacancy Vacancy(string factionId)
        {
            FactionVacancy v;
            if (factionId == null || !_vacancies.TryGetValue(factionId, out v))
                throw new KeyNotFoundException("未登记帮派：" + factionId);
            return v;
        }

        /// <summary>取某帮的状态。</summary>
        public SuccessionState State(string factionId)
        {
            return Vacancy(factionId).State;
        }

        /// <summary>推进**全部帮派**一个 tick（顺序 = 名册配置序，确定性）。</summary>
        public IReadOnlyList<SuccessionStepResult> TickAll(int tick)
        {
            var results = new List<SuccessionStepResult>(_factionOrder.Count);
            for (int i = 0; i < _factionOrder.Count; i++)
            {
                results.Add(Tick(_factionOrder[i], tick));
            }
            return results;
        }

        /// <summary>
        /// 推进**一个帮派**一个 tick：F1 真空判定 → R2b 槽位让位 → F2 候选池 → 折损延长 →
        /// 到期定鼎 / 回归复位 / 覆灭。
        /// </summary>
        public SuccessionStepResult Tick(string factionId, int tick)
        {
            var v = Vacancy(factionId);
            var roster = _roster.Faction(factionId);

            var result = new SuccessionStepResult { FactionId = factionId, Tick = tick };

            switch (v.State)
            {
                case SuccessionState.Stable:
                    // F1 · vacancy_detect：leaders_alive = 0 ∧ 不在 R2 的三种排除情形内
                    if (roster.LeadersAlive == 0 && _host.CanSucceed(factionId))
                        EnterVacancy(factionId, tick, result);
                    break;

                case SuccessionState.Contest:
                {
                    // 老大回归（保释 / 释放 / 策反回来）→ 继位取消
                    if (TryReturnPreviousLeader(factionId, result)) break;

                    var pool = BuildCandidatePool(factionId);
                    pool = EnsureDraftFallback(factionId, pool, result);
                    if (result.Extinction) break;

                    UpdateExtends(factionId, pool, result);

                    if (tick >= v.DeadlineTick)
                        Settle(factionId, pool, tick, result);
                    break;
                }

                default:
                    // Vacant / Settled 不在 tick 间存活；若被外部写进该状态，视为异常输入
                    throw new InvalidOperationException(
                        factionId + " 处于不该存活的瞬态：" + v.State);
            }

            result.State = v.State;
            result.DeadlineTurns = v.DeadlineTurns;
            result.ExtendCount = v.ExtendCount;
            result.Prolonged = v.Prolonged;
            return result;
        }

        // ====================================================================
        // F2 · candidate_pool
        // ====================================================================

        /// <summary>
        /// F2 · 构造候选池。三段拼接（干部层非 Leader alive → 活跃层过门槛者 → 兜底提拔），
        /// 段内按 `authority` 降序、并列 `npc_id` 字典序（确定性）。
        /// </summary>
        public CandidatePool BuildCandidatePool(string factionId)
        {
            var roster = _roster.Faction(factionId);
            var v = _vacancies[factionId];
            var rule = _config.QualifyFor(factionId);
            var cadreAlive = CollectAliveCadre(roster);

            var list = new List<SuccessionCandidate>();

            // ---- 段 1：干部层 alive 的非 Leader 成员（权威基础最自然）----
            var cadreIds = roster.CadreIds;
            for (int i = 0; i < cadreIds.Count; i++)
            {
                var card = roster.Materialize(cadreIds[i]);
                if (card.Status != NpcStatus.Alive) continue;
                if (card.Position == FactionPosition.Leader) continue;
                if (card.Position == FactionPosition.Vacated) continue;
                list.Add(MakeCandidate(factionId, card, true, false, cadreAlive));
            }

            // ---- 段 2：活跃层 alive 且过该帮门槛者 ----
            var activeIds = roster.FieldActiveIds;
            for (int i = 0; i < activeIds.Count; i++)
            {
                var card = roster.Materialize(activeIds[i]);
                if (card.Status != NpcStatus.Alive) continue;
                if (card.Prestige < rule.MinPrestige) continue;
                if (rule.ContractOnly
                    && SuccessionFacts.ContractRank(_worldSeed, card.NpcId) <= 0) continue;
                list.Add(MakeCandidate(factionId, card, false, false, cadreAlive));
            }

            // ---- 段 3：兜底（仅当 1+2 皆空；`|pool| ≥ 1` 是本系统最硬的不变量）----
            if (list.Count == 0 && v.DraftedCandidateId != null)
            {
                var card = roster.Materialize(v.DraftedCandidateId);
                if (card.Status == NpcStatus.Alive)
                    list.Add(MakeCandidate(factionId, card, false, true, cadreAlive));
            }

            return new CandidatePool(factionId, list);
        }

        // ====================================================================
        // F3 · succession_resolve
        // ====================================================================

        /// <summary>
        /// F3 · 在池内定鼎，返回上位者 `npc_id`。**只读**（不写名册、不写真空记录）——
        /// 副作用只在 <see cref="Tick"/> 的定鼎路径里发生。
        /// </summary>
        /// <exception cref="InvalidOperationException">池为空（应先走兜底提拔）。</exception>
        public string ResolveLeader(string factionId, CandidatePool pool, int tick)
        {
            if (pool == null) throw new ArgumentNullException(nameof(pool));
            if (pool.IsEmpty)
                throw new InvalidOperationException(
                    factionId + " 候选池为空——定鼎无解（应先走 F2 段 3 的兜底提拔）");

            switch (_config.ModeFor(factionId))
            {
                case SuccessionMode.Brawl: return ResolveBrawl(factionId, pool);
                case SuccessionMode.Council: return ResolveCouncil(factionId, pool);
                case SuccessionMode.Protocol: return ResolveProtocol(factionId, pool);
                case SuccessionMode.Oracle: return ResolveOracle(factionId, pool, tick);
                case SuccessionMode.Clan: return ResolveClan(factionId, pool);
                case SuccessionMode.Contract: return ResolveContract(factionId, pool);
                default:
                    throw new ArgumentOutOfRangeException(
                        nameof(pool), "未知继位方式：" + _config.ModeFor(factionId));
            }
        }

        // ====================================================================
        // F4 · vacancy_penalty（纯函数）
        // ====================================================================

        /// <summary>取某帮的真空期惩罚修正（不做任何写回）。</summary>
        public VacancyPenalty ComputePenalty(string factionId)
        {
            return new VacancyPenalty
            {
                FactionId = factionId,
                KappaVac = _config.KappaVacFor(factionId),
                MuVac = _config.MuVacFor(factionId),
                NeighborGateBonus = _config.NeighborGateBonus,
            };
        }

        // ====================================================================
        // 内部 · F1 / R2b
        // ====================================================================

        private void EnterVacancy(string factionId, int tick, SuccessionStepResult result)
        {
            var roster = _roster.Faction(factionId);
            var v = _vacancies[factionId];

            // extend_count 的沿用：AC「新老大在上任**当回合**即被刺杀 → 沿用上一轮」
            bool immediateReopen = v.LastSettledTick >= 0
                && (tick - v.LastSettledTick) < _config.TicksPerTurn;
            if (!immediateReopen)
            {
                v.ExtendCount = 0;
                v.DraftedCandidateId = null;
            }

            v.State = SuccessionState.Contest;   // vacant 不停留：同 tick 即转 contest
            v.VacancySinceTick = tick;
            v.Prolonged = false;
            v.Puppet = false;
            v.SettledLeaderId = null;
            v.PreviousLeaderId = FindLeaderCardId(roster);

            // R2b · 槽位让位（槽位腾空是「结构上恒 ≤ 1 个 Leader」的实现方式）
            if (v.PreviousLeaderId != null)
            {
                var previous = roster.Materialize(v.PreviousLeaderId);
                previous.Position = FactionPosition.Vacated;
            }

            RefreshDeadline(v);

            var pool = BuildCandidatePool(factionId);
            v.LastPoolIds = new List<string>(pool.CandidateIds);

            pool = EnsureDraftFallback(factionId, pool, result);
            if (result.Extinction) return;

            v.LastPoolIds = new List<string>(pool.CandidateIds);
            result.EnteredVacancy = true;
        }

        /// <summary>找出当前占 `Leader` 槽的干部层成员（任何 status），供让位与回归复位。</summary>
        private static string FindLeaderCardId(FactionRoster roster)
        {
            var ids = roster.CadreIds;
            for (int i = 0; i < ids.Count; i++)
            {
                var card = roster.Materialize(ids[i]);
                if (card.Position == FactionPosition.Leader) return ids[i];
            }
            return null;
        }

        private bool TryReturnPreviousLeader(string factionId, SuccessionStepResult result)
        {
            var v = _vacancies[factionId];
            if (v.PreviousLeaderId == null) return false;

            var roster = _roster.Faction(factionId);
            var previous = roster.Materialize(v.PreviousLeaderId);
            if (previous.Status != NpcStatus.Alive) return false;

            // R2b 回归复位：槽仍空 → position 复原为 Leader，本状态机中止
            previous.Position = FactionPosition.Leader;

            v.State = SuccessionState.Stable;
            v.VacancySinceTick = -1;
            v.DeadlineTick = -1;
            v.ExtendCount = 0;
            v.Prolonged = false;
            v.LastPoolIds = new List<string>();
            v.DraftedCandidateId = null;

            result.LeaderReturned = true;
            return true;
        }

        // ====================================================================
        // 内部 · F5
        // ====================================================================

        private void UpdateExtends(
            string factionId, CandidatePool pool, SuccessionStepResult result)
        {
            var v = _vacancies[factionId];

            // 折损 = 上一轮看到过、这一轮已不在池内的候选（死亡 / 逮捕 / 变节 / 贬出）
            int lost = 0;
            for (int i = 0; i < v.LastPoolIds.Count; i++)
            {
                if (!pool.Contains(v.LastPoolIds[i])) lost++;
            }

            if (lost > 0)
            {
                v.ExtendCount += lost;
                v.LastPoolIds = new List<string>(pool.CandidateIds);
            }

            RefreshDeadline(v);
        }

        private void RefreshDeadline(FactionVacancy v)
        {
            int turns = _config.WindowTurns + v.ExtendCount * _config.ExtendTurns;
            if (turns > _config.ProlongedCapTurns) turns = _config.ProlongedCapTurns;

            v.DeadlineTurns = turns;
            v.Prolonged = turns > _config.WindowTurns;
            v.DeadlineTick = v.VacancySinceTick + turns * _config.TicksPerTurn;
        }

        // ====================================================================
        // 内部 · 定鼎与覆灭
        // ====================================================================

        private void Settle(
            string factionId, CandidatePool pool, int tick, SuccessionStepResult result)
        {
            var roster = _roster.Faction(factionId);
            var v = _vacancies[factionId];

            string winnerId = ResolveLeader(factionId, pool, tick);
            var winner = roster.Materialize(winnerId);
            bool drafted = v.DraftedCandidateId != null
                && string.Equals(v.DraftedCandidateId, winnerId, StringComparison.Ordinal);

            // F6 次序铁律：**先清零前任字段，再写现任**——`puppet` 的清零与置位同刻发生，
            // 次序颠倒会把玩家刚扶上去的傀儡当场清掉。
            v.Puppet = false;

            // 占 `Leader` 位（活跃层 / 兜底提拔者需升入干部层）
            if (winner.Tier != NpcTier.Cadre) roster.PromoteToCadre(winnerId, FactionPosition.Leader);
            else winner.Position = FactionPosition.Leader;
            winner.Status = NpcStatus.Alive;

            v.Puppet = _host.IsPlayerPuppetCandidate(factionId, winnerId);
            v.SettledLeaderId = winnerId;

            var settlement = new SuccessionSettlement
            {
                FactionId = factionId,
                NewLeaderId = winnerId,
                PreviousLeaderId = v.PreviousLeaderId,
                Puppet = v.Puppet,
                DraftedFromBackground = drafted,
                VacancyTicks = v.VacancyTicks(tick),
                ExtendCount = v.ExtendCount,
                WasProlonged = v.Prolonged,
            };

            // 干部层功能位的空缺清单**原样保留**——本系统不做任何补员，故无需操作。
            // 继承的台账字段（h / E / res / a / 账单 / destroyed_tick）与指挥官重掷一并交给宿主。
            v.State = SuccessionState.Stable;
            v.VacancySinceTick = -1;
            v.DeadlineTick = -1;
            v.LastPoolIds = new List<string>();
            v.DraftedCandidateId = null;
            v.PreviousLeaderId = null;
            v.LastSettledTick = tick;
            v.SuccessionsCompleted++;

            _host.OnLeaderSettled(settlement);

            result.Settled = true;
            result.SettledLeaderId = winnerId;
        }

        private void Extinction(string factionId, SuccessionStepResult result)
        {
            var v = _vacancies[factionId];

            // 「事实上解体」不是权力真空——是帮派不存在了，故不与「权力不真空」公理冲突。
            v.State = SuccessionState.Stable;
            v.VacancySinceTick = -1;
            v.DeadlineTick = -1;
            v.LastPoolIds = new List<string>();
            v.DraftedCandidateId = null;

            result.Extinction = true;
            _host.OnExtinction(factionId);
        }

        /// <summary>
        /// F2 段 3 的执行：池空时从背景层确定性提拔一名「无名之辈」入池。
        /// 提拔为**活跃层**卡（不提前占 `Leader` 位——R2b 要求「该槽在定鼎前恒为空」），
        /// 定鼎选中它时才由 <see cref="FactionRoster.PromoteToCadre"/> 升入干部层。
        /// </summary>
        private CandidatePool EnsureDraftFallback(
            string factionId, CandidatePool pool, SuccessionStepResult result)
        {
            if (!pool.IsEmpty) return pool;

            var v = _vacancies[factionId];
            var roster = _roster.Faction(factionId);

            if (v.DraftedCandidateId == null)
            {
                if (!roster.CanDraftBackground)
                {
                    // 名册（含背景层）全部耗尽 → 兜底无从发生，F2 的 |pool| ≥ 1 失去前提
                    Extinction(factionId, result);
                    return pool;
                }

                var drafted = roster.DraftBackground(NpcTier.Active);
                v.DraftedCandidateId = drafted.NpcId;
            }

            return BuildCandidatePool(factionId);
        }

        // ====================================================================
        // 内部 · 候选构造
        // ====================================================================

        private SuccessionCandidate MakeCandidate(
            string factionId,
            NpcCard card,
            bool fromCadre,
            bool drafted,
            List<NpcCard> cadreAlive)
        {
            var w = _config.Authority;

            float positionWeight = fromCadre && card.Position.HasValue
                ? FactionPowerModel.PositionWeight(card.Position.Value, _tuning)
                : _config.ActiveBasePosition;

            float edgeSum = 0f;
            for (int i = 0; i < cadreAlive.Count; i++)
            {
                edgeSum += SuccessionFacts.MaxEdgeStrength(card, cadreAlive[i].NpcId);
            }

            float authority = w.Position * positionWeight
                + w.Prestige * (card.Prestige / 100f)
                + w.Centrality * (float)Math.Sqrt(Math.Max(0f, card.Centrality))
                + w.EdgeBonus * (edgeSum / 10f)
                + _host.CandidateBoost(factionId, card.NpcId);

            return new SuccessionCandidate
            {
                NpcId = card.NpcId,
                FromCadre = fromCadre,
                Drafted = drafted,
                Authority = authority,
                Prestige = card.Prestige,
                Centrality = card.Centrality,
            };
        }

        /// <summary>干部层 alive 成员（真空期 `Leader` 位必空，故其中不会有 Leader）。</summary>
        private static List<NpcCard> CollectAliveCadre(FactionRoster roster)
        {
            var ids = roster.CadreIds;
            var list = new List<NpcCard>(ids.Count);
            for (int i = 0; i < ids.Count; i++)
            {
                var card = roster.Materialize(ids[i]);
                if (card.Status == NpcStatus.Alive) list.Add(card);
            }
            return list;
        }

        /// <summary>
        /// `council` / `oracle` 共用的「长老」定义：干部层 `alive` 且 `position ≠ Leader`
        /// （真空期权力位空缺，故投票人集合 = 干部层非 Leader alive）。
        /// </summary>
        private static List<NpcCard> CollectElders(FactionRoster roster)
        {
            var ids = roster.CadreIds;
            var list = new List<NpcCard>(ids.Count);
            for (int i = 0; i < ids.Count; i++)
            {
                var card = roster.Materialize(ids[i]);
                if (card.Status != NpcStatus.Alive) continue;
                if (card.Position == FactionPosition.Leader) continue;
                if (card.Position == FactionPosition.Vacated) continue;
                list.Add(card);
            }
            return list;
        }

        // ====================================================================
        // 内部 · 六种继位方式
        // ====================================================================

        /// <summary>
        /// `brawl` 械斗夺位：池按序两两配对、高 `q` 者晋级，逐轮至冠军；`|pool| = 1` 直接上位。
        ///
        /// <para>
        /// <b>与 GDD 的偏差（已标注）</b>：GDD 写的流名是
        /// <c>succession.brawl.&lt;faction&gt;.&lt;round&gt;</c>，不含候选——那样同一轮内所有候选取到
        /// **同一个** `U`，`χ` 爆冷项对所有候选同向缩放、**不产生爆冷**。此处补 <c>npc_id</c> 使
        /// 爆冷真正生效（用户 2026-09-27 裁定）。
        /// </para>
        /// </summary>
        private string ResolveBrawl(string factionId, CandidatePool pool)
        {
            var current = new List<SuccessionCandidate>(pool.Candidates);
            int round = 0;

            while (current.Count > 1)
            {
                var next = new List<SuccessionCandidate>((current.Count + 1) / 2);
                for (int i = 0; i + 1 < current.Count; i += 2)
                {
                    double qa = BrawlScore(factionId, current[i], round);
                    double qb = BrawlScore(factionId, current[i + 1], round);

                    if (qa > qb) next.Add(current[i]);
                    else if (qb > qa) next.Add(current[i + 1]);
                    else next.Add(string.CompareOrdinal(
                        current[i].NpcId, current[i + 1].NpcId) <= 0 ? current[i] : current[i + 1]);
                }

                // 奇数个候选：末位轮空晋级
                if (current.Count % 2 == 1) next.Add(current[current.Count - 1]);

                current = next;
                round++;
            }

            return current[0].NpcId;
        }

        private double BrawlScore(string factionId, SuccessionCandidate c, int round)
        {
            var rng = new SimRNG(
                _worldSeed,
                "succession.brawl." + factionId + "."
                + round.ToString(System.Globalization.CultureInfo.InvariantCulture)
                + "." + c.NpcId);

            float u = rng.NextFloat(0f, 1f);
            return c.Authority * (1.0 + _config.BrawlChance * (u - 0.5));
        }

        /// <summary>
        /// `council` 长老议定：每位长老投一票给「资历 + 声望 + 与自己的关系」综合最高者。
        /// **投票人集合为空时** `score_i` 全为 0 → 退化为按 F2 序取 `pool[0]`。
        /// </summary>
        private string ResolveCouncil(string factionId, CandidatePool pool)
        {
            var roster = _roster.Faction(factionId);
            var elders = CollectElders(roster);
            if (elders.Count == 0) return pool.Candidates[0].NpcId;

            var w = _config.Council;
            var votes = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < pool.Candidates.Count; i++)
                votes[pool.Candidates[i].NpcId] = 0;

            for (int e = 0; e < elders.Count; e++)
            {
                var elder = elders[e];
                string best = null;
                double bestScore = double.NegativeInfinity;

                for (int i = 0; i < pool.Candidates.Count; i++)
                {
                    var c = pool.Candidates[i];
                    double score = w.Seniority * SuccessionFacts.Seniority(_worldSeed, c.NpcId)
                        + w.Prestige * (c.Prestige / 100.0)
                        + w.Affinity * (SuccessionFacts.MaxEdgeStrength(elder, c.NpcId) / 3.0);

                    bool better = score > bestScore;
                    if (!better && score == bestScore && best != null
                        && string.CompareOrdinal(c.NpcId, best) < 0) better = true;

                    if (better)
                    {
                        bestScore = score;
                        best = c.NpcId;
                    }
                }

                if (best != null) votes[best] = votes[best] + 1;
            }

            string winner = pool.Candidates[0].NpcId;
            int winnerVotes = votes[winner];
            for (int i = 1; i < pool.Candidates.Count; i++)
            {
                string id = pool.Candidates[i].NpcId;
                int v = votes[id];
                if (v > winnerVotes
                    || (v == winnerVotes && string.CompareOrdinal(id, winner) < 0))
                {
                    winner = id;
                    winnerVotes = v;
                }
            }
            return winner;
        }

        /// <summary>
        /// `protocol` 协议投票：全网 alive 节点按关系强度计票；
        /// **并列时取 `authority` 较低者**（CONSTANT——弱连接网络选出最「可协商」而非最强的人）。
        /// </summary>
        private string ResolveProtocol(string factionId, CandidatePool pool)
        {
            var roster = _roster.Faction(factionId);

            var best = pool.Candidates[0];
            float bestScore = SuccessionFacts.IncomingEdgeStrength(roster, best.NpcId);

            for (int i = 1; i < pool.Candidates.Count; i++)
            {
                var c = pool.Candidates[i];
                float score = SuccessionFacts.IncomingEdgeStrength(roster, c.NpcId);

                if (score > bestScore)
                {
                    best = c;
                    bestScore = score;
                }
                else if (score == bestScore && c.Authority < best.Authority)
                {
                    best = c;
                }
            }

            return best.NpcId;
        }

        /// <summary>
        /// `oracle` 神谕指定：`U &lt; p_oracle` → 长老会指定者（`authority` 最高者 = `pool[0]`）；
        /// 否则**条件重映射**在池内选中（GDD 明确禁用 `floor(U·|pool|)`——那会让 `pool[0]` 永不被
        /// 纯神谕选中）。
        ///
        /// <para>
        /// <b>偏差标注</b>：GDD 的流名占位 `<cycle>` 未定义，此处取 `vacancy_since_tick`
        /// （同一轮真空同一档，不同轮不重号）。
        /// </para>
        /// </summary>
        private string ResolveOracle(string factionId, CandidatePool pool, int tick)
        {
            var v = _vacancies[factionId];
            int cycle = v.VacancySinceTick >= 0 ? v.VacancySinceTick : tick;

            var rng = new SimRNG(
                _worldSeed,
                "succession.oracle." + factionId + "."
                + cycle.ToString(System.Globalization.CultureInfo.InvariantCulture));
            float u = rng.NextFloat(0f, 1f);

            if (u < _config.OracleProbability) return pool.Candidates[0].NpcId;

            float span = 1f - _config.OracleProbability;
            if (span <= 0f) return pool.Candidates[0].NpcId;

            int idx = (int)(((u - _config.OracleProbability) / span) * pool.Count);
            if (idx >= pool.Count) idx = pool.Count - 1;
            if (idx < 0) idx = 0;
            return pool.Candidates[idx].NpcId;
        }

        /// <summary>
        /// `clan` 家族内推：按 `kin` 边强度加权，家族外候选乘 `outsider_penalty`。
        /// </summary>
        private string ResolveClan(string factionId, CandidatePool pool)
        {
            var roster = _roster.Faction(factionId);
            var cadreAlive = CollectAliveCadre(roster);
            var w = _config.Clan;

            var best = pool.Candidates[0];
            double bestScore = ClanScore(roster, cadreAlive, best, w);

            for (int i = 1; i < pool.Candidates.Count; i++)
            {
                var c = pool.Candidates[i];
                double score = ClanScore(roster, cadreAlive, c, w);

                if (score > bestScore
                    || (score == bestScore && string.CompareOrdinal(c.NpcId, best.NpcId) < 0))
                {
                    best = c;
                    bestScore = score;
                }
            }

            return best.NpcId;
        }

        private double ClanScore(
            FactionRoster roster,
            List<NpcCard> cadreAlive,
            SuccessionCandidate candidate,
            SuccessionClanWeights w)
        {
            var card = roster.Materialize(candidate.NpcId);

            double sum = 0.0;
            for (int i = 0; i < cadreAlive.Count; i++)
            {
                sum += SuccessionFacts.KinEdgeStrength(card, cadreAlive[i].NpcId);
            }

            double familyFactor = SuccessionFacts.IsFamily(card) ? 1.0 : w.OutsiderPenalty;
            return sum * familyFactor * w.Kin;
        }

        /// <summary>
        /// `contract` 董事会合同继承：按合同链层级取最高。
        /// **兜底者无合同链**——池仅由兜底者构成时走**财团空降**（`rank = 该帮最高 + 1`，
        /// 直接上位），这是巨厦的结构特权：它是六帮中唯一不因池空而解体的帮。
        /// </summary>
        private string ResolveContract(string factionId, CandidatePool pool)
        {
            if (pool.Count == 1 && pool.Candidates[0].Drafted)
            {
                if (!_config.Contract.FallbackAirdrop)
                {
                    throw new InvalidOperationException(
                        factionId + " 的合同继承无解，且配置未开财团空降");
                }
                return pool.Candidates[0].NpcId;
            }

            var best = pool.Candidates[0];
            int bestRank = SuccessionFacts.ContractRank(_worldSeed, best.NpcId);

            for (int i = 1; i < pool.Candidates.Count; i++)
            {
                var c = pool.Candidates[i];
                int rank = SuccessionFacts.ContractRank(_worldSeed, c.NpcId);

                if (rank > bestRank
                    || (rank == bestRank && string.CompareOrdinal(c.NpcId, best.NpcId) < 0))
                {
                    best = c;
                    bestRank = rank;
                }
            }

            return best.NpcId;
        }
    }
}
