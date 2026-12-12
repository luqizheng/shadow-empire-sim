using System.Text.Json;

namespace MonsterV2.SocialSim.Config;

/// <summary>
/// 配置加载与校验。遵循"不静默降级"：缺文件、缺字段、非法取值一律抛
/// ConfigException，绝不回退默认值继续跑。
/// </summary>
public static class ConfigLoader
{
    public static SimConfig LoadFromFile(string path)
    {
        if (!File.Exists(path))
            throw new ConfigException($"配置文件不存在: {path}");
        var json = File.ReadAllText(path);
        return LoadFromJson(json, path);
    }

    public static SimConfig LoadFromJson(string json, string sourceName = "<inline>")
    {
        SimConfig? config;
        try
        {
            var options = new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true,
                ReadCommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
            };
            config = JsonSerializer.Deserialize<SimConfig>(json, options);
        }
        catch (JsonException e)
        {
            throw new ConfigException($"配置 JSON 解析失败({sourceName}): {e.Message}");
        }
        if (config is null)
            throw new ConfigException($"配置为空({sourceName})");
        Validate(config, sourceName);
        return config;
    }

    private static void Validate(SimConfig c, string source)
    {
        Require(c.Scenario.DefaultDays > 0, "scenario.defaultDays 必须 > 0", source);
        Require(c.Scenario.DefaultSeed >= 0, "scenario.defaultSeed 必须 >= 0", source);
        Require(c.Village.InitialFoodReserve > 0, "village.initialFoodReserve 必须 > 0", source);
        Require(c.Village.DailyFoodNeedPerCapita > 0, "village.dailyFoodNeedPerCapita 必须 > 0", source);
        Require(c.Village.BaseProductionPerCapita >= 0, "village.baseProductionPerCapita 必须 >= 0", source);

        var sum = 0;
        foreach (var (key, n) in c.Village.InitialPopulation)
        {
            Require(n >= 0, $"village.initialPopulation.{key} 必须 >= 0", source);
            Require(c.Strata.ContainsKey(key), $"village.initialPopulation.{key} 缺少对应 strata 配置", source);
            sum += n;
        }
        Require(sum > 0, "初始总人口必须 > 0", source);
        foreach (var key in c.Strata.Keys)
            Require(c.Village.InitialPopulation.ContainsKey(key),
                $"strata.{key} 在 village.initialPopulation 中缺失（人口必须守恒地给定）", source);

        // —— 初始子组方案：有人口的阶层必须有方案，份额合法 ——
        foreach (var (key, n) in c.Village.InitialPopulation)
        {
            if (n <= 0) continue;
            Require(c.CohortInit.Plans.TryGetValue(key, out var plan) && plan.Count > 0,
                $"cohortInit.plans.{key} 缺失（人口必须以带状态的方式初始化）", source);
            if (plan is null) continue;
            double shareSum = 0;
            foreach (var p in plan)
            {
                Require(p.Share >= 0, $"cohortInit.plans.{key} 存在负份额", source);
                Require(!string.IsNullOrEmpty(p.Tag), $"cohortInit.plans.{key} 存在空 tag", source);
                Require(p.ResourcesMult >= 0, $"cohortInit.plans.{key}.{p.Tag} resourcesMult 必须 >= 0", source);
                Require(p.CapacityMult > 0, $"cohortInit.plans.{key}.{p.Tag} capacityMult 必须 > 0", source);
                Require(p.WorkIncomeMult >= 0, $"cohortInit.plans.{key}.{p.Tag} workIncomeMult 必须 >= 0", source);
                shareSum += p.Share;
            }
            Require(shareSum <= 1.0 + 1e-9, $"cohortInit.plans.{key} 份额合计 {shareSum:F2} > 1", source);
        }

        // —— 洪水差异化暴露：份额合法 ——
        foreach (var (key, classes) in c.FloodExposure.Classes)
        {
            double shareSum = 0;
            foreach (var e in classes)
            {
                Require(e.Share >= 0, $"floodExposure.classes.{key} 存在负份额", source);
                Require(e.LossMult >= 0, $"floodExposure.classes.{key} lossMult 必须 >= 0", source);
                shareSum += e.Share;
            }
            Require(shareSum <= 1.0 + 1e-9, $"floodExposure.classes.{key} 份额合计 {shareSum:F2} > 1", source);
        }

        Require(c.Info.PropagationBasePerTick is > 0 and <= 1, "info.propagationBasePerTick 必须在 (0,1]", source);
        Require(c.Info.ObserverBonus >= 0, "info.observerBonus 必须 >= 0", source);

        // —— 组织者：任何阶层都可能产生；不允许按阶层限制 ——
        Require(c.Organizer.CapabilityMin > 0, "organizer.capabilityMin 必须 > 0", source);
        Require(c.Organizer.CapabilityMax >= c.Organizer.CapabilityMin,
            "organizer.capabilityMax 必须 >= capabilityMin", source);
        Require(c.Organizer.CapabilityMinToLead >= c.Organizer.CapabilityMin,
            "organizer.capabilityMinToLead 必须 >= capabilityMin", source);
        Require(c.Organizer.ContactCohortsPerTick > 0, "organizer.contactCohortsPerTick 必须 > 0", source);
        foreach (var o in c.Organizer.InitialOrganizers)
        {
            Require(c.Strata.ContainsKey(o.Stratum), $"organizer.initialOrganizers 阶层 {o.Stratum} 不存在", source);
            Require(o.Capability > 0, $"organizer.initialOrganizers.{o.Stratum} capability 必须 > 0", source);
        }

        Require(c.Merge.PressureTolerance >= 0, "merge.pressureTolerance 必须 >= 0", source);
        Require(c.Merge.ResourcePerCapitaTolerance >= 0, "merge.resourcePerCapitaTolerance 必须 >= 0", source);

        Require(c.Pressure.MaxPressure > 0, "pressure.maxPressure 必须 > 0", source);
        Require(c.Pressure.CushionAnxietyThresholdDays >= 0, "pressure.cushionAnxietyThresholdDays 必须 >= 0", source);
        Require(c.Flood.FieldDamageRatio >= 0 && c.Flood.FieldDamageRatio <= 1,
            "flood.fieldDamageRatio 必须在 [0,1]", source);
        Require(c.Flood.ReserveLossRatio >= 0 && c.Flood.ReserveLossRatio <= 1,
            "flood.reserveLossRatio 必须在 [0,1]", source);
        Require(c.Flood.Day >= 1, "flood.day 必须 >= 1", source);
        Require(c.Flood.PressureShockBase >= 0, "flood.pressureShockBase 必须 >= 0", source);

        Require(c.Lord.GranaryFood >= 0, "lord.granaryFood 必须 >= 0", source);
        Require(c.Lord.TransportCapacityPerDay >= 0, "lord.transportCapacityPerDay 必须 >= 0", source);
        Require(c.Lord.RelationToVillagers >= 0 && c.Lord.RelationToVillagers <= 100,
            "lord.relationToVillagers 必须在 [0,100]", source);

        Require(c.Ca.MinParticipants > 0, "ca.minParticipants 必须 > 0", source);
        Require(c.Ca.DissolveFloor < c.Ca.MinParticipants, "ca.dissolveFloor 必须小于 ca.minParticipants", source);
        Require(c.Ca.CoordinationThreshold > 0, "ca.coordinationThreshold 必须 > 0", source);

        Require(c.Actions.Migrate.SuccessProbRoadPassable is >= 0 and <= 1,
            "actions.migrate.successProbRoadPassable 必须在 [0,1]", source);
        Require(c.Actions.Migrate.SuccessProbRoadBlocked is >= 0 and <= 1,
            "actions.migrate.successProbRoadBlocked 必须在 [0,1]", source);

        foreach (var (key, s) in c.Strata)
        {
            Require(s.BasePressureCapacity > 0, $"strata.{key}.basePressureCapacity 必须 > 0", source);
            Require(s.FloodSensitivity >= 0, $"strata.{key}.floodSensitivity 必须 >= 0", source);
            Require(s.InitialResourcesPerCapita >= 0, $"strata.{key}.initialResourcesPerCapita 必须 >= 0", source);
            Require(s.MigrationCostPerCapita >= 0, $"strata.{key}.migrationCostPerCapita 必须 >= 0", source);
        }
        foreach (var (key, v) in c.Levy.PerCapita)
        {
            Require(v >= 0, $"levy.perCapita.{key} 必须 >= 0", source);
            Require(c.Strata.ContainsKey(key), $"levy.perCapita.{key} 缺少对应 strata 配置", source);
        }
    }

    private static void Require(bool ok, string message, string source)
    {
        if (!ok) throw new ConfigException($"配置校验失败({source}): {message}");
    }
}

public sealed class ConfigException : Exception
{
    public ConfigException(string message) : base(message) { }
}
