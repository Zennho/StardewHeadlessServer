//! `Netcode` 二进制读写器（对齐 .NET `BinaryReader`/`BinaryWriter` 与 `BinaryReaderWriterExtensions`）。

use crate::error::{NetcodeError, Result};

/// 二维浮点向量（`8 B`：`float X, float Y` LE）。
#[derive(Debug, Clone, Copy, Default, PartialEq)]
pub struct Vector2 {
    pub x: f32,
    pub y: f32,
}

/// 二维整型点（`8 B`：`int32 X, int32 Y` LE）。
#[derive(Debug, Clone, Copy, Default, PartialEq, Eq, Hash)]
pub struct Point {
    pub x: i32,
    pub y: i32,
}

/// 矩形（`16 B`：`int32 X, Y, Width, Height` LE）。
#[derive(Debug, Clone, Copy, Default, PartialEq, Eq)]
pub struct Rectangle {
    pub x: i32,
    pub y: i32,
    pub width: i32,
    pub height: i32,
}

/// XNA/MonoGame 打包颜色（`4 B`：`uint32 PackedValue` LE，内存序 RGBA）。
#[derive(Debug, Clone, Copy, Default, PartialEq, Eq)]
pub struct Color {
    pub packed_value: u32,
}

impl Color {
    /// 由 R/G/B/A 分量构造打包颜色。
    pub const fn from_rgba(r: u8, g: u8, b: u8, a: u8) -> Self {
        Self {
            packed_value: u32::from_le_bytes([r, g, b, a]),
        }
    }

    /// 拆解为 `(r, g, b, a)`。
    pub const fn to_rgba(self) -> (u8, u8, u8, u8) {
        let [r, g, b, a] = self.packed_value.to_le_bytes();
        (r, g, b, a)
    }
}

/// .NET `Guid` 原始 16 字节（保留混合端序原样存取）。
#[derive(Debug, Clone, Copy, Default, PartialEq, Eq, Hash)]
pub struct Guid(pub [u8; 16]);

impl Guid {
    /// 空 GUID（全 0）。
    pub const EMPTY: Self = Self([0u8; 16]);

    /// 格式化为标准连字符 GUID 字符串（按 .NET 混合端序解码）。
    pub fn to_hyphenated_string(&self) -> String {
        let b = &self.0;
        let d1 = u32::from_le_bytes([b[0], b[1], b[2], b[3]]);
        let d2 = u16::from_le_bytes([b[4], b[5]]);
        let d3 = u16::from_le_bytes([b[6], b[7]]);
        format!(
            "{d1:08x}-{d2:04x}-{d3:04x}-{:02x}{:02x}-{:02x}{:02x}{:02x}{:02x}{:02x}{:02x}",
            b[8], b[9], b[10], b[11], b[12], b[13], b[14], b[15]
        )
    }
}

/// 零拷贝切片二进制读取器。
#[derive(Debug, Clone)]
pub struct NetReader<'a> {
    data: &'a [u8],
    pos: usize,
}

impl<'a> NetReader<'a> {
    /// 从字节切片构造读取器。
    pub fn new(data: &'a [u8]) -> Self {
        Self { data, pos: 0 }
    }

    /// 当前读取游标偏移。
    #[inline]
    pub fn position(&self) -> usize {
        self.pos
    }

    /// 设置读取游标偏移（越界时钳制到切片末尾）。
    #[inline]
    pub fn set_position(&mut self, pos: usize) {
        self.pos = pos.min(self.data.len());
    }

    /// 剩余未读字节数。
    #[inline]
    pub fn remaining(&self) -> usize {
        self.data.len().saturating_sub(self.pos)
    }

