using System;
using System.Collections.Generic;

namespace ShadowEmpire.Sim
{
    /// <summary>
    /// #36 R4 / F3 · 继位方式（分族）。**方式由数据文件按帮派指定**——引擎不内置任何帮派名。
    ///
    /// <para>
    /// 设计意图（R4）：继位方式是玩家**读得懂的**——杀一次铁手党老大看到一场街头械斗，
    /// 杀一次巨厦安保老大看到次日一份人事委任状。同一动作、六种后果。
    /// </para>
    /// </summary>
    public enum SuccessionMode
    {
        /// <summary>械斗夺位：候选两两配对、带爆冷系数打晋级赛，冠军上位。</summary>
        Brawl = 0,

        /// <summary>长老议定：干部层长老各投一票，票投给「资历 + 声望 + 与自己的关系」综合最高者。</summary>
        Council = 1,

        /// <summary>协议投票：全网 alive 节点按关系强度计票；**并列时取 authority 较低者**。</summary>
        Protocol = 2,

        /// <summary>神谕指定：掷骰决定「长老会指定」或「纯神谕」（池内按 seed 域选中）。</summary>
        Oracle = 3,

        /// <summary>家族内推：按 <c>kin</c> 边强度加权，家族外候选乘折扣。</summary>
        Clan = 4,

        /// <summary>合同继承：按合同链层级排序取最高；池空时财团空降。</summary>
        Contract = 5,
    }

    /// <summary>
    /// #36 · 真空状态机的四个状态。
    ///
    /// <para>
    /// <see cref="Vacant"/> 与 <see cref="Settled"/> **都不在 tick 间存活**：前者只标记「判定成立的
    /// 那一 tick」（同 tick 即转 <see cref="Contest"/>），后者是定鼎的瞬态（即刻转
    /// <see cref="Stable"/>）。tick 之间唯一存活的是 <see cref="Contest"/>。
    /// </para>
    /// </summary>
    public enum SuccessionState
    {
        /// <summary>开局默认 / 定鼎完成 / 老大回归。权力位有主。</summary>
        Stable = 0,

        /// <summary>判定成立的那一 tick（不停留）。</summary>
        Vacant = 1,

        /// <summary>候选池就绪，等待定鼎或延长。</summary>
        Contest = 2,

        /// <summary>定鼎的瞬态（不停留）。</summary>
        Settled = 3,
    }

    /// <summary>活跃层入池门槛（分族；#36 F2 第二段的唯一判据）。</summary>
    public sealed class SuccessionQualifyRule
    {
        /// <summary>最低声望。</summary>
        public float MinPrestige { get; set; }

        /// <summary>
        /// 是否只收「有合同链」的候选（巨厦形态）。为真时活跃层候选必须持有
        /// <c>contract_rank</c> 才入池。
        /// </summary>
        public bool ContractOnly { get; set; }
    }

    /// <summary>F2 的 `authority` 四项权重（`candidate.authority_weights`）。</summary>
    public sealed class SuccessionAuthorityWeights
    {
        /// <summary>position 权重（键名 `position`）。</summary>
        public float Position { get; set; } = 1.0f;

        /// <summary>prestige 权重（键名 `prestige`）。</summary>
        public float Prestige { get; set; } = 1.0f;

        /// <summary>centrality 权重（键名 `centrality`）。</summary>
        public float Centrality { get; set; } = 1.0f;

        /// <summary>edge_bonus 权重（键名 `edge_bonus`）。</summary>
        public float EdgeBonus { get; set; } = 0.5f;
    }

    /// <summary>F3 `council` 的三项投票权重。</summary>
    public sealed class SuccessionCouncilWeights
    {
        public float Seniority { get; set; } = 0.35f;
        public float Prestige { get; set; } = 0.40f;
        public float Affinity { get; set; } = 0.25f;
    }

    /// <summary>F3 `clan` 的家族权重。</summary>
    public sealed class SuccessionClanWeights
    {
        public float Kin { get; set; } = 1.0f;
        public float OutsiderPenalty { get; set; } = 0.60f;
    }

    /// <summary>F3 `contract` 的合同链规则。</summary>
    public sealed class SuccessionContractRule
    {
        public float RankStep { get; set; } = 1.0f;

        /// <summary>池空时是否允许财团空降（tower 的结构特权）。</summary>
        public bool FallbackAirdrop { get; set; } = true;
    }

    /// <summary>
    /// #36 权力真空与继位 · 配置（外置契约 <c>succession.yaml</c> 的引擎侧投影）。
    ///
    /// <para>
    /// <b>不含任何帮派名</b>——分族表（<see cref="Mode"/> / <see cref="Qualify"/> /
    /// <see cref="KappaVac"/> / <see cref="MuVac"/>）必须由调用方逐帮填齐，
    /// <see cref="Validate"/> 会比对名册校验缺项。
    /// </para>
    ///
    /// <para>
    /// <b>刻意不持有 `fallback_prestige`</b>：GDD 的 yaml 里有这一项，但兜底提拔的卡由
    /// **#34 的 <c>DraftBackground</c>** 生成（走 <c>social.roster.bg.*</c>），其声望区间
    /// 归 #34 的 <see cref="NpcRosterConfig.BackgroundPrestige"/>。两处都定义会产生两个权威。
    /// </para>
    /// </summary>
    public sealed class SuccessionConfig
    {
        // ---- 时间（接缝①：与 autonomous_events / npc_social 同源，不重定义）----

