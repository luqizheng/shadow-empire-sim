//! `IFieldBinder.cs` 移植 —— 字段名 → 强类型读取 的接缝。
//!
//! 定位:把「剧本里的字段名字符串」翻译成「对实体的强类型读取」。
//! 这是**唯一**允许按名字索引实体字段的机制 —— FieldKey / FieldBinding
//! 提供零反射实现,`WorldState::try_read_field` 降级为兼容退路。
//!
//! 与 PathResolver 的分工:PathResolver 认识 `entities.<id>.<field>` 路径语法;
//! 本模块只认纯粹的字段名。两层都不知道对方的词汇。

use std::any::Any;
use std::collections::BTreeMap;
use std::rc::Rc;

use crate::compat::ordinal_cmp;
use crate::error::SimError;
use crate::field_key::FieldBinding;
use crate::world::world_state::entity_field;

/// 字段绑定接缝(可选)。
///
/// 不注入时 `WorldStateReader` 走 `try_read_field` 退路,行为与本接缝
/// 引入前完全一致。
pub trait FieldBinder {
    /// 按字段名读实体的数值。
    /// `None` = 字段未登记 / 实体为 null / 实体类型与该字段绑定的类型不符。
    fn try_read(&self, entity: Option<&dyn Any>, field: &str) -> Option<f64>;

    /// 该 binder 是否登记了这个字段名。供**装配期校验**使用 ——
    /// 求值期不要用它做分支。
    fn knows_field(&self, field: Option<&str>) -> bool;

    /// 已登记的字段名(按 Ordinal 升序)。非字典实现返回 `None`
    /// (校验报告显示 `<unknown binder>`,与 C# `JoinRegistered` 同语义)。
    fn registered_fields(&self) -> Option<Vec<String>> {
        None
    }
}

/// [`FieldBinder`] 的字典实现(由调用方登记的 [`FieldBinding`] 装配)。
///
/// **它不是"引擎默认实现"**(接缝纪律 S-3):本类对具体游戏**零知识** ——
/// 它持有的绑定表完全来自调用方传进来的绑定集合。引擎提供的是**容器**,不是**词汇**。
pub struct DelegateFieldBinder {
    bindings: BTreeMap<String, FieldBinding>,
}

impl std::fmt::Debug for DelegateFieldBinder {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        f.debug_struct("DelegateFieldBinder")
            .field("fields", &self.bindings.keys().collect::<Vec<_>>())
            .finish()
    }
}

impl DelegateFieldBinder {
    /// # Errors
    /// 重复名字一律报错(硬约束 5,不静默覆盖)。
    pub fn new(bindings: Vec<FieldBinding>) -> Result<Self, SimError> {
        let mut map: BTreeMap<String, FieldBinding> = BTreeMap::new();
        for b in bindings {
            let name = b.name().to_string();
            if map.contains_key(&name) {
                return Err(SimError::Configuration(format!(
                    "Duplicate field binding name: '{name}'. Field names must be unique \
                     (condition paths resolve by name; a duplicate would be ambiguous)."
                )));
            }
            map.insert(name, b);
        }
        Ok(DelegateFieldBinder { bindings: map })
    }

    /// 已登记的字段名,按 Ordinal 升序(稳定序,供校验报告与调试)。
    #[must_use]
    pub fn registered_fields(&self) -> Vec<String> {
        let mut names: Vec<String> = self.bindings.keys().cloned().collect();
        names.sort_by(|a, b| ordinal_cmp(a, b));
        names
    }
}

impl FieldBinder for DelegateFieldBinder {
    fn try_read(&self, entity: Option<&dyn Any>, field: &str) -> Option<f64> {
        let entity = entity?;
        if field.is_empty() {
            return None;
        }
        let b = self.bindings.get(field)?;
        b.try_read(Some(entity))
    }

    fn knows_field(&self, field: Option<&str>) -> bool {
        let Some(f) = field else { return false };
        !f.is_empty() && self.bindings.contains_key(f)
    }

    fn registered_fields(&self) -> Option<Vec<String>> {
        Some(DelegateFieldBinder::registered_fields(self))
    }
}

/// 装配期路径校验:把「剧本里字段名拼错 → 求值期静默 Cancelled」这条
/// 静默降级(违反硬约束 5)提前到**启动时**暴露。
///
/// **只校验字段名,不校验实体 id**:实体是动态的(势力会解散、NPC 会死),
/// 启动时实体表可能还没填满,按 id 校验会产生假阳性。字段名是静态的。
pub struct FieldBinderValidator;

