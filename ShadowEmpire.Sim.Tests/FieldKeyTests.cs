// FieldKeyTests.cs · ShadowEmpire.Sim.Tests · 强类型字段键 / 字段绑定接缝 测试
//
// 覆盖三块机制：
//   1. FieldKey<T> —— 零反射强类型读取（含反射读不到的两种情形）
//   2. WorldContext 泛型查询面 —— 泛型只落在方法上，既有子类无需改动
//   3. IFieldBinder / DelegateFieldBinder / FieldBinderValidator —— 名字 → 强类型读取，
//      以及装配期把「剧本字段名拼错」从静默 Cancelled 提前成启动即抛
//
// 测试纪律（CLAUDE.md）：
//   * 不读任何数据文件
//   * 字段名 / 实体 id 全部中性（alpha / beta / "a" / "b"），不依赖任何势力词汇
//   * 删掉调用方整个数据目录仍须全绿

using System;
using System.Collections.Generic;
using ShadowEmpire.Sim;
using Xunit;

namespace ShadowEmpire.Sim.Tests
{
    /// <summary>
    /// 中性实体状态桩。刻意包含两类「反射读不到」的情形：
    ///   * <c>gamma</c> 是 <c>long</c> —— 反射的类型白名单只认 float/double/int
    ///   * 没有名为 <c>Ratio</c> 的成员 —— 反射必须找到同名属性才读得到
    ///   * <c>Exists</c> 大写 —— 与引擎伪字段常量 <c>EntityField.Exists</c>（"exists"）
    ///     大小写不同，用来证明"伪字段优先"没有把真叫 exists 的实体字段也吃掉
    /// </summary>
    internal sealed class NeutralState
    {
        public double Alpha { get; set; }
        public double Beta { get; set; }
        public long Gamma { get; set; }
        public double Exists { get; set; }
    }

    internal static class NeutralField
    {
        public static readonly FieldKey<NeutralState> Alpha =
            new FieldKey<NeutralState>("alpha", x => x.Alpha);

        public static readonly FieldKey<NeutralState> Beta =
            new FieldKey<NeutralState>("beta", x => x.Beta);

        /// <summary>反射读不到：类型是 long，不在反射的类型白名单里。</summary>
        public static readonly FieldKey<NeutralState> Gamma =
            new FieldKey<NeutralState>("gamma", x => x.Gamma);

        /// <summary>反射读不到：实体上根本没有叫 Ratio 的成员。</summary>
        public static readonly FieldKey<NeutralState> Ratio =
            new FieldKey<NeutralState>("Ratio", x => x.Beta / (x.Alpha == 0.0 ? 1.0 : x.Alpha));
    }

    public class FieldKeyTests
    {
        private static WorldStateReader ReaderWith(params NeutralState[] states)
        {
            var world = new TestWorldState(7);
            for (int i = 0; i < states.Length; i++)
                world.Entities["e" + i] = states[i];

            return new WorldStateReader(world);
        }

        // =====================================================================
        // 1. FieldKey<T> 本身
        // =====================================================================

        [Fact]
        public void FieldKey_TryGet_ReadsValue()
        {
            var s = new NeutralState { Alpha = 3.0, Beta = 7.0 };
            double v;
            Assert.True(NeutralField.Alpha.TryGet(s, out v));
            Assert.Equal(3.0, v);
        }

        [Fact]
        public void FieldKey_TryGet_NullEntity_ReturnsFalse()
        {
            double v;
            Assert.False(NeutralField.Alpha.TryGet(null, out v));
            Assert.Equal(0.0, v);
        }

        [Fact]
        public void FieldKey_NullKey_ReturnsFalse()
        {
            // 未初始化的键就是 null（class 而非 struct 的好处：
            // 不存在 default 结构体那种「有实例但没委托」的半初始化态）
            double v;
            var reader = ReaderWith(new NeutralState { Alpha = 1.0 });
            Assert.False(reader.TryGet<NeutralState>(null, "e0", out v));
            Assert.False(reader.ValueAtLeast<NeutralState>(null, "e0", 0.0));
        }

        [Fact]
        public void FieldCatalog_EraseNullKey_Throws()
        {
            Assert.Throws<ArgumentNullException>(() => FieldCatalog.Erase<NeutralState>(null));
        }

