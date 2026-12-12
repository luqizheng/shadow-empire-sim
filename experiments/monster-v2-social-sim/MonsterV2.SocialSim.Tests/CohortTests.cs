using MonsterV2.SocialSim.Engine;
using MonsterV2.SocialSim.Model;
using MonsterV2.SocialSim.Phases;
using MonsterV2.SocialSim.Tests;

namespace MonsterV2.SocialSim.Tests;

/// <summary>
/// §十 1-7：人口子组模型 —— 同阶层多子组、状态差异化行动、分裂/合并守恒、
/// 历史继承、迁徙台账。
/// </summary>
public class CohortTests
{
    [Fact]
    public void T01_Same_Stratum_Has_Multiple_Cohorts_With_Different_States()
    {
        var runner = TestEnv.MakeRunner(TestEnv.LoadShippedConfig());
        var state = runner.State;

        // 初始：贫农 3 个子组（Plain / Kin / Debt），资源与债务压力不同
        var poor = state.Cohorts.Where(c => c.Stratum == SocialStratum.PoorFarmer && !c.IsCaParticipant).ToList();
        Assert.True(poor.Count >= 3, $"贫农初始应有 ≥3 个子组，实际 {poor.Count}");
        Assert.Equal(300, poor.Sum(c => c.PopulationCount)); // 阶层人口精确
        Assert.Contains(poor, c => c.OriginTag == "Debt" && c.DebtPressure > 0);
        Assert.Contains(poor, c => c.OriginTag == "Kin");
        Assert.True(poor.Select(c => c.ResourcesPerCapita).Distinct().Count() >= 3,
            "不同子组人均资源必须不同");
    }

    [Fact]
    public void T02_Same_Stratum_Different_Resources_Yield_Different_Migration_Weights()
    {
        var state = TestEnv.MakeRunner(TestEnv.LoadShippedConfig()).State;
        var cfg = state.Config;
        var env = ActionSelectionPhase.BuildEnvironment(state);

        // 两个同阶层同压力的子组：资源不同 → 迁徙可负担性不同 → 权重不同
        var rich1 = new Cohort
        {
            CohortId = "T-R1", RegionId = 1, Stratum = SocialStratum.CommonFarmer,
            OriginTag = "Plain", PopulationCount = 100,
            PressureCapacity = 65, EventSensitivity = 1.0,
            CurrentPressure = 50, AvailableResources = 600, // 6.0/人 → 可负担
        };
        var poor1 = new Cohort
        {
            CohortId = "T-P1", RegionId = 1, Stratum = SocialStratum.CommonFarmer,
            OriginTag = "Plain", PopulationCount = 100,
            PressureCapacity = 65, EventSensitivity = 1.0,
            CurrentPressure = 50, AvailableResources = 100, // 1.0/人 → 低于迁徙成本
        };
        rich1.RefreshMigrationAffordability(cfg.Strata["CommonFarmer"].MigrationCostPerCapita);
        poor1.RefreshMigrationAffordability(cfg.Strata["CommonFarmer"].MigrationCostPerCapita);

        var w1 = ActionSelectionPhase.ComputeWeights(state, rich1, env, out _, out _);
        var w2 = ActionSelectionPhase.ComputeWeights(state, poor1, env, out _, out _);

        Assert.True(w1[PopulationActionType.Migrate] > w2[PopulationActionType.Migrate],
            $"可负担子组迁徙权重({w1[PopulationActionType.Migrate]:F2})必须高于不可负担子组({w2[PopulationActionType.Migrate]:F2})");
        Assert.True(rich1.MigrationAffordability > poor1.MigrationAffordability);
    }

