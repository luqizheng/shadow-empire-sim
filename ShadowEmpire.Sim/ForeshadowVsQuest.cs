using System;

namespace ShadowEmpire.Sim
{
    /// <summary>
    /// v0.60.3 模块 3 · 伏笔 ≠ 任务（2026-09-23 W4-2 立项稿 · 公理 8 锁）
    /// 玩家可选择性 · 不干预按历史走向
    /// </summary>
    public static class ForeshadowVsQuest
    {
        public enum PlayerChoice { Intervene, NotIntervene }

        public static bool IsValidChoice(PlayerChoice choice)
        {
            return choice == PlayerChoice.Intervene || choice == PlayerChoice.NotIntervene;
        }

        public static bool IsHistoryDefault(PlayerChoice choice)
        {
            return choice == PlayerChoice.NotIntervene;
        }
    }
}