        [Fact]
        public void FieldKey_IsReferenceIdentical_SoCallersCanDispatchOnIt()
        {
            // 键是身份令牌：同一单例按引用可判等，写通道据此分发。
            // （若它是 struct，ReferenceEquals 会装箱两份恒不相等 —— CA2013）
            FieldKey<NeutralState> k = NeutralField.Alpha;
            Assert.True(ReferenceEquals(k, NeutralField.Alpha));
            Assert.False(ReferenceEquals(k, NeutralField.Beta));
        }

        [Fact]
        public void FieldKey_ReadsLongField_ThatReflectionRejects()
        {
            // 反射路径的类型白名单只有 float/double/int → long 读不到。
            // 强类型键直接读得到。这条是「反射静默失败」缺陷的正面证据。
            var reader = ReaderWith(new NeutralState { Gamma = 123456789012L });

            double viaKey;
            Assert.True(reader.TryGet(NeutralField.Gamma, "e0", out viaKey));
            Assert.Equal(123456789012.0, viaKey);

            double viaReflection;
            Assert.False(reader.TryGetEntityValue("e0", "Gamma", out viaReflection));
        }

        [Fact]
        public void FieldKey_ReadsDerivedValue_WithNoMatchingMember()
        {
            // 反射必须找到同名属性；Ratio 在实体上不存在，反射读不到。
            var reader = ReaderWith(new NeutralState { Alpha = 4.0, Beta = 10.0 });

            double v;
            Assert.True(reader.TryGet(NeutralField.Ratio, "e0", out v));
            Assert.Equal(2.5, v);      // 10 / 4

            double ignored;
            Assert.False(reader.TryGetEntityValue("e0", "Ratio", out ignored));
        }

        [Fact]
        public void FieldKey_EmptyName_Throws()
        {
            Assert.Throws<ArgumentException>(() =>
                new FieldKey<NeutralState>("", x => x.Alpha));
        }

        [Fact]
        public void FieldKey_NullGetter_Throws()
        {
            Assert.Throws<ArgumentNullException>(() =>
                new FieldKey<NeutralState>("alpha", null));
        }

        // =====================================================================
        // 2. WorldContext 泛型查询面
        // =====================================================================

        [Fact]
        public void Context_Get_ReturnsTypedEntity()
        {
            var s = new NeutralState { Alpha = 1.0 };
            var reader = ReaderWith(s);

            Assert.Same(s, reader.Get<NeutralState>("e0"));
            Assert.Null(reader.Get<NeutralState>("missing"));
            Assert.Null(reader.Get<NeutralState>(null));
        }

        [Fact]
        public void Context_Get_WrongType_ReturnsNull()
        {
            var reader = ReaderWith(new NeutralState());
            Assert.Null(reader.Get<string>("e0"));
        }

        [Fact]
        public void Context_TryGet_UnknownEntity_ReturnsFalse()
        {
            var reader = ReaderWith(new NeutralState { Alpha = 5.0 });
            double v;
            Assert.False(reader.TryGet(NeutralField.Alpha, "missing", out v));
        }

        [Fact]
        public void Context_ValueAtLeast_And_AtMost()
        {
            var reader = ReaderWith(new NeutralState { Alpha = 5.0 });

            Assert.True(reader.ValueAtLeast(NeutralField.Alpha, "e0", 5.0));
            Assert.True(reader.ValueAtLeast(NeutralField.Alpha, "e0", 4.9));
            Assert.False(reader.ValueAtLeast(NeutralField.Alpha, "e0", 5.1));

            Assert.True(reader.ValueAtMost(NeutralField.Alpha, "e0", 5.0));
            Assert.False(reader.ValueAtMost(NeutralField.Alpha, "e0", 4.9));

            // 实体不存在时两项都 false（不抛异常）
            Assert.False(reader.ValueAtLeast(NeutralField.Alpha, "missing", 0.0));
            Assert.False(reader.ValueAtMost(NeutralField.Alpha, "missing", 100.0));
        }

        [Fact]
        public void Context_GenericSurface_IsOptional_ForExistingSubclasses()
        {
            // 证明「新增成员全部非抽象」：一个不覆写 GetEntityObject 的
            // 既有式子类无需任何改动即可编译，且泛型方法安全返回 false。
            var legacy = new LegacyContext();

            double v;
            Assert.Null(legacy.Get<NeutralState>("a"));
            Assert.Null(legacy.GetEntityObject("a"));
            Assert.False(legacy.TryGet(NeutralField.Alpha, "a", out v));
            Assert.False(legacy.ValueAtLeast(NeutralField.Alpha, "a", 0.0));
            Assert.Equal(42, legacy.Tick);
        }

