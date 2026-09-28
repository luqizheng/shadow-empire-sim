namespace ShadowEmpire.Sim
{
    /// <summary>
    /// Phase 3 stub (R-01): explicit target nation (was parsed from Description string).
    /// Phase 3 stub: Source is still recorded but not differentiated (planned for later).
    /// </summary>
    public class ImpactEvent
    {
        /// <summary>
        /// 冲击类型（接缝协议字段）。
        ///
        /// <para>
        /// <b>2026-XX 评审</b>：原本字段类型为 <c>ImpactType</c>（9 档事件分类），
        /// 该枚举已随「公共面纯化」迁出引擎（属游戏内容）。
        /// sim 引擎侧不再持有，字段类型改为 <c>int</c>（枚举序数值）：
        /// <c>0 = Assassination / 1 = Defection / 2 = Coup / 3 = SovereigntyTransfer /
        /// 4 = FamilyCoup / 5 = CentralPurge / 6 = ExternalPressure / 7 = FakeNews /
        /// 8 = MilitaryManeuver / 9 = EconomicDependence</c>。具体语义由游戏侧定义。
        /// </para>
        /// </summary>
        public int Type { get; set; }

        /// <summary>
        /// 目标派系倾向标签（接缝协议字段）。
        ///
        /// <para>
        /// <b>2026-XX 评审</b>：原本字段类型为 <c>FactionType</c>（鹰/鸽 2 档），
        /// 该枚举已随「公共面纯化」迁出引擎（属游戏内容）。
        /// sim 引擎侧不再持有，字段类型改为 <c>int</c>（枚举序数值）：
        /// <c>0 = Hawk</c> / <c>1 = Dove</c>，由 policy 端实现做类型转换。
        /// sim 引擎本身不消费此字段（仅数据形状持有）。
        /// </para>
        /// </summary>
        public int TargetFaction { get; set; }

        public string TargetNationId { get; set; } = "";   // [R-01] was: parsed from Description
        public float Intensity { get; set; } = 100f;
        public EventSource Source { get; set; } = EventSource.Player;
        public int TickNumber { get; set; }
        public string Description { get; set; }   // kept for human-readable logging only
    }

    public class ImpactResult
    {
        public string NationName { get; set; }
        public float PrevHawk { get; set; }
        public float NewHawk { get; set; }
        public float PrevDove { get; set; }
        public float NewDove { get; set; }
        public float PhysicalLoss { get; set; }
        public float VacHawkGain { get; set; }
        public float VacDoveGain { get; set; }
        public float FengSheng { get; set; }
        public bool FengShengTriggered { get; set; }
        public float DeltaHawk { get; set; }
        public float DeltaDove { get; set; }
        public float PrevTendency { get; set; }
        public float NewTendency { get; set; }
        public string Verdict { get; set; }

        /// <summary>
        /// 冲击类型回写（接缝协议字段）。
        ///
        /// <para>
        /// <b>2026-XX 评审</b>：原本为 <c>ImpactType</c>，现改为 <c>int</c>
        /// （与 <see cref="ImpactEvent.Type"/> 同款接缝改造）。
        /// </para>
        /// </summary>
        public int Type { get; set; }              // [Phase 3] echo back which reaction ran

        /// <summary>
        /// §15.4 体制原型（"联席型"/"枢轴型"/"浪潮型" · R5-C S-3）。
        /// 服务端内部 / GM 界面用；面向玩家时只转成"民意激化"这类效果文案。
        /// </summary>
        public string Prototype { get; set; }

        /// <summary>
        /// §15.4 表「净结果」列的原型级标签（"转向妥协"/"政策摇摆"/"更鹰派"）。
        /// 与 <see cref="Verdict"/>（倾向符号判定）分列——后者是单次结算的符号事实，
        /// 前者是跨回合的体制语义（见 <c>ReactionMatrix.OutcomeLabel</c>）。
        /// </summary>
        public string Outcome { get; set; }
    }
}