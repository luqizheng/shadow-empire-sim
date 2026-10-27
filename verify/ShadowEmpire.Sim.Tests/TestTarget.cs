// TestTarget.cs · ShadowEmpire.Sim.Tests · ITarget 测试桩
//
// 2026-XX 抽象清理：SubjectRef / TargetRef 已删除,所有引用都通过 ITarget。
// 本桩模拟"调用方 NationState 实现 ITarget"的最小形态。

using ShadowEmpire.Sim;

namespace ShadowEmpire.Sim.Tests
{
    public sealed class TestTarget : ITarget
    {
        public string Id { get; set; }

        public TestTarget() { }
        public TestTarget(string id) { Id = id; }

        public override string ToString()
        {
            return "TestTarget(" + (Id ?? "<null>") + ")";
        }
    }
}