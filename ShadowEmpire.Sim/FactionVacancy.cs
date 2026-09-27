using System;
using System.Collections.Generic;

namespace ShadowEmpire.Sim
{
    /// <summary>
    /// #36 · **一个帮派的真空记录**（R2b 的 `vacancy_since_tick` / `deadline_turns` / `prolonged`
    /// 三组遗留字段的宿主）。
    ///
    /// <para>
    /// 字段在定鼎后**不清零**（除状态与窗口三项）——#29 复盘卡要能回溯「老大何时死、窗口多长、
    /// 谁上位」，故 <see cref="ExtendCount"/> / <see cref="DeadlineTicks"/> / <see cref="Prolonged"/>
    /// 保留到下一次真空进入时才重置。
    /// </para>
    /// </summary>
    public sealed class FactionVacancy
    {
        /// <summary>该帮全部活跃链的成员对（OQ-9 的最小落盘集要求之一）。</summary>
        internal List<string> LastPoolIds = new List<string>();

        internal FactionVacancy(string factionId)
        {
            FactionId = factionId;
        }

        /// <summary>帮派 id。</summary>
        public string FactionId { get; private set; }

        /// <summary>当前状态（tick 之间只有 <see cref="SuccessionState.Contest"/> 会存活）。</summary>
        public SuccessionState State { get; internal set; } = SuccessionState.Stable;

        /// <summary>真空起点 tick（无真空为 −1）。</summary>
        public int VacancySinceTick { get; internal set; } = -1;

        /// <summary>窗口到期的绝对 tick（无真空为 −1）。</summary>
        public int DeadlineTick { get; internal set; } = -1;

        /// <summary>当前窗口长度（tick）。</summary>
        public int DeadlineTicks { get; internal set; }

        /// <summary>累计候选折损次数。</summary>
        public int ExtendCount { get; internal set; }

        /// <summary>
        /// 「这道真空比正常久」的唯一呈现口径——**不是独立状态**，而是
        /// <see cref="SuccessionState.Contest"/> 上的布尔标记（`deadline_turns > window_turns`）。
        /// </summary>
        public bool Prolonged { get; internal set; }

        /// <summary>
        /// 新老大是否由玩家扶植（R7②）。**绝不外显**——卷宗与档案页不得出现「傀儡」字样或图标，
        /// 否则 #8 的隐藏效忠玩法当场失效。
        /// </summary>
        public bool Puppet { get; internal set; }

        /// <summary>进入真空时让出 `Leader` 槽的前老大 id（回归复位的依据）。</summary>
        public string PreviousLeaderId { get; internal set; }

        /// <summary>最近一次定鼎上位者的 id（供复盘）。</summary>
        public string SettledLeaderId { get; internal set; }

        /// <summary>槽位空出期间由兜底提拔产生的那名候选（`bg-&lt;faction&gt;-&lt;index&gt;`）。</summary>
        public string DraftedCandidateId { get; internal set; }

        /// <summary>最近一次定鼎发生的 tick（−1 表示本局尚无定鼎）。</summary>
        public int LastSettledTick { get; internal set; } = -1;

        /// <summary>本局累计完成的继位次数。</summary>
        public int SuccessionsCompleted { get; internal set; }

        /// <summary>是否正处于真空（contest）。</summary>
        public bool IsVacant
        {
            get { return State == SuccessionState.Contest; }
        }

        /// <summary>真空已持续的 tick 数（无真空为 0）。</summary>
        public int VacancyTicks(int tick)
        {
            return VacancySinceTick < 0 ? 0 : tick - VacancySinceTick;
        }
    }
}