    /// 返回剩余未读切片。
    #[inline]
    pub fn remaining_slice(&self) -> &'a [u8] {
        &self.data[self.pos..]
    }

    /// 读取固定长度字节切片。
    pub fn read_bytes(&mut self, len: usize) -> Result<&'a [u8]> {
        let remaining = self.remaining();
        if remaining < len {
            return Err(NetcodeError::Truncated {
                needed: len,
                remaining,
            });
        }
        let slice = &self.data[self.pos..self.pos + len];
        self.pos += len;
        Ok(slice)
    }

    /// 读取 `u8`。
    pub fn read_u8(&mut self) -> Result<u8> {
        Ok(self.read_bytes(1)?[0])
    }

    /// 读取 `bool`（1 字节）。
    pub fn read_bool(&mut self) -> Result<bool> {
        Ok(self.read_u8()? != 0)
    }

    /// 读取小端 `i16`。
    pub fn read_i16(&mut self) -> Result<i16> {
        Ok(i16::from_le_bytes(self.read_bytes(2)?.try_into().unwrap()))
    }

    /// 读取小端 `u16`。
    pub fn read_u16(&mut self) -> Result<u16> {
        Ok(u16::from_le_bytes(self.read_bytes(2)?.try_into().unwrap()))
    }

    /// 读取小端 `i32`。
    pub fn read_i32(&mut self) -> Result<i32> {
        Ok(i32::from_le_bytes(self.read_bytes(4)?.try_into().unwrap()))
    }

    /// 读取小端 `u32`。
    pub fn read_u32(&mut self) -> Result<u32> {
        Ok(u32::from_le_bytes(self.read_bytes(4)?.try_into().unwrap()))
    }

    /// 读取小端 `i64`。
    pub fn read_i64(&mut self) -> Result<i64> {
        Ok(i64::from_le_bytes(self.read_bytes(8)?.try_into().unwrap()))
    }

    /// 读取小端 `u64`。
    pub fn read_u64(&mut self) -> Result<u64> {
        Ok(u64::from_le_bytes(self.read_bytes(8)?.try_into().unwrap()))
    }

    /// 读取小端 `f32`。
    pub fn read_f32(&mut self) -> Result<f32> {
        Ok(f32::from_le_bytes(self.read_bytes(4)?.try_into().unwrap()))
    }

    /// 读取小端 `f64`。
    pub fn read_f64(&mut self) -> Result<f64> {
        Ok(f64::from_le_bytes(self.read_bytes(8)?.try_into().unwrap()))
    }

    /// 读取无符号 LEB128 变长 `u32`。
    pub fn read_7bit_u32(&mut self) -> Result<u32> {
        let mut result = 0u32;
        let mut shift = 0u32;
        loop {
            if shift >= 35 {
                return Err(NetcodeError::VarIntOverflow);
            }
            let b = self.read_u8()?;
            result |= ((b & 0x7F) as u32) << (shift & 0x1F);
            if (b & 0x80) == 0 {
                return Ok(result);
            }
            shift += 7;
        }
    }

    /// 读取 .NET `BinaryReader.ReadString()`（7-bit 字节长 + UTF-8）。
    pub fn read_string(&mut self) -> Result<String> {
        let len = self.read_7bit_u32()? as usize;
        let bytes = self.read_bytes(len)?;
        Ok(String::from_utf8(bytes.to_vec())?)
    }

    /// 读取可跳过字节块（`u32 LE` 长度 + 载荷）。
    pub fn read_skippable_bytes(&mut self) -> Result<Vec<u8>> {
        let len = self.read_u32()? as usize;
        Ok(self.read_bytes(len)?.to_vec())
    }

    /// 在 `ReadSkippable` 边界内执行读取回调，并强制对齐至块尾；若越界则报错。
    pub fn read_skippable<T, F>(&mut self, f: F) -> Result<T>
    where
        F: FnOnce(&mut Self) -> Result<T>,
    {
        let block_len = self.read_u32()? as usize;
        let start = self.pos;
        if self.remaining() < block_len {
            return Err(NetcodeError::Truncated {
                needed: block_len,
                remaining: self.remaining(),
            });
        }
        let val = f(self)?;
        let read_len = self.pos.saturating_sub(start);
        if read_len > block_len {
            return Err(NetcodeError::SkippableOverflow {
                block_len,
                read_len,
            });
        }
        self.pos = start + block_len;
        Ok(val)
    }

    /// 读取位图（`7-bit len` + `ceil(len/8)` 字节，LSB-first）。
    pub fn read_bit_array(&mut self) -> Result<Vec<bool>> {
        let bit_len = self.read_7bit_u32()? as usize;
        let byte_len = bit_len.div_ceil(8);
        let bytes = self.read_bytes(byte_len)?;
        let mut bits = Vec::with_capacity(bit_len);
        for i in 0..bit_len {
            bits.push((bytes[i / 8] & (1 << (i % 8))) != 0);
        }
        Ok(bits)
    }

    /// 读取 16 字节 `Guid`。
    pub fn read_guid(&mut self) -> Result<Guid> {
        let mut buf = [0u8; 16];
        buf.copy_from_slice(self.read_bytes(16)?);
        Ok(Guid(buf))
    }

    /// 读取 `Vector2`。
    pub fn read_vector2(&mut self) -> Result<Vector2> {
        Ok(Vector2 {
            x: self.read_f32()?,
            y: self.read_f32()?,
        })
    }

    /// 读取 `Point`。
    pub fn read_point(&mut self) -> Result<Point> {
        Ok(Point {
            x: self.read_i32()?,
            y: self.read_i32()?,
        })
    }

    /// 读取 `Rectangle`。
    pub fn read_rectangle(&mut self) -> Result<Rectangle> {
        let pos = self.read_point()?;
        let size = self.read_point()?;
        Ok(Rectangle {
            x: pos.x,
            y: pos.y,
            width: size.x,
            height: size.y,
        })
    }

    /// 读取 `Color`（`uint32 PackedValue` LE）。
    pub fn read_color(&mut self) -> Result<Color> {
        Ok(Color {
            packed_value: self.read_u32()?,
        })
    }

    /// 读取枚举（固定 `int16` LE）。
    pub fn read_enum_i16(&mut self) -> Result<i16> {
        self.read_i16()
    }
}

/// 二进制写入器。
#[derive(Debug, Default, Clone)]
pub struct NetWriter {
    buf: Vec<u8>,
}

impl NetWriter {
    /// 创建空写入器。
    pub fn new() -> Self {
        Self { buf: Vec::new() }
    }

