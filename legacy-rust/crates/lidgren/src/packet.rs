//! Lidgren 5 字节通用包头、单数据报多消息打包、LEB128 与分片头编解码。

use crate::error::{LidgrenError, Result};

/// 通用 Lidgren 消息头固定字节数。
pub const HEADER_BYTE_SIZE: usize = 5;

/// 序列号模数（`0..1024`）。
pub const NUM_SEQUENCE_NUMBERS: u16 = 1024;

/// 最大分片组编号上限（回绕范围 `1..=65533`）。
pub const MAX_FRAGMENTATION_GROUPS: u32 = 65534;

/// `ReliableOrdered` 通道默认滑动窗口大小。
pub const RELIABLE_ORDERED_WINDOW_SIZE: usize = 64;

/// 星露谷使用的唯一业务可靠有序通道编号（`UserReliableOrdered1`）。
pub const RELIABLE_ORDERED_CHANNEL_0: u8 = 67;

/// Lidgren `NetMessageType` 枚举（精确对齐 `2012.1.7.0`）。
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash)]
#[repr(u8)]
pub enum NetMessageType {
    /// 未连接数据。
    Unconnected = 0,
    /// 可靠有序通道 0（星露谷唯一业务通道）。
    UserReliableOrdered1 = 67,
    /// 库错误。
    LibraryError = 128,
    /// 心跳 Ping。
    Ping = 129,
    /// 心跳 Pong。
    Pong = 130,
    /// 发起连接握手。
    Connect = 131,
    /// 服务端批准连接响应。
    ConnectResponse = 132,
    /// 客户端确认连接建立。
    ConnectionEstablished = 133,
    /// 可靠消息确认。
    Acknowledge = 134,
    /// 断开连接。
    Disconnect = 135,
    /// 局域网/直连发现请求。
    Discovery = 136,
    /// 局域网/直连发现响应。
    DiscoveryResponse = 137,
    /// MTU 探测请求。
    ExpandMTURequest = 140,
    /// MTU 探测成功响应。
    ExpandMTUSuccess = 141,
}

impl NetMessageType {
    /// 判断原始类型字节是否属于库控制消息（`>= 128`）。
    #[inline]
    pub const fn is_library_message(raw: u8) -> bool {
        raw >= 128
    }

    /// 判断原始类型字节是否落在未使用的保留区间（`99..=127`）。
    #[inline]
    pub const fn is_reserved(raw: u8) -> bool {
        raw >= 99 && raw <= 127
    }

    /// 将原始字节转为已知枚举值；其他合法业务通道返回 `None`。
    pub fn from_known(raw: u8) -> Option<Self> {
        match raw {
            0 => Some(Self::Unconnected),
            67 => Some(Self::UserReliableOrdered1),
            128 => Some(Self::LibraryError),
            129 => Some(Self::Ping),
            130 => Some(Self::Pong),
            131 => Some(Self::Connect),
            132 => Some(Self::ConnectResponse),
            133 => Some(Self::ConnectionEstablished),
            134 => Some(Self::Acknowledge),
            135 => Some(Self::Disconnect),
            136 => Some(Self::Discovery),
            137 => Some(Self::DiscoveryResponse),
            140 => Some(Self::ExpandMTURequest),
            141 => Some(Self::ExpandMTUSuccess),
            _ => None,
        }
    }
}

/// 从 UDP 数据报中解出的一条原始 Lidgren 消息。
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct RawPacket {
    /// 原始 `NetMessageType` 字节。
    pub msg_type: u8,
    /// 15 位序列号（业务通道取值 `0..1024`）。
    pub sequence_number: u16,
    /// 是否为分片消息。
    pub is_fragmented: bool,
    /// 载荷精确位长度。
    pub payload_bit_length: u16,
    /// 载荷字节（长度等于 `bytes_to_hold_bits(payload_bit_length)`）。
    pub payload: Vec<u8>,
}

