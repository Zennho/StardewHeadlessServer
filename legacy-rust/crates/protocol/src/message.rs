//! 《星露谷物语》1.6.15 消息类型枚举与 `OutgoingMessage`/`IncomingMessage` 帧编解码。

use netcode::{NetReader, NetWriter};

use crate::compression::{compress_above, try_decompress_stream};
use crate::constants::LIDGREN_COMPRESS_THRESHOLD;
use crate::error::Result;

/// 消息传输方向（用于日志与不对称消息解码）。
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Direction {
    /// 客户端发往服务端。
    C2S,
    /// 服务端发往客户端。
    S2C,
}

/// 全部 34 种 `Multiplayer` 消息类型（`0..=33`）及压缩标识 `127`。
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash)]
#[repr(u8)]
pub enum MessageType {
    FarmerDelta = 0,
    ServerIntroduction = 1,
    PlayerIntroduction = 2,
    LocationIntroduction = 3,
    ForceEvent = 4,
    WarpFarmer = 5,
    LocationDelta = 6,
    LocationSprites = 7,
    CharacterWarp = 8,
    AvailableFarmhands = 9,
    ChatMessage = 10,
    ConnectionMessage = 11,
    WorldDelta = 12,
    TeamDelta = 13,
    NewDaySync = 14,
    ChatInfoMessage = 15,
    UserNameUpdate = 16,
    FarmerGainExperience = 17,
    ServerToClientsMessage = 18,
    Disconnecting = 19,
    SharedAchievement = 20,
    GlobalMessage = 21,
    PartyWideMail = 22,
    ForceKick = 23,
    RemoveLocationFromLookup = 24,
    FarmerKilledMonster = 25,
    RequestGrandpaReevaluation = 26,
    DigBuriedNut = 27,
    RequestPassout = 28,
    Passout = 29,
    StartNewDaySync = 30,
    ReadySync = 31,
    ChestHitSync = 32,
    DedicatedServerSync = 33,
    Compressed = 127,
}

impl TryFrom<u8> for MessageType {
    type Error = u8;

    fn try_from(value: u8) -> std::result::Result<Self, Self::Error> {
        let variant = match value {
            0 => Self::FarmerDelta,
            1 => Self::ServerIntroduction,
            2 => Self::PlayerIntroduction,
            3 => Self::LocationIntroduction,
            4 => Self::ForceEvent,
            5 => Self::WarpFarmer,
            6 => Self::LocationDelta,
            7 => Self::LocationSprites,
            8 => Self::CharacterWarp,
            9 => Self::AvailableFarmhands,
            10 => Self::ChatMessage,
            11 => Self::ConnectionMessage,
            12 => Self::WorldDelta,
            13 => Self::TeamDelta,
            14 => Self::NewDaySync,
            15 => Self::ChatInfoMessage,
            16 => Self::UserNameUpdate,
            17 => Self::FarmerGainExperience,
            18 => Self::ServerToClientsMessage,
            19 => Self::Disconnecting,
            20 => Self::SharedAchievement,
            21 => Self::GlobalMessage,
            22 => Self::PartyWideMail,
            23 => Self::ForceKick,
            24 => Self::RemoveLocationFromLookup,
            25 => Self::FarmerKilledMonster,
            26 => Self::RequestGrandpaReevaluation,
            27 => Self::DigBuriedNut,
            28 => Self::RequestPassout,
            29 => Self::Passout,
            30 => Self::StartNewDaySync,
            31 => Self::ReadySync,
            32 => Self::ChestHitSync,
            33 => Self::DedicatedServerSync,
            127 => Self::Compressed,
            other => return Err(other),
        };
        Ok(variant)
    }
}

impl MessageType {
    /// 判断该消息是否属于服务端自动广播集合（严格对齐 `Multiplayer.isClientBroadcastType`）。
    pub const fn is_client_broadcast(self) -> bool {
        matches!(
            self,
            Self::FarmerDelta
                | Self::PlayerIntroduction
                | Self::ForceEvent
                | Self::LocationDelta
                | Self::LocationSprites
                | Self::WorldDelta
                | Self::TeamDelta
                | Self::NewDaySync
                | Self::ChatInfoMessage
                | Self::Disconnecting
                | Self::SharedAchievement
                | Self::GlobalMessage
                | Self::PartyWideMail
                | Self::RemoveLocationFromLookup
                | Self::RequestGrandpaReevaluation
        )
    }

    /// 返回与原版常量一致的英文名称。
    pub const fn as_name(self) -> &'static str {
        match self {
            Self::FarmerDelta => "farmerDelta",
            Self::ServerIntroduction => "serverIntroduction",
            Self::PlayerIntroduction => "playerIntroduction",
            Self::LocationIntroduction => "locationIntroduction",
            Self::ForceEvent => "forceEvent",
            Self::WarpFarmer => "warpFarmer",
            Self::LocationDelta => "locationDelta",
            Self::LocationSprites => "locationSprites",
            Self::CharacterWarp => "characterWarp",
            Self::AvailableFarmhands => "availableFarmhands",
            Self::ChatMessage => "chatMessage",
            Self::ConnectionMessage => "connectionMessage",
            Self::WorldDelta => "worldDelta",
            Self::TeamDelta => "teamDelta",
            Self::NewDaySync => "newDaySync",
            Self::ChatInfoMessage => "chatInfoMessage",
            Self::UserNameUpdate => "userNameUpdate",
            Self::FarmerGainExperience => "farmerGainExperience",
            Self::ServerToClientsMessage => "serverToClientsMessage",
            Self::Disconnecting => "disconnecting",
            Self::SharedAchievement => "sharedAchievement",
            Self::GlobalMessage => "globalMessage",
            Self::PartyWideMail => "partyWideMail",
            Self::ForceKick => "forceKick",
            Self::RemoveLocationFromLookup => "removeLocationFromLookup",
            Self::FarmerKilledMonster => "farmerKilledMonster",
            Self::RequestGrandpaReevaluation => "requestGrandpaReevaluation",
            Self::DigBuriedNut => "digBuriedNut",
            Self::RequestPassout => "requestPassout",
            Self::Passout => "passout",
            Self::StartNewDaySync => "startNewDaySync",
            Self::ReadySync => "readySync",
            Self::ChestHitSync => "chestHitSync",
            Self::DedicatedServerSync => "dedicatedServerSync",
            Self::Compressed => "compressed",
        }
    }
}

