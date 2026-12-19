//! 核心强类型消息载荷与结构化摘要解码器。

use netcode::{NetReader, NetRoot, NetWriter, Vector2};

use crate::error::{ProtocolError, Result};
use crate::message::{Direction, MessageType, RawGameMessage};

/// `serverIntroduction`（msg `1`）载荷。
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct ServerIntroductionPayload {
    pub server_host_bytes: Vec<u8>,
    pub team_root_bytes: Vec<u8>,
    pub world_state_bytes: Vec<u8>,
}

impl ServerIntroductionPayload {
    pub fn encode(&self) -> Vec<u8> {
        let mut w = NetWriter::with_capacity(
            self.server_host_bytes.len()
                + self.team_root_bytes.len()
                + self.world_state_bytes.len(),
        );
        w.write_bytes(&self.server_host_bytes);
        w.write_bytes(&self.team_root_bytes);
        w.write_bytes(&self.world_state_bytes);
        w.into_bytes()
    }
}

/// `locationIntroduction`（msg `3`）载荷。
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct LocationIntroductionPayload {
    pub force_current: bool,
    pub location_root_bytes: Vec<u8>,
}

impl LocationIntroductionPayload {
    pub fn encode(&self) -> Vec<u8> {
        let mut w = NetWriter::with_capacity(1 + self.location_root_bytes.len());
        w.write_bool(self.force_current);
        w.write_bytes(&self.location_root_bytes);
        w.into_bytes()
    }

    pub fn decode(data: &[u8]) -> Result<Self> {
        let mut r = NetReader::new(data);
        let force_current = r.read_bool()?;
        let location_root_bytes = r.remaining_slice().to_vec();
        Ok(Self {
            force_current,
            location_root_bytes,
        })
    }
}

/// `farmerDelta`（msg `0`）载荷。
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct FarmerDeltaPayload {
    pub target_farmer_id: i64,
    pub delta_bytes: Vec<u8>,
}

impl FarmerDeltaPayload {
    pub fn encode(&self) -> Vec<u8> {
        let mut w = NetWriter::with_capacity(8 + self.delta_bytes.len());
        w.write_i64(self.target_farmer_id);
        w.write_bytes(&self.delta_bytes);
        w.into_bytes()
    }

    pub fn decode(data: &[u8]) -> Result<Self> {
        let mut r = NetReader::new(data);
        let target_farmer_id = r.read_i64()?;
        let delta_bytes = r.remaining_slice().to_vec();
        Ok(Self {
            target_farmer_id,
            delta_bytes,
        })
    }
}

/// `locationDelta`（msg `6`）载荷。
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct LocationDeltaPayload {
    pub is_structure: bool,
    pub location_name: String,
    pub delta_bytes: Vec<u8>,
}

impl LocationDeltaPayload {
    pub fn encode(&self) -> Vec<u8> {
        let mut w = NetWriter::with_capacity(1 + self.location_name.len() + 4 + self.delta_bytes.len());
        w.write_bool(self.is_structure);
        w.write_string(&self.location_name);
        w.write_bytes(&self.delta_bytes);
        w.into_bytes()
    }

    pub fn decode(data: &[u8]) -> Result<Self> {
        let mut r = NetReader::new(data);
        let is_structure = r.read_bool()?;
        let location_name = r.read_string()?;
        let delta_bytes = r.remaining_slice().to_vec();
        Ok(Self {
            is_structure,
            location_name,
            delta_bytes,
        })
    }
}

/// `availableFarmhands`（msg `9`）载荷。
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct AvailableFarmhandsPayload {
    pub year: i32,
    pub season_index: i32,
    pub day_of_month: i32,
    pub count: u8,
    /// 紧随 `count` 之后的 `count` 个 `NetRef<Farmer>.WriteFull` 原始字节流。
    pub raw_farmhands_bytes: Vec<u8>,
}

impl AvailableFarmhandsPayload {
    /// 构造空的可用农夫列表（M1 默认使用）。
    pub fn empty(year: i32, season_index: i32, day_of_month: i32) -> Self {
        Self {
            year,
            season_index,
            day_of_month,
            count: 0,
            raw_farmhands_bytes: Vec::new(),
        }
    }

    /// 编码为载荷字节（总长 `13 + raw_farmhands_bytes.len()`）。
    pub fn encode(&self) -> Vec<u8> {
        let mut w = NetWriter::with_capacity(13 + self.raw_farmhands_bytes.len());
        w.write_i32(self.year);
        w.write_i32(self.season_index);
        w.write_i32(self.day_of_month);
        w.write_u8(self.count);
        w.write_bytes(&self.raw_farmhands_bytes);
        w.into_bytes()
    }

    /// 从载荷字节解码。
    pub fn decode(data: &[u8]) -> Result<Self> {
        let mut r = NetReader::new(data);
        let year = r.read_i32()?;
        let season_index = r.read_i32()?;
        let day_of_month = r.read_i32()?;
        let count = r.read_u8()?;
        let raw_farmhands_bytes = r.remaining_slice().to_vec();
        Ok(Self {
            year,
            season_index,
            day_of_month,
            count,
            raw_farmhands_bytes,
        })
    }
}

