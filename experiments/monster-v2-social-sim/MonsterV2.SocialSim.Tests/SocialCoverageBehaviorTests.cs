using MonsterV2.SocialSim.Config;
using MonsterV2.SocialSim.Engine;
using MonsterV2.SocialSim.Model;
using MonsterV2.SocialSim.Phases;

namespace MonsterV2.SocialSim.Tests;

/// <summary>
/// 社会关系覆盖 V0.3 行为级测试：验证 CA 联络全过程遵守组织者的累计覆盖上限，
/// 而不只是验证 ReachCount 数学换算（那部分见 SocialCoverageTests）。
/// 场景用随附配置构造：关闭涌现、缩小每 Tick 联络配额，使覆盖率上限成为绑定约束。
/// </summary>
public class SocialCoverageBehaviorTests
{
    private const double RuralRate = 0.10; // 农户档下限，limit = ceil(eligible × 0.10) ≈ 7~8

    /// <summary>构造可控场景：知情+高挫败的全员意愿池、单一指定组织者、无涌现、足量小子组基数。</summary>
    private static (SimState State, Organizer Organizer, SimConfig Cfg) MakeScene(
        double rate = RuralRate, int connections = 99, int perTick = 3)
    {
        var cfg = TestEnv.Clone(TestEnv.LoadShippedConfig());
        cfg.Organizer.EmergenceEnabled = false;
        cfg.Organizer.ContactCohortsPerTick = perTick;
        var state = new SimState(cfg, seed: 20261213);
        EnsureCohortCount(state, targetCohorts: 80, chunkSize: 12); // 随附配置初始仅 ~10 个子组
        foreach (var c in state.Cohorts.Where(c => !c.IsCaParticipant))
        {
            c.GranaryKnown = true;
            c.Frustration = 2.0;
        }
        state.Organizers.Clear();
        var organizer = NewOrganizer("O-T0", state.Cohorts[0].CohortId, cfg, rate, connections);
        state.Organizers.Add(organizer);
        return (state, organizer, cfg);
    }

    /// <summary>把大子组拆成小块，使场景有足够多的存活子组，让覆盖率上限成为绑定约束。</summary>
    private static void EnsureCohortCount(SimState state, int targetCohorts, int chunkSize)
    {
        int guard = 0;
        while (state.Cohorts.Count(c => !c.IsCaParticipant && c.PopulationCount > 0) < targetCohorts && guard < 500)
        {
            var source = state.Cohorts
                .Where(c => !c.IsCaParticipant && c.PopulationCount >= chunkSize * 2)
                .OrderByDescending(c => c.PopulationCount)
                .ThenBy(c => c.CohortId, StringComparer.Ordinal)
                .FirstOrDefault();
            if (source is null) break;
            CohortOps.Split(state, source, chunkSize, "覆盖测试", "测试场景：拆分子组以放大子组基数");
            guard++;
        }
    }

    private static Organizer NewOrganizer(string id, string cohortId, SimConfig cfg, double rate, int connections) => new()
    {
        OrganizerId = id,
        GroupType = SocialGroupType.RuralHousehold,
        SocialCoverageRate = rate,
        RegionId = cfg.Scenario.RegionId,
        Stratum = SocialStratum.CommonFarmer,
        SourceCohortId = cohortId,
        OriginTag = "TestScene",
        CoordinationCapability = 0.9,
        SocialConnections = connections,
        Motivation = 0.9,
        GranaryKnown = true,
        CreatedTick = 0,
    };

    /// <summary>把全体存活普通子组登记为本目标请愿者（意愿池永远充足，联络停止只可能是覆盖预算耗尽）。</summary>
    private static void SeedIntentsForAll(SimState state, int peoplePerCohort = 12)
    {
        var intents = new TickIntents();
        foreach (var c in state.Cohorts.Where(c => !c.IsCaParticipant && c.PopulationCount > 0))
            intents.AddCohortChoosers(intents.PetitionChoosers, CaObjectiveType.FoodRelief,
                c.CohortId, Math.Min(peoplePerCohort, c.PopulationCount));
        state.Intents = intents;
    }