impl FieldBinderValidator {
    /// 校验一批条件的字段路径是否都能被 binder 解析。
    /// 一旦有未登记字段,返回 [`SimError::Configuration`] 并列出全部问题。
    ///
    /// `binder` 为 `None` 时静默跳过(未启用 binder = 沿用退路,不校验,
    /// 否则旧剧本会凭空报错)。
    pub fn validate_conditions(
        binder: Option<&dyn FieldBinder>,
        conditions: &[Rc<dyn crate::core::conditions::Condition>],
        source_name: Option<&str>,
    ) -> Result<(), SimError> {
        use crate::compat::ordinal_cmp;
        use crate::core::path_condition::PathCondition;

        let Some(binder) = binder else { return Ok(()) };

        let mut bad: Vec<String> = Vec::new();
        for c in conditions {
            let Some(pc) = c.as_any().downcast_ref::<PathCondition>() else {
                continue; // 自定义条件不走路径语法
            };
            let Some(sp) = pc.subject_path.as_deref() else {
                continue;
            };
            if sp.is_empty() {
                continue;
            }

            let Some((_, field)) = try_split_entity_path(Some(sp)) else {
                continue;
            };

            // exists / alive 是引擎自带的两个伪字段,由 ctx.exists()/is_alive()
            // 供给,不走 binder,故豁免校验。
            if field == entity_field::EXISTS || field == entity_field::ALIVE {
                continue;
            }

            if !binder.knows_field(Some(&field)) {
                // 带条件 id —— 同一个字段名可能被多条条件引用,只有 id 能区分
                bad.push(format!(
                    "{sp}  (字段未登记: '{field}', 条件 id: '{}')",
                    pc.id.as_deref().unwrap_or("<无>")
                ));
            }
        }

        if bad.is_empty() {
            return Ok(());
        }

        // 排序保证报错次序与插入序无关(硬约束 6)
        bad.sort_by(|a, b| ordinal_cmp(a, b));
        let mut msg = format!(
            "Condition field binder validation failed for source '{}': ",
            source_name.unwrap_or("<unknown>")
        );
        msg.push_str(&format!(
            "{} path(s) reference unregistered fields.",
            bad.len()
        ));
        for b in &bad {
            msg.push_str("\n  - ");
            msg.push_str(b);
        }
        msg.push_str("\nRegistered fields: ");
        msg.push_str(&join_registered(binder));
        Err(SimError::Configuration(msg))
    }
}

fn join_registered(binder: &dyn FieldBinder) -> String {
    let Some(names) = binder.registered_fields() else {
        return "<unknown binder>".to_string();
    };
    if names.is_empty() {
        return "<none>".to_string();
    }
    names.join(", ")
}

/// 切分 `entities.<entityId>.<field>`。
/// `None` = 不是三段实体路径(单段全局量、语法错误等),交由求值期处理。
#[must_use]
pub fn try_split_entity_path(subject_path: Option<&str>) -> Option<(String, String)> {
    let path = subject_path?;
    if path.is_empty() {
        return None;
    }
    let parts: Vec<&str> = path.split('.').collect();
    if parts.len() != 3 || parts[0] != "entities" {
        return None;
    }
    if parts[1].is_empty() || parts[2].is_empty() {
        return None;
    }
    Some((parts[1].to_string(), parts[2].to_string()))
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::field_key::field_catalog;

    struct Nation {
        order: f64,
        morale: f64,
    }

    fn binder() -> DelegateFieldBinder {
        let order: crate::field_key::FieldKey<Nation> =
            crate::field_key::FieldKey::new("alpha", |x: &Nation| x.order).unwrap();
        let morale: crate::field_key::FieldKey<Nation> =
            crate::field_key::FieldKey::new("beta", |x: &Nation| x.morale).unwrap();
        DelegateFieldBinder::new(vec![
            field_catalog::erase(&order),
            field_catalog::erase(&morale),
        ])
        .unwrap()
    }

    #[test]
    fn binder_reads_registered_field() {
        let b = binder();
        let n = Nation {
            order: 9.0,
            morale: 0.0,
        };
        assert_eq!(b.try_read(Some(&n), "alpha"), Some(9.0));
        assert_eq!(b.try_read(Some(&n), "nope"), None);
        assert_eq!(b.try_read(None, "alpha"), None);
        assert!(b.knows_field(Some("beta")));
        assert!(!b.knows_field(Some("Beta")), "大小写敏感(Ordinal)");
        assert!(!b.knows_field(None));
        assert!(!b.knows_field(Some("")));
    }

    #[test]
    fn duplicate_binding_name_is_rejected() {
        // 硬约束 5:重复登记一律报错,不静默覆盖
        let order: crate::field_key::FieldKey<Nation> =
            crate::field_key::FieldKey::new("alpha", |x: &Nation| x.order).unwrap();
        let err = DelegateFieldBinder::new(vec![
            field_catalog::erase(&order),
            field_catalog::erase(&order),
        ])
        .unwrap_err();
        assert!(err.to_string().contains("alpha"));
    }

    #[test]
    fn registered_fields_are_ordinal_sorted() {
        let b = binder();
        assert_eq!(b.registered_fields(), vec!["alpha", "beta"]);
    }

    #[test]
    fn split_entity_path() {
        let (id, field) = try_split_entity_path(Some("entities.a.alpha")).unwrap();
        assert_eq!((id.as_str(), field.as_str()), ("a", "alpha"));
        assert!(try_split_entity_path(Some("tick")).is_none());
        assert!(try_split_entity_path(Some("entities.a")).is_none());
        assert!(try_split_entity_path(Some("entities.a.")).is_none());
        assert!(try_split_entity_path(None).is_none());
    }
}
