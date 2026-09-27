// NpcRosterTests.cs · #34 NPC 社会层 · 名册（R1 三层人口 / R2 生活卡字段 / R3 关系边 / 提拔确定性）
//
// 覆盖 design/gdd/npc-social-layer.md 的 Acceptance Criteria 中「名册」相关各条：
//   R1  cadre 人数 3–6 · MVP 活跃卡每帮 10 · MaterializedCount 惰性 · 领导位结构唯一
//   R2  生活卡十一个字段齐全，且 livelihood / district_id / district_tag 来自配置枚举
//   R3  生活边条数与类型、高权重靶标边条数与分类口径
//   提拔确定性 · 游标只增不减 · 两套 index 空间不相交 · MVP↔完整档截断一致
//
// 注：本测试**不含任何具体帮派名**（引擎侧数据硬约束），六帮以 f1..f6 代替，
//    干部层人数按 #34 R1 表给 5 / 6 / 4 / 5 / 6 / 4。

using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;
using ShadowEmpire.Sim;

namespace ShadowEmpire.Sim.Tests
{
    public class NpcRosterTests
    {
        // 六个虚拟帮的干部层人数（对齐 #34 R1 表的六帮干部层一列：5 / 6 / 4 / 5 / 6 / 4）
        private static readonly int[] CadreCounts = { 5, 6, 4, 5, 6, 4 };

        private const int WorldSeed = 20260927;

        // ====================================================================
        // 测试脚手架
        // ====================================================================

        private static List<FactionPosition> Positions(int count)
        {
            var rest = new[]
            {
                FactionPosition.MilitaryLeader,
                FactionPosition.AssociationMember,
                FactionPosition.Liaison,
                FactionPosition.Staff,
                FactionPosition.Staff,
            };

            var list = new List<FactionPosition> { FactionPosition.Leader };
            for (int i = 0; i < count - 1; i++) list.Add(rest[i]);
            return list;
        }

        private static NpcRosterConfig Config(int activeFull = 10, int activeCount = 10)
        {
            var cfg = new NpcRosterConfig
            {
                Districts = new List<string> { "d1", "d2", "d3", "d4", "d5", "d6" },
                DistrictTags = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    { "d1", "entertainment" },
                    { "d2", "industrial" },
                    { "d3", "residential" },
                    { "d4", "commercial" },
                },
            };

            for (int i = 0; i < CadreCounts.Length; i++)
            {
                int cadre = CadreCounts[i];
                cfg.Factions.Add(new NpcFactionSpec
                {
                    FactionId = "f" + (i + 1),
                    CadrePositions = Positions(cadre),
                    ActiveFull = activeFull,
                    ActiveCount = Math.Min(activeCount, activeFull),
                    // f3 模拟背景层最薄的形态（只有 3 人可提拔）
                    BackgroundAvailable = i + 1 == 3 ? 3 : 100,
                });
            }

            return cfg;
        }

        private static NpcRoster NewRoster(int seed = WorldSeed, int activeFull = 10)
        {
            return new NpcRoster(seed, Config(activeFull, 10));
        }

        private static void AssertSameCard(NpcCard a, NpcCard b)
        {
            Assert.NotNull(a);
            Assert.NotNull(b);
            Assert.Equal(a.NpcId, b.NpcId);
            Assert.Equal(a.FactionId, b.FactionId);
            Assert.Equal(a.Tier, b.Tier);
            Assert.Equal(a.Livelihood, b.Livelihood);
            Assert.Equal(a.DistrictId, b.DistrictId);
            Assert.Equal(a.DistrictTag, b.DistrictTag);
            Assert.Equal(a.PersonalH, b.PersonalH);
            Assert.Equal(a.Prestige, b.Prestige);
            Assert.Equal(a.Centrality, b.Centrality);
            Assert.Equal(a.Status, b.Status);
            Assert.Equal(a.Position, b.Position);

            Assert.Equal(a.Relations.Count, b.Relations.Count);
            for (int i = 0; i < a.Relations.Count; i++)
            {
                Assert.Equal(a.Relations[i].Kind, b.Relations[i].Kind);
                Assert.Equal(a.Relations[i].TargetNpcId, b.Relations[i].TargetNpcId);
                Assert.Equal(a.Relations[i].ExternalTargetId, b.Relations[i].ExternalTargetId);
                Assert.Equal(a.Relations[i].Strength, b.Relations[i].Strength);
                Assert.Equal(a.Relations[i].IsHighWeightTarget, b.Relations[i].IsHighWeightTarget);
            }
        }

