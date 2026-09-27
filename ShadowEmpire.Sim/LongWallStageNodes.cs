using System;
using System.Collections.Generic;

namespace ShadowEmpire.Sim
{
    /// <summary>
    /// v0.60.1 模块 1 · 6 阶段节点（2026-09-23 W4-2 立项稿 · §19 第五幕）
    /// 1911 (T0) / 1919 (T8) / 1927 (T16) / 1935 (T24) / 1943 (T32) / 1945 (T35)
    /// </summary>
    public static class LongWallStageNodes
    {
        public static readonly int[] NodeTriggers = { 0, 8, 16, 24, 32, 35 };

        public static bool IsNodeTrigger(int tick)
        {
            foreach (var n in NodeTriggers)
                if (n == tick) return true;
            return false;
        }

        public static int[] GetAllNodes() => NodeTriggers;
    }
}