    /// <summary>推进一 Tick：只跑 CA 阶段（其余阶段与本组测试无关）。</summary>
    private static void AdvanceCaTick(SimState state)
    {
        state.World.Tick += 1;
        CaPhase.Run(state);
    }

    private static int CoverageLimit(Organizer organizer) =>
        SocialCoverageModel.ReachCount(organizer.SocialCoverageBaseCohortCount
            ?? throw new InvalidOperationException("CA 首次有效联络后必须固定覆盖基数"), organizer.SocialCoverageRate);

    /// <summary>仍从未联络过、且有真实动因与信息的存活子组数（>0 说明停止联络不是意愿池枯竭）。</summary>
    private static int FreshWillingCount(SimState state, CollectiveActor ca) =>
        state.Cohorts.Count(c => !c.IsCaParticipant && c.PopulationCount > 0
                                 && !ca.ContactedCohortIds.Contains(c.CohortId, StringComparer.Ordinal));

    [Fact]
    public void Cumulative_Cap_Contacts_Grow_Then_Stop_At_Coverage_Limit()
    {
        var (state, organizer, cfg) = MakeScene(rate: RuralRate, connections: 99, perTick: 3);
        int eligibleBeforeFormation = state.Cohorts.Count(c =>
            !c.IsCaParticipant && c.RegionId == cfg.Scenario.RegionId && c.PopulationCount > 0);

        SeedIntentsForAll(state);
        CaPhase.Run(state); // 第 0 Tick：形成 CA-1 并完成首批联络
        var ca = Assert.Single(state.Cas, c => c.Objective == CaObjectiveType.FoodRelief);
        Assert.Equal("O-T0", ca.OrganizerId);
        Assert.Equal(eligibleBeforeFormation, organizer.SocialCoverageBaseCohortCount!.Value);
        Assert.True(state.Cohorts.Count(c =>
                !c.IsCaParticipant && c.RegionId == ca.RegionId && c.PopulationCount > 0)
            < organizer.SocialCoverageBaseCohortCount!.Value,
            "首批成员转入 CA 后，当前可联络集合应缩小，但覆盖基数必须保持首次联络前的值");

        int generousLimit = CoverageLimit(organizer);
        Assert.True(generousLimit >= 2, $"场景前提：覆盖上限应大于单 Tick 预算才有累计过程（{generousLimit}）");

        // 累计推进：每 Tick 预算 = min(3, 覆盖余量)，跨 Tick 逐步逼近上限
        int stallTick = -1;
        for (int i = 0; i < 12; i++)
        {
            SeedIntentsForAll(state);
            AdvanceCaTick(state);
            Assert.True(organizer.CumulativeContactedCohortIds.Count <= generousLimit,
                "累计联络数量不得突破覆盖率换算上限");
            Assert.True(organizer.CumulativeContactedCohortIds.Count == ca.ContactedCohortIds.Count,
                "本场景无谱系合并：CA 记账与组织者累计应一致");
            if (organizer.CumulativeContactedCohortIds.Count == generousLimit)
            {
                stallTick = state.Tick;
                break;
            }
            if (organizer.CumulativeContactedCohortIds.Count ==
                CoverageLimit(organizer))
            {
                stallTick = state.Tick; // eligible 缩小后上限收紧，同样视为触顶
                break;
            }
        }
        Assert.True(stallTick >= 0, "意愿池充足时，联络停止只能因为覆盖预算耗尽");

        // 触顶后连续 3 Tick：有新意愿子组存在，但联络数量不再增加
        int atCap = organizer.CumulativeContactedCohortIds.Count;
        for (int i = 0; i < 3; i++)
        {
            SeedIntentsForAll(state);
            AdvanceCaTick(state);
            Assert.True(FreshWillingCount(state, ca) > 0, "场景前提：触顶后仍有未联络的意愿子组");
            Assert.Equal(atCap, organizer.CumulativeContactedCohortIds.Count);
            Assert.Equal(atCap, ca.ContactedCohortIds.Count);
        }
        TestEnv.AssertFullConservation(state);
    }

