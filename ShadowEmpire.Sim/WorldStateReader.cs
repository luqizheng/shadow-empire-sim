using System;
using System.Collections.Generic;
using System.Globalization;

namespace ShadowEmpire.Sim
{
    /// <summary>
    /// WorldContext 的具体实现（ADR-0008 D6 · 2026-09-21 接口化改造）。
    ///
    /// 变更留痕：
    ///   原名 WorldStateReader，实现 IWorldStateReader（含 TryRead(路径)）。
    ///   接口化重构后：
    ///     * IWorldStateReader 已删除——其三个方法与 WorldContext 合并
    ///     * 本类改为继承 WorldContext，只暴露**强类型查询**
    ///     * 路径解析迁至 PathResolver（全代码库唯一认识路径语法的地方）
    ///
    /// 分层结果：
    ///   WorldContext（本类）  —— 不认识路径字符串
    ///   PathResolver          —— 认识路径，翻译成对本类方法的调用
    ///   PathCondition         —— 持有路径的数据条件，经 PathResolver 求值
    ///
    /// 注意仍保留的语义（写代码才知道的坑）：
    ///   * entities.X.exists 是"曾登记过"（死亡后仍 true）
    ///   * 生死判定必须用 .alive → IsAlive
    /// </summary>
    public class WorldStateReader : WorldContext
    {
        private readonly WorldState _world;
        private readonly IGameCalendar _calendar;

        /// <summary>已通过投票的决议 id 集合（由 EventEngine 写入）。</summary>
        private readonly HashSet<int> _passedVotes = new HashSet<int>();

        /// <summary>已由玩家确认的决议 id 集合（由 EventEngine 写入）。</summary>
        private readonly HashSet<int> _playerConfirmed = new HashSet<int>();

        public WorldStateReader(WorldState world, IGameCalendar calendar)
        {
            _world = world ?? throw new ArgumentNullException(nameof(world));
            _calendar = calendar;
        }

        // ---- 由 EventEngine 调用的写入点 ----

        public void MarkVotePassed(int resolutionId)
        {
            _passedVotes.Add(resolutionId);
        }

        public void MarkVoteRejected(int resolutionId)
        {
            _passedVotes.Remove(resolutionId);
        }

        public void MarkPlayerConfirmed(int resolutionId)
        {
            _playerConfirmed.Add(resolutionId);
        }

        public void ClearPlayerConfirmed(int resolutionId)
        {
            _playerConfirmed.Remove(resolutionId);
        }

        public bool IsVotePassed(int resolutionId)
        {
            return _passedVotes.Contains(resolutionId);
        }

        public bool IsPlayerConfirmed(int resolutionId)
        {
            return _playerConfirmed.Contains(resolutionId);
        }

        // ---- WorldContext · 时间 ----

        public override int Day
        {
            get { return _world.CurrentDay; }
        }

        // ---- WorldContext · 实体 ----

        public override bool Exists(string entityId)
        {
            var registry = EntityRegistry;
            return registry != null && registry.Contains(entityId);
        }

        public override bool IsAlive(string entityId)
        {
            var registry = EntityRegistry;
            return registry != null && registry.IsAlive(entityId);
        }

        public override bool IsDissolved(string entityId)
        {
            var registry = EntityRegistry;
            return registry != null && registry.IsDissolved(entityId);
        }

        // ---- WorldContext · 势力 ----

        public override bool NationExists(string nationId)
        {
            return !string.IsNullOrEmpty(nationId) && _world.GetNation(nationId) != null;
        }

        public override bool TryGetNationValue(string nationId, string field, out double value)
        {
            value = 0.0;

            var nation = _world.GetNation(nationId);
            if (nation == null) return false;   // 势力不存在 = 结构性破坏

            return TryReadNationField(nation, field, out value);
        }

        private static bool TryReadNationField(NationState n, string field, out double value)
        {
            switch (field)
            {
                case NationField.FactionHawkPower: value = n.FactionHawkPower; return true;
                case NationField.FactionDovePower: value = n.FactionDovePower; return true;
                case NationField.MinPopSensitivity: value = n.MinPopSensitivity; return true;
                case NationField.PublicWarSupport: value = n.PublicWarSupport; return true;
                case NationField.FearLevel: value = n.FearLevel; return true;
                case NationField.Stability: value = n.Stability; return true;
                case NationField.VacHawkSide: value = n.VacHawkSide; return true;
                case NationField.VacDoveSide: value = n.VacDoveSide; return true;
                case NationField.TotalForces: value = n.TotalForces; return true;
                case NationField.SupplyBurden: value = n.SupplyBurden; return true;
                case NationField.Debt: value = n.Debt; return true;
                case NationField.ThreatPerception: value = n.ThreatPerception; return true;
                case NationField.PlayerCredibility: value = n.PlayerCredibility; return true;
                case NationField.DecisionTendency: value = n.DecisionTendency; return true;
                default:
                    value = 0.0;
                    return false;
            }
        }

