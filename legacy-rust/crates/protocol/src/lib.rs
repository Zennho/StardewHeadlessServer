//! 《星露谷物语》1.6.15 游戏层网络协议 crate。
//!
//! 包含常量定义、`LZ4NetCompression` 压缩帧、`OutgoingMessage`/`IncomingMessage`
//! 成帧编解码、完整 34 种 `MessageType` 枚举以及核心强类型载荷与可读摘要解码器。

pub mod compression;
pub mod constants;
pub mod error;
pub mod message;
pub mod payloads;

pub use compression::{compress_above, decompress_bytes, try_decompress_stream};
pub use constants::*;
pub use error::{ProtocolError, Result};
pub use message::{
    decode_lidgren_frames, decode_lidgren_payload, encode_lidgren_payload, DecodedFrame, Direction,
    MessageType, RawGameMessage,
};
pub use payloads::{
    decode_summary, AvailableFarmhandsPayload, ChatInfoMessagePayload, ChatMessagePayload,
    ChestHitMessageType, ChestHitSyncPayload, ConnectionMessagePayload, DedicatedServerMessageType,
    DedicatedServerSyncPayload, FarmerDeltaPayload, LocationDeltaPayload,
    LocationIntroductionPayload, NewDaySyncPayload, PassoutPayload, PlayerIntroductionC2S,
    PlayerIntroductionS2C, ReadyCheckMessageType, ReadySyncPayload, RequestPassoutPayload,
    ServerIntroductionPayload, WarpFarmerPayload, WarpFlags,
};
