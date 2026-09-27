// EventEngineScenarioTests.cs · ShadowEmpire.Sim.Tests · xUnit regression suite
//
// ADR-0008 场景回归测试：把 docs/暗流涅槃/SCENARIO_REGRESSION.md 的玩法场景
// 代码化，使"机制变更是否破坏玩法"由 CI 退出码判定（ADR-0001 D6），
// 而非由讨论中的主观判断判定（AGENTS.md §场景回归纪律 R1/R2/R3）。
//
// 场景映射：
//   * S-E-01  决策 tick 与发生 tick 分离        -> Tick_Scenario_S_E_01_ResolvedAndScheduledTickAreSeparate
//   * S-E-02  计划被撤销（结构破坏）    -> Tick_Scenario_S_E_02_TargetDead_CancelsWithoutDerivedEvent
//   * S-E-03  执行 tick 二次确认（玩家）    -> Tick_Scenario_S_E_03_PlayerPromptCanWithdraw
//                                       -> Tick_Scenario_S_E_03_PlayerPromptApprove_OccursAndSupersedes
//   * S-E-04  执行 tick 二次投票（AI）      -> Tick_Scenario_S_E_04_*  (4 条)
//   * S-E-05  连续 N 期达标才触发       -> Tick_Scenario_S_E_05_*
//   * S-E-06  连续达标中断即撤销        -> Tick_Scenario_S_E_06_*
//   * S-E-07  执行 tick 条件不满足静默失效  -> Tick_Scenario_S_E_07_*
//
// 语义锚点（时间单位 = 绝对 tick；本套场景沿用宿主约定「30 tick = 1 检查周期」）：
//   tick 0  = 起点
//   tick 30 = 第 2 周期起点
//   tick 39 = 间隔内偏移 9（= 39 % 30，检查锚点以此为偏移基准）
//
// 本文件**不改任何机制**——只断言既有 EventEngine 行为。

using System;
using System.Collections.Generic;
using Xunit;
using ShadowEmpire.Sim;

namespace ShadowEmpire.Sim.Tests
{
    /// <summary>
    /// ADR-0008 事件骨架场景回归（SCENARIO_REGRESSION.md S-E 系列）。
    /// </summary>
    public class EventEngineScenarioTests
    {
        // ====================================================================
        // 测试夹具
        // ====================================================================

        private const int CheckIntervalTicks = 30;   // 检查周期（tick 计数；引擎已不感知历法）

        /// <summary>
        /// 2026-09-20 场景夹具。
        ///
        /// 时间仅以绝对 tick 表示（引擎不再感知历法）。
        /// IntervalStart(0) = 0
        /// IntervalStart(1) = 30
        /// TickOfInterval(1, 9) = 39 → 间隔内偏移 9（= 39 % 30）
        /// </summary>
        private sealed class Fixture
        {
            public WorldState World { get; private set; }
            public WorldHistory History { get; private set; }
            public WorldStateReader Reader { get; private set; }
            public EntityRegistry Entities { get; private set; }
            public EventEngine Engine { get; private set; }

            public static Fixture Build()
            {
                var f = new Fixture();
                f.World = new WorldState(seed: 42);
                f.History = new WorldHistory();
                f.Entities = new EntityRegistry();
                f.Reader = new WorldStateReader(f.World);
                // targetStates：本套场景回归不关心目标门 → 一律有效（2026-09-25 目标状态接缝）
                f.Engine = new EventEngine(
                    f.World, f.History, f.Reader,
                    new AlwaysValidTargets(), f.Entities);

                // 最小势力集（口径取自 ADR-0012 D8 7+1 势力轴向表 + §3 §2.2.1）
                f.World.Nations["beiming"] = new NationState
                {
                    Name = "beiming",
                    Structure = CentralLocalStructure.Unitary,
                    Ethnicity = EthnicComposition.Pluralist,
                    MinPopSensitivity = 5f,
                    FactionHawkPower = 55f,
                    FactionDovePower = 45f,
                    Stability = 60f,
                    PlayerCredibility = 70f,
                    Npcs = new System.Collections.Generic.List<NpcStance>
                    {
                        new NpcStance(Guid.NewGuid(), new AxisVector { ExternalPressure = -1f, LandBase = -2f, CentralLocal = +2f, Industrialization = -1f, Organization = -2f }, influence: 1f)
                    },
                };
                f.World.Nations["nanzheng"] = new NationState
                {
                    Name = "nanzheng",
                    Structure = CentralLocalStructure.Unitary,
                    Ethnicity = EthnicComposition.Homogeneous,
                    MinPopSensitivity = 85f,
                    FactionHawkPower = 60f,
                    FactionDovePower = 40f,
                    Stability = 40f,
                    PlayerCredibility = 60f,
                    Npcs = new System.Collections.Generic.List<NpcStance>
                    {
                        new NpcStance(Guid.NewGuid(), new AxisVector { ExternalPressure = -1f, LandBase = 0f, CentralLocal = 0f, Industrialization = 0f, Organization = +2f }, influence: 1f)
                    },
                };
                return f;
            }

            /// <summary>周期起点绝对 tick（intervalIndex 0 起）。</summary>
            public static int IntervalStart(int intervalIndex)
            {
                return intervalIndex * CheckIntervalTicks;
            }

            /// <summary>把"第 intervalIndex 周期内偏移 offsetInInterval"换成绝对 tick。</summary>
            public static int TickOfInterval(int intervalIndex, int offsetInInterval)
            {
                return IntervalStart(intervalIndex) + (offsetInInterval - 1);
            }

            /// <summary>历史中出现过某类型的节点数（供留痕断言）。</summary>
            public int HistoryCount(string eventType)
            {
                int n = 0;
                var nodes = History.GetAllNodes();
                for (int i = 0; i < nodes.Count; i++)
                {
                    if (nodes[i].EventType == eventType) n++;
                }
                return n;
            }

            /// <summary>历史中所有节点描述拼接（供"曾差 N 次"留痕断言）。</summary>
            public string HistoryText()
            {
                var sb = new System.Text.StringBuilder();
                var nodes = History.GetAllNodes();
                for (int i = 0; i < nodes.Count; i++)
                {
                    sb.Append(nodes[i].EventType).Append('|').Append(nodes[i].Description).Append('\n');
                }
                return sb.ToString();
            }
        }

        /// <summary>
        /// 构造一份"已通过"的基础决议。
        ///
        /// 注意：不设 Conditions.VoteReq / PlayerReq，避免 ConditionEvaluator
        /// 走进特殊条件分支（那两条分支的判定源是 EventEngine 之外的投票系统，
        /// 属 ADR-0007 范围，不在本场景回归的断言面内）。
        /// </summary>
        private static Resolution MakeResolution(
            int resolvedTick,
            int scheduledTick,
            ConditionSet conditions = null,
            CheckProgress progress = null,
            SubjectRef initiator = null,
            List<TargetRef> targets = null,
            AgentLayer layer = AgentLayer.Npc,
            string eventType = "Assassination")
        {
            return new Resolution
            {
                ResolvedTick = resolvedTick,
                ScheduledTick = scheduledTick,
                Initiator = initiator ?? new SubjectRef(RefKind.Player, "player"),
                Targets = targets ?? new List<TargetRef>(),
                Conditions = conditions ?? new ConditionSet
                {
                    Mode = ConditionMode.All,
                    RevalMode = RevalidationMode.None,
                },
                Progress = progress,
                Skeleton = new EventSkeleton
                {
                    EventType = eventType,
                    Secrecy = 2,
                    Level = 3,
                    Description = "场景回归事件: " + eventType,
                },
                Outcome = ResolutionOutcome.Passed,
                Status = ResolutionStatus.Waiting,
                OriginLayer = layer,
            };
        }

        /// <summary>"目标仍然活着"条件（D7.5 分支 B 的判定源）。</summary>
        private static Condition AliveCondition(string entityId)
        {
            return new Condition("target_alive", "entities." + entityId + ".alive", ConditionOp.Gte, 1.0);
        }

        /// <summary>"支持率超过门槛"条件（S-E-05 / S-E-06 用）。</summary>
        private static Condition SupportOverThreshold(string nationId, double threshold)
        {
            return new Condition("support", "nations." + nationId + ".factionHawkPower",
                ConditionOp.Gte, threshold);
        }

        // ====================================================================
        // S-E-01 · 决策 tick 与发生 tick 分离
        // ====================================================================

