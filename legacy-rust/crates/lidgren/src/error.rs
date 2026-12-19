//! `lidgren` 传输层错误类型定义。

use std::io;
use thiserror::Error;

/// `lidgren` 库统一结果类型。
pub type Result<T> = std::result::Result<T, LidgrenError>;

/// `lidgren` 线缆编解码与网络运行期错误。
#[derive(Debug, Error)]
pub enum LidgrenError {
    /// 数据长度不足，无法完成头部或字段读取。
    #[error("数据报或缓冲区截断：需要 {needed} 字节，实际剩余 {remaining} 字节")]
    Truncated { needed: usize, remaining: usize },

    /// LEB128 变长整数超过 32 位范围。
    #[error("LEB128 变长整数编码溢出")]
    VarIntOverflow,

    /// UTF-8 字符串解码失败。
    #[error("NetString UTF-8 解码失败: {0}")]
    InvalidUtf8(#[from] std::string::FromUtf8Error),

    /// 遇到非法或不支持的 `NetMessageType`。
    #[error("非法的 NetMessageType: {0}")]
    InvalidMessageType(u8),

    /// 分片头或分片索引非法。
    #[error("非法的分片参数: {0}")]
    InvalidFragment(String),

    /// 握手消息格式非法。
    #[error("握手消息格式非法: {0}")]
    InvalidHandshake(String),

    /// 目标 peer 不存在或已断开。
    #[error("目标连接不存在或已断开")]
    PeerNotConnected,

    /// I/O / UDP Socket 错误。
    #[error("UDP I/O 错误: {0}")]
    Io(#[from] io::Error),
}