        // ====================================================================
        // R1 · 三层人口
        // ====================================================================

        [Fact]
        public void R1_CadreCount_Within3To6_AndMatchesSpec()
        {
            var roster = NewRoster();

            int total = 0;
            for (int i = 0; i < CadreCounts.Length; i++)
            {
                var f = roster.Faction("f" + (i + 1));
                Assert.InRange(f.CadreIds.Count, 3, 6);
                Assert.Equal(CadreCounts[i], f.CadreIds.Count);
                total += f.CadreIds.Count;
            }

            Assert.Equal(30, total);
        }

        [Fact]
        public void R1_MvpActiveCards_AreTenPerFaction()
        {
            var roster = NewRoster();

            int total = 0;
            foreach (var id in roster.FactionIds)
            {
                int n = roster.Faction(id).FieldActiveIds.Count;
                Assert.Equal(10, n);
                total += n;
            }

            Assert.Equal(60, total);
        }

        [Fact]
        public void R1_ActiveCards_AreLazy_UntilMaterialized()
        {
            var roster = NewRoster();
            var f = roster.Faction("f1");

            // 开局只实例化干部层
            Assert.Equal(f.CadreIds.Count, f.MaterializedCount);
            Assert.Equal(30, roster.MaterializedCount);

            string activeId = f.FieldActiveIds[0];
            Assert.False(f.IsMaterialized(activeId));
            Assert.DoesNotContain(activeId, f.MaterializedIds());

            var card = f.Materialize(activeId);

            Assert.NotNull(card);
            Assert.True(f.IsMaterialized(activeId));
            Assert.Contains(activeId, f.MaterializedIds());
            Assert.Equal(f.CadreIds.Count + 1, f.MaterializedCount);

            // 幂等：再取一次不新增
            f.Materialize(activeId);
            Assert.Equal(f.CadreIds.Count + 1, f.MaterializedCount);
        }

        [Fact]
        public void R1_Materialize_RejectsForeignId()
        {
            var roster = NewRoster();
            Assert.Throws<ArgumentException>(() => roster.Faction("f1").Materialize("nobody"));
        }

        [Fact]
        public void R1_LeadersAlive_IsOne_ThenZeroAfterLeaderDies()
        {
            var roster = NewRoster();
            var f = roster.Faction("f1");

            // 结构上恒 ≤ 1 个权力位（R2b）
            Assert.Equal(1, f.LeadersAlive);

            var leader = f.Materialize(f.CadreIds[0]);
            Assert.Equal(FactionPosition.Leader, leader.Position);

            f.SetStatus(leader.NpcId, NpcStatus.Dead);

            Assert.Equal(0, f.LeadersAlive);
            Assert.Equal(CadreCounts[0] - 1, f.AliveCount(NpcTier.Cadre));
        }

        [Fact]
        public void R1_AliveCount_Active_DropsWhenCardDies()
        {
            var roster = NewRoster();
            var f = roster.Faction("f2");

            Assert.Equal(10, f.AliveCount(NpcTier.Active));

            f.SetStatus(f.FieldActiveIds[0], NpcStatus.Dead);

            Assert.Equal(9, f.AliveCount(NpcTier.Active));
        }

        [Fact]
        public void R1_Config_RejectsCadreCountOutOfRange()
        {
            var cfg = Config();
            cfg.Factions[0].CadrePositions = Positions(2);   // R1：干部层 3–6

            Assert.Throws<ArgumentException>(() => cfg.Validate());
        }