        /// <summary>模拟「本接缝引入前就存在的」WorldContext 子类写法。</summary>
        private sealed class LegacyContext : WorldContext
        {
            public override int Tick { get { return 42; } }
            public override bool Exists(string entityId) { return false; }
            public override bool IsAlive(string entityId) { return false; }
            public override bool IsDissolved(string entityId) { return false; }
            public override bool EntityExists(string entityId) { return false; }
            public override bool TryGetEntityValue(string entityId, string field, out double value)
            {
                value = 0.0;
                return false;
            }
        }

        // =====================================================================
        // 3. IFieldBinder 接缝
        // =====================================================================

        private static DelegateFieldBinder NewBinder()
        {
            return new DelegateFieldBinder(new[]
            {
                FieldCatalog.Erase(NeutralField.Alpha),
                FieldCatalog.Erase(NeutralField.Beta),
                FieldCatalog.Erase(NeutralField.Gamma),
            });
        }

        [Fact]
        public void Binder_ReadsRegisteredField()
        {
            var reader = ReaderWith(new NeutralState { Alpha = 9.0 });
            reader.FieldBinder = NewBinder();

            double v;
            Assert.True(reader.TryGetEntityValue("e0", "alpha", out v));
            Assert.Equal(9.0, v);
        }

        [Fact]
        public void Binder_TakesPrecedence_OverReflection()
        {
            // beta 的字段名在反射下是 "Beta"（大写），binder 登记的是 "beta"。
            // 走 binder 时大小写敏感地命中 "beta"，不走反射。
            var reader = ReaderWith(new NeutralState { Beta = 6.0 });
            reader.FieldBinder = NewBinder();

            double v;
            Assert.True(reader.TryGetEntityValue("e0", "beta", out v));
            Assert.Equal(6.0, v);
        }

        [Fact]
        public void Binder_UnknownField_FallsBackToReflection()
        {
            // binder 未登记但反射读得到 → 退路仍然有效（向后兼容的关键）
            var reader = ReaderWith(new NeutralState { Beta = 6.0 });
            reader.FieldBinder = NewBinder();

            double v;
            Assert.True(reader.TryGetEntityValue("e0", "Beta", out v));
            Assert.Equal(6.0, v);
        }

        [Fact]
        public void Binder_UnknownField_ReturnsFalse_WhenReflectionAlsoFails()
        {
            var reader = ReaderWith(new NeutralState());
            reader.FieldBinder = NewBinder();

            double v;
            Assert.False(reader.TryGetEntityValue("e0", "nope", out v));
            Assert.False(reader.TryGetEntityValue("missing", "alpha", out v));
        }

        [Fact]
        public void Binder_WrongEntityType_ReturnsFalse_NotGarbage()
        {
            var world = new TestWorldState(7);
            world.Entities["e0"] = "a string, not NeutralState";
            var reader = new WorldStateReader(world) { FieldBinder = NewBinder() };

            double v;
            Assert.False(reader.TryGetEntityValue("e0", "alpha", out v));
        }

        [Fact]
        public void Reader_WithoutBinder_StillUsesReflection()
        {
            // 零破坏回归：不注入 binder 时行为与本接缝引入前完全一致
            var reader = ReaderWith(new NeutralState { Alpha = 11.0 });

            double v;
            Assert.True(reader.TryGetEntityValue("e0", "Alpha", out v));
            Assert.Equal(11.0, v);
        }

        [Fact]
        public void Binder_NullBindings_Throws()
        {
            Assert.Throws<ArgumentNullException>(() => new DelegateFieldBinder(null));
        }

        [Fact]
        public void Binder_DuplicateFieldName_Throws()
        {
            // 硬约束 5：重复登记一律抛错，不静默覆盖
            var ex = Assert.Throws<SimConfigurationException>(() =>
                new DelegateFieldBinder(new[]
                {
                    FieldCatalog.Erase(NeutralField.Alpha),
                    FieldCatalog.Erase(NeutralField.Alpha),
                }));
            Assert.Contains("alpha", ex.Message);
        }

        [Fact]
        public void Binder_RegisteredFields_AreOrdinalSorted()
        {
            var fields = NewBinder().RegisteredFields();
            Assert.Equal(new[] { "alpha", "beta", "gamma" }, fields);
        }