    [Fact]
    public void Duplicate_Contact_Does_Not_Consume_Coverage_Quota()
    {
        var (state, organizer, _) = MakeScene(rate: RuralRate, perTick: 3);
        SeedIntentsForAll(state);
        CaPhase.Run(state);
        var ca = Assert.Single(state.Cas, c => c.Objective == CaObjectiveType.FoodRelief);
        Assert.Equal(3, organizer.CumulativeContactedCohortIds.Count);

        // 后续 Tick 意愿池只含已联络子组：过滤后无新联络，累计数量不得增加
        var dupIntents = new TickIntents();
        foreach (var already in ca.ContactedCohortIds.ToList())
            dupIntents.AddCohortChoosers(dupIntents.PetitionChoosers, CaObjectiveType.FoodRelief, already, 12);
        state.Intents = dupIntents;
        AdvanceCaTick(state);

        Assert.Equal(3, organizer.CumulativeContactedCohortIds.Count);
        Assert.Equal(3, ca.ContactedCohortIds.Count);
    }

    [Fact]
    public void Invalid_Contact_Target_Does_Not_Consume_Coverage_Quota()
    {
        var (state, organizer, _) = MakeScene(rate: RuralRate, perTick: 3);
        SeedIntentsForAll(state);
        CaPhase.Run(state);
        var ca = Assert.Single(state.Cas, c => c.Objective == CaObjectiveType.FoodRelief);
        Assert.Equal(3, organizer.CumulativeContactedCohortIds.Count);

        // 意愿池 = 1 个已消亡子组（人口清零）+ 1 个有效子组 + 1 个不存在的 id
        var victim = state.Cohorts.First(c => !c.IsCaParticipant && c.PopulationCount > 0
                                              && !ca.ContactedCohortIds.Contains(c.CohortId, StringComparer.Ordinal));
        var survivor = state.Cohorts.First(c => c != victim && !c.IsCaParticipant && c.PopulationCount > 0
                                                && !ca.ContactedCohortIds.Contains(c.CohortId, StringComparer.Ordinal));
        CohortOps.MoveMembers(victim, survivor, victim.PopulationCount, "测试：子组消亡");

        var intents = new TickIntents();
        intents.AddCohortChoosers(intents.PetitionChoosers, CaObjectiveType.FoodRelief, victim.CohortId, 12);
        intents.AddCohortChoosers(intents.PetitionChoosers, CaObjectiveType.FoodRelief, survivor.CohortId, 12);
        intents.AddCohortChoosers(intents.PetitionChoosers, CaObjectiveType.FoodRelief, "C-999", 12);
        state.Intents = intents;
        AdvanceCaTick(state);

        // 只有有效子组被联络并计入；消亡与不存在的 id 不记账、不占名额
        Assert.Equal(4, organizer.CumulativeContactedCohortIds.Count);
        Assert.Equal(4, ca.ContactedCohortIds.Count);
        Assert.DoesNotContain(victim.CohortId, ca.ContactedCohortIds);
        Assert.DoesNotContain("C-999", ca.ContactedCohortIds);
        Assert.Contains(survivor.CohortId, ca.ContactedCohortIds);
    }