        /// <summary>一回合的 tick 数（36 = 3 天 × 12 tick/天）。</summary>
        public int TicksPerTurn { get; set; } = 36;

        /// <summary>一天的 tick 数（2h tick）。</summary>
        public int TicksPerDay { get; set; } = 12;

        // ---- 窗口（R8 / F5）----

        /// <summary>基础窗口（回合）= 30 天 / 3 天每回合（用户口径）。**CONSTANT**。</summary>
        public int WindowTurns { get; set; } = 10;

        /// <summary>每次候选折损的延长量（回合）。</summary>
        public int ExtendTurns { get; set; } = 3;

        /// <summary>窗口硬上限（回合）。**CONSTANT**——堵死「无限冻结」漏洞的唯一手段。</summary>
        public int ProlongedCapTurns { get; set; } = 15;

        /// <summary>被捕未保释超过几个回合才触发真空。</summary>
        public int ArrestToleranceTurns { get; set; } = 1;

        // ---- F2 候选池 ----

        /// <summary>authority 的四项权重。</summary>
        public SuccessionAuthorityWeights Authority { get; set; } = new SuccessionAuthorityWeights();

        /// <summary>活跃层候选的虚拟职位权重（无正式职位）。</summary>
        public float ActiveBasePosition { get; set; } = 0.5f;

        /// <summary>活跃层入池门槛（分族）。</summary>
        public Dictionary<string, SuccessionQualifyRule> Qualify { get; set; } =
            new Dictionary<string, SuccessionQualifyRule>(StringComparer.Ordinal);

        // ---- F3 继位方式（分族）----

        /// <summary>帮派 → 继位方式（分族，必须逐帮给）。</summary>
        public Dictionary<string, SuccessionMode> Mode { get; set; } =
            new Dictionary<string, SuccessionMode>(StringComparer.Ordinal);

        /// <summary>`brawl` 爆冷系数 χ。</summary>
        public float BrawlChance { get; set; } = 0.35f;

        /// <summary>`council` 投票权重。</summary>
        public SuccessionCouncilWeights Council { get; set; } = new SuccessionCouncilWeights();

        /// <summary>`oracle` 命中「长老会指定者」的概率。</summary>
        public float OracleProbability { get; set; } = 0.55f;

        /// <summary>`clan` 家族权重。</summary>
        public SuccessionClanWeights Clan { get; set; } = new SuccessionClanWeights();

        /// <summary>`contract` 合同链规则。</summary>
        public SuccessionContractRule Contract { get; set; } = new SuccessionContractRule();

        // ---- F4 真空期惩罚（分族）----

        /// <summary>战力折减系数（分族，0.55–0.80）。</summary>
        public Dictionary<string, float> KappaVac { get; set; } =
            new Dictionary<string, float>(StringComparer.Ordinal);

        /// <summary>
        /// warfare 议程乘数（分族，**本系统全部取值 &lt; 1**）：压低 `w_warfare` 后重归一化
        /// 即使 `internal` 相对上升——这就是 R6「内斗倾向上升」的机制落点。
        /// 一个 &gt; 1 的值反而表示「真空期更倾向对外开战立威」，本系统不使用该方向。
        /// </summary>
        public Dictionary<string, float> MuVac { get; set; } =
            new Dictionary<string, float>(StringComparer.Ordinal);

        /// <summary>邻居趁虚的闸门加成（`O × (1 + bonus)`）。</summary>
        public float NeighborGateBonus { get; set; } = 0.15f;

        // ---- 派生 ----

        /// <summary>一回合的游戏日数（= <see cref="TicksPerTurn"/> / <see cref="TicksPerDay"/>）。</summary>
        public int DaysPerTurn
        {
            get { return TicksPerDay > 0 ? TicksPerTurn / TicksPerDay : 0; }
        }

        /// <summary>某帮的继位方式。</summary>
        public SuccessionMode ModeFor(string factionId)
        {
            SuccessionMode mode;
            if (factionId != null && Mode.TryGetValue(factionId, out mode)) return mode;
            throw new ArgumentException("配置缺该帮的继位方式：" + factionId);
        }

        /// <summary>某帮的活跃层入池门槛。</summary>
        public SuccessionQualifyRule QualifyFor(string factionId)
        {
            SuccessionQualifyRule rule;
            if (factionId != null && Qualify.TryGetValue(factionId, out rule)) return rule;
            throw new ArgumentException("配置缺该帮的入池门槛：" + factionId);
        }