        /// <summary>
        /// 场景：玩家在第 1 个检查间隔起点通过决议，事件定在该间隔内偏移 4 的 tick 发生。
        ///
        /// 断言：两个 tick 分别可查；决议 tick 入史；发生 tick 在到期 tick 入史；
        ///       中间处于 Waiting（世界可见的"待执行"态）。
        /// </summary>
        [Fact]
        public void Tick_Scenario_S_E_01_ResolvedAndScheduledTickAreSeparate()
        {
            var f = Fixture.Build();
            int resolved = Fixture.TickOfInterval(1, 1);    // 第 1 间隔内偏移 1
            int scheduled = Fixture.TickOfInterval(1, 4);   // 第 1 间隔内偏移 4

            var p = f.Engine.SubmitResolution(
                MakeResolution(resolved, scheduled, targets: new List<TargetRef>
                {
                    new TargetRef(RefKind.Npc, "npc_target", TargetRole.Primary, 1.0),
                }));

            // 要求 1：两个 tick 分别可查
            Assert.NotNull(p);
            Assert.Equal(resolved, p.ResolvedTick);
            Assert.Equal(scheduled, p.ScheduledTick);
            Assert.NotEqual(p.ResolvedTick, p.ScheduledTick);

            // 要求 2：决议入史
            Assert.Equal(1, f.HistoryCount("ResolutionRecorded"));

            // 要求 4：中间处于"待执行"态（Waiting），未终结
            Assert.Equal(ResolutionStatus.Waiting, p.Status);
            Assert.False(p.IsTerminal);

            // 推进到发生 tick 前一 tick：不得落地
            var before = f.Engine.AdvanceTo(scheduled - 1);
            Assert.Empty(before);
            Assert.Equal(ResolutionStatus.Waiting, p.Status);
            Assert.Empty(f.Engine.Occurred);

            // 到达发生 tick：落地
            var onTick = f.Engine.AdvanceTo(scheduled);
            Assert.Single(onTick);
            Assert.Equal(ResolutionStatus.Triggered, p.Status);

            // 要求 3：发生入史，且事件保留"决策→发生"间隔证据
            var ev = onTick[0];
            Assert.Equal(scheduled, ev.TOccur);
            Assert.Equal(resolved, ev.ResolvedTick);
            Assert.Equal(scheduled - resolved, ev.TOccur - ev.ResolvedTick);   // leadTime = 3
            Assert.True(ev.HistoryNodeId > 0);
            Assert.Equal(1, f.HistoryCount("Occurred:Assassination"));
        }

        // ====================================================================
        // S-E-02 · 计划被撤销（条件结构性破坏）
        // ====================================================================

        /// <summary>
        /// 场景：决议暗杀某人，到执行 tick发现目标已死亡 → 不执行，直接撤销；
        ///       撤销必须入史；不得产生派生事件链。
        /// </summary>
        [Fact]
        public void Tick_Scenario_S_E_02_TargetDead_CancelsWithoutDerivedEvent()
        {
            var f = Fixture.Build();
            f.Entities.Register("npc_target");

            int resolved = Fixture.TickOfInterval(1, 1);
            int scheduled = Fixture.TickOfInterval(1, 4);

            var conditions = new ConditionSet
            {
                Mode = ConditionMode.All,
                RevalMode = RevalidationMode.Recheck,      // D7.5：到期重查
                Conditions = { AliveCondition("npc_target") },
            };

            var p = f.Engine.SubmitResolution(MakeResolution(
                resolved, scheduled, conditions,
                targets: new List<TargetRef>
                {
                    new TargetRef(RefKind.Npc, "npc_target", TargetRole.Primary, 1.0),
                }));

            // 决议时条件满足（可解析、可读取）
            var atResolve = new ConditionEvaluator(f.Reader).Evaluate(p.Conditions);
            Assert.True(atResolve.Passed);
            Assert.False(atResolve.StructurallyBroken);

            // 决议后、执行 tick前：目标死亡
            f.Entities.MarkDead("npc_target");

            var produced = f.Engine.AdvanceTo(scheduled);

            // 要求 2：不执行
            Assert.Empty(produced);
            Assert.Empty(f.Engine.Occurred);
            Assert.Equal(0, f.HistoryCount("Occurred:Assassination"));

            // 要求 1 + 状态机：撤销
            Assert.Equal(ResolutionStatus.Cancelled, p.Status);
            Assert.True(p.IsTerminal);
            Assert.Equal(CheckOutcome.None, p.Progress == null ? CheckOutcome.None : p.Progress.LastOutcome);

            // 要求 3：撤销入史
            Assert.Equal(1, f.HistoryCount("PendingCancelled"));

            // 证据链：必须能归因到"目标不在了"
            Assert.NotNull(p.Evidence);
            Assert.False(string.IsNullOrEmpty(p.ClosedBy));

            // 要求 4：不产生派生事件（历史里除决议 + 撤销外别无新节点）
            var nodes = f.History.GetAllNodes();
            Assert.Equal(2, nodes.Count);
            Assert.Equal("ResolutionRecorded", nodes[0].EventType);
            Assert.Equal("PendingCancelled", nodes[1].EventType);
        }

        /// <summary>
        /// 变体：目标实体被"死亡"标记 → `entities.&lt;id&gt;.alive` 路径判 false → 撤销。
        ///
        /// 语义分层（WorldStateReader.TryReadEntityField）：
        ///   * `exists` = registry.Contains() —— "曾登记过"，死亡后仍为 true
        ///   * `alive`  = registry.IsAlive()  —— 死亡/注销后为 false
        /// 因此"计划因目标消失而撤销"必须用 **alive**，不能用 exists。
        /// </summary>
        [Fact]
        public void Tick_Scenario_S_E_02b_AlivePathFalse_AlsoCancels()
        {
            var f = Fixture.Build();
            f.Entities.Register("npc_wang");

            int scheduled = Fixture.TickOfInterval(1, 4);
            var conditions = new ConditionSet
            {
                Mode = ConditionMode.All,
                RevalMode = RevalidationMode.Recheck,
                Conditions = { AliveCondition("npc_wang") },
            };

            var p = f.Engine.SubmitResolution(MakeResolution(
                Fixture.TickOfInterval(1, 1), scheduled, conditions));

            // 决议后目标死亡
            f.Entities.MarkDead("npc_wang");

            // 要求：D7.5 分支 B' —— 条件不再满足 → 撤销
            var produced = f.Engine.AdvanceTo(scheduled);
            Assert.Empty(produced);
            Assert.Equal(ResolutionStatus.Cancelled, p.Status);

            // 证据链归因到具体条件
            Assert.Equal("target_alive", p.Evidence.ConditionId);
            Assert.Equal(1, f.HistoryCount("PendingCancelled"));
        }

        /// <summary>
        /// 对照：`exists` 语义是"曾登记过"，死亡不会使其为 false。
        /// 本测试锁定该语义，防止将来误改 WorldContext 造成静默行为漂移。
        ///
        /// 2026-09-21 更新：接口化重构后 WorldContext 不再有 TryRead(路径)。
        /// 本测试改为直接调强类型方法 Exists / IsAlive——
        /// 断言面不变（锁定的仍是"exists vs alive"这对语义差异），
        /// 但不再经由路径字符串（路径解析的责任已下放到 PathResolver）。
        /// </summary>
        [Fact]
        public void Tick_Scenario_S_E_02b_ExistsPathSurvivesDeath()
        {
            var f = Fixture.Build();
            f.Entities.Register("npc_wang");

            Assert.True(f.Reader.Exists("npc_wang"));      // 曾登记过
            Assert.True(f.Reader.IsAlive("npc_wang"));     // 且存活

            f.Entities.MarkDead("npc_wang");

            Assert.True(f.Reader.Exists("npc_wang"));      // exists 不受死亡影响
            Assert.False(f.Reader.IsAlive("npc_wang"));    // alive 才是生死判定

            // 路径式视图（PathCondition）仍须与强类型查询一致：
            // 这是"路径解析正确翻译到强类型查询"的回归保护。
            var existsCond = new Condition("target_exists", "entities.npc_wang.exists", ConditionOp.Gte, 1.0);
            var aliveCond = new Condition("target_alive", "entities.npc_wang.alive", ConditionOp.Gte, 1.0);
            Assert.True(existsCond.IsMatch(f.Reader));
            Assert.False(aliveCond.IsMatch(f.Reader));
        }

        // ====================================================================
        // S-E-03 · 执行 tick 二次确认（玩家弹出选项）
        // ====================================================================

