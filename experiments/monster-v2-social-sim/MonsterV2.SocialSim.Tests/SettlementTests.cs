using System.Text.Json;
using MonsterV2.SocialSim.Engine;
using MonsterV2.SocialSim.Tests;

namespace MonsterV2.SocialSim.Tests;

/// <summary>§12-8 同一 Tick 多个效果统一结算（无遗漏、无重复、顺序无关）。</summary>
public class SettlementTests
{
    [Fact]
    public void T8_World_Food_Reserve_Equals_Sum_Of_All_Recorded_Food_Effects()
    {
        // 任意 Tick 结束后：储备 == 按登记顺序折叠（含下限 0 钳制）全部粮食效果。
        // 这证明效果账本"恰好一次"结算：事件、行动、领主执行全部统一入账、无重复。
        var runner = TestEnv.MakeRunner(TestEnv.LoadShippedConfig(), seed: 42);
        var state = runner.State;
        double initial = state.Config.Village.InitialFoodReserve;

        foreach (var tick in new[] { 1, 2, 5, 6, 13, 21, 30 })
        {
            while (state.World.Tick < tick) runner.RunTick();
            double folded = state.Effects.History
                .Where(e => e.Kind == EffectKind.WorldFoodDelta)
                .Aggregate(initial, (acc, e) => Math.Max(0, acc + e.Amount));
            Assert.Equal(folded, state.World.FoodReserve, 4);
            Assert.Equal(0, state.Effects.PendingCount);
        }
    }

    [Fact]
    public void Effects_Are_Fully_Settled_At_End_Of_Every_Tick()
    {
        var runner = TestEnv.MakeRunner(TestEnv.LoadShippedConfig(), seed: 42);
        for (int i = 0; i < 8; i++)
        {
            runner.RunTick();
            Assert.Equal(0, runner.State.Effects.PendingCount); // 无跨 Tick 悬挂效果
        }
    }

    [Fact]
    public void Flood_Damage_Is_Recorded_Exactly_Once()
    {
        var runner = TestEnv.MakeRunner(TestEnv.LoadShippedConfig(), seed: 42);
        TestEnv.Run(runner, 3);

        var fieldHits = runner.State.Effects.History
            .Where(e => e.Kind == EffectKind.FieldHealthDelta && e.Amount < 0).ToList();
        var reserveHits = runner.State.Effects.History
            .Where(e => e.Kind == EffectKind.WorldFoodDelta && e.Source == EffectSource.Event && e.Amount < -100).ToList();

        Assert.Single(fieldHits);   // 农田损伤只结算一次
        Assert.Single(reserveHits); // 储备损失只结算一次
        Assert.Equal(1, runner.State.FloodOccurred ? 1 : 0);
    }

    [Fact]
    public void Undecided_Actions_Produce_No_Effects()
    {
        // "尚未实际发生的行动效果不得提前计算"：本 Tick 只选了驻留/观望的组，
        // 不得在本 Tick 产生谋生所得或迁徙效果记录（第 1 天洪水当日：普通农民全员驻留）
        var runner = TestEnv.MakeRunner(TestEnv.LoadShippedConfig(), seed: 42);
        TestEnv.Run(runner, 1);

        var state = runner.State;
        var stayObservers = state.Groups
            .Where(g => g.PopulationCount > 0 && g.CurrentActions.Count > 0 && g.CurrentActions.Keys
                .All(a => a is Model.PopulationActionType.Stay or Model.PopulationActionType.Observe))
            .ToList();
        Assert.NotEmpty(stayObservers);

        var targets = stayObservers.Select(g => g.PopulationId).ToHashSet();
        Assert.DoesNotContain(state.Effects.History,
            e => e.Tick == state.Tick && e.Note.Contains("谋生所得") && targets.Contains(e.TargetId));
    }
}