/// `connectionMessage`（msg `11`）载荷。
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct ConnectionMessagePayload {
    pub translation_key: String,
}

impl ConnectionMessagePayload {
    pub fn encode(&self) -> Vec<u8> {
        let mut w = NetWriter::new();
        w.write_string(&self.translation_key);
        w.into_bytes()
    }

    pub fn decode(data: &[u8]) -> Result<Self> {
        let mut r = NetReader::new(data);
        Ok(Self {
            translation_key: r.read_string()?,
        })
    }
}

/// `playerIntroduction`（msg `2`）上行格式（C→S：**无** `user_name`）。
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct PlayerIntroductionC2S {
    /// `NetFarmerRoot.CreateConnectionPacket` 生成的字节流。
    pub farmer_packet: Vec<u8>,
}

impl PlayerIntroductionC2S {
    pub fn encode(&self) -> Vec<u8> {
        self.farmer_packet.clone()
    }

    pub fn decode(data: &[u8]) -> Self {
        Self {
            farmer_packet: data.to_vec(),
        }
    }

    /// 尝试解析外层 `ConnectionPacket` 头部并提取内嵌 Farmer XML 片段。
    pub fn extract_farmer_xml(&self) -> Result<(u8, String)> {
        extract_farmer_xml_from_connection_packet(&self.farmer_packet)
    }
}

/// `playerIntroduction`（msg `2`）下行格式（S→C：**前置** `user_name`）。
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct PlayerIntroductionS2C {
    pub user_name: String,
    pub farmer_packet: Vec<u8>,
}

impl PlayerIntroductionS2C {
    pub fn encode(&self) -> Vec<u8> {
        let mut w = NetWriter::with_capacity(self.user_name.len() + 4 + self.farmer_packet.len());
        w.write_string(&self.user_name);
        w.write_bytes(&self.farmer_packet);
        w.into_bytes()
    }

    pub fn decode(data: &[u8]) -> Result<Self> {
        let mut r = NetReader::new(data);
        let user_name = r.read_string()?;
        let farmer_packet = r.remaining_slice().to_vec();
        Ok(Self {
            user_name,
            farmer_packet,
        })
    }

    /// 尝试解析内嵌 Farmer XML 片段。
    pub fn extract_farmer_xml(&self) -> Result<(u8, String)> {
        extract_farmer_xml_from_connection_packet(&self.farmer_packet)
    }
}

fn extract_farmer_xml_from_connection_packet(packet: &[u8]) -> Result<(u8, String)> {
    let mut r = NetReader::new(packet);
    let assigned_id = r.read_u8()?;
    let _clock_ver = netcode::NetVersion::read(&mut r)?;
    let (_reassigned, base) = NetRoot::read_full_header(&mut r, true)?;
    let xml = match base {
        netcode::NetRefBaseValue::XmlBytes(bytes) => String::from_utf8_lossy(&bytes).into_owned(),
        netcode::NetRefBaseValue::TypeName(name) => name,
    };
    Ok((assigned_id, xml))
}

/// `warpFarmer`（msg `5`）标志位。
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct WarpFlags(pub u8);

impl WarpFlags {
    pub const STRUCTURE: u8 = 0x01;
    pub const FORCED: u8 = 0x02;
    pub const NEEDS_INFO: u8 = 0x04;
    pub const FACE_UP: u8 = 0x08;
    pub const FACE_RIGHT: u8 = 0x10;
    pub const FACE_DOWN: u8 = 0x20;
    pub const FACE_LEFT: u8 = 0x40;

    pub const fn is_structure(self) -> bool {
        (self.0 & Self::STRUCTURE) != 0
    }
    pub const fn is_forced(self) -> bool {
        (self.0 & Self::FORCED) != 0
    }
    pub const fn needs_info(self) -> bool {
        (self.0 & Self::NEEDS_INFO) != 0
    }
    pub const fn facing_direction(self) -> u8 {
        if (self.0 & Self::FACE_RIGHT) != 0 {
            1
        } else if (self.0 & Self::FACE_DOWN) != 0 {
            2
        } else if (self.0 & Self::FACE_LEFT) != 0 {
            3
        } else {
            0
        }
    }
}

/// `warpFarmer`（msg `5`）载荷。
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct WarpFarmerPayload {
    pub x: i16,
    pub y: i16,
    pub name: String,
    pub flags: WarpFlags,
}

impl WarpFarmerPayload {
    pub fn encode(&self) -> Vec<u8> {
        let mut w = NetWriter::new();
        w.write_i16(self.x);
        w.write_i16(self.y);
        w.write_string(&self.name);
        w.write_u8(self.flags.0);
        w.into_bytes()
    }

