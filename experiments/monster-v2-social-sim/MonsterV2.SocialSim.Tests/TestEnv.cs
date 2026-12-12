using System.Text.Json;
using MonsterV2.SocialSim;
using MonsterV2.SocialSim.Config;
using MonsterV2.SocialSim.Engine;
using MonsterV2.SocialSim.Model;
using MonsterV2.SocialSim.Phases;

namespace MonsterV2.SocialSim.Tests;

/// <summary>测试公共脚手架：加载随附配置、构造运行器、常用断言。</summary>
public static class TestEnv
{
    /// <summary>从测试程序集位置向上找到主项目的 config/village-flood-scenario.json。</summary>
    public static string ShippedConfigPath()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "MonsterV2.SocialSim", "config", "village-flood-scenario.json");
            if (File.Exists(candidate)) return candidate;
            dir = dir.Parent!;
        }
        throw new InvalidOperationException("未找到随附配置 village-flood-scenario.json");
    }

    public static SimConfig LoadShippedConfig() => ConfigLoader.LoadFromFile(ShippedConfigPath());

    /// <summary>构造模拟器（默认种子 42，可用 mutate 调整配置）。</summary>
    public static SimRunner MakeRunner(SimConfig config, int seed = 42) =>
        new(new SimState(config, seed));

    /// <summary>快速推进 n 个 Tick。</summary>
    public static void Run(SimRunner runner, int ticks)
    {
        for (int i = 0; i < ticks; i++) runner.RunTick();
    }

    public static PopulationGroup NormalGroup(SimState state, SocialStratum s) =>
        state.FindGroup(SimState.NormalGroupId(s))!;

    /// <summary>任何 Tick 结束后：村内 + 迁出 == 初始人口，且无负数计数。</summary>
    public static void AssertConservation(SimState state)
    {
        int inVillage = state.Groups.Sum(g => g.PopulationCount);
        Assert.True(state.Groups.All(g => g.PopulationCount >= 0), "出现负数人口组");
        Assert.Equal(state.Ledger.InitialTotal, inVillage + state.Ledger.DepartedTotal);
        Validators.CheckPopulationConservation(state);
        Validators.CheckCaConsistency(state);
    }

    /// <summary>每一 Tick 都执行守恒校验地推进。</summary>
    public static void RunWithConservation(SimRunner runner, int ticks)
    {
        for (int i = 0; i < ticks; i++)
        {
            runner.RunTick();
            AssertConservation(runner.State);
        }
    }

    /// <summary>行动分布人数合计 == 组人口。</summary>
    public static void AssertActionSumsMatch(SimState state)
    {
        foreach (var g in state.Groups)
        {
            int sum = g.CurrentActions.Values.Sum();
            Assert.True(sum == g.PopulationCount,
                $"{g.PopulationId} 行动人数合计 {sum} != 人口 {g.PopulationCount}（第 {state.Tick} 天）");
        }
    }

    public static string ReportsAsJson(SimRunner runner) =>
        JsonSerializer.Serialize(runner.Reports);
}
