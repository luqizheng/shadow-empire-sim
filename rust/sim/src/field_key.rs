//! `FieldKey<T>` / `FieldBinding` / `FieldCatalog` 移植 —— 零反射强类型字段键。
//!
//! 源文件:`ShadowEmpire.Sim/Core/FieldKey.cs`。引擎**不提供任何字段名**,
//! 具体键全部由调用方定义(通用性纪律);本模块只是空壳机制。
//!
//! 移植映射(显式差异详见 rust/PORTING.md):
//! * C# `Func<T,double>` → `Arc<dyn Fn(&T) -> f64>`;
//! * C# "getter 为 null 抛 `ArgumentNullException`" → 不可表示,该异常类整体消失;
//! * C# 空名抛 `ArgumentException` → [`FieldKey::new`] 返回 `Err`;
//! * C# 键按 `ReferenceEquals` 判身份 → Rust 按 `name` 判等
//!   (键名在目录内唯一是调用方契约,由将来的 binder 装配期校验兜底);
//! * `TryGet(entity, out value)` 的 out 参数 → 返回 [`Option`]。

use std::any::Any;
use std::sync::Arc;

use crate::error::SimError;

/// 强类型字段键:把「实体类型 + 字段」绑成一个编译期可校验的读句柄。
///
/// 调用方在**自己的**键表里定义全部键(引擎不持有"实体有哪些字段"的知识):
///
/// ```
/// use shadow_empire_sim::field_key::FieldKey;
///
/// struct Nation { order: f64, coin: f64, debt: f64 }
///
/// // 派生量:反射永远读不出来(实体上没这个属性),这里可以
/// let debt_ratio = FieldKey::new("DebtRatio", |x: &Nation| x.coin - x.debt).unwrap();
///
/// let n = Nation { order: 3.0, coin: 100.0, debt: 40.0 };
/// assert_eq!(debt_ratio.try_get(Some(&n)), Some(60.0));
/// ```
pub struct FieldKey<T> {
    name: String,
    get: Arc<dyn Fn(&T) -> f64>,
}

impl<T> FieldKey<T> {
    /// `name` 大小写敏感,与剧本写法一致;空名报错(硬约束 5)。
    /// getter 允许是**派生表达式**,不限于同名属性。
    pub fn new(
        name: impl Into<String>,
        get: impl Fn(&T) -> f64 + 'static,
    ) -> Result<Self, SimError> {
        let name = name.into();
        if name.is_empty() {
            return Err(SimError::InvalidArgument(
                "FieldKey name must be non-empty.".to_string(),
            ));
        }
        Ok(FieldKey {
            name,
            get: Arc::new(get),
        })
    }

    /// 字段名。唯一保留字符串的地方,服务于数据驱动剧本的
    /// `entities.<id>.<field>` 路径绑定;代码内部一律走 [`FieldKey::try_get`],
    /// 不再按名字查找。
    #[must_use]
    pub fn name(&self) -> &str {
        &self.name
    }

    /// 读取。`None` = 实体为 null —— C# 的 null 实体在调用点表达为
    /// [`Option`](`None` 入参恒得 `None`)。
    #[must_use]
    pub fn try_get(&self, entity: Option<&T>) -> Option<f64> {
        let entity = entity?;
        Some((self.get)(entity))
    }
}

impl<T> Clone for FieldKey<T> {
    fn clone(&self) -> Self {
        FieldKey {
            name: self.name.clone(),
            get: Arc::clone(&self.get),
        }
    }
}

impl<T> PartialEq for FieldKey<T> {
    /// 键是身份令牌:C# 靠单例引用相等(`ReferenceEquals`),Rust 按
    /// 不可变键名判等(同一目录内键名唯一是调用方契约)。
    fn eq(&self, other: &Self) -> bool {
        self.name == other.name
    }
}
impl<T> Eq for FieldKey<T> {}

impl<T> std::fmt::Debug for FieldKey<T> {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        f.debug_struct("FieldKey")
            .field("name", &self.name)
            .finish()
    }
}

/// 擦除后的读取委托:对类型擦除的实体读值,返回 NaN = 读不出(哨兵约定)。
type ErasedGetter = Arc<dyn Fn(&dyn Any) -> f64>;

/// 擦除泛型后的字段绑定 —— 让 binder 能按名字索引而不携带 `T`。
/// 常规入口是 [`field_catalog::erase`]。
///
/// **约定**:读取委托返回 `f64::NAN` 表示"该实体上读不出这个值"
/// (C# 9 委托写不了 out 参数而选的哨兵;Rust 侧保留该哨兵,
/// [`FieldBinding::try_read`] 据此返回 `None`)。
pub struct FieldBinding {
    name: String,
    get: ErasedGetter,
}

