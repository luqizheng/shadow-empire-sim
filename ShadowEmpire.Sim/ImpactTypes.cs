namespace ShadowEmpire.Sim
{
    /// <summary>
    /// Phase 3 stub (R-01): explicit target nation (was parsed from Description string).
    /// Phase 3 stub: Source is still recorded but not differentiated (planned for later).
    /// </summary>
    public class ImpactEvent
    {
        public ImpactType Type { get; set; }
        public FactionType TargetFaction { get; set; }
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
        public ImpactType Type { get; set; }              // [Phase 3] echo back which reaction ran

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