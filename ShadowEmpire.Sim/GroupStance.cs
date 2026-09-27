using System;

namespace ShadowEmpire.Sim
{
    /// <summary>
    /// D11 集团姿态系统（2026-09-23 §14 评审单 Q3-A + Q6-A 拍板）
    ///
    /// <para>
    /// Q3-A 拍板：集团识别 UI 可见性分层 = 5 层（Lv.0/Lv.1/Lv.2/Lv.3/Lv.4+/Lv.5）
    /// Q6-A 拍板：集团姿态 clamp = [-100, +100]
    /// </para>
    /// </summary>
    public static class GroupStance
    {
        public const float ClampMin = -100f;
        public const float ClampMax = 100f;

        /// <summary>集团识别可见性分层（Q3-A · 5 层）。</summary>
        public enum VisibilityLayer
        {
            /// <summary>Lv.0 - 完全不可见（公理 3 边界）。</summary>
            Hidden = 0,

            /// <summary>Lv.1 - 仅标签可见。</summary>
            LabelOnly = 1,

            /// <summary>Lv.2 - 倾向可见（粗略）。</summary>
            Rough = 2,

            /// <summary>Lv.3 - 数值可见（粗略值）。</summary>
            Coarse = 3,

            /// <summary>Lv.4+ - 详细可见（含派生字段）。</summary>
            Detailed = 4,

            /// <summary>Lv.5 - 完整可见（全部字段）。</summary>
            Complete = 5,
        }

        /// <summary>集团姿态类型（与离心度 / 5 轴正交）。</summary>
        public enum StanceType
        {
            /// <summary>支持中枢（aligned with central）。</summary>
            ProCentral = 0,

            /// <summary>中立（swing）。</summary>
            Neutral = 1,

            /// <summary>离心（prone to split）。</summary>
            ProneToSplit = 2,
        }

        /// <summary>集团姿态值（[-100, +100]）。</summary>
        public sealed class StanceValue
        {
            public float Value { get; set; }
            public StanceType Type { get; set; }
            public VisibilityLayer Visibility { get; set; }
        }

        /// <summary>
        /// 集团姿态 clamp（Q6-A 拍板 · [-100, +100]）。
        /// </summary>
        public static float Clamp(float raw)
        {
            if (raw < ClampMin) return ClampMin;
            if (raw > ClampMax) return ClampMax;
            return raw;
        }

        /// <summary>
        /// 集团姿态判定（基于值）。
        /// </summary>
        public static StanceType Classify(float value)
        {
            value = Clamp(value);
            if (value > 50f) return StanceType.ProCentral;
            if (value < -50f) return StanceType.ProneToSplit;
            return StanceType.Neutral;
        }

        /// <summary>
        /// 集团姿态更新（累积调整）。
        /// </summary>
        public static float Update(float currentValue, float delta)
        {
            return Clamp(currentValue + delta);
        }

        /// <summary>
        /// 集团姿态 → 可见性（基于玩家情报等级）。
        /// </summary>
        public static VisibilityLayer GetVisibility(int playerIntelLevel)
        {
            if (playerIntelLevel >= 5) return VisibilityLayer.Complete;
            if (playerIntelLevel >= 4) return VisibilityLayer.Detailed;
            if (playerIntelLevel >= 3) return VisibilityLayer.Coarse;
            if (playerIntelLevel >= 2) return VisibilityLayer.Rough;
            if (playerIntelLevel >= 1) return VisibilityLayer.LabelOnly;
            return VisibilityLayer.Hidden;
        }
    }
}
