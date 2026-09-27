using System;

namespace ShadowEmpire.Sim
{
    /// <summary>
    /// v0.59.2 模块 2 · 预告窗口 1-2 天（2026-09-23 W4-2 立项稿）
    /// 不许让预告 = 3 天（玩家预见过强）
    /// </summary>
    public static class PreviewWindow
    {
        public const int MinTicks = 1;
        public const int MaxTicks = 2;

        public static bool IsValidWindow(int days)
        {
            return days >= MinTicks && days <= MaxTicks;
        }
    }
}
