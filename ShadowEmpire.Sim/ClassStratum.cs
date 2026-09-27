using System;

namespace ShadowEmpire.Sim
{
    /// <summary>
    /// v0.54.5 模块 5 · 阶层差异（农/工/商/士 · 2026-09-23 W4-2 立项稿）
    ///
    /// <para>
    /// §07 平民触发事件 · 阶层行为具体化
    /// 阶层响应 = 开智度 × 阶层敏感度 × 阶层体量
    /// </para>
    /// </summary>
    public static class ClassStratum
    {
        public enum StratumType
        {
            Farmer = 0,
            Worker = 1,
            Merchant = 2,
            Scholar = 3
        }

        // Q 默认：阶层敏感度
        public const float FarmerSensitivity = 0.4f;
        public const float WorkerSensitivity = 0.5f;
        public const float MerchantSensitivity = 0.3f;
        public const float ScholarSensitivity = 1.0f;

        // Q 默认：阶层体量
        public const float FarmerVolume = 0.6f;
        public const float WorkerVolume = 0.25f;
        public const float MerchantVolume = 0.10f;
        public const float ScholarVolume = 0.05f;

        public static float Sensitivity(StratumType stratum)
        {
            switch (stratum)
            {
                case StratumType.Farmer: return FarmerSensitivity;
                case StratumType.Worker: return WorkerSensitivity;
                case StratumType.Merchant: return MerchantSensitivity;
                case StratumType.Scholar: return ScholarSensitivity;
                default: return 0f;
            }
        }

        public static float Volume(StratumType stratum)
        {
            switch (stratum)
            {
                case StratumType.Farmer: return FarmerVolume;
                case StratumType.Worker: return WorkerVolume;
                case StratumType.Merchant: return MerchantVolume;
                case StratumType.Scholar: return ScholarVolume;
                default: return 0f;
            }
        }

        public static float Response(float enlightenment, StratumType stratum)
        {
            return enlightenment * Sensitivity(stratum) * Volume(stratum);
        }
    }
}
