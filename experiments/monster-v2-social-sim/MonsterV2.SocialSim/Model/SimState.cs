using MonsterV2.SocialSim.Config;
using MonsterV2.SocialSim.Engine;

namespace MonsterV2.SocialSim.Model;

/// <summary>
/// 一次模拟运行的全部状态。SimRunner 按 10 个阶段推进它。
/// 排序纪律：所有跨子组迭代按 Cohorts 列表固定顺序（子组按创建序号排列），
/// 不依赖 Dictionary 枚举序。
/// </summary>
public sealed class SimState
{
    public SimConfig Config { get; }
    public Rng Rng { get; }

    /// <summary>
    /// 覆盖率专用随机流：与主 Rng 隔离。覆盖率抽样不得消耗主随机流，
    /// 否则 V0.2 已确认的全部随机轨迹（行动分配、退出概率等）都会漂移，既有验收回归随之翻转。
    /// 派生种子 = 主种子 XOR SplitMix 黄金比率常数；相同种子 + 相同消耗顺序 ⇒ 覆盖率仍完全可复现。
    /// </summary>
    public Rng CoverageRng { get; }
    public WorldState World { get; } = new();
    public LordState Lord { get; }
    public InfoBoard Info { get; } = new();
    public List<Cohort> Cohorts { get; } = new();
    public List<Organizer> Organizers { get; } = new();
    public List<CollectiveActor> Cas { get; } = new();
    public EffectLedger Effects { get; }
    public PopulationLedger Ledger { get; }
    public List<PoliticalResponse> PoliticalResponses { get; } = new();
    public PressureLimits Limits { get; }

    /// <summary>子组谱系：旧 id → 合并后的存活 id（CA 来源回归、报告追溯用）。</summary>
    public Dictionary<string, string> CohortLineage { get; } = new();

    /// <summary>结构事件流水：子组分裂/合并、组织者产生/联络/退出（每条都带原因）。</summary>
    public List<StructureEvent> StructureEvents { get; } = new();

    /// <summary>带征怨气（村庄级事实：带征是否已征收且未获减免）。</summary>
    public double LevyGrievance { get; set; }

    /// <summary>领主已收到的求助请求（本 Tick，供政治阶段参考的规模信号）。</summary>
    public int PendingHelpRequests { get; set; }

    /// <summary>求助请求是否实际送达领主（道路中断时无法送达）。</summary>
    public bool HelpRequestsReachedLord { get; set; }

    /// <summary>上一 Tick 是否有足够多的观望者（观望加速信息传播）。</summary>
    public bool ObserveLastTick { get; set; }

    /// <summary>洪水是否已发生（事件一次性触发）。</summary>
    public bool FloodOccurred { get; set; }

    /// <summary>领主是否曾经有救济实际送达（形成"救济预期"）。</summary>
    public bool ReliefEverDelivered { get; set; }

    /// <summary>最近一次救济类 CA 完成的 Tick（诉求满足后同类诉求短期冷却）。</summary>
    public int? LastReliefCompletedTick { get; set; }

    /// <summary>本 Tick 事件/阶段备注（Reporting 用，每 Tick 清空）。</summary>
    public List<string> TickNotes { get; } = new();

    /// <summary>一次性备注去重。</summary>
    public HashSet<string> OnceNotes { get; } = new();

    /// <summary>本 Tick 行动选择产物（阶段 4 填写，阶段 5/7 消费）。</summary>
    public TickIntents Intents { get; set; } = new();

    public int Tick => World.Tick;
    private int _nextCohortNumber;
    private int _nextOrganizerNumber;

    public SimState(SimConfig config, int seed)
    {
        Config = config;
        Rng = new Rng((ulong)seed);
        CoverageRng = new Rng((ulong)seed ^ 0x9E3779B97F4A7C15UL);
        Limits = new PressureLimits(0, config.Pressure.MaxPressure);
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

        InitializeCohorts(config);
        InitializeOrganizers(config);

        Ledger = new PopulationLedger(Cohorts.Sum(c => c.PopulationCount));
    }

    /// <summary>按配置的初始子组方案创建普通子组（固定顺序：富农 → 普通农民 → 贫农）。</summary>
    private void InitializeCohorts(SimConfig config)
    {
        foreach (var stratumKey in new[] { "RichFarmer", "CommonFarmer", "PoorFarmer" })
        {
            var population = config.Village.InitialPopulation.GetValueOrDefault(stratumKey);
            if (population <= 0 || !config.Strata.TryGetValue(stratumKey, out var sc)) continue;
            var plan = config.CohortInit.Plans.GetValueOrDefault(stratumKey);
            if (plan is null || plan.Count == 0)
                throw new ConfigException($"strata.{stratumKey} 缺少 cohortInit 初始化方案（人口无法无状态地初始化）");

            int remaining = population;
            for (int i = 0; i < plan.Count; i++)
            {
                var p = plan[i];
                int count = i == plan.Count - 1
                    ? remaining // 末位兜底，保证阶层总数精确
                    : (int)Math.Round(population * p.Share);
                count = Math.Clamp(count, 0, remaining);
                remaining -= count;
                if (count <= 0) continue;

                var cohort = new Cohort
                {
                    CohortId = NewCohortId(),
                    RegionId = config.Scenario.RegionId,
                    Stratum = SimState.ParseStratum(stratumKey),
                    OriginTag = p.Tag,
                    PopulationCount = count,
                    CurrentPressure = p.PressureSeed + p.DebtPressure,
                    PressureCapacity = sc.BasePressureCapacity * p.CapacityMult,
                    EventSensitivity = sc.FloodSensitivity * p.SensitivityMult,
                    AvailableResources = sc.InitialResourcesPerCapita * p.ResourcesMult * count,
                    WorkIncomeMult = p.WorkIncomeMult,
                    DebtPressure = p.DebtPressure,
                };
                cohort.RefreshMigrationAffordability(sc.MigrationCostPerCapita);
                Cohorts.Add(cohort);
            }
        }
    }

