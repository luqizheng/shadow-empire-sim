using MonsterV2.SocialSim.Config;
using MonsterV2.SocialSim.Model;
using MonsterV2.SocialSim.Tests;

namespace MonsterV2.SocialSim.Tests;

/// <summary>配置集中且校验严格（不静默降级）。</summary>
public class ConfigTests
{
    [Fact]
    public void Shipped_Config_Loads_And_Preserves_Stratum_Distinctions()
    {
        var cfg = TestEnv.LoadShippedConfig();

        Assert.Equal("清河村严重洪水", cfg.Scenario.Name);
        Assert.Equal(1000,
            cfg.Village.InitialPopulation.Values.Sum());
        Assert.Equal(3, cfg.Strata.Count);
        // 三阶层关键参数两两不同（不可合并成分数）
        var caps = cfg.Strata.Values.Select(s => s.BasePressureCapacity).ToHashSet();
        var sens = cfg.Strata.Values.Select(s => s.FloodSensitivity).ToHashSet();
        var res = cfg.Strata.Values.Select(s => s.InitialResourcesPerCapita).ToHashSet();
        Assert.Equal(3, caps.Count);
        Assert.Equal(3, sens.Count);
        Assert.Equal(3, res.Count);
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
    public void Zero_Population_Throws()
    {
        var json = """
        {
          "scenario": { "name": "空村", "regionId": 1, "defaultDays": 5, "defaultSeed": 1 },
          "village": { "initialPopulation": { "RichFarmer": 0, "CommonFarmer": 0, "PoorFarmer": 0 },
                       "initialFoodReserve": 100, "initialFieldHealth": 1.0,
                       "dailyFoodNeedPerCapita": 1.0, "baseProductionPerCapita": 1.0,
                       "fieldRepairPerHundredWorkers": 0.02, "workIncomePerCapita": 0.2 },
          "strata": {
            "RichFarmer": { "displayName": "富", "basePressureCapacity": 80, "initialResourcesPerCapita": 20, "floodSensitivity": 0.5, "migrationCostPerCapita": 3, "canCoordinate": true, "aidShareCapPerTick": 0.1 },
            "CommonFarmer": { "displayName": "普", "basePressureCapacity": 65, "initialResourcesPerCapita": 6, "floodSensitivity": 1.0, "migrationCostPerCapita": 3, "canCoordinate": true, "aidShareCapPerTick": 0.1 },
            "PoorFarmer": { "displayName": "贫", "basePressureCapacity": 50, "initialResourcesPerCapita": 2, "floodSensitivity": 1.5, "migrationCostPerCapita": 3, "canCoordinate": false, "aidShareCapPerTick": 0.1 }
          }
        }
        """;
        var ex = Assert.Throws<ConfigException>(() => ConfigLoader.LoadFromJson(json, "zero-pop"));
        Assert.Contains("初始总人口", ex.Message);
    }

    [Fact]
    public void Shipped_Config_Runs_End_To_End()
    {
        var runner = TestEnv.MakeRunner(TestEnv.LoadShippedConfig(), seed: 42);
        TestEnv.RunWithConservation(runner, 5);
        Assert.Equal(5, runner.State.World.Tick);
        Assert.True(runner.Reports.Count == 5);
        Assert.All(runner.Reports, r => Assert.True(r.ConservationTotal == 1000));
    }
}