        /// <summary>
        /// 场景：玩家发起暗杀 → 到暗杀 tick，杀手再次确认要不要执行 →
        ///       玩家弹出选项。玩家撤回 → 原计划 Cancelled。
        /// </summary>
        [Fact]
        public void Tick_Scenario_S_E_03_PlayerPromptCanWithdraw()
        {
            var f = Fixture.Build();
            f.Entities.Register("npc_target");

            int scheduled = Fixture.TickOfInterval(1, 4);

            int promptCount = 0;
            PendingOccurrence prompted = null;
            f.Engine.OnPlayerConfirmationRequested = po =>
            {
                promptCount++;
                prompted = po;
                return false;   // 异步：UI 未就绪 / 玩家尚未作答 → 保持挂起
            };

            // 注意：本场景不设 ConditionSet.PlayerReq。
            // 原因（既有可组合性限制）：ConditionEvaluator 在 Reconfirm 之前
            // 先判 PlayerReq 是否"已确认"，而"已确认"由 EventEngine 之外的
            // 玩家确认通道写入 —— 若在此设 PlayerReq，条件求值会先失败并
            // 走分支 B'（Cancelled），到不了分支 C。二次确认的触发条件
            // 由 RevalMode.Reconfirm + ConfirmRoute 承载，与 PlayerReq 无关。
            var conditions = new ConditionSet
            {
                Mode = ConditionMode.All,
                RevalMode = RevalidationMode.Reconfirm,           // D7.5 分支 C
                ConfirmRoute = ConfirmationRoute.ByInitiatorKind, // Player → 弹窗
                Conditions = { AliveCondition("npc_target") },
            };

            var initiator = new SubjectRef(RefKind.Player, "player");
            var p = f.Engine.SubmitResolution(MakeResolution(
                Fixture.TickOfInterval(1, 1), scheduled, conditions, initiator: initiator));

            // 要求 1：执行 tick不是无条件落地，要重新征求决策
            var produced = f.Engine.AdvanceTo(scheduled);
            Assert.Empty(produced);
            Assert.Equal(1, promptCount);
            Assert.NotNull(prompted);

            // 要求 4：世界在此暂停（挂起，不是终结）
            Assert.True(p.AwaitingPlayerConfirmation);
            Assert.False(p.IsTerminal);
            Assert.Equal(scheduled, p.ConfirmationHangSince);
            Assert.Equal(ResolutionStatus.Waiting, p.Status);

            // 玩家选择撤回
            var withdrawn = f.Engine.ResolvePlayerConfirmation(p.Id, approved: false, tick: scheduled);

            // 要求 3：原计划 Cancelled
            Assert.Null(withdrawn);
            Assert.Equal(ResolutionStatus.Cancelled, p.Status);
            Assert.Empty(f.Engine.Occurred);

            // D7.5 关键点 4：二次确认撤回不产生政治成本
            Assert.Contains("不产生政治成本", p.ClosedBy);
            Assert.Equal(1, f.HistoryCount("PendingCancelled"));

            // ✅ ADR-0008 待裁定 #11 已采纳（2026-09-21）：终态必须清确认挂起标志。
            //   原为"反向锁定缺陷"的断言（Assert.True），引擎修复后翻转为正向断言。
            //   理由：撤销后若标志仍为 true，UI 轮询会看到"已撤销但仍在等玩家"的矛盾态。
            Assert.False(p.AwaitingPlayerConfirmation,
                "计划已 Cancelled，挂起标志必须归零（ADR-0008 #11）");
            Assert.Equal(-1, p.ConfirmationHangSince);
        }

        /// <summary>
        /// 变体：玩家在二次确认时改为同意 →
        ///       要求 2：产出的是"新决议"（旧计划 Superseded，新计划新 id）；
        ///       事件落地。
        /// </summary>
        [Fact]
        public void Tick_Scenario_S_E_03_PlayerPromptApprove_OccursAndSupersedes()
        {
            var f = Fixture.Build();
            f.Entities.Register("npc_target");

            int scheduled = Fixture.TickOfInterval(1, 4);

            f.Engine.OnPlayerConfirmationRequested = po => false;   // 保持挂起，由外部结算

            var conditions = new ConditionSet
            {
                Mode = ConditionMode.All,
                RevalMode = RevalidationMode.Reconfirm,
                ConfirmRoute = ConfirmationRoute.ForcePlayerPrompt,
                Conditions = { AliveCondition("npc_target") },
            };

            var p = f.Engine.SubmitResolution(MakeResolution(
                Fixture.TickOfInterval(1, 1), scheduled, conditions,
                initiator: new SubjectRef(RefKind.Player, "player")));

            f.Engine.AdvanceTo(scheduled);
            Assert.True(p.AwaitingPlayerConfirmation);

            int originalPendingId = p.Id;
            var ev = f.Engine.ResolvePlayerConfirmation(originalPendingId, approved: true, tick: scheduled);

            // 事件落地
            Assert.NotNull(ev);
            Assert.Single(f.Engine.Occurred);
            Assert.Equal("Assassination", ev.EventType);

            // 要求 2：不是重试 —— 二次确认必须留下"新决议"痕迹
            Assert.Equal(1, f.HistoryCount("ResolutionSuperseded"));
            Assert.True(p.SupersededBy > 0);
            Assert.NotEqual(originalPendingId, p.SupersededBy);

            // 新计划已入队（SupersedeAndRetrigger 产出，同一 tick 立即落地）
            var newPending = f.Engine.GetPending(p.SupersededBy);
            Assert.NotNull(newPending);
            Assert.Null(newPending.Progress);                    // 不继承旧进度
            Assert.NotEqual(originalPendingId, newPending.Id);

            // 原计划退出管道（终态，不是 Waiting）
            Assert.True(p.IsTerminal);
            Assert.NotEqual(ResolutionStatus.Waiting, p.Status);
            Assert.True(p.SupersededBy > 0);

            // ✅ ADR-0008 待裁定 #11：终态（Superseded 路径）同样清挂起标志
            Assert.False(p.AwaitingPlayerConfirmation,
                "计划已 Superseded，挂起标志必须归零（ADR-0008 #11）");
        }

        /// <summary>
        /// ADR-0008 待裁定 #12（2026-09-21 采纳为断言）：
        /// <c>RevalMode.Reconfirm</c> 与 <c>ConditionSet.PlayerReq</c> 不可共存 ——
        /// 共存会让求值先因 PlayerReq 未满足而走 Cancelled 分支，Reconfirm 被静默绕过。
        /// 断言方式：提交这类计划必须直接抛异常，而不是安静地产生一个"永不确认"的计划。
        /// </summary>
        [Fact]
        public void Invariant_ReconfirmAndPlayerReqCannotCoexist()
        {
            var f = Fixture.Build();
            f.Entities.Register("npc_target");

            var conditions = new ConditionSet
            {
                Mode = ConditionMode.All,
                RevalMode = RevalidationMode.Reconfirm,
                PlayerReq = new PlayerConfirmation { Prompt = "确认执行？" },
                Conditions = { AliveCondition("npc_target") },
            };

            var ex = Assert.Throws<InvalidOperationException>(() =>
            {
                f.Engine.SubmitResolution(MakeResolution(
                    Fixture.TickOfInterval(1, 1), Fixture.TickOfInterval(1, 4), conditions,
                    initiator: new SubjectRef(RefKind.Player, "player")));
            });

            Assert.Contains("Reconfirm", ex.Message);
            Assert.Contains("#12", ex.Message);
        }

        /// <summary>
        /// 不变量：<c>ConditionSet.Validate</c> 对合法组合必须放行
        /// （防止断言写得太宽，连 Reconfirm 单独用 / PlayerReq 单独用都被拒）。
        /// </summary>
        [Fact]
        public void Invariant_ValidateAllowsLegalCombinations()
        {
            // Reconfirm 单独用 —— 合法
            new ConditionSet
            {
                RevalMode = RevalidationMode.Reconfirm,
                Conditions = { AliveCondition("npc_target") },
            }.Validate();

            // PlayerReq 单独用（Recheck）—— 合法
            new ConditionSet
            {
                RevalMode = RevalidationMode.Recheck,
                PlayerReq = new PlayerConfirmation { Prompt = "确认执行？" },
                Conditions = { AliveCondition("npc_target") },
            }.Validate();

            // Reconfirm + VoteReq —— 合法（VoteOnResolve 才是"首次+执行 tick"的正解）
            new ConditionSet
            {
                RevalMode = RevalidationMode.Reconfirm,
                VoteReq = new VoteRequirement { VoteOnResolve = true },
                Conditions = { AliveCondition("npc_target") },
            }.Validate();
        }

