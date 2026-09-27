using System;
using System.Collections.Generic;

namespace ShadowEmpire.Sim
{
    /// <summary>
    /// 闭区间 [<see cref="Min"/>, <see cref="Max"/>]（派生字段抽样用）。
    ///
    /// <para>
    /// 成员是**属性**而非字段——游戏层用 <c>System.Text.Json</c> 直接反序列化
    /// <see cref="NpcRosterConfig"/>（与 <c>AutonomyTuning</c> 同范式），而序列化器默认只看属性。
    /// </para>
    /// </summary>
    public struct NpcStatRange
    {
        public float Min { get; set; }
        public float Max { get; set; }

        public NpcStatRange(float min, float max)
        {
            Min = min;
            Max = max;
        }

        /// <summary>
        /// 在该卡自己的流派上抽一个值。
        ///
        /// <para>
        /// **无论区间是否退化都消耗一把随机键**——抽取次数恒定，配置退化（<c>Min == Max</c>）
        /// 不改流的推进量，守「抽取次数即契约」。
        /// </para>
        /// </summary>
        public float Sample(SimRNG rng)
        {
            if (rng == null) throw new ArgumentNullException(nameof(rng));
            float u = rng.NextFloat(0f, 1f);
            if (Max <= Min) return Min;
            return Min + u * (Max - Min);
        }
    }

    /// <summary>
    /// 一个帮派的名册规格（#34 R1 表的一行：干部层人数 / 活跃层完整档与 MVP / 背景层可提拔数）。
    ///
    /// <para>
    /// <b>不含任何具体帮派名</b>——引擎只认这个 POCO，具体取值（六帮各自的人数、干部层职位序列）
    /// 由游戏层注入（引擎 csproj 硬约束：禁止内置具体势力名 / 人物 id / 剧本数值）。
    /// </para>
    /// </summary>
    public sealed class NpcFactionSpec
    {
        /// <summary>帮派 id（调用方给定）。</summary>
        public string FactionId { get; set; }

        /// <summary>
        /// 干部层职位序列（有序）——长度即干部层人数，R1 的 3–6 人上限由
        /// <see cref="NpcRosterConfig.Validate"/> 校验。
        ///
        /// <para>
        /// **必须恰好含一个 <see cref="FactionPosition.Leader"/>**——这是 R2b / #36 F1
        /// 「结构上恒 ≤ 1 个权力位」的来源。其余为功能位（永不补员）。
        /// </para>
        /// </summary>
        public List<FactionPosition> CadrePositions { get; set; } = new List<FactionPosition>();

        /// <summary>活跃层**完整档**人数（#34 R1 表的「活跃层（完整）」列）。</summary>
        public int ActiveFull { get; set; } = 10;

        /// <summary>
        /// 开局的**在场**活跃卡数（MVP 缩水口径，默认 10）。在场集合 = 全部活跃槽位按
        /// <c>npc_id</c> <see cref="StringComparer.Ordinal"/> 字典序排序后的前
        /// <see cref="ActiveCount"/> 个（#34 Edge Cases：MVP → 完整档**截断一致**）。
        /// </summary>
        public int ActiveCount { get; set; } = 10;

        /// <summary>
        /// 背景层**可提拔**人数（#34 R1 表的「背景层」列）。提拔消耗它、**永久占用不回落**
        /// ——R1 表里最薄的一帮只有 3 人可提拔（「二十几个人渗透全城」的结构表达）。
        /// </summary>
        public int BackgroundAvailable { get; set; }

        /// <summary>干部层人数 = 职位序列长度。</summary>
        public int CadreCount { get { return CadrePositions == null ? 0 : CadrePositions.Count; } }
    }

    /// <summary>
    /// #34 NPC 社会层 · 名册配置（外置契约 <c>npc_social.yaml</c> 的引擎侧投影）。
    ///
    /// <para>
    /// 默认值取自 GDD 的配置清单；**帮派清单默认空**（必须注入，引擎不内置势力）。
    /// 数值区间（<see cref="CadrePrestige"/> 等）是 GDD **未定义**的补定项——R2 只列了
    /// <c>prestige</c> / <c>centrality</c> 两个字段，没给生成区间，故此处给可调默认值。
    /// </para>
    /// </summary>
    public sealed class NpcRosterConfig
    {
        /// <summary>一天的 tick 数（接缝①：`ticks_per_day = 12`，与 #35 同源、不重定义）。</summary>
        public int TicksPerDay { get; set; } = 12;

