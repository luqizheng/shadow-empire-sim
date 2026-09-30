// TestWorldStateSystem.cs · ShadowEmpire.Sim.Tests · 世界状态与因果链测试
//
// 覆盖 docs/engine/04-truth-world-state-system.md 的全部不变量：
//   * 重复 FactId 报错
//   * 写过去 tick 报错
//   * 因果链断裂报错
//   * view 缓存只在 Advance 清
//   * 朝会期间 view 冻结
//   * 关系投影正确
//   * 因果链可回溯

using Xunit;
using ShadowEmpire.Sim;

namespace ShadowEmpire.Sim.Tests
{
    public class TestWorldStateSystem
    {
        [Fact]
        public void Append_WritesFact()
        {
            var world = new SimWorld(42);
            var id = world.NextFactId();
            world.Append(new RelationChangedFact(id, 0, CauseRef.None,
                new RelationKey(1, 2), "neutral", "hostile"));

            Assert.Equal(1, world.FactCount);
        }

        [Fact]
        public void Append_DuplicateId_Throws()
        {
            var world = new SimWorld(42);
            var id = world.NextFactId();
            var fact = new RelationChangedFact(id, 0, CauseRef.None,
                new RelationKey(1, 2), "neutral", "hostile");

            world.Append(fact);
            Assert.Throws<SimConfigurationException>(() => world.Append(fact));
        }

        [Fact]
        public void Append_PastTick_Throws()
        {
            var world = new SimWorld(42);
            world.Advance();
            world.Advance();     // CurrentTick = 2

            var id = world.NextFactId();
            var past = new RelationChangedFact(id, 0, CauseRef.None,
                new RelationKey(1, 2), "neutral", "hostile");

            Assert.Throws<SimConfigurationException>(() => world.Append(past));
        }

        [Fact]
        public void Append_BrokenCausality_Throws()
        {
            var world = new SimWorld(42);
            var id = world.NextFactId();
            var ghost = new RelationChangedFact(id, 0, CauseRef.FromFact(new FactId(0xDEAD)),
                new RelationKey(1, 2), "neutral", "hostile");

            Assert.Throws<CausalityViolationException>(() => world.Append(ghost));
        }

        [Fact]
        public void Relation_ProjectsFromFacts()
        {
            var world = new SimWorld(42);
            world.Append(new RelationChangedFact(world.NextFactId(), 0, CauseRef.None,
                new RelationKey(1, 2), "neutral", "hostile"));

            var view = world.View;
            var rel = view.Relation(1, 2);
            Assert.NotNull(rel);
            Assert.Equal("hostile", rel.Kind);
            // 对称
            Assert.Equal("hostile", view.Relation(2, 1).Kind);
            // 无关主体
            Assert.Null(view.Relation(1, 3));
        }

        [Fact]
        public void Relation_LastWriteWins()
        {
            var world = new SimWorld(42);
            world.Append(new RelationChangedFact(world.NextFactId(), 0, CauseRef.None,
                new RelationKey(1, 2), "neutral", "hostile"));
            world.Append(new RelationChangedFact(world.NextFactId(), 0, CauseRef.None,
                new RelationKey(1, 2), "hostile", "allied"));

            Assert.Equal("allied", world.View.Relation(1, 2).Kind);
        }

        [Fact]
        public void View_Cached_UntilAdvance()
        {
            var world = new SimWorld(42);
            var v1 = world.View;
            var v2 = world.View;
            Assert.Same(v1, v2);       // 同 tick 缓存

            world.Advance();
            var v3 = world.View;
            Assert.NotSame(v2, v3);    // 推进后重算
        }

        [Fact]
        public void View_NotRecomputed_OnAppend()
        {
            var world = new SimWorld(42);
            var v1 = world.View;

            // 追加事实后 view 仍是同一个对象（Append 不触发重算）
            world.Append(new RelationChangedFact(world.NextFactId(), 0, CauseRef.None,
                new RelationKey(1, 2), "neutral", "hostile"));
            Assert.Same(v1, world.View);

            // 推进后才看到新事实
            world.Advance();
            Assert.Equal("hostile", world.View.Relation(1, 2).Kind);
        }

        [Fact]
        public void CouncilFreeze_ViewIsStable()
        {
            var world = new SimWorld(42);
            world.Append(new RelationChangedFact(world.NextFactId(), 0, CauseRef.None,
                new RelationKey(1, 2), "neutral", "neutral"));

            // 朝会开始：拍快照并冻结
            world.SnapshotForCouncil();
            Assert.True(world.IsCouncilFrozen);
            var frozenHash = world.View.ComputeHash();
            Assert.Equal("neutral", world.View.Relation(1, 2).Kind);

            // 朝会期间追加事实（AI 决策落地）—— view 内容不变
            world.Append(new RelationChangedFact(world.NextFactId(), 0, CauseRef.None,
                new RelationKey(1, 2), "neutral", "hostile"));
            Assert.True(world.IsCouncilFrozen);
            Assert.Equal(frozenHash, world.View.ComputeHash());
            Assert.Equal("neutral", world.View.Relation(1, 2).Kind);

            // 朝会结束 + 推进 → 新状态可见
            world.EndCouncil();
            world.Advance();
            Assert.False(world.IsCouncilFrozen);
            Assert.Equal("hostile", world.View.Relation(1, 2).Kind);
        }

