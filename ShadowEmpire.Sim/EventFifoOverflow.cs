using System;

namespace ShadowEmpire.Sim
{
    /// <summary>
    /// v0.58.4 模块 4 · FIFO 溢出 4 类降级路径（2026-09-23 W4-2 立项稿 · 公理 3 锁）
    /// 主 → 副 → 隐 → 弃 → 影（异步 30+ tick 反馈）
    /// </summary>
    public static class EventFifoOverflow
    {
        public enum OverflowPath
        {
            MainToSide,      // 主 → 副
            SideToHidden,      // 副 → 隐（情报等级解锁）
            HiddenToDiscarded, // 隐 → 弃
            DiscardedToShadow  // 弃 → 影（v0.55 反馈回路）
        }

        public static OverflowPath Next(OverflowPath current)
        {
            switch (current)
            {
                case OverflowPath.MainToSide: return OverflowPath.SideToHidden;
                case OverflowPath.SideToHidden: return OverflowPath.HiddenToDiscarded;
                case OverflowPath.HiddenToDiscarded: return OverflowPath.DiscardedToShadow;
                default: return OverflowPath.DiscardedToShadow;
            }
        }
    }
}