        /// <summary>帮派名册规格（至少一个）。</summary>
        public List<NpcFactionSpec> Factions { get; set; } = new List<NpcFactionSpec>();

        /// <summary>
        /// 街区表（`district_id` 的取值域）。#24 辖区 GDD 未落章，故由游戏层给（MVP 6 街区）；
        /// 引擎只认这个列表。
        /// </summary>
        public List<string> Districts { get; set; } = new List<string>();

        /// <summary>
        /// `district_id` → `district_tag` 映射（#34 R2：一个 id 一个 tag）。缺项时该卡的
        /// `district_tag` 走 <c>social.tag.&lt;npc_id&gt;</c> 兜底抽取（映射未就绪的占位路径）。
        /// </summary>
        public Dictionary<string, string> DistrictTags { get; set; } =
            new Dictionary<string, string>(StringComparer.Ordinal);

        /// <summary>
        /// 谋生方式枚举（`npc_social.yaml › livelihood.list`）。**同时决定「生意重叠」**：
        /// 同组谋生天然重叠（分组见 #34 R2 / F1，本轮的生成器不消费分组）。
        /// </summary>
        public List<string> Livelihoods { get; set; } = new List<string>
        {
            "废品回收", "面馆", "汽修", "药房", "赌档",
            "数据中转", "布道点", "泊车", "当铺", "货运",
        };

        /// <summary>
        /// `district_tag` 的取值域（#34 R2：`entertainment` / `industrial` / `residential` /
        /// `commercial` / …）。仅当 <see cref="DistrictTags"/> 缺该街区的映射时用于兜底抽取。
        /// </summary>
        public List<string> DistrictTagValues { get; set; } = new List<string>
        {
            "entertainment", "industrial", "residential", "commercial",
        };

        /// <summary>活跃卡**生活边**条数（`relations.edges_per_card.active`，CONSTANT）。</summary>
        public int LifeEdgesPerActiveCard { get; set; } = 3;

        /// <summary>干部层**生活边**条数（`relations.edges_per_card.cadre`，CONSTANT）。</summary>
        public int LifeEdgesPerCadreCard { get; set; } = 2;

        /// <summary>活跃卡**高权重靶标边**条数（`relations.target_edges_per_card.active`，CONSTANT）。</summary>
        public int TargetEdgesPerActiveCard { get; set; } = 1;

        /// <summary>干部层**高权重靶标边**条数（`relations.target_edges_per_card.cadre`，CONSTANT）。</summary>
        public int TargetEdgesPerCadreCard { get; set; } = 1;

        // ---- 派生字段区间（GDD 未定义的补定项；外置可调）----

        /// <summary>干部层声望区间。</summary>
        public NpcStatRange CadrePrestige { get; set; } = new NpcStatRange(45f, 85f);

        /// <summary>活跃层声望区间。</summary>
        public NpcStatRange ActivePrestige { get; set; } = new NpcStatRange(20f, 70f);

        /// <summary>背景层提拔卡的声望区间（#36 的 `fallback_prestige` 同量级）。</summary>
        public NpcStatRange BackgroundPrestige { get; set; } = new NpcStatRange(10f, 40f);

        /// <summary>干部层中心性区间。</summary>
        public NpcStatRange CadreCentrality { get; set; } = new NpcStatRange(3f, 12f);

        /// <summary>活跃层中心性区间。</summary>
        public NpcStatRange ActiveCentrality { get; set; } = new NpcStatRange(0f, 8f);

        /// <summary>背景层提拔卡的中心性区间。</summary>
        public NpcStatRange BackgroundCentrality { get; set; } = new NpcStatRange(0f, 5f);

