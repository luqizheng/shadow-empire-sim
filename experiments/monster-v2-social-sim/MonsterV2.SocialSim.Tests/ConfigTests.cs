using MonsterV2.SocialSim.Config;
using MonsterV2.SocialSim.Engine;
using MonsterV2.SocialSim.Tests;

namespace MonsterV2.SocialSim.Tests;

/// <summary>配置集中且校验严格（不静默降级）。</summary>
public class ConfigTests
{
    [Fact]
    public void Shipped_Config_Loads_And_Keeps_Strata_Cohort_Distinctions()
    {
        var cfg = TestEnv.LoadShippedConfig();
        Assert.Equal(1000, cfg.Village.InitialPopulation.Values.Sum());
        Assert.Equal(3, cfg.Strata.Count);
        // 三阶层关键参数两两不同（不可合并成分数）
        Assert.Equal(3, cfg.Strata.Values.Select(s => s.BasePressureCapacity).ToHashSet().Count);
        Assert.Equal(3, cfg.Strata.Values.Select(s => s.FloodSensitivity).ToHashSet().Count);
        Assert.Equal(3, cfg.Strata.Values.Select(s => s.InitialResourcesPerCapita).ToHashSet().Count);
        // 每个有人的阶层都有初始子组方案
        foreach (var (key, n) in cfg.Village.InitialPopulation)
            if (n > 0)
                Assert.True(cfg.CohortInit.Plans.GetValueOrDefault(key, []).Count > 0);
    }

    [Fact]
    public void Missing_Config_File_Throws()
    {
        Assert.Throws<ConfigException>(() => ConfigLoader.LoadFromFile("不存在的路径.json"));
    }

    [Fact]
    public void Invalid_Json_Throws()
    {
        Assert.Throws<ConfigException>(() => ConfigLoader.LoadFromJson("{ not json ", "bad"));
    }

    [Fact]
    public void Stratum_Without_Cohort_Plan_Throws()
    {
        var cfg = TestEnv.Clone(TestEnv.LoadShippedConfig());
        cfg.CohortInit.Plans.Remove("PoorFarmer");
        var json = System.Text.Json.JsonSerializer.Serialize(cfg);
        var ex = Assert.Throws<ConfigException>(() => ConfigLoader.LoadFromJson(json, "no-plan"));
        Assert.Contains("cohortInit", ex.Message);
    }

    [Fact]
    public void Cohort_Plan_Over_100_Percent_Throws()
    {
        var cfg = TestEnv.Clone(TestEnv.LoadShippedConfig());
        cfg.CohortInit.Plans["PoorFarmer"] =
        [
            new InitialCohortConfig { Share = 0.8, Tag = "Plain" },
            new InitialCohortConfig { Share = 0.8, Tag = "Kin" },
        ];
        var json = System.Text.Json.JsonSerializer.Serialize(cfg);
        var ex = Assert.Throws<ConfigException>(() => ConfigLoader.LoadFromJson(json, "over-share"));
        Assert.Contains("份额合计", ex.Message);
    }

    [Fact]
    public void Shipped_Config_Runs_End_To_End()
    {
        var runner = TestEnv.MakeRunner(TestEnv.LoadShippedConfig(), seed: 42);
        TestEnv.RunWithConservation(runner, 5);
        Assert.Equal(5, runner.State.World.Tick);
        Assert.Equal(5, runner.Reports.Count);
        Assert.All(runner.Reports, r => Assert.Equal(1000, r.ConservationTotal));
    }
}