/// 一条已解帧（并已解压）的游戏层消息（对应 `IncomingMessage` / `OutgoingMessage`）。
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct RawGameMessage {
    /// 消息类型字节。
    pub message_type: u8,
    /// 发送方农夫 `UniqueMultiplayerID`。
    pub farmer_id: i64,
    /// Skippable 载荷原始字节。
    pub payload: Vec<u8>,
}

impl RawGameMessage {
    /// 构造一条消息。
    pub fn new(msg_type: MessageType, farmer_id: i64, payload: Vec<u8>) -> Self {
        Self {
            message_type: msg_type as u8,
            farmer_id,
            payload,
        }
    }

    /// 尝试解析枚举类型。
    pub fn kind(&self) -> Option<MessageType> {
        MessageType::try_from(self.message_type).ok()
    }

    /// 按 `[1B type][8B farmer_id LE][4B payload_len LE][payload]` 编码为字节数组。
    pub fn encode(&self) -> Vec<u8> {
        let mut w = NetWriter::with_capacity(13 + self.payload.len());
        w.write_u8(self.message_type);
        w.write_i64(self.farmer_id);
        w.write_skippable_bytes(&self.payload);
        w.into_bytes()
    }

    /// 从读取器解码一条未压缩消息帧。
    pub fn decode(reader: &mut NetReader<'_>) -> Result<Self> {
        let message_type = reader.read_u8()?;
        let farmer_id = reader.read_i64()?;
        let payload = reader.read_skippable_bytes()?;
        Ok(Self {
            message_type,
            farmer_id,
            payload,
        })
    }

    /// 编码并按 Lidgren 阈值（1024 B）自动执行 LZ4 压缩。
    pub fn encode_for_lidgren(&self) -> Vec<u8> {
        let raw = self.encode();
        compress_above(&raw, LIDGREN_COMPRESS_THRESHOLD)
    }
}

/// 解码的结果项（附带外层是否触发了 LZ4 压缩的标记，供代理日志使用）。
#[derive(Debug, Clone)]
pub struct DecodedFrame {
    pub message: RawGameMessage,
    pub was_compressed: bool,
    pub wire_len: usize,
}

/// 将一条或多条 `RawGameMessage` 连续编码为 Lidgren 业务载荷。
pub fn encode_lidgren_payload(messages: &[RawGameMessage]) -> Vec<u8> {
    let mut out = Vec::new();
    for msg in messages {
        out.extend_from_slice(&msg.encode_for_lidgren());
    }
    out
}

/// 将一段 Lidgren 业务载荷循环解码为全部游戏消息（自动处理 LZ4 压缩帧）。
pub fn decode_lidgren_payload(data: &[u8]) -> Result<Vec<RawGameMessage>> {
    Ok(decode_lidgren_frames(data)?
        .into_iter()
        .map(|f| f.message)
        .collect())
}

/// 带压缩元数据地循环解码 Lidgren 业务载荷。
pub fn decode_lidgren_frames(data: &[u8]) -> Result<Vec<DecodedFrame>> {
    let mut reader = NetReader::new(data);
    let mut frames = Vec::new();
    while reader.remaining() >= 1 {
        let start = reader.position();
        if let Some(decompressed) = try_decompress_stream(&mut reader)? {
            let wire_len = reader.position() - start;
            let mut inner = NetReader::new(&decompressed);
            let message = RawGameMessage::decode(&mut inner)?;
            frames.push(DecodedFrame {
                message,
                was_compressed: true,
                wire_len,
            });
        } else {
            let message = RawGameMessage::decode(&mut reader)?;
            let wire_len = reader.position() - start;
            frames.push(DecodedFrame {
                message,
                was_compressed: false,
                wire_len,
            });
        }
    }
    Ok(frames)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn message_type_broadcast_set_exact() {
        let expected = [0u8, 2, 4, 6, 7, 12, 13, 14, 15, 19, 20, 21, 22, 24, 26];
        for id in 0u8..=33 {
            let mt = MessageType::try_from(id).unwrap();
            assert_eq!(mt.is_client_broadcast(), expected.contains(&id), "id={id}");
        }
    }

    #[test]
    fn multi_message_mixed_compression_roundtrip() {
        let small = RawGameMessage::new(MessageType::Disconnecting, 42, vec![]);
        let large = RawGameMessage::new(MessageType::WorldDelta, 1, vec![0xAB; 2000]);
        let wire = encode_lidgren_payload(&[small.clone(), large.clone()]);
        let frames = decode_lidgren_frames(&wire).unwrap();
        assert_eq!(frames.len(), 2);
        assert!(!frames[0].was_compressed);
        assert_eq!(frames[0].message, small);
        assert!(frames[1].was_compressed);
        assert_eq!(frames[1].message, large);
    }
}
