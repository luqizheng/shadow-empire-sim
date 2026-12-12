using System.Text.Json;
using MonsterV2.SocialSim.Tests;

namespace MonsterV2.SocialSim.Tests;

/// <summary>§12-9 相同随机种子产生完全相同结果；不同种子产生不同路径。</summary>
public class DeterminismTests
{
    [Fact]
    public void T9_Same_Seed_Produces_Byte_Identical_Daily_Reports()
    {
        var cfg = TestEnv.LoadShippedConfig();

        var runnerA = TestEnv.MakeRunner(cfg, seed: 42);
        TestEnv.Run(runnerA, 30);
        var runnerB = TestEnv.MakeRunner(cfg, seed: 42);
        TestEnv.Run(runnerB, 30);

        string jsonA = TestEnv.ReportsAsJson(runnerA);
        string jsonB = TestEnv.ReportsAsJson(runnerB);
        Assert.Equal(jsonA, jsonB);

        // 终态关键量逐项一致
        Assert.Equal(runnerA.State.World.FoodReserve, runnerB.State.World.FoodReserve, 9);
        Assert.Equal(runnerA.State.Lord.GranaryFood, runnerB.State.Lord.GranaryFood, 9);
        Assert.Equal(runnerA.State.Ledger.DepartedTotal, runnerB.State.Ledger.DepartedTotal);
        Assert.Equal(runnerA.State.Cas.Count, runnerB.State.Cas.Count);
        for (int i = 0; i < runnerA.State.Cas.Count; i++)
        {
            Assert.Equal(runnerA.State.Cas[i].Status, runnerB.State.Cas[i].Status);
            Assert.Equal(runnerA.State.Cas[i].ParticipantCount, runnerB.State.Cas[i].ParticipantCount);
            Assert.Equal(runnerA.State.Cas[i].ActionHistory.Count, runnerB.State.Cas[i].ActionHistory.Count);
        }
    }

    [Fact]
    public void Different_Seed_Changes_The_Path()
    {
        var cfg = TestEnv.LoadShippedConfig();

        var runnerA = TestEnv.MakeRunner(cfg, seed: 42);
        TestEnv.Run(runnerA, 12);
        var runnerB = TestEnv.MakeRunner(cfg, seed: 7);
        TestEnv.Run(runnerB, 12);

        // 随机分配路径必然不同（行动人数分布/迁出数至少一项不同）
        string jsonA = TestEnv.ReportsAsJson(runnerA);
        string jsonB = TestEnv.ReportsAsJson(runnerB);
        Assert.NotEqual(jsonA, jsonB);
    }

    [Fact]
    public void Rng_Binomial_Is_Deterministic_And_Bounded()
    {
        var rngA = new Engine.Rng(42);
        var rngB = new Engine.Rng(42);
        for (int i = 0; i < 100; i++)
        {
            int a = rngA.Binomial(300, 0.3);
            int b = rngB.Binomial(300, 0.3);
            Assert.Equal(a, b);
            Assert.InRange(a, 0, 300);
        }

        Assert.Equal(0, new Engine.Rng(1).Binomial(50, 0.0));
        Assert.Equal(50, new Engine.Rng(1).Binomial(50, 1.0));
        Assert.Equal(0, new Engine.Rng(1).Binomial(0, 0.5));
    }
}