impl FieldBinding {
    /// 直连构造,空名报错。
    pub fn new(
        name: impl Into<String>,
        get: impl Fn(&dyn Any) -> f64 + 'static,
    ) -> Result<Self, SimError> {
        let name = name.into();
        if name.is_empty() {
            return Err(SimError::InvalidArgument(
                "FieldBinding name must be non-empty.".to_string(),
            ));
        }
        Ok(FieldBinding {
            name,
            get: Arc::new(get),
        })
    }

    /// 字段名(与 [`FieldKey::name`] 一致)。
    #[must_use]
    pub fn name(&self) -> &str {
        &self.name
    }

    /// 对实体读值。`None` = 实体为 null / 类型不匹配 / 委托返回 NaN。
    #[must_use]
    pub fn try_read(&self, entity: Option<&dyn Any>) -> Option<f64> {
        let value = (self.get)(entity?);
        if value.is_nan() {
            None
        } else {
            Some(value)
        }
    }
}

/// 字段键工具集:把强类型键擦除成可按名字索引的绑定,供 binder 装配。
pub mod field_catalog {
    use super::*;

    /// 把强类型键擦除成名字索引的绑定。
    ///
    /// 实体类型不是 `T` 时读不到值 —— 调用方若把不同实体类型的键混在一张表里,
    /// 装配期应当由 binder 的类型/重名检查暴露,而不是等到求值期静默返回 `None`
    /// (与 C# 版注释同一纪律)。C# 的 `Erase(null)` 抛参数异常在 Rust
    /// 不可表示 —— 入参 `&FieldKey<T>` 类型上非空。
    pub fn erase<T: 'static>(key: &FieldKey<T>) -> FieldBinding {
        let get = Arc::clone(&key.get);
        FieldBinding {
            name: key.name.clone(),
            get: Arc::new(move |e: &dyn Any| match e.downcast_ref::<T>() {
                Some(typed) => get(typed),
                None => f64::NAN,
            }),
        }
    }
}

/// 强类型键的擦除面(C# `WorldContext.TryGet<T>` 泛型方法的 dyn 安全桥)。
///
/// C# 泛型只落在方法上;Rust trait 方法不能带泛型,故引擎侧(条件求值、
/// reader)经本 trait 以 `&dyn` 携带键,`FieldKey<T>` 实现它 —— 类型参数
/// 由构造点的具体 `FieldKey<T>` 提供,传染成本为零(与 C# 同一条纪律)。
pub trait ErasedFieldKey {
    /// 字段名(与 [`FieldKey::name`] 一致)。
    fn key_name(&self) -> &str;

    /// 对类型擦除的实体读值。`None` = 实体类型不匹配
    /// (对应 C# `GetEntityObject(id) as T` 得 null → TryGet false)。
    fn read_erased(&self, entity: &dyn Any) -> Option<f64>;
}

