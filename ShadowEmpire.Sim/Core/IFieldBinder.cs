// IFieldBinder.cs · ShadowEmpire.Sim · 字段名 → 强类型读取 的接缝
//
// 定位：把「剧本里的字段名字符串」翻译成「对实体的强类型读取」。
// 这是**唯一**允许按名字索引实体字段的机制 —— FieldKey<T> / FieldBinding
// 提供零反射实现，WorldStateReader 的反射路径降级为兼容退路。
//
// 与 PathResolver 的分工：
//   PathResolver —— 认识 "entities.<id>.<field>" 这套**路径语法**
//   IFieldBinder —— 只认纯粹的字段名，不知道路径长什么样
//   两层都不知道对方的词汇，符合"只有一处认识路径字符串"的纪律。

using System;
using System.Collections.Generic;

namespace ShadowEmpire.Sim
{
    /// <summary>
    /// 字段绑定接缝（可选 · 2026-XX 新增）。
    ///
    /// <para>
    /// <b>为什么需要它</b>：<see cref="PathCondition"/> 从剧本 JSON 读
    /// <c>"entities.beijing.Order"</c>，运行时才知道字段名。泛型键无法从运行时
    /// 字符串构造，所以必须有一张「名字 → 强类型读取」的表。表由调用方填，
    /// 引擎只提供装配容器。
    /// </para>
    ///
    /// <para>
    /// <b>收益</b>：表是<strong>类型安全</strong>的，且能在**装配期**被完整校验
    /// （见 <see cref="FieldBinderValidator"/>）。反射路径做不到——
    /// 字段名拼错会一路静默到求值期变成 <c>ConditionStatus.Unknown</c>
    /// → 计划被判 <c>Cancelled</c>，全程零报错。
    /// </para>
    ///
    /// <para>
    /// <b>可选性</b>：不注入时 <see cref="WorldStateReader"/> 走原反射路径，
    /// 行为与本接缝引入前完全一致。
    /// </para>
    /// </summary>
    public interface IFieldBinder
    {
        /// <summary>
        /// 按字段名读实体的数值。
        /// 返回 false = 字段未登记 / 实体为 null / 实体类型与该字段绑定的类型不符。
        /// </summary>
        bool TryRead(object entity, string field, out double value);

        /// <summary>
        /// 该 binder 是否登记了这个字段名。供<strong>装配期校验</strong>使用 ——
        /// 求值期不要用它做分支（那会把脚本当代码分支，回到路径解析器的老路）。
        /// </summary>
        bool KnowsField(string field);
    }

    /// <summary>
    /// <see cref="IFieldBinder"/> 的字典实现（由调用方登记的 <see cref="FieldBinding"/> 装配）。
    ///
    /// <para>
    /// <b>它不是"引擎默认实现"</b>（接缝纪律 S-3）：本类对具体游戏**零知识** ——
    /// 它持有的绑定表完全来自调用方传进来的 <see cref="FieldBinding"/> 集合。
    /// 换句话说，引擎提供的是<strong>容器</strong>，不是<strong>词汇</strong>。
    /// </para>
    ///
    /// <para>
    /// <b>排序纪律</b>：按名字 <c>StringComparer.Ordinal</c> 索引，
    /// 字典枚举序在任何环节都不得参与决策（硬约束 6）。
    /// </para>
    /// </summary>
    public sealed class DelegateFieldBinder : IFieldBinder
    {
        private readonly Dictionary<string, FieldBinding> _bindings =
            new Dictionary<string, FieldBinding>(StringComparer.Ordinal);

        /// <param name="bindings">调用方登记的全部字段绑定。重复名字一律抛错（硬约束 5）。</param>
        public DelegateFieldBinder(IEnumerable<FieldBinding> bindings)
        {
            if (bindings == null) throw new ArgumentNullException(nameof(bindings));

            foreach (var b in bindings)
            {
                if (b == null) continue;
                if (_bindings.ContainsKey(b.Name))
                    throw new SimConfigurationException(
                        $"Duplicate field binding name: '{b.Name}'. Field names must be unique " +
                        "(condition paths resolve by name; a duplicate would be ambiguous).");
                _bindings.Add(b.Name, b);
            }
        }

        public bool TryRead(object entity, string field, out double value)
        {
            value = 0.0;
            if (entity == null || string.IsNullOrEmpty(field)) return false;

            FieldBinding b;
            if (!_bindings.TryGetValue(field, out b)) return false;
            return b.TryRead(entity, out value);
        }

        public bool KnowsField(string field)
        {
            return !string.IsNullOrEmpty(field) && _bindings.ContainsKey(field);
        }