    pub fn decode(data: &[u8]) -> Result<Self> {
        let mut r = NetReader::new(data);
        Ok(Self {
            x: r.read_i16()?,
            y: r.read_i16()?,
            name: r.read_string()?,
            flags: WarpFlags(r.read_u8()?),
        })
    }
}

/// `chatMessage`（msg `10`）载荷。
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct ChatMessagePayload {
    pub recipient_id: i64,
    pub language_code: i16,
    pub message: String,
}

impl ChatMessagePayload {
    pub fn encode(&self) -> Vec<u8> {
        let mut w = NetWriter::new();
        w.write_i64(self.recipient_id);
        w.write_enum_i16(self.language_code);
        w.write_string(&self.message);
        w.into_bytes()
    }

    pub fn decode(data: &[u8]) -> Result<Self> {
        let mut r = NetReader::new(data);
        Ok(Self {
            recipient_id: r.read_i64()?,
            language_code: r.read_enum_i16()?,
            message: r.read_string()?,
        })
    }
}

/// `chatInfoMessage`（msg `15`）载荷。
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct ChatInfoMessagePayload {
    pub message_key: String,
    pub args: Vec<String>,
}

impl ChatInfoMessagePayload {
    pub fn encode(&self) -> Vec<u8> {
        let mut w = NetWriter::new();
        w.write_string(&self.message_key);
        w.write_u8(self.args.len().min(u8::MAX as usize) as u8);
        for arg in self.args.iter().take(u8::MAX as usize) {
            w.write_string(arg);
        }
        w.into_bytes()
    }

    pub fn decode(data: &[u8]) -> Result<Self> {
        let mut r = NetReader::new(data);
        let message_key = r.read_string()?;
        let count = r.read_u8()? as usize;
        let mut args = Vec::with_capacity(count);
        for _ in 0..count {
            args.push(r.read_string()?);
        }
        Ok(Self { message_key, args })
    }
}

/// `newDaySync`（msg `14`）载荷（对应 `NetSynchronizer`）。
#[derive(Debug, Clone, PartialEq, Eq)]
pub enum NewDaySyncPayload {
    /// 变量同步（子类型 `0`）：`var_name` + `NetRoot<TField>.WriteFull`。
    Var {
        var_name: String,
        net_root_bytes: Vec<u8>,
    },
    /// 命名屏障同步（子类型 `1`）：`barrier_name`。
    Barrier { barrier_name: String },
}

impl NewDaySyncPayload {
    /// 构造 `Barrier` 消息。
    pub fn barrier(name: impl Into<String>) -> Self {
        Self::Barrier {
            barrier_name: name.into(),
        }
    }

    /// 构造 `NetRoot<NetInt>` 变量（如 `"seed"`）。
    pub fn var_net_int(var_name: impl Into<String>, value: i32) -> Self {
        let mut w = NetWriter::new();
        w.write_u8(0); // NetVersion(0)
        w.write_string("Netcode.NetInt");
        w.write_i32(value);
        Self::Var {
            var_name: var_name.into(),
            net_root_bytes: w.into_bytes(),
        }
    }

    /// 构造 `NetRoot<NetBool>` 变量（如 `"saved"`, `"finished"`）。
    pub fn var_net_bool(var_name: impl Into<String>, value: bool) -> Self {
        let mut w = NetWriter::new();
        w.write_u8(0); // NetVersion(0)
        w.write_string("Netcode.NetBool");
        w.write_bool(value);
        Self::Var {
            var_name: var_name.into(),
            net_root_bytes: w.into_bytes(),
        }
    }

    /// 构造空 `weddingsToday`（`NetRoot<NetRef<NetLongList>>`）。
    pub fn var_empty_weddings() -> Self {
        let mut w = NetWriter::new();
        // 外层 NetRoot<NetRef<NetLongList>>
        w.write_u8(0);
        netcode::write_type_tokens(&mut w, &["Netcode.NetRef`1", "Netcode.NetLongList"]);
        // 内层 NetRef<NetLongList>.WriteFull
        w.write_u8(0);
        w.write_string("Netcode.NetLongList");
        // NetList<long, NetLong>.WriteFull (count=0, capacity=10)
        netcode::write_empty_net_list_full(
            &mut w,
            &["Netcode.NetArray`2", "System.Int64", "Netcode.NetLong"],
            |wr| wr.write_i64(0),
        );
        Self::Var {
            var_name: "weddingsToday".to_string(),
            net_root_bytes: w.into_bytes(),
        }
    }

    /// 构造空 `additional_shipped_items`。
    pub fn var_empty_additional_shipped_items() -> Self {
        const DICT_TOKENS: [&str; 10] = [
            "StardewValley.Network.NetLongDictionary`2",
            "Netcode.NetList`2",
            "StardewValley.Item",
            "Netcode.NetRef`1",
            "StardewValley.Item",
            "Netcode.NetRef`1",
            "Netcode.NetList`2",
            "StardewValley.Item",
            "Netcode.NetRef`1",
            "StardewValley.Item",
        ];
        let mut w = NetWriter::new();
        // 外层 NetRoot<NetRef<Dict>>
        w.write_u8(0);
        w.write_string("Netcode.NetRef`1");
        netcode::write_type_tokens(&mut w, &DICT_TOKENS);
        // 内层 NetRef<Dict>.WriteFull
        w.write_u8(0);
        netcode::write_type_tokens(&mut w, &DICT_TOKENS);
        w.write_i32(0); // 空字典 count=0
        Self::Var {
            var_name: "additional_shipped_items".to_string(),
            net_root_bytes: w.into_bytes(),
        }
    }

