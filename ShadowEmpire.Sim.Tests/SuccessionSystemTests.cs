// SuccessionSystemTests.cs · #36 权力真空与继位 · 状态机与六条公式
//
// 覆盖 design/gdd/succession-vacuum.md 的 Acceptance Criteria：
//   F1 真空判定 · R2b 槽位让位与回归复位 · F2 三段候选池与 |pool| ≥ 1 不变量
//   F3 六种继位方式（brawl 爆冷 · council 退化分支 · protocol 低 authority 并列 ·
//      oracle 双分支 · clan · contract 财团空降）· F5 窗口与封顶 15 · F6 定鼎收尾
//   边界：回归取消 · extinction · 同 seed 重放 · F4 纯函数
//
// 六帮以 f1..f6 代替（引擎侧禁内置具体势力名），依次映射六种继位方式。

using System;
using System.Collections.Generic;
using Xunit;
using ShadowEmpire.Sim;

namespace ShadowEmpire.Sim.Tests
{
    public class SuccessionSystemTests
    {
        private const int WorldSeed = 20260927;

        // #34 R1 表的干部层人数一列
        private static readonly int[] CadreCounts = { 5, 6, 4, 5, 6, 4 };

        // f1..f6 依次对应的继位方式
        private static readonly SuccessionMode[] Modes =
        {
            SuccessionMode.Brawl,
            SuccessionMode.Council,
            SuccessionMode.Protocol,
            SuccessionMode.Oracle,
            SuccessionMode.Clan,
            SuccessionMode.Contract,
        };

        private const int TicksPerTurn = 36;

        // ====================================================================
        // 脚手架
        // ====================================================================

        private sealed class RecordingHost : ISuccessionHost
        {
            public bool AllowSucceed = true;
            public readonly List<SuccessionSettlement> Settlements = new List<SuccessionSettlement>();
            public readonly List<string> Extinctions = new List<string>();
            public readonly HashSet<string> Boosted = new HashSet<string>(StringComparer.Ordinal);
            public readonly HashSet<string> PuppetCandidates = new HashSet<string>(StringComparer.Ordinal);

            public bool CanSucceed(string factionId)
            {
                return AllowSucceed;
            }

            public float CandidateBoost(string factionId, string npcId)
            {
                return Boosted.Contains(npcId) ? 1.0f : 0f;
            }

            public bool IsPlayerPuppetCandidate(string factionId, string npcId)
            {
                return PuppetCandidates.Contains(npcId);
            }

            public void OnLeaderSettled(SuccessionSettlement settlement)
            {
                Settlements.Add(settlement);
            }

            public void OnExtinction(string factionId)
            {
                Extinctions.Add(factionId);
            }
        }

        private sealed class Fixture
        {
            public NpcRoster Roster;
            public RecordingHost Host;
            public SuccessionSystem System;
        }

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

        private static NpcRosterConfig RosterConfig(int backgroundAvailable = 100)
        {
            var cfg = new NpcRosterConfig
            {
                Districts = new List<string> { "d1", "d2", "d3", "d4", "d5", "d6" },
            };

            for (int i = 0; i < CadreCounts.Length; i++)
            {
                cfg.Factions.Add(new NpcFactionSpec
                {
                    FactionId = "f" + (i + 1),
                    CadrePositions = Positions(CadreCounts[i]),
                    ActiveFull = 10,
                    ActiveCount = 10,
                    // f3 模拟背景层最薄的形态（只有 3 人可提拔）
                    BackgroundAvailable = i + 1 == 3 ? 3 : backgroundAvailable,
                });
            }

            return cfg;
        }

        private static SuccessionConfig SuccessionConf()
        {
            var cfg = new SuccessionConfig
            {
                TicksPerTurn = TicksPerTurn,
                TicksPerDay = 12,
                WindowTurns = 10,
                ExtendTurns = 3,
                ProlongedCapTurns = 15,
            };

            for (int i = 0; i < Modes.Length; i++)
            {
                string id = "f" + (i + 1);
                cfg.Mode[id] = Modes[i];
                cfg.Qualify[id] = new SuccessionQualifyRule
                {
                    MinPrestige = 40f,
                    ContractOnly = Modes[i] == SuccessionMode.Contract,
                };
                cfg.KappaVac[id] = 0.70f;
                cfg.MuVac[id] = 0.60f;
            }

            return cfg;
        }

