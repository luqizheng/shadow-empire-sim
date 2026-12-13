using MonsterV2.SocialSim.Model;
using MonsterV2.SocialSim.Phases;
using MonsterV2.SocialSim.Tests;

namespace MonsterV2.SocialSim.Tests;

/// <summary>
/// §十 11-14：CA 形成与生命周期 —— 跨阶层参与、多目标不合并、退出回归、不重复计数。
/// </summary>
public class CaFormationTests
{
    [Fact]
    public void T11_Different_Strata_Can_Join_One_CA()
    {
        var runner = TestEnv.MakeRunner(TestEnv.LoadShippedConfig());
        TestEnv.RunWithConservation(runner, 30);

        var state = runner.State;
        Assert.NotEmpty(state.Cas);
        // 至少一个 CA 的参与者覆盖 ≥2 个阶层（主剧本：救济 CA 与减税 CA 均跨阶层或含贫农/普通农民）
        Assert.Contains(state.Cas, ca =>
        {
            var strata = ca.ParticipantsByOriginCohort.Keys
                .Select(id => state.FindCohort(id) ?? state.FindCohort(state.ResolveLineage(id)))
                .Where(c => c is not null)
                .Select(c => c!.Stratum)
                .Distinct().ToList();
            return strata.Count >= 2;
        });
        // 参与者的来源子组身份被保留（来源账存在）
        Assert.All(state.Cas, ca => Assert.All(ca.ParticipantsByOriginCohort.Keys, id => Assert.NotEmpty(id)));
    }

    [Fact]
    public void T12_Different_Objectives_Never_Merge_Into_One_CA()
    {
        // 两个目标各由不同来源子组表达；验证目标不会因同一模拟 Tick 而混成一个 CA。
        var state = TestEnv.MakeRunner(TestEnv.LoadShippedConfig()).State;
        var origins = state.Cohorts
            .Where(c => !c.IsCaParticipant && c.PopulationCount >= 40)
            .Take(2)
            .ToList();
        Assert.Equal(2, origins.Count);

        var intents = new TickIntents();
        intents.AddCohortChoosers(intents.PetitionChoosers, CaObjectiveType.FoodRelief, origins[0].CohortId, 40);
        intents.AddCohortChoosers(intents.PetitionChoosers, CaObjectiveType.TaxReduction, origins[1].CohortId, 40);
        state.Intents = intents;
        state.LevyGrievance = 1.0;
        origins[0].Frustration = 2.0;
        origins[1].Frustration = 2.0;
        origins[0].GranaryKnown = true;

        // 隔离场景自带的初始组织者，确保本测试只验证下面两名指定候选。
        state.Organizers.Clear();
        var foodOrganizer = NewOrganizer("O-T1", origins[0].CohortId, origins[0].Stratum, granaryKnown: true);
        var taxOrganizer = NewOrganizer("O-T2", origins[1].CohortId, origins[1].Stratum, granaryKnown: false);
        state.Organizers.Add(foodOrganizer);
        state.Organizers.Add(taxOrganizer);

        CaPhase.TryFormCa(state, CaObjectiveType.FoodRelief);
        CaPhase.TryFormCa(state, CaObjectiveType.TaxReduction);

        var foodCa = Assert.Single(state.Cas, ca => ca.Objective == CaObjectiveType.FoodRelief);
        var taxCa = Assert.Single(state.Cas, ca => ca.Objective == CaObjectiveType.TaxReduction);
        Assert.NotEqual(foodCa.CaId, taxCa.CaId);
        Assert.Equal(foodOrganizer.OrganizerId, foodCa.OrganizerId);
        Assert.Equal(taxOrganizer.OrganizerId, taxCa.OrganizerId);
        Assert.Equal(40, foodCa.ParticipantCount);
        Assert.Equal(40, taxCa.ParticipantCount);
        Assert.Contains(origins[0].CohortId, foodCa.ParticipantsByOriginCohort.Keys);
        Assert.Contains(origins[1].CohortId, taxCa.ParticipantsByOriginCohort.Keys);
        Assert.DoesNotContain(origins[1].CohortId, foodCa.ParticipantsByOriginCohort.Keys);
        Assert.DoesNotContain(origins[0].CohortId, taxCa.ParticipantsByOriginCohort.Keys);
    }

