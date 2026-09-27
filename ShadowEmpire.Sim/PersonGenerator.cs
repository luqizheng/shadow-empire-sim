using System;
using System.Collections.Generic;

namespace ShadowEmpire.Sim
{
    /// <summary>§15.5 角色槽（三种典型生成 + 傀儡 + 策反对象）。</summary>
    public enum PersonRoleSlot
    {
        /// <summary>领袖 / 派系首领（A 类继承危机）。</summary>
        Leader = 0,

        /// <summary>派系首领（A 类继承危机的派系侧）。</summary>
        FactionChief = 1,

        /// <summary>司令（B 类派系斗争失利 / D 类战争伤亡补员）。</summary>
        Commander = 2,

        /// <summary>副手（架空路径被选择）。</summary>
        Deputy = 3,

        /// <summary>傀儡领袖（C 类傀儡分化 · §18#3 专属入口）。</summary>
        PuppetLeader = 4,

        /// <summary>渗透对象（E 类玩家策反需求）。</summary>
        InfiltratedTarget = 5,
    }

    /// <summary>
    /// §15.5 触发器清单（五类 · v0.26 落地）。
    /// 频次约束在 <see cref="PersonGenerationLedger"/> 里执行（防滥刷）。
    /// </summary>
    public enum PersonTrigger
    {
        /// <summary>A · 继承危机（1 次/局/势力）。</summary>
        InheritanceCrisis = 0,

        /// <summary>B · 派系斗争失利（与 §15.4 反应矩阵联动 · 无独立上限）。</summary>
        FactionStruggle = 1,

        /// <summary>C · 傀儡分化（1-2 次/局 · 公理 6 防势力数失控）。</summary>
        PuppetDivision = 2,

        /// <summary>D · 战争伤亡补员（每战区每 5 tick ≤ 1 次）。</summary>
        WarAttrition = 3,

        /// <summary>E · 玩家策反需求（与玩家行动绑定 · 无上限）。</summary>
        PlayerSubversion = 4,
    }

    /// <summary>§15.5 性格模板七原型（偏移参数，不是角色卡）。</summary>
    public enum PersonTemplateKind
    {
        /// <summary>暗战双面人。</summary>
        ShadowBroker = 0,

        /// <summary>反复变节者。</summary>
        Defector = 1,

        /// <summary>理想主义殉道者。</summary>
        Martyr = 2,

        /// <summary>务实合作者。</summary>
        Pragmatist = 3,

        /// <summary>功高震主者。</summary>
        Overmighty = 4,

        /// <summary>外国代理人。</summary>
        ForeignAgent = 5,

        /// <summary>基层动员者。</summary>
        GrassrootsMobilizer = 6,
    }

    /// <summary>
    /// §15.5 生成人物（8 字段性格向量 + 派系归属 + 关系边）。
    ///
    /// <para>
    /// <b>可见性分层（§15.5 硬约束 · 公理 2）</b>：
    /// 公开 4 字段（能力 / 忠诚 / 野心 / 腐败）= Lv.1+；
    /// 隐藏 4 字段（胆识 / 信仰 / 贪婪 / 虚荣）= Lv.3+。
    /// <b>ground truth 始终在本对象</b>，UI 层只能按情报等级投影。
    /// </para>
    /// </summary>
    public sealed class GeneratedPerson
    {
        /// <summary>确定性 NPC id（由 world.gen 流派生 · 禁 Guid.NewGuid，ADR-0001 D1）。</summary>
        public Guid NpcId { get; set; }

        /// <summary>角色槽。</summary>
        public PersonRoleSlot RoleSlot { get; set; }

        /// <summary>触发类（A-E）。</summary>
        public PersonTrigger Trigger { get; set; }

        /// <summary>派系归属（按 P(主战):P(主和) 加权抽签 · 承 §15.3）。</summary>
        public FactionType Side { get; set; }

