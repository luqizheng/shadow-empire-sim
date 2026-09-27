using System;
using System.Collections.Generic;
using System.Globalization;

namespace ShadowEmpire.Sim
{
    /// <summary>
    /// #34 NPC 社会层 · 名册卡**确定性生成器**（内部）。
    ///
    /// <para>
    /// <b>seed 流名清单（接缝② · 顺序冻结）</b>：
    /// </para>
    /// <list type="bullet">
    ///   <item><description><c>social.roster.&lt;faction_id&gt;.&lt;index&gt;</c> —— 干部层名册卡主流（声望 → 中心性）</description></item>
    ///   <item><description><c>social.active.&lt;faction_id&gt;.&lt;index&gt;</c> —— 活跃层卡主流（**补定**：GDD 只给了干部层与背景层两条，活跃层的字段主流未定义）</description></item>
    ///   <item><description><c>social.roster.bg.&lt;faction_id&gt;.&lt;index&gt;</c> —— 背景层提拔卡主流</description></item>
    ///   <item><description><c>social.district.&lt;npc_id&gt;</c> / <c>social.livelihood.&lt;npc_id&gt;</c> / <c>social.tag.&lt;npc_id&gt;</c> —— 街区 / 谋生 / 标签</description></item>
    ///   <item><description><c>social.edges.&lt;npc_id&gt;.&lt;k&gt;</c> —— 关系边：**偶数键抽类型、奇数键抽强度**，先生活边后靶标边、<c>k</c> 连续续接</description></item>
    /// </list>
    ///
    /// <para>
    /// 干部层与背景层提拔是**两套互不相交的流名与 index 空间**（<c>social.roster.*</c> vs
    /// <c>social.roster.bg.*</c>），故两者 index 同时自 0 起也不会相撞。**每卡固定消耗
    /// <c>2 × (生活边条数 + 靶标边条数)</c> 个键**（活跃卡 8 / 干部层 6）——键已消耗即不回退，
    /// 故边构造不出来（如帮内不足 2 人）时**仍然消耗键、只是不入边**，以守「抽取次数即契约」。
    /// </para>
    /// </summary>
    internal static class NpcRosterGenerator
    {
        // ====================================================================
        // id 形态
        //
        // GDD 只定死了背景层提拔：`bg-<faction_id>-<index>`。干部层 / 活跃层的 id 格式
        // GDD 未定义，此处补定为对称形态（cadre- / active- 前缀 + 该帮内序号）。
        // ====================================================================

        internal static string CadreCardId(string factionId, int index)
        {
            return "cadre-" + factionId + "-" + Token(index);
        }

        internal static string ActiveCardId(string factionId, int index)
        {
            return "active-" + factionId + "-" + Token(index);
        }

        internal static string BackgroundCardId(string factionId, int index)
        {
            return "bg-" + factionId + "-" + Token(index);
        }

        /// <summary>干部层全部槽位 id（按序号，0..cadre_count−1）。</summary>
        internal static List<string> CadreIds(NpcFactionSpec spec)
        {
            var ids = new List<string>(spec.CadreCount);
            for (int i = 0; i < spec.CadreCount; i++)
                ids.Add(CadreCardId(spec.FactionId, i));
            return ids;
        }

        /// <summary>活跃层全部槽位 id（0..ActiveFull−1）。</summary>
        internal static List<string> ActiveSlotIds(NpcFactionSpec spec)
        {
            var ids = new List<string>(spec.ActiveFull);
            for (int i = 0; i < spec.ActiveFull; i++)
                ids.Add(ActiveCardId(spec.FactionId, i));
            return ids;
        }

        /// <summary>
        /// 开局的**在场**活跃卡 id：全部活跃槽位按 <c>npc_id</c>
        /// <see cref="StringComparer.Ordinal"/> 字典序排序后取前 <c>ActiveCount</c> 个。
        ///
        /// <para>
        /// 这是 #34 Edge Cases「MVP 10 → 完整档 40 时前 10 张**截断一致**、不重采样」的实现方式：
        /// 卡的字段按**槽位序号**派生（与在场与否无关），故扩档只追加、不改已有卡。
        /// </para>
        /// </summary>
        internal static List<string> FieldActiveIds(NpcFactionSpec spec)
        {
            var slots = ActiveSlotIds(spec);
            slots.Sort(StringComparer.Ordinal);
            if (spec.ActiveCount < slots.Count)
                slots.RemoveRange(spec.ActiveCount, slots.Count - spec.ActiveCount);
            slots.Sort(StringComparer.Ordinal);
            return slots;
        }

        // ====================================================================
        // 单卡生成
        // ====================================================================