    [Fact]
    public void T13_CA_Exit_Restores_Members_To_Origin_Cohort_Line()
    {
        var runner = TestEnv.MakeRunner(TestEnv.LoadShippedConfig(), seed: 42);
        var state = runner.State;
        TestEnv.RunWithConservation(runner, 30); // 默认剧本双 CA 收尾

        Assert.NotEmpty(state.Cas);
        // V0.3 起组织者联络受累计覆盖上限约束：税类 CA 的参与率不再必然达到领主让步线
        // （参与率 10%），被驳回后随成员流失解散，收尾晚于 V0.2（默认剧本约第 33~55 天）。
        // 本测试核心目的是验证 CA 收尾后成员按来源谱系回归与账目闭合，故推进至全部 CA 收尾。
        int guard = 0;
        while (state.Cas.Any(c => c.Status is CaStatus.Forming or CaStatus.Active or CaStatus.Paused) && guard < 120)
        {
            runner.RunTick();
            TestEnv.AssertFullConservation(state);
            guard++;
        }
        Assert.All(state.Cas, ca =>
            Assert.True(ca.Status is CaStatus.Completed or CaStatus.Dissolved,
                $"延长窗口内 CA 应收尾，实际 {ca.CaId} {ca.Status}"));

        // 所有参与者回到来源子组谱系（CA 参与子组清空）
        Assert.All(state.Cohorts.Where(c => c.IsCaParticipant), c => Assert.Equal(0, c.PopulationCount));
        // 阶层账闭合（退出回到的是原阶层，身份正确）
        foreach (var (key, initial) in state.Config.Village.InitialPopulation)
        {
            var s = SimState.ParseStratum(key);
            int now = state.Cohorts.Where(c => c.Stratum == s).Sum(c => c.PopulationCount);
            int left = state.Ledger.Migrations.Where(m => m.Stratum == key).Sum(m => m.Count);
            Assert.Equal(initial, now + left);
        }
    }

    [Fact]
    public void T14_CA_Participation_Is_Never_Double_Counted()
    {
        var runner = TestEnv.MakeRunner(TestEnv.LoadShippedConfig(), seed: 42);
        TestEnv.RunWithConservation(runner, 20); // 覆盖 CA 高峰参与期

        var state = runner.State;
        Assert.NotEmpty(state.Cas);
        foreach (var ca in state.Cas.Where(c => c.Status is CaStatus.Forming or CaStatus.Active or CaStatus.Paused))
        {
            var memberCohorts = state.Cohorts.Where(c => c.CaId == ca.CaId).ToList();
            Assert.Equal(ca.ParticipantCount, memberCohorts.Sum(c => c.PopulationCount));
            Assert.Equal(ca.ParticipantCount, ca.ParticipantsByOriginCohort.Values.Sum());
            // CA 参与者不属于任何普通子组（分离计数）
            Assert.All(memberCohorts, c => Assert.True(c.IsCaParticipant));
        }
    }

    [Fact]
    public void High_Pressure_Alone_Still_Forms_No_CA()
    {
        // V0.1 关键验收回归（§十 18）：缺口为 0 + 压力爆表 → 无诉求窗口 → 无 CA
        var cfg = TestEnv.LoadShippedConfig();
        cfg.Village.InitialFoodReserve = 50000;
        cfg.Flood.PressureShockBase = 90;
        cfg.Levy.DueDay = 999;
        var runner = TestEnv.MakeRunner(cfg);
        TestEnv.RunWithConservation(runner, 11);

        Assert.Empty(runner.State.Cas);
        var poor = runner.State.Cohorts.Where(c => c.Stratum == SocialStratum.PoorFarmer).OrderByDescending(c => c.PopulationCount).First();
        Assert.True(poor.Load > 1.0, $"前提：压力确实偏高（负载 {poor.Load:F2}）");
    }

    private static Organizer NewOrganizer(string id, string cohortId, SocialStratum stratum, bool granaryKnown) => new()
    {
        OrganizerId = id,
        GroupType = SocialGroupType.RuralHousehold,
        SocialCoverageRate = 0.15,
        RegionId = 1,
        Stratum = stratum,
        SourceCohortId = cohortId,
        OriginTag = "Plain",
        CoordinationCapability = 0.8,
        SocialConnections = 5,
        Motivation = 0.9,
        GranaryKnown = granaryKnown,
        CreatedTick = 0,
    };
}
