using System;

namespace ShadowEmpire.Sim
{
    /// <summary>
    /// v0.56.3 模块 3 · 4 时期案例库（2026-09-23 W4-2 立项稿）
    /// 二次革命 1913 / 护国 1915-16 / 护法 1917-18 / 抗战 1937-45
    /// 反设计锁：案例库 ≠ 任务节点（验证 ≠ 回测）
    /// </summary>
    public static class CaseStudyArchive
    {
        public enum Period
        {
            SecondRevolution = 0,  // 1913
            NationalProtection = 1,  // 1915-16
            ConstitutionProtection = 2,  // 1917-18
            AntiJapaneseWar = 3  // 1937-45
        }

        public struct HistoricalCase
        {
            public Period Period;
            public float EliteResonance;
            public float MassAwakening;
            public bool Success;
        }

        public static HistoricalCase[] GetAllCases()
        {
            return new HistoricalCase[]
            {
                new HistoricalCase { Period = Period.SecondRevolution, EliteResonance = 0.7f, MassAwakening = 0.5f, Success = false },
                new HistoricalCase { Period = Period.NationalProtection, EliteResonance = 0.8f, MassAwakening = 0.5f, Success = true },
                new HistoricalCase { Period = Period.ConstitutionProtection, EliteResonance = 0.5f, MassAwakening = 0.3f, Success = true },
                new HistoricalCase { Period = Period.AntiJapaneseWar, EliteResonance = 0.8f, MassAwakening = 0.8f, Success = true },
            };
        }
    }
}