impl<T: 'static> ErasedFieldKey for FieldKey<T> {
    fn key_name(&self) -> &str {
        &self.name
    }

    fn read_erased(&self, entity: &dyn Any) -> Option<f64> {
        let typed = entity.downcast_ref::<T>()?;
        self.try_get(Some(typed))
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    // 中性实体桩(与 FieldKeyTests 的 NeutralState 对齐;字段名中性,
    // 不依赖任何势力词汇 —— 测试纪律)。
    struct NeutralState {
        alpha: f64,
        beta: f64,
        gamma: i64,
    }

    fn keys() -> (
        FieldKey<NeutralState>,
        FieldKey<NeutralState>,
        FieldKey<NeutralState>,
        FieldKey<NeutralState>,
    ) {
        (
            FieldKey::new("alpha", |x: &NeutralState| x.alpha).unwrap(),
            FieldKey::new("beta", |x: &NeutralState| x.beta).unwrap(),
            FieldKey::new("gamma", |x: &NeutralState| x.gamma as f64).unwrap(),
            FieldKey::new("Ratio", |x: &NeutralState| {
                x.beta / if x.alpha == 0.0 { 1.0 } else { x.alpha }
            })
            .unwrap(),
        )
    }

    // 移植自 FieldKeyTests.FieldKey_TryGet_ReadsValue
    #[test]
    fn try_get_reads_value() {
        let (alpha, _, _, _) = keys();
        let s = NeutralState {
            alpha: 3.0,
            beta: 7.0,
            gamma: 0,
        };
        assert_eq!(alpha.try_get(Some(&s)), Some(3.0));
    }

    // 移植自 FieldKeyTests.FieldKey_TryGet_NullEntity_ReturnsFalse
    #[test]
    fn try_get_null_entity_returns_none() {
        // C# 的 out value 置 0 在 Rust 用 Option 表达"没有值",不造默认值。
        let (alpha, _, _, _) = keys();
        assert_eq!(alpha.try_get(None), None);
    }

    // 移植自 FieldKeyTests.FieldKey_IsReferenceIdentical_SoCallersCanDispatchOnIt
    #[test]
    fn keys_compare_by_name() {
        // C# 靠单例 ReferenceEquals 判身份;Rust 借移植改为按名判等(差异表 #3)。
        let (alpha, beta, _, _) = keys();
        assert_eq!(alpha, alpha.clone());
        assert_ne!(alpha, beta);
    }

    // 移植自 FieldKeyTests.FieldKey_EmptyName_Throws
    #[test]
    fn empty_name_is_rejected() {
        assert!(FieldKey::<NeutralState>::new("", |x: &NeutralState| x.alpha).is_err());
    }

    // C# FieldKey_NullGetter_Throws 在 Rust 无对应物:getter 是 Arc<dyn Fn>,
    // 类型系统保证非空 —— 整个 ArgumentNullException 类在移植中消失。

    // 移植自 FieldKeyTests.FieldKey_ReadsDerivedValue_WithNoMatchingMember
    #[test]
    fn derived_value_with_no_matching_member_reads_fine() {
        // C# 反射必须找到同名属性,派生量读不到;Rust 没有反射,
        // 派生表达式是唯一路径,天然支持(这正是强类型键的动机)。
        let (_, _, _, ratio) = keys();
        let s = NeutralState {
            alpha: 4.0,
            beta: 10.0,
            gamma: 0,
        };
        assert_eq!(ratio.try_get(Some(&s)), Some(2.5)); // 10 / 4
    }

    // 移植自 FieldKeyTests.FieldKey_ReadsLongField_ThatReflectionRejects
    #[test]
    fn long_field_reads_through_key() {
        // C# 侧:long 不在反射白名单 → 反射静默读不到,强类型键读得到。
        // Rust 无反射:强类型键是唯一路径,语义照旧。
        let (_, _, gamma, _) = keys();
        let s = NeutralState {
            alpha: 0.0,
            beta: 0.0,
            gamma: 123456789012,
        };
        assert_eq!(gamma.try_get(Some(&s)), Some(123456789012.0));
    }

    // 移植自 FieldKeyTests.Binder_ReadsRegisteredField 的 erase 半边
    #[test]
    fn erase_reads_typed_value() {
        let (alpha, _, _, _) = keys();
        let binding = field_catalog::erase(&alpha);
        assert_eq!(binding.name(), "alpha");
        let s = NeutralState {
            alpha: 9.0,
            beta: 0.0,
            gamma: 0,
        };
        assert_eq!(binding.try_read(Some(&s)), Some(9.0));
    }

    // 移植自 FieldKeyTests.Binder_WrongEntityType_ReturnsFalse_NotGarbage
    #[test]
    fn erase_wrong_entity_type_returns_none_not_garbage() {
        let (alpha, _, _, _) = keys();
        let binding = field_catalog::erase(&alpha);
        let impostor: &dyn Any = &"a string, not NeutralState";
        assert_eq!(binding.try_read(Some(impostor)), None);
        assert_eq!(binding.try_read(None), None);
    }

    #[test]
    fn erase_nan_sentinel_means_unreadable() {
        // FieldBinding 哨兵约定:委托返回 NaN = 读不出。
        let key = FieldKey::<NeutralState>::new("hole", |_| f64::NAN).unwrap();
        let binding = field_catalog::erase(&key);
        let s = NeutralState {
            alpha: 1.0,
            beta: 1.0,
            gamma: 0,
        };
        assert_eq!(binding.try_read(Some(&s)), None);
    }

    // 移植自 FieldKeyTests.FieldCatalog_EraseNullKey_Throws 的失败面:
    // Rust 入参 &FieldKey 非空,不可表示;空名仍在 FieldBinding::new 拦截。
    #[test]
    fn empty_binding_name_rejected() {
        assert!(FieldBinding::new("", |_| 0.0).is_err());
    }
}
