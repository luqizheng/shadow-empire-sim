using MonsterV2.SocialSim.Engine;
using MonsterV2.SocialSim.Model;
using MonsterV2.SocialSim.Tests;

namespace MonsterV2.SocialSim.Tests;

/// <summary>§12-10 每一天都通过人口守恒检查（30 天全程，含 CA 加入/退出/迁出）。</summary>
public class ConservationTests
{
    [Fact]
    public void T10_Conservation_Holds_On_Every_Tick_Of_Full_Run()
    {
        var runner = TestEnv.MakeRunner(TestEnv.LoadShippedConfig(), seed: 42);
        var state = runner.State;

        for (int tick = 1; tick <= 30; tick++)
        {
            runner.RunTick();
            Assert.Equal(tick, state.World.Tick);
            TestEnv.AssertConservation(state); // 守恒 + CA 一致性 + 无负计数

            // 台账与人口组对账：迁出合计 == 各次迁出记录之和
            Assert.Equal(
                state.Ledger.Migrations.Where(m => m.Success).Sum(m => m.Count),
                state.Ledger.DepartedTotal);
        }
    }

    [Fact]
    public void Conservation_Validator_Throws_On_Broken_Invariant()
    {
        var runner = TestEnv.MakeRunner(TestEnv.LoadShippedConfig(), seed: 42);
        var state = runner.State;
        TestEnv.Run(runner, 1);

        // 人为破坏守恒（模拟内部缺陷），校验器必须抓出而不是静默放过
        var poor = TestEnv.NormalGroup(state, SocialStratum.PoorFarmer);
        poor.PopulationCount += 5;
        Assert.Throws<SimValidationException>(() => Validators.CheckPopulationConservation(state));
    }

    [Fact]
    public void Migration_Ledger_Matches_Group_Books()
    {
        var runner = TestEnv.MakeRunner(TestEnv.LoadShippedConfig(), seed: 42);
        TestEnv.RunWithConservation(runner, 30);

        var state = runner.State;
        foreach (var key in state.Config.Village.InitialPopulation.Keys)
        {
            var s = SimState.ParseStratum(key);
            int initial = state.Config.Village.InitialPopulation[key];
            int now = state.Groups.Where(g => g.Stratum == s).Sum(g => g.PopulationCount);
            int departed = state.Ledger.Migrations.Where(m => m.Stratum == key && m.Success).Sum(m => m.Count);
            Assert.Equal(initial, now + departed); // 阶层级对账
        }
    }
}
