using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace ShadowEmpire.Sim
{
    /// <summary>
    /// Minimal JSON loader for G1 stub (ADR-0002 D1 + D2).
    ///
    /// Provides:
    ///   * Load(path)           -> JsonDocument
    ///   * LoadSeed(path, seed) -> WorldState with three nations from JSON
    ///   * LoadTuning(path)     -> TuningParams from JSON
    ///   * Basic field-type validation (no NJsonSchema dep in G1)
    ///
    /// G2/G3 work: replace field-by-field validation with full JsonSchema.Net
    /// (per existing sim/schema/tuning_params.schema.json draft).
    /// </summary>
    public static class JsonLoader
    {
        // ====================================================================
        // JSON loading + basic validation
        // ====================================================================

        public static JsonDocument Load(string path)
        {
            if (!File.Exists(path))
                throw new FileNotFoundException($"Seed/tuning JSON not found: {path}");

            var stream = File.OpenRead(path);
            try
            {
                return JsonDocument.Parse(stream,
                    new JsonDocumentOptions
                    {
                        CommentHandling = JsonCommentHandling.Skip,
                        AllowTrailingCommas = true,
                    });
            }
            finally
            {
                stream.Dispose();
            }
        }

        /// <summary>
        /// Require a top-level property and throw if missing.
        /// </summary>
        public static JsonElement Require(JsonElement parent, string propertyName)
        {
            if (!parent.TryGetProperty(propertyName, out var prop))
                throw new InvalidDataException(
                    $"Missing required property '{propertyName}'");
            return prop;
        }

        public static string GetString(JsonElement parent, string propertyName, string fallback = null)
        {
            if (!parent.TryGetProperty(propertyName, out var prop))
                return fallback;
            return prop.ValueKind == JsonValueKind.String ? prop.GetString() : fallback;
        }

        public static double GetDouble(JsonElement parent, string propertyName, double fallback = 0.0)
        {
            if (!parent.TryGetProperty(propertyName, out var prop))
                return fallback;
            return prop.ValueKind == JsonValueKind.Number ? prop.GetDouble() : fallback;
        }

        public static int GetInt(JsonElement parent, string propertyName, int fallback = 0)
        {
            if (!parent.TryGetProperty(propertyName, out var prop))
                return fallback;
            return prop.ValueKind == JsonValueKind.Number ? prop.GetInt32() : fallback;
        }

        public static bool GetBool(JsonElement parent, string propertyName, bool fallback = false)
        {
            if (!parent.TryGetProperty(propertyName, out var prop))
                return fallback;
            return prop.ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                _ => fallback
            };
        }

        // ====================================================================
        // Seed loader (replaces hardcoded three-nation data in SeedLoader.cs)
        // ====================================================================

        public static WorldState LoadSeed(string path, int seed)
        {
            using var doc = Load(path);
            var root = doc.RootElement;

            // Schema version (warn but dont fail for unknown versions).
            var version = GetString(root, "schemaVersion", "unknown");
            // G1 stub: accept any 0.x.y version. G2 strict validation comes later.

            if (!root.TryGetProperty("nations", out var nationsElem) ||
                nationsElem.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("Seed JSON missing 'nations' object");

            var world = new WorldState(seed: seed, rngDomain: "world.bootstrap");
            foreach (var nationProp in nationsElem.EnumerateObject())
            {
                var n = nationProp.Value;
                var state = new NationState
                {
                    Name = GetString(n, "name", nationProp.Name),
                    // ADR-0012 v0.55: PoliticalSystem removed; classification comes from npcs[].stance.
                    Structure = ParseEnum<CentralLocalStructure>(GetString(n, "structure", "Unitary")),
                    Ethnicity = ParseEnum<EthnicComposition>(GetString(n, "ethnicity", "Pluralist")),
                    MinPopSensitivity = (float)GetDouble(n, "minPopSensitivity", 50.0),
                    // control-manifest §九 #4：JSON 字段不得写待办占位哨兵字符串。
                    // 未命名领袖 = null（结构化空值），不是哨兵字符串。
                    Leader = GetString(n, "leader", null),
                    // ADR-0012 D2.1: parse npcs[] (v0.55+ primary).
                    Npcs = ParseNpcs(n),
                    FactionHawkPower = (float)GetDouble(n, "factionHawkPower", 50.0),
                    FactionDovePower = (float)GetDouble(n, "factionDovePower", 50.0),
                    PublicWarSupport = (float)GetDouble(n, "publicWarSupport", 50.0),
                    FearLevel = (float)GetDouble(n, "fearLevel", 50.0),
                    Stability = (float)GetDouble(n, "stability", 50.0),
                    VacHawkSide = (float)GetDouble(n, "vacHawkSide", 0.0),
                    VacDoveSide = (float)GetDouble(n, "vacDoveSide", 0.0),
                };
                world.Nations[state.Name] = state;
            }
            return world;
        }

        // ====================================================================
        // Tuning loader
        // ====================================================================

        public static TuningParams LoadTuning(string path)
        {
            using var doc = Load(path);
            var root = doc.RootElement;
            if (!root.TryGetProperty("tuning", out var t))
                throw new InvalidDataException("Tuning JSON missing 'tuning' object");

            return new TuningParams
            {
                PhysicalLossCoef = (float)GetDouble(t, "physicalLossCoef", 40.0),
                SuccessionVacuumCoef = (float)GetDouble(t, "successionVacuumCoef", 20.0),
                FengShengK = (float)GetDouble(t, "fengShengK", 0.8),
                MinPopThreshold = (float)GetDouble(t, "minPopThreshold", 50.0),
                EthnicCoef_Homogeneous = (float)GetDouble(t, "ethnicCoefHomogeneous", 1.3),
                EthnicCoef_Pluralist = (float)GetDouble(t, "ethnicCoefPluralist", 1.0),
                W2_Base = (float)GetDouble(t, "w2Base", 1.0),
                W2_Modulation = (float)GetDouble(t, "w2Modulation", 0.5),
                MaxImpactsPerNationPerTick = GetInt(t, "maxImpactsPerNationPerTick", 3),
                SameSourceDecay = (float)GetDouble(t, "sameSourceDecay", 0.5),
                StabilityCollapseThreshold = (float)GetDouble(t, "stabilityCollapseThreshold", 20.0),

                // ---- §15.3 派系力量模型（R5-C S-1/S-2 · R-06 死参数转 LIVE）----
                PosWeight_Leader = (float)GetDouble(t, "posWeightLeader", 3.0),
                PosWeight_MilitaryLeader = (float)GetDouble(t, "posWeightMilitaryLeader", 2.0),
                PosWeight_AssociationMember = (float)GetDouble(t, "posWeightAssociationMember", 1.5),
                PosWeight_Liaison = (float)GetDouble(t, "posWeightLiaison", 1.0),
                PosWeight_Staff = (float)GetDouble(t, "posWeightStaff", 0.8),
                PublicOpinionCoef = (float)GetDouble(t, "publicOpinionCoef", 0.4),

                // ---- §15.4 反应矩阵 · 体制原型调制（R5-C S-3）----
                ModWaveLossMul = (float)GetDouble(t, "modWaveLossMul", 1.0),
                ModWaveHawkVacMul = (float)GetDouble(t, "modWaveHawkVacMul", 1.0),
                ModWaveDoveVacMul = (float)GetDouble(t, "modWaveDoveVacMul", 1.0),
                ModWaveFengShengMul = (float)GetDouble(t, "modWaveFengShengMul", 1.0),
                ModPivotalLossMul = (float)GetDouble(t, "modPivotalLossMul", 1.0),
                ModPivotalHawkVacMul = (float)GetDouble(t, "modPivotalHawkVacMul", 1.0),
                ModPivotalDoveVacMul = (float)GetDouble(t, "modPivotalDoveVacMul", 1.0),
                ModPivotalFengShengMul = (float)GetDouble(t, "modPivotalFengShengMul", 0.0),
                ModCoalitionLossMul = (float)GetDouble(t, "modCoalitionLossMul", 0.025),
                ModCoalitionHawkVacMul = (float)GetDouble(t, "modCoalitionHawkVacMul", 0.0),
                ModCoalitionDoveVacMul = (float)GetDouble(t, "modCoalitionDoveVacMul", 0.0),
                ModCoalitionFengShengMul = (float)GetDouble(t, "modCoalitionFengShengMul", 0.0),

                // ---- §15.5 动态人物生成器（R5-C S-5）----
                PersonAbilityBaseline = (float)GetDouble(t, "personAbilityBaseline", 50.0),
                PersonAbilitySpread = (float)GetDouble(t, "personAbilitySpread", 15.0),
                PersonStabilityFloorCoef = (float)GetDouble(t, "personStabilityFloorCoef", 0.5),
                PersonTalentCeiling = (float)GetDouble(t, "personTalentCeiling", 90.0),
                PersonVoidStabilityThreshold = (float)GetDouble(t, "personVoidStabilityThreshold", 20.0),
                PersonRelationProbability = (float)GetDouble(t, "personRelationProbability", 0.5),
                PersonSecondaryTemplateProbability = (float)GetDouble(t, "personSecondaryTemplateProbability", 0.3333),

                // ---- ADR-0006 D3/D8 投递层参数表（2026-09-25 桥实现落地）----
                Delivery = LoadDeliveryTable(t),

                // ---- §15.5.5 暗杀判定数值（2026-09-25 第六批「让死亡真发生」）----
                Assassination = LoadAssassination(t),

                // ---- P-45 挑拨离间 · 样板 A 数据化（2026-09-25 · v0.62 §三）----
                Alienation = LoadAlienation(t),
            };
        }

        /// <summary>
        /// 读取 P-45 挑拨离间数值（Δ 档 + 归因率 + 成本）。**缺段即报错**（不静默兜底）。
        /// </summary>
        private static AlienationTuning LoadAlienation(JsonElement t)
        {
            if (!t.TryGetProperty("alienation", out var a) || a.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException(
                    "Tuning JSON missing 'alienation' object (P-45 挑拨离间数值 · v0.62 §三)");

            return new AlienationTuning
            {
                DeltaSmall = (float)GetDouble(a, "deltaSmall", -10.0),
                DeltaMedium = (float)GetDouble(a, "deltaMedium", -18.0),
                DeltaLarge = (float)GetDouble(a, "deltaLarge", -30.0),
                AttributionBase = (float)GetDouble(a, "attributionBase", 0.40),
                AttributionMin = (float)GetDouble(a, "attributionMin", 0.05),
                AttributionMax = (float)GetDouble(a, "attributionMax", 0.90),
                ActionPoints = GetInt(a, "actionPoints", 2),
                CredibilityPenalty = (float)GetDouble(a, "credibilityPenalty", -8.0),
                MinIntelLevel = GetInt(a, "minIntelLevel", 3),
            };
        }

        /// <summary>
        /// 读取 §15.5.5 暗杀判定数值（逃脱概率 5 档 + 警觉基线）。
        /// <b>缺段即报错</b>（不静默兜底 —— 与 <c>delivery</c> 同款纪律）。
        /// </summary>
        private static AssassinationTuning LoadAssassination(JsonElement t)
        {
            if (!t.TryGetProperty("assassination", out var a) || a.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException(
                    "Tuning JSON missing 'assassination' object (§15.5.5 暗杀判定数值)");

            return new AssassinationTuning
            {
                AlertnessBaseline = (float)GetDouble(a, "alertnessBaseline", 40.0),
                AlertnessPlannedAssassination =
                    (float)GetDouble(a, "alertnessPlannedAssassination", 30.0),
                EscapeAt80Plus = (float)GetDouble(a, "escapeAt80Plus", 0.90),
                EscapeAt60To79 = (float)GetDouble(a, "escapeAt60To79", 0.60),
                EscapeAt40To59 = (float)GetDouble(a, "escapeAt40To59", 0.30),
                EscapeAt20To39 = (float)GetDouble(a, "escapeAt20To39", 0.10),
                EscapeBelow20 = (float)GetDouble(a, "escapeBelow20", 0.05),
            };
        }

        /// <summary>
        /// 读取 ADR-0006 D3 的投递参数表：渠道延迟区间 + 保真度基准 + 机密/听众档乘子。
        ///
        /// <para>
        /// <b>缺 <c>delivery</c> 段即报错</b>（不静默兜底）：投递是"必须显式配置"的能力，
        /// 用 C# 默认值兜底会让 JSON 失去权威地位（公理 1 / ADR-0002 D1），
        /// 且会掩盖"忘了配投递参数"这类配置事故。
        /// </para>
        /// </summary>
        private static DeliveryTable LoadDeliveryTable(JsonElement t)
        {
            if (!t.TryGetProperty("delivery", out var d) || d.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException(
                    "Tuning JSON missing 'delivery' object (ADR-0006 D3 投递参数表)");

            var table = new DeliveryTable();

            table.Add(MakeRule(d, DeliveryChannel.Direct, "direct"));
            table.Add(MakeRule(d, DeliveryChannel.Telegraph, "telegraph"));
            table.Add(MakeRule(d, DeliveryChannel.Newspaper, "newspaper"));
            table.Add(MakeRule(d, DeliveryChannel.Courier, "courier"));
            table.Add(MakeRule(d, DeliveryChannel.WordOfMouth, "wordOfMouth"));

            // D3：delay = delayBase[渠道] × (1 + secrecySlowdown[secrecy])，secrecy 0-4
            for (int secrecy = 0; secrecy <= 4; secrecy++)
            {
                table.SecrecyDelayMul[secrecy] =
                    GetDouble(d, "secrecyDelayMul" + secrecy, 1.0);
            }

            // D3：fidelity = fidelityBase[渠道] × listenerDecay[听众档]，tier 0-4
            for (int tier = 0; tier <= 4; tier++)
            {
                table.TierFidelityMul[tier] =
                    GetDouble(d, "tierFidelityMul" + tier, 1.0);
            }

            return table;
        }

        private static DeliveryChannelRule MakeRule(
            JsonElement d, DeliveryChannel channel, string keyPrefix)
        {
            return new DeliveryChannelRule(
                channel,
                GetInt(d, keyPrefix + "DelayMinTicks", 0),
                GetInt(d, keyPrefix + "DelayMaxTicks", 0),
                GetDouble(d, keyPrefix + "Fidelity", 1.0));
        }

        private static T ParseEnum<T>(string s) where T : struct, Enum
        {
            if (Enum.TryParse<T>(s, out var v)) return v;
            throw new InvalidDataException(
                $"Unknown {typeof(T).Name} value: '{s}'");
        }

        /// <summary>
        /// ADR-0012 D2.1: parse npcs[] from seed JSON. v0.55+ primary source.
        /// Returns empty list if npcs is absent (legacy compat) or empty.
        /// </summary>
        private static List<NpcStance> ParseNpcs(JsonElement nation)
        {
            var list = new List<NpcStance>();
            if (!nation.TryGetProperty("npcs", out var arr) || arr.ValueKind != JsonValueKind.Array)
                return list;
            int index = 0;
            foreach (var n in arr.EnumerateArray())
            {
                var stance = ParseAxisVector(n);
                if (stance == null) { index++; continue; }
                string rawId = GetString(n, "npcId", "");
                var id = Guid.TryParse(rawId, out var parsed) ? parsed : DeriveNpcId(rawId, index);
                list.Add(new NpcStance
                {
                    NpcId = id,
                    Stance = stance.Value,
                    Influence = (float)GetDouble(n, "influence", 1.0),
                });
                index++;
            }
            return list;
        }

        /// <summary>
        /// ADR-0001 D1 确定性修复（2026-09-22 · R5-C W1-W2）：
        /// 原实现 `Guid.TryParse(...) ? g : Guid.NewGuid()` 让**同一个 seed 每次加载
        /// 得到不同的 NPC id**——违反确定性可复现（同一 seed 必须同一世界），
        /// 也让任何"记录 NPC id 再回放"的跑场数据失去意义。
        ///
        /// <para>
        /// 修订后：字符串 id（如 "beiming-warhawk-1"）按 FNV-1a 派生 16 字节 Guid，
        /// 与 <see cref="SimRNG"/> 同族哈希、同平台字节序（BitConverter），
        /// 同输入 ⇒ 同输出。空 id 用序号兜底，仍然确定。
        /// </para>
        /// </summary>
        private static Guid DeriveNpcId(string rawId, int index)
        {
            string basis = string.IsNullOrEmpty(rawId) ? ("npc#" + index) : rawId;
            var bytes = new byte[16];
            for (int i = 0; i < 4; i++)
            {
                uint h = Fnv1a32(basis + "#" + i);
                var part = BitConverter.GetBytes(h);
                part.CopyTo(bytes, i * 4);
            }
            return new Guid(bytes);
        }

        private static uint Fnv1a32(string s)
        {
            const uint FNV_OFFSET = 2166136261u;
            const uint FNV_PRIME = 16777619u;
            uint h = FNV_OFFSET;
            var nameBytes = System.Text.Encoding.UTF8.GetBytes(s);
            for (int i = 0; i < nameBytes.Length; i++)
            {
                h ^= nameBytes[i];
                h *= FNV_PRIME;
            }
            return h;
        }

        /// <summary>
        /// ADR-0012 D1: parse 5-axis vector from JSON object.
        /// Returns null if the stance property is missing or malformed.
        /// </summary>
        private static AxisVector? ParseAxisVector(JsonElement parent)
        {
            if (!parent.TryGetProperty("stance", out var s) || s.ValueKind != JsonValueKind.Object)
                return null;
            return new AxisVector
            {
                ExternalPressure = (float)GetDouble(s, "externalPressure", 0.0),
                LandBase = (float)GetDouble(s, "landBase", 0.0),
                CentralLocal = (float)GetDouble(s, "centralLocal", 0.0),
                Industrialization = (float)GetDouble(s, "industrialization", 0.0),
                Organization = (float)GetDouble(s, "organization", 0.0),
            };
        }
    }
}