    /// 构造 `null` `farmEvent`（`NetRoot<NetRef<FarmEvent>>`）。
    pub fn var_null_farm_event() -> Self {
        let mut w = NetWriter::new();
        // 外层 NetRoot<NetRef<FarmEvent>>
        w.write_u8(0);
        netcode::write_type_tokens(&mut w, &["Netcode.NetRef`1", "StardewValley.Events.FarmEvent"]);
        // 内层 NetRef<FarmEvent>.WriteFull = null
        netcode::write_null_net_ref_full(&mut w);
        Self::Var {
            var_name: "farmEvent".to_string(),
            net_root_bytes: w.into_bytes(),
        }
    }

    /// 编码为 `msg 14` payload 字节。
    pub fn encode(&self) -> Vec<u8> {
        let mut w = NetWriter::new();
        match self {
            Self::Var {
                var_name,
                net_root_bytes,
            } => {
                w.write_u8(0);
                w.write_string(var_name);
                w.write_bytes(net_root_bytes);
            }
            Self::Barrier { barrier_name } => {
                w.write_u8(1);
                w.write_string(barrier_name);
            }
        }
        w.into_bytes()
    }

    /// 从 `msg 14` payload 解码。
    pub fn decode(data: &[u8]) -> Result<Self> {
        let mut r = NetReader::new(data);
        match r.read_u8()? {
            0 => Ok(Self::Var {
                var_name: r.read_string()?,
                net_root_bytes: r.remaining_slice().to_vec(),
            }),
            1 => Ok(Self::Barrier {
                barrier_name: r.read_string()?,
            }),
            other => Err(ProtocolError::InvalidValue(format!(
                "非法 newDaySync 子类型: {other}"
            ))),
        }
    }
}

/// `requestPassout`（msg `28`）载荷。
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct RequestPassoutPayload {
    pub farmer_id: i64,
}

impl RequestPassoutPayload {
    pub fn encode(&self) -> Vec<u8> {
        let mut w = NetWriter::with_capacity(8);
        w.write_i64(self.farmer_id);
        w.into_bytes()
    }

    pub fn decode(data: &[u8]) -> Result<Self> {
        let mut r = NetReader::new(data);
        Ok(Self {
            farmer_id: r.read_i64()?,
        })
    }
}

/// `passout`（msg `29`）载荷。
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct PassoutPayload {
    pub bed_location: String,
    pub bed_x: i32,
    pub bed_y: i32,
    pub has_bed: bool,
}

impl PassoutPayload {
    pub fn encode(&self) -> Vec<u8> {
        let mut w = NetWriter::new();
        w.write_string(&self.bed_location);
        w.write_i32(self.bed_x);
        w.write_i32(self.bed_y);
        w.write_bool(self.has_bed);
        w.into_bytes()
    }

    pub fn decode(data: &[u8]) -> Result<Self> {
        let mut r = NetReader::new(data);
        Ok(Self {
            bed_location: r.read_string()?,
            bed_x: r.read_i32()?,
            bed_y: r.read_i32()?,
            has_bed: r.read_bool()?,
        })
    }
}

/// `ReadyCheckMessageType` 枚举（`msg 31`）。
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
#[repr(u8)]
pub enum ReadyCheckMessageType {
    Ready = 0,
    Cancel = 1,
    Lock = 2,
    Release = 3,
    AcceptLock = 4,
    RejectLock = 5,
    UpdateAmounts = 6,
    RequireFarmers = 7,
    Finish = 8,
}

impl TryFrom<u8> for ReadyCheckMessageType {
    type Error = ProtocolError;

    fn try_from(v: u8) -> Result<Self> {
        match v {
            0 => Ok(Self::Ready),
            1 => Ok(Self::Cancel),
            2 => Ok(Self::Lock),
            3 => Ok(Self::Release),
            4 => Ok(Self::AcceptLock),
            5 => Ok(Self::RejectLock),
            6 => Ok(Self::UpdateAmounts),
            7 => Ok(Self::RequireFarmers),
            8 => Ok(Self::Finish),
            other => Err(ProtocolError::InvalidValue(format!(
                "非法 ReadyCheckMessageType: {other}"
            ))),
        }
    }
}

