using System;

namespace ShadowEmpire.Sim
{
    /// <summary>
    /// v0.57.2 模块 2 · 分项分解 4 类（民/经/军/情）（2026-09-23 W4-2 立项稿）
    /// </summary>
    public static class RippleDecomposition
    {
        public enum Dimension
        {
            PublicOpinion = 0,  // 民
            Economy = 1,  // 经
            Military = 2,  // 军
            Intelligence = 3  // 情
        }

        public static float TotalRippleByDimension(float[] dimensionRipples)
        {
            float sum = 0f;
            foreach (var r in dimensionRipples) sum += r * r;
            return (float)Math.Sqrt(sum);
        }
    }
}
