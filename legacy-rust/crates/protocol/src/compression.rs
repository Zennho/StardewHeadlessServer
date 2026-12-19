//! `LZ4NetCompression` 压缩层实现（raw LZ4 block + 9 字节小端头）。

use netcode::NetReader;

use crate::constants::{LZ4_HEADER_SIZE, LZ4_MAGIC, MAX_DECOMPRESSED_BYTES};
use crate::error::{ProtocolError, Result};

/// 当输入字节数 `>= min_size` 时执行 raw LZ4 block 压缩并前置 9 字节头（无负收益回退）。
pub fn compress_above(data: &[u8], min_size: usize) -> Vec<u8> {
    if data.len() < min_size {
        return data.to_vec();
    }
    let compressed = lz4_flex::block::compress(data);
    let mut out = Vec::with_capacity(LZ4_HEADER_SIZE + compressed.len());
    out.push(LZ4_MAGIC);
    out.extend_from_slice(&(compressed.len() as i32).to_le_bytes());
    out.extend_from_slice(&(data.len() as i32).to_le_bytes());
    out.extend_from_slice(&compressed);
    out
}

/// 若首字节为 `0x7F` 则按 `LZ4NetCompression` 格式解压，否则原样返回。
pub fn decompress_bytes(data: &[u8]) -> Result<Vec<u8>> {
    if data.first().copied() != Some(LZ4_MAGIC) {
        return Ok(data.to_vec());
    }
    if data.len() < LZ4_HEADER_SIZE {
        return Err(ProtocolError::Lz4Decompress("压缩头长度不足 9 字节".into()));
    }
    let compressed_len = i32::from_le_bytes(data[1..5].try_into().unwrap());
    let uncompressed_len = i32::from_le_bytes(data[5..9].try_into().unwrap());
    if compressed_len < 0
        || uncompressed_len < 0
        || uncompressed_len as usize > MAX_DECOMPRESSED_BYTES
    {
        return Err(ProtocolError::InvalidDecompressedSize(uncompressed_len));
    }
    let end = LZ4_HEADER_SIZE + compressed_len as usize;
    if data.len() < end {
        return Err(ProtocolError::Lz4Decompress(format!(
            "压缩载荷截断: 需要 {end} 字节，实际 {} 字节",
            data.len()
        )));
    }
    lz4_flex::block::decompress(&data[LZ4_HEADER_SIZE..end], uncompressed_len as usize)
        .map_err(|e| ProtocolError::Lz4Decompress(e.to_string()))
}

/// 尝试从流当前位置读取并解压一条 LZ4 压缩帧；若首字节不是 `0x7F` 则回退位置返回 `Ok(None)`。
pub fn try_decompress_stream(reader: &mut NetReader<'_>) -> Result<Option<Vec<u8>>> {
    let start = reader.position();
    if reader.remaining() == 0 {
        return Ok(None);
    }
    let first = reader.read_u8()?;
    if first != LZ4_MAGIC {
        reader.set_position(start);
        return Ok(None);
    }
    let compressed_len = reader.read_i32()?;
    let uncompressed_len = reader.read_i32()?;
    if compressed_len < 0
        || uncompressed_len < 0
        || uncompressed_len as usize > MAX_DECOMPRESSED_BYTES
    {
        return Err(ProtocolError::InvalidDecompressedSize(uncompressed_len));
    }
    let compressed = reader.read_bytes(compressed_len as usize)?;
    let decompressed = lz4_flex::block::decompress(compressed, uncompressed_len as usize)
        .map_err(|e| ProtocolError::Lz4Decompress(e.to_string()))?;
    Ok(Some(decompressed))
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::constants::LIDGREN_COMPRESS_THRESHOLD;

    #[test]
    fn compress_threshold_boundary() {
        let below = vec![0x11u8; LIDGREN_COMPRESS_THRESHOLD - 1];
        let out_below = compress_above(&below, LIDGREN_COMPRESS_THRESHOLD);
        assert_eq!(out_below, below);

        let at = vec![0x22u8; LIDGREN_COMPRESS_THRESHOLD];
        let out_at = compress_above(&at, LIDGREN_COMPRESS_THRESHOLD);
        assert_eq!(out_at[0], LZ4_MAGIC);
        assert!(out_at.len() < at.len());
        assert_eq!(decompress_bytes(&out_at).unwrap(), at);
    }

    #[test]
    fn high_entropy_roundtrip_no_fallback() {
        // 不可压缩数据达到阈值时依然加 9B 头输出，且解压后必须完全一致
        let mut x = 0x1234_5678u32;
        let data: Vec<u8> = (0..1200)
            .map(|_| {
                x ^= x << 13;
                x ^= x >> 17;
                x ^= x << 5;
                (x & 0xFF) as u8
            })
            .collect();
        let compressed = compress_above(&data, LIDGREN_COMPRESS_THRESHOLD);
        assert_eq!(compressed[0], LZ4_MAGIC);
        let mut r = NetReader::new(&compressed);
        assert_eq!(try_decompress_stream(&mut r).unwrap().unwrap(), data);
        assert_eq!(r.remaining(), 0);
    }
}
