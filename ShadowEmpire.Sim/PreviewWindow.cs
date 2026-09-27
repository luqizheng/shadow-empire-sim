using System;

namespace ShadowEmpire.Sim
{
    /// <summary>
    /// v0.59.2 模块 2 · 预告窗口 1-2 tick（2026-09-23 W4-2 立项稿）
    /// 不许让预告 = 3 tick（玩家预见过强）
    /// </summary>
    public static class PreviewWindow
    {
        public const int MinTicks = 1;
        public const int MaxTicks = 2;

        public static bool IsValidWindow(int ticks)
        {
            return ticks >= MinTicks && ticks <= MaxTicks;
        }
    }
}