        [Fact]
        public void R1_Config_RejectsMoreThanOneLeader()
        {
            var cfg = Config();
            cfg.Factions[0].CadrePositions = new List<FactionPosition>
            {
                FactionPosition.Leader,
                FactionPosition.Leader,
                FactionPosition.Staff,
            };

            Assert.Throws<ArgumentException>(() => cfg.Validate());
        }

        [Fact]
        public void R1_Config_RejectsMissingLeader()
        {
            var cfg = Config();
            cfg.Factions[0].CadrePositions = new List<FactionPosition>
            {
                FactionPosition.Staff,
                FactionPosition.MilitaryLeader,
                FactionPosition.Liaison,
            };

            Assert.Throws<ArgumentException>(() => cfg.Validate());
        }

        // ====================================================================
        // R2 · 生活卡字段
        // ====================================================================

        [Fact]
        public void R2_ActiveCard_HasAllElevenFields_FromConfigEnums()
        {
            var cfg = Config();
            var roster = new NpcRoster(WorldSeed, cfg);
            var f = roster.Faction("f1");

            var card = f.Materialize(f.FieldActiveIds[0]);

            Assert.False(string.IsNullOrEmpty(card.NpcId));            // 1 npc_id
            Assert.Equal("f1", card.FactionId);                        // 2 faction_id
            Assert.Equal(NpcTier.Active, card.Tier);                   // 3 tier
            Assert.Contains(card.Livelihood, cfg.Livelihoods);         // 4 livelihood
            Assert.Contains(card.DistrictId, cfg.Districts);           // 5 district_id
            Assert.Contains(card.DistrictTag, cfg.DistrictTagValues);  // 6 district_tag
            Assert.NotNull(card.Relations);                            // 7 relations[]
            Assert.InRange(card.PersonalH, 0, 10);                     // 8 personal_h
            Assert.InRange(card.Prestige, 0f, 100f);                   // 9 prestige
            Assert.True(card.Centrality >= 0f);                        // 10 centrality
            Assert.Equal(NpcStatus.Alive, card.Status);                // 11 status

            // 活跃层没有职位（第 12 字段仅干部层有值）
            Assert.Null(card.Position);
        }

        [Fact]
        public void R2_CadreCard_HasPosition_DistrictTagComesFromMapWhenPresent()
        {
            var cfg = Config();
            var roster = new NpcRoster(WorldSeed, cfg);

            foreach (var factionId in roster.FactionIds)
            {
                var f = roster.Faction(factionId);
                for (int i = 0; i < f.CadreIds.Count; i++)
                {
                    var card = f.Materialize(f.CadreIds[i]);
                    Assert.NotNull(card.Position);
                    Assert.Equal(cfg.Factions.Single(x => x.FactionId == factionId)
                        .CadrePositions[i], card.Position.Value);

                    // 有映射的街区必须走映射（一个 id 一个 tag）
                    string mapped;
                    if (cfg.DistrictTags.TryGetValue(card.DistrictId, out mapped))
                        Assert.Equal(mapped, card.DistrictTag);
                }
            }
        }

        // ====================================================================
        // R3 · 关系边
        // ====================================================================

        [Fact]
        public void R3_LifeEdges_AreThreeForActive_TwoForCadre()
        {
            var roster = NewRoster();
            var f = roster.Faction("f1");

            var active = f.Materialize(f.FieldActiveIds[0]);
            Assert.Equal(3, active.LifeEdges().Count());

            var cadre = f.Materialize(f.CadreIds[1]);
            Assert.Equal(2, cadre.LifeEdges().Count());

            foreach (var edge in active.LifeEdges().Concat(cadre.LifeEdges()))
            {
                Assert.True(RelationKinds.IsLifeEdge(edge.Kind));
                Assert.InRange(edge.Strength, 1, 3);
                Assert.False(edge.IsHighWeightTarget);
                Assert.False(string.IsNullOrEmpty(edge.TargetNpcId));
                Assert.Null(edge.ExternalTargetId);
            }
        }

