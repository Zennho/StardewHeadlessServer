//! `protocol` 协议层错误类型定义。

use thiserror::Error;

/// `protocol` 统一结果类型。
pub type Result<T> = std::result::Result<T, ProtocolError>;

/// 协议编解码与压缩解压错误。
#[derive(Debug, Error)]
pub enum ProtocolError {
    /// 底层 `netcode` 编解码错误。
    #[error("Netcode 编解码错误: {0}")]
    Netcode(#[from] netcode::NetcodeError),

    /// LZ4 解压失败。
    #[error("LZ4 解压失败: {0}")]
    Lz4Decompress(String),

    /// 解压后长度字段非法或超过安全上限。
    #[error("LZ4 解压长度非法: {0}")]
    InvalidDecompressedSize(i32),

    /// 未知或非法的子协议枚举值。
    #[error("非法协议值: {0}")]
    InvalidValue(String),
}