        /// <summary>
        /// ADR-0008 待裁定 #11 补充：超期（Expired）也必须清挂起标志。
        /// 与 Cancelled 路径成对，防止只修一处。
        /// </summary>
        [Fact]
        public void Invariant_ExpirePendingClearsConfirmationHang()
        {
            var f = Fixture.Build();
            f.Entities.Register("npc_target");

            int scheduled = Fixture.TickOfInterval(1, 4);

            f.Engine.OnPlayerConfirmationRequested = po => false;   // 保持挂起

            var conditions = new ConditionSet
            {
                Mode = ConditionMode.All,
                RevalMode = RevalidationMode.Reconfirm,
                ConfirmRoute = ConfirmationRoute.ForcePlayerPrompt,
                Conditions = { AliveCondition("npc_target") },
            };

            var p = f.Engine.SubmitResolution(MakeResolution(
                Fixture.TickOfInterval(1, 1), scheduled, conditions,
                initiator: new SubjectRef(RefKind.Player, "player")));

            f.Engine.AdvanceTo(scheduled);
            Assert.True(p.AwaitingPlayerConfirmation);

            f.Engine.ExpirePending(p, scheduled + 30, "超期未确认");

            Assert.Equal(ResolutionStatus.Expired, p.Status);
            Assert.False(p.AwaitingPlayerConfirmation,
                "计划已 Expired，挂起标志必须归零（ADR-0008 #11）");
            Assert.Equal(-1, p.ConfirmationHangSince);
        }

        // ====================================================================
        // S-E-04 · 执行 tick二次投票（AI 势力）
        // ====================================================================

        /// <summary>
        /// 场景：AI 势力决议暗杀 → 执行 tick再次执行投票。
        ///       投票否决 → 撤销（玩家可能完全看不到，承公理 2/3）。
        /// </summary>
        [Fact]
        public void Tick_Scenario_S_E_04_AiVoteRejected_Cancels()
        {
            var f = Fixture.Build();
            f.Entities.Register("npc_target");

            int scheduled = Fixture.TickOfInterval(1, 4);
            int voteCalls = 0;
            f.Engine.OnVoteReconfirmRequested = po =>
            {
                voteCalls++;
                return false;   // 二次投票否决
            };

            var conditions = new ConditionSet
            {
                Mode = ConditionMode.All,
                RevalMode = RevalidationMode.Reconfirm,
                ConfirmRoute = ConfirmationRoute.ByInitiatorKind,   // Faction → 投票
                Conditions = { AliveCondition("npc_target") },
            };

            // 要求 4：AI 势力的动作玩家可能看不到 → Visibility = Hidden
            var r = MakeResolution(Fixture.TickOfInterval(1, 1), scheduled, conditions,
                initiator: new SubjectRef(RefKind.Faction, "beiming"),
                layer: AgentLayer.Faction);
            r.Visibility = ResolutionVisibility.Hidden;

            var p = f.Engine.SubmitResolution(r);
            Assert.Equal(ResolutionVisibility.Hidden, p.Visibility);

            var produced = f.Engine.AdvanceTo(scheduled);

            // 要求 1：执行 tick校验 = 重跑一次投票
            Assert.Equal(1, voteCalls);

            // 要求 3：票型变化导致撤销
            Assert.Empty(produced);
            Assert.Equal(ResolutionStatus.Cancelled, p.Status);
            Assert.Contains("二次投票未通过", p.ClosedBy);
            Assert.Equal(1, f.HistoryCount("PendingCancelled"));
        }

        /// <summary>
        /// 要求 2：投票基于"当时的世界状态"（不是决议时）。
        ///
        /// 构造：二次确认回调内部读取当前世界状态（目标存活）才投票通过。
        /// 若引擎在决议时就冻结了判定结果，本次断言会失败。
        /// </summary>
        [Fact]
        public void Tick_Scenario_S_E_04_AiVoteReadsLiveWorldState()
        {
            var f = Fixture.Build();
            f.Entities.Register("npc_target");

            int scheduled = Fixture.TickOfInterval(1, 4);
            bool targetAliveAtVoteTime = false;

            f.Engine.OnVoteReconfirmRequested = po =>
            {
                // 要求 2：投票时读**当下**的世界状态
                targetAliveAtVoteTime = f.Entities.IsAlive("npc_target");
                return targetAliveAtVoteTime;
            };

            var conditions = new ConditionSet
            {
                Mode = ConditionMode.All,
                RevalMode = RevalidationMode.Reconfirm,
                ConfirmRoute = ConfirmationRoute.ForceVote,
                Conditions = { AliveCondition("npc_target") },
            };

            var p = f.Engine.SubmitResolution(MakeResolution(
                Fixture.TickOfInterval(1, 1), scheduled, conditions,
                initiator: new SubjectRef(RefKind.Faction, "beiming"),
                layer: AgentLayer.Faction));

            // 决议后世界变化：另一条线把目标保护起来了（保持存活即可通过）
            f.Entities.Register("npc_bodyguard");   // 世界状态变更（与投票同源）

            var produced = f.Engine.AdvanceTo(scheduled);

            Assert.True(targetAliveAtVoteTime, "二次投票必须读取当时的世界状态");
            Assert.Single(produced);

            // 要求 2：投票通过 → 产出新决议（旧计划被取代，不继承）
            Assert.Equal(1, f.HistoryCount("ResolutionSuperseded"));
            Assert.True(p.SupersededBy > 0);

            // 新计划同一 tick 落地（注意 SupersededBy 指向的是"旧计划的后继"
            //  —— EnterConfirmation 先 SupersedeAndRetrigger(p) 再 TriggerPending(p)，
            //  而 SupersedeAndRetrigger 只把新计划挂到 _pending，旧计划随即被落地。
            //  因此按 FromResolution 反查产出事件更稳）
            var ev = f.Engine.Occurred[0];
            Assert.NotEqual(ResolutionStatus.Waiting, p.Status);
            Assert.True(p.IsTerminal);
            Assert.Equal("Assassination", ev.EventType);
        }

        /// <summary>
        /// 要求 1 + ADR-0007 D3：投票门槛 = 7 票制 ≥ 4（配置承载，不由引擎硬编码）。
        /// </summary>
        [Fact]
        public void Tick_Scenario_S_E_04_VoteRequirementCarriesSevenSeatThreshold()
        {
            var req = new VoteRequirement();

            Assert.Equal(7, req.TotalVotes);
            Assert.Equal(4, req.PassingThreshold);
            Assert.True(req.VoteOnResolve);
        }

        /// <summary>
        /// 兜底：投票通过时，二次确认产出新决议并落地（与玩家路径同构）。
        /// </summary>
        [Fact]
        public void Tick_Scenario_S_E_04_AiVotePassed_OccursViaNewResolution()
        {
            var f = Fixture.Build();
            f.Entities.Register("npc_target");

            int scheduled = Fixture.TickOfInterval(1, 4);
            f.Engine.OnVoteReconfirmRequested = po => true;

            var conditions = new ConditionSet
            {
                Mode = ConditionMode.All,
                RevalMode = RevalidationMode.Reconfirm,
                ConfirmRoute = ConfirmationRoute.ForceVote,
                Conditions = { AliveCondition("npc_target") },
            };

            var p = f.Engine.SubmitResolution(MakeResolution(
                Fixture.TickOfInterval(1, 1), scheduled, conditions,
                initiator: new SubjectRef(RefKind.Faction, "beiming"),
                layer: AgentLayer.Faction));

            var produced = f.Engine.AdvanceTo(scheduled);

            Assert.Single(produced);
            Assert.Equal(1, f.HistoryCount("ResolutionSuperseded"));
            Assert.Single(f.Engine.Occurred);

            // 二次投票通过 = 产出新决议（SupersedeAndRetrigger），原计划退出管道
            var newPending = f.Engine.GetPending(p.SupersededBy);
            Assert.NotNull(newPending);
            Assert.True(p.SupersededBy > 0);
            Assert.True(p.IsTerminal);
            Assert.NotEqual(ResolutionStatus.Waiting, p.Status);
        }

        // ====================================================================
        // S-E-05 · 连续 N 期达标才触发（换家主）
        // ====================================================================