        /// <summary>主性格原型（§15.5 七原型）。</summary>
        public PersonTemplateKind Template { get; set; }

        /// <summary>次要原型（可为 null；"多数 1 个 + 少量次要原型"）。</summary>
        public PersonTemplateKind? SecondaryTemplate { get; set; }

        /// <summary>生成 tick（入世界史用 · 公理 5）。</summary>
        public int GeneratedOnTick { get; set; }

        // —— 公开属性（Lv.1 可见）——
        public float Ability { get; set; }
        public float Loyalty { get; set; }
        public float Ambition { get; set; }
        public float Corruption { get; set; }

        // —— 隐藏属性（Lv.3 可见 · 与公开属性弱相关 = 独立抽样）——
        public float Courage { get; set; }
        public float Faith { get; set; }
        public float Greed { get; set; }
        public float Vanity { get; set; }

        /// <summary>关系边（与现有人物 · 按建立概率抽样）。</summary>
        public List<PersonRelationEdge> RelationEdges { get; set; } = new List<PersonRelationEdge>();

        /// <summary>
        /// 傀儡专属：被杀后会再扶植一个（§15.5 傀儡生成接口 · replacement_lock = TIER_3）。
        /// 非傀儡为 false。
        /// </summary>
        public bool ReplacementLocked { get; set; }
    }

    /// <summary>§15.5 人物关系边（最小实现：目标 + 强度）。</summary>
    public sealed class PersonRelationEdge
    {
        /// <summary>边另一端的人物 id。</summary>
        public Guid TargetNpcId { get; set; }

        /// <summary>关系强度 [-1, +1]（负 = 政敌）。</summary>
        public float Degree { get; set; }
    }

    /// <summary>§15.5 生成请求。</summary>
    public sealed class PersonGenerationRequest
    {
        /// <summary>国家上下文（生成规则的第一输入）。</summary>
        public NationState Nation { get; set; }

        /// <summary>角色槽。</summary>
        public PersonRoleSlot RoleSlot { get; set; }

        /// <summary>触发类。</summary>
        public PersonTrigger Trigger { get; set; }

        /// <summary>当前 tick 数。</summary>
        public int TickNumber { get; set; }

        /// <summary>是否处于"外敌入侵"情境（→ 殉道者 / 基层动员者倾向）。</summary>
        public bool ExternalInvasion { get; set; }

        /// <summary>是否有外资介入（→ 外国代理人 / 务实合作者倾向）。</summary>
        public bool ForeignCapitalInvolved { get; set; }
    }

    /// <summary>§15.5 生成结果（可为"悬空"——"没有司令"是合法状态）。</summary>
    public sealed class PersonGenerationResult
    {
        /// <summary>true = 生成失败 → 该槽位进入悬空（§15.5"没有司令是合法状态"）。</summary>
        public bool IsVacant { get; set; }

        /// <summary>悬空 / 拒绝原因（服务端可读文本，可入日志）。</summary>
        public string Reason { get; set; }

        /// <summary>生成的人物；<see cref="IsVacant"/> = true 时为 null。</summary>
        public GeneratedPerson Person { get; set; }
    }

    /// <summary>
    /// §15.5 频次约束账本（防滥刷 · "不许每 tick 刷新人物"）。
    ///
    /// <para>
    /// 上限口径来自 §15.5 触发器清单表：
    /// A 类 = 1 次/局/势力 · C 类 = 1-2 次/局 · D 类 = 每战区每 5 tick ≤ 1 次 ·
    /// B / E 类无独立上限（分别由 §15.4 联动与玩家行动次数天然约束）。
    /// </para>
    /// <para>
    /// 账本**不写世界史**（它是配额，不是事实）；人物生成这件事本身由调用方
    /// 写入 <see cref="WorldHistory"/>（公理 5）。
    /// </para>
    /// </summary>
    public sealed class PersonGenerationLedger
    {
        private readonly Dictionary<string, int> _used = new Dictionary<string, int>();
        private readonly Dictionary<string, int> _lastTick = new Dictionary<string, int>();

