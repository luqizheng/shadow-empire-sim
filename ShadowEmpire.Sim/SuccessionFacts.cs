using System;
using System.Collections.Generic;

namespace ShadowEmpire.Sim
{
    /// <summary>
    /// #36 · **名册未提供、而 F3 需要**的候选事实（seed 兜底派生）。
    ///
    /// <para>
    /// #34 的生活卡只有 R2 的十一个字段，而 F3 的三种继位方式各要一项它没有的量。按设计
    /// 口径（#36 OQ-3：「当前靠 seed 域兜底分配」，待 #1 世界生成落章后改读），这三项在此
    /// 按 seed 分域派生——**不动 #34 的数据模型**，且同 seed 恒得同值。
    /// </para>
    ///
    /// <list type="bullet">
    ///   <item><description><b>资历 `seniority`</b>（`council` 的投票项）—— 入伙年限的归一化值，∈ [0,1]。</description></item>
    ///   <item><description><b>合同链层级 `contract_rank`</b>（`contract` 的排序键）—— ∈ [0,3]，由外部委任层级给出。</description></item>
    ///   <item><description><b>是否家族成员 `is_family`</b>（`clan` 的折扣判据）—— **确定性、无需掷骰**：有任意 <c>kin</c> 边即为家族成员。</description></item>
    /// </list>
    /// </summary>
    public static class SuccessionFacts
    {
        /// <summary>`contract_rank` 的上界（含）。</summary>
        public const int MaxContractRank = 3;

        /// <summary>资历（入伙年限归一化），∈ [0,1]。流名 `succession.seniority.&lt;npc_id&gt;`。</summary>
        public static float Seniority(int worldSeed, string npcId)
        {
            if (string.IsNullOrEmpty(npcId))
                throw new ArgumentException("npc_id 不得为空", nameof(npcId));

            var rng = new SimRNG(worldSeed, "succession.seniority." + npcId);
            return rng.NextFloat(0f, 1f);
        }

        /// <summary>
        /// 合同链层级，∈ [0, <see cref="MaxContractRank"/>]。流名
        /// `succession.contract.&lt;npc_id&gt;`。
        /// </summary>
        public static int ContractRank(int worldSeed, string npcId)
        {
            if (string.IsNullOrEmpty(npcId))
                throw new ArgumentException("npc_id 不得为空", nameof(npcId));

            var rng = new SimRNG(worldSeed, "succession.contract." + npcId);
            int rank = (int)(rng.NextFloat(0f, 1f) * (MaxContractRank + 1));
            if (rank > MaxContractRank) rank = MaxContractRank;
            if (rank < 0) rank = 0;
            return rank;
        }

        /// <summary>
        /// 是否为家族成员：有任意一条 <c>kin</c> 边即为真。**纯确定性、无掷骰**
        /// ——血缘是给定事实，不是抽出来的。
        /// </summary>
        public static bool IsFamily(NpcCard card)
        {
            if (card == null || card.Relations == null) return false;

            for (int i = 0; i < card.Relations.Count; i++)
            {
                if (card.Relations[i].Kind == RelationKind.Kin) return true;
            }
            return false;
        }

        /// <summary>
        /// `strength(n, target)`：从 <paramref name="from"/> 指向 <paramref name="target"/> 的
        /// **最大**边强度；无边返回 0（#34 F4 的量纲：0–3）。
        ///
        /// <para>
        /// 取最大而非求和，是为了守住 `strength ∈ [0,3]` 的量纲——同一对之间可能有多条不同类型的
        /// 边（如既有 `kin` 又有 `intimate`），求和会突破上界。
        /// </para>
        /// </summary>
        public static float MaxEdgeStrength(NpcCard from, string target)
        {
            if (from == null || from.Relations == null || target == null) return 0f;

            float best = 0f;
            for (int i = 0; i < from.Relations.Count; i++)
            {
                var e = from.Relations[i];
                if (!string.Equals(e.TargetNpcId, target, StringComparison.Ordinal)) continue;
                if (e.Strength > best) best = e.Strength;
            }
            return best;
        }

        /// <summary>仅计 <c>kin</c> 类型的 <see cref="MaxEdgeStrength"/>（`clan` 用）。</summary>
        public static float KinEdgeStrength(NpcCard from, string target)
        {
            if (from == null || from.Relations == null || target == null) return 0f;

            float best = 0f;
            for (int i = 0; i < from.Relations.Count; i++)
            {
                var e = from.Relations[i];
                if (e.Kind != RelationKind.Kin) continue;
                if (!string.Equals(e.TargetNpcId, target, StringComparison.Ordinal)) continue;
                if (e.Strength > best) best = e.Strength;
            }
            return best;
        }

        /// <summary>
        /// 全体 alive 名册成员对某目标的边强度和（`protocol` 的 `score`）——
        /// 票源 = 干部层 + 在场活跃层（名册口径：未实例化的槽位视作 alive）。
        /// </summary>
        internal static float IncomingEdgeStrength(
            FactionRoster roster, string targetNpcId)
        {
            if (roster == null) return 0f;

            float sum = 0f;
            var cadreIds = roster.CadreIds;
            for (int i = 0; i < cadreIds.Count; i++)
            {
                var card = roster.Materialize(cadreIds[i]);
                if (card.Status != NpcStatus.Alive) continue;
                sum += MaxEdgeStrength(card, targetNpcId);
            }

            var activeIds = roster.FieldActiveIds;
            for (int i = 0; i < activeIds.Count; i++)
            {
                var card = roster.Materialize(activeIds[i]);
                if (card.Status != NpcStatus.Alive) continue;
                sum += MaxEdgeStrength(card, targetNpcId);
            }

            return sum;
        }
    }
}