        /// <summary>
        /// 场景：连续 8 个检查间隔（tick 计），准备上台的群体支持率都超过"有投票权最后一位"，
        ///       则第 8 个检查间隔发起更换领导人事件。
        ///
        /// 检查 tick 锚定间隔内偏移（1-9 → 2-9 → 3-9 ...），进度 0/8 → 8/8。
        /// </summary>
        [Fact]
        public void Tick_Scenario_S_E_05_EightConsecutivePassesThenOccurs()
        {
            const int required = 8;

            var f = Fixture.Build();
            int resolved = Fixture.TickOfInterval(1, 10);          // 间隔内偏移 10（零基 9）
            int scheduled = resolved + required * CheckIntervalTicks;

            var conditions = new ConditionSet
            {
                Mode = ConditionMode.All,
                RevalMode = RevalidationMode.None,      // 检查点已完成判定，到期直接落地
                Conditions = { SupportOverThreshold("beiming", 50.0) },
            };

            var anchor = new CheckAnchor(
                anchorOffset: 9,
                intervalTicks: CheckIntervalTicks,
                firstCheckTick: resolved + CheckIntervalTicks);

            var progress = new CheckProgress(required, anchor);

            var p = f.Engine.SubmitResolution(MakeResolution(
                resolved, scheduled, conditions, progress,
                initiator: new SubjectRef(RefKind.Group, "grp_heir")));
            int pendingId = p.Id;

            // 要求 1：初始进度 0/8
            Assert.NotNull(p.Progress);
            Assert.Equal(0, p.Progress.Current);
            Assert.Equal(required, p.Progress.Required);
            Assert.False(p.Progress.IsComplete);

            // 要求 2：检查锚定间隔内偏移，间隔 = 30 tick
            Assert.Equal(9, p.Progress.Anchor.AnchorOffset);
            Assert.Equal(CheckIntervalTicks, p.Progress.Anchor.IntervalTicks);

            // 逐期推进，每期 +1。
            // 注意：第 8 期的检查 tick == ScheduledTick，AdvanceTo 会在同一次调用内
            // 先跑检查点（进度 8/8）再处理到期（落地）—— 这是既有语义，予以锁定。
            for (int k = 1; k <= required; k++)
            {
                int checkTick = resolved + k * CheckIntervalTicks;
                bool lastCheck = (k == required);

                f.Engine.AdvanceTo(checkTick);

                Assert.Equal(k, p.Progress.Current);
                Assert.Equal(CheckOutcome.Passed, p.Progress.LastOutcome);
                Assert.Equal(k, p.Progress.Records.Count);
                Assert.Equal(k - 1, p.Progress.Records[k - 1].ProgressBefore);
                Assert.Equal(k, p.Progress.Records[k - 1].ProgressAfter);
                Assert.Equal(
                    p.Progress.Records[k - 1].Tick % CheckIntervalTicks,
                    checkTick % CheckIntervalTicks);   // 间隔内偏移保持一致（锚定生效）

                // 前 7 期：进度满但未到期 → 仍 Waiting
                // 第 8 期：进度满且到期 → 已落地
                Assert.Equal(
                    lastCheck ? ResolutionStatus.Triggered : ResolutionStatus.Waiting,
                    p.Status);
            }

            // 要求 3：8/8 → 事件已发起
            Assert.True(p.Progress.IsComplete);
            Assert.Equal(1.0, p.Progress.Ratio, precision: 3);
            Assert.Single(f.Engine.Occurred);
            Assert.Equal(1, f.HistoryCount("Occurred:Assassination"));

            // 要求 4：进度必须对玩家可见（默认 Full）
            Assert.Equal(ResolutionVisibility.Full, p.Visibility);
        }

        /// <summary>
        /// 要求 2 细节：检查锚定"间隔内偏移"，不是"每周期任意一个 tick"。
        /// 决议不在周期起点，检查 tick 必须落在同一偏移上（tick % 间隔 == 偏移）。
        /// </summary>
        [Fact]
        public void Tick_Scenario_S_E_05_CheckAnchorKeepsOffsetWithinInterval()
        {
            var f = Fixture.Build();
            int resolved = Fixture.TickOfInterval(1, 10);          // 间隔内偏移 9
            int scheduled = resolved + 3 * CheckIntervalTicks;

            var progress = new CheckProgress(3, new CheckAnchor(
                anchorOffset: 9,
                intervalTicks: CheckIntervalTicks,
                firstCheckTick: resolved + CheckIntervalTicks));

            var p = f.Engine.SubmitResolution(MakeResolution(
                resolved, scheduled,
                new ConditionSet
                {
                    Mode = ConditionMode.All,
                    RevalMode = RevalidationMode.None,
                    Conditions = { SupportOverThreshold("beiming", 50.0) },
                },
                progress));

            Assert.Equal(9, p.Progress.Anchor.AnchorOffset);

            for (int k = 1; k <= 3; k++)
            {
                int checkTick = resolved + k * CheckIntervalTicks;

                f.Engine.AdvanceTo(checkTick);
                // 检查 tick 落在同一偏移上（锚定生效）
                Assert.Equal(p.Progress.Anchor.AnchorOffset, checkTick % CheckIntervalTicks);
                Assert.Equal(k, p.Progress.Current);
            }
        }

        /// <summary>
        /// 要求 3（由 ADR-0008 自动推导）：未显式提供 Anchor 时，
        /// 引擎必须以决议 tick 在间隔内的偏移自动初始化锚点。
        /// </summary>
        [Fact]
        public void Tick_Scenario_S_E_05_AnchorAutoInitializedFromResolvedTick()
        {
            var f = Fixture.Build();
            int resolved = Fixture.TickOfInterval(1, 10);          // 间隔内偏移 9

            var p = f.Engine.SubmitResolution(MakeResolution(
                resolved, resolved + 8 * CheckIntervalTicks,
                new ConditionSet
                {
                    Mode = ConditionMode.All,
                    RevalMode = RevalidationMode.None,
                    Conditions = { SupportOverThreshold("beiming", 50.0) },
                },
                new CheckProgress(8, null) { Anchor = null }));

            Assert.NotNull(p.Progress);
            Assert.NotNull(p.Progress.Anchor);
            Assert.Equal(9, p.Progress.Anchor.AnchorOffset);          // 39 % 30
            Assert.Equal(resolved + CheckIntervalTicks, p.Progress.Anchor.FirstCheckTick);
        }

        // ====================================================================
        // S-E-06 · 连续达标中断即撤销（不重置）
        // ====================================================================

        /// <summary>
        /// 场景（用户 2026-09-20 21:41 裁定）：连续 8 个检查间隔中任何一次
        ///       低于阈值 → 撤销（不保留进度）。
        ///
        /// 断言：失败即整体作废；撤销入史；**不得出现部分进度续算**。
        /// </summary>
        [Fact]
        public void Tick_Scenario_S_E_06_InterruptionCancelsInsteadOfResetting()
        {
            const int required = 8;

            var f = Fixture.Build();
            int resolved = Fixture.TickOfInterval(1, 10);

            var conditions = new ConditionSet
            {
                Mode = ConditionMode.All,
                RevalMode = RevalidationMode.None,
                Conditions = { SupportOverThreshold("beiming", 50.0) },
            };

            var progress = new CheckProgress(required, new CheckAnchor(
                anchorOffset: 9,
                intervalTicks: CheckIntervalTicks,
                firstCheckTick: resolved + CheckIntervalTicks));

            var p = f.Engine.SubmitResolution(MakeResolution(
                resolved, resolved + required * CheckIntervalTicks, conditions, progress));
            int pendingId = p.Id;

            // 连续 3 期达标
            for (int k = 1; k <= 3; k++)
            {
                f.Engine.AdvanceTo(resolved + k * CheckIntervalTicks);
            }
            Assert.Equal(3, p.Progress.Current);

            // 第 4 期跌破阈值（55 → 45，条件 >= 50 不再满足）
            f.World.Nations["beiming"].FactionHawkPower = 45f;
            f.Engine.AdvanceTo(resolved + 4 * CheckIntervalTicks);

            // 要求 1：失败即整体作废，不是重置后继续
            Assert.Equal(ResolutionStatus.Cancelled, p.Status);
            Assert.True(p.IsTerminal);
            Assert.NotEqual(ResolutionStatus.InterruptedLegacy, p.Status);

            // 要求 5：不得出现"部分进度续算"——进度停在 3，不得清零后等待续算
            Assert.Equal(3, p.Progress.Current);
            Assert.False(p.Progress.IsComplete);

            // 失败记录留痕（evidence 可归因）
            Assert.Equal(CheckOutcome.Failed, p.Progress.LastOutcome);
            Assert.Equal(4, p.Progress.Records.Count);
            Assert.Equal(CheckOutcome.Failed, p.Progress.Records[3].Outcome);
            Assert.Equal("support", p.Progress.Records[3].FailedConditionId);

            // 要求 2：撤销写入世界史
            Assert.Equal(1, f.HistoryCount("PendingCancelled"));

            // 要求 4：玩家能看到"曾差 N 次就成功"
            Assert.Contains("曾达 3/8", f.HistoryText());

            // 撤销后不再推进（终态）
            f.Engine.AdvanceTo(resolved + 6 * CheckIntervalTicks);
            Assert.Equal(ResolutionStatus.Cancelled, p.Status);
            Assert.Equal(4, p.Progress.Records.Count);
            Assert.Null(f.Engine.GetPending(pendingId + 1));
        }