        private static Fixture NewFixture(int seed = WorldSeed)
        {
            var roster = new NpcRoster(seed, RosterConfig());
            var host = new RecordingHost();
            var system = new SuccessionSystem(roster, SuccessionConf(), host, seed);
            return new Fixture { Roster = roster, Host = host, System = system };
        }

        private static NpcCard LeaderOf(FactionRoster f)
        {
            for (int i = 0; i < f.CadreIds.Count; i++)
            {
                var card = f.Materialize(f.CadreIds[i]);
                if (card.Position == FactionPosition.Leader) return card;
            }
            throw new InvalidOperationException("该帮没有 Leader");
        }

        private static string KillLeader(FactionRoster f)
        {
            var card = LeaderOf(f);
            card.Status = NpcStatus.Dead;
            return card.NpcId;
        }

        /// <summary>数「占着 Leader 槽」的干部层成员（R2b 的结构不变量 ≤ 1）。</summary>
        private static int LeaderSlotCount(FactionRoster f)
        {
            int n = 0;
            for (int i = 0; i < f.CadreIds.Count; i++)
            {
                if (f.Materialize(f.CadreIds[i]).Position == FactionPosition.Leader) n++;
            }
            return n;
        }

        /// <summary>把该帮干部层与在场活跃层全部置 dead（用于逼出兜底提拔与 extinction）。</summary>
        private static void WipeFaction(FactionRoster f)
        {
            for (int i = 0; i < f.CadreIds.Count; i++)
                f.Materialize(f.CadreIds[i]).Status = NpcStatus.Dead;
            for (int i = 0; i < f.FieldActiveIds.Count; i++)
                f.Materialize(f.FieldActiveIds[i]).Status = NpcStatus.Dead;
        }

        /// <summary>从当前 tick 推进到定鼎或覆灭。</summary>
        private static SuccessionStepResult AdvanceToEnd(
            Fixture fx, string factionId, ref int tick)
        {
            var result = fx.System.Tick(factionId, tick);
            int guard = 0;
            while (!result.Settled && !result.Extinction)
            {
                tick++;
                result = fx.System.Tick(factionId, tick);
                if (++guard > 200000) throw new InvalidOperationException("推进不收敛");
            }
            return result;
        }

        // ====================================================================
        // F1 · 真空判定与 R2b · 槽位让位
        // ====================================================================

        [Fact]
        public void F1_LeaderDeath_EntersVacancy_AndVacatesSlot()
        {
            var fx = NewFixture();
            var f = fx.Roster.Faction("f1");

            string leaderId = KillLeader(f);
            Assert.Equal(0, f.LeadersAlive);

            var r = fx.System.Tick("f1", 0);

            Assert.True(r.EnteredVacancy);
            Assert.Equal(SuccessionState.Contest, r.State);
            Assert.Equal(10, r.DeadlineTurns);
            Assert.False(r.Prolonged);
            Assert.Equal(leaderId, fx.System.Vacancy("f1").PreviousLeaderId);

            // R2b：前老大让出槽位，且该槽在定鼎前恒为空
            Assert.Equal(FactionPosition.Vacated, f.Materialize(leaderId).Position);
            Assert.Equal(0, LeaderSlotCount(f));
        }

        [Fact]
        public void R2b_LeaderSlotCount_NeverExceedsOne()
        {
            var fx = NewFixture();
            var f = fx.Roster.Faction("f1");

            Assert.Equal(1, LeaderSlotCount(f));

            KillLeader(f);
            fx.System.Tick("f1", 0);
            Assert.Equal(0, LeaderSlotCount(f));

            int tick = 0;
            var settled = AdvanceToEnd(fx, "f1", ref tick);

            Assert.True(settled.Settled);
            Assert.Equal(1, LeaderSlotCount(f));
            Assert.Equal(1, f.LeadersAlive);
        }