    [Fact]
    public void T03_Same_Stratum_Different_Information_Yield_Different_SeekHelp_Petition()
    {
        var runner = TestEnv.MakeRunner(TestEnv.LoadShippedConfig());
        TestEnv.Run(runner, 5); // 信息传播期
        var state = runner.State;
        var env = ActionSelectionPhase.BuildEnvironment(state);

        // 构造同阶层同处境的两个子组：唯一差异是信息
        var informed = new Cohort
        {
            CohortId = "T-I1", RegionId = 1, Stratum = SocialStratum.PoorFarmer,
            OriginTag = "Plain", PopulationCount = 100,
            PressureCapacity = 50, EventSensitivity = 1.55,
            CurrentPressure = 60, AvailableResources = 200, GranaryKnown = true,
        };
        var ignorant = new Cohort
        {
            CohortId = "T-U1", RegionId = 1, Stratum = SocialStratum.PoorFarmer,
            OriginTag = "Plain", PopulationCount = 100,
            PressureCapacity = 50, EventSensitivity = 1.55,
            CurrentPressure = 60, AvailableResources = 200, GranaryKnown = false,
        };

        var wIn = ActionSelectionPhase.ComputeWeights(state, informed, env, out _, out _);
        var wUn = ActionSelectionPhase.ComputeWeights(state, ignorant, env, out _, out _);

        Assert.True(wIn[PopulationActionType.SeekHelp] > 0, "知情子组可以选择求助");
        Assert.Equal(0, wUn[PopulationActionType.SeekHelp]); // 不知情者不可能求助
        Assert.True(wIn[PopulationActionType.SeekHelp] > wUn[PopulationActionType.SeekHelp]);
    }

    [Fact]
    public void T04_Info_Split_Keeps_Population_Conserved()
    {
        var cfg = TestEnv.LoadShippedConfig();
        cfg.Info.PropagationBasePerTick = 0.3; // 部分传播 → 触发信息分裂
        var runner = TestEnv.MakeRunner(cfg);
        TestEnv.RunWithConservation(runner, 7);

        var state = runner.State;
        // 必须发生过信息分裂
        Assert.Contains(state.StructureEvents, e => e.Type == "Split" && e.Detail.Contains("消息"));
        // 四级账目闭合（RunWithConservation 内逐 Tick 校验过）
        Assert.Equal(1000, state.Cohorts.Sum(c => c.PopulationCount) + state.Ledger.DepartedTotal);
    }

    [Fact]
    public void T05_Merge_Keeps_Population_Conserved_And_Records_Lineage()
    {
        var state = TestEnv.MakeRunner(TestEnv.LoadShippedConfig()).State;

        // 手工构造两个可合并的同源子组，直接走合并管线
        var a = new Cohort
        {
            CohortId = "T-A1", RegionId = 1, Stratum = SocialStratum.PoorFarmer,
            OriginTag = "Plain", PopulationCount = 60, PressureCapacity = 50, EventSensitivity = 1.55,
            CurrentPressure = 40, AvailableResources = 120,
        };
        var b = new Cohort
        {
            CohortId = "T-A2", RegionId = 1, Stratum = SocialStratum.PoorFarmer,
            OriginTag = "Plain", PopulationCount = 40, PressureCapacity = 50, EventSensitivity = 1.55,
            CurrentPressure = 42, AvailableResources = 80,
        };
        state.Cohorts.Add(a);
        state.Cohorts.Add(b);
        int before = state.Cohorts.Sum(c => c.PopulationCount);

        Engine.CohortOps.Merge(state, a, b, "测试合并：状态足够接近");

        Assert.Equal(before, state.Cohorts.Sum(c => c.PopulationCount)); // 守恒
        Assert.Equal(100, a.PopulationCount);
        Assert.Equal(200.0, a.AvailableResources, 6); // 资源求和（120+80）
        Assert.Equal(40.8, a.CurrentPressure, 6);     // 压力按人数加权 (60×40+40×42)/100
        Assert.DoesNotContain(state.Cohorts, c => c.CohortId == "T-A2");
        Assert.Equal("T-A1", state.ResolveLineage("T-A2")); // 谱系可解析
        Assert.Contains(state.StructureEvents, e => e.Type == "Merge" && e.Detail.Contains("T-A2"));
    }