        /// <summary>
        /// 生成一张名册卡（含关系边）。
        /// </summary>
        /// <param name="cardStream">该卡主流的流名（见类型注释）。</param>
        /// <param name="allFieldIds">本帮在场 id 环（干部层 + 在场活跃层，Ordinal 排序）——生活边目标的确定性轮转依据。</param>
        /// <param name="cadreIds">本帮干部层 id 与职位（同序）——高权重靶标边的目标依据。</param>
        internal static NpcCard GenerateCard(
            int worldSeed,
            string npcId,
            string factionId,
            NpcTier tier,
            FactionPosition? position,
            string cardStream,
            NpcRosterConfig config,
            TuningParams tuning,
            IReadOnlyList<string> allFieldIds,
            IReadOnlyList<string> cadreIds,
            IReadOnlyList<FactionPosition> cadrePositions)
        {
            var main = new SimRNG(worldSeed, cardStream);

            var card = new NpcCard
            {
                NpcId = npcId,
                FactionId = factionId,
                Tier = tier,
                Position = position,
                Status = NpcStatus.Alive,
                PersonalH = 0,
                Prestige = config.PrestigeRangeFor(tier).Sample(main),
                Centrality = config.CentralityRangeFor(tier).Sample(main),
                Relations = new List<NpcRelationEdge>(),
            };

            ApplyStaticFields(card, worldSeed, config);
            BuildRelations(card, worldSeed, config, tuning, allFieldIds, cadreIds, cadrePositions);

            return card;
        }

        /// <summary>
        /// 生成一张**背景层提拔卡**（#34 F5「提拔确定性」/ Edge Cases）。
        ///
        /// <para>
        /// 全部字段由 <c>social.roster.bg.&lt;faction_id&gt;.&lt;index&gt;</c> 与按 <c>npc_id</c>
        /// 分派的属性流派生，故同 seed 同 <c>(faction_id, index)</c> 必得同一张卡。
        /// **无任何关系边**（#34 Edge Cases「不继承任何关系边与仇恨」；#36 R3 同口径：
        /// 兜底提拔的老大「没有任何 relations[]」）。声望取**背景层低位区间**——无名之辈。
        /// </para>
        /// </summary>
        /// <param name="targetTier">升入的层：活跃层（#34 回补）或干部层（#36 权力位兜底）。</param>
        /// <param name="position">升入干部层时的职位（#36 兜底为 <see cref="FactionPosition.Leader"/>）。</param>
        internal static NpcCard GenerateDraftedCard(
            int worldSeed,
            string factionId,
            int index,
            NpcTier targetTier,
            FactionPosition? position,
            NpcRosterConfig config)
        {
            var main = new SimRNG(
                worldSeed, "social.roster.bg." + factionId + "." + Token(index));

            var card = new NpcCard
            {
                NpcId = BackgroundCardId(factionId, index),
                FactionId = factionId,
                Tier = targetTier,
                Position = position,
                Status = NpcStatus.Alive,
                PersonalH = 0,
                Prestige = config.BackgroundPrestige.Sample(main),
                Centrality = config.BackgroundCentrality.Sample(main),
                Relations = new List<NpcRelationEdge>(),
            };

            ApplyStaticFields(card, worldSeed, config);
            return card;
        }

        // ====================================================================
        // 字段派生
        // ====================================================================

        /// <summary>街区 / 谋生 / 街区标签：按 <c>npc_id</c> 分派（#34 Edge Cases 临时契约）。</summary>
        private static void ApplyStaticFields(NpcCard card, int worldSeed, NpcRosterConfig config)
        {
            var districtRng = new SimRNG(worldSeed, "social.district." + card.NpcId);
            card.DistrictId = config.Districts[PickIndex(districtRng, config.Districts.Count)];

            var livelihoodRng = new SimRNG(worldSeed, "social.livelihood." + card.NpcId);
            card.Livelihood = config.Livelihoods[PickIndex(livelihoodRng, config.Livelihoods.Count)];

            string mapped;
            if (config.DistrictTags.TryGetValue(card.DistrictId, out mapped)
                && !string.IsNullOrEmpty(mapped))
            {
                // #24 街区表就绪后走映射（一个 id 一个 tag）
                card.DistrictTag = mapped;
            }
            else
            {
                var tagRng = new SimRNG(worldSeed, "social.tag." + card.NpcId);
                card.DistrictTag = config.DistrictTagValues[PickIndex(tagRng, config.DistrictTagValues.Count)];
            }
        }

