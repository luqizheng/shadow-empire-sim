using System;
using System.Collections.Generic;
using System.Linq;

namespace ShadowEmpire.Sim
{
    public class NationState
    {
        public string Name { get; set; }

        // ===== v0.53.2 #31 经济半殖民（2026-09-23 W4-2 落地）=====
        // 半殖民指数 = 0.3 × 关税不自主 + 0.3 × 租界面积 + 0.2 × 洋行密度 + 0.2 × 外资渗透率
        // 上限 = 0.8 · 触发 economic_dependence 阈值 = 0.5
        public float SemiColonialIndex { get; set; } = 0f;
        public float ForeignCapitalRatio { get; set; } = 0f;
        public int SemiColonialSustainedTicks { get; set; } = 0;

        // ===== v0.54 平民觉醒（2026-09-23 立项稿落地 · 28 模块骨架接入）=====
        // 开智度（v0.54.1 · §16.4 城市基础属性）· ∈ [0, 1]
        public float EnlightenmentIndex { get; set; } = 0f;
        // 阶层分布（v0.54.5 · 农/工/商/士）· ∈ [0, 1]
        public float FarmerVolume { get; set; } = 0.6f;
        public float WorkerVolume { get; set; } = 0.25f;
        public float MerchantVolume { get; set; } = 0.10f;
        public float ScholarVolume { get; set; } = 0.05f;
        // 持续 tick（v0.54.6 时滞链用）· 6 tick 缓冲（3 时段 · 认知/经济/政治）
        public int CognitionLagMonths { get; set; } = 0;
        public int EconomyLagMonths { get; set; } = 0;
        public int PoliticalLagMonths { get; set; } = 0;
        // v0.55 精英三变量反馈（30+ tick 半衰期）
        public float ResonanceAccumulated { get; set; } = 0f;
        public int LastResonanceTick { get; set; } = 0;
        // v0.58 事件密度（5 封顶）
        public int MainEventsThisTick { get; set; } = 0;
        public int SideEventsThisTick { get; set; } = 0;

        // ADR-0012 v0.55+: PoliticalSystem 主存字段已删除。
        // 体制描述现在只通过 NPC 个体 5 轴向量（Npcs）→ MedianStance → DominantAxisLabel 派生。

        public CentralLocalStructure Structure { get; set; }
        public EthnicComposition Ethnicity { get; set; }
        public float MinPopSensitivity { get; set; }
        public string Leader { get; set; }

        /// <summary>
        /// ADR-0012 D2 · NPC 个体倾向集合（**唯一主存**）。
        /// 势力倾向（MedianStance / DominantAxisLabel）从该集合每 tick 重算派生。
        /// </summary>
        public List<NpcStance> Npcs { get; set; } = new();

        /// <summary>
        /// ADR-0012 D2.3 · 势力倾向（每 tick 重算）。
        /// Npcs 为空时回退到零向量（无 NPC 的势力视为"立场未定义"）。
        /// </summary>
        public AxisVector MedianStance
        {
            get
            {
                if (Npcs != null && Npcs.Count > 0)
                    return AxisVector.Median(Npcs.Select(n => n.Stance));
                return AxisVector.Zero;
            }
        }

        /// <summary>ADR-0012 D3 · 派生 UI 短名（不存、不入史）。</summary>
        public DominantAxisLabel.Kind DominantLabelKind => DominantAxisLabel.Compute(MedianStance);
        public string DominantLabelShortName => DominantAxisLabel.ShortName(DominantLabelKind, MedianStance);

        public float FactionHawkPower { get; set; }
        public float FactionDovePower { get; set; }

        public float PublicWarSupport { get; set; }
        public float FearLevel { get; set; }
        public float Stability { get; set; }

        public float VacHawkSide { get; set; }
        public float VacDoveSide { get; set; }

        public float TotalForces { get; set; }
        public float SupplyBurden { get; set; }
        public float Debt { get; set; }

        public Dictionary<string, float> DiplomaticRelations { get; set; } = new();
        public float ThreatPerception { get; set; }

        public float PlayerCredibility { get; set; }
        public List<int> InterventionHistory { get; set; } = new();

        public float DecisionTendency => (FactionHawkPower - FactionDovePower) / 100f;

        /// <summary>
        /// Deep copy: value-types via field init, reference-types (Dictionary, List)
        /// via explicit copy constructors (解 R-03).
        /// </summary>
        public NationState Clone()
        {
            return new NationState
            {
                Name = Name,
                Structure = Structure,
                Ethnicity = Ethnicity,
                MinPopSensitivity = MinPopSensitivity,
                Leader = Leader,
                Npcs = Npcs != null
                    ? new List<NpcStance>(Npcs.Select(n => new NpcStance
                    {
                        NpcId = n.NpcId,
                        Stance = n.Stance,
                        Influence = n.Influence,
                        LastUpdatedTick = n.LastUpdatedTick
                    }))
                    : new List<NpcStance>(),
                FactionHawkPower = FactionHawkPower,
                FactionDovePower = FactionDovePower,
                PublicWarSupport = PublicWarSupport,
                FearLevel = FearLevel,
                Stability = Stability,
                VacHawkSide = VacHawkSide,
                VacDoveSide = VacDoveSide,
                TotalForces = TotalForces,
                SupplyBurden = SupplyBurden,
                Debt = Debt,
                ThreatPerception = ThreatPerception,
                PlayerCredibility = PlayerCredibility,
                DiplomaticRelations = DiplomaticRelations != null
                    ? new Dictionary<string, float>(DiplomaticRelations)
                    : new Dictionary<string, float>(),
                InterventionHistory = InterventionHistory != null
                    ? new List<int>(InterventionHistory)
                    : new List<int>(),
            };
        }
    }

    public class WorldState
    {
        public int CurrentTick { get; set; }
        public Dictionary<string, NationState> Nations { get; set; } = new();
        public SimRNG RNG { get; set; }

        /// <summary>
        /// 世界种子（只读）。
        ///
        /// <para>
        /// <b>2026-09-25 新增留痕</b>：原构造参数 <c>seed</c> 只用于派生
        /// <see cref="RNG"/>，**不留存**。事件引擎需要按域派生同一 tick 排序的
        /// tiebreak 键（`tiebreak.&lt;pendingId&gt;` · 用户「必要的随机」），
        /// 而分域流必须由种子派生（ADR-0001 D2），故在此显式保留种子。
        /// 只读：种子在一局内不可变（改种子 = 换一局 = 换 WorldState）。
        /// </para>
        /// </summary>
        public int Seed { get; private set; }

        public WorldState(int seed = 42, string rngDomain = "world.bootstrap")
        {
            Seed = seed;
            RNG = new SimRNG(seed, rngDomain);
            CurrentTick = 0;
        }

        public NationState GetNation(string name)
        {
            return Nations.TryGetValue(name, out var n) ? n : null;
        }
    }
}
