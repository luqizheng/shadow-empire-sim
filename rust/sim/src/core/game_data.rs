//! `IGameDataPaths.cs` / `JsonLoader.cs` / `SeedLoader.cs` 移植 —— 装配层。

use std::cell::RefCell;
use std::rc::Rc;

use crate::core::json::{self, JsonValue};
use crate::error::SimError;
use crate::world::world_state::WorldState;

/// 游戏数据路径解析契约(2026-09-20 引擎/游戏解耦)。
///
/// 解耦后的规则:引擎不持有任何路径常量,也不做任何文件系统探测。
/// 路径由调用方解析后传入。引擎只负责:拿到一个路径 → 读 → 解析 → 返回对象。
///
/// (调参路径一并移出:`TuningPath` 已删除。调参属游戏内容,调用方在自己的
/// `ImpactResolver` 实现里自行加载。)
pub trait GameDataPaths {
    /// 世界种子 JSON 的绝对或相对路径。
    fn seed_path(&self) -> &str;
}

/// 最简实现:路径显式给出。游戏层用它把解析结果注入引擎。
pub struct ExplicitGameDataPaths {
    seed_path: String,
}

impl ExplicitGameDataPaths {
    /// # Errors
    /// 空路径(`SimError::InvalidArgument`)。
    pub fn new(seed_path: impl Into<String>) -> Result<Self, SimError> {
        let seed_path = seed_path.into();
        if seed_path.is_empty() {
            return Err(SimError::InvalidArgument("seedPath is empty".into()));
        }
        Ok(ExplicitGameDataPaths { seed_path })
    }
}

impl GameDataPaths for ExplicitGameDataPaths {
    fn seed_path(&self) -> &str {
        &self.seed_path
    }
}

/// JSON 读取与基础类型校验(ADR-0002 D1 + D2)。
///
/// 引擎只提供**通用原语**:load 读文件,`get_string` / `get_double` /
/// `get_int` / `get_bool` / `require` / `parse_enum` 按名取值。
/// 引擎**不持有任何游戏 JSON 的结构知识** —— 调参与 seed 的字段布局属
/// 游戏内容,由调用方用上述原语自行解析。
pub struct JsonLoader;

impl JsonLoader {
    /// 读文件并解析(允许注释与尾随逗号,与 C# JsonDocumentOptions 对齐)。
    ///
    /// # Errors
    /// 文件不存在(`Data`)/ 解析失败(`Data`)。
    pub fn load(path: &str) -> Result<JsonValue, SimError> {
        let text = std::fs::read_to_string(path)
            .map_err(|_| SimError::Data(format!("JSON file not found: {path}")))?;
        json::parse(&text)
    }

    /// 要求一个顶层属性,缺失报错。
    ///
    /// # Errors
    /// 属性缺失(`SimError::Data`)。
    pub fn require<'a>(
        parent: &'a JsonValue,
        property_name: &str,
    ) -> Result<&'a JsonValue, SimError> {
        parent
            .get(property_name)
            .ok_or_else(|| SimError::Data(format!("Missing required property '{property_name}'")))
    }

    /// 取字符串属性;缺失或类型不符返回 fallback。
    #[must_use]
    pub fn get_string(
        parent: &JsonValue,
        property_name: &str,
        fallback: Option<&str>,
    ) -> Option<String> {
        match parent.get(property_name) {
            Some(JsonValue::String(s)) => Some(s.clone()),
            _ => fallback.map(str::to_string),
        }
    }

    /// 取数值属性;缺失或类型不符返回 fallback。
    #[must_use]
    pub fn get_double(parent: &JsonValue, property_name: &str, fallback: f64) -> f64 {
        match parent.get(property_name) {
            Some(v @ JsonValue::Number(_)) => v.as_f64().unwrap_or(fallback),
            _ => fallback,
        }
    }

    /// 取整型属性;缺失或类型不符返回 fallback。
    #[must_use]
    pub fn get_int(parent: &JsonValue, property_name: &str, fallback: i32) -> i32 {
        match parent.get(property_name) {
            Some(v @ JsonValue::Number(_)) => {
                let d = v.as_f64().unwrap_or_default();
                // C# JsonElement.GetInt32 对越界抛错;Rust 侧截断语义不同 ——
                // 引擎读取的种子/参数约定在 i32 域内,越界属调用方数据错误。
                if d >= f64::from(i32::MIN) && d <= f64::from(i32::MAX) {
                    d as i32
                } else {
                    fallback
                }
            }
            _ => fallback,
        }
    }

    /// 取布尔属性;缺失或类型不符返回 fallback。
    #[must_use]
    pub fn get_bool(parent: &JsonValue, property_name: &str, fallback: bool) -> bool {
        match parent.get(property_name) {
            Some(v) => v.as_bool().unwrap_or(fallback),
            _ => fallback,
        }
    }

    /// 枚举名解析(大小写敏感;对应 C# `Enum.TryParse`)。
    ///
    /// # Errors
    /// 未知值(`SimError::Data`)。
    pub fn parse_enum<E: EnumNames>(s: &str, type_name: &str) -> Result<E, SimError> {
        E::from_name(s).ok_or_else(|| SimError::Data(format!("Unknown {type_name} value: '{s}'")))
    }
}