        [Fact]
        public void Binder_KnowsField_ReflectsRegistration()
        {
            var binder = NewBinder();
            Assert.True(binder.KnowsField("alpha"));
            Assert.False(binder.KnowsField("Alpha"));
            Assert.False(binder.KnowsField(null));
            Assert.False(binder.KnowsField(""));
        }

        // =====================================================================
        // 4. FieldBinderValidator —— 装配期把静默降级提前成异常
        // =====================================================================

        private static List<ICondition> Conds(params string[] paths)
        {
            var list = new List<ICondition>();
            for (int i = 0; i < paths.Length; i++)
                list.Add(new PathCondition("c" + i, paths[i], ConditionOp.Gte, 1.0));
            return list;
        }

        [Fact]
        public void Validator_AllPathsRegistered_DoesNotThrow()
        {
            FieldBinderValidator.ValidateConditions(
                NewBinder(), Conds("entities.a.alpha", "entities.b.beta", "tick"), "test");
        }

        [Fact]
        public void Validator_UnregisteredField_Throws()
        {
            // 这正是反射路径下的静默降级：拼错的字段名一路走到求值期
            // 变成 ConditionStatus.Unknown → 计划被判 Cancelled，零报错。
            var ex = Assert.Throws<SimConfigurationException>(() =>
                FieldBinderValidator.ValidateConditions(
                    NewBinder(), Conds("entities.a.alfa"), "test"));

            Assert.Contains("alfa", ex.Message);
            Assert.Contains("test", ex.Message);
        }

        [Fact]
        public void Validator_ReportsEveryBadPath_InOrdinalOrder()
        {
            var ex = Assert.Throws<SimConfigurationException>(() =>
                FieldBinderValidator.ValidateConditions(
                    NewBinder(), Conds("entities.a.zeta", "entities.a.alfa"), "test"));

            int iAlfa = ex.Message.IndexOf("alfa");
            int iZeta = ex.Message.IndexOf("zeta");
            Assert.True(iAlfa > 0 && iZeta > iAlfa, "报错顺序必须与插入序无关（硬约束 6）");
        }

        [Fact]
        public void Validator_Exempts_EngineOwnedExistsAndAliveFields()
        {
            // EntityField 是引擎自带的伪字段，由 ctx.Exists / ctx.IsAlive 供给，
            // 不经 binder —— 不应被判为「未登记」。
            FieldBinderValidator.ValidateConditions(
                NewBinder(),
                Conds("entities.a.exists", "entities.a.alive", "entities.a.alpha"),
                "test");
        }

        [Fact]
        public void Validator_NullBinder_SkipsValidation()
        {
            // 未启用 binder = 沿用反射退路，不做校验（否则旧剧本会凭空报错）
            FieldBinderValidator.ValidateConditions(
                null, Conds("entities.a.anything"), "test");
        }

        [Fact]
        public void Validator_NullConditions_DoesNotThrow()
        {
            FieldBinderValidator.ValidateConditions(NewBinder(), null, "test");
        }

        [Fact]
        public void Validator_IgnoresNonPathConditions()
        {
            // 自定义 ICondition 不走路径语法，校验器不得碰它
            FieldBinderValidator.ValidateConditions(
                NewBinder(), new List<ICondition> { new AlwaysCondition() }, "test");
        }

        [Fact]
        public void Validator_IgnoresGlobalScalarPaths()
        {
            FieldBinderValidator.ValidateConditions(NewBinder(), Conds("tick"), "test");
        }

        [Fact]
        public void Validator_RegisteredFieldList_IsIncludedInErrorMessage()
        {
            var ex = Assert.Throws<SimConfigurationException>(() =>
                FieldBinderValidator.ValidateConditions(NewBinder(), Conds("entities.a.alfa"), "test"));
            Assert.Contains("alpha, beta, gamma", ex.Message);
        }

        // =====================================================================
        // 5. binder 接进 PathCondition 的端到端路径
        // =====================================================================