        [Fact]
        public void R2b_PreviousLeaderReturns_CancelsSuccession_AndResetsExtends()
        {
            var fx = NewFixture();
            var f = fx.Roster.Faction("f1");

            string leaderId = KillLeader(f);
            fx.System.Tick("f1", 0);
            Assert.Equal(SuccessionState.Contest, fx.System.State("f1"));

            // 保释回归：status 回 alive（position 仍是 Vacated）
            f.SetStatus(leaderId, NpcStatus.Alive);
            var r = fx.System.Tick("f1", 36);

            Assert.True(r.LeaderReturned);
            Assert.Equal(SuccessionState.Stable, r.State);
            Assert.Equal(FactionPosition.Leader, f.Materialize(leaderId).Position);
            Assert.Equal(1, f.LeadersAlive);
            Assert.Equal(0, fx.System.Vacancy("f1").ExtendCount);
            Assert.Empty(fx.Host.Settlements);
        }

        [Fact]
        public void F1_SkipsFaction_WhenHostRefusesSuccession()
        {
            // R2 的三种排除情形（RICO 一锅端 / 客户收编 / 已覆灭）合并在 host.CanSucceed
            var fx = NewFixture();
            fx.Host.AllowSucceed = false;

            KillLeader(fx.Roster.Faction("f1"));
            var r = fx.System.Tick("f1", 0);

            Assert.False(r.EnteredVacancy);
            Assert.Equal(SuccessionState.Stable, r.State);
            Assert.Equal(-1, fx.System.Vacancy("f1").VacancySinceTick);
        }

        // ====================================================================
        // F2 · 候选池
        // ====================================================================

        [Fact]
        public void F2_CadreCandidates_AreAllPresent_AndNoFallbackTriggered()
        {
            var fx = NewFixture();
            var f = fx.Roster.Faction("f1");

            KillLeader(f);
            fx.System.Tick("f1", 0);

            var pool = fx.System.BuildCandidatePool("f1");

            // F2 是**三段拼接**：干部层非 Leader（段 1）在前段，活跃层合格者（段 2）续接；
            // 段 1 非空 ⇒ 不触发段 3 的兜底提拔
            int cadreCandidates = 0;
            for (int i = 0; i < pool.Count; i++)
            {
                Assert.False(pool.Candidates[i].Drafted);
                if (pool.Candidates[i].FromCadre) cadreCandidates++;
            }

            Assert.Equal(CadreCounts[0] - 1, cadreCandidates);
            Assert.True(pool.Count >= cadreCandidates);
        }

        [Fact]
        public void F2_PoolNeverEmpty_UsesBackgroundFallback()
        {
            var fx = NewFixture();
            var f = fx.Roster.Faction("f1");

            KillLeader(f);
            for (int i = 0; i < f.CadreIds.Count; i++)
            {
                var card = f.Materialize(f.CadreIds[i]);
                if (card.Position != FactionPosition.Leader
                    && card.Position != FactionPosition.Vacated)
                    card.Status = NpcStatus.Dead;
            }
            for (int i = 0; i < f.FieldActiveIds.Count; i++)
                f.Materialize(f.FieldActiveIds[i]).Status = NpcStatus.Dead;

            fx.System.Tick("f1", 0);
            var pool = fx.System.BuildCandidatePool("f1");

            // |pool| ≥ 1 是硬不变量：1+2 段皆空 → 段 3 兜底
            Assert.Single(pool.Candidates);
            Assert.True(pool.Candidates[0].Drafted);
            Assert.Equal("bg-f1-0", pool.Candidates[0].NpcId);
        }

        [Fact]
        public void F2_FallbackCandidate_HasNoRelations_AndIsNotCadreYet()
        {
            var fx = NewFixture();
            var f = fx.Roster.Faction("f1");

            KillLeader(f);
            for (int i = 0; i < f.CadreIds.Count; i++)
            {
                var card = f.Materialize(f.CadreIds[i]);
                if (card.Position != FactionPosition.Leader
                    && card.Position != FactionPosition.Vacated)
                    card.Status = NpcStatus.Dead;
            }
            for (int i = 0; i < f.FieldActiveIds.Count; i++)
                f.Materialize(f.FieldActiveIds[i]).Status = NpcStatus.Dead;

            fx.System.Tick("f1", 0);

            var drafted = f.Materialize("bg-f1-0");
            Assert.Empty(drafted.Relations);
            Assert.Equal(0, drafted.PersonalH);
            Assert.Equal(NpcTier.Active, drafted.Tier);   // 定鼎前不占 Leader 位（R2b）
            Assert.Null(drafted.Position);
            Assert.Equal(0, LeaderSlotCount(f));
        }