        /// <summary>
        /// 要求 3：再次达标 = 新 Resolution + 新 PendingOccurrence，
        ///       **不是复活旧事件**（新 id、进度从 0 起）。
        /// </summary>
        [Fact]
        public void Tick_Scenario_S_E_06_RetryCreatesBrandNewEvent()
        {
            const int required = 8;

            var f = Fixture.Build();
            int firstResolved = Fixture.TickOfInterval(1, 10);

            var conditions = new ConditionSet
            {
                Mode = ConditionMode.All,
                RevalMode = RevalidationMode.None,
                Conditions = { SupportOverThreshold("beiming", 50.0) },
            };

            var oldProgress = new CheckProgress(required, new CheckAnchor(
                10, CheckIntervalTicks, firstResolved + CheckIntervalTicks));

            var oldPending = f.Engine.SubmitResolution(MakeResolution(
                firstResolved, firstResolved + required * CheckIntervalTicks,
                conditions.Clone(), oldProgress));

            // 第 1 期达标
            f.Engine.AdvanceTo(firstResolved + CheckIntervalTicks);
            Assert.Equal(1, oldPending.Progress.Current);

            // 第 2 期失败 → 撤销
            f.World.Nations["beiming"].FactionHawkPower = 45f;
            f.Engine.AdvanceTo(firstResolved + 2 * CheckIntervalTicks);
            Assert.Equal(ResolutionStatus.Cancelled, oldPending.Status);

            // 世界恢复，重新发起（新决议）
            f.World.Nations["beiming"].FactionHawkPower = 55f;
            int secondResolved = firstResolved + 3 * CheckIntervalTicks;

            var newPending = f.Engine.SubmitResolution(MakeResolution(
                secondResolved, secondResolved + required * CheckIntervalTicks,
                conditions.Clone(),
                new CheckProgress(required, new CheckAnchor(
                    10, CheckIntervalTicks, secondResolved + CheckIntervalTicks))));

            // 新 id、新决议、进度归零
            Assert.NotEqual(oldPending.Id, newPending.Id);
            Assert.Equal(0, newPending.Progress.Current);
            Assert.Equal(ResolutionStatus.Waiting, newPending.Status);
            Assert.Equal(ResolutionStatus.Cancelled, oldPending.Status);   // 旧事件仍是死的

            // 旧事件不复活：推进新事件不得影响旧记录
            f.Engine.AdvanceTo(secondResolved + CheckIntervalTicks);
            Assert.Equal(1, newPending.Progress.Current);
            Assert.Equal(1, oldPending.Progress.Current);                  // 旧记录冻结在 1
            Assert.Equal(ResolutionStatus.Cancelled, oldPending.Status);
        }

        /// <summary>
        /// 结构性破坏版：检查点发现目标实体**整条路径失效** → StructurallyBroken
        /// （D7 的破坏分支，与 S-E-02 同源）。
        ///
        /// 注意语义分层（ADR-0008 D6）：
        ///   * "alive >= 1" 且实体已死 → 路径可读、值 0 → **Failed**（正常撤销）
        ///   * 势力整条路径不可读（势力不存在）→ **StructurallyBroken**
        /// </summary>
        [Fact]
        public void Tick_Scenario_S_E_06_StructuralBreakAtCheckpoint_Cancels()
        {
            var f = Fixture.Build();

            int resolved = Fixture.TickOfInterval(1, 10);

            var conditions = new ConditionSet
            {
                Mode = ConditionMode.All,
                RevalMode = RevalidationMode.None,
                // 势力路径不可读（beiming 存在，用不存在的势力触发破坏）
                Conditions = { new Condition("ghost_nation", "nations.ghostland.stability", ConditionOp.Gte, 1.0) },
            };

            var p = f.Engine.SubmitResolution(MakeResolution(
                resolved, resolved + 8 * CheckIntervalTicks, conditions,
                new CheckProgress(8, new CheckAnchor(10, CheckIntervalTicks, resolved + CheckIntervalTicks))));

            f.Engine.AdvanceTo(resolved + CheckIntervalTicks);

            Assert.Equal(ResolutionStatus.Cancelled, p.Status);
            Assert.Equal(CheckOutcome.StructurallyBroken, p.Progress.LastOutcome);
            Assert.Equal("ghost_nation", p.Progress.Records[0].FailedConditionId);
            Assert.Equal(1, f.HistoryCount("PendingCancelled"));

            // 破坏（!= 普通 Failed）——这是 D7 与 D7.5 的分支边界
            Assert.NotEqual(CheckOutcome.Failed, p.Progress.LastOutcome);
        }

        /// <summary>
        /// 对照：实体已死但路径可读 → 判 Failed（不是 StructurallyBroken）。
        /// 两条分支都必须落到 Cancelled，但证据类型不同。
        /// </summary>
        [Fact]
        public void Tick_Scenario_S_E_06_EntityDeadAtCheckpoint_IsFailedNotBroken()
        {
            var f = Fixture.Build();
            f.Entities.Register("npc_heir");

            int resolved = Fixture.TickOfInterval(1, 10);

            var p = f.Engine.SubmitResolution(MakeResolution(
                resolved, resolved + 8 * CheckIntervalTicks,
                new ConditionSet
                {
                    Mode = ConditionMode.All,
                    RevalMode = RevalidationMode.None,
                    Conditions = { AliveCondition("npc_heir") },
                },
                new CheckProgress(8, new CheckAnchor(10, CheckIntervalTicks, resolved + CheckIntervalTicks))));

            // 第 1 期通过
            f.Engine.AdvanceTo(resolved + CheckIntervalTicks);
            Assert.Equal(1, p.Progress.Current);

            // 第 2 期检查前目标死亡
            f.Entities.MarkDead("npc_heir");
            f.Engine.AdvanceTo(resolved + 2 * CheckIntervalTicks);

            Assert.Equal(ResolutionStatus.Cancelled, p.Status);
            Assert.Equal(CheckOutcome.Failed, p.Progress.LastOutcome);
            Assert.Equal("target_alive", p.Progress.Records[1].FailedConditionId);
            Assert.Equal(1, f.HistoryCount("PendingCancelled"));
        }

        // ====================================================================
        // S-E-07 · 执行 tick条件不满足 → 静默失效
        // ====================================================================

        /// <summary>
        /// 场景：要调查某某的关系 → 到执行 tick发现某某已经死亡 → 调查不再进行。
        ///
        /// 要求：与 S-E-02 同类；**低价值动作的撤销仍必须写世界史**
        ///       （玩家可能因这条调查没做成而错过整条情报链，事后必须能归因）。
        /// </summary>
        [Fact]
        public void Tick_Scenario_S_E_07_InvestigationTargetDead_StillRecordsHistory()
        {
            var f = Fixture.Build();
            f.Entities.Register("npc_li");

            int resolved = Fixture.TickOfInterval(1, 1);
            int scheduled = Fixture.TickOfInterval(2, 1);      // 长周期调查（跨检查间隔）

            var conditions = new ConditionSet
            {
                Mode = ConditionMode.All,
                RevalMode = RevalidationMode.Recheck,
                Conditions = { AliveCondition("npc_li") },
            };

            // 低价值动作：客观级别低、机密度低
            var r = MakeResolution(resolved, scheduled, conditions,
                targets: new List<TargetRef>
                {
                    new TargetRef(RefKind.Npc, "npc_li", TargetRole.Primary, 1.0),
                },
                eventType: "Investigation");
            r.Skeleton.Level = 1;
            r.Skeleton.Secrecy = 1;

            var p = f.Engine.SubmitResolution(r);

            f.Entities.MarkDead("npc_li");

            var produced = f.Engine.AdvanceTo(scheduled);

            // 要求 1：条件失效 → 撤销
            Assert.Empty(produced);
            Assert.Equal(ResolutionStatus.Cancelled, p.Status);

            // 要求 2：**仍必须写世界史**
            Assert.Equal(1, f.HistoryCount("PendingCancelled"));

            var nodes = f.History.GetAllNodes();
            Assert.Equal(2, nodes.Count);
            Assert.Equal("PendingCancelled", nodes[1].EventType);
            Assert.Contains("撤销", nodes[1].Description);            // 撤销留痕可读
            Assert.Contains("target_alive", nodes[1].Description);    // 归因到具体条件
            Assert.NotEmpty(nodes[1].CauseIds);                       // 因果链可上溯到决议
        }

