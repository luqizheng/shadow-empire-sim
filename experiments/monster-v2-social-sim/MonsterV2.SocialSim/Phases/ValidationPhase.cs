using MonsterV2.SocialSim.Engine;
using MonsterV2.SocialSim.Model;

namespace MonsterV2.SocialSim.Phases;

/// <summary>
/// 阶段 9：Validation —— 每 Tick 强制执行守恒与一致性检查（总人口/阶层/子组/谱系、
/// CA 来源账、组织者一致性），任何破坏立即抛异常终止模拟（绝不静默降级）。
/// </summary>
public static class ValidationPhase
{
    public static void Run(SimState state)
    {
        Validators.CheckPopulationConservation(state);
        Validators.CheckCaConsistency(state);
        Validators.CheckOrganizerConsistency(state);
    }
}