impl RawPacket {
    /// 构造非分片的整字节载荷包。
    pub fn unfragmented(msg_type: u8, sequence_number: u16, payload: Vec<u8>) -> Self {
        let bit_len = (payload.len() * 8) as u16;
        Self {
            msg_type,
            sequence_number,
            is_fragmented: false,
            payload_bit_length: bit_len,
            payload,
        }
    }

    /// 构造分片包（`payload` 须已包含 `FragmentHeader` 与分片数据）。
    pub fn fragmented(
        msg_type: u8,
        sequence_number: u16,
        payload_bit_length: u16,
        payload: Vec<u8>,
    ) -> Self {
        Self {
            msg_type,
            sequence_number,
            is_fragmented: true,
            payload_bit_length,
            payload,
        }
    }

    /// 返回编码后的总字节长度（5 字节头 + 载荷字节数）。
    #[inline]
    pub fn encoded_len(&self) -> usize {
        HEADER_BYTE_SIZE + bytes_to_hold_bits(self.payload_bit_length as usize)
    }

    /// 将当前消息编码并追加写入目标缓冲。
    pub fn encode_into(&self, out: &mut Vec<u8>) {
        out.push(self.msg_type);
        let b1 = ((self.sequence_number << 1) as u8) | u8::from(self.is_fragmented);
        let b2 = (self.sequence_number >> 7) as u8;
        out.push(b1);
        out.push(b2);
        out.extend_from_slice(&self.payload_bit_length.to_le_bytes());
        let expected_bytes = bytes_to_hold_bits(self.payload_bit_length as usize);
        debug_assert_eq!(
            self.payload.len(),
            expected_bytes,
            "RawPacket 载荷长度与 payload_bit_length 不匹配"
        );
        out.extend_from_slice(&self.payload[..expected_bytes]);
    }

    /// 编码为独立字节数组。
    pub fn encode(&self) -> Vec<u8> {
        let mut out = Vec::with_capacity(self.encoded_len());
        self.encode_into(&mut out);
        out
    }
}

/// 分片消息头（4 个无符号 LEB128 变长整数）。
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct FragmentHeader {
    /// 分片组 ID。
    pub group: u32,
    /// 重组后总位长度。
    pub total_bits: u32,
    /// 除最后一片外每片的最大字节数。
    pub chunk_byte_size: u32,
    /// 当前分片序号（从 `0` 开始）。
    pub chunk_number: u32,
}

impl FragmentHeader {
    /// 将分片头写入字节缓冲。
    pub fn encode_into(&self, out: &mut Vec<u8>) {
        write_var_u32(out, self.group);
        write_var_u32(out, self.total_bits);
        write_var_u32(out, self.chunk_byte_size);
        write_var_u32(out, self.chunk_number);
    }

    /// 从缓冲起始位置解码分片头，返回 `(头部结构体, 已消费字节数)`。
    pub fn decode(buf: &[u8]) -> Result<(Self, usize)> {
        let mut pos = 0;
        let group = read_var_u32(buf, &mut pos)?;
        let total_bits = read_var_u32(buf, &mut pos)?;
        let chunk_byte_size = read_var_u32(buf, &mut pos)?;
        let chunk_number = read_var_u32(buf, &mut pos)?;
        Ok((
            Self {
                group,
                total_bits,
                chunk_byte_size,
                chunk_number,
            },
            pos,
        ))
    }
}

/// 计算容纳指定比特数所需的最小字节数（向上取整）。
#[inline]
pub const fn bytes_to_hold_bits(num_bits: usize) -> usize {
    num_bits.div_ceil(8)
}

/// 计算无符号 LEB128 编码长度。
#[inline]
pub const fn var_u32_len(mut value: u32) -> usize {
    let mut len = 1;
    while value >= 128 {
        value >>= 7;
        len += 1;
    }
    len
}