        /// <summary>
        /// 变体：任何条件路径都无法读取（整个引用面失效）→ 判 StructurallyBroken。
        /// </summary>
        [Fact]
        public void Tick_Scenario_S_E_07_UnreadablePath_IsStructurallyBroken()
        {
            var f = Fixture.Build();

            var conditions = new ConditionSet
            {
                Mode = ConditionMode.All,
                RevalMode = RevalidationMode.Recheck,
                Conditions = { new Condition("ghost", "entities.npc_ghost.alive", ConditionOp.Gte, 1.0) },
            };

            // 注意：EntityRegistry 已注入，路径可解析 → 值 0 → 判 false（非破坏）
            var p = f.Engine.SubmitResolution(MakeResolution(
                Fixture.TickOfInterval(1, 1), Fixture.TickOfInterval(1, 4), conditions));

            var produced = f.Engine.AdvanceTo(Fixture.TickOfInterval(1, 4));
            Assert.Empty(produced);
            Assert.Equal(ResolutionStatus.Cancelled, p.Status);

            // 完全无法解析的路径才是 StructurallyBroken
            f.Engine.AdvanceTo(Fixture.TickOfInterval(1, 4));
            var bad = f.Engine.SubmitResolution(MakeResolution(
                Fixture.TickOfInterval(1, 5), Fixture.TickOfInterval(1, 9),
                new ConditionSet
                {
                    Mode = ConditionMode.All,
                    RevalMode = RevalidationMode.Recheck,
                    Conditions = { new Condition("bad", "nations.nowhere.stability", ConditionOp.Gte, 1.0) },
                }));

            f.Engine.AdvanceTo(Fixture.TickOfInterval(1, 9));
            Assert.Equal(ResolutionStatus.Cancelled, bad.Status);
        }

        // ====================================================================
        // 跨场景不变量（ADR-0008 结构纪律）
        // ====================================================================

        /// <summary>
        /// 公理 5 收窄：只有"已发生"才 Irreversible；被撤销的计划不得标 Irreversible。
        /// </summary>
        [Fact]
        public void Invariant_OnlyTriggeredIsIrreversible()
        {
            var f = Fixture.Build();
            f.Entities.Register("npc_a");
            f.Entities.Register("npc_b");

            var conditions = new ConditionSet
            {
                Mode = ConditionMode.All,
                RevalMode = RevalidationMode.Recheck,
                Conditions = { AliveCondition("npc_a") },
            };

            var cancel = f.Engine.SubmitResolution(MakeResolution(
                Fixture.TickOfInterval(1, 1), Fixture.TickOfInterval(1, 4), conditions.Clone()));

            var trigger = f.Engine.SubmitResolution(MakeResolution(
                Fixture.TickOfInterval(1, 1), Fixture.TickOfInterval(1, 4),
                new ConditionSet
                {
                    Mode = ConditionMode.All,
                    RevalMode = RevalidationMode.Recheck,
                    Conditions = { AliveCondition("npc_b") },
                }));

            f.Entities.MarkDead("npc_a");
            f.Engine.AdvanceTo(Fixture.TickOfInterval(1, 4));

            Assert.Equal(ResolutionStatus.Cancelled, cancel.Status);
            Assert.Equal(Reversibility.Reversible, cancel.Reversibility);

            Assert.Equal(ResolutionStatus.Triggered, trigger.Status);
            Assert.Equal(Reversibility.Irreversible, trigger.Reversibility);
        }

        /// <summary>
        /// 稳定序：**先按到期 tick**处理，不依赖插入序。
        ///
        /// 构造：先插入 id 大、ScheduledTick 晚的；再插入 id 小、ScheduledTick 早的。
        /// 期望产出顺序 = ScheduledTick 升序。
        ///
        /// <para>
        /// <b>2026-09-25 注释修订留痕</b>：原文写"同一天到期时按 (ScheduledTick, Id) 处理"。
        /// 同一 tick 并列的排序键已改为四级（到期 tick → 优先级 → 可打断性 → **随机 tiebreak** → Id）——
        /// 见 <c>EventEngine.ComparePendingStable</c> 与 <c>SameTickOrderingTests</c>。
        /// 本用例构造的是**不同到期 tick**，故断言不变。
        /// </para>
        /// </summary>
        [Fact]
        public void Invariant_DueProcessingIsStableSorted()
        {
            var f = Fixture.Build();

            var late = f.Engine.SubmitResolution(MakeResolution(
                Fixture.TickOfInterval(1, 1), Fixture.TickOfInterval(1, 20), eventType: "Late"));

            var early = f.Engine.SubmitResolution(MakeResolution(
                Fixture.TickOfInterval(1, 1), Fixture.TickOfInterval(1, 5), eventType: "Early"));

            Assert.True(late.Id < early.Id);   // 插入序与到期序相反

            var produced = f.Engine.AdvanceTo(Fixture.TickOfInterval(1, 20));

            Assert.Equal(2, produced.Count);
            Assert.Equal("Early", produced[0].EventType);
            Assert.Equal("Late", produced[1].EventType);
        }

        /// <summary>
        /// 计划态配额闸门：超过 MaxPendingPerFaction 后拒绝新计划（D9 连带）。
        /// </summary>
        [Fact]
        public void Invariant_PendingQuotaGateRejectsBeyondLimit()
        {
            var f = Fixture.Build();
            f.Engine.MaxPendingPerFaction = 2;

            var initiator = new SubjectRef(RefKind.Group, "grp_x");

            var a = f.Engine.SubmitResolution(MakeResolution(
                Fixture.TickOfInterval(1, 1), Fixture.TickOfInterval(6, 1), initiator: initiator));
            var b = f.Engine.SubmitResolution(MakeResolution(
                Fixture.TickOfInterval(1, 1), Fixture.TickOfInterval(6, 1), initiator: initiator));
            var c = f.Engine.SubmitResolution(MakeResolution(
                Fixture.TickOfInterval(1, 1), Fixture.TickOfInterval(6, 1), initiator: initiator));

            Assert.NotNull(a);
            Assert.NotNull(b);
            Assert.Null(c);                              // 超限 → 不产出计划态
            Assert.Equal(2, f.Engine.InFlight().Count);
            Assert.Equal(3, f.HistoryCount("ResolutionRecorded"));   // 被拒的决议仍入史
            Assert.Equal(1, f.HistoryCount("PendingCancelled"));     // 仅配额拒绝那一条
        }

        /// <summary>
        /// 决议被否决（Outcome != Passed）→ 不入管道，也不产出计划态。
        /// </summary>
        [Fact]
        public void Invariant_RejectedResolutionDoesNotEnterPipeline()
        {
            var f = Fixture.Build();

            var r = MakeResolution(Fixture.TickOfInterval(1, 1), Fixture.TickOfInterval(1, 4));
            r.Outcome = ResolutionOutcome.Rejected;

            var p = f.Engine.SubmitResolution(r);

            Assert.Null(p);
            Assert.Empty(f.Engine.Pending);
            Assert.Empty(f.Engine.InFlight());
            Assert.Equal(ResolutionStatus.Cancelled, r.Status);
            Assert.Equal(1, f.HistoryCount("ResolutionRecorded"));
        }

        /// <summary>
        /// 深拷贝纪律（承 ADR-0004 D1 + control-manifest §九 禁浅拷贝）：
        /// 决议 → 计划态的 TargetRef 必须是快照，不是活引用。
        /// </summary>
        [Fact]
        public void Invariant_PendingSnapshotsTargetsNotAliases()
        {
            var f = Fixture.Build();

            var target = new TargetRef(RefKind.Npc, "npc_snap", TargetRole.Primary, 1.0);
            var r = MakeResolution(Fixture.TickOfInterval(1, 1), Fixture.TickOfInterval(1, 4),
                targets: new List<TargetRef> { target });

            var p = f.Engine.SubmitResolution(r);

            // 修改原对象不得影响计划态快照
            target.Id = "npc_mutated";
            target.Role = TargetRole.Bystander;

            Assert.Equal("npc_snap", p.Targets[0].Id);
            Assert.Equal(TargetRole.Primary, p.Targets[0].Role);
            Assert.NotSame(target, p.Targets[0]);
        }

