// TestAgentRegistry.cs · ShadowEmpire.Sim.Tests · AgentRegistry 性能护栏测试
//
// 验证：
//   * LlmCapable=true 数量 ≤ MaxLlmCapableAgents (默认 50)
//   * 超限抛 SimConfigurationException
//   * LlmCandidates() 按 id 升序
//   * 玩家主体即使 LlmCapable=true 也不进候选集

using System.Collections.Generic;
using Xunit;
using ShadowEmpire.Sim;

namespace ShadowEmpire.Sim.Tests
{
    public class TestAgentRegistry
    {
        // 测试桩:实现 IAgent + ILlmCapableAgent
        private sealed class StubAgent : IAgent, ILlmCapableAgent
        {
            public int Id { get; set; }
            public BehaviorCatalog Catalog { get; } = new BehaviorCatalog();
            public SimRNG RngStream { get; } = new SimRNG(42, "test");
            public bool LlmCapable { get; set; }
            public bool IsPlayer { get; set; }
            public void OnPerception(PerceptionEvent evt) { }
            public void TickIntent(int tick) { }
        }

        [Fact]
        public void Registry_RejectsTooManyLlmCapableAgents()
        {
            var agents = new List<IAgent>();
            for (int i = 0; i < 51; i++)
                agents.Add(new StubAgent { Id = i, LlmCapable = true });

            var ex = Assert.Throws<SimConfigurationException>(() =>
                new AgentRegistry(agents, new DefaultSimLoopConfig()));

            Assert.Contains("Too many LLM-capable agents", ex.Message);
        }

        [Fact]
        public void Registry_AcceptsUnderLimit()
        {
            var agents = new List<IAgent>();
            for (int i = 0; i < 20; i++)
                agents.Add(new StubAgent { Id = i, LlmCapable = true });

            var reg = new AgentRegistry(agents, new DefaultSimLoopConfig());
            Assert.Equal(20, reg.LlmCapableCount);
        }

        [Fact]
        public void Registry_ExcludesPlayersFromLlmCandidates()
        {
            var agents = new List<IAgent>
            {
                new StubAgent { Id = 1, LlmCapable = true, IsPlayer = true },   // 玩家
                new StubAgent { Id = 2, LlmCapable = true, IsPlayer = false },  // AI
                new StubAgent { Id = 3, LlmCapable = false }                     // 普通
            };

            var reg = new AgentRegistry(agents, new DefaultSimLoopConfig());
            Assert.Equal(1, reg.LlmCapableCount);  // 玩家被排除
            Assert.Equal(2, reg.Get(2).Id);
        }

        [Fact]
        public void Registry_LlmCandidates_AreSortedById()
        {
            var agents = new List<IAgent>
            {
                new StubAgent { Id = 50, LlmCapable = true },
                new StubAgent { Id = 10, LlmCapable = true },
                new StubAgent { Id = 30, LlmCapable = true }
            };

            var reg = new AgentRegistry(agents, new DefaultSimLoopConfig());
            var cands = reg.LlmCandidates();
            Assert.Equal(3, cands.Count);
            Assert.Equal(10, cands[0].Id);
            Assert.Equal(30, cands[1].Id);
            Assert.Equal(50, cands[2].Id);
        }

        [Fact]
        public void Registry_DuplicateIds_Throw()
        {
            var agents = new List<IAgent>
            {
                new StubAgent { Id = 1 },
                new StubAgent { Id = 1 }  // 重复
            };

            Assert.Throws<SimConfigurationException>(() =>
                new AgentRegistry(agents, new DefaultSimLoopConfig()));
        }
    }
}