/// 计算分片头字节大小（与 `NetFragmentationHelper.GetFragmentationHeaderSize` 等价）。
#[inline]
pub const fn fragmentation_header_size(
    group_id: u32,
    total_bytes: usize,
    chunk_byte_size: usize,
    num_chunks: usize,
) -> usize {
    var_u32_len(group_id)
        + var_u32_len((total_bytes * 8) as u32)
        + var_u32_len(chunk_byte_size as u32)
        + var_u32_len(num_chunks as u32)
}

/// 计算指定 MTU 下最优单片字节数（严格对齐 `NetFragmentationHelper.GetBestChunkSize`）。
pub fn get_best_chunk_size(group: u32, total_bytes: usize, mtu: usize) -> Result<usize> {
    if mtu <= HEADER_BYTE_SIZE + 8 {
        return Err(LidgrenError::InvalidFragment(format!(
            "MTU {mtu} 过小，无法分片"
        )));
    }
    let mut chunk_size = mtu - HEADER_BYTE_SIZE - 4;
    if chunk_size == 0 {
        return Err(LidgrenError::InvalidFragment("分片大小下溢".into()));
    }
    let hdr = fragmentation_header_size(group, total_bytes, chunk_size, total_bytes / chunk_size);
    chunk_size = mtu.saturating_sub(HEADER_BYTE_SIZE + hdr);
    loop {
        if chunk_size <= 1 {
            return Err(LidgrenError::InvalidFragment(
                "无法为当前 MTU 计算合法分片大小".into(),
            ));
        }
        chunk_size -= 1;
        let num_chunks = total_bytes.div_ceil(chunk_size);
        let hdr_size = fragmentation_header_size(group, total_bytes, chunk_size, num_chunks);
        if chunk_size + hdr_size + HEADER_BYTE_SIZE + 1 < mtu {
            return Ok(chunk_size);
        }
    }
}

/// 写入无符号 LEB128 变长 `u32`。
pub fn write_var_u32(out: &mut Vec<u8>, mut value: u32) {
    while value >= 128 {
        out.push(((value & 0x7F) as u8) | 0x80);
        value >>= 7;
    }
    out.push(value as u8);
}

/// 读取无符号 LEB128 变长 `u32`。
pub fn read_var_u32(buf: &[u8], pos: &mut usize) -> Result<u32> {
    let mut result = 0u32;
    let mut shift = 0u32;
    loop {
        if *pos >= buf.len() {
            return Err(LidgrenError::Truncated {
                needed: 1,
                remaining: 0,
            });
        }
        if shift >= 35 {
            return Err(LidgrenError::VarIntOverflow);
        }
        let b = buf[*pos];
        *pos += 1;
        result |= ((b & 0x7F) as u32) << (shift & 0x1F);
        if (b & 0x80) == 0 {
            return Ok(result);
        }
        shift += 7;
    }
}

/// 按 Lidgren `NetBuffer.Write(string)` 格式编码字符串（LEB128 字节长度 + UTF-8）。
pub fn encode_net_string(out: &mut Vec<u8>, s: &str) {
    let bytes = s.as_bytes();
    write_var_u32(out, bytes.len() as u32);
    out.extend_from_slice(bytes);
}

/// 按 Lidgren `NetBuffer.ReadString()` 格式解码字符串。
pub fn read_net_string(buf: &[u8], pos: &mut usize) -> Result<String> {
    let len = read_var_u32(buf, pos)? as usize;
    let remaining = buf.len().saturating_sub(*pos);
    if remaining < len {
        return Err(LidgrenError::Truncated {
            needed: len,
            remaining,
        });
    }
    let slice = &buf[*pos..*pos + len];
    *pos += len;
    Ok(String::from_utf8(slice.to_vec())?)
}

