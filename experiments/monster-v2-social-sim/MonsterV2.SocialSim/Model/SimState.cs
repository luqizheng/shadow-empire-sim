using MonsterV2.SocialSim.Config;
using MonsterV2.SocialSim.Engine;

namespace MonsterV2.SocialSim.Model;

/// <summary>
/// 一次模拟运行的全部状态。SimRunner 按 10 个阶段推进它。
/// 排序纪律：所有跨组迭代都用 Groups 的固定顺序（构造时按阶层固定排列），
/// 不依赖 Dictionary 枚举序。
/// </summary>
public sealed class SimState
{
    public SimConfig Config { get; }
    public Rng Rng { get; }
    public WorldState World { get; } = new();
    public LordState Lord { get; }
    public InfoBoard Info { get; } = new();
    public List<PopulationGroup> Groups { get; } = new();
    public List<CollectiveActor> Cas { get; } = new();
    public EffectLedger Effects { get; }
    public PopulationLedger Ledger { get; }
    public List<PoliticalResponse> PoliticalResponses { get; } = new();

    /// <summary>压力上限（来自配置，供效果账本钳制）。</summary>
    public PressureLimits Limits { get; }

    // —— 行为门控的情景记忆（跨 Tick，模拟"可获得的信息 / 当前利益 / 替代选择"） ——

    /// <summary>各阶层连续选择求助的 Tick 数（请愿的前置条件之一）。</summary>
    public Dictionary<SocialStratum, int> SeekHelpStreak { get; } = new();

    /// <summary>各阶层请愿受挫度：请愿/求助未获响应时累积，集体行动动员因子。</summary>
    public Dictionary<SocialStratum, double> Frustration { get; } = new();

    /// <summary>带征怨气（0..1），带征宣布并征收后产生，是 TaxReduction/RefuseLevy 目标的可行性输入。</summary>
    public double LevyGrievance { get; set; }

    /// <summary>领主已收到的求助请求（本 Tick，供政治阶段参考的规模信号）。</summary>
    public int PendingHelpRequests { get; set; }

    /// <summary>求助请求是否实际送达领主（道路中断时无法送达）。</summary>
    public bool HelpRequestsReachedLord { get; set; }

    /// <summary>上一 Tick 是否有足够多的观望者（观望加速信息传播一 Tick）。</summary>
    public bool ObserveLastTick { get; set; }

    /// <summary>洪水是否已发生（事件一次性触发）。</summary>
    public bool FloodOccurred { get; set; }

    /// <summary>领主是否曾经有救济实际送达（决定"救济预期"——替代行动选择）。</summary>
    public bool ReliefEverDelivered { get; set; }

    /// <summary>最近一次救济类 CA 完成的 Tick（诉求满足后短期内同类诉求失效，防"僵尸 CA"）。</summary>
    public int? LastReliefCompletedTick { get; set; }

    /// <summary>本 Tick 事件/阶段备注（Reporting 用，每 Tick 清空）。</summary>
    public List<string> TickNotes { get; } = new();

    /// <summary>一次性备注去重（如"压力高但无人形成共同行动"每目标只提示一次）。</summary>
    public HashSet<string> OnceNotes { get; } = new();

    /// <summary>添加仅首次出现的备注。</summary>
    public void NoteOnce(string note)
    {
        if (OnceNotes.Add(note)) TickNotes.Add(note);
    }

    /// <summary>本 Tick 行动选择产物（阶段 4 填写，阶段 5/7 消费）。</summary>
    public TickIntents Intents { get; set; } = new();

    public int Tick => World.Tick;