/// `readySync`（msg `31`）载荷。
#[derive(Debug, Clone, PartialEq, Eq)]
pub enum ReadySyncPayload {
    Ready { check_id: String },
    Cancel { check_id: String },
    Lock { check_id: String, lock_id: i32 },
    Release { check_id: String, lock_id: i32 },
    AcceptLock { check_id: String, lock_id: i32 },
    RejectLock { check_id: String, lock_id: i32 },
    UpdateAmounts {
        check_id: String,
        num_ready: i32,
        num_required: i32,
    },
    RequireFarmers {
        check_id: String,
        farmer_ids: Option<Vec<i64>>,
    },
    Finish { check_id: String },
}

impl ReadySyncPayload {
    pub fn encode(&self) -> Vec<u8> {
        let mut w = NetWriter::new();
        match self {
            Self::Ready { check_id } => {
                w.write_string(check_id);
                w.write_u8(ReadyCheckMessageType::Ready as u8);
            }
            Self::Cancel { check_id } => {
                w.write_string(check_id);
                w.write_u8(ReadyCheckMessageType::Cancel as u8);
            }
            Self::Lock { check_id, lock_id } => {
                w.write_string(check_id);
                w.write_u8(ReadyCheckMessageType::Lock as u8);
                w.write_i32(*lock_id);
            }
            Self::Release { check_id, lock_id } => {
                w.write_string(check_id);
                w.write_u8(ReadyCheckMessageType::Release as u8);
                w.write_i32(*lock_id);
            }
            Self::AcceptLock { check_id, lock_id } => {
                w.write_string(check_id);
                w.write_u8(ReadyCheckMessageType::AcceptLock as u8);
                w.write_i32(*lock_id);
            }
            Self::RejectLock { check_id, lock_id } => {
                w.write_string(check_id);
                w.write_u8(ReadyCheckMessageType::RejectLock as u8);
                w.write_i32(*lock_id);
            }
            Self::UpdateAmounts {
                check_id,
                num_ready,
                num_required,
            } => {
                w.write_string(check_id);
                w.write_u8(ReadyCheckMessageType::UpdateAmounts as u8);
                w.write_i32(*num_ready);
                w.write_i32(*num_required);
            }
            Self::RequireFarmers {
                check_id,
                farmer_ids,
            } => {
                w.write_string(check_id);
                w.write_u8(ReadyCheckMessageType::RequireFarmers as u8);
                match farmer_ids {
                    None => w.write_i32(-1),
                    Some(ids) => {
                        w.write_i32(ids.len() as i32);
                        for &id in ids {
                            w.write_i64(id);
                        }
                    }
                }
            }
            Self::Finish { check_id } => {
                w.write_string(check_id);
                w.write_u8(ReadyCheckMessageType::Finish as u8);
            }
        }
        w.into_bytes()
    }

    pub fn decode(data: &[u8]) -> Result<Self> {
        let mut r = NetReader::new(data);
        let check_id = r.read_string()?;
        let kind = ReadyCheckMessageType::try_from(r.read_u8()?)?;
        let payload = match kind {
            ReadyCheckMessageType::Ready => Self::Ready { check_id },
            ReadyCheckMessageType::Cancel => Self::Cancel { check_id },
            ReadyCheckMessageType::Lock => Self::Lock {
                check_id,
                lock_id: r.read_i32()?,
            },
            ReadyCheckMessageType::Release => Self::Release {
                check_id,
                lock_id: r.read_i32()?,
            },
            ReadyCheckMessageType::AcceptLock => Self::AcceptLock {
                check_id,
                lock_id: r.read_i32()?,
            },
            ReadyCheckMessageType::RejectLock => Self::RejectLock {
                check_id,
                lock_id: r.read_i32()?,
            },
            ReadyCheckMessageType::UpdateAmounts => Self::UpdateAmounts {
                check_id,
                num_ready: r.read_i32()?,
                num_required: r.read_i32()?,
            },
            ReadyCheckMessageType::RequireFarmers => {
                let count = r.read_i32()?;
                let farmer_ids = if count < 0 {
                    None
                } else {
                    let mut ids = Vec::with_capacity(count as usize);
                    for _ in 0..count {
                        ids.push(r.read_i64()?);
                    }
                    Some(ids)
                };
                Self::RequireFarmers {
                    check_id,
                    farmer_ids,
                }
            }
            ReadyCheckMessageType::Finish => Self::Finish { check_id },
        };
        Ok(payload)
    }
}

/// `ChestHitMessageType` 枚举（`msg 32`）。
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
#[repr(u8)]
pub enum ChestHitMessageType {
    Sync = 0,
    Move = 1,
    Delete = 2,
}

/// `chestHitSync`（msg `32`）载荷。
#[derive(Debug, Clone, PartialEq)]
pub enum ChestHitSyncPayload {
    Sync {
        is_structure: bool,
        loc_name: String,
        chest_x: i32,
        chest_y: i32,
        tool_pos: Vector2,
        standing_x: i32,
        standing_y: i32,
        direction: i32,
        hold_down_click: bool,
        tool_can_hit: bool,
        recently_hit: bool,
    },
    Move {
        loc_name: String,
        src_x: i32,
        src_y: i32,
        dst_x: i32,
        dst_y: i32,
    },
    Delete {
        loc_name: String,
        tile_x: i32,
        tile_y: i32,
    },
}