        /// <summary>A 类上限：1 次/局/势力。</summary>
        public int MaxInheritancePerNation { get; set; } = 1;

        /// <summary>C 类上限：2 次/局（§15.5 "1-2 次/局"取上界 · 反刷保护）。</summary>
        public int MaxPuppetPerNation { get; set; } = 2;

        /// <summary>D 类冷却：5 tick（计数）。</summary>
        public int WarAttritionCooldownTicks { get; set; } = 5;

        /// <summary>尝试占用一次配额；不足则返回 false 并给出原因。</summary>
        public bool TryConsume(string nationId, PersonTrigger trigger, int tick, out string reason)
        {
            string key = Key(nationId, trigger);
            int used = _used.TryGetValue(key, out var u) ? u : 0;

            switch (trigger)
            {
                case PersonTrigger.InheritanceCrisis:
                    if (used >= MaxInheritancePerNation)
                    {
                        reason = $"A 类继承危机已达上限（{MaxInheritancePerNation} 次/局/势力）";
                        return false;
                    }
                    break;
                case PersonTrigger.PuppetDivision:
                    if (used >= MaxPuppetPerNation)
                    {
                        reason = $"C 类傀儡分化已达上限（{MaxPuppetPerNation} 次/局）";
                        return false;
                    }
                    break;
                case PersonTrigger.WarAttrition:
                    if (_lastTick.TryGetValue(key, out var last) && tick - last < WarAttritionCooldownTicks)
                    {
                        reason = $"D 类战争伤亡补员冷却中（距上次 {tick - last} / {WarAttritionCooldownTicks} tick）";
                        return false;
                    }
                    break;
            }

            _used[key] = used + 1;
            _lastTick[key] = tick;
            reason = null;
            return true;
        }

        /// <summary>查询已用次数（测试 / GM 界面用）。</summary>
        public int Used(string nationId, PersonTrigger trigger)
        {
            return _used.TryGetValue(Key(nationId, trigger), out var u) ? u : 0;
        }

        private static string Key(string nationId, PersonTrigger trigger)
        {
            return (nationId ?? "?") + "#" + trigger;
        }
    }