        [Fact]
        public void F2_BackgroundIndex_IsMonotonicAcrossVacancies()
        {
            var fx = NewFixture();
            var f = fx.Roster.Faction("f3");

            // 第一轮真空 → 兜底 index 0
            WipeFaction(f);
            int tick = 0;
            var first = AdvanceToEnd(fx, "f3", ref tick);
            Assert.True(first.Settled);
            Assert.Equal("bg-f3-0", first.SettledLeaderId);
            Assert.Equal(1, f.NextBackgroundIndex);

            // 第二轮真空 → index 1（**不得固定为 0**）
            WipeFaction(f);
            var second = AdvanceToEnd(fx, "f3", ref tick);
            Assert.True(second.Settled);
            Assert.Equal("bg-f3-1", second.SettledLeaderId);
        }

        // ====================================================================
        // F5 · 窗口与延长
        // ====================================================================

        [Fact]
        public void F5_ExtendsOnCandidateLoss_AndCapsAtFifteen()
        {
            var fx = NewFixture();
            var f = fx.Roster.Faction("f1");

            KillLeader(f);
            var r0 = fx.System.Tick("f1", 0);
            Assert.Equal(10, r0.DeadlineTurns);
            Assert.False(r0.Prolonged);

            // 折损 1 名候选 → 13 回合
            string victim1 = fx.System.BuildCandidatePool("f1").CandidateIds[0];
            f.SetStatus(victim1, NpcStatus.Arrested);
            var r1 = fx.System.Tick("f1", 1);
            Assert.Equal(1, r1.ExtendCount);
            Assert.Equal(13, r1.DeadlineTurns);
            Assert.True(r1.Prolonged);

            // 再折损 2 名 → min(10 + 3*3, 15) = 15，封顶
            var remaining = fx.System.BuildCandidatePool("f1").CandidateIds;
            f.SetStatus(remaining[0], NpcStatus.Dead);
            f.SetStatus(remaining[1], NpcStatus.Dead);
            var r2 = fx.System.Tick("f1", 2);
            Assert.Equal(3, r2.ExtendCount);
            Assert.Equal(15, r2.DeadlineTurns);
            Assert.True(r2.Prolonged);

            // 继续折损 → 仍 15（封顶恒成立，堵死「无限冻结」）
            var left = fx.System.BuildCandidatePool("f1").CandidateIds;
            if (left.Count > 0)
            {
                f.SetStatus(left[0], NpcStatus.Dead);
                var r3 = fx.System.Tick("f1", 3);
                Assert.Equal(15, r3.DeadlineTurns);
            }
        }

        [Fact]
        public void F5_DeadlineTick_IsVacancyStart_Plus_TurnsTimesTickPerTurn()
        {
            var fx = NewFixture();
            KillLeader(fx.Roster.Faction("f1"));

            var r = fx.System.Tick("f1", 100);

            Assert.Equal(100, fx.System.Vacancy("f1").VacancySinceTick);
            Assert.Equal(100 + 10 * TicksPerTurn, fx.System.Vacancy("f1").DeadlineTick);

            // 未到期不定鼎
            var r2 = fx.System.Tick("f1", 100 + 10 * TicksPerTurn - 1);
            Assert.False(r2.Settled);

            var r3 = fx.System.Tick("f1", 100 + 10 * TicksPerTurn);
            Assert.True(r3.Settled);
        }

        // ====================================================================
        // F3 · 六种继位方式
        // ====================================================================