        [Fact]
        public void R3_HighWeightTargetEdge_IsOnePerCard_AndPointsToOwnCadre()
        {
            var roster = NewRoster();

            foreach (var factionId in roster.FactionIds)
            {
                var f = roster.Faction(factionId);

                foreach (var id in f.CadreIds.Concat(f.FieldActiveIds))
                {
                    var card = f.Materialize(id);
                    var targets = card.TargetEdges().ToList();

                    Assert.Single(targets);
                    Assert.True(targets[0].IsHighWeightTarget);
                    Assert.Contains(targets[0].TargetNpcId, f.CadreIds);
                    Assert.NotEqual(card.NpcId, targets[0].TargetNpcId);
                    Assert.InRange(targets[0].Strength, 1, 3);
                }
            }
        }

        [Fact]
        public void R3_EdgeToCadreMember_IsClassifiedByTarget_NotByEdgeKind()
        {
            // 干部层成员自身持有 NpcCard，但指向它的边仍是「高权重靶标边」
            var roster = NewRoster();
            var f = roster.Faction("f1");
            var card = f.Materialize(f.FieldActiveIds[0]);

            var target = card.TargetEdges().Single();
            Assert.Contains(target.TargetNpcId, f.CadreIds);
            Assert.True(target.IsHighWeightTarget);
            Assert.False(RelationKinds.IsLifeEdge(target.Kind) && !target.IsHighWeightTarget);
        }

        [Fact]
        public void R3_EdgeKeyBudget_IsEightForActive_SixForCadre()
        {
            // 每卡固定消耗 2 × (生活边 + 靶标边) 个键 → 活跃 8 / 干部层 6（接缝②）
            var cfg = Config();
            Assert.Equal(8, 2 * (cfg.LifeEdgesPerActiveCard + cfg.TargetEdgesPerActiveCard));
            Assert.Equal(6, 2 * (cfg.LifeEdgesPerCadreCard + cfg.TargetEdgesPerCadreCard));
        }

        // ====================================================================
        // 提拔确定性
        // ====================================================================

        [Fact]
        public void Draft_SameSeedSameIndex_YieldsIdenticalCard()
        {
            var a = NewRoster().Faction("f1");
            var b = NewRoster().Faction("f1");

            var ca = a.DraftBackground(NpcTier.Active);
            var cb = b.DraftBackground(NpcTier.Active);

            Assert.Equal("bg-f1-0", ca.NpcId);
            Assert.Equal("bg-f1-0", cb.NpcId);
            AssertSameCard(ca, cb);
        }

        [Fact]
        public void Draft_OnSkillCard_HasNoRelations_AndZeroPersonalHeat()
        {
            var f = NewRoster().Faction("f1");

            var card = f.DraftBackground(NpcTier.Active);

            Assert.Empty(card.Relations);
            Assert.Equal(0, card.PersonalH);
            Assert.Equal(NpcTier.Active, card.Tier);
            Assert.Equal(NpcStatus.Alive, card.Status);
            Assert.Null(card.Position);
        }

        [Fact]
        public void Draft_CursorIsMonotonic_AndConsumesAvailability()
        {
            var f = NewRoster().Faction("f3");   // 只有 3 人可提拔

            Assert.Equal(3, f.BackgroundAvailable);
            Assert.Equal(0, f.NextBackgroundIndex);
            Assert.True(f.CanDraftBackground);

            var first = f.DraftBackground(NpcTier.Active);
            var second = f.DraftBackground(NpcTier.Active);

            Assert.Equal("bg-f3-0", first.NpcId);
            Assert.Equal("bg-f3-1", second.NpcId);
            Assert.Equal(2, f.NextBackgroundIndex);
            Assert.Equal(1, f.BackgroundAvailable);

            // 提拔出来的人是在场活跃卡
            Assert.Contains("bg-f3-0", f.FieldActiveIds);
            Assert.Contains("bg-f3-1", f.FieldActiveIds);

            f.DraftBackground(NpcTier.Active);
            Assert.False(f.CanDraftBackground);
            Assert.Throws<InvalidOperationException>(() => f.DraftBackground(NpcTier.Active));
        }

