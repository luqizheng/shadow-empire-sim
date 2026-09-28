using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;

namespace ShadowEmpire.Sim
{
    /// <summary>
    /// WorldContext 的具体实现（ADR-0008 D6 · 2026-09-21 接口化改造）。
    ///
    /// <para>
    /// <b>2026-XX 抽象清理</b>：删除 HasPassedVote / HasPlayerConfirmation / MarkVotePassed
    /// / MarkPlayerConfirmed / _passedVotes / _playerConfirmed 等 —— 玩家投票 / 确认
    /// 是游戏层机制，引擎不持有。
    /// </para>
    /// </summary>
    public class WorldStateReader : WorldContext
    {
        private readonly WorldState _world;

        public WorldStateReader(WorldState world)
        {
            _world = world ?? throw new ArgumentNullException(nameof(world));
        }

        // ---- WorldContext · 时间 ----

        public override int Tick
        {
            get { return _world.CurrentTick; }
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

        /// <summary>
        /// 读取势力的指定字段值（反射机制中立）。
        /// <paramref name="n"/> 是 <c>object</c>（调用方的势力状态实例），
        /// <paramref name="field"/> 字符串映射到目标类的同名 public 属性或字段。
        /// 字段名由调用方定义，引擎不提供字段名表。
        /// </summary>
        private static bool TryReadNationField(object n, string field, out double value)
        {
            value = 0.0;
            if (n == null || string.IsNullOrEmpty(field)) return false;

            var prop = n.GetType().GetProperty(field, BindingFlags.Public | BindingFlags.Instance);
            if (prop != null && (prop.PropertyType == typeof(float) || prop.PropertyType == typeof(double) || prop.PropertyType == typeof(int)))
            {
                value = Convert.ToDouble(prop.GetValue(n), CultureInfo.InvariantCulture);
                return true;
            }
            var fi = n.GetType().GetField(field, BindingFlags.Public | BindingFlags.Instance);
            if (fi != null && (fi.FieldType == typeof(float) || fi.FieldType == typeof(double) || fi.FieldType == typeof(int)))
            {
                value = Convert.ToDouble(fi.GetValue(n), CultureInfo.InvariantCulture);
                return true;
            }
            return false;
        }

        /// <summary>实体注册表（由 EventEngine 注入）。</summary>
        public IEntityRegistry EntityRegistry { get; set; }
    }

    /// <summary>
    /// 实体注册表接口（2026-XX 保留 —— 供条件系统的"实体存活"判定使用）。
    /// </summary>
    public interface IEntityRegistry
    {
        bool Contains(string entityId);
        bool IsAlive(string entityId);
        bool IsDissolved(string entityId);
        void MarkDead(string entityId);
        void MarkDissolved(string entityId);
    }

    /// <summary>内存实体注册表。</summary>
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