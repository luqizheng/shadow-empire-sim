using MonsterV2.SocialSim.Model;
using MonsterV2.SocialSim.Phases;
using MonsterV2.SocialSim.Tests;

namespace MonsterV2.SocialSim.Tests;

/// <summary>
/// §12-3 高压力不必然形成 CA；§12-4 没有共同目标 / 没有协调机制时不得形成 CA；
/// §12-5 CA 参与人口不重复计入总量。
/// </summary>
public class CaFormationTests
{
    [Fact]
    public void T3_High_Pressure_Alone_Does_Not_Form_CA()
    {
        // 口粮充足（缺口为 0 → 救济目标不可行）、但洪水冲击极重 → 全村压力爆表。
        // 压力高而无人有可行的共同行动目标时，绝不生成 CA。
        var cfg = TestEnv.LoadShippedConfig();
        cfg.Village.InitialFoodReserve = 50000;      // 30 天吃不完 → 缺口恒 0
        cfg.Flood.PressureShockBase = 90;            // 压力直接拉满
        cfg.Levy.DueDay = 999;                       // 本窗口内无带征 → 无税怨目标
        var runner = TestEnv.MakeRunner(cfg);

        TestEnv.RunWithConservation(runner, 11); // 越过信息揭示与求助窗口，不跨带征日

        Assert.Empty(runner.State.Cas); // 高压力没有产生任何 CA
        var poor = TestEnv.NormalGroup(runner.State, SocialStratum.PoorFarmer);
        Assert.True(poor.Load > 1.0, $"前提：压力确实偏高（贫农负载 {poor.Load:F2}）");
    }

    [Fact]
    public void T4_No_Coordination_Mechanism_No_CA_Even_With_Enough_People()
    {
        // 全村只有贫农（可协调 = false）：即使几十人围绕同一目标选择请愿，
        // 没有具备协调能力的发起者，也不得形成 CA。
        var cfg = TestEnv.LoadShippedConfig();
        cfg.Village.InitialPopulation["RichFarmer"] = 0;
        cfg.Village.InitialPopulation["CommonFarmer"] = 0;
        cfg.Village.InitialPopulation["PoorFarmer"] = 400;
        cfg.Strata.Remove("RichFarmer");
        cfg.Strata.Remove("CommonFarmer");
        cfg.Levy.PerCapita.Clear();
        var runner = TestEnv.MakeRunner(cfg);

        TestEnv.RunWithConservation(runner, 9);

        Assert.Empty(runner.State.Cas);
    }

    [Fact]
    public void T4b_Pool_Split_Across_Objectives_Forms_Nothing()
    {
        // 共同目标不足：意向分散在两个目标上，每个目标都低于法定人数 → 都不形成。
        var cfg = TestEnv.LoadShippedConfig();
        cfg.Levy.DueDay = 3; // 带征提前，制造 TaxReduction 动因
        cfg.Flood.LordGranaryInfoRevealDay = 2;
        var runner = TestEnv.MakeRunner(cfg);
        var state = runner.State;
        TestEnv.Run(runner, 2);

        // 直接构造意向（在真实管线产物之上改写，聚焦形成判据本身）
        var intents = new TickIntents();
        intents.AddParticipant(intents.PetitionChoosers, CaObjectiveType.FoodRelief, SocialStratum.CommonFarmer, 15);
        intents.AddParticipant(intents.PetitionChoosers, CaObjectiveType.TaxReduction, SocialStratum.CommonFarmer, 15);
        state.Frustration[SocialStratum.CommonFarmer] = 2.0; // 有动员动因
        state.Intents = intents;

        CaPhase.TryFormCa(state, CaObjectiveType.FoodRelief);
        CaPhase.TryFormCa(state, CaObjectiveType.TaxReduction);

        Assert.Empty(state.Cas); // 两个目标都 < minParticipants(30)，没有共同目标成事
    }

    [Fact]
    public void T5_CA_Participants_Are_Not_Double_Counted()
    {
        var runner = TestEnv.MakeRunner(TestEnv.LoadShippedConfig());
        TestEnv.RunWithConservation(runner, 12); // 覆盖 CA 形成（第 5 天）与请愿/加入高峰

        var state = runner.State;
        Assert.NotEmpty(state.Cas); // 前提：确有 CA 形成

        int normal = state.NormalGroups.Sum(g => g.PopulationCount);
        int inCa = state.Groups.Where(g => g.IsCaParticipant).Sum(g => g.PopulationCount);
        int total = normal + inCa;

        // 普通组与 CA 参与组是分离计数：普通组不含 CA 成员
        Assert.Equal(state.Ledger.InitialTotal - state.Ledger.DepartedTotal, total);
        foreach (var ca in state.Cas.Where(c => c.Status is CaStatus.Forming or CaStatus.Active or CaStatus.Paused))
        {
            Assert.Equal(ca.ParticipantsByStratum.Values.Sum(), ca.ParticipantCount);
            Assert.Equal(
                state.Groups.Where(g => g.CaId == ca.CaId).Sum(g => g.PopulationCount),
                ca.ParticipantCount);
        }
    }
}