    /// 创建预分配容量的写入器。
    pub fn with_capacity(cap: usize) -> Self {
        Self {
            buf: Vec::with_capacity(cap),
        }
    }

    /// 获取已写入字节切片。
    #[inline]
    pub fn as_slice(&self) -> &[u8] {
        &self.buf
    }

    /// 消费写入器并返回底层字节数组。
    #[inline]
    pub fn into_bytes(self) -> Vec<u8> {
        self.buf
    }

    /// 写入原始字节切片。
    pub fn write_bytes(&mut self, bytes: &[u8]) {
        self.buf.extend_from_slice(bytes);
    }

    /// 写入 `u8`。
    pub fn write_u8(&mut self, v: u8) {
        self.buf.push(v);
    }

    /// 写入 `bool`（`0` 或 `1`）。
    pub fn write_bool(&mut self, v: bool) {
        self.buf.push(u8::from(v));
    }

    /// 写入小端 `i16`。
    pub fn write_i16(&mut self, v: i16) {
        self.buf.extend_from_slice(&v.to_le_bytes());
    }

    /// 写入小端 `u16`。
    pub fn write_u16(&mut self, v: u16) {
        self.buf.extend_from_slice(&v.to_le_bytes());
    }

    /// 写入小端 `i32`。
    pub fn write_i32(&mut self, v: i32) {
        self.buf.extend_from_slice(&v.to_le_bytes());
    }

    /// 写入小端 `u32`。
    pub fn write_u32(&mut self, v: u32) {
        self.buf.extend_from_slice(&v.to_le_bytes());
    }

    /// 写入小端 `i64`。
    pub fn write_i64(&mut self, v: i64) {
        self.buf.extend_from_slice(&v.to_le_bytes());
    }

    /// 写入小端 `u64`。
    pub fn write_u64(&mut self, v: u64) {
        self.buf.extend_from_slice(&v.to_le_bytes());
    }

    /// 写入小端 `f32`。
    pub fn write_f32(&mut self, v: f32) {
        self.buf.extend_from_slice(&v.to_le_bytes());
    }

    /// 写入小端 `f64`。
    pub fn write_f64(&mut self, v: f64) {
        self.buf.extend_from_slice(&v.to_le_bytes());
    }

    /// 写入无符号 LEB128 变长 `u32`。
    pub fn write_7bit_u32(&mut self, mut value: u32) {
        while value >= 128 {
            self.buf.push(((value & 0x7F) as u8) | 0x80);
            value >>= 7;
        }
        self.buf.push(value as u8);
    }

    /// 写入 .NET `BinaryWriter.Write(string)`。
    pub fn write_string(&mut self, s: &str) {
        let bytes = s.as_bytes();
        self.write_7bit_u32(bytes.len() as u32);
        self.buf.extend_from_slice(bytes);
    }

    /// 写入已序列化的可跳过字节块（`u32 LE` 长度 + 载荷）。
    pub fn write_skippable_bytes(&mut self, payload: &[u8]) {
        self.write_u32(payload.len() as u32);
        self.buf.extend_from_slice(payload);
    }

    /// 在 `WriteSkippable` 边界内执行写入回调并回填 4 字节长度。
    pub fn write_skippable<F>(&mut self, f: F)
    where
        F: FnOnce(&mut Self),
    {
        let len_pos = self.buf.len();
        self.write_u32(0);
        let start = self.buf.len();
        f(self);
        let written = (self.buf.len() - start) as u32;
        self.buf[len_pos..len_pos + 4].copy_from_slice(&written.to_le_bytes());
    }

    /// 写入位图（`7-bit len` + `ceil(len/8)` 字节，LSB-first）。
    pub fn write_bit_array(&mut self, bits: &[bool]) {
        self.write_7bit_u32(bits.len() as u32);
        let byte_len = bits.len().div_ceil(8);
        let start = self.buf.len();
        self.buf.resize(start + byte_len, 0);
        for (i, &bit) in bits.iter().enumerate() {
            if bit {
                self.buf[start + i / 8] |= 1 << (i % 8);
            }
        }
    }

    /// 写入 16 字节 `Guid`。
    pub fn write_guid(&mut self, guid: Guid) {
        self.buf.extend_from_slice(&guid.0);
    }

    /// 写入 `Vector2`。
    pub fn write_vector2(&mut self, v: Vector2) {
        self.write_f32(v.x);
        self.write_f32(v.y);
    }

    /// 写入 `Point`。
    pub fn write_point(&mut self, p: Point) {
        self.write_i32(p.x);
        self.write_i32(p.y);
    }

    /// 写入 `Rectangle`。
    pub fn write_rectangle(&mut self, r: Rectangle) {
        self.write_i32(r.x);
        self.write_i32(r.y);
        self.write_i32(r.width);
        self.write_i32(r.height);
    }

    /// 写入 `Color`。
    pub fn write_color(&mut self, c: Color) {
        self.write_u32(c.packed_value);
    }

    /// 写入枚举（固定 `int16` LE）。
    pub fn write_enum_i16(&mut self, v: i16) {
        self.write_i16(v);
    }
}
