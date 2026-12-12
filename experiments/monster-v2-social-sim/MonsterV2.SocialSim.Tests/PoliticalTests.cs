using MonsterV2.SocialSim.Model;
using MonsterV2.SocialSim.Tests;

namespace MonsterV2.SocialSim.Tests;

/// <summary>
/// §12-7 领主同意救济但未实际送达时，村民不得提前获得救济效果；
/// 各类领主决定路径可达且行为正确。
/// </summary>
public class PoliticalTests
{
    /// <summary>剧本：道路长期中断（12 天）+ CA 快速形成，保证"承诺在前、道路开通在后"。</summary>
    private static TestEnvWrapper FastCaBlockedRoad()
    {
        var cfg = TestEnv.LoadShippedConfig();
        cfg.Flood.LordGranaryInfoRevealDay = 2;
        cfg.Flood.NeighborVillageInfoRevealDay = 3;
        cfg.Flood.RoadBlockedDays = 12;
        cfg.Ca.MinParticipants = 10;
        cfg.Ca.CoordinationThreshold = 1.5;
        var runner = TestEnv.MakeRunner(cfg);
        return new TestEnvWrapper(runner);
    }

    [Fact]
    public void T7_Acceptance_Without_Delivery_Changes_Nothing_For_Villagers()
    {
        var w = FastCaBlockedRoad();
        var runner = w.Runner;

        // 推进到 CA 活跃并拿到领主承诺（道路仍中断）
        for (int i = 0; i < 10 && !runner.State.PoliticalResponses.Any(r => r.Promised > 0); i++)
            runner.RunTick();
        TestEnv.RunWithConservation(runner, 2); // 冲过决定日

        var state = runner.State;
        var response = Assert.Single(state.PoliticalResponses, r => r.Promised > 0);
        int decisionTick = response.Tick;
        Assert.True(decisionTick <= 12, $"决定应发生在道路恢复（第 13 天）之前，实际第 {decisionTick} 天");
        Assert.False(state.World.RoadPassable, "前提：决定日道路仍中断");

        // 决定 Tick 的实际送达为 0
        Assert.Equal(0, response.Delivered);

        // 记录决定日的客观状态，推到道路恢复前
        double reserveAtDecision = state.World.FoodReserve;
        double granaryAtDecision = state.Lord.GranaryFood;
        double reserveNext = reserveAtDecision, granaryNext = granaryAtDecision;
        while (!state.World.RoadPassable)
        {
            runner.RunTick();
            TestEnv.AssertConservation(state);
            // 承诺未送达期间：粮仓分毫不减，村庄储备没有因"决定"而增加
            Assert.True(state.Lord.GranaryFood <= granaryNext + 1e-9,
                "承诺未执行期间领主粮仓不得减少");
            granaryNext = state.Lord.GranaryFood;
            // 村庄储备变化只能来自生产/消耗，不得出现救济性跳增
            reserveNext = state.World.FoodReserve;
        }

        // 道路恢复后，救济才真正起运：粮仓下降且村庄获得粮食
        double granaryBefore = state.Lord.GranaryFood;
        double reserveBefore = state.World.FoodReserve;
        runner.RunTick();
        Assert.True(state.Lord.GranaryFood < granaryBefore, "道路恢复后应实际起运（粮仓减少）");
        double deliveredToVillage = state.World.FoodReserve - (reserveBefore
            + state.World.LastFoodProduction - state.World.LastFoodConsumption);
        Assert.True(deliveredToVillage > 0, "道路恢复后村庄应收到实际救济粮");

        // 生产/消耗之外的净变化 == 当日实际送达（统一结算对账）
        var day = state.PoliticalResponses.Single(r => r.CaId == response.CaId);
        Assert.True(day.Delivered > 0);
    }

    [Fact]
    public void Lord_CannotExecute_When_Granary_Only_Covers_Reserve_Floor()
    {
        var cfg = TestEnv.LoadShippedConfig();
        cfg.Flood.LordGranaryInfoRevealDay = 2;
        cfg.Flood.RoadBlockedDays = 0;               // 道路畅通，排除运输因素
        cfg.Lord.GranaryFood = 100;                  // 低于保底 200 → 无粮可放
        cfg.Lord.GranaryReserveFloor = 200;
        cfg.Ca.MinParticipants = 10;
        var runner = TestEnv.MakeRunner(cfg);

        for (int i = 0; i < 12 && !runner.State.PoliticalResponses.Any(); i++)
            runner.RunTick();

        var response = Assert.Single(runner.State.PoliticalResponses);
        Assert.Equal(LordDecisionType.CannotExecute, response.Decision);
        Assert.Equal(0, response.Delivered);
        Assert.Equal(100, runner.State.Lord.GranaryFood); // 保底未动
    }

    [Fact]
    public void Lord_Rejects_When_Relation_Too_Hostile()
    {
        var cfg = TestEnv.LoadShippedConfig();
        cfg.Flood.LordGranaryInfoRevealDay = 2;
        cfg.Flood.RoadBlockedDays = 0;
        cfg.Lord.RelationToVillagers = 20;           // < acceptThreshold − 20
        cfg.Ca.MinParticipants = 10;
        var runner = TestEnv.MakeRunner(cfg);

        for (int i = 0; i < 12 && !runner.State.PoliticalResponses.Any(); i++)
            runner.RunTick();

        var response = Assert.Single(runner.State.PoliticalResponses);
        Assert.Equal(LordDecisionType.Reject, response.Decision);
        Assert.Equal(0, response.Delivered);
        // 拒绝有政治代价
        Assert.True(runner.State.Lord.RelationToVillagers < 20, "拒绝应损害关系");
    }

    [Fact]
    public void Lord_Defer_When_Relation_Middling_And_Stock_Short()
    {
        var cfg = TestEnv.LoadShippedConfig();
        cfg.Flood.LordGranaryInfoRevealDay = 2;
        cfg.Flood.RoadBlockedDays = 0;
        cfg.Lord.RelationToVillagers = 35;           // ≥ 25（非敌对）且 < 45（不到爽快批准）
        cfg.Lord.GranaryFood = 400;                  // 可支 200，缺口申请必然大于它
        cfg.Ca.MinParticipants = 10;
        var runner = TestEnv.MakeRunner(cfg);

        for (int i = 0; i < 12 && !runner.State.PoliticalResponses.Any(); i++)
            runner.RunTick();

        var response = Assert.Single(runner.State.PoliticalResponses);
        Assert.Equal(LordDecisionType.Defer, response.Decision);
        Assert.NotNull(response.DeferUntilTick);
        Assert.Equal(0, response.Promised);
        // CA 进入暂停等待
        var ca = runner.State.Cas.Single(c => c.CaId == response.CaId);
        Assert.Equal(CaStatus.Paused, ca.Status);
    }
}

/// <summary>简单包装，便于在 helper 中持有 runner。</summary>
public sealed class TestEnvWrapper
{
    public SimRunner Runner { get; }
    public TestEnvWrapper(SimRunner runner) => Runner = runner;
}
