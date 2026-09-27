using System;

namespace ShadowEmpire.Sim
{
    /// <summary>
    /// v0.60.4 模块 4 · §19 第五幕 + §十五 §15.7 接入（2026-09-23 W4-2 立项稿）
    /// </summary>
    public static class HistoryForeshadowLink
    {
        public static string GetHistoricalEvent(int nodeTick)
        {
            switch (nodeTick)
            {
                case 0: return "1911 辛亥革命";
                case 8: return "1919 巴黎和会";
                case 16: return "1927 412 政变";
                case 24: return "1935 长征启动";
                case 32: return "1943 抗战相持";
                case 35: return "1945 抗战胜利";
                default: return "未知节点";
            }
        }
    }
}
