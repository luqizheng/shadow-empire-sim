using System;

namespace ShadowEmpire.Sim
{
    /// <summary>
    /// v0.55.2 模块 2 · 利益（2026-09-23 W4-2 立项稿）
    /// §16.4.2 家族利益 4 维 E/P/S/C
    /// E (Economic) · P (Political) · S (Security) · C (Continuity)
    /// </summary>
    public static class InterestVector
    {
        public enum Dimension
        {
            Economic = 0,  // E
            Continuity = 3,
            Political = 1,  // P
            Security = 2   // S
        }

        // Interest = (E, P, S, C) · 4 维 ∈ [0, 1]
        public struct Vector
        {
            public float E;
            public float P;
            public float S;
            public float C;

            public Vector(float e, float p, float s, float c) { E = e; P = p; S = s; C = c; }

            public float Magnitude()
            {
                return (float)Math.Sqrt(E * E + P * P + S * S + C * C);
            }
        }

        public static float InterestCorrelation(Vector a, Vector b)
        {
            // 余弦相似度 = (a·b) / (|a| × |b|) · 表示利益关联度
            float dot = a.E * b.E + a.P * b.P + a.S * b.S + a.C * b.C;
            float m1 = a.Magnitude();
            float m2 = b.Magnitude();
            if (m1 <= 0f || m2 <= 0f) return 0f;
            return dot / (m1 * m2);
        }
    }
}