        /// <summary>某帮的战力折减系数。</summary>
        public float KappaVacFor(string factionId)
        {
            float v;
            if (factionId != null && KappaVac.TryGetValue(factionId, out v)) return v;
            throw new ArgumentException("配置缺该帮的 kappa_vac：" + factionId);
        }

        /// <summary>某帮的 warfare 议程乘数。</summary>
        public float MuVacFor(string factionId)
        {
            float v;
            if (factionId != null && MuVac.TryGetValue(factionId, out v)) return v;
            throw new ArgumentException("配置缺该帮的 mu_vac：" + factionId);
        }

        /// <summary>
        /// 校验配置自洽，并**逐帮比对名册**——分族表必须覆盖名册里的每一个帮派。
        /// </summary>
        /// <param name="factionIds">名册的帮派 id 集合。</param>
        public void Validate(IEnumerable<string> factionIds)
        {
            if (factionIds == null) throw new ArgumentNullException(nameof(factionIds));

            if (TicksPerDay <= 0)
                throw new ArgumentException("TicksPerDay 必须为正：" + TicksPerDay);
            if (TicksPerTurn <= 0 || TicksPerTurn % TicksPerDay != 0)
                throw new ArgumentException(
                    "TicksPerTurn 必须为正且是 TicksPerDay 的整数倍：" + TicksPerTurn);

            if (WindowTurns <= 0)
                throw new ArgumentException("WindowTurns 必须为正：" + WindowTurns);
            if (ExtendTurns < 0)
                throw new ArgumentException("ExtendTurns 不得为负：" + ExtendTurns);
            if (ProlongedCapTurns < WindowTurns)
                throw new ArgumentException(
                    "ProlongedCapTurns 不得小于 WindowTurns（否则窗口一开就是 prolonged）："
                    + ProlongedCapTurns + " < " + WindowTurns);
            if (ArrestToleranceTurns < 0)
                throw new ArgumentException("ArrestToleranceTurns 不得为负");

            if (Authority == null) throw new ArgumentException("Authority 不得为 null");
            if (Authority.Position < 0f || Authority.Prestige < 0f
                || Authority.Centrality < 0f || Authority.EdgeBonus < 0f)
                throw new ArgumentException("authority_weights 各项不得为负");
            if (ActiveBasePosition < 0f)
                throw new ArgumentException("ActiveBasePosition 不得为负");

            if (Council == null) throw new ArgumentException("Council 不得为 null");
            if (Council.Seniority < 0f || Council.Prestige < 0f || Council.Affinity < 0f)
                throw new ArgumentException("council 权重不得为负");

            if (Clan == null) throw new ArgumentException("Clan 不得为 null");
            if (Clan.Kin < 0f)
                throw new ArgumentException("clan.kin_w 不得为负");
            if (Clan.OutsiderPenalty < 0f || Clan.OutsiderPenalty > 1f)
                throw new ArgumentException(
                    "clan.outsider_penalty 必须落在 [0,1]：" + Clan.OutsiderPenalty);

            if (Contract == null) throw new ArgumentException("Contract 不得为 null");
            if (Contract.RankStep <= 0f)
                throw new ArgumentException("contract.rank_step 必须为正");

            if (BrawlChance < 0f)
                throw new ArgumentException("chi 不得为负：" + BrawlChance);
            if (OracleProbability < 0f || OracleProbability > 1f)
                throw new ArgumentException(
                    "p_oracle 必须落在 [0,1]：" + OracleProbability);
            if (NeighborGateBonus < 0f)
                throw new ArgumentException("neighbor_gate_bonus 不得为负");

            foreach (var factionId in factionIds)
            {
                if (string.IsNullOrEmpty(factionId))
                    throw new ArgumentException("factionIds 含空 id");

                if (!Mode.ContainsKey(factionId))
                    throw new ArgumentException("分族表缺继位方式：" + factionId);

                SuccessionQualifyRule rule;
                if (!Qualify.TryGetValue(factionId, out rule) || rule == null)
                    throw new ArgumentException("分族表缺入池门槛：" + factionId);
                if (rule.MinPrestige < 0f || rule.MinPrestige > 100f)
                    throw new ArgumentException(
                        factionId + " 的 min_prestige 必须落在 [0,100]：" + rule.MinPrestige);

                float kappa;
                if (!KappaVac.TryGetValue(factionId, out kappa))
                    throw new ArgumentException("分族表缺 kappa_vac：" + factionId);
                if (kappa <= 0f || kappa > 1f)
                    throw new ArgumentException(
                        factionId + " 的 kappa_vac 必须落在 (0,1]：" + kappa);

                float mu;
                if (!MuVac.TryGetValue(factionId, out mu))
                    throw new ArgumentException("分族表缺 mu_vac：" + factionId);
                if (mu <= 0f || mu > 1f)
                    throw new ArgumentException(
                        factionId + " 的 mu_vac 必须落在 (0,1]：" + mu);
            }
        }
    }
}
