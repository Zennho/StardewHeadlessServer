//! 纯 Rust 实现的 `Lidgren.Network`（`2012.1.7.0`）兼容传输层。
//!
//! 覆盖《星露谷物语》1.6.15 LAN/IP 直连所需的全部核心特性：
//! - 5 字节通用包头与单 UDP 数据报多消息打包
//! - `Discovery` / `DiscoveryResponse` 服务发现与版本校验
//! - `Connect` / `ConnectResponse` / `ConnectionEstablished` 三步握手
//! - `Ping` / `Pong` 心跳、RTT 估算与超时断开
//! - `ReliableOrdered`（`UserReliableOrdered1 = 67`）滑动窗口、ACK 与重传
//! - 大消息分片发送与重组（`MTU = 1200`）
//! - 供透明抓包代理使用的旁路解析器 [`LidgrenInspector`]

pub mod error;
pub mod fragment;
pub mod handshake;
pub mod inspector;
pub mod packet;
pub mod reliable;
pub mod server;

pub use error::{LidgrenError, Result};
pub use inspector::{InspectedPacket, LidgrenInspector};
pub use packet::{
    decode_datagram, encode_net_string, read_net_string, FragmentHeader, NetMessageType, RawPacket,
    HEADER_BYTE_SIZE, MAX_FRAGMENTATION_GROUPS, NUM_SEQUENCE_NUMBERS,
};
pub use server::{LidgrenConfig, LidgrenEvent, LidgrenServer, LidgrenServerHandle, PeerId};
