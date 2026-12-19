//! Lidgren 库控制消息（握手、发现、心跳、ACK、断连）编解码。

use crate::error::{LidgrenError, Result};
use crate::packet::{encode_net_string, read_net_string, NetMessageType, RawPacket};

/// `Connect` 与 `ConnectResponse` 公共载荷。
#[derive(Debug, Clone, PartialEq)]
pub struct HandshakePayload {
    /// 应用标识符（星露谷为 `"StardewValley"`）。
    pub app_identifier: String,
    /// 发送端 `UniqueIdentifier`。
    pub unique_identifier: i64,
    /// 发送端本地相对时间（秒）。
    pub remote_time: f32,
    /// 可选附加 Hail 字节。
    pub hail: Vec<u8>,
}

impl HandshakePayload {
    /// 解码 `Connect` / `ConnectResponse` 载荷。
    pub fn decode(data: &[u8]) -> Result<Self> {
        let mut pos = 0;
        let app_identifier = read_net_string(data, &mut pos)?;
        let remaining = data.len().saturating_sub(pos);
        if remaining < 12 {
            return Err(LidgrenError::Truncated {
                needed: 12,
                remaining,
            });
        }
        let unique_identifier = i64::from_le_bytes(data[pos..pos + 8].try_into().unwrap());
        pos += 8;
        let remote_time = f32::from_le_bytes(data[pos..pos + 4].try_into().unwrap());
        pos += 4;
        let hail = data[pos..].to_vec();
        Ok(Self {
            app_identifier,
            unique_identifier,
            remote_time,
            hail,
        })
    }

    /// 编码为字节载荷。
    pub fn encode(&self) -> Vec<u8> {
        let mut out = Vec::with_capacity(self.app_identifier.len() + 16 + self.hail.len());
        encode_net_string(&mut out, &self.app_identifier);
        out.extend_from_slice(&self.unique_identifier.to_le_bytes());
        out.extend_from_slice(&self.remote_time.to_le_bytes());
        out.extend_from_slice(&self.hail);
        out
    }

    /// 打包为 `ConnectResponse` 原始包。
    pub fn into_connect_response(self) -> RawPacket {
        RawPacket::unfragmented(NetMessageType::ConnectResponse as u8, 0, self.encode())
    }
}

/// 编码 `DiscoveryResponse` 原始包。
pub fn encode_discovery_response(protocol_version: &str, server_name: &str) -> RawPacket {
    let mut payload = Vec::with_capacity(protocol_version.len() + server_name.len() + 4);
    encode_net_string(&mut payload, protocol_version);
    encode_net_string(&mut payload, server_name);
    RawPacket::unfragmented(NetMessageType::DiscoveryResponse as u8, 0, payload)
}

/// 解码 `DiscoveryResponse` 载荷，返回 `(protocol_version, server_name)`。
pub fn decode_discovery_response(data: &[u8]) -> Result<(String, String)> {
    let mut pos = 0;
    let protocol_version = read_net_string(data, &mut pos)?;
    let server_name = read_net_string(data, &mut pos)?;
    Ok((protocol_version, server_name))
}

/// 编码 `ConnectionEstablished` 原始包。
pub fn encode_connection_established(local_time_sec: f32) -> RawPacket {
    RawPacket::unfragmented(
        NetMessageType::ConnectionEstablished as u8,
        0,
        local_time_sec.to_le_bytes().to_vec(),
    )
}

/// 解码 `ConnectionEstablished` 中的发送端时间戳（秒）。
pub fn decode_connection_established(data: &[u8]) -> Result<f32> {
    if data.len() < 4 {
        return Err(LidgrenError::Truncated {
            needed: 4,
            remaining: data.len(),
        });
    }
    Ok(f32::from_le_bytes(data[0..4].try_into().unwrap()))
}

/// 编码 `Ping` 原始包。
pub fn encode_ping(ping_number: u8) -> RawPacket {
    RawPacket::unfragmented(NetMessageType::Ping as u8, 0, vec![ping_number])
}

/// 解码 `Ping` 序号。
pub fn decode_ping(data: &[u8]) -> Result<u8> {
    data.first().copied().ok_or(LidgrenError::Truncated {
        needed: 1,
        remaining: 0,
    })
}

/// 编码 `Pong` 原始包。
pub fn encode_pong(ping_number: u8, local_time_sec: f32) -> RawPacket {
    let mut payload = Vec::with_capacity(5);
    payload.push(ping_number);
    payload.extend_from_slice(&local_time_sec.to_le_bytes());
    RawPacket::unfragmented(NetMessageType::Pong as u8, 0, payload)
}

/// 解码 `Pong` 载荷，返回 `(ping_number, remote_time_sec)`。
pub fn decode_pong(data: &[u8]) -> Result<(u8, f32)> {
    if data.len() < 5 {
        return Err(LidgrenError::Truncated {
            needed: 5,
            remaining: data.len(),
        });
    }
    let ping_number = data[0];
    let remote_time = f32::from_le_bytes(data[1..5].try_into().unwrap());
    Ok((ping_number, remote_time))
}

/// 编码一条 `Acknowledge` 原始包（每项 3 字节：`msg_type + seq_le16`）。
pub fn encode_acknowledge(acks: &[(u8, u16)]) -> RawPacket {
    let mut payload = Vec::with_capacity(acks.len() * 3);
    for &(msg_type, seq) in acks {
        payload.push(msg_type);
        payload.extend_from_slice(&seq.to_le_bytes());
    }
    RawPacket::unfragmented(NetMessageType::Acknowledge as u8, 0, payload)
}

/// 解码 `Acknowledge` 载荷为 `(msg_type, seq)` 列表。
pub fn decode_acknowledge(data: &[u8]) -> Result<Vec<(u8, u16)>> {
    let mut out = Vec::with_capacity(data.len() / 3);
    let mut i = 0;
    while i + 3 <= data.len() {
        let msg_type = data[i];
        let seq = u16::from_le_bytes([data[i + 1], data[i + 2]]);
        out.push((msg_type, seq));
        i += 3;
    }
    Ok(out)
}

/// 编码 `Disconnect` 原始包。
pub fn encode_disconnect(reason: &str) -> RawPacket {
    let mut payload = Vec::with_capacity(reason.len() + 2);
    encode_net_string(&mut payload, reason);
    RawPacket::unfragmented(NetMessageType::Disconnect as u8, 0, payload)
}

/// 解码 `Disconnect` 原因字符串（异常或空包时回退空字符串）。
pub fn decode_disconnect(data: &[u8]) -> String {
    let mut pos = 0;
    read_net_string(data, &mut pos).unwrap_or_default()
}

/// 编码 `ExpandMTUSuccess` 原始包。
pub fn encode_expand_mtu_success(size: i32) -> RawPacket {
    RawPacket::unfragmented(
        NetMessageType::ExpandMTUSuccess as u8,
        0,
        size.to_le_bytes().to_vec(),
    )
}
