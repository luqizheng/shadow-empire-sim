//! `WorldStateReader.cs` 移植 —— `WorldContext` 的具体实现(栈一)。
//!
//! 与 C# 的显式差异(PORTING.md 差异表 #6):C# 的反射退路
//! (`TryReadEntityField`,按名找 public 属性/字段)在 Rust 无对应物 ——
//! 同名读取折叠为 [`WorldState::try_read_field`](调用方按名自查)。
//! 注入 `FieldBinder` 后两条路都只作退路。

use std::cell::RefCell;
use std::collections::HashSet;
use std::rc::Rc;

use crate::core::binder::FieldBinder;
use crate::error::Shared;
use crate::field_key::{ErasedFieldKey, FieldKey};
use crate::world::world_context::WorldContext;
use crate::world::world_state::WorldState;

/// 实体注册表契约(供条件系统的"实体存活"判定使用)。
pub trait EntityRegistryFace {
    fn contains(&self, entity_id: Option<&str>) -> bool;
    fn is_alive(&self, entity_id: Option<&str>) -> bool;
    fn is_dissolved(&self, entity_id: Option<&str>) -> bool;
    fn mark_dead(&mut self, entity_id: Option<&str>);
    fn mark_dissolved(&mut self, entity_id: Option<&str>);
}

/// 内存实体注册表(C# `EntityRegistry`;Rust 改名以让位给 trait,差异表 #7)。
#[derive(Default)]
pub struct InMemoryEntityRegistry {
    known: HashSet<String>,
    dead: HashSet<String>,
    dissolved: HashSet<String>,
}

impl InMemoryEntityRegistry {
    pub fn new() -> Self {
        Self::default()
    }

    /// 登记实体。null/空 id 忽略(C# 同)。
    pub fn register(&mut self, entity_id: Option<&str>) {
        if let Some(id) = entity_id {
            if !id.is_empty() {
                self.known.insert(id.to_string());
            }
        }
    }
}

impl EntityRegistryFace for InMemoryEntityRegistry {
    fn contains(&self, entity_id: Option<&str>) -> bool {
        match entity_id {
            Some(id) if !id.is_empty() => self.known.contains(id),
            _ => false,
        }
    }

    fn is_alive(&self, entity_id: Option<&str>) -> bool {
        if !self.contains(entity_id) {
            return false;
        }
        let id = entity_id.unwrap_or("");
        !self.dead.contains(id) && !self.dissolved.contains(id)
    }

    fn is_dissolved(&self, entity_id: Option<&str>) -> bool {
        match entity_id {
            Some(id) if !id.is_empty() => self.dissolved.contains(id),
            _ => false,
        }
    }

    fn mark_dead(&mut self, entity_id: Option<&str>) {
        if let Some(id) = entity_id {
            if !id.is_empty() {
                self.dead.insert(id.to_string());
            }
        }
    }

    fn mark_dissolved(&mut self, entity_id: Option<&str>) {
        if let Some(id) = entity_id {
            if !id.is_empty() {
                self.dissolved.insert(id.to_string());
            }
        }
    }
}

/// 共享注册表句柄(C# `IEntityRegistry` 属性注入的对应物)。
pub type SharedEntityRegistry = Rc<RefCell<dyn EntityRegistryFace>>;

/// `WorldContext` 的具体实现(ADR-0008 D6 · 接口化改造)。
pub struct WorldStateReader {
    world: Shared<dyn WorldState>,
    field_binder: Option<Rc<dyn FieldBinder>>,
    entity_registry: Option<SharedEntityRegistry>,
}

impl WorldStateReader {
    pub fn new(world: Shared<dyn WorldState>) -> Self {
        WorldStateReader {
            world,
            field_binder: None,
            entity_registry: None,
        }
    }

    /// 底层世界句柄(引擎组件共享同一世界;C# 侧为构造参数直传)。
    #[must_use]
    pub fn world_handle(&self) -> Shared<dyn WorldState> {
        Rc::clone(&self.world)
    }

    /// 字段绑定接缝(可选)。注入后 [`WorldContext::try_get_entity_value`]
    /// 优先走强类型委托,并可用 `FieldBinderValidator` 在装配期校验全部剧本路径。
    pub fn set_field_binder(&mut self, binder: Rc<dyn FieldBinder>) {
        self.field_binder = Some(binder);
    }

    pub fn field_binder(&self) -> Option<&Rc<dyn FieldBinder>> {
        self.field_binder.as_ref()
    }

    /// 实体注册表(由装配方注入)。
    pub fn set_entity_registry(&mut self, registry: SharedEntityRegistry) {
        self.entity_registry = Some(registry);
    }

    /// 实体注册表的只读访问(测试/装配侧判别用)。
    pub fn entity_registry(&self) -> Option<&SharedEntityRegistry> {
        self.entity_registry.as_ref()
    }