    private void InitializeOrganizers(SimConfig config)
    {
        foreach (var seed in config.Organizer.InitialOrganizers)
        {
            // 初始组织者挂在对应阶层人数最多的普通子组上（确定顺序取第一个）
            var host = Cohorts.Where(c => !c.IsCaParticipant && SimState.StratumKey(c.Stratum) == seed.Stratum)
                .OrderBy(c => c.CohortId, StringComparer.Ordinal).FirstOrDefault()
                ?? throw new ConfigException($"初始组织者阶层 {seed.Stratum} 没有可挂靠的子组");
            var org = new Organizer
            {
                OrganizerId = NewOrganizerId(),
                GroupType = SocialGroupType.RuralHousehold,
                SocialCoverageRate = SocialCoverageModel.SampleRate(SocialGroupType.RuralHousehold, CoverageRng),
                RegionId = config.Scenario.RegionId,
                Stratum = SimState.ParseStratum(seed.Stratum),
                SourceCohortId = host.CohortId,
                OriginTag = host.OriginTag,
                CoordinationCapability = seed.Capability,
                SocialConnections = seed.Connections,
                Motivation = seed.Motivation,
                GranaryKnown = seed.KnowsGranary,
                NeighborKnown = false,
                CreatedTick = 0,
            };
            org.AddHistory(0, $"初始组织者（{host.OriginTag}），能力 {org.CoordinationCapability:F2}，联系 {org.SocialConnections}。");
            Organizers.Add(org);
        }
    }

    // —— 子组登记 / 谱系 ——

    public string NewCohortId() => $"C-{++_nextCohortNumber:D3}";
    public string NewOrganizerId() => $"O-{++_nextOrganizerNumber:D2}";

    public Cohort? FindCohort(string id) => Cohorts.FirstOrDefault(c => c.CohortId == id);

    /// <summary>谱系解析：来源子组 id → 当前存活子组（一路追到没有后继为止）。</summary>
    public string ResolveLineage(string cohortId)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var current = cohortId;
        while (CohortLineage.TryGetValue(current, out var next))
        {
            if (!seen.Add(current)) throw new SimValidationException($"子组谱系成环: {cohortId}");
            current = next;
        }
        return current;
    }

    /// <summary>登记结构事件（分裂/合并/组织者事件，全部带原因，JSON 导出）。</summary>
    public void RecordStructure(int tick, string type, string detail, params string[] cohortIds)
        => StructureEvents.Add(new StructureEvent(tick, type, detail, cohortIds));

    public void NoteOnce(string note)
    {
        if (OnceNotes.Add(note)) TickNotes.Add(note);
    }

    // —— CA 参与子组 ——

    public Cohort GetOrCreateCaCohort(CollectiveActor ca, Cohort origin)
    {
        var id = CaCohortId(ca, origin.CohortId);
        var existing = FindCohort(id);
        if (existing is not null) return existing;
        var created = new Cohort
        {
            CohortId = id,
            RegionId = ca.RegionId,
            Stratum = origin.Stratum,
            CaId = ca.CaId,
            OriginCohortId = ResolveLineage(origin.CohortId),
            OriginTag = origin.OriginTag,
            PopulationCount = 0,
            PressureCapacity = origin.PressureCapacity,
            EventSensitivity = origin.EventSensitivity,
            AvailableResources = 0,
            WorkIncomeMult = origin.WorkIncomeMult,
            DebtPressure = origin.DebtPressure,
            // 参与者随身携带行为记忆与信息
            SeekHelpStreak = origin.SeekHelpStreak,
            Frustration = origin.Frustration,
            GranaryKnown = origin.GranaryKnown,
            NeighborKnown = origin.NeighborKnown,
            LastReliefTick = origin.LastReliefTick,
            MigrationAffordability = origin.MigrationAffordability,
        };
        Cohorts.Add(created);
        return created;
    }

    public static string CaCohortId(CollectiveActor ca, string originCohortId) => $"C-CA{ca.CaId[3..]}-{originCohortId[2..]}";
    public static string NormalCohortOf(CollectiveActor ca, string originCohortId) => ResolveStatic(ca, originCohortId);
    private static string ResolveStatic(CollectiveActor ca, string id) => id; // 实际解析走 SimState.ResolveLineage

    // —— 键名工具 ——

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
    public static List<SocialStratum> StrataInOrder() => new()
    {
        SocialStratum.RichFarmer,
        SocialStratum.CommonFarmer,
        SocialStratum.PoorFarmer,
    };
}

/// <summary>结构事件：子组分裂/合并、组织者产生/联络/退出等，append-only。</summary>
public readonly record struct StructureEvent(int Tick, string Type, string Detail, string[] CohortIds);
