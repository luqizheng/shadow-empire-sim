using System;

namespace ShadowEmpire.Sim
{
    /// <summary>
    /// v0.55.3 模块 3 · 结构（2026-09-23 W4-2 立项稿）
    /// §16.2 5 轴 A1-A5
    /// A1 外压 · A2 土基 · A3 央地 · A4 铸道 · A5 组织
    /// ∈ [-3, +3] · 5 维
    /// </summary>
    public static class StructureVector
    {
        public enum Axis
        {
            ExternalPressure = 0,  // A1
            LandBase = 1,           // A2
            CentralLocal = 2,       // A3
            Industrialization = 3,  // A4
            Organization = 4        // A5
        }

        public struct Vector
        {
            public float A1;
            public float A2;
            public float A3;
            public float A4;
            public float A5;

            public Vector(float a1, float a2, float a3, float a4, float a5)
            {
                A1 = a1; A2 = a2; A3 = a3; A4 = a4; A5 = a5;
            }

            public float Magnitude()
            {
                return (float)Math.Sqrt(A1*A1 + A2*A2 + A3*A3 + A4*A4 + A5*A5);
            }
        }

        public static float Clamp(float value) => Math.Max(-3f, Math.Min(3f, value));

        public static Vector ClampAll(Vector v)
        {
            return new Vector(Clamp(v.A1), Clamp(v.A2), Clamp(v.A3), Clamp(v.A4), Clamp(v.A5));
        }
    }
}