    /// 强类型取实体(C# `Get<T>(id)`)。实体借用不逃逸本调用 ——
    /// 需要"拿着实体做若干事"时把逻辑写进闭包。
    pub fn with_typed_entity<T: 'static, R>(
        &self,
        entity_id: Option<&str>,
        f: impl FnOnce(Option<&T>) -> R,
    ) -> R {
        let ws = self.world.borrow();
        let entity = match entity_id {
            Some(id) if !id.is_empty() => ws.get_entity(id),
            _ => None,
        };
        f(entity.and_then(|e| e.downcast_ref::<T>()))
    }

    /// C# `reader.TryGet(FieldKey, id, out v)` 的对应物(强类型键直读)。
    pub fn try_get<T: 'static>(
        &self,
        key: Option<&FieldKey<T>>,
        entity_id: Option<&str>,
    ) -> Option<f64> {
        let key = key?;
        let id = entity_id?;
        if id.is_empty() {
            return None;
        }
        let ws = self.world.borrow();
        let entity = ws.get_entity(id)?;
        // C#: GetEntityObject(id) as T → null → TryGet false
        let typed = entity.downcast_ref::<T>()?;
        key.try_get(Some(typed))
    }

    /// C# `ValueAtLeast(FieldKey, id, threshold)`。
    pub fn value_at_least<T: 'static>(
        &self,
        key: Option<&FieldKey<T>>,
        entity_id: Option<&str>,
        threshold: f64,
    ) -> bool {
        match self.try_get(key, entity_id) {
            Some(v) => v >= threshold,
            None => false,
        }
    }

    /// C# `ValueAtMost(FieldKey, id, threshold)`。
    pub fn value_at_most<T: 'static>(
        &self,
        key: Option<&FieldKey<T>>,
        entity_id: Option<&str>,
        threshold: f64,
    ) -> bool {
        match self.try_get(key, entity_id) {
            Some(v) => v <= threshold,
            None => false,
        }
    }
}

impl WorldContext for WorldStateReader {
    fn tick(&self) -> i32 {
        self.world.borrow().current_tick()
    }

    fn exists(&self, entity_id: Option<&str>) -> bool {
        match &self.entity_registry {
            Some(registry) => registry.borrow().contains(entity_id),
            None => false,
        }
    }

    fn is_alive(&self, entity_id: Option<&str>) -> bool {
        match &self.entity_registry {
            Some(registry) => registry.borrow().is_alive(entity_id),
            None => false,
        }
    }

    fn is_dissolved(&self, entity_id: Option<&str>) -> bool {
        match &self.entity_registry {
            Some(registry) => registry.borrow().is_dissolved(entity_id),
            None => false,
        }
    }

    fn entity_exists(&self, entity_id: Option<&str>) -> bool {
        let Some(id) = entity_id else { return false };
        !id.is_empty() && self.world.borrow().get_entity(id).is_some()
    }

    fn try_get_entity_value(&self, entity_id: Option<&str>, field: &str) -> Option<f64> {
        let id = entity_id?;
        if id.is_empty() || field.is_empty() {
            return None;
        }

        let ws = self.world.borrow();
        let entity = ws.get_entity(id)?; // 实体不存在 = 结构性破坏

        // 优先走强类型绑定(零反射、无装箱)。未注入 binder 时行为与此前完全一致。
        if let Some(binder) = &self.field_binder {
            if let Some(v) = binder.try_read(Some(entity), field) {
                return Some(v);
            }
        }

        // 反射退路的 Rust 对应物:调用方按名自查(差异表 #6)。
        ws.try_read_field(id, field)
    }

    fn try_read_key(&self, key: &dyn ErasedFieldKey, entity_id: Option<&str>) -> Option<f64> {
        let id = entity_id?;
        if id.is_empty() {
            return None;
        }
        let ws = self.world.borrow();
        let entity = ws.get_entity(id)?;
        key.read_erased(entity)
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::any::Any;

    struct TestWorld {
        tick: i32,
        alpha: f64,
    }
    impl WorldState for TestWorld {
        fn seed(&self) -> i32 {
            7
        }
        fn current_tick(&self) -> i32 {
            self.tick
        }
        fn set_current_tick(&mut self, t: i32) {
            self.tick = t;
        }
        fn get_entity(&self, entity_id: &str) -> Option<&dyn Any> {
            if entity_id == "e0" {
                Some(&self.alpha)
            } else {
                None
            }
        }
        fn try_read_field(&self, entity_id: &str, field: &str) -> Option<f64> {
            if entity_id == "e0" && field == "Alpha" {
                Some(self.alpha)
            } else {
                None
            }
        }
    }

    #[test]
    fn reader_reads_via_fallback_and_world() {
        let world: Shared<dyn WorldState> = Rc::new(RefCell::new(TestWorld {
            tick: 42,
            alpha: 11.0,
        }));
        let reader = WorldStateReader::new(world);
        assert_eq!(reader.tick(), 42);
        assert!(reader.entity_exists(Some("e0")));
        assert!(!reader.entity_exists(Some("missing")));
        assert_eq!(
            reader.try_get_entity_value(Some("e0"), "Alpha"),
            Some(11.0),
            "try_read_field 退路(反射的 Rust 对应物)"
        );
        assert_eq!(reader.try_get_entity_value(Some("missing"), "Alpha"), None);
        assert_eq!(reader.try_get_entity_value(Some("e0"), "nope"), None);
        assert_eq!(reader.try_get_entity_value(Some("e0"), ""), None);
    }

    #[test]
    fn registry_alive_vs_dissolved() {
        let mut reg = InMemoryEntityRegistry::new();
        reg.register(Some("e0"));
        assert!(reg.is_alive(Some("e0")));
        reg.mark_dissolved(Some("e0"));
        assert!(reg.is_dissolved(Some("e0")));
        assert!(!reg.is_alive(Some("e0")));
        assert!(reg.contains(Some("e0")), "解散后仍'曾登记'");
        assert!(!reg.contains(Some("nope")));
    }
}
