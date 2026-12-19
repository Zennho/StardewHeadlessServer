//! `Netcode` 事件类型编解码（`NetEvent0`, `NetEvent1`, `NetEventBinary`）。

use crate::error::Result;
use crate::io::{NetReader, NetWriter};
use crate::primitives::{NetInt, NetSerializable};
use crate::version::NetVersion;

/// `NetEvent0`：不是队列，仅封装单个 `NetInt` 计数器（4 B `i32`）。
#[derive(Debug, Clone, Default)]
pub struct NetEvent0 {
    counter: NetInt,
    last_seen: i32,
}

impl NetEvent0 {
    /// 触发一次事件（同 tick 多次触发会合并）。
    pub fn fire(&mut self) {
        self.counter.set(self.counter.get().wrapping_add(1));
    }

    /// 检查是否发生过新事件。
    pub fn poll(&mut self) -> bool {
        if self.counter.get() != self.last_seen {
            self.last_seen = self.counter.get();
            true
        } else {
            false
        }
    }
}

impl NetSerializable for NetEvent0 {
    fn is_dirty(&self) -> bool {
        self.counter.is_dirty()
    }
    fn mark_clean(&mut self) {
        self.counter.mark_clean();
    }
    fn write_delta(&mut self, writer: &mut NetWriter) {
        self.counter.write_delta(writer);
    }
    fn read_delta(&mut self, reader: &mut NetReader<'_>, version: &NetVersion) -> Result<()> {
        self.counter.read_delta(reader, version)
    }
    fn write_full(&self, writer: &mut NetWriter) {
        self.counter.write_full(writer);
    }
    fn read_full(&mut self, reader: &mut NetReader<'_>, version: &NetVersion) -> Result<()> {
        self.counter.read_full(reader, version)?;
        self.last_seen = self.counter.get();
        Ok(())
    }
}

/// 泛型事件队列（对应 `AbstractNetEvent1<T>` / `NetEvent1<T>` / `NetEvent1Field`）。
///
/// - **Delta**：`[7-bit count]` × `[u32 相对首事件 tick 差值][arg]`；写出后立即清空。
/// - **Full**：**0 字节空载荷**。
#[derive(Debug, Clone)]
pub struct NetEvent1<T> {
    outgoing: Vec<(u32, T)>,
    incoming: Vec<(u32, T)>,
}

impl<T> Default for NetEvent1<T> {
    fn default() -> Self {
        Self {
            outgoing: Vec::new(),
            incoming: Vec::new(),
        }
    }
}

impl<T> NetEvent1<T> {
    /// 入队一个待发送事件。
    pub fn fire(&mut self, timestamp: u32, arg: T) {
        self.outgoing.push((timestamp, arg));
    }

    /// 取出全部待消费的远端事件。
    pub fn drain_incoming(&mut self) -> Vec<(u32, T)> {
        std::mem::take(&mut self.incoming)
    }

    /// 是否有待发事件。
    pub fn is_dirty(&self) -> bool {
        !self.outgoing.is_empty()
    }

    /// 写出 Delta 并立即清空待发队列。
    pub fn write_delta(&mut self, writer: &mut NetWriter, write_arg: impl Fn(&T, &mut NetWriter)) {
        writer.write_7bit_u32(self.outgoing.len() as u32);
        if let Some((base_ts, _)) = self.outgoing.first() {
            let base = *base_ts;
            for (ts, arg) in &self.outgoing {
                writer.write_u32(ts.wrapping_sub(base));
                write_arg(arg, writer);
            }
        }
        self.outgoing.clear();
    }

    /// 读取 Delta。
    pub fn read_delta(
        &mut self,
        reader: &mut NetReader<'_>,
        base_local_tick: u32,
        read_arg: impl Fn(&mut NetReader<'_>) -> Result<T>,
    ) -> Result<()> {
        let count = reader.read_7bit_u32()? as usize;
        for _ in 0..count {
            let delta_ts = reader.read_u32()?;
            let arg = read_arg(reader)?;
            self.incoming
                .push((base_local_tick.wrapping_add(delta_ts), arg));
        }
        Ok(())
    }

    /// Full 编码固定为 0 字节。
    #[inline]
    pub fn write_full(&self, _writer: &mut NetWriter) {}

    /// Full 解码固定消费 0 字节。
    #[inline]
    pub fn read_full(&mut self, _reader: &mut NetReader<'_>) -> Result<()> {
        Ok(())
    }
}

/// `NetEventBinary`：载荷格式为 `[i32 len][byte[len]]`，Full 固定为 0 字节。
#[derive(Debug, Clone, Default)]
pub struct NetEventBinary {
    inner: NetEvent1<Vec<u8>>,
}

impl NetEventBinary {
    /// 入队二进制事件。
    pub fn fire(&mut self, timestamp: u32, data: Vec<u8>) {
        self.inner.fire(timestamp, data);
    }

    /// 取出远端二进制事件。
    pub fn drain_incoming(&mut self) -> Vec<(u32, Vec<u8>)> {
        self.inner.drain_incoming()
    }
}

impl NetSerializable for NetEventBinary {
    fn is_dirty(&self) -> bool {
        self.inner.is_dirty()
    }
    fn mark_clean(&mut self) {
        self.inner.outgoing.clear();
    }
    fn write_delta(&mut self, writer: &mut NetWriter) {
        self.inner.write_delta(writer, |data, w| {
            w.write_i32(data.len() as i32);
            w.write_bytes(data);
        });
    }
    fn read_delta(&mut self, reader: &mut NetReader<'_>, _version: &NetVersion) -> Result<()> {
        self.inner.read_delta(reader, 0, |r| {
            let len = r.read_i32()? as usize;
            Ok(r.read_bytes(len)?.to_vec())
        })
    }
    fn write_full(&self, writer: &mut NetWriter) {
        self.inner.write_full(writer);
    }
    fn read_full(&mut self, reader: &mut NetReader<'_>, _version: &NetVersion) -> Result<()> {
        self.inner.read_full(reader)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn net_event1_delta_and_empty_full() {
        let mut ev = NetEvent1::<i32>::default();
        ev.fire(100, 1);
        ev.fire(105, 2);

        let mut full_w = NetWriter::new();
        ev.write_full(&mut full_w);
        assert!(full_w.as_slice().is_empty());

        let mut delta_w = NetWriter::new();
        ev.write_delta(&mut delta_w, |v, w| w.write_i32(*v));
        assert!(!ev.is_dirty());

        let mut rx = NetEvent1::<i32>::default();
        let mut r = NetReader::new(delta_w.as_slice());
        rx.read_delta(&mut r, 200, |rd| rd.read_i32()).unwrap();
        assert_eq!(rx.drain_incoming(), vec![(200, 1), (205, 2)]);
    }
}