    [Fact]
    public void Different_Group_Types_Sample_Within_Own_Ranges_And_Reach_Differently()
    {
        // 同一随机种子经各自类型登记区间抽样：档位必须互不越界
        var rural = SocialCoverageModel.SampleRate(SocialGroupType.RuralHousehold, new Rng(7));
        var noble = SocialCoverageModel.SampleRate(SocialGroupType.NobleHouse, new Rng(7));
        Assert.InRange(rural, 0.10, 0.20);
        Assert.InRange(noble, 0.40, 0.70);

        // 相同子组基数下，高档位换算出的累计可触达数量必然更大
        var (state, _, cfg) = MakeScene(rate: rural);
        int eligible = state.Cohorts.Count(c => !c.IsCaParticipant && c.PopulationCount > 0);
        int ruralReach = SocialCoverageModel.ReachCount(eligible, rural);
        int nobleReach = SocialCoverageModel.ReachCount(eligible, noble);
        Assert.True(nobleReach > ruralReach,
            $"高档位（{nobleReach}）必须比低档位（{ruralReach}）可触达更多子组");
    }

    [Fact]
    public void Fixed_Seed_Reproduces_Coverage_And_Contacts_End_To_End()
    {
        var a = TestEnv.MakeRunner(TestEnv.LoadShippedConfig(), seed: 42);
        var b = TestEnv.MakeRunner(TestEnv.LoadShippedConfig(), seed: 42);
        TestEnv.RunWithConservation(a, 30);
        TestEnv.RunWithConservation(b, 30);

        var sa = a.State;
        var sb = b.State;
        // 覆盖率：按创建顺序逐一对齐
        Assert.Equal(sa.Organizers.Count, sb.Organizers.Count);
        for (int i = 0; i < sa.Organizers.Count; i++)
        {
            Assert.Equal(sa.Organizers[i].SocialCoverageRate, sb.Organizers[i].SocialCoverageRate);
            Assert.Equal(sa.Organizers[i].GroupType, sb.Organizers[i].GroupType);
            Assert.Equal(sa.Organizers[i].CumulativeContactedCohortIds, sb.Organizers[i].CumulativeContactedCohortIds);
        }
        // CA 联络：逐 CA 对齐
        Assert.Equal(sa.Cas.Count, sb.Cas.Count);
        for (int i = 0; i < sa.Cas.Count; i++)
        {
            Assert.Equal(sa.Cas[i].ContactedCohortIds, sb.Cas[i].ContactedCohortIds);
            Assert.Equal(sa.Cas[i].ParticipantCount, sb.Cas[i].ParticipantCount);
        }
    }

    [Fact]
    public void No_Organizer_Keeps_V02_Per_Tick_Contact_Quota()
    {
        var (state, organizer, _) = MakeScene(rate: RuralRate, perTick: 3);
        SeedIntentsForAll(state);
        CaPhase.Run(state);
        var ca = Assert.Single(state.Cas, c => c.Objective == CaObjectiveType.FoodRelief);

        // 组织者从状态中消失（如被移除）：CA 失去覆盖约束，回到 V0.2 每 Tick 配额
        state.Organizers.Remove(organizer);
        int contacted = ca.ContactedCohortIds.Count;
        for (int i = 0; i < 3; i++)
        {
            SeedIntentsForAll(state);
            AdvanceCaTick(state);
            Assert.Equal(contacted + 3, ca.ContactedCohortIds.Count); // 每 Tick 恰好 +3，无累计钳制
            contacted = ca.ContactedCohortIds.Count;
        }
        Assert.True(contacted > CoverageLimit(organizer),
            "无组织者时的累计联络可以超过任何覆盖率上限（保持 V0.2 行为）");
    }