impl ChestHitSyncPayload {
    pub fn encode(&self) -> Vec<u8> {
        let mut w = NetWriter::new();
        match self {
            Self::Sync {
                is_structure,
                loc_name,
                chest_x,
                chest_y,
                tool_pos,
                standing_x,
                standing_y,
                direction,
                hold_down_click,
                tool_can_hit,
                recently_hit,
            } => {
                w.write_u8(ChestHitMessageType::Sync as u8);
                w.write_bool(*is_structure);
                w.write_string(loc_name);
                w.write_i32(*chest_x);
                w.write_i32(*chest_y);
                w.write_vector2(*tool_pos);
                w.write_i32(*standing_x);
                w.write_i32(*standing_y);
                w.write_i32(*direction);
                w.write_bool(*hold_down_click);
                w.write_bool(*tool_can_hit);
                w.write_bool(*recently_hit);
            }
            Self::Move {
                loc_name,
                src_x,
                src_y,
                dst_x,
                dst_y,
            } => {
                w.write_u8(ChestHitMessageType::Move as u8);
                w.write_string(loc_name);
                w.write_i32(*src_x);
                w.write_i32(*src_y);
                w.write_i32(*dst_x);
                w.write_i32(*dst_y);
            }
            Self::Delete {
                loc_name,
                tile_x,
                tile_y,
            } => {
                w.write_u8(ChestHitMessageType::Delete as u8);
                w.write_string(loc_name);
                w.write_i32(*tile_x);
                w.write_i32(*tile_y);
            }
        }
        w.into_bytes()
    }

    pub fn decode(data: &[u8]) -> Result<Self> {
        let mut r = NetReader::new(data);
        match r.read_u8()? {
            0 => Ok(Self::Sync {
                is_structure: r.read_bool()?,
                loc_name: r.read_string()?,
                chest_x: r.read_i32()?,
                chest_y: r.read_i32()?,
                tool_pos: r.read_vector2()?,
                standing_x: r.read_i32()?,
                standing_y: r.read_i32()?,
                direction: r.read_i32()?,
                hold_down_click: r.read_bool()?,
                tool_can_hit: r.read_bool()?,
                recently_hit: r.read_bool()?,
            }),
            1 => Ok(Self::Move {
                loc_name: r.read_string()?,
                src_x: r.read_i32()?,
                src_y: r.read_i32()?,
                dst_x: r.read_i32()?,
                dst_y: r.read_i32()?,
            }),
            2 => Ok(Self::Delete {
                loc_name: r.read_string()?,
                tile_x: r.read_i32()?,
                tile_y: r.read_i32()?,
            }),
            other => Err(ProtocolError::InvalidValue(format!(
                "非法 ChestHitMessageType: {other}"
            ))),
        }
    }
}

/// `DedicatedServerMessageType` 枚举（`msg 33`）。
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
#[repr(u8)]
pub enum DedicatedServerMessageType {
    EventDone = 0,
    HostAction = 1,
}

/// `dedicatedServerSync`（msg `33`）载荷。
#[derive(Debug, Clone, PartialEq, Eq)]
pub enum DedicatedServerSyncPayload {
    EventDone {
        loc_name: String,
        is_structure: bool,
        event_id: String,
    },
    HostAction {
        action: String,
        raw_args: Vec<u8>,
    },
}

impl DedicatedServerSyncPayload {
    pub fn encode(&self) -> Vec<u8> {
        let mut w = NetWriter::new();
        match self {
            Self::EventDone {
                loc_name,
                is_structure,
                event_id,
            } => {
                w.write_u8(DedicatedServerMessageType::EventDone as u8);
                w.write_string(loc_name);
                w.write_u8(u8::from(*is_structure));
                w.write_string(event_id);
            }
            Self::HostAction { action, raw_args } => {
                w.write_u8(DedicatedServerMessageType::HostAction as u8);
                w.write_string(action);
                w.write_bytes(raw_args);
            }
        }
        w.into_bytes()
    }

    pub fn decode(data: &[u8]) -> Result<Self> {
        let mut r = NetReader::new(data);
        match r.read_u8()? {
            0 => Ok(Self::EventDone {
                loc_name: r.read_string()?,
                is_structure: r.read_u8()? != 0,
                event_id: r.read_string()?,
            }),
            1 => Ok(Self::HostAction {
                action: r.read_string()?,
                raw_args: r.remaining_slice().to_vec(),
            }),
            other => Err(ProtocolError::InvalidValue(format!(
                "非法 DedicatedServerMessageType: {other}"
            ))),
        }
    }
}

