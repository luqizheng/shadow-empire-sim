// TestWorldState.cs · ShadowEmpire.Sim.Tests · WorldState 测试实现。
//
// 2026-XX 抽象清理：引擎侧 WorldState 改为 abstract 基类（仅含 Seed / CurrentTick /
// GetNation 三个契约成员）。本类提供测试夹具用的最小实现，模拟宿主层
// WorldState（如 Nirvana.Server.SimRuntime 构造的 GameWorldState）。
//
// 重点：
//   * 不在引擎内 —— 这正是抽象清理后引擎应有的状态
//   * 字典容器、序列化等具体策略由宿主决定，测试只关心机制协议

using System.Collections.Generic;
using ShadowEmpire.Sim;

namespace ShadowEmpire.Sim.Tests
{
    public sealed class TestWorldState : WorldState
    {
        private readonly Dictionary<string, object> _nations = new Dictionary<string, object>();
        private readonly int _seed;

        public TestWorldState(int seed = 42)
        {
            _seed = seed;
            CurrentTick = 0;
        }

        public override int Seed => _seed;
        public override int CurrentTick { get; set; }

        public Dictionary<string, object> Nations => _nations;

        public override object GetNation(string nationId)
        {
            if (string.IsNullOrEmpty(nationId)) return null;
            return _nations.TryGetValue(nationId, out var n) ? n : null;
        }
    }
}