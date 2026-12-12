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

    /// <summary>深拷贝配置（测试就地改参数）。</summary>
    public static SimConfig Clone(SimConfig c) =>
        JsonSerializer.Deserialize<SimConfig>(JsonSerializer.Serialize(c),
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;

    public static SimRunner MakeRunner(SimConfig config, int seed = 42) => new(new SimState(config, seed));

    public static void Run(SimRunner runner, int ticks)
    {
        for (int i = 0; i < ticks; i++) runner.RunTick();
    }

    /// <summary>快速配置：全贫农村（测组织者跨阶层涌现）。</summary>
    public static SimConfig PoorOnlyVillage(SimConfig baseCfg)
    {
        var cfg = Clone(baseCfg);
        cfg.Village.InitialPopulation["RichFarmer"] = 0;
        cfg.Village.InitialPopulation["CommonFarmer"] = 0;
        cfg.Village.InitialPopulation["PoorFarmer"] = 400;
        cfg.Organizer.InitialOrganizers.Clear();
        return cfg;
    }

    public static Cohort? Find(SimState state, string cohortId) => state.FindCohort(cohortId);

    /// <summary>任何 Tick 结束后：总人口 / 阶层 / 子组 / CA 四级账目全部闭合。</summary>
    public static void AssertFullConservation(SimState state)
    {
        Assert.True(state.Cohorts.All(c => c.PopulationCount >= 0), "出现负数子组");
        int inVillage = state.Cohorts.Sum(c => c.PopulationCount);
        Assert.Equal(state.Ledger.InitialTotal, inVillage + state.Ledger.DepartedTotal);
        Validators.CheckPopulationConservation(state);
        Validators.CheckCaConsistency(state);
        Validators.CheckOrganizerConsistency(state);
    }

    /// <summary>每一 Tick 都执行四级守恒校验地推进。</summary>
    public static void RunWithConservation(SimRunner runner, int ticks)
    {
        for (int i = 0; i < ticks; i++)
        {
            runner.RunTick();
            AssertFullConservation(runner.State);
        }
    }

    /// <summary>行动分布人数合计 == 子组人口。</summary>
    public static void AssertActionSumsMatch(SimState state)
    {
        foreach (var c in state.Cohorts)
        {
            int sum = c.CurrentActions.Values.Sum();
            Assert.True(sum == c.PopulationCount,
                $"{c.CohortId} 行动人数合计 {sum} != 人口 {c.PopulationCount}（第 {state.Tick} 天）");
        }
    }

    public static string ReportsAsJson(SimRunner runner) => JsonSerializer.Serialize(runner.Reports);
}
