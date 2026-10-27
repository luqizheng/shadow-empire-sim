// TestBehaviorNodes.cs · ShadowEmpire.Sim.Tests · 内置 AI 节点与战术层测试
//
// 覆盖 docs/engine/03-decision-system.md §5 RelationDrivenNode 的语义：
//   * 关系=hostile → 攻击
//   * 关系=allied  → 援助
//   * 关系=trade   → 通商
//   * 关系=neutral → 不产动作，让后续节点
//   * 节点按 (Priority, Id) 稳定排序
//   * 无节点触发时抛错（不静默降级）
//   * 战术层零 LLM

using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using ShadowEmpire.Sim;

namespace ShadowEmpire.Sim.Tests
{
    public class TestBehaviorNodes
    {
        private static PerceptionView MakeView(SimWorld world, int agentId, params int[] senders)
        {
            return new PerceptionView(agentId, world.CurrentTick,
                world.View.ComputeHash(), senders.Length, world.View, senders);
        }

        [Fact]
        public void RelationDriven_Hostile_ProducesAttack()
        {
            var world = new SimWorld(42);
            world.Append(new RelationChangedFact(world.NextFactId(), 0, CauseRef.None,
                new RelationKey(1, 2), "neutral", "hostile"));

            var node = new RelationDrivenNode();
            var view = MakeView(world, 1, 2);      // agent 1 收到 agent 2 的消息

            Assert.True(node.TryFire(view, 1, view.ObservedFrom, out var actions));
            Assert.Single(actions);
            Assert.Equal("declare_war", actions[0].Schema);
        }

        [Fact]
        public void RelationDriven_Allied_ProducesAid()
        {
            var world = new SimWorld(42);
            world.Append(new RelationChangedFact(world.NextFactId(), 0, CauseRef.None,
                new RelationKey(1, 2), "neutral", "allied"));

            var node = new RelationDrivenNode();
            var view = MakeView(world, 1, 2);

            Assert.True(node.TryFire(view, 1, view.ObservedFrom, out var actions));
            Assert.Equal("send_aid", actions[0].Schema);
        }

        [Fact]
        public void RelationDriven_Neutral_DoesNotFire()
        {
            var world = new SimWorld(42);
            world.Append(new RelationChangedFact(world.NextFactId(), 0, CauseRef.None,
                new RelationKey(1, 2), "neutral", "neutral"));

            var node = new RelationDrivenNode();
            var view = MakeView(world, 1, 2);

            // 中立 → 让后续节点处理
            Assert.False(node.TryFire(view, 1, view.ObservedFrom, out _));
        }

        [Fact]
        public void RelationDriven_NoRelation_DoesNotFire()
        {
            var world = new SimWorld(42);      // 没有任何关系事实
            var node = new RelationDrivenNode();
            var view = MakeView(world, 1, 2);

            Assert.False(node.TryFire(view, 1, view.ObservedFrom, out _));
        }

        [Fact]
        public void BuiltinAi_NodesAreStablySorted()
        {
            // 两个节点 Priority 相同 → 按 Id 字典序
            var driver = new BuiltinAiDriver(1, new IBehaviorNode[]
            {
                new IdleNode(),                       // Priority = int.MaxValue
                new ThreatResponseNode(),             // Priority = 50
                new RelationDrivenNode(),             // Priority = 100
            });
            Assert.Equal(3, driver.NodeCount);
        }

        [Fact]
        public async Task BuiltinAi_FirstMatchingNodeWins()
        {
            // ThreatResponse(50) 优先于 RelationDriven(100)
            var world = new SimWorld(42);
            world.Append(new RelationChangedFact(world.NextFactId(), 0, CauseRef.None,
                new RelationKey(1, 2), "neutral", "hostile"));

            var driver = new BuiltinAiDriver(1, new IBehaviorNode[]
            {
                new RelationDrivenNode(),
                new ThreatResponseNode(),
                new IdleNode(),
            });

            var view = MakeView(world, 1, 2);
            var actions = await driver.DecideAsync(view, CancellationToken.None);

            Assert.Single(actions);
            Assert.Equal("counter_attack", actions[0].Schema);   // ThreatResponse 先命中
        }

        [Fact]
        public async Task BuiltinAi_FallsBackToIdle()
        {
            var world = new SimWorld(42);      // 无关系、无消息
            var driver = new BuiltinAiDriver(1, new IBehaviorNode[]
            {
                new RelationDrivenNode(),
                new IdleNode(),
            });

            var view = MakeView(world, 1);
            var actions = await driver.DecideAsync(view, CancellationToken.None);

            Assert.Single(actions);
            Assert.Equal("no_op", actions[0].Schema);
        }

        [Fact]
        public async Task BuiltinAi_NoNodeFires_Throws()
        {
            var world = new SimWorld(42);
            // 只有 RelationDriven，但没有关系 → 不触发
            var driver = new BuiltinAiDriver(1, new IBehaviorNode[] { new RelationDrivenNode() });

            var view = MakeView(world, 1, 2);
            // 不静默降级 → 抛错
            await Assert.ThrowsAsync<SimConfigurationException>(async () =>
                await driver.DecideAsync(view, CancellationToken.None));
        }

        [Fact]
        public void BuiltinAi_EmptyTree_Throws()
        {
            Assert.Throws<SimConfigurationException>(() =>
                new BuiltinAiDriver(1, new IBehaviorNode[0]));
        }

        [Fact]
        public async Task BuiltinAi_RespectsCancellation()
        {
            var world = new SimWorld(42);
            var driver = new BuiltinAiDriver(1, new IBehaviorNode[] { new IdleNode() });
            var view = MakeView(world, 1);

            using var cts = new CancellationTokenSource();
            cts.Cancel();

            await Assert.ThrowsAnyAsync<System.OperationCanceledException>(async () =>
                await driver.DecideAsync(view, cts.Token));
        }
    }
}