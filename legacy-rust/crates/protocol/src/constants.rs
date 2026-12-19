//! 《星露谷物语》1.6.15 多人协议全局常量。

/// 协议版本字符串（由 `AssemblyInformationalVersion("1.6.15, , 24356, ")` 推导）。
pub const PROTOCOL_VERSION: &str = "1.6.15";

/// 局域网/直连发现响应返回的默认服务器名。
pub const SERVER_NAME: &str = "StardewValley";

/// Lidgren `AppIdentifier`。
pub const APP_IDENTIFIER: &str = "StardewValley";

/// 默认 UDP 监听端口。
pub const DEFAULT_PORT: u16 = 24642;

/// 默认 MTU（字节）。
pub const DEFAULT_MTU: usize = 1200;

/// 默认玩家人数上限（`Multiplayer()` 构造函数值）。
pub const DEFAULT_PLAYER_LIMIT: usize = 8;

/// Lidgren 默认最大并发连接数（`playerLimit * 2`）。
pub const MAX_CONNECTIONS: usize = DEFAULT_PLAYER_LIMIT * 2;

/// 默认主机 `UniqueMultiplayerID` 占位值（`AllPlayers = 0L` 为保留广播目标，主机应使用非零值）。
pub const DEFAULT_HOST_FARMER_ID: i64 = 1;

/// 聊天广播目标：全体在线玩家。
pub const ALL_PLAYERS: i64 = 0;

/// 踢出断连原因字符串（`Multiplayer.kicked`）。
pub const KICKED_REASON: &str = "KICKED";

/// LZ4 压缩帧首字节魔数（`Multiplayer.compressed`）。
pub const LZ4_MAGIC: u8 = 127;

/// LZ4 压缩帧头部总字节数（1B 魔数 + 4B compressedLen + 4B uncompressedLen）。
pub const LZ4_HEADER_SIZE: usize = 9;

/// Lidgren 传输层触发 LZ4 压缩的原始字节阈值。
pub const LIDGREN_COMPRESS_THRESHOLD: usize = 1024;

/// 单个压缩包允许声明的最大解压字节数（64 MiB，防止畸形包 OOM）。
pub const MAX_DECOMPRESSED_BYTES: usize = 64 * 1024 * 1024;
