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

        // ---- WorldContext · 实体 ----

        public override bool EntityExists(string entityId)
        {
            return !string.IsNullOrEmpty(entityId) && _world.GetEntity(entityId) != null;
        }

        public override bool TryGetEntityValue(string entityId, string field, out double value)
        {
            value = 0.0;

            var entity = _world.GetEntity(entityId);
            if (entity == null) return false;   // 实体不存在 = 结构性破坏

            // 优先走强类型绑定（零反射、无装箱）。未注入 binder 时行为与此前完全一致。
            var binder = FieldBinder;
            if (binder != null && binder.TryRead(entity, field, out value)) return true;

            return TryReadEntityField(entity, field, out value);
        }

        /// <summary>
        /// 取实体对象（供 <see cref="WorldContext"/> 的泛型查询做类型转换）。
        /// </summary>
        public override object GetEntityObject(string entityId)
        {
            return string.IsNullOrEmpty(entityId) ? null : _world.GetEntity(entityId);
        }

        /// <summary>
        /// 字段绑定接缝（可选 · 2026-XX 新增）。
        ///
        /// <para>
        /// 注入后 <see cref="TryGetEntityValue"/> 优先走强类型委托
        /// （实测 73ns/24B → 4ns/0B），并可用
        /// <see cref="FieldBinderValidator"/> 在装配期校验全部剧本路径。
        /// </para>
        ///
        /// <para>
        /// <b>为 null 时走下方反射路径</b>——既有调用方零改动。
        /// </para>
        /// </summary>
        public IFieldBinder FieldBinder { get; set; }

        /// <summary>
        /// 反射读取（<b>兼容退路</b> · 2026-XX 起不再是首选）。
        ///
        /// <para>
        /// 仅在 <see cref="FieldBinder"/> 为 null 或未登记该字段名时走到这里。
        /// 实测本路径 73 ns/op + 24 B/op（<c>double</c> 装箱），
        /// 而强类型键是 4 ns/op + 0 B/op —— 新代码应优先用
        /// <c>ctx.TryGet(FieldKey, id, out v)</c>。
        /// </para>
        ///
        /// <para>
        /// <b>已知局限</b>（本方法固有，非本类责任）：
        /// 只认 <c>float</c> / <c>double</c> / <c>int</c>；<c>long</c>、
        /// <c>decimal</c>、<c>uint</c> 一律读不到；字段名拼错也读不到 ——
        /// 两者都静默返回 false，最终表现为
        /// <c>ConditionStatus.Unknown</c> → 计划被判 <c>Cancelled</c>。
        /// 注入 <see cref="IFieldBinder"/> 后这条路径即被绕开。
        /// </para>
        ///
        /// <paramref name="e"/> 是 <c>object</c>（调用方的实体状态实例），
        /// <paramref name="field"/> 字符串映射到目标类的同名 public 属性或字段。
        /// 字段名由调用方定义，引擎不提供字段名表。
        /// </summary>
        private static bool TryReadEntityField(object e, string field, out double value)
        {
            value = 0.0;
            if (e == null || string.IsNullOrEmpty(field)) return false;

            var prop = e.GetType().GetProperty(field, BindingFlags.Public | BindingFlags.Instance);
            if (prop != null && (prop.PropertyType == typeof(float) || prop.PropertyType == typeof(double) || prop.PropertyType == typeof(int)))
            {
                value = Convert.ToDouble(prop.GetValue(e), CultureInfo.InvariantCulture);
                return true;
            }
            var fi = e.GetType().GetField(field, BindingFlags.Public | BindingFlags.Instance);
            if (fi != null && (fi.FieldType == typeof(float) || fi.FieldType == typeof(double) || fi.FieldType == typeof(int)))
            {
                value = Convert.ToDouble(fi.GetValue(e), CultureInfo.InvariantCulture);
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