/// 为代理抓包与服务端日志生成单条消息的可读摘要。
pub fn decode_summary(msg: &RawGameMessage, direction: Direction) -> String {
    let dir_str = match direction {
        Direction::C2S => "C->S",
        Direction::S2C => "S->C",
    };
    let name = msg
        .kind()
        .map(|k| k.as_name())
        .unwrap_or("unknown");
    let detail = match msg.kind() {
        Some(MessageType::AvailableFarmhands) => AvailableFarmhandsPayload::decode(&msg.payload)
            .map(|p| {
                format!(
                    "year={} season={} day={} count={} farmhandBytes={}",
                    p.year,
                    p.season_index,
                    p.day_of_month,
                    p.count,
                    p.raw_farmhands_bytes.len()
                )
            })
            .unwrap_or_else(|e| format!("decode_err={e}")),
        Some(MessageType::ConnectionMessage) => ConnectionMessagePayload::decode(&msg.payload)
            .map(|p| format!("key=\"{}\"", p.translation_key))
            .unwrap_or_else(|e| format!("decode_err={e}")),
        Some(MessageType::PlayerIntroduction) => match direction {
            Direction::C2S => {
                let p = PlayerIntroductionC2S::decode(&msg.payload);
                match p.extract_farmer_xml() {
                    Ok((id, xml)) => {
                        let snippet: String = xml.chars().take(120).collect();
                        format!("assignedId={id} bytes={} xml={snippet:?}", p.farmer_packet.len())
                    }
                    Err(_) => format!("bytes={}", p.farmer_packet.len()),
                }
            }
            Direction::S2C => PlayerIntroductionS2C::decode(&msg.payload)
                .map(|p| format!("user=\"{}\" bytes={}", p.user_name, p.farmer_packet.len()))
                .unwrap_or_else(|e| format!("decode_err={e}")),
        },
        Some(MessageType::WarpFarmer) => WarpFarmerPayload::decode(&msg.payload)
            .map(|p| {
                format!(
                    "to=\"{}\" ({},{}) flags=0x{:02X} struct={} needsInfo={}",
                    p.name,
                    p.x,
                    p.y,
                    p.flags.0,
                    p.flags.is_structure(),
                    p.flags.needs_info()
                )
            })
            .unwrap_or_else(|e| format!("decode_err={e}")),
        Some(MessageType::ChatMessage) => ChatMessagePayload::decode(&msg.payload)
            .map(|p| {
                format!(
                    "to={} lang={} msg={:?}",
                    p.recipient_id, p.language_code, p.message
                )
            })
            .unwrap_or_else(|e| format!("decode_err={e}")),
        Some(MessageType::ChatInfoMessage) => ChatInfoMessagePayload::decode(&msg.payload)
            .map(|p| format!("key=\"{}\" args={:?}", p.message_key, p.args))
            .unwrap_or_else(|e| format!("decode_err={e}")),
        Some(MessageType::ReadySync) => ReadySyncPayload::decode(&msg.payload)
            .map(|p| format!("{p:?}"))
            .unwrap_or_else(|e| format!("decode_err={e}")),
        Some(MessageType::ChestHitSync) => ChestHitSyncPayload::decode(&msg.payload)
            .map(|p| format!("{p:?}"))
            .unwrap_or_else(|e| format!("decode_err={e}")),
        Some(MessageType::DedicatedServerSync) => DedicatedServerSyncPayload::decode(&msg.payload)
            .map(|p| format!("{p:?}"))
            .unwrap_or_else(|e| format!("decode_err={e}")),
        Some(MessageType::FarmerDelta) => {
            let mut r = NetReader::new(&msg.payload);
            let target = r.read_i64().unwrap_or(0);
            format!("targetFarmer={target} deltaBytes={}", r.remaining())
        }
        Some(MessageType::LocationDelta) => {
            let mut r = NetReader::new(&msg.payload);
            let is_struct = r.read_bool().unwrap_or(false);
            let loc = r.read_string().unwrap_or_default();
            format!("loc=\"{loc}\" struct={is_struct} deltaBytes={}", r.remaining())
        }
        Some(MessageType::NewDaySync) => NewDaySyncPayload::decode(&msg.payload)
            .map(|p| match p {
                NewDaySyncPayload::Var {
                    var_name,
                    net_root_bytes,
                } => format!("var=\"{var_name}\" rootBytes={}", net_root_bytes.len()),
                NewDaySyncPayload::Barrier { barrier_name } => format!("barrier=\"{barrier_name}\""),
            })
            .unwrap_or_else(|e| format!("decode_err={e}")),
        Some(MessageType::RequestPassout) => RequestPassoutPayload::decode(&msg.payload)
            .map(|p| format!("targetFarmer={}", p.farmer_id))
            .unwrap_or_else(|e| format!("decode_err={e}")),
        Some(MessageType::Passout) => PassoutPayload::decode(&msg.payload)
            .map(|p| {
                format!(
                    "bed=\"{}\" ({},{}) hasBed={}",
                    p.bed_location, p.bed_x, p.bed_y, p.has_bed
                )
            })
            .unwrap_or_else(|e| format!("decode_err={e}")),
        Some(MessageType::StartNewDaySync) => "start".to_string(),
        _ => format!("payloadBytes={}", msg.payload.len()),
    };
    format!(
        "[{dir_str}] msg{:02}({name}) farmer={} {detail}",
        msg.message_type, msg.farmer_id
    )
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn asymmetric_player_introduction() {
        let mut w = NetWriter::new();
        let mut clock = netcode::NetClock::new();
        clock.tick();
        let inner = netcode::NetRef::with_xml(clock.net_version.clone(), b"<Farmer/>".to_vec(), vec![9]);
        netcode::NetRoot::new(clock, inner).write_connection_packet(0, &mut w);
        let pkt = w.into_bytes();

        let c2s = PlayerIntroductionC2S {
            farmer_packet: pkt.clone(),
        };
        let (id, xml) = c2s.extract_farmer_xml().unwrap();
        assert_eq!(id, 0);
        assert_eq!(xml, "<Farmer/>");

        let s2c = PlayerIntroductionS2C {
            user_name: "127.0.0.1".into(),
            farmer_packet: pkt,
        };
        let encoded = s2c.encode();
        let decoded = PlayerIntroductionS2C::decode(&encoded).unwrap();
        assert_eq!(decoded, s2c);
    }

    #[test]
    fn ready_chest_and_dedicated_roundtrip() {
        let r_msg = ReadySyncPayload::RequireFarmers {
            check_id: "sleep".into(),
            farmer_ids: Some(vec![10, 20]),
        };
        assert_eq!(ReadySyncPayload::decode(&r_msg.encode()).unwrap(), r_msg);

        let c_msg = ChestHitSyncPayload::Move {
            loc_name: "Farm".into(),
            src_x: 1,
            src_y: 2,
            dst_x: 3,
            dst_y: 4,
        };
        assert_eq!(ChestHitSyncPayload::decode(&c_msg.encode()).unwrap(), c_msg);

        let d_msg = DedicatedServerSyncPayload::EventDone {
            loc_name: "Town".into(),
            is_structure: false,
            event_id: "12345".into(),
        };
        assert_eq!(
            DedicatedServerSyncPayload::decode(&d_msg.encode()).unwrap(),
            d_msg
        );
    }

    #[test]
    fn new_day_sync_vars_and_passout_roundtrip() {
        for msg in [
            NewDaySyncPayload::barrier("start"),
            NewDaySyncPayload::var_net_int("seed", 42),
            NewDaySyncPayload::var_net_bool("saved", true),
            NewDaySyncPayload::var_net_bool("finished", true),
            NewDaySyncPayload::var_empty_weddings(),
            NewDaySyncPayload::var_empty_additional_shipped_items(),
            NewDaySyncPayload::var_null_farm_event(),
        ] {
            let enc = msg.encode();
            assert_eq!(NewDaySyncPayload::decode(&enc).unwrap(), msg);
        }

        let rp = RequestPassoutPayload { farmer_id: 1001 };
        assert_eq!(RequestPassoutPayload::decode(&rp.encode()).unwrap(), rp);

        let po = PassoutPayload {
            bed_location: "FarmHouse".into(),
            bed_x: 10,
            bed_y: 9,
            has_bed: true,
        };
        assert_eq!(PassoutPayload::decode(&po.encode()).unwrap(), po);

        // 校验 additional_shipped_items 与 farmEvent 外层泛型类型 token 递归完整无残留
        if let NewDaySyncPayload::Var { net_root_bytes, .. } =
            NewDaySyncPayload::var_empty_additional_shipped_items()
        {
            let mut r = NetReader::new(&net_root_bytes);
            assert_eq!(r.read_u8().unwrap(), 0);
            let outer = netcode::read_type_tokens(&mut r).unwrap();
            assert_eq!(outer.len(), 11);
            assert_eq!(r.read_u8().unwrap(), 0);
            let inner = netcode::read_type_tokens(&mut r).unwrap();
            assert_eq!(inner.len(), 10);
            assert_eq!(r.read_i32().unwrap(), 0);
            assert_eq!(r.remaining(), 0);
        }
        if let NewDaySyncPayload::Var { net_root_bytes, .. } =
            NewDaySyncPayload::var_empty_weddings()
        {
            let mut r = NetReader::new(&net_root_bytes);
            assert_eq!(r.read_u8().unwrap(), 0);
            let outer = netcode::read_type_tokens(&mut r).unwrap();
            assert_eq!(outer, vec!["Netcode.NetRef`1", "Netcode.NetLongList"]);
            assert_eq!(r.read_u8().unwrap(), 0);
            let inner = netcode::read_type_tokens(&mut r).unwrap();
            assert_eq!(inner, vec!["Netcode.NetLongList"]);
            let (cnt, arr_tok, cap) = netcode::read_net_list_full(&mut r, |rd, _| {
                let _ = rd.read_i64()?;
                Ok(())
            })
            .unwrap();
            assert_eq!((cnt, cap), (0, 10));
            assert_eq!(arr_tok.len(), 3);
            assert_eq!(r.remaining(), 0);
        }
    }
}