        /// <summary>
        /// 实体注册表（由 EventEngine 注入）。
        /// 用于判定"目标已死亡 / 已解散"（ADR-0008 D7.5 分支 B）。
        /// </summary>
        public IEntityRegistry EntityRegistry { get; set; }

        // ---- WorldContext · 特殊条件源 ----

        public override bool HasPassedVote(VoteRequirement req)
        {
            // 投票结果在 ConditionSet 内置的投票 id 上查。
            // 简化实现：VoteRequirement 不持有决议 id，由 EventEngine 在
            // 求值前把结果写进 _passedVotes（键为决议 id）。
            // 这里返回"是否有任一通过的投票"作为兜底。
            return _passedVotes.Count > 0;
        }

        public override bool HasPlayerConfirmation(PlayerConfirmation req)
        {
            return _playerConfirmed.Count > 0;
        }
    }

    /// <summary>
    /// 游戏日历（架构文档 §6 要求的唯一换算入口）。
    ///
    /// 天为唯一时间粒度（ADR-0006 D2）。
    /// </summary>
    public interface IGameCalendar
    {
        /// <summary>月的日数（用于 CheckAnchor 的月末顺延）。</summary>
        int DaysInMonth(int year, int month);

        /// <summary>绝对天 → 年月日。</summary>
        void ToDate(int absoluteDay, out int year, out int month, out int day);

        /// <summary>年月日 → 绝对天。</summary>
        int ToAbsolute(int year, int month, int day);
    }

    /// <summary>
    /// 1911-1937 历法实现（简化：每月 30 天，避免闰年复杂度）。
    ///
    /// 反设计警告：本实现用固定 30 天月，是为了让 CheckAnchor 的
    /// 日号锚定有确定性行为。若改用真实历法，必须同步 CheckAnchor 的
    /// 月末顺延逻辑，并补黄金基线测试。
    /// </summary>
    public class SimpleGameCalendar : IGameCalendar
    {
        public const int DaysPerMonth = 30;
        public const int StartYear = 1911;
        public const int StartMonth = 12;

        public int DaysInMonth(int year, int month)
        {
            return DaysPerMonth;
        }

        public void ToDate(int absoluteDay, out int year, out int month, out int day)
        {
            int zeroBased = Math.Max(0, absoluteDay);
            int totalMonths = zeroBased / DaysPerMonth;
            int dayInMonth = zeroBased % DaysPerMonth;

            int monthIndex = StartMonth - 1 + totalMonths;       // 0-based from StartMonth
            year = StartYear + (monthIndex / 12);
            month = (monthIndex % 12) + 1;
            day = dayInMonth + 1;
        }

        public int ToAbsolute(int year, int month, int day)
        {
            int monthIndex = (year - StartYear) * 12 + (month - StartMonth);
            return monthIndex * DaysPerMonth + (day - 1);
        }
    }

    /// <summary>
    /// 实体注册表接口（ADR-0008 D7.5 分支 B 的基础）。
    ///
    /// "暗杀目标都已经死亡" / "调查某某发现已死亡" —— 需要一个地方
    /// 回答"这个目标还在不在"。
    /// </summary>
    public interface IEntityRegistry
    {
        bool Contains(string entityId);
        bool IsAlive(string entityId);
        bool IsDissolved(string entityId);
        void MarkDead(string entityId);
        void MarkDissolved(string entityId);
    }

    /// <summary>
    /// 内存实体注册表（G1 stub）。
    /// </summary>
    public class EntityRegistry : IEntityRegistry
    {
        private readonly HashSet<string> _known = new HashSet<string>();
        private readonly HashSet<string> _dead = new HashSet<string>();
        private readonly HashSet<string> _dissolved = new HashSet<string>();

        public void Register(string entityId)
        {
            if (!string.IsNullOrEmpty(entityId)) _known.Add(entityId);
        }

        public bool Contains(string entityId)
        {
            return !string.IsNullOrEmpty(entityId) && _known.Contains(entityId);
        }

        public bool IsAlive(string entityId)
        {
            if (!Contains(entityId)) return false;
            return !_dead.Contains(entityId) && !_dissolved.Contains(entityId);
        }

        public bool IsDissolved(string entityId)
        {
            return !string.IsNullOrEmpty(entityId) && _dissolved.Contains(entityId);
        }

        public void MarkDead(string entityId)
        {
            if (!string.IsNullOrEmpty(entityId)) _dead.Add(entityId);
        }

        public void MarkDissolved(string entityId)
        {
            if (!string.IsNullOrEmpty(entityId)) _dissolved.Add(entityId);
        }
    }
}
