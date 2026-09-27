// TestTargetStates.cs · ShadowEmpire.Sim.Tests · 共用测试替身
//
// 引擎侧只定义 ITargetStateProvider 契约、不提供实现（承 IImpactResolver 同款纪律），
// 故测试需要自己的替身。本文件提供两个最小样本。

using System.Collections.Generic;
using ShadowEmpire.Sim;

namespace ShadowEmpire.Sim.Tests
{
    /// <summary>所有目标一律有效（用于不关心目标门的既有场景回归）。</summary>
    internal sealed class AlwaysValidTargets : ITargetStateProvider
    {
        public RetractionTrigger EvaluateTarget(TargetRef target)
        {
            return RetractionTrigger.None;
        }
    }

    /// <summary>
    /// 按目标 id 返回指定触发（用于 S-E-11 / ADR-0019 场景）：
    /// 命中 <c>triggers</c> 的目标返回对应触发，其余一律有效。
    /// </summary>
    internal sealed class ScriptedTargetStates : ITargetStateProvider
    {
        private readonly Dictionary<string, RetractionTrigger> _triggers;

        public int Calls;

        public ScriptedTargetStates(Dictionary<string, RetractionTrigger> triggers)
        {
            _triggers = triggers ?? new Dictionary<string, RetractionTrigger>();
        }

        public RetractionTrigger EvaluateTarget(TargetRef target)
        {
            Calls++;
            if (target == null || target.Id == null) return RetractionTrigger.None;

            RetractionTrigger trigger;
            return _triggers.TryGetValue(target.Id, out trigger)
                ? trigger
                : RetractionTrigger.None;
        }
    }
}