        /// <summary>
        /// 关系边：先生活边、后高权重靶标边，<c>k</c> 连续续接（接缝②）。
        /// </summary>
        private static void BuildRelations(
            NpcCard card,
            int worldSeed,
            NpcRosterConfig config,
            TuningParams tuning,
            IReadOnlyList<string> allFieldIds,
            IReadOnlyList<string> cadreIds,
            IReadOnlyList<FactionPosition> cadrePositions)
        {
            int k = 0;

            // ---- 生活边（终点不是高权重节点）----
            int lifeEdges = config.LifeEdgesFor(card.Tier);
            for (int m = 0; m < lifeEdges; m++)
            {
                var typeRng = new SimRNG(worldSeed, EdgeStream(card.NpcId, k++));
                var kind = RelationKinds.LifeEdges[PickIndex(typeRng, RelationKinds.LifeEdges.Length)];

                var strengthRng = new SimRNG(worldSeed, EdgeStream(card.NpcId, k++));
                int strength = 1 + PickIndex(strengthRng, 3);   // 1–3

                string target = PickLifeTarget(allFieldIds, card.NpcId, m);
                if (target == null) continue;   // 键已消耗：边不成立但不回退

                card.Relations.Add(new NpcRelationEdge
                {
                    Kind = kind,
                    TargetNpcId = target,
                    Strength = strength,
                    IsHighWeightTarget = false,
                });
            }

            // ---- 高权重靶标边（终点是高权重节点；分类按靶标身份，不按边类型）----
            int targetEdges = config.TargetEdgesFor(card.Tier);
            for (int m = 0; m < targetEdges; m++)
            {
                var typeRng = new SimRNG(worldSeed, EdgeStream(card.NpcId, k++));
                var kind = RelationKinds.TargetEdges[PickIndex(typeRng, RelationKinds.TargetEdges.Length)];

                var strengthRng = new SimRNG(worldSeed, EdgeStream(card.NpcId, k++));
                int strength = 1 + PickIndex(strengthRng, 3);

                string target = PickHighWeightTarget(cadreIds, cadrePositions, card.NpcId, tuning);
                if (target == null) continue;

                card.Relations.Add(new NpcRelationEdge
                {
                    Kind = kind,
                    TargetNpcId = target,
                    Strength = strength,
                    IsHighWeightTarget = true,
                });
            }
        }

        /// <summary>
        /// 生活边目标：本帮在场 id 环上的**确定性轮转**（第 <c>m</c> 条边取环上第
        /// <c>1 + m</c> 个后继，跳过自身）。
        ///
        /// <para>
        /// **这是占位拓扑**：#34 OQ-6 明确「生活卡的图拓扑待 #1 落章」，本实现取「帮内环状
        /// 轮转」——纯确定性、不消耗 seed 键、保证连通，待 #1 的正式图拓扑就绪后替换。
        /// 卡不在本帮在场名册内（如提拔卡）时返回 null → 该卡无生活边。
        /// </para>
        /// </summary>
        private static string PickLifeTarget(IReadOnlyList<string> allFieldIds, string selfId, int m)
        {
            if (allFieldIds == null || allFieldIds.Count < 2) return null;

            int selfIdx = -1;
            for (int i = 0; i < allFieldIds.Count; i++)
            {
                if (string.Equals(allFieldIds[i], selfId, StringComparison.Ordinal))
                {
                    selfIdx = i;
                    break;
                }
            }
            if (selfIdx < 0) return null;

            int n = allFieldIds.Count;
            int idx = (selfIdx + 1 + m) % n;
            if (string.Equals(allFieldIds[idx], selfId, StringComparison.Ordinal))
                idx = (idx + 1) % n;

            return allFieldIds[idx];
        }

        /// <summary>
        /// 高权重靶标边的目标：本帮干部层成员，按 <c>position_weight</c> 降序、同权重按
        /// <c>npc_id</c> <see cref="StringComparer.Ordinal"/> 升序取**首个非自身**者
        /// （#34 F4 的 <c>targets_c</c> 构造口径）。
        ///
        /// <para>
        /// #8 指挥官 / #21 财团 / 媒体线人一类**外部引用节点**尚未落章（#34 AC 明示用桩节点），
        /// 故本轮靶标只落在干部层；<see cref="NpcRelationEdge.ExternalTargetId"/> 已就位，
        /// 待 #8 / #21 落章后扩展。
        /// </para>
        /// </summary>
        private static string PickHighWeightTarget(
            IReadOnlyList<string> cadreIds,
            IReadOnlyList<FactionPosition> cadrePositions,
            string selfId,
            TuningParams tuning)
        {
            if (cadreIds == null || cadreIds.Count == 0) return null;

            var order = new List<int>(cadreIds.Count);
            for (int i = 0; i < cadreIds.Count; i++) order.Add(i);

            order.Sort((x, y) =>
            {
                float wx = FactionPositionWeights.PositionWeight(cadrePositions[x], tuning);
                float wy = FactionPositionWeights.PositionWeight(cadrePositions[y], tuning);
                if (wx != wy) return wy.CompareTo(wx);   // 权重降序
                return string.CompareOrdinal(cadreIds[x], cadreIds[y]);   // 同权重 id 升序
            });

            for (int i = 0; i < order.Count; i++)
            {
                string candidate = cadreIds[order[i]];
                if (!string.Equals(candidate, selfId, StringComparison.Ordinal))
                    return candidate;
            }

            // R1 保证干部层 ≥ 3 人，此处不可达；仅作防御
            return null;
        }

        // ====================================================================
        // 辅助
        // ====================================================================

        private static string EdgeStream(string npcId, int k)
        {
            return "social.edges." + npcId + "." + Token(k);
        }

        private static string Token(int value)
        {
            return value.ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>在 <c>[0, count)</c> 上均匀取一个确定性下标。</summary>
        private static int PickIndex(SimRNG rng, int count)
        {
            if (count <= 1) return 0;
            float u = rng.NextFloat(0f, 1f);
            int i = (int)(u * count);
            if (i >= count) i = count - 1;
            if (i < 0) i = 0;
            return i;
        }
    }
}
