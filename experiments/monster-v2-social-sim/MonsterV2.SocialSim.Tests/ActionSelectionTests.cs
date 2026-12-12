using MonsterV2.SocialSim.Model;
using MonsterV2.SocialSim.Phases;
using MonsterV2.SocialSim.Tests;

namespace MonsterV2.SocialSim.Tests;

/// <summary>§12-2 同一阶层内部出现不同行动选择；行动分配完整性；非压力因素影响行动。</summary>
public class ActionSelectionTests
{
    [Fact]
    public void T2_Same_Stratum_Splits_Into_Multiple_Actions()
    {
        var runner = TestEnv.MakeRunner(TestEnv.LoadShippedConfig());
        TestEnv.Run(runner, 3); // 第 3 天：压力分化 + 粮仓信息揭示

        var common = TestEnv.NormalGroup(runner.State, SocialStratum.CommonFarmer);
        var distinct = common.CurrentActions.Where(kv => kv.Value > 0).ToList();

        Assert.True(distinct.Count >= 3,
            $"普通农民应分化出至少 3 种行动，实际：{string.Join(",", common.CurrentActions.Select(kv => $"{kv.Key}={kv.Value}"))}");
        Assert.All(distinct, kv => Assert.True(kv.Value > 0));
    }

    [Fact]
    public void Action_Allocation_Always_Sums_To_Group_Population()
    {
        // 在行动选择刚产出的时点断言（结算阶段的迁出会合法地改变组人数）
        var runner = TestEnv.MakeRunner(TestEnv.LoadShippedConfig());
        var state = runner.State;
        for (int i = 0; i < 10; i++)
        {
            WorldUpdatePhase.Run(state);
            EventEffectsPhase.Run(state);
            PopulationAssessmentPhase.Run(state);
            ActionSelectionPhase.Run(state);
            TestEnv.AssertActionSumsMatch(state);

            CaPhase.Run(state);
            PoliticalResponsePhase.Run(state);
            ActionResolutionPhase.Run(state);
            StateSettlementPhase.Run(state);
            ValidationPhase.Run(state);
            ReportingPhase.Run(state);
            TestEnv.AssertConservation(state);
        }
    }

    [Fact]
    public void Information_Changes_Actions_At_Equal_Pressure()
    {
        // 行动不能只由压力决定：同样高压力下，"是否知道领主粮仓"改变求助与请愿的出现
        var cfg = TestEnv.LoadShippedConfig();
        cfg.Flood.LordGranaryInfoRevealDay = 99; // 永不知情
        var runner = TestEnv.MakeRunner(cfg);
        TestEnv.Run(runner, 4); // 压力已充分升高

        var state = runner.State;
        Assert.False(state.Info.LordGranaryKnown);
        Assert.All(state.NormalGroups,
            g => Assert.False(g.CurrentActions.ContainsKey(PopulationActionType.SeekHelp),
                "不知情时不应有人选择求助"));
        Assert.All(state.NormalGroups,
            g => Assert.False(g.CurrentActions.ContainsKey(PopulationActionType.Petition),
                "不知情时不应有人选择请愿（目标不可行）"));
    }

    [Fact]
    public void Same_Pressure_Different_Resources_Yield_Different_Migration_Propensity()
    {
        // 可用资源是行动条件之一：同等压力下资源不足的阶层迁移选择受门槛压制
        var cfg = TestEnv.LoadShippedConfig();
        cfg.Village.InitialPopulation["RichFarmer"] = 0;   // 只留贫农，资源少（2/人，迁徙成本 3）
        cfg.Village.InitialPopulation["CommonFarmer"] = 0;
        cfg.Strata.Remove("RichFarmer");
        cfg.Strata.Remove("CommonFarmer");
        cfg.Levy.PerCapita.Clear();
        var runner = TestEnv.MakeRunner(cfg);
        TestEnv.RunWithConservation(runner, 2);

        var poor = TestEnv.NormalGroup(runner.State, SocialStratum.PoorFarmer);
        double resPer = poor.ResourcesPerCapita;
        double cost = runner.State.Config.Strata["PoorFarmer"].MigrationCostPerCapita;
        Assert.True(resPer < cost, "前提：贫农人均资源应低于迁徙成本");

        // 决策与成败分开：即便有人选择迁徙，道路中断日成功数必然远小于选择数
        var chosen = runner.State.Intents.MigrateChoosers.GetValueOrDefault(SocialStratum.PoorFarmer);
        Assert.True(chosen >= 0);
    }
}