    /// <summary>
    /// §15.5 动态人物生成器（R5-C S-5 · 2026-09-22 port）。
    ///
    /// <para>
    /// <b>三条硬边界</b>（§15.5 原文）：
    /// </para>
    /// <list type="number">
    ///   <item>剧情人物<b>不能</b>成为玩家常规任命来源（走 §6.1.1 存量池）——本类只服务事件驱动生成；</item>
    ///   <item>不设"比被暗杀者更强"的硬规则——能力由国家状态决定，不由运气决定；</item>
    ///   <item>生成即入世界史（由调用方写 <see cref="WorldHistory"/>，本类不碰持久化 · 公理 5）。</item>
    /// </list>
    ///
    /// <para>
    /// <b>反滥用</b>：能力基准显式取 <see cref="TuningParams.PersonAbilityBaseline"/>，
    /// 其口径是"低于存量池均值"（突发事件推上台的人，往往不如正常选拔的）——
    /// 若跑场发现玩家刷事件期待更好继任者，下调该值即可，无需改代码。
    /// </para>
    ///
    /// <para>
    /// <b>确定性</b>：所有随机取样走调用方注入的 <see cref="SimRNG"/>（ADR-0001 D1）。
    /// 服务端用注册域名 <c>world.gen</c>（C 档涌现层生成）的**单一持久流**，
    /// 保证同一 seed + 同一调用序列 ⇒ 同一结果。
    /// </para>
    ///
    /// <para>
    /// <b>时间口径（ADR-0001）</b>：<see cref="PersonGenerationRequest.TickNumber"/> 与
    /// <see cref="PersonGenerationLedger.WarAttritionCooldownTicks"/> 等一律为
    /// <b>tick 计数</b>——引擎不感知 tick 的物理时长，宿主须按自身 tick 密度自行换算。
    /// </para>
    /// </summary>
    public static class PersonGenerator
    {
        /// <summary>§15.5 性格模板偏移表（七原型 · 原文数值逐项照搬）。</summary>
        public static PersonTemplateOffsets OffsetsOf(PersonTemplateKind kind)
        {
            return kind switch
            {
                // 暗战双面人：能力 +15 / 忠诚 +10 / 野心 −5 / 腐败 0 / 信仰 −10
                PersonTemplateKind.ShadowBroker => new PersonTemplateOffsets(15f, 10f, -5f, 0f, -10f),
                // 反复变节者：能力 0 / 忠诚 −25 / 野心 +20 / 腐败 +10 / 信仰 −15
                PersonTemplateKind.Defector => new PersonTemplateOffsets(0f, -25f, 20f, 10f, -15f),
                // 理想主义殉道者：能力 −10 / 忠诚 +20 / 野心 −15 / 腐败 −15 / 信仰 +30
                PersonTemplateKind.Martyr => new PersonTemplateOffsets(-10f, 20f, -15f, -15f, 30f),
                // 务实合作者：能力 +5 / 忠诚 0 / 野心 +5 / 腐败 +5 / 信仰 0
                PersonTemplateKind.Pragmatist => new PersonTemplateOffsets(5f, 0f, 5f, 5f, 0f),
                // 功高震主者：能力 +20 / 忠诚 0 / 野心 +15 / 腐败 −5 / 信仰 +5
                PersonTemplateKind.Overmighty => new PersonTemplateOffsets(20f, 0f, 15f, -5f, 5f),
                // 外国代理人：能力 −15 / 忠诚 −30 / 野心 +10 / 腐败 +20 / 信仰 −20
                PersonTemplateKind.ForeignAgent => new PersonTemplateOffsets(-15f, -30f, 10f, 20f, -20f),
                // 基层动员者：能力 0 / 忠诚 +15 / 野心 −5 / 腐败 −10 / 信仰 +25
                PersonTemplateKind.GrassrootsMobilizer => new PersonTemplateOffsets(0f, 15f, -5f, -10f, 25f),
                _ => new PersonTemplateOffsets(0f, 0f, 0f, 0f, 0f),
            };
        }

        /// <summary>
        /// §15.5 生成规则主入口。悬空是合法结果，调用方必须处理 <see cref="PersonGenerationResult.IsVacant"/>。
        /// </summary>
        public static PersonGenerationResult Generate(
            PersonGenerationRequest request, TuningParams tuning, SimRNG rng)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            if (tuning == null) throw new ArgumentNullException(nameof(tuning));
            if (rng == null) throw new ArgumentNullException(nameof(rng));
            if (request.Nation == null) throw new ArgumentNullException(nameof(request.Nation));

            var nation = request.Nation;

            // —— "没有司令"是合法状态：世界动荡度超阈值 → 允许生成失败 ——
            if (nation.Stability < tuning.PersonVoidStabilityThreshold)
            {
                return new PersonGenerationResult
                {
                    IsVacant = true,
                    Reason = "世界动荡度超阈值 → 生成失败，该槽位进入悬空（§15.5）",
                };
            }

            var prototype = ReactionMatrix.Classify(nation.MedianStance);
            var template = SelectTemplate(nation, prototype, request);
            var (secondary, secondaryThreshold) = SelectSecondary(prototype, request, tuning);
            var secondaryPick = rng.NextFloat(0f, 1f) < secondaryThreshold ? secondary : (PersonTemplateKind?)null;

            // —— 派系：按当前力量对比加权抽签（承 §15.3）——
            var side = PickSide(nation, rng);