        [Fact]
        public void Draft_ToCadre_EntersCadreRoster_WithoutRelations()
        {
            // #36 权力位兜底：从背景层提拔一名「无名之辈」升入干部层占 Leader 位
            var f = NewRoster().Faction("f1");
            int before = f.CadreIds.Count;

            var card = f.DraftBackground(NpcTier.Cadre, FactionPosition.Leader);

            Assert.Equal(NpcTier.Cadre, card.Tier);
            Assert.Equal(FactionPosition.Leader, card.Position);
            Assert.Empty(card.Relations);
            Assert.Equal(before + 1, f.CadreIds.Count);
            Assert.Contains(card.NpcId, f.CadreIds);
        }

        [Fact]
        public void StreamNamespaces_RosterAndBackgroundDoNotCollide()
        {
            // 「同键出两张同字段卡」的收口：两套流名与 index 空间互不相交
            var cadre = new SimRNG(WorldSeed, "social.roster.f1.0");
            var background = new SimRNG(WorldSeed, "social.roster.bg.f1.0");

            Assert.NotEqual(cadre.NextFloat(0f, 1f), background.NextFloat(0f, 1f));

            var roster = NewRoster();
            var f = roster.Faction("f1");
            var drafted = f.DraftBackground(NpcTier.Active);

            Assert.NotEqual(f.CadreIds[0], drafted.NpcId);
            Assert.NotEqual(f.Materialize(f.CadreIds[0]).NpcId, drafted.NpcId);
        }

        // ====================================================================
        // 确定性与扩档
        // ====================================================================

        [Fact]
        public void Replay_SameSeed_ProducesIdenticalRoster()
        {
            var a = NewRoster();
            var b = NewRoster();

            foreach (var factionId in a.FactionIds)
            {
                var fa = a.Faction(factionId);
                var fb = b.Faction(factionId);

                Assert.Equal(fa.MaterializedIds(), fb.MaterializedIds());

                foreach (var id in fa.CadreIds.Concat(fa.FieldActiveIds))
                    AssertSameCard(fa.Materialize(id), fb.Materialize(id));
            }
        }

        [Fact]
        public void Replay_RepeatedMaterialize_IsStableWithinSession()
        {
            var f = NewRoster().Faction("f1");
            string id = f.FieldActiveIds[3];

            var first = f.Materialize(id);
            var second = f.Materialize(id);

            Assert.Same(first, second);
        }

        [Fact]
        public void DifferentSeed_ProducesDifferentCards()
        {
            var a = NewRoster(WorldSeed).Faction("f1");
            var b = NewRoster(WorldSeed + 1).Faction("f1");

            bool anyDifference = false;
            foreach (var id in a.FieldActiveIds)
            {
                if (a.Materialize(id).Prestige != b.Materialize(id).Prestige)
                {
                    anyDifference = true;
                    break;
                }
            }

            Assert.True(anyDifference, "换种子必须换名册（否则 seed 未接入）");
        }

        [Fact]
        public void MvpToFull_TruncatedPrefixIsConsistent()
        {
            // #34 Edge Cases：MVP 10 → 完整档 40 时，前 10 张按 npc_id 字典序截断一致、不重采样
            var mvp = new NpcRoster(WorldSeed, Config(activeFull: 40, activeCount: 10));
            var full = new NpcRoster(WorldSeed, Config(activeFull: 40, activeCount: 40));

            var fMvp = mvp.Faction("f1");
            var fFull = full.Faction("f1");

            Assert.Equal(10, fMvp.FieldActiveIds.Count);
            Assert.Equal(40, fFull.FieldActiveIds.Count);

            foreach (var id in fMvp.FieldActiveIds)
            {
                Assert.Contains(id, fFull.FieldActiveIds);
                AssertSameCard(fMvp.Materialize(id), fFull.Materialize(id));
            }
        }

        [Fact]
        public void MvpActiveSet_EqualsSortedPrefixOfFullSlots()
        {
            var f = NewRoster().Faction("f1");

            var expected = new List<string>();
            for (int i = 0; i < 10; i++) expected.Add("active-f1-" + i);
            expected.Sort(StringComparer.Ordinal);

            Assert.Equal(expected, f.FieldActiveIds.ToList());
        }
    }
}
