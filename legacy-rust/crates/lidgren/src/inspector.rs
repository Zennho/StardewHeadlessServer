//! 无侵入旁路 Lidgren 解析器，供透明抓包代理（`proxy`）解码单向流量。

use crate::error::Result;
use crate::fragment::FragmentAssembler;
use crate::handshake;
use crate::packet::{decode_datagram, NetMessageType};
use crate::reliable::ReliableOrderedReceiver;

/// 旁路解析出的高层事件。
#[derive(Debug, Clone)]
pub enum InspectedPacket {
    /// 发现请求（136）。
    DiscoveryRequest,
    /// 发现响应（137）。
    DiscoveryResponse {
        protocol_version: String,
        server_name: String,
    },
    /// 发起连接（131）。
    Connect {
        app_identifier: String,
        unique_id: i64,
    },
    /// 批准连接（132）。
    ConnectResponse {
        app_identifier: String,
        unique_id: i64,
    },
    /// 连接确认（133）。
    ConnectionEstablished,
    /// 断连（135）。
    Disconnect { reason: String },
    /// Ping（129）。
    Ping(u8),
    /// Pong（130）。
    Pong(u8),
    /// Acknowledge（134）。
    Acknowledge(usize),
    /// 已完成重组的完整业务消息载荷（`UserReliableOrdered1`）。
    GameData { payload: Vec<u8> },
}

/// 单方向旁路 Lidgren 解析器。
#[derive(Debug, Default)]
pub struct LidgrenInspector {
    receiver: ReliableOrderedReceiver,
    assembler: FragmentAssembler,
}

impl LidgrenInspector {
    /// 重置窗口与分片状态（如检测到新连接握手时调用）。
    pub fn reset(&mut self) {
        self.receiver = ReliableOrderedReceiver::default();
        self.assembler.clear();
    }

    /// 喂入一个原始 UDP 数据报，返回本次解出的所有事件。
    pub fn inspect_datagram(&mut self, data: &[u8]) -> Result<Vec<InspectedPacket>> {
        let packets = decode_datagram(data)?;
        let mut events = Vec::new();
        for pkt in packets {
            match NetMessageType::from_known(pkt.msg_type) {
                Some(NetMessageType::Discovery) => events.push(InspectedPacket::DiscoveryRequest),
                Some(NetMessageType::DiscoveryResponse) => {
                    let (protocol_version, server_name) =
                        handshake::decode_discovery_response(&pkt.payload)?;
                    events.push(InspectedPacket::DiscoveryResponse {
                        protocol_version,
                        server_name,
                    });
                }
                Some(NetMessageType::Connect) => {
                    let hs = handshake::HandshakePayload::decode(&pkt.payload)?;
                    self.reset();
                    events.push(InspectedPacket::Connect {
                        app_identifier: hs.app_identifier,
                        unique_id: hs.unique_identifier,
                    });
                }
                Some(NetMessageType::ConnectResponse) => {
                    let hs = handshake::HandshakePayload::decode(&pkt.payload)?;
                    events.push(InspectedPacket::ConnectResponse {
                        app_identifier: hs.app_identifier,
                        unique_id: hs.unique_identifier,
                    });
                }
                Some(NetMessageType::ConnectionEstablished) => {
                    events.push(InspectedPacket::ConnectionEstablished);
                }
                Some(NetMessageType::Disconnect) => {
                    let reason = handshake::decode_disconnect(&pkt.payload);
                    events.push(InspectedPacket::Disconnect { reason });
                }
                Some(NetMessageType::Ping) => {
                    if let Ok(num) = handshake::decode_ping(&pkt.payload) {
                        events.push(InspectedPacket::Ping(num));
                    }
                }
                Some(NetMessageType::Pong) => {
                    if let Ok((num, _)) = handshake::decode_pong(&pkt.payload) {
                        events.push(InspectedPacket::Pong(num));
                    }
                }
                Some(NetMessageType::Acknowledge) => {
                    let acks = handshake::decode_acknowledge(&pkt.payload)?;
                    events.push(InspectedPacket::Acknowledge(acks.len()));
                }
                Some(NetMessageType::UserReliableOrdered1) => {
                    let (_, ordered) = self.receiver.receive(pkt);
                    for item in ordered {
                        if let Some(full) = self.assembler.feed(item)? {
                            events.push(InspectedPacket::GameData { payload: full });
                        }
                    }
                }
                _ => {}
            }
        }
        Ok(events)
    }
}
