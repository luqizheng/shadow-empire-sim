using MonsterV2.SocialSim.Engine;
using MonsterV2.SocialSim.Model;

namespace MonsterV2.SocialSim.Phases;

/// <summary>
/// 阶段 9：Validation —— 每 Tick 强制执行人口守恒与 CA 一致性检查，
/// 任何破坏立即抛异常终止模拟（绝不静默降级）。
/// </summary>
public static class ValidationPhase
{
    public static void Run(SimState state)
    {
        Validators.CheckPopulationConservation(state);
        Validators.CheckCaConsistency(state);
    }
}
