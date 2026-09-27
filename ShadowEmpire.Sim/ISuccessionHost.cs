using System;

namespace ShadowEmpire.Sim
{
    /// <summary>
    /// #36 · **定鼎交接单**：一次继位完成时交给宿主的信息。
    ///
    /// <para>
    /// #36 自己只做它能做的（槽位、名册状态、`puppet` 标记）；下列四件**超出本系统**的事
    /// 一并交出去，由宿主接 #4 / #8 / #29 / #30：
    /// </para>
    /// <list type="number">
    ///   <item><description><b>#8 指挥官隐藏效忠重掷</b>——seed 域须含指挥官 id：<c>succession.loyalty.&lt;faction&gt;.&lt;new_leader_id&gt;.&lt;commander_id&gt;</c>（逐指挥官独立，否则多指挥官取到同一随机数、破重放）。</description></item>
    ///   <item><description><b>#4 台账 P 重算</b>——`Leader` 位重新在册使 <c>n_npc</c> 恢复，P 由重算得出（**无直接写 P 的接口**）。</description></item>
    ///   <item><description><b>玩家关系清零</b>——玩家与**前任**的个人关系 / 策反进度归零；新老大对玩家从中立开始（F6）。结仇留在**帮派层 h**（R7①），不上人身。</description></item>
    ///   <item><description><b>呈现</b>——#30 落一条普通卷宗条目（人事委任 / 街头械斗），不作专场演出。</description></item>
    /// </list>
    /// </summary>
    public sealed class SuccessionSettlement
    {
        /// <summary>发生继位的帮派。</summary>
        public string FactionId { get; set; }

        /// <summary>新任老大 id。</summary>
        public string NewLeaderId { get; set; }

        /// <summary>让出槽位的前老大 id（可能为 null——例如空位本就是历史遗留）。</summary>
        public string PreviousLeaderId { get; set; }

        /// <summary>新老大是否由玩家扶植（**绝不外显**）。</summary>
        public bool Puppet { get; set; }

        /// <summary>新老大是否来自背景层兜底提拔（F2 第三段的「无名之辈」）。</summary>
        public bool DraftedFromBackground { get; set; }

        /// <summary>本轮真空持续的 tick 数。</summary>
        public int VacancyTicks { get; set; }

        /// <summary>本轮真空累计的候选折损次数。</summary>
        public int ExtendCount { get; set; }

        /// <summary>本轮真空是否曾进入延长（呈现语气第三档的依据）。</summary>
        public bool WasProlonged { get; set; }
    }

    /// <summary>
    /// #36 · **宿主接口**：本系统需要而台账 / 覆灭 / 指挥官三个系统尚未落地的外部状态。
    ///
    /// <para>
    /// 按用户裁定（2026-09-27），#36 本轮只落**纯核心**：#4 势力台账、#18 覆灭、#8 指挥官层
    /// 的 GDD 均未落章，故它们一律走本接口注入。等对应系统落章后，由它们的实现替换
    /// <see cref="NullSuccessionHost"/>。
    /// </para>
    /// </summary>
    public interface ISuccessionHost
    {
        /// <summary>
        /// 该帮是否**可进入继位状态机**（#36 R2 的排除项取反）：
        /// 帮派 <c>status = alive</c> ∧ **未被 RICO 一锅端领导层** ∧ **未被客户收编残部**
        /// （后两者是 #18 的 <c>leadership_decimated</c>）。
        ///
        /// <para>
        /// 三条排除是 RICO 不可替代性的加固：#36 给老大更替一条生路，但不给被一锅端的
        /// 领导层生路——RICO 仍是唯一能整层移除权力结构的手段。
        /// </para>
        /// </summary>
        bool CanSucceed(string factionId);

        /// <summary>
        /// 玩家的「扶植上位」加成（R7⑤ 的 `boost_i`）：替某候选清障 / 递筹码抬高的 `authority`。
        /// 无加成返回 0。**不设上限，但受玩家行动点约束**（#12）。
        /// </summary>
        float CandidateBoost(string factionId, string npcId);

        /// <summary>
        /// 该候选是否为玩家扶植的傀儡（R7②）：为真且此人定鼎时，新老大带 <c>puppet = true</c>。
        /// </summary>
        bool IsPlayerPuppetCandidate(string factionId, string npcId);

        /// <summary>定鼎完成（见 <see cref="SuccessionSettlement"/> 的四项后续义务）。</summary>
        void OnLeaderSettled(SuccessionSettlement settlement);

        /// <summary>
        /// 名册彻底耗尽、兜底无从发生（#36 Edge Case）：该帮**事实上解体**，转 #18 覆灭流程、
        /// 标 <c>destroyed_by = extinction</c>。这不是权力真空——是帮派不存在了。
        /// </summary>
        void OnExtinction(string factionId);
    }

    /// <summary>
    /// 默认宿主：一律允许继位、无玩家加成、两个回调都不做事。
    /// 供引擎单测与「尚未接线」阶段使用。
    /// </summary>
    public sealed class NullSuccessionHost : ISuccessionHost
    {
        /// <summary>共享单例（无状态）。</summary>
        public static readonly NullSuccessionHost Instance = new NullSuccessionHost();

        public bool CanSucceed(string factionId)
        {
            return true;
        }

        public float CandidateBoost(string factionId, string npcId)
        {
            return 0f;
        }

        public bool IsPlayerPuppetCandidate(string factionId, string npcId)
        {
            return false;
        }

        public void OnLeaderSettled(SuccessionSettlement settlement)
        {
        }

        public void OnExtinction(string factionId)
        {
        }
    }
}
