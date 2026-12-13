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
        // 确定性机制测试：直接构造跨两个来源子组的共同意向，
        // 隔离“意向是否自然出现”与“无组织者能否形成 CA”两个问题。
        var cfg = TestEnv.PoorOnlyVillage(TestEnv.LoadShippedConfig());
        cfg.Organizer.EmergenceEnabled = false;
        var runner = TestEnv.MakeRunner(cfg);
        var state = runner.State;

        // 确保场景没有任何初始组织者；本测试只验证无组织者时的形成门槛。
        state.Organizers.Clear();

        int required = state.Config.Ca.MinParticipants;
        int firstCount = (required + 1) / 2;
        int secondCount = required - firstCount;
        var origins = state.Cohorts
            .Where(c => !c.IsCaParticipant && c.Stratum == SocialStratum.PoorFarmer
                        && c.PopulationCount >= Math.Max(firstCount, secondCount))
            .Take(2)
            .ToList();
        Assert.Equal(2, origins.Count);

        // 两个独立子组都掌握粮仓信息，并有真实挫败动因；共同意向人数达到法定人数。
        origins[0].GranaryKnown = true;
        origins[0].Frustration = 1.5;
        origins[1].GranaryKnown = true;
        origins[1].Frustration = 1.5;

        var intents = new TickIntents();
        intents.AddCohortChoosers(intents.PetitionChoosers,
            CaObjectiveType.FoodRelief, origins[0].CohortId, firstCount);
        intents.AddCohortChoosers(intents.CollectiveChoosers,
            CaObjectiveType.FoodRelief, origins[1].CohortId, secondCount);
        state.Intents = intents;

        int rawPool = intents.ObjectivePool(intents.PetitionChoosers, CaObjectiveType.FoodRelief)
                      + intents.ObjectivePool(intents.CollectiveChoosers, CaObjectiveType.FoodRelief);
        Assert.Equal(required, rawPool);
        Assert.All(origins, c => Assert.True(CaPhase.ObjectiveGateInformed(c, CaObjectiveType.FoodRelief)));
        Assert.All(origins, c => Assert.True(
            ActionSelectionPhase.HasMobilizationGrievance(state, c, CaObjectiveType.FoodRelief)));

        // 直接执行 CA 形成判定，不依赖随机行动选择、信息传播或等待若干 Tick。
        CaPhase.TryFormCa(state, CaObjectiveType.FoodRelief);

        Assert.Empty(state.Organizers);
        Assert.Empty(state.Cas);
        Assert.Contains(state.TickNotes, note => note.Contains("暂无可用组织者发起协调"));

        TestEnv.AssertFullConservation(state);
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
