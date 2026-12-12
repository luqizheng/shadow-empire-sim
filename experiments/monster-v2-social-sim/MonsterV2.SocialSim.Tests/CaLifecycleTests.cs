using MonsterV2.SocialSim.Model;
using MonsterV2.SocialSim.Tests;

namespace MonsterV2.SocialSim.Tests;

/// <summary>§12-6 CA 参与者退出/完成后人口正确回归；生命周期终态一致性。</summary>
public class CaLifecycleTests
{
    [Fact]
    public void T6_Completed_CA_Participants_Return_To_Their_Stratum_Groups()
    {
        var runner = TestEnv.MakeRunner(TestEnv.LoadShippedConfig(), seed: 42);
        TestEnv.RunWithConservation(runner, 25); // 默认剧本：CA-1 第 21 天、CA-2 第 17 天完成

        var state = runner.State;
        Assert.NotEmpty(state.Cas);
        Assert.All(state.Cas, ca =>
            Assert.True(ca.Status is CaStatus.Completed or CaStatus.Dissolved,
                $"CA 应在 25 天内收尾，实际 {ca.CaId} {ca.Status}"));

        // 所有 CA 参与组清空；参与者按原阶层回到普通聚合组
        Assert.All(state.Groups.Where(g => g.IsCaParticipant),
            g => Assert.Equal(0, g.PopulationCount));
        foreach (var ca in state.Cas)
            Assert.All(ca.ParticipantsByStratum.Values, n => Assert.Equal(0, n));

        // 阶层合计 = 初始 − 迁出（无出生死亡，分组变化可完全对账）
        foreach (var (key, initial) in state.Config.Village.InitialPopulation)
        {
            var s = SimState.ParseStratum(key);
            int now = state.Groups.Where(g => g.Stratum == s).Sum(g => g.PopulationCount);
            int departed = state.Ledger.Migrations.Where(m => m.Stratum == key).Sum(m => m.Count);
            Assert.Equal(initial, now + departed);
        }
    }

    [Fact]
    public void Membership_Moves_Are_Transfers_Not_Copies()
    {
        // CA 组人数变化必须与普通组变化镜像（移动而非复制），任何 Tick 均成立
        var runner = TestEnv.MakeRunner(TestEnv.LoadShippedConfig(), seed: 42);
        var state = runner.State;

        for (int i = 0; i < 12; i++)
        {
            int before = state.Groups.Sum(g => g.PopulationCount);
            runner.RunTick();
            int after = state.Groups.Sum(g => g.PopulationCount);
            int departed = state.Ledger.Migrations.Where(m => m.Tick == state.Tick && m.Success).Sum(m => m.Count);
            Assert.Equal(before - departed, after); // 只有迁出改变总量，分组移动不改变
            TestEnv.AssertConservation(state);
        }
    }
}