            // —— 能力：由国家状态决定，不由运气决定 ——
            float lower = Math.Clamp(nation.Stability * tuning.PersonStabilityFloorCoef, 0f, 100f);
            float upper = tuning.PersonTalentCeiling;
            if (upper < lower) upper = lower;

            float baseline = tuning.PersonAbilityBaseline;
            float spread = tuning.PersonAbilitySpread;

            var person = new GeneratedPerson
            {
                NpcId = NextGuid(rng),
                RoleSlot = request.RoleSlot,
                Trigger = request.Trigger,
                Side = side,
                Template = template,
                SecondaryTemplate = secondaryPick,
                GeneratedOnTick = request.TickNumber,
                // 公开属性（Lv.1）
                Ability = Clamp01To100(baseline + rng.NextFloat(-spread, spread)),
                Loyalty = Clamp01To100(baseline + rng.NextFloat(-spread, spread)),
                Ambition = Clamp01To100(baseline + rng.NextFloat(-spread, spread)),
                Corruption = Clamp01To100(baseline + rng.NextFloat(-spread, spread)),
                // 隐藏属性（Lv.3）—— 独立抽样 = "与公开属性弱相关"的最小实现
                Courage = Clamp01To100(baseline + rng.NextFloat(-spread, spread)),
                Faith = Clamp01To100(baseline + rng.NextFloat(-spread, spread)),
                Greed = Clamp01To100(baseline + rng.NextFloat(-spread, spread)),
                Vanity = Clamp01To100(baseline + rng.NextFloat(-spread, spread)),
            };

            ApplyTemplateOffsets(person, template);
            if (secondaryPick.HasValue) ApplyTemplateOffsets(person, secondaryPick.Value);

            // 能力下限由稳定度决定（越动荡越可能出草包）
            if (person.Ability < lower) person.Ability = lower;
            if (person.Ability > upper) person.Ability = upper;

            // —— 傀儡接口（§15.5 傀儡生成接口）：强制偏移 + replacement_lock ——
            if (request.RoleSlot == PersonRoleSlot.PuppetLeader
                || request.Trigger == PersonTrigger.PuppetDivision)
            {
                person.Ability = Math.Max(baseline - 20f, 30f);
                person.Loyalty = Math.Max(baseline - 30f, 10f);
                person.Faith = Math.Max(baseline - 25f, 5f);
                person.Corruption = Math.Min(baseline + 25f, 80f);
                person.ReplacementLocked = true;
            }

            person.RelationEdges = BuildRelationEdges(nation, tuning, rng);

            return new PersonGenerationResult { IsVacant = false, Person = person };
        }

        // ================================================================
        // 模板选择（§15.5 "模板选择规则" 四条 + 角色槽特例）
        // ================================================================
        private static PersonTemplateKind SelectTemplate(
            NationState nation, ReactionPrototype prototype, PersonGenerationRequest request)
        {
            if (request.RoleSlot == PersonRoleSlot.PuppetLeader
                || request.Trigger == PersonTrigger.PuppetDivision)
                return PersonTemplateKind.ForeignAgent;

            // 继承真空 + 高动荡 → 反复变节者（概率 60%）
            if (request.Trigger == PersonTrigger.InheritanceCrisis
                && nation.Stability < 50f)
                return PersonTemplateKind.Defector;

            // 浪潮型国家 + 外敌入侵 → 理想主义殉道者
            if (prototype == ReactionPrototype.Wave && request.ExternalInvasion)
                return PersonTemplateKind.Martyr;

            // 枢轴型国家 + 继承危机 → 功高震主者
            if (prototype == ReactionPrototype.Pivotal
                && request.Trigger == PersonTrigger.InheritanceCrisis)
                return PersonTemplateKind.Overmighty;

            // 家族联邦 + 外资介入 → 外国代理人
            if (nation.Structure == CentralLocalStructure.Federal
                && request.ForeignCapitalInvolved)
                return PersonTemplateKind.ForeignAgent;

            // 兜底：务实合作者
            return PersonTemplateKind.Pragmatist;
        }