        [Fact]
        public void PathCondition_WithBinder_EvaluatesThroughStronglyTypedPath()
        {
            var reader = ReaderWith(new NeutralState { Alpha = 50.0 });
            reader.FieldBinder = NewBinder();

            var hit = new PathCondition("c", "entities.e0.alpha", ConditionOp.Gte, 50.0);
            Assert.True(hit.IsMatch(reader));
            Assert.Equal(ConditionStatus.Match, hit.EvaluateDetail(reader).Status);

            var miss = new PathCondition("c", "entities.e0.alpha", ConditionOp.Gte, 51.0);
            Assert.Equal(ConditionStatus.Mismatch, miss.EvaluateDetail(reader).Status);
        }

        [Fact]
        public void PathCondition_UnknownEntity_ReportsUnknown_NotMatch()
        {
            var reader = ReaderWith(new NeutralState { Alpha = 50.0 });
            reader.FieldBinder = NewBinder();

            var c = new PathCondition("c", "entities.missing.alpha", ConditionOp.Gte, 1.0);
            Assert.Equal(ConditionStatus.Unknown, c.EvaluateDetail(reader).Status);
            Assert.False(c.IsMatch(reader));
        }

        // -----------------------------------------------------------------
        // 6. 引擎自带伪字段 .exists / .alive（EntityField）
        //
        // 回归背景：PathResolver.TryResolve 里"伪字段块"与"实体字段块"的守卫
        // 字节级相同（parts.Length == 3 && parts[0] == "entities"），实体字段块
        // 先行 return ⇒ 伪字段块恒不执行。后果：文档化的
        // "entities.<id>.exists" / ".alive" 落到 TryGetEntityValue 去反射查找
        // 一个名为 exists 的属性 → false → ConditionStatus.Unknown
        // → EventEngine 把计划判 Cancelled。零报错的静默降级。
        // 而 FieldBinderValidator 还把这两个名字**豁免**在校验之外
        // （前提就是"引擎侧有处理者"）—— 于是没有任何一层会暴露问题。
        // -----------------------------------------------------------------

        private static WorldStateReader ReaderWithRegistry(out EntityRegistry registry)
        {
            var reader = ReaderWith(new NeutralState { Alpha = 1.0 });
            registry = new EntityRegistry();
            registry.Register("e0");
            reader.EntityRegistry = registry;
            return reader;
        }

        [Fact]
        public void PathCondition_ExistsPseudoField_ResolvesThroughEntityRegistry()
        {
            EntityRegistry registry;
            var reader = ReaderWithRegistry(out registry);

            var hit = new PathCondition("c", "entities.e0.exists", ConditionOp.Gte, 1.0);
            Assert.Equal(ConditionStatus.Match, hit.EvaluateDetail(reader).Status);
            Assert.True(hit.IsMatch(reader));

            var miss = new PathCondition("c", "entities.nope.exists", ConditionOp.Gte, 1.0);
            Assert.Equal(ConditionStatus.Mismatch, miss.EvaluateDetail(reader).Status);
            Assert.False(miss.IsMatch(reader));
        }

        [Fact]
        public void PathCondition_AlivePseudoField_DistinguishesDeadFromMissing()
        {
            EntityRegistry registry;
            var reader = ReaderWithRegistry(out registry);

            var alive = new PathCondition("c", "entities.e0.alive", ConditionOp.Gte, 1.0);
            Assert.Equal(ConditionStatus.Match, alive.EvaluateDetail(reader).Status);

            // 死了但仍在册 —— exists=1 / alive=0，两个伪字段必须分得开
            registry.MarkDead("e0");
            Assert.Equal(ConditionStatus.Match,
                new PathCondition("c", "entities.e0.exists", ConditionOp.Gte, 1.0)
                    .EvaluateDetail(reader).Status);
            Assert.Equal(ConditionStatus.Mismatch, alive.EvaluateDetail(reader).Status);
        }

        [Fact]
        public void PathCondition_PseudoFields_DoNotShadowRealFields()
        {
            // 修正方式必须是"伪字段优先"而不是改守卫条件 ——
            // 一个真的叫 exists 的实体字段仍应走 TryGetEntityValue。
            var reader = ReaderWith(new NeutralState { Exists = 9.0 });
            reader.FieldBinder = NewBinder();

            var real = new PathCondition("c", "entities.e0.Exists", ConditionOp.Gte, 5.0);
            Assert.Equal(ConditionStatus.Match, real.EvaluateDetail(reader).Status);
        }

        private sealed class AlwaysCondition : ICondition
        {
            public string Id { get { return "always"; } }
            public string Describe() { return "always"; }
            public bool IsMatch(WorldContext ctx) { return true; }
        }
    }
}