    [Fact]
    public void T06_Split_Inherits_History_And_Pending_Effects_Follow_Members()
    {
        var state = TestEnv.MakeRunner(TestEnv.LoadShippedConfig()).State;

        var source = new Cohort
        {
            CohortId = "T-S1", RegionId = 1, Stratum = SocialStratum.PoorFarmer,
            OriginTag = "Debt", PopulationCount = 100, PressureCapacity = 50, EventSensitivity = 1.55,
            CurrentPressure = 60, AvailableResources = 200,
            SeekHelpStreak = 3, Frustration = 2.0, DebtPressure = 2.0,
            LastReliefTick = 4, GranaryKnown = true,
        };
        state.Cohorts.Add(source);

        // 登记一笔指向原子组的按人头计压力效果，再分裂
        state.Effects.Record(state.Tick, EffectSource.Event, EffectKind.PressureDelta,
            "T-S1", 10.0, "测试效果");
        // 以及一笔整组常数（债务）效果
        state.Effects.Record(state.Tick, EffectSource.Event, EffectKind.PressureDelta,
            "T-S1", 2.0, "债务压力", perCapita: false);

        var child = Engine.CohortOps.Split(state, source, 40, "测试", "测试分裂");

        // 历史状态继承（同质分裂 → 两边携带同一记忆）
        Assert.Equal(3, child.SeekHelpStreak);
        Assert.Equal(2.0, child.Frustration, 6);
        Assert.True(child.GranaryKnown);
        Assert.Equal(4, child.LastReliefTick);
        Assert.Equal("Debt·测试", child.OriginTag);
        Assert.Equal(2.0, child.DebtPressure, 6);

        // 待结算效果跟着人走：按人头计的按占比拆分；整组常数各承全额
        var parts = state.Effects.Pending.Where(e => e.Note.Contains("测试效果")).ToList();
        var toSource = parts.Single(e => e.TargetId == "T-S1");
        var toChild = parts.Single(e => e.TargetId == child.CohortId);
        Assert.Equal(10.0 * 0.6, toSource.Amount, 6);
        Assert.Equal(10.0 * 0.4, toChild.Amount, 6);
        var debtParts = state.Effects.Pending.Where(e => e.Note.Contains("债务压力")).ToList();
        Assert.All(debtParts, e => Assert.Equal(2.0, e.Amount, 6));
        Assert.Equal(2, debtParts.Count);

        // 人口：100 = 60 + 40
        Assert.Equal(60, source.PopulationCount);
        Assert.Equal(40, child.PopulationCount);
    }

    [Fact]
    public void T07_Migration_Ledger_Tracks_Cohort_Outcomes()
    {
        var runner = TestEnv.MakeRunner(TestEnv.LoadShippedConfig());
        var state = runner.State;
        TestEnv.RunWithConservation(runner, 10); // 覆盖道路中断(1-5)与恢复(6+)两个迁徙窗口

        // 台账：决定迁徙人数 = 成功迁出 + 折返失败（同 Tick 对账）
        Assert.True(state.Ledger.MigrationAttemptedPeople > 0, "剧本中应有人决定迁徙");
        Assert.True(state.Ledger.DepartedTotal > 0, "道路恢复后应有人成功迁出");
        // 四级守恒已逐 Tick 校验；阶层账由 Validators 保证
        foreach (var (key, initial) in state.Config.Village.InitialPopulation)
        {
            var s = SimState.ParseStratum(key);
            int now = state.Cohorts.Where(c => c.Stratum == s).Sum(c => c.PopulationCount);
            int left = state.Ledger.Migrations.Where(m => m.Stratum == key).Sum(m => m.Count);
            Assert.Equal(initial, now + left);
        }
    }
}