        /// <summary>某卡所属层的声望区间。</summary>
        public NpcStatRange PrestigeRangeFor(NpcTier tier)
        {
            switch (tier)
            {
                case NpcTier.Cadre: return CadrePrestige;
                case NpcTier.Active: return ActivePrestige;
                default: return BackgroundPrestige;
            }
        }

        /// <summary>某卡所属层的中心性区间。</summary>
        public NpcStatRange CentralityRangeFor(NpcTier tier)
        {
            switch (tier)
            {
                case NpcTier.Cadre: return CadreCentrality;
                case NpcTier.Active: return ActiveCentrality;
                default: return BackgroundCentrality;
            }
        }

        /// <summary>某卡所属层的生活边条数。</summary>
        public int LifeEdgesFor(NpcTier tier)
        {
            return tier == NpcTier.Cadre ? LifeEdgesPerCadreCard : LifeEdgesPerActiveCard;
        }

        /// <summary>某卡所属层的高权重靶标边条数。</summary>
        public int TargetEdgesFor(NpcTier tier)
        {
            return tier == NpcTier.Cadre ? TargetEdgesPerCadreCard : TargetEdgesPerActiveCard;
        }

        /// <summary>
        /// 校验配置自洽（生成前调用）。判据全部来自 #34 R1 / R3 与 AC——不满足即
        /// <see cref="ArgumentException"/>，不做静默兜底。
        /// </summary>
        public void Validate()
        {
            if (TicksPerDay <= 0)
                throw new ArgumentException("TicksPerDay 必须为正：" + TicksPerDay);

            if (Factions == null || Factions.Count == 0)
                throw new ArgumentException("Factions 不得为空（引擎不内置任何帮派）");

            if (Districts == null || Districts.Count == 0)
                throw new ArgumentException("Districts 不得为空（由游戏层注入街区表）");

            if (Livelihoods == null || Livelihoods.Count == 0)
                throw new ArgumentException("Livelihoods 不得为空");

            if (DistrictTags == null)
                throw new ArgumentException("DistrictTags 不得为 null（应为映射，可为空表）");

            if (DistrictTagValues == null || DistrictTagValues.Count == 0)
                throw new ArgumentException(
                    "DistrictTagValues 不得为空（DistrictTags 缺映射时的兜底取值域）");

            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < Factions.Count; i++)
            {
                var f = Factions[i];
                if (f == null)
                    throw new ArgumentException("Factions[" + i + "] 为 null");
                if (string.IsNullOrEmpty(f.FactionId))
                    throw new ArgumentException("Factions[" + i + "].FactionId 不得为空");
                if (!seen.Add(f.FactionId))
                    throw new ArgumentException("帮派 id 重复：" + f.FactionId);

                // R1：干部层 3–6 人
                if (f.CadreCount < 3 || f.CadreCount > 6)
                    throw new ArgumentException(
                        f.FactionId + " 的干部层人数必须落在 3–6：" + f.CadreCount);

                // R2b / #36 F1：权力位结构上恒 ≤ 1
                int leaders = 0;
                for (int p = 0; p < f.CadrePositions.Count; p++)
                {
                    if (f.CadrePositions[p] == FactionPosition.Leader) leaders++;
                }
                if (leaders != 1)
                    throw new ArgumentException(
                        f.FactionId + " 的干部层职位序列必须恰好含一个 Leader，实际 " + leaders);

                if (f.ActiveFull < 0)
                    throw new ArgumentException(f.FactionId + " 的 ActiveFull 不得为负");
                if (f.ActiveCount < 0 || f.ActiveCount > f.ActiveFull)
                    throw new ArgumentException(
                        f.FactionId + " 的 ActiveCount 必须落在 0–ActiveFull："
                        + f.ActiveCount + " / " + f.ActiveFull);
                if (f.BackgroundAvailable < 0)
                    throw new ArgumentException(f.FactionId + " 的 BackgroundAvailable 不得为负");
            }

            if (LifeEdgesPerActiveCard < 0 || LifeEdgesPerCadreCard < 0
                || TargetEdgesPerActiveCard < 0 || TargetEdgesPerCadreCard < 0)
                throw new ArgumentException("关系边条数不得为负");
        }
    }
}