    [Fact]
    public void Withdrawn_Organizer_CA_Still_Respects_The_Coverage_Cap()
    {
        var (state, organizer, _) = MakeScene(rate: RuralRate, perTick: 3);
        SeedIntentsForAll(state);
        CaPhase.Run(state);
        var ca = Assert.Single(state.Cas, c => c.Objective == CaObjectiveType.FoodRelief);

        // 组织者退出（不可用）但仍在册：其累计覆盖上限仍然约束该 CA
        organizer.Available = false;
        int generousLimit = CoverageLimit(organizer);
        for (int i = 0; i < 12; i++)
        {
            SeedIntentsForAll(state);
            AdvanceCaTick(state);
            Assert.True(organizer.CumulativeContactedCohortIds.Count <= generousLimit,
                "组织者退出后，CA 联络仍不得突破其覆盖上限");
            if (FreshWillingCount(state, ca) > 0 &&
                organizer.CumulativeContactedCohortIds.Count ==
                CoverageLimit(organizer))
                break;
        }
        int atCap = organizer.CumulativeContactedCohortIds.Count;
        Assert.True(FreshWillingCount(state, ca) > 0, "场景前提：触顶后仍有未联络的意愿子组");
        SeedIntentsForAll(state);
        AdvanceCaTick(state);
        Assert.Equal(atCap, organizer.CumulativeContactedCohortIds.Count);
    }

    [Fact]
    public void Serial_Leadership_Cannot_Form_Another_CA_After_Coverage_Is_Exhausted()
    {
        var (state, organizer, _) = MakeScene(rate: RuralRate, perTick: 3);
        // 第一段：把 CA-1 联络到覆盖上限
        SeedIntentsForAll(state);
        CaPhase.Run(state);
        var ca1 = Assert.Single(state.Cas, c => c.Objective == CaObjectiveType.FoodRelief);
        for (int i = 0; i < 12 && organizer.CumulativeContactedCohortIds.Count <
                 CoverageLimit(organizer); i++)
        {
            SeedIntentsForAll(state);
            AdvanceCaTick(state);
        }
        int exhausted = organizer.CumulativeContactedCohortIds.Count;
        Assert.True(exhausted > 0);

        // CA-1 收尾（模拟完成/解散），组织者释放
        ca1.Status = CaStatus.Dissolved;
        organizer.LeadingCaId = null;

        // 第二段：覆盖余量为 0，同一组织者不能再创建没有首批联络对象的空转 CA
        SeedIntentsForAll(state);
        AdvanceCaTick(state);
        Assert.Single(state.Cas);
        Assert.Equal(CaStatus.Dissolved, ca1.Status);
        Assert.Null(organizer.LeadingCaId);
        Assert.Equal(exhausted, organizer.CumulativeContactedCohortIds.Count);
    }

    [Fact]
    public void Serial_Leadership_Second_CA_Reuses_The_Fixed_Coverage_Base()
    {
        var (state, organizer, cfg) = MakeScene(rate: RuralRate, perTick: 3);
        int eligibleBeforeFormation = state.Cohorts.Count(c =>
            !c.IsCaParticipant && c.RegionId == cfg.Scenario.RegionId && c.PopulationCount > 0);

        // 第一段：CA-1 形成并完成首批联络，覆盖基数固定为首次联络前的规模
        SeedIntentsForAll(state);
        CaPhase.Run(state);
        var ca1 = Assert.Single(state.Cas, c => c.Objective == CaObjectiveType.FoodRelief);
        Assert.Equal(eligibleBeforeFormation, organizer.SocialCoverageBaseCohortCount!.Value);
        int fixedBase = organizer.SocialCoverageBaseCohortCount.Value;
        int limit = CoverageLimit(organizer);

        // CA-1 收尾（首批成员仍滞留其参与子组），组织者释放；此时可联络集合已小于固定基数
        ca1.Status = CaStatus.Dissolved;
        organizer.LeadingCaId = null;
        Assert.True(
            state.Cohorts.Count(c => !c.IsCaParticipant && c.RegionId == cfg.Scenario.RegionId && c.PopulationCount > 0)
            < fixedBase,
            "场景前提：CA-1 首批成员转入后，当前可联络集合应小于固定基数");

        // 第二段：覆盖余量尚存，同一组织者对未联络过的有效子组形成 CA-2 —— 基数不得按缩小后的集合重算
        SeedIntentsForAll(state);
        AdvanceCaTick(state);
        Assert.Equal(2, state.Cas.Count);
        var ca2 = state.Cas.First(c => c.CaId != ca1.CaId);
        Assert.Equal("O-T0", ca2.OrganizerId);
        Assert.True(ca2.ParticipantCount > 0, "第二个 CA 必须带首批有效联络形成，不得空转");
        Assert.Equal(fixedBase, organizer.SocialCoverageBaseCohortCount);

        // 跨两个 CA 的累计联络总数逼近固定基数换算的上限，且全程不得突破
        for (int i = 0; i < 15 && organizer.CumulativeContactedCohortIds.Count < limit; i++)
        {
            SeedIntentsForAll(state);
            AdvanceCaTick(state);
            Assert.True(organizer.CumulativeContactedCohortIds.Count <= limit,
                "跨 CA 的累计联络总数不得突破固定覆盖基数换算的上限");
        }
        Assert.Equal(limit, organizer.CumulativeContactedCohortIds.Count);
        Assert.True(FreshWillingCount(state, ca2) > 0, "场景前提：触顶后 CA-2 仍有未联络的意愿子组");
    }