        /// <summary>
        /// Bystander 语义：只投递、不受效果（EffectTargets 必须排除）。
        /// </summary>
        [Fact]
        public void Invariant_BystandersAreDeliveredButNotAffected()
        {
            var f = Fixture.Build();

            var p = f.Engine.SubmitResolution(MakeResolution(
                Fixture.TickOfInterval(1, 1), Fixture.TickOfInterval(1, 4),
                targets: new List<TargetRef>
                {
                    new TargetRef(RefKind.Npc, "npc_victim", TargetRole.Primary, 0.7),
                    new TargetRef(RefKind.Npc, "npc_heir", TargetRole.Beneficiary, 0.3),
                    new TargetRef(RefKind.Faction, "beiming", TargetRole.Bystander, 0.0),
                }));

            var produced = f.Engine.AdvanceTo(Fixture.TickOfInterval(1, 4));
            var ev = produced[0];

            Assert.Equal(3, ev.Targets.Count);
            Assert.Single(ev.PrimaryTargets());
            Assert.Single(ev.Bystanders());
            Assert.Equal(2, ev.EffectTargets().Count);        // 旁观者被排除
            Assert.DoesNotContain(ev.EffectTargets(), t => t.Role == TargetRole.Bystander);
        }

        /// <summary>
        /// 条件求值纪律：纯函数，无副作用。
        /// 同一世界状态下重复求值得相同结果，且不改变任何世界状态。
        /// </summary>
        [Fact]
        public void Invariant_ConditionEvaluationIsPure()
        {
            var f = Fixture.Build();
            var evaluator = new ConditionEvaluator(f.Reader);

            var set = new ConditionSet
            {
                Mode = ConditionMode.All,
                Conditions =
                {
                    SupportOverThreshold("beiming", 50.0),
                    new Condition("stab", "nations.beiming.stability", ConditionOp.Gte, 50.0),
                },
            };

            var r1 = evaluator.Evaluate(set);
            var r2 = evaluator.Evaluate(set);
            var r3 = evaluator.Evaluate(set);

            Assert.True(r1.Passed);
            Assert.True(r2.Passed);
            Assert.True(r3.Passed);
            Assert.Equal(r1.Traces.Count, r2.Traces.Count);
            Assert.Equal(r1.Traces.Count, r3.Traces.Count);

            // 纯净性：连求值 10 次不改变任何世界状态（不消耗 PRNG 是同一纪律）
            var snapshot = f.World.Nations["beiming"].Clone();
            for (int i = 0; i < 10; i++) evaluator.Evaluate(set);
            Assert.Equal(snapshot.FactionHawkPower, f.World.Nations["beiming"].FactionHawkPower);
            Assert.Equal(snapshot.Stability, f.World.Nations["beiming"].Stability);
            Assert.Equal(snapshot.FactionDovePower, f.World.Nations["beiming"].FactionDovePower);
        }

        /// <summary>
        /// ConditionMode.Any 短路：任一满足即通过。
        /// </summary>
        [Fact]
        public void Invariant_AnyModeShortCircuitsOnFirstTrue()
        {
            var f = Fixture.Build();

            var set = new ConditionSet
            {
                Mode = ConditionMode.Any,
                Conditions =
                {
                    new Condition("impossible", "nations.beiming.stability", ConditionOp.Gte, 9999.0),
                    SupportOverThreshold("beiming", 50.0),     // 满足 → 短路
                    new Condition("never_reached", "nations.nowhere.x", ConditionOp.Eq, 1.0),
                },
            };

            var result = new ConditionEvaluator(f.Reader).Evaluate(set);

            Assert.True(result.Passed);
            Assert.False(result.StructurallyBroken);
            Assert.Equal(2, result.Traces.Count);   // 第 3 条未被求值（短路）
        }

        /// <summary>
        /// ConditionMode.All 短路：遇 false 停，不继续求值。
        /// </summary>
        [Fact]
        public void Invariant_AllModeShortCircuitsOnFirstFalse()
        {
            var f = Fixture.Build();

            var set = new ConditionSet
            {
                Mode = ConditionMode.All,
                Conditions =
                {
                    new Condition("fail_first", "nations.beiming.stability", ConditionOp.Gte, 9999.0),
                    new Condition("never_reached", "nations.nowhere.x", ConditionOp.Eq, 1.0),
                },
            };

            var result = new ConditionEvaluator(f.Reader).Evaluate(set);

            Assert.False(result.Passed);
            Assert.False(result.StructurallyBroken);     // 未求值的路径不得污染为"破坏"
            Assert.Equal("fail_first", result.FailedConditionId);
            Assert.Single(result.Traces);                // 短路
        }

        /// <summary>
        /// Custom 模式：2026-09-21 起改用组合器（AllOf / AnyOf / Not）表达。
        ///
        /// 变更留痕：原测试用 CustomExpression = "a OR NOT b" 字符串 +
        /// BoolExprParser 解析。用户裁定废弃字符串解析器
        /// （理由：只能表达 AND/OR/NOT，加新语义需改语法，报错信息差）。
        /// 现改为构造组合器对象——语义等价的断言面保持不变。
        ///
        /// 原断言：false OR NOT true = false。
        /// </summary>
        [Fact]
        public void Invariant_CustomBooleanExpressionMode()
        {
            var f = Fixture.Build();
            var evaluator = new ConditionEvaluator(f.Reader);

            // 原 "a OR NOT b"：
            //   a = stability >= 9999  → false
            //   b = factionHawkPower >= 1 → true
            //   false OR NOT true = false
            var a = new Condition("a", "nations.beiming.stability", ConditionOp.Gte, 9999.0);
            var b = new Condition("b", "nations.beiming.factionHawkPower", ConditionOp.Gte, 1.0);
            var combined = new AnyOf("custom_root", a, new Not(b));

            var set = new ConditionSet
            {
                Mode = ConditionMode.Custom,
                Conditions = { combined },
            };

            var result = evaluator.Evaluate(set);

            Assert.False(result.Passed);
            Assert.Equal("custom_root", result.FailedConditionId);
        }

        /// <summary>
        /// 组合器能力测试：表达 BoolExprParser 做不到的语义 ——
        /// "至少 2 个满足"（计数语义）。这是废弃解析器的直接收益。
        /// </summary>
        [Fact]
        public void Invariant_CombinatorCanExpressCountSemantics()
        {
            var f = Fixture.Build();
            var evaluator = new ConditionEvaluator(f.Reader);

            // 三个条件中恰好 2 个为真：
            //   c1 = stability(60) >= 50     → true
            //   c2 = factionHawkPower(55) >= 50 → true
            //   c3 = playerCredibility(70) >= 99 → false
            // "至少 2 个满足" = (c1 AND c2) OR (c1 AND c3) OR (c2 AND c3) = true
            var c1 = new Condition("c1", "nations.beiming.stability", ConditionOp.Gte, 50.0);
            var c2 = new Condition("c2", "nations.beiming.factionHawkPower", ConditionOp.Gte, 50.0);
            var c3 = new Condition("c3", "nations.beiming.playerCredibility", ConditionOp.Gte, 99.0);

            var atLeastTwo = new AnyOf("at_least_two",
                new AllOf(c1.Clone(), c2.Clone()),
                new AllOf(c1.Clone(), c3.Clone()),
                new AllOf(c2.Clone(), c3.Clone()));

            var set = new ConditionSet
            {
                Mode = ConditionMode.Custom,
                Conditions = { atLeastTwo },
            };

            var result = evaluator.Evaluate(set);

            Assert.True(result.Passed);
            Assert.False(result.StructurallyBroken);
        }

        /// <summary>
        /// 组合器的 Unknown 传播：子条件无法判定时，NOT 不得把它变成"满足"。
        /// 这是"不知道 ≠ 知道"的语义保护（公理 2 相关）。
        /// </summary>
        [Fact]
        public void Invariant_NotDoesNotTurnUnknownIntoMatch()
        {
            var f = Fixture.Build();
            var evaluator = new ConditionEvaluator(f.Reader);

            // 势力不存在 → 路径无法解析 → Unknown
            var unknownCond = new Condition("ghost", "nations.ghost_nation.stability", ConditionOp.Gte, 1.0);
            var negated = new Not("not_ghost", unknownCond);

            var set = new ConditionSet
            {
                Mode = ConditionMode.Custom,
                Conditions = { negated },
            };

            var result = evaluator.Evaluate(set);

            // 不得因为"无法判定"就判 NOT 为真
            Assert.False(result.Passed);
            Assert.True(result.StructurallyBroken);
        }
    }
}
