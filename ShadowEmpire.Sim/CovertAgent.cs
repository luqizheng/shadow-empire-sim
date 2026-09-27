using System;

namespace ShadowEmpire.Sim
{
    /// <summary>
    /// D11 暗援代理人 · 集团前哨模型（2026-09-23 · §5.3 五处对接之一）
    ///
    /// <para>
    /// §6.1 / §5.7 暗援代理人 - 集团前哨
    ///   暗援 = 外部势力在本派系内的"前哨节点"
    ///   玩家可识别代理人的代理网络（Lv.4+）但不直接看到外部势力
    /// </para>
    /// </summary>
    public static class CovertAgent
    {
        public const int MaxAgentsPerFaction = 3;  // 每派系最多 3 个暗援代理人

        /// <summary>暗援代理人状态。</summary>
        public enum AgentStatus
        {
            /// <summary>潜伏（玩家不可见）。</summary>
            Latent = 0,

            /// <summary>半暴露（Lv.2+ 可见）。</summary>
            SemiExposed = 1,

            /// <summary>暴露（Lv.4+ 可见）。</summary>
            Exposed = 2,

            /// <summary>撤离（被识破）。</summary>
            Withdrawn = 3,
        }

        /// <summary>
        /// 暗援代理人（POCO）。
        /// </summary>
        public sealed class Agent
        {
            public string Id { get; set; }
            public string CoverFaction { get; set; }  // 伪装派系
            public string TrueAllegiance { get; set; }  // 真实归属
            public AgentStatus Status { get; set; }
            public float CovertSkill { get; set; }  // 暗援技能 0-1
        }

        /// <summary>
        /// 暗援代理人识别阈值（Q3 集团识别 UI 可见性）。
        /// </summary>
        public static GroupStance.VisibilityLayer AgentVisibility(
            AgentStatus status,
            int playerIntelLevel)
        {
            switch (status)
            {
                case AgentStatus.Latent:
                    return playerIntelLevel >= 4
                        ? GroupStance.VisibilityLayer.Detailed
                        : GroupStance.VisibilityLayer.Hidden;
                case AgentStatus.SemiExposed:
                    return playerIntelLevel >= 2
                        ? GroupStance.VisibilityLayer.Rough
                        : GroupStance.VisibilityLayer.Hidden;
                case AgentStatus.Exposed:
                    return GroupStance.VisibilityLayer.Complete;
                case AgentStatus.Withdrawn:
                    return GroupStance.VisibilityLayer.LabelOnly;
                default:
                    return GroupStance.VisibilityLayer.Hidden;
            }
        }
    }
}
