using MonsterV2.SocialSim.Model;
using MonsterV2.SocialSim.Tests;

namespace MonsterV2.SocialSim.Tests;

/// <summary>§12-1 洪水后三个阶层产生不同压力变化；压力范围约束。</summary>
public class PressureTests
{
    [Fact]
    public void T1_Flood_Produces_Different_Pressure_Changes_By_Stratum()
    {
        var runner = TestEnv.MakeRunner(TestEnv.LoadShippedConfig());
        TestEnv.Run(runner, 1); // 第 1 天：洪水（当日储备尚足，同时发生常规压力回落）

        var state = runner.State;
        double rich = TestEnv.NormalGroup(state, SocialStratum.RichFarmer).CurrentPressure;
        double common = TestEnv.NormalGroup(state, SocialStratum.CommonFarmer).CurrentPressure;
        double poor = TestEnv.NormalGroup(state, SocialStratum.PoorFarmer).CurrentPressure;

        // 冲击 = severity × pressureShockBase × sensitivity（0.55 / 1.0 / 1.55）
        Assert.True(rich < common, $"富农压力 {rich} 应低于普通农民 {common}");
        Assert.True(common < poor, $"普通农民压力 {common} 应低于贫农 {poor}");

        // 第 1 天各阶层同时吃到同一份常规回落（−decay），阶间差仍严格等于冲击差
        double shock = state.Config.Flood.Severity * state.Config.Flood.PressureShockBase;
        double decay = state.Config.Pressure.DecayPerTickWhenFed;
        Assert.Equal(shock * 0.55 - decay, rich, 6);
        Assert.Equal(shock * 1.00 - decay, common, 6);
        Assert.Equal(shock * 1.55 - decay, poor, 6);

        // 阶间差与事件敏感度成正比
        Assert.Equal(shock * (1.00 - 0.55), common - rich, 6);
        Assert.Equal(shock * (1.55 - 1.00), poor - common, 6);
    }

    [Fact]
    public void Pressure_Stays_Within_Model_Bounds_Over_Long_Run()
    {
        var runner = TestEnv.MakeRunner(TestEnv.LoadShippedConfig());
        TestEnv.RunWithConservation(runner, 20);

        double max = runner.State.Config.Pressure.MaxPressure;
        Assert.All(runner.State.Groups,
            g => Assert.InRange(g.CurrentPressure, 0, max));
    }

    [Fact]
    public void Strata_Property_Set_Is_Not_Collapsed_Into_One_Score()
    {
        // 设计原则 5：承压能力 / 当前压力 / 事件敏感度是不同概念，不得合并
        var runner = TestEnv.MakeRunner(TestEnv.LoadShippedConfig());
        var state = runner.State;
        var capacities = state.NormalGroups.Select(g => g.PressureCapacity).Distinct().ToList();
        var sensitivities = state.NormalGroups.Select(g => g.EventSensitivity).Distinct().ToList();
        Assert.Equal(3, capacities.Count);   // 三个阶层三种容量
        Assert.Equal(3, sensitivities.Count); // 三种敏感度
        Assert.All(state.NormalGroups, g => Assert.Equal(0, g.CurrentPressure)); // 初始压力独立于容量
    }
}