    [Fact]
    public void Invalid_Only_Initial_Contact_Sources_Do_Not_Form_Idle_CA()
    {
        var (state, organizer, _) = MakeScene(rate: RuralRate, perTick: 3);
        // 第一段：正常形成 CA-1 并完成首批联络（预算>0 的常规形成路径）
        SeedIntentsForAll(state);
        CaPhase.Run(state);
        var ca1 = Assert.Single(state.Cas, c => c.Objective == CaObjectiveType.FoodRelief);
        int contacted = organizer.CumulativeContactedCohortIds.Count;
        Assert.True(contacted > 0);

        // CA-1 收尾，组织者释放；覆盖余量仍 > 0（区别于额度耗尽场景，预算非零是本测试前提）
        ca1.Status = CaStatus.Dissolved;
        organizer.LeadingCaId = null;
        int remaining = CoverageLimit(organizer) - contacted;
        Assert.True(remaining > 0, $"场景前提：覆盖余量应仍有剩余（实际 {remaining}）");
        int baseBeforeBlockedAttempt = organizer.SocialCoverageBaseCohortCount!.Value;

        // 第二段：意愿池只含「成员已整块进入 CA-1 的来源子组」（已登记但人口为 0）与不存在的 id
        // 预算非零、但不存在任何有效首批联络对象 → 不得创建空转 CA
        var intents = new TickIntents();
        foreach (var originId in ca1.ParticipantsByOriginCohort.Keys)
            intents.AddCohortChoosers(intents.PetitionChoosers, CaObjectiveType.FoodRelief, originId, 12);
        intents.AddCohortChoosers(intents.PetitionChoosers, CaObjectiveType.FoodRelief, "C-999", 12);
        state.Intents = intents;
        AdvanceCaTick(state);

        Assert.Single(state.Cas); // 未形成第二个 CA
        Assert.Equal(CaStatus.Dissolved, ca1.Status);
        Assert.Null(organizer.LeadingCaId);
        Assert.Equal(contacted, organizer.CumulativeContactedCohortIds.Count); // 无效对象不记账
        // 被阻断的形成尝试不得改写已固定的覆盖基数（当前可联络集合已缩小，重算必然得到错误值）
        Assert.Equal(baseBeforeBlockedAttempt, organizer.SocialCoverageBaseCohortCount);
    }

    [Fact]
    public void Zero_Initial_Contact_Capacity_Does_Not_Form_CA()
    {
        var (state, organizer, _) = MakeScene(rate: RuralRate, connections: 0, perTick: 3);
        SeedIntentsForAll(state);

        CaPhase.Run(state);

        Assert.Empty(state.Cas);
        Assert.Null(organizer.LeadingCaId);
        Assert.Empty(organizer.CumulativeContactedCohortIds);
        Assert.Null(organizer.SocialCoverageBaseCohortCount); // 从未发生有效联络，不得固定覆盖基数
    }
}
