using MonsterV2.SocialSim.Engine;
using MonsterV2.SocialSim.Model;
using MonsterV2.SocialSim.Tests;

namespace MonsterV2.SocialSim.Tests;

/// <summary>
/// §十 15-18：可复现性、种子路径差异、统一结算恰好一次、V0.1 关键验收回归。
/// </summary>
public class RegressionTests
{
    [Fact]
    public void T15_Same_Seed_Produces_Identical_Full_Run()
    {
        var cfg = TestEnv.LoadShippedConfig();
        var a = TestEnv.MakeRunner(cfg, seed: 42);
        TestEnv.Run(a, 30);
        var b = TestEnv.MakeRunner(cfg, seed: 42);
        TestEnv.Run(b, 30);

        Assert.Equal(TestEnv.ReportsAsJson(a), TestEnv.ReportsAsJson(b));
        Assert.Equal(a.State.Cohorts.Count, b.State.Cohorts.Count);
        Assert.Equal(a.State.World.FoodReserve, b.State.World.FoodReserve, 9);
        Assert.Equal(a.State.Ledger.DepartedTotal, b.State.Ledger.DepartedTotal);
        // 子组级 id 与结构事件序列也一致
        Assert.Equal(a.State.Cohorts.Select(c => c.CohortId), b.State.Cohorts.Select(c => c.CohortId));
        Assert.Equal(a.State.StructureEvents.Count, b.State.StructureEvents.Count);
    }

    [Fact]
    public void T16_Different_Seeds_Produce_Different_But_Valid_Paths()
    {
        var cfg = TestEnv.LoadShippedConfig();
        var results = new List<SimRunner>();
        foreach (var seed in new[] { 42, 7, 99 })
        {
            var r = TestEnv.MakeRunner(cfg, seed);
            TestEnv.RunWithConservation(r, 20); // 每条路径都守恒
            results.Add(r);
        }

        string j1 = TestEnv.ReportsAsJson(results[0]);
        string j2 = TestEnv.ReportsAsJson(results[1]);
        string j3 = TestEnv.ReportsAsJson(results[2]);
        Assert.NotEqual(j1, j2);
        Assert.NotEqual(j2, j3);
        Assert.NotEqual(j1, j3);

        // 路径差异是"合理"的：不是天壤之别（终态村庄仍是同一量级的人口）
        foreach (var r in results)
        {
            int pop = r.State.Cohorts.Sum(c => c.PopulationCount);
            Assert.InRange(pop, 200, 900);
        }
    }

    [Fact]
    public void T17_Unified_Settlement_Applies_Each_Effect_Exactly_Once()
    {
        var runner = TestEnv.MakeRunner(TestEnv.LoadShippedConfig(), seed: 42);
        var state = runner.State;

        foreach (var tick in new[] { 1, 2, 6, 10, 20, 30 })
        {
            while (state.World.Tick < tick) runner.RunTick();
            // 世界粮储 == 按登记顺序折叠（含 0 下限钳制）全部已记录粮食效果（恰好一次）
            double folded = state.Effects.History
                .Where(e => e.Kind == EffectKind.WorldFoodDelta)
                .Aggregate(state.Config.Village.InitialFoodReserve, (acc, e) => Math.Max(0, acc + e.Amount));
            Assert.Equal(folded, state.World.FoodReserve, 4);
            Assert.Equal(0, state.Effects.PendingCount);
        }
    }

    [Fact]
    public void T18_V01_Acceptance_Decision_Is_Not_Delivery()
    {
        // V0.1 关键验收回归：领主同意但道路中断 → 无任何救济效果；恢复后才开始起运
        var cfg = TestEnv.LoadShippedConfig();
        cfg.Flood.RoadBlockedDays = 12;
        cfg.Info.GranaryRevealDay = 2;
        cfg.Info.PropagationBasePerTick = 0.7;
        cfg.Ca.MinParticipants = 10;
        var runner = TestEnv.MakeRunner(cfg);
        var state = runner.State;

        for (int i = 0; i < 12 && !state.PoliticalResponses.Any(r => r.Promised > 0); i++)
            runner.RunTick();

        var response = Assert.Single(state.PoliticalResponses, r => r.Promised > 0);
        Assert.True(response.Tick <= 12, "决定应发生在道路恢复前");
        Assert.False(state.World.RoadPassable);
        double granaryAtDecision = state.Lord.GranaryFood;
        double reserveAtDecision = state.World.FoodReserve;

        // 承诺悬置期间：粮仓不减、储备无救济性增加、压力无救济性缓解
        while (!state.World.RoadPassable)
        {
            runner.RunTick();
            TestEnv.AssertFullConservation(state);
            Assert.True(state.Lord.GranaryFood <= granaryAtDecision + 1e-9,
                "承诺未执行期间粮仓不得减少");
            Assert.True(state.World.FoodReserve <= reserveAtDecision + state.World.LastFoodProduction + 1e-9,
                "储备变化只能来自生产，不得出现救济性跳增");
            granaryAtDecision = state.Lord.GranaryFood;
            reserveAtDecision = state.World.FoodReserve;
        }

        // 道路恢复：起运开始
        double before = state.Lord.GranaryFood;
        runner.RunTick();
        Assert.True(state.Lord.GranaryFood < before, "道路恢复后应实际起运");
    }

    [Fact]
    public void T18b_V01_Acceptance_Dual_Food_Signals_Are_Independent()
    {
        // §九.6 回归：当日短缺与储备安全垫是两个独立信号，都出现在报告/世界状态中
        var runner = TestEnv.MakeRunner(TestEnv.LoadShippedConfig(), seed: 42);
        TestEnv.Run(runner, 6);

        var w = runner.State.World;
        // 危机期：短缺高、安全垫 0 —— 两个信号同时存在且语义不同
        Assert.True(w.DailyShortfall >= 0 && w.DailyShortfall <= 1);
        Assert.True(w.ReserveCushion >= 0);
        // 最终报告里两者都被记录
        var report = runner.Reports.Last();
        Assert.Equal(w.DailyShortfall, report.DeficitRatio, 6);
        Assert.Equal(w.ReserveCushion, report.ReserveDays, 4);
    }

    [Fact]
    public void T18c_V01_Acceptance_Conservation_Every_Tick_30_Days()
    {
        var runner = TestEnv.MakeRunner(TestEnv.LoadShippedConfig(), seed: 42);
        TestEnv.RunWithConservation(runner, 30);
        Assert.Equal(1000, runner.State.Cohorts.Sum(c => c.PopulationCount) + runner.State.Ledger.DepartedTotal);
    }
}