        [Fact]
        public void F3_Brawl_SingleCandidateShortCircuits_AndIsDeterministic()
        {
            var fx = NewFixture();

            // 手工池：单候选直接上位
            var solo = new CandidatePool("f1", new List<SuccessionCandidate>
            {
                new SuccessionCandidate { NpcId = "solo", Authority = 1f },
            });
            Assert.Equal("solo", fx.System.ResolveLeader("f1", solo, 0));

            // 多候选：同 seed 两次同结果
            KillLeader(fx.Roster.Faction("f1"));
            fx.System.Tick("f1", 0);
            var pool = fx.System.BuildCandidatePool("f1");
            Assert.True(pool.Count > 1);

            string a = fx.System.ResolveLeader("f1", pool, 0);
            string b = fx.System.ResolveLeader("f1", pool, 0);
            Assert.Equal(a, b);
            Assert.Contains(a, pool.CandidateIds);
        }

        [Fact]
        public void F3_Chi_ProducesUpsets_ThatDisappearAtChiZero()
        {
            // 手工池：两名候选 authority 几乎相同（爆冷可翻盘），roster 不参与
            var pool = new CandidatePool("f1", new List<SuccessionCandidate>
            {
                new SuccessionCandidate { NpcId = "aaa", Authority = 1.00f },
                new SuccessionCandidate { NpcId = "bbb", Authority = 0.99f },
            });

            // χ = 0（关掉爆冷）→ 恒取 authority 最高者
            var noChiConfig = SuccessionConf();
            noChiConfig.BrawlChance = 0f;
            var noChi = new SuccessionSystem(
                new NpcRoster(WorldSeed, RosterConfig()), noChiConfig,
                new RecordingHost(), WorldSeed);
            Assert.Equal("aaa", noChi.ResolveLeader("f1", pool, 0));

            // χ = 0.35 且跨种子 → 出现低 authority 者夺冠（爆冷真的生效）
            bool upset = false;
            for (int seed = 1; seed <= 60 && !upset; seed++)
            {
                var sys = new SuccessionSystem(
                    new NpcRoster(seed, RosterConfig()), SuccessionConf(),
                    new RecordingHost(), seed);
                if (string.Equals(sys.ResolveLeader("f1", pool, 0), "bbb", StringComparison.Ordinal))
                    upset = true;
            }

            Assert.True(upset, "χ 未产生爆冷：低 authority 候选从未翻盘");
        }

        [Fact]
        public void F3_Council_DegeneratesToPoolHead_WhenNoElders()
        {
            var fx = NewFixture();
            var f = fx.Roster.Faction("f2");

            KillLeader(f);
            for (int i = 0; i < f.CadreIds.Count; i++)
            {
                var card = f.Materialize(f.CadreIds[i]);
                if (card.Position != FactionPosition.Leader
                    && card.Position != FactionPosition.Vacated)
                    card.Status = NpcStatus.Dead;
            }
            for (int i = 0; i < f.FieldActiveIds.Count; i++)
                f.Materialize(f.FieldActiveIds[i]).Status = NpcStatus.Dead;

            fx.System.Tick("f2", 0);
            var pool = fx.System.BuildCandidatePool("f2");

            // 长老集合为空（干部层被打空）→ 退化为按 F2 序取 pool[0]
            Assert.Single(pool.Candidates);
            Assert.Equal(pool.Candidates[0].NpcId, fx.System.ResolveLeader("f2", pool, 0));
        }

        [Fact]
        public void F3_Protocol_TieBreaksToLowerAuthority()
        {
            var fx = NewFixture();

            // 两个都不在名册内的候选 → 入边强度同为 0 → 并列
            var pool = new CandidatePool("f3", new List<SuccessionCandidate>
            {
                new SuccessionCandidate { NpcId = "zzz-high", Authority = 9f },
                new SuccessionCandidate { NpcId = "aaa-low", Authority = 1f },
            });

            // 池按 authority 降序 → pool[0] 是 authority 高者；protocol 应取**低**者
            Assert.Equal("zzz-high", pool.Candidates[0].NpcId);
            Assert.Equal("aaa-low", fx.System.ResolveLeader("f3", pool, 0));
        }

