//! `world` crate 错误类型定义。

use thiserror::Error;

/// `world` 统一结果类型。
pub type Result<T> = std::result::Result<T, WorldError>;

/// 世界状态编解码与会话管理错误。
#[derive(Debug, Error)]
pub enum WorldError {
    /// 底层 `netcode` 编解码错误。
    #[error("Netcode 错误: {0}")]
    Netcode(#[from] netcode::NetcodeError),

    /// 底层 `protocol` 编解码错误。
    #[error("Protocol 错误: {0}")]
    Protocol(#[from] protocol::ProtocolError),

    /// 类型名或状态结构不符合预期。
    #[error("世界状态结构错误: {0}")]
    InvalidStructure(String),
}
