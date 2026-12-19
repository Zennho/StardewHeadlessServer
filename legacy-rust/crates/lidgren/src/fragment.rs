//! Lidgren 大消息自动分片与接收端重组器。

use std::collections::HashMap;

use crate::error::{LidgrenError, Result};
use crate::packet::{
    bytes_to_hold_bits, get_best_chunk_size, FragmentHeader, RawPacket, HEADER_BYTE_SIZE,
    MAX_FRAGMENTATION_GROUPS, RELIABLE_ORDERED_CHANNEL_0,
};

/// 单个正在重组的分片组状态。
#[derive(Debug)]
struct FragmentGroupState {
    data: Vec<u8>,
    received_chunks: Vec<bool>,
    received_count: usize,
    total_chunks: usize,
    chunk_byte_size: usize,
    total_bits: u32,
}

/// 分片发送器：将超过 MTU 的消息拆分为多个 `RawPacket`。
#[derive(Debug)]
pub struct FragmentSender {
    next_group: u32,
}

impl Default for FragmentSender {
    fn default() -> Self {
        Self { next_group: 1 }
    }
}

impl FragmentSender {
    /// 按给定 MTU 将字节载荷封装为 1 个未分片包或若干个分片包。
    pub fn packetize(&mut self, msg_type: u8, payload: &[u8], mtu: usize) -> Result<Vec<RawPacket>> {
        if HEADER_BYTE_SIZE + payload.len() <= mtu {
            return Ok(vec![RawPacket::unfragmented(msg_type, 0, payload.to_vec())]);
        }

        let group = self.next_group;
        self.next_group += 1;
        if self.next_group >= MAX_FRAGMENTATION_GROUPS {
            self.next_group = 1;
        }

        let total_bytes = payload.len();
        let total_bits = (total_bytes * 8) as u32;
        let chunk_byte_size = get_best_chunk_size(group, total_bytes, mtu)?;
        let num_chunks = total_bytes.div_ceil(chunk_byte_size);

        let mut packets = Vec::with_capacity(num_chunks);
        for chunk_number in 0..num_chunks {
            let start = chunk_number * chunk_byte_size;
            let end = (start + chunk_byte_size).min(total_bytes);
            let chunk = &payload[start..end];

            let hdr = FragmentHeader {
                group,
                total_bits,
                chunk_byte_size: chunk_byte_size as u32,
                chunk_number: chunk_number as u32,
            };
            let mut body = Vec::with_capacity(chunk.len() + 16);
            hdr.encode_into(&mut body);
            body.extend_from_slice(chunk);

            let bit_len = (body.len() * 8) as u16;
            packets.push(RawPacket::fragmented(msg_type, 0, bit_len, body));
        }
        Ok(packets)
    }

    /// 便捷封装：针对《星露谷物语》默认可靠有序通道 0。
    pub fn packetize_reliable(&mut self, payload: &[u8], mtu: usize) -> Result<Vec<RawPacket>> {
        self.packetize(RELIABLE_ORDERED_CHANNEL_0, payload, mtu)
    }
}

/// 分片重组器：维护各并发分片组并在收齐后返回完整字节载荷。
#[derive(Debug, Default)]
pub struct FragmentAssembler {
    groups: HashMap<u32, FragmentGroupState>,
}

impl FragmentAssembler {
    /// 输入一条已按序到达的 `RawPacket`；若未分片则原样返回载荷，若分片未齐则返回 `Ok(None)`。
    pub fn feed(&mut self, pkt: RawPacket) -> Result<Option<Vec<u8>>> {
        if !pkt.is_fragmented {
            return Ok(Some(pkt.payload));
        }

        let (hdr, hdr_len) = FragmentHeader::decode(&pkt.payload)?;
        let chunk_data = &pkt.payload[hdr_len..];
        let total_bytes = bytes_to_hold_bits(hdr.total_bits as usize);
        let chunk_size = hdr.chunk_byte_size as usize;
        if chunk_size == 0 {
            return Err(LidgrenError::InvalidFragment("chunk_byte_size 为 0".into()));
        }
        let total_chunks = total_bytes.div_ceil(chunk_size);
        let chunk_idx = hdr.chunk_number as usize;
        if chunk_idx >= total_chunks {
            return Err(LidgrenError::InvalidFragment(format!(
                "分片序号越界: {chunk_idx} >= {total_chunks}"
            )));
        }

        let state = self.groups.entry(hdr.group).or_insert_with(|| FragmentGroupState {
            data: vec![0u8; total_bytes],
            received_chunks: vec![false; total_chunks],
            received_count: 0,
            total_chunks,
            chunk_byte_size: chunk_size,
            total_bits: hdr.total_bits,
        });

        let dst_offset = chunk_idx * state.chunk_byte_size;
        if dst_offset + chunk_data.len() > state.data.len() {
            return Err(LidgrenError::InvalidFragment(format!(
                "分片数据越界: offset={dst_offset}, len={}, total={}",
                chunk_data.len(),
                state.data.len()
            )));
        }
        state.data[dst_offset..dst_offset + chunk_data.len()].copy_from_slice(chunk_data);
        if !state.received_chunks[chunk_idx] {
            state.received_chunks[chunk_idx] = true;
            state.received_count += 1;
        }

        if state.received_count == state.total_chunks {
            let finished = self.groups.remove(&hdr.group).unwrap();
            let exact_bytes = bytes_to_hold_bits(finished.total_bits as usize);
            Ok(Some(finished.data[..exact_bytes].to_vec()))
        } else {
            Ok(None)
        }
    }

    /// 清空全部未完成的分片组缓存。
    pub fn clear(&mut self) {
        self.groups.clear();
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn fragment_and_reassemble_large_payload() {
        let mut sender = FragmentSender::default();
        let mut assembler = FragmentAssembler::default();

        let original: Vec<u8> = (0..10_000).map(|i| (i * 31 % 251) as u8).collect();
        let parts = sender.packetize_reliable(&original, 1200).unwrap();
        assert!(parts.len() > 8);

        for pkt in &parts {
            assert!(pkt.is_fragmented);
            assert!(pkt.encoded_len() <= 1200);
        }

        // 逆序喂入测试重组
        let mut result = None;
        for pkt in parts.into_iter().rev() {
            if let Some(full) = assembler.feed(pkt).unwrap() {
                result = Some(full);
            }
        }
        assert_eq!(result.unwrap(), original);
    }
}