        /// <summary>
        /// 次要原型（§15.5 "多数为 1 个原型 + 少量次要原型"）。
        /// 返回 (原型, 抽取概率)。概率由 tuning 注入（原文只给"少量"，
        /// 默认 1/3 属 [PLACEHOLDER·R5]）。
        /// </summary>
        private static (PersonTemplateKind kind, float probability) SelectSecondary(
            ReactionPrototype prototype, PersonGenerationRequest request, TuningParams tuning)
        {
            if (prototype == ReactionPrototype.Wave && request.ExternalInvasion)
                return (PersonTemplateKind.GrassrootsMobilizer, tuning.PersonSecondaryTemplateProbability);
            if (prototype == ReactionPrototype.Pivotal)
                return (PersonTemplateKind.ShadowBroker, tuning.PersonSecondaryTemplateProbability);
            if (request.ForeignCapitalInvolved)
                return (PersonTemplateKind.Pragmatist, tuning.PersonSecondaryTemplateProbability);
            return (PersonTemplateKind.Pragmatist, 0f);
        }

        private static FactionType PickSide(NationState nation, SimRNG rng)
        {
            float hawk = Math.Max(0f, nation.FactionHawkPower);
            float dove = Math.Max(0f, nation.FactionDovePower);
            if (hawk + dove <= 0f) return FactionType.Dove;
            var weights = new Dictionary<FactionType, float>
            {
                { FactionType.Hawk, hawk },
                { FactionType.Dove, dove },
            };
            return rng.WeightedRandom(weights);
        }

        private static void ApplyTemplateOffsets(GeneratedPerson p, PersonTemplateKind kind)
        {
            var o = OffsetsOf(kind);
            p.Ability = Clamp01To100(p.Ability + o.Ability);
            p.Loyalty = Clamp01To100(p.Loyalty + o.Loyalty);
            p.Ambition = Clamp01To100(p.Ambition + o.Ambition);
            p.Corruption = Clamp01To100(p.Corruption + o.Corruption);
            p.Faith = Clamp01To100(p.Faith + o.Faith);
        }

        private static List<PersonRelationEdge> BuildRelationEdges(
            NationState nation, TuningParams tuning, SimRNG rng)
        {
            var edges = new List<PersonRelationEdge>();
            if (nation.Npcs == null) return edges;
            for (int i = 0; i < nation.Npcs.Count; i++)
            {
                // 建立概率由 tuning 注入（原文只给"按概率建边"，默认 0.5 属 [PLACEHOLDER·R5]）。
                if (rng.NextFloat(0f, 1f) >= tuning.PersonRelationProbability) continue;
                edges.Add(new PersonRelationEdge
                {
                    TargetNpcId = nation.Npcs[i].NpcId,
                    Degree = rng.NextFloat(-1f, 1f),
                });
            }
            return edges;
        }

        private static float Clamp01To100(float v)
        {
            if (float.IsNaN(v)) throw new ArgumentOutOfRangeException(nameof(v), "人物属性出现 NaN");
            return Math.Clamp(v, 0f, 100f);
        }

        private static Guid NextGuid(SimRNG rng)
        {
            var bytes = new byte[16];
            for (int i = 0; i < bytes.Length; i++) bytes[i] = (byte)rng.NextInt(0, 256);
            return new Guid(bytes);
        }
    }

    /// <summary>§15.5 七原型的性格偏移（相对势力基准的增量）。</summary>
    public struct PersonTemplateOffsets
    {
        public float Ability;
        public float Loyalty;
        public float Ambition;
        public float Corruption;
        public float Faith;

        public PersonTemplateOffsets(
            float ability, float loyalty, float ambition, float corruption, float faith)
        {
            Ability = ability;
            Loyalty = loyalty;
            Ambition = ambition;
            Corruption = corruption;
            Faith = faith;
        }
    }
}