        [Fact]
        public void F3_Oracle_HasBothBranches()
        {
            // cycle = vacancy_since_tick，同一轮真空内 U 固定 → 跨种子取两个分支
            bool sawPoolHead = false;
            bool sawOther = false;

            for (int seed = 1; seed <= 80 && !(sawPoolHead && sawOther); seed++)
            {
                var fx = NewFixture(seed);
                KillLeader(fx.Roster.Faction("f4"));
                fx.System.Tick("f4", 0);
                var pool = fx.System.BuildCandidatePool("f4");
                if (pool.Count < 2) continue;

                string winner = fx.System.ResolveLeader("f4", pool, 0);
                if (string.Equals(winner, pool.Candidates[0].NpcId, StringComparison.Ordinal))
                    sawPoolHead = true;
                else sawOther = true;
            }

            // U < p_oracle → 长老会指定者（pool[0]）；否则纯神谕（条件重映射后可能取到任意位）
            Assert.True(sawPoolHead, "未观察到「长老会指定者」分支");
            Assert.True(sawOther, "未观察到「纯神谕」分支");
        }

        [Fact]
        public void F3_Contract_AirdropsWhenPoolIsOnlyDrafted()
        {
            var fx = NewFixture();

            var pool = new CandidatePool("f6", new List<SuccessionCandidate>
            {
                new SuccessionCandidate { NpcId = "bg-f6-0", Drafted = true, Authority = 0.1f },
            });

            // 兜底者无合同链 → 财团空降，直接上位（不出现无解的 contract 排序）
            Assert.Equal("bg-f6-0", fx.System.ResolveLeader("f6", pool, 0));
        }

        [Fact]
        public void F3_Clan_IsDeterministic_AndReturnsPoolMember()
        {
            var fx = NewFixture();
            var f = fx.Roster.Faction("f5");

            KillLeader(f);
            fx.System.Tick("f5", 0);

            var pool = fx.System.BuildCandidatePool("f5");
            string winner = fx.System.ResolveLeader("f5", pool, 0);

            Assert.Contains(winner, pool.CandidateIds);
            Assert.Equal(winner, fx.System.ResolveLeader("f5", pool, 0));   // 确定性
        }

        // ====================================================================
        // F6 · 定鼎与交接
        // ====================================================================

        [Fact]
        public void F6_Settlement_PlacesLeader_AndKeepsCadreHoles()
        {
            var fx = NewFixture();
            var f = fx.Roster.Faction("f1");

            KillLeader(f);

            // 同一次真空里再斩一个功能位（军师）
            string staffId = null;
            for (int i = 0; i < f.CadreIds.Count; i++)
            {
                var card = f.Materialize(f.CadreIds[i]);
                if (card.Position == FactionPosition.Staff) { staffId = card.NpcId; break; }
            }
            Assert.NotNull(staffId);
            f.SetStatus(staffId, NpcStatus.Dead);

            int tick = 0;
            var settled = AdvanceToEnd(fx, "f1", ref tick);

            Assert.True(settled.Settled);
            Assert.Equal(1, f.LeadersAlive);

            // 孔洞保留：军师不会被补员（新老大继承一个残破的班底）
            Assert.Equal(NpcStatus.Dead, f.Materialize(staffId).Status);
            Assert.Equal(CadreCounts[0], f.CadreIds.Count);
            Assert.Equal(CadreCounts[0] - 2, f.AliveCount(NpcTier.Cadre));

            var settlement = fx.Host.Settlements[fx.Host.Settlements.Count - 1];
            Assert.Equal("f1", settlement.FactionId);
            Assert.Equal(settled.SettledLeaderId, settlement.NewLeaderId);
            Assert.False(settlement.DraftedFromBackground);
            Assert.Equal(0, settlement.ExtendCount);
        }

        [Fact]
        public void F6_PuppetFlag_IsWrittenAfterReset()
        {
            var fx = NewFixture();
            var f = fx.Roster.Faction("f1");

            KillLeader(f);
            fx.System.Tick("f1", 0);

            // f1 走 brawl（有爆冷），故把**全部候选**标为玩家扶植——无论谁上位都应带 puppet
            foreach (var id in fx.System.BuildCandidatePool("f1").CandidateIds)
                fx.Host.PuppetCandidates.Add(id);

            int tick = 0;
            var settled = AdvanceToEnd(fx, "f1", ref tick);
            Assert.True(settled.Settled);

            Assert.True(fx.System.Vacancy("f1").Puppet);

            var settlement = fx.Host.Settlements[fx.Host.Settlements.Count - 1];
            Assert.True(settlement.Puppet);
            Assert.Equal(settled.SettledLeaderId, settlement.NewLeaderId);
        }

