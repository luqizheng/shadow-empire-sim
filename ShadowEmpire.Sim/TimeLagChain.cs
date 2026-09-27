using System;

namespace ShadowEmpire.Sim
{
    /// <summary>
    /// v0.54.6 模块 6 · 时滞链认知 3 / 经济 2 / 政治 1（合计 6 · tick 计；D4-B 拍板）
    ///
    /// <para>
    /// <b>越界说明</b>：公共 API 仍以 <c>Months</c> 命名（<c>CognitionLagMonths</c> /
    /// <c>EconomyLagMonths</c> / <c>PoliticalLagMonths</c> / <c>TotalLagMonths</c> /
    /// <c>LagMonths(...)</c>），tick 化需与 policy 迁移同批裁定；本类暂不改名、不改数值。
    /// </para>
    /// </summary>
    public static class TimeLagChain
    {
        public const int CognitionLagMonths = 3;
        public const int EconomyLagMonths = 2;
        public const int PoliticalLagMonths = 1;
        public const int TotalLagMonths = 6;

        public static int LagMonths(Stage stage)
        {
            switch (stage)
            {
                case Stage.Cognition: return CognitionLagMonths;
                case Stage.Economy: return EconomyLagMonths;
                case Stage.Political: return PoliticalLagMonths;
                default: return 0;
            }
        }

        public enum Stage { Cognition, Economy, Political }

        public static float Decay(float value, float months)
        {
            if (months < PoliticalLagMonths) return value;  // 反设计：时滞 ≥ 0
            return value * (float)Math.Exp(-months / TotalLagMonths);
        }
    }
}
