//! `netcode` 序列化引擎错误类型定义。

use thiserror::Error;

/// `netcode` 统一结果类型。
pub type Result<T> = std::result::Result<T, NetcodeError>;

/// `netcode` 编解码错误。
#[derive(Debug, Error)]
pub enum NetcodeError {
    /// 读取缓冲区剩余字节不足。
    #[error("缓冲区截断：需要 {needed} 字节，实际剩余 {remaining} 字节")]
    Truncated { needed: usize, remaining: usize },

    /// 7-bit 变长整数超过 32 位编码范围。
    #[error("7-bit 变长整数溢出")]
    VarIntOverflow,

    /// UTF-8 字符串解析失败。
    #[error("UTF-8 字符串解码失败: {0}")]
    InvalidUtf8(#[from] std::string::FromUtf8Error),

    /// `ReadSkippable` 回调读取越界。
    #[error("Skippable 块读取越界：块长 {block_len} 字节，实际读取 {read_len} 字节")]
    SkippableOverflow { block_len: usize, read_len: usize },

    /// `NetFields` Delta 位图长度与注册字段数不匹配。
    #[error("NetFields 位图长度不匹配：期望 {expected}，实际 {actual}")]
    FieldCountMismatch { expected: usize, actual: usize },

    /// 非法操作码或布尔字节。
    #[error("非法编码值: {0}")]
    InvalidValue(String),
}