        [Fact]
        public void CausalChain_TracesBackToRoot()
        {
            var world = new SimWorld(42);

            // 根因
            var rootId = world.NextFactId();
            world.Append(new RelationChangedFact(rootId, 0, CauseRef.None,
                new RelationKey(1, 2), "neutral", "hostile"));

            // 派生事实
            var childId = world.NextFactId();
            world.Append(new StateChangedFact(childId, 0, CauseRef.FromFact(rootId),
                "agents.1.army", MutationOp.Add, PayloadRef.Empty("num.v1")));

            var chain = world.CausalChain;
            var traced = chain.TraceBack(childId);

            Assert.Equal(2, traced.Count);
            Assert.Equal(childId, traced[0].Id);
            Assert.Equal(rootId, traced[1].Id);
            Assert.True(chain.IsComplete(childId));
        }

        [Fact]
        public void ViewHash_Stable_ForSameContent()
        {
            var w1 = new SimWorld(42);
            w1.Append(new RelationChangedFact(w1.NextFactId(), 0, CauseRef.None,
                new RelationKey(1, 2), "neutral", "hostile"));

            var w2 = new SimWorld(42);
            w2.Append(new RelationChangedFact(w2.NextFactId(), 0, CauseRef.None,
                new RelationKey(3, 4), "neutral", "hostile"));

            // 内容结构不同（主体对不同）→ 哈希可能不同；但同一内容必同哈希
            var w3 = new SimWorld(42);
            w3.Append(new RelationChangedFact(w3.NextFactId(), 0, CauseRef.None,
                new RelationKey(1, 2), "neutral", "hostile"));

            Assert.Equal(w1.View.ComputeHash(), w3.View.ComputeHash());
        }

        [Fact]
        public void AgentField_Projects()
        {
            var world = new SimWorld(42);
            world.Append(new AgentSelfStateChangedFact(world.NextFactId(), 0, CauseRef.None,
                5, "StrategicPlan", new PayloadRef("plan.v1", 42, 128)));

            var f = world.View.AgentField(5, "StrategicPlan");
            Assert.Equal("plan.v1", f.Schema);
            Assert.Equal(42, f.ContentId);
            Assert.Null(world.View.AgentField(5, "NotExist").Schema);
        }

        // -----------------------------------------------------------------
        // 视图哈希的覆盖范围
        //
        // 回归背景：ComputeHash 的注释声称 "FNV-1a over 关系集合与主体字段"，
        // 实现却**只读 _relations**。viewHash 同时是 TickScopedViewCache 的键
        // 与 DecisionCacheKey / DisposableTargetProfileCache 的失效依据，
        // 于是「主体间只落地私有字段事实」不改变哈希
        // ⇒ DisposableTargetProfileCache 声称的"世界变了就抛错、否则主体间互相偷看"
        // 护栏静默失效，后续主体拿到过期画像。
        //
        // 下面两条都刻意**保持 tick 与关系不变**，唯一变量是主体私有字段 ——
        // 否则 At 混入哈希会让用例"恒真"，测不出东西。
        // -----------------------------------------------------------------

        [Fact]
        public void ViewHash_ChangesWhenOnlyAgentFieldsChange()
        {
            var world = new SimWorld(42);
            world.Append(new RelationChangedFact(world.NextFactId(), 0, CauseRef.None,
                new RelationKey(1, 2), "neutral", "hostile"));
            world.InvalidateView();
            var before = world.View.ComputeHash();

            world.Append(new AgentSelfStateChangedFact(world.NextFactId(), 0,
                CauseRef.None, 1, "alpha", PayloadRef.Empty("num.v1")));
            world.InvalidateView();

            Assert.NotEqual(before, world.View.ComputeHash());
        }

        [Fact]
        public void ViewHash_ChangesWhenAgentFieldValueChanges()
        {
            var world = new SimWorld(42);
            world.Append(new AgentSelfStateChangedFact(world.NextFactId(), 0,
                CauseRef.None, 1, "alpha", PayloadRef.Empty("num.v1")));
            world.InvalidateView();
            var before = world.View.ComputeHash();

            // 同 subject、同字段名、**同 tick** —— 只有取值变了
            world.Append(new AgentSelfStateChangedFact(world.NextFactId(), 0,
                CauseRef.None, 1, "alpha", new PayloadRef("num.v1", 77, 4)));
            world.InvalidateView();

            Assert.NotEqual(before, world.View.ComputeHash());
        }

        [Fact]
        public void ViewHash_IgnoresAgentFieldInsertionOrder()
        {
            // 稳定排序纪律（硬约束 6）：同一内容按不同顺序追加 → 同一哈希。
            // 新增的主体字段段若漏排序，这里立刻失败。
            var a = new SimWorld(42);
            a.Append(new AgentSelfStateChangedFact(a.NextFactId(), 0, CauseRef.None,
                1, "beta", PayloadRef.Empty("num.v1")));
            a.Append(new AgentSelfStateChangedFact(a.NextFactId(), 0, CauseRef.None,
                1, "alpha", PayloadRef.Empty("num.v1")));
            a.Append(new AgentSelfStateChangedFact(a.NextFactId(), 0, CauseRef.None,
                2, "gamma", PayloadRef.Empty("num.v1")));
            a.InvalidateView();

            var b = new SimWorld(42);
            b.Append(new AgentSelfStateChangedFact(b.NextFactId(), 0, CauseRef.None,
                2, "gamma", PayloadRef.Empty("num.v1")));
            b.Append(new AgentSelfStateChangedFact(b.NextFactId(), 0, CauseRef.None,
                1, "alpha", PayloadRef.Empty("num.v1")));
            b.Append(new AgentSelfStateChangedFact(b.NextFactId(), 0, CauseRef.None,
                1, "beta", PayloadRef.Empty("num.v1")));
            b.InvalidateView();

            Assert.Equal(a.View.ComputeHash(), b.View.ComputeHash());
        }
    }
}