/// 解包单个 UDP 数据报中的一条或多条 Lidgren 消息。
pub fn decode_datagram(data: &[u8]) -> Result<Vec<RawPacket>> {
    let mut packets = Vec::new();
    let mut offset = 0usize;
    while data.len().saturating_sub(offset) >= HEADER_BYTE_SIZE {
        let msg_type = data[offset];
        let b1 = data[offset + 1];
        let b2 = data[offset + 2];
        let is_fragmented = (b1 & 1) == 1;
        let sequence_number = ((b1 as u16) >> 1) | ((b2 as u16) << 7);
        let payload_bit_length = u16::from_le_bytes([data[offset + 3], data[offset + 4]]);
        offset += HEADER_BYTE_SIZE;

        let payload_bytes = bytes_to_hold_bits(payload_bit_length as usize);
        let remaining = data.len().saturating_sub(offset);
        if remaining < payload_bytes {
            return Err(LidgrenError::Truncated {
                needed: payload_bytes,
                remaining,
            });
        }
        if NetMessageType::is_reserved(msg_type) {
            return Err(LidgrenError::InvalidMessageType(msg_type));
        }
        let payload = data[offset..offset + payload_bytes].to_vec();
        offset += payload_bytes;

        packets.push(RawPacket {
            msg_type,
            sequence_number,
            is_fragmented,
            payload_bit_length,
            payload,
        });
    }
    Ok(packets)
}

/// 将多条 `RawPacket` 按 MTU 限制打包进若干 UDP 数据报。
pub fn pack_datagrams(packets: &[RawPacket], mtu: usize) -> Vec<Vec<u8>> {
    let mut datagrams = Vec::new();
    let mut current = Vec::new();
    for pkt in packets {
        let pkt_len = pkt.encoded_len();
        if !current.is_empty() && current.len() + pkt_len > mtu {
            datagrams.push(std::mem::take(&mut current));
        }
        pkt.encode_into(&mut current);
        if current.len() > mtu {
            datagrams.push(std::mem::take(&mut current));
        }
    }
    if !current.is_empty() {
        datagrams.push(current);
    }
    datagrams
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn var_u32_roundtrip() {
        for v in [0u32, 1, 127, 128, 255, 16383, 16384, 65534, 1_000_000, u32::MAX] {
            let mut buf = Vec::new();
            write_var_u32(&mut buf, v);
            assert_eq!(buf.len(), var_u32_len(v));
            let mut pos = 0;
            assert_eq!(read_var_u32(&buf, &mut pos).unwrap(), v);
            assert_eq!(pos, buf.len());
        }
    }

    #[test]
    fn raw_packet_multi_pack_and_decode() {
        let p1 = RawPacket::unfragmented(NetMessageType::Ping as u8, 0, vec![7]);
        let p2 = RawPacket::unfragmented(
            NetMessageType::UserReliableOrdered1 as u8,
            1023,
            b"hello".to_vec(),
        );
        let p3 = RawPacket::fragmented(
            NetMessageType::UserReliableOrdered1 as u8,
            513,
            24,
            vec![1, 2, 3],
        );

        let dgrams = pack_datagrams(&[p1.clone(), p2.clone(), p3.clone()], 1200);
        assert_eq!(dgrams.len(), 1);
        let decoded = decode_datagram(&dgrams[0]).unwrap();
        assert_eq!(decoded, vec![p1, p2, p3]);
    }

    #[test]
    fn best_chunk_size_fits_mtu() {
        let total_bytes = 50_000;
        let mtu = 1200;
        let chunk = get_best_chunk_size(1, total_bytes, mtu).unwrap();
        let num_chunks = total_bytes.div_ceil(chunk);
        let hdr = fragmentation_header_size(1, total_bytes, chunk, num_chunks);
        assert!(chunk + hdr + HEADER_BYTE_SIZE < mtu);
        assert!(chunk > 1100);
    }

    #[test]
    fn net_string_roundtrip_utf8() {
        let mut buf = Vec::new();
        encode_net_string(&mut buf, "");
        encode_net_string(&mut buf, "StardewValley-星露谷");
        let mut pos = 0;
        assert_eq!(read_net_string(&buf, &mut pos).unwrap(), "");
        assert_eq!(read_net_string(&buf, &mut pos).unwrap(), "StardewValley-星露谷");
        assert_eq!(pos, buf.len());
    }
}
