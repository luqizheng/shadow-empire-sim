namespace ShadowEmpire.Sim
{
    /// <summary>
    /// 自治策略种类（2026-09-27 自治决策层 · 首期有限集 = 3）。
    /// 新增种类 = 刻意的引擎变更，须同步账本查询与工厂分派。
    /// </summary>
    public enum StrategyKind
    {
        /// <summary>记仇 → 报复：仇分过阈值后对加害方发起敌对决议。</summary>
        Retaliate,

        /// <summary>识破重复计策 → 反间：窗口内识别同一方重复同族计策后发起反制。</summary>
        CounterScheme,

        /// <summary>共同威胁 → 结盟：感知到第三方同时威胁我与另一方时发起结盟。</summary>
        FormAlliance,
    }

    /// <summary>一条感知信号与本势力的利害关系（游戏层解读后填入，引擎中立）。</summary>
    public enum SignalRelation
    {
        /// <summary>我是受害方。</summary>
        HarmedMe,

        /// <summary>我是受益方。</summary>
        HelpedMe,

        /// <summary>第三方受害，我只是知情者（供共同威胁识别）。</summary>
        HarmedOther,

        /// <summary>与我无直接利害。</summary>
        NeutralToMe,
    }

    /// <summary>
    /// 自治决策数值（全部可由游戏层 tuning JSON 反序列化）。
    ///
    /// <para>
    /// <b>时间口径（ADR-0001）</b>：所有 <c>*Ticks</c> / 窗口 / 冷却字段的数值一律为
    /// <b>tick 计数</b>——引擎不感知 tick 的物理时长，宿主须按自身 tick 密度自行换算
    /// （如「1 天 = 12 tick」）。
    /// </para>
    ///
    /// <para>
    /// <b>纪律</b>：引擎测试只在代码内 new 本类，不读任何数据文件；
    /// 阈值 / 递减系数 / 窗口 / 冷却 / 概率一律不得硬编码进判定代码。
    /// </para>
    /// </summary>
    public sealed class AutonomyTuning
    {
        // ---- 记仇 / 报复 ----

        /// <summary>同一方第 n+1 次伤害的增量乘子^n（边际递减）。1 = 不递减。</summary>
        public double GrudgeDiminishingPerHit { get; set; } = 0.7;

        /// <summary>仇分时间半衰期（tick）。0 = 永不衰减。</summary>
        public int GrudgeHalflifeTicks { get; set; } = 180;

        /// <summary>有效仇分达到此值才进入报复判定。</summary>
        public double RetaliateThreshold { get; set; } = 1.0;

        /// <summary>刚过阈值时的开火概率 [0,1]。</summary>
        public double RetaliateMinProb { get; set; } = 0.35;

        /// <summary>强度饱和时的开火概率 [0,1]。</summary>
        public double RetaliateMaxProb { get; set; } = 0.95;

        /// <summary>强度超过阈值多少时概率达到 MaxProb。</summary>
        public double RetaliateSaturateAt { get; set; } = 2.0;

        /// <summary>对同一方一次报复后的冷却（tick）。</summary>
        public int RetaliateCooldownTicks { get; set; } = 30;

        // ---- 识破重复计策 / 反间 ----

        /// <summary>重复计策识别窗口（tick）：窗口外的旧计不计入次数。</summary>
        public int PatternWindowTicks { get; set; } = 120;

        /// <summary>窗口内同一方对我重复同一族计策的次数门槛。</summary>
        public int CounterSchemeRepeatsRequired { get; set; } = 3;

        /// <summary>刚达次数门槛时的开火概率 [0,1]。</summary>
        public double CounterSchemeMinProb { get; set; } = 0.4;

        /// <summary>次数饱和时的开火概率 [0,1]。</summary>
        public double CounterSchemeMaxProb { get; set; } = 0.9;

        /// <summary>次数超过门槛多少次时概率达到 MaxProb。</summary>
        public double CounterSchemeSaturateAt { get; set; } = 3.0;

        /// <summary>对同一方同族计策一次反间后的冷却（tick）。</summary>
        public int CounterSchemeCooldownTicks { get; set; } = 30;

        // ---- 共同威胁 / 结盟 ----

        /// <summary>威胁感时间半衰期（tick）。0 = 永不衰减。</summary>
        public int ThreatHalflifeTicks { get; set; } = 180;

        /// <summary>结盟倾向 = Σ min(我受威胁, 对方受威胁) × 此因子。</summary>
        public double AllianceAffinityFactor { get; set; } = 1.0;

        /// <summary>结盟倾向达到此值才进入结盟判定。</summary>
        public double AllianceThreshold { get; set; } = 1.0;

        /// <summary>刚过阈值时的发起概率 [0,1]。</summary>
        public double AllianceMinProb { get; set; } = 0.3;

        /// <summary>强度饱和时的发起概率 [0,1]。</summary>
        public double AllianceMaxProb { get; set; } = 0.85;

        /// <summary>倾向超过阈值多少时概率达到 MaxProb。</summary>
        public double AllianceSaturateAt { get; set; } = 2.0;

        /// <summary>对同一方一次结盟提议后的冷却（tick）。</summary>
        public int AllianceCooldownTicks { get; set; } = 60;

        // ---- 防刷闸门 ----

        /// <summary>单个主体每次 tick 最多提交的决议数。</summary>
        public int MaxSubmissionsPerTick { get; set; } = 2;
    }
}