        [Fact]
        public void F6_ActiveLayerWinner_IsPromotedIntoCadre()
        {
            // 活跃层获胜者必须升入干部层占 Leader 位（#34 R1 的「唯一例外」的执行入口）
            var fx = NewFixture();
            var f = fx.Roster.Faction("f1");

            KillLeader(f);
            fx.System.Tick("f1", 0);   // 前老大让位 → Leader 槽空

            int cadreBefore = f.CadreIds.Count;
            int activeBefore = f.FieldActiveIds.Count;

            var promoted = f.PromoteToCadre("active-f1-0", FactionPosition.Leader);

            Assert.Equal(NpcTier.Cadre, promoted.Tier);
            Assert.Equal(FactionPosition.Leader, promoted.Position);
            Assert.Contains("active-f1-0", f.CadreIds);
            Assert.DoesNotContain("active-f1-0", f.FieldActiveIds);
            Assert.Equal(cadreBefore + 1, f.CadreIds.Count);
            Assert.Equal(activeBefore - 1, f.FieldActiveIds.Count);
            Assert.Equal(1, LeaderSlotCount(f));
        }

        // ====================================================================
        // 边界
        // ====================================================================

        [Fact]
        public void Extinction_WhenFallbackCandidatesAreExhausted()
        {
            var fx = NewFixture();
            var f = fx.Roster.Faction("f3");   // 背景层只有 3 人

            Assert.Equal(3, f.BackgroundAvailable);

            int tick = 0;
            var last = default(SuccessionStepResult);

            for (int round = 0; round < 4; round++)
            {
                WipeFaction(f);
                last = AdvanceToEnd(fx, "f3", ref tick);
                if (last.Extinction) break;
            }

            Assert.NotNull(last);
            Assert.True(last.Extinction, "背景层耗尽后应转 extinction");
            Assert.False(f.CanDraftBackground);
            Assert.Equal(SuccessionState.Stable, fx.System.State("f3"));
            Assert.Contains("f3", fx.Host.Extinctions);
        }

        [Fact]
        public void F4_Penalty_PowerAndAgendaRenormalization()
        {
            var fx = NewFixture();
            var p = fx.System.ComputePenalty("f1");

            Assert.Equal(0.70f, p.KappaVac, 3);
            Assert.Equal(0.60f, p.MuVac, 3);
            Assert.Equal(56f, p.PowerFromRecompute(80f), 3);
            Assert.Equal(1.15f, p.NeighborGateMultiplier, 3);
            Assert.Equal(0.70f, p.PlayerResistMultiplier, 3);

            var w = new[] { 0.20f, 0.45f, 0.30f, 0.05f };
            var w2 = p.RenormalizeAgendas(w);

            Assert.Equal(0.20f, w[0], 4);      // 入参未被改写
            Assert.Equal(0.45f, w[1], 4);
            Assert.True(w2[1] < w[1], "μ_vac < 1 必须压低 w_warfare");
            float sum = w2[0] + w2[1] + w2[2] + w2[3];
            Assert.Equal(1f, sum, 3);          // Σw = 1 硬不变量
        }

        [Fact]
        public void Replay_SameSeedSameOutcome()
        {
            string Run(int seed)
            {
                var fx = NewFixture(seed);
                KillLeader(fx.Roster.Faction("f1"));
                int tick = 0;
                var r = AdvanceToEnd(fx, "f1", ref tick);
                return r.SettledLeaderId;
            }

            Assert.Equal(Run(WorldSeed), Run(WorldSeed));
        }

        [Fact]
        public void TickAll_CoversEveryFaction_InConfiguredOrder()
        {
            var fx = NewFixture();
            var results = fx.System.TickAll(0);

            Assert.Equal(fx.Roster.FactionIds, fx.System.FactionIds);
            Assert.Equal(fx.Roster.FactionIds.Count, results.Count);
            for (int i = 0; i < results.Count; i++)
            {
                Assert.Equal(fx.Roster.FactionIds[i], results[i].FactionId);
            }
        }
    }
}