    public SimState(SimConfig config, int seed)
    {
        Config = config;
        Rng = new Rng((ulong)seed);
        Limits = new PressureLimits(config.Pressure.MaxPressure);
        Effects = new EffectLedger(Limits);

        World.RegionId = config.Scenario.RegionId;
        World.Tick = 0;
        World.FoodReserve = config.Village.InitialFoodReserve;
        World.FieldHealth = config.Village.InitialFieldHealth;

        Lord = new LordState
        {
            Name = config.Lord.Name,
            GranaryFood = config.Lord.GranaryFood,
            GranaryReserveFloor = config.Lord.GranaryReserveFloor,
            Resources = config.Lord.Resources,
            RelationToVillagers = config.Lord.RelationToVillagers,
            Authority = config.Lord.Authority,
            TransportCapacityPerDay = config.Lord.TransportCapacityPerDay,
        };

        // 固定顺序创建普通聚合组（富农 → 普通农民 → 贫农），保证可复现迭代
        foreach (var (key, count) in OrderedPopulation(config))
        {
            var stratum = ParseStratum(key);
            var sc = config.Strata[key];
            Groups.Add(new PopulationGroup
            {
                PopulationId = NormalGroupId(stratum),
                RegionId = config.Scenario.RegionId,
                Stratum = stratum,
                PopulationCount = count,
                CurrentPressure = 0,
                PressureCapacity = sc.BasePressureCapacity,
                EventSensitivity = sc.FloodSensitivity,
                AvailableResources = sc.InitialResourcesPerCapita * count,
            });
            SeekHelpStreak[stratum] = 0;
            Frustration[stratum] = 0;
        }

        Ledger = new PopulationLedger(Groups.Sum(g => g.PopulationCount));
    }

    // —— 查询辅助 ——

    public IEnumerable<PopulationGroup> NormalGroups => Groups.Where(g => !g.IsCaParticipant);

    public PopulationGroup? FindGroup(string id) => Groups.FirstOrDefault(g => g.PopulationId == id);

    public PopulationGroup GetOrCreateCaGroup(CollectiveActor ca, SocialStratum stratum)
    {
        var id = CaGroupId(ca, stratum);
        var g = FindGroup(id);
        if (g is not null) return g;
        var sc = Config.Strata[StratumKey(stratum)];
        var created = new PopulationGroup
        {
            PopulationId = id,
            RegionId = ca.RegionId,
            Stratum = stratum,
            PopulationCount = 0,
            PressureCapacity = sc.BasePressureCapacity,
            EventSensitivity = sc.FloodSensitivity,
            AvailableResources = 0,
            CaId = ca.CaId,
        };
        Groups.Add(created);
        return created;
    }

    public static string NormalGroupId(SocialStratum s) => $"G-{StratumKey(s)}";
    public static string CaGroupId(CollectiveActor ca, SocialStratum s) => $"G-{ca.CaId}-{StratumKey(s)}";
    public static string StratumKey(SocialStratum s) => s switch
    {
        SocialStratum.RichFarmer => "RichFarmer",
        SocialStratum.CommonFarmer => "CommonFarmer",
        SocialStratum.PoorFarmer => "PoorFarmer",
        _ => throw new ArgumentException($"未知阶层 {s}"),
    };
    public static SocialStratum ParseStratum(string key) => key switch
    {
        "RichFarmer" => SocialStratum.RichFarmer,
        "CommonFarmer" => SocialStratum.CommonFarmer,
        "PoorFarmer" => SocialStratum.PoorFarmer,
        _ => throw new ArgumentException($"未知阶层 {key}"),
    };

    private static List<KeyValuePair<string, int>> OrderedPopulation(SimConfig config) => new[]
    {
        (Key: "RichFarmer", Value: config.Village.InitialPopulation.GetValueOrDefault("RichFarmer")),
        (Key: "CommonFarmer", Value: config.Village.InitialPopulation.GetValueOrDefault("CommonFarmer")),
        (Key: "PoorFarmer", Value: config.Village.InitialPopulation.GetValueOrDefault("PoorFarmer")),
    }
        .Where(kv => kv.Value > 0)
        .Select(kv => new KeyValuePair<string, int>(kv.Key, kv.Value))
        .ToList();
}