/// 枚举名表(供 `parse_enum`;C# `Enum` 约束的 Rust 对应物)。
pub trait EnumNames: Sized {
    fn from_name(s: &str) -> Option<Self>;
}

/// 种子加载入口(ADR-0002 D1)。
///
/// 2026-09-20 解耦修订(C# 原文):本类此前持有 `DefaultSeedPath` 常量并内含
/// 硬编码兜底数据 —— 都是**游戏内容**,不属于引擎。修订后:路径必须由调用方
/// 传入;兜底数据留在引擎之外。引擎只读路径、不猜路径、不持有游戏数值。
pub struct SeedLoader;

impl SeedLoader {
    /// 从显式路径加载世界状态(唯一入口)。
    ///
    /// **C# 语义保真**:`JsonLoader.LoadSeed` 已整体下沉到调用方层,
    /// 本方法作为 API 接缝保留,调用时返回 `NotImplemented` ——
    /// 调用方(游戏层)应改用调用方侧的 GameSeedLoader。
    ///
    /// # Errors
    /// 路径为空(`InvalidArgument`)/ 文件不存在(`Data`)/ 一律 `NotImplemented`。
    pub fn load(seed: i32, seed_file_path: &str) -> Result<Rc<RefCell<dyn WorldState>>, SimError> {
        if seed_file_path.is_empty() {
            return Err(SimError::InvalidArgument("seedFilePath is empty".into()));
        }
        if !std::path::Path::new(seed_file_path).exists() {
            return Err(SimError::Data(format!(
                "Seed JSON not found: {seed_file_path}"
            )));
        }
        let _ = seed;
        Err(SimError::NotImplemented(
            "JsonLoader.LoadSeed 已下沉到调用方层（policy 项目 Nirvana.Core/Domain/）。\
             sim 引擎不再持有 seed 解析所需的 NationState / NpcStance / AxisVector。\
             请改用调用方侧 GameSeedLoader 载入 seed JSON。"
                .into(),
        ))
    }

    /// 从 `GameDataPaths` 加载(游戏层注入路径的推荐用法)。
    ///
    /// # Errors
    /// 同 [`SeedLoader::load`]。
    pub fn load_from_paths(
        seed: i32,
        paths: &dyn GameDataPaths,
    ) -> Result<Rc<RefCell<dyn WorldState>>, SimError> {
        Self::load(seed, paths.seed_path())
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn loader_primitives_with_fallbacks() {
        let v = json::parse(r#"{"s":"x","d":1.5,"i":7,"b":true,"other":"y"}"#).unwrap();
        assert_eq!(JsonLoader::get_string(&v, "s", None).as_deref(), Some("x"));
        assert_eq!(
            JsonLoader::get_string(&v, "missing", Some("fb")).as_deref(),
            Some("fb")
        );
        assert_eq!(
            JsonLoader::get_string(&v, "d", Some("fb")).as_deref(),
            Some("fb"),
            "类型不符回退"
        );
        assert_eq!(JsonLoader::get_double(&v, "d", 0.0), 1.5);
        assert_eq!(JsonLoader::get_int(&v, "i", 0), 7);
        assert_eq!(JsonLoader::get_int(&v, "missing", 9), 9);
        assert!(JsonLoader::get_bool(&v, "b", false));
        assert!(JsonLoader::get_bool(&v, "missing", true));
        assert!(JsonLoader::require(&v, "missing").is_err());
    }

    #[test]
    fn load_missing_file_is_data_error() {
        assert!(matches!(
            JsonLoader::load("definitely/not/here.json"),
            Err(SimError::Data(_))
        ));
    }

    #[test]
    fn seed_loader_rejects_missing_then_not_implemented() {
        assert!(matches!(
            SeedLoader::load(1, ""),
            Err(SimError::InvalidArgument(_))
        ));
        assert!(matches!(
            SeedLoader::load(1, "definitely/not/here.json"),
            Err(SimError::Data(_))
        ));
        // 存在的文件 → NotImplemented(C# 语义:已下沉调用方)
        let tmp = std::path::Path::new(env!("CARGO_MANIFEST_DIR"))
            .join("../../target/se_parity_seed.json");
        std::fs::create_dir_all(tmp.parent().expect("有父目录")).unwrap();
        std::fs::write(&tmp, "{}").unwrap();
        match SeedLoader::load(1, tmp.to_str().unwrap()) {
            Err(SimError::NotImplemented(_)) => {}
            _ => panic!("存在的文件应返回 NotImplemented"),
        }
        let _ = std::fs::remove_file(&tmp);
    }

    #[test]
    fn explicit_paths_rejects_empty() {
        assert!(ExplicitGameDataPaths::new("").is_err());
        assert!(ExplicitGameDataPaths::new("a/b.json").is_ok());
    }
}
