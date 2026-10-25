//! `ITarget.cs` 移植 —— 可影响世界的主体(机制中立契约)。
//!
//! 引擎对"目标 / 主体 / 发起人"的所有引用都收敛为这一个接口。
//! 契约只要求 `Id` 字符串 —— 引擎不识别 NPC / 集团 / 国家 / 城市等
//! 任何具体分类,那都是调用方层 GameRule 概念。
//!
//! C# 统一了 SubjectRef / TargetRef / ListenerId 三套机制;`RefKind` /
//! `TargetRole` / `Weight` / 复合目标全部下沉调用方(见 C# 注释留痕)。
//!
//! Rust 侧说明:实体实现本 trait 后即为 target,`TargetAdapter` 的
//! "object → ITarget 适配"在 Rust 里不需要(trait 即适配,差异表 #7)。

use std::rc::Rc;

/// 机制中立的全局唯一 id(命名空间由调用方约定)。
pub trait Target {
    fn id(&self) -> &str;
}

/// 共享的 target 句柄(C# `ITarget` 引用的对应物)。
pub type TargetHandle = Rc<dyn Target>;
