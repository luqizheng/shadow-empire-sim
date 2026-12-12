using MonsterV2.SocialSim.Model;
using MonsterV2.SocialSim.Phases;
using MonsterV2.SocialSim.Tests;

namespace MonsterV2.SocialSim.Tests;

/// <summary>
/// §十 8-10：组织者与阶层脱钩 —— 贫农可以成为组织者、富农不是唯一来源、
/// 无组织者时单纯共同意向不能形成 CA。
/// </summary>
public class OrganizerTests
{
    [Fact]
    public void T08_Poor_Cohort_Can_Produce_An_Organizer_And_Form_CA()
    {
        // 全贫农村（无初始组织者）：挫败达到阈值后，贫农子组涌现组织者并牵头 CA
        var cfg = TestEnv.PoorOnlyVillage(TestEnv.LoadShippedConfig());
        cfg.Info.PropagationBasePerTick = 0.6; // 信息快些传开
        var runner = TestEnv.MakeRunner(cfg);

        TestEnv.RunWithConservation(runner, 12);

        var state = runner.State;
        var emergent = state.Organizers.Where(o => o.CreatedTick > 0).ToList();
        Assert.NotEmpty(emergent);
        Assert.All(emergent, o => Assert.Equal(SocialStratum.PoorFarmer, o.Stratum)); // 只有贫农

        Assert.NotEmpty(state.Cas); // 贫农组织者牵头形成了 CA
        Assert.Contains(state.Cas, ca =>
            state.Organizers.Any(o => o.OrganizerId == ca.OrganizerId && o.Stratum == SocialStratum.PoorFarmer));
    }

    [Fact]
    public void T09_Rich_Is_Not_The_Only_Organizer_Source()
    {
        // 主剧本（含普通农民初始组织者）：组织者来源必须覆盖非富农阶层；
        // 组织者配置本身不按阶层设资格（配置层无 canCoordinate）
        var runner = TestEnv.MakeRunner(TestEnv.LoadShippedConfig());
        TestEnv.RunWithConservation(runner, 30);

        var state = runner.State;
        Assert.False(state.Config.Strata.Values.Any(s => s.GetType().GetProperty("CanCoordinate") is not null),
            "V0.2 配置不得再有 canCoordinate 资格字段");
        Assert.Contains(state.Organizers, o => o.Stratum != SocialStratum.RichFarmer);
        // 主剧本实际涌现过多个阶层的组织者
        Assert.True(state.Organizers.Select(o => o.Stratum).Distinct().Count() >= 2,
            "组织者应来自至少两个阶层");
    }

    [Fact]
    public void T10_Shared_Intent_Without_Organizer_Forms_No_CA()
    {
        // 关闭组织者涌现 + 无初始组织者：即使几十人围绕同一目标选择请愿，也不得形成 CA
        var cfg = TestEnv.PoorOnlyVillage(TestEnv.LoadShippedConfig());
        cfg.Info.PropagationBasePerTick = 0.6;
        cfg.Organizer.EmergenceEnabled = false;
        var runner = TestEnv.MakeRunner(cfg);

        bool sawFoodIntent = false;
        for (int day = 0; day < 12; day++)
        {
            runner.RunTick();
            var dailyIntents = runner.State.Intents;
            sawFoodIntent |= dailyIntents.ObjectivePool(dailyIntents.PetitionChoosers, CaObjectiveType.FoodRelief)
                             + dailyIntents.ObjectivePool(dailyIntents.CollectiveChoosers, CaObjectiveType.FoodRelief) > 0;
            TestEnv.AssertFullConservation(runner.State);
        }

        var state = runner.State;
        Assert.Empty(state.Organizers);
        Assert.Empty(state.Cas); // 有共同意向、无组织者 → 不成 CA
        // 且确实存在过请愿/集体行动意向（前提成立）
        Assert.True(sawFoodIntent,
            "测试前提必须成立：12 天过程中至少有一天确实出现粮食救济目标的请愿或集体行动意向");
        Assert.Contains(state.Cohorts, c => c.SeekHelpStreak > 0 || c.Frustration > 0);
    }

    [Fact]
    public void Organizer_Capability_Is_Stratum_Independent()
    {
        // 组织者能力抽样区间与阶层无关：同一区间适用于任何阶层（不把能力映射为阶层）
        var cfg = TestEnv.LoadShippedConfig();
        Assert.True(cfg.Organizer.CapabilityMax > cfg.Organizer.CapabilityMin);
        // 配置中不存在任何按阶层区分能力的字段
        var stratumJson = System.Text.Json.JsonSerializer.Serialize(cfg.Strata);
        Assert.DoesNotContain("canCoordinate", stratumJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Capability", stratumJson, StringComparison.OrdinalIgnoreCase);
    }
}