        /// <summary>已登记的字段名，按 Ordinal 升序（稳定序，供校验报告与调试）。</summary>
        public IReadOnlyList<string> RegisteredFields()
        {
            var names = new List<string>(_bindings.Keys);
            names.Sort(StringComparer.Ordinal);
            return names;
        }
    }

    /// <summary>
    /// 装配期路径校验（2026-XX 新增）。
    ///
    /// <para>
    /// 把「剧本里字段名拼错 → 求值期静默 <c>Cancelled</c>」这条静默降级
    /// （违反硬约束 5）提前到**启动时**暴露成异常。
    /// </para>
    ///
    /// <para>
    /// <b>只校验字段名，不校验实体 id</b>：实体是动态的（势力会解散、NPC 会死），
    /// 启动时实体表可能还没填满，按 id 校验会产生假阳性。字段名是静态的，
    /// 可以且应该校验。
    /// </para>
    /// </summary>
    public static class FieldBinderValidator
    {
        /// <summary>
        /// 校验一批 <c>ICondition</c> 的字段路径是否都能被 binder 解析。
        /// 一旦有未登记字段，抛 <see cref="SimConfigurationException"/> 并列出全部问题。
        /// </summary>
        /// <param name="binder">字段绑定表（为 null 时本方法静默跳过，保留旧行为）。</param>
        /// <param name="conditions">待校验的条件集合。</param>
        /// <param name="sourceName">报错文案里的来源标识（剧本名 / 文件名等），便于定位。</param>
        /// <exception cref="SimConfigurationException">存在未登记的字段名。</exception>
        public static void ValidateConditions(IFieldBinder binder,
            IEnumerable<ICondition> conditions,
            string sourceName)
        {
            if (binder == null || conditions == null) return;   // 未启用 binder = 沿用反射，不校验

            // 排序保证报错次序与插入序无关（硬约束 6）
            var bad = new List<string>();
            foreach (var c in conditions)
            {
                if (c == null) continue;
                var pc = c as PathCondition;
                if (pc == null) continue;                        // 自定义 ICondition 不走路径语法
                if (string.IsNullOrEmpty(pc.SubjectPath)) continue;

                string entityId, field;
                if (!TrySplitEntityPath(pc.SubjectPath, out entityId, out field)) continue;

                // EntityField.Exists / Alive 是引擎自带的两个伪字段，由
                // ctx.Exists() / ctx.IsAlive() 供给，不走 binder，故豁免校验。
                if (field == EntityField.Exists || field == EntityField.Alive) continue;

                if (!binder.KnowsField(field))
                {
                    // 带条件 id —— 同一个字段名可能被多条条件引用，只有 id 能区分是哪一条
                    bad.Add(pc.SubjectPath + "  (字段未登记: '" + field + "', 条件 id: '"
                        + (pc.Id ?? "<无>") + "')");
                }
            }

            if (bad.Count == 0) return;

            bad.Sort(StringComparer.Ordinal);
            var msg = new System.Text.StringBuilder();
            msg.Append("Condition field binder validation failed for source '")
               .Append(sourceName ?? "<unknown>").Append("': ");
            msg.Append(bad.Count).Append(" path(s) reference unregistered fields.");
            for (int i = 0; i < bad.Count; i++) msg.AppendLine().Append("  - ").Append(bad[i]);

            msg.AppendLine().Append("Registered fields: ")
               .Append(JoinRegistered(binder));

            throw new SimConfigurationException(msg.ToString());
        }

        private static string JoinRegistered(IFieldBinder binder)
        {
            var d = binder as DelegateFieldBinder;
            if (d == null) return "<unknown binder>";
            var names = d.RegisteredFields();
            if (names.Count == 0) return "<none>";
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < names.Count; i++)
            {
                if (i > 0) sb.Append(", ");
                sb.Append(names[i]);
            }
            return sb.ToString();
        }

        /// <summary>
        /// 切分 <c>entities.&lt;entityId&gt;.&lt;field&gt;</c>。
        /// 返回 false = 不是三段实体路径（单段全局量、语法错误等），交由求值期处理。
        /// </summary>
        internal static bool TrySplitEntityPath(string subjectPath, out string entityId, out string field)
        {
            entityId = null;
            field = null;
            if (string.IsNullOrEmpty(subjectPath)) return false;

            var parts = subjectPath.Split('.');
            if (parts.Length != 3 || parts[0] != "entities") return false;

            entityId = parts[1];
            field = parts[2];
            return !string.IsNullOrEmpty(entityId) && !string.IsNullOrEmpty(field);
        }
    }
}
