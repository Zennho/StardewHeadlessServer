//! `NetVersion` 向量时钟与 `NetClock` 逻辑时钟（严格对齐 1.6.15 冲突裁决规则）。

use crate::error::Result;
use crate::io::{NetReader, NetWriter};

/// 向量时钟（线缆格式：`1B length` + `length * u32 LE`）。
#[derive(Debug, Clone, Default, PartialEq, Eq)]
pub struct NetVersion {
    vector: Vec<u32>,
}

impl NetVersion {
    /// 创建空向量时钟。
    pub fn new() -> Self {
        Self { vector: Vec::new() }
    }

    /// 由初始切片构造向量时钟。
    pub fn from_vec(vector: Vec<u32>) -> Self {
        Self { vector }
    }

    /// 向量当前槽位数。
    #[inline]
    pub fn size(&self) -> usize {
        self.vector.len()
    }

    /// 读取指定 peer 槽位，越界视作 `0`。
    #[inline]
    pub fn get(&self, peer_id: usize) -> u32 {
        self.vector.get(peer_id).copied().unwrap_or(0)
    }

    /// 写入指定 peer 槽位，越界时自动补 `0`。
    pub fn set_slot(&mut self, peer_id: usize, tick: u32) {
        if peer_id >= self.vector.len() {
            self.vector.resize(peer_id + 1, 0);
        }
        self.vector[peer_id] = tick;
    }

    /// 清空全部槽位。
    pub fn clear(&mut self) {
        self.vector.clear();
    }

    /// 逐槽位拷贝覆盖。
    pub fn set_from(&mut self, other: &Self) {
        self.vector.clear();
        self.vector.extend_from_slice(&other.vector);
    }

    /// 逐槽位取最大值合并。
    pub fn merge(&mut self, other: &Self) {
        let len = self.vector.len().max(other.vector.len());
        self.vector.resize(len, 0);
        for (i, slot) in self.vector.iter_mut().enumerate() {
            let b = other.get(i);
            if b > *slot {
                *slot = b;
            }
        }
    }

    /// 字典序优先级判断（主机索引 `0` 优先，完全相等返回 `true`）。
    pub fn is_priority_over(&self, other: &Self) -> bool {
        let len = self.size().max(other.size());
        for i in 0..len {
            let a = self.get(i);
            let b = other.get(i);
            if a > b {
                return true;
            }
            if a < b {
                return false;
            }
        }
        true
    }

    /// 所有槽位是否完全相等。
    pub fn is_simultaneous_with(&self, other: &Self) -> bool {
        let len = self.size().max(other.size());
        (0..len).all(|i| self.get(i) == other.get(i))
    }

    /// 语义：`other` 先于或同时于 `self`（所有槽位 `self[i] >= other[i]`）。
    pub fn is_preceded_by(&self, other: &Self) -> bool {
        let len = self.size().max(other.size());
        (0..len).all(|i| self.get(i) >= other.get(i))
    }

    /// 语义：所有槽位严格 `self[i] < other[i]`（严格对齐原版 `IsFollowedBy` 实现）。
    pub fn is_followed_by(&self, other: &Self) -> bool {
        let len = self.size().max(other.size());
        (0..len).all(|i| self.get(i) < other.get(i))
    }

    /// 并发冲突判定（注意：因 `is_followed_by` 严格 `<`，部分相等且部分 `<` 也返回 `true`）。
    pub fn is_independent(&self, other: &Self) -> bool {
        !self.is_simultaneous_with(other)
            && !self.is_preceded_by(other)
            && !self.is_followed_by(other)
    }

    /// 按线缆格式写出：`u8 count` + `count * u32 LE`。
    pub fn write(&self, writer: &mut NetWriter) {
        writer.write_u8(self.vector.len() as u8);
        for &v in &self.vector {
            writer.write_u32(v);
        }
    }

    /// 从线缆格式读取：`u8 count` + `count * u32 LE`。
    pub fn read(reader: &mut NetReader<'_>) -> Result<Self> {
        let count = reader.read_u8()? as usize;
        let mut vector = Vec::with_capacity(count);
        for _ in 0..count {
            vector.push(reader.read_u32()?);
        }
        Ok(Self { vector })
    }
}

/// 逻辑时钟与 peer ID 分配表（对齐 `Netcode.NetClock`）。
#[derive(Debug, Clone)]
pub struct NetClock {
    /// 向量时钟状态。
    pub net_version: NetVersion,
    /// 本端 peer 下标（主机为 `0`）。
    pub local_id: usize,
    /// 接收端插值延迟 tick 数。
    pub interpolation_ticks: i32,
    /// 已断开槽位的复用标记表。
    pub blanks: Vec<bool>,
}

impl Default for NetClock {
    fn default() -> Self {
        Self::new()
    }
}

impl NetClock {
    /// 创建时钟并自动为本端分配首个 peer ID（`0`）。
    pub fn new() -> Self {
        let mut clock = Self {
            net_version: NetVersion::new(),
            local_id: 0,
            interpolation_ticks: 0,
            blanks: Vec::new(),
        };
        clock.local_id = clock.add_new_peer();
        clock
    }

    /// 分配新 peer ID（优先复用 `blanks` 中标记为 `true` 的槽位）。
    pub fn add_new_peer(&mut self) -> usize {
        if let Some(idx) = self.blanks.iter().position(|&b| b) {
            self.blanks[idx] = false;
            return idx;
        }
        let id = self.net_version.size();
        self.net_version.set_slot(id, 0);
        self.blanks.resize(self.net_version.size(), false);
        id
    }

    /// 标记指定 peer ID 可复用（不收缩向量也不清零计数）。
    pub fn remove_peer(&mut self, id: usize) {
        if self.blanks.len() <= id {
            self.blanks.resize(id + 1, false);
        }
        self.blanks[id] = true;
    }

    /// 获取本端当前 tick。
    #[inline]
    pub fn local_tick(&self) -> u32 {
        self.net_version.get(self.local_id)
    }

    /// 本端 tick 加 1。
    pub fn tick(&mut self) {
        let next = self.local_tick().wrapping_add(1);
        self.net_version.set_slot(self.local_id, next);
    }

    /// 清空向量时钟并重置 `local_id = 0`（保留 `blanks`，与原版一致）。
    pub fn clear(&mut self) {
        self.net_version.clear();
        self.local_id = 0;
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn net_version_roundtrip_and_comparison() {
        let v1 = NetVersion::from_vec(vec![1, 0]);
        let v2 = NetVersion::from_vec(vec![2, 0]);
        let mut w = NetWriter::new();
        v2.write(&mut w);
        assert_eq!(w.as_slice().len(), 9);
        let mut r = NetReader::new(w.as_slice());
        assert_eq!(NetVersion::read(&mut r).unwrap(), v2);

        // 原版严格 `<` 语义导致 (1,0) 与 (2,0) 判定为 IsIndependent
        assert!(!v1.is_followed_by(&v2));
        assert!(v1.is_independent(&v2));
        assert!(v2.is_priority_over(&v1));
        assert!(v1.is_priority_over(&v1));
        assert!(v2.is_preceded_by(&v1));
        assert!(NetVersion::from_vec(vec![1, 1]).is_followed_by(&NetVersion::from_vec(vec![2, 2])));
    }

    #[test]
    fn net_clock_reuses_removed_peer_ids() {
        let mut clock = NetClock::new();
        assert_eq!(clock.local_id, 0);
        let p1 = clock.add_new_peer();
        let p2 = clock.add_new_peer();
        assert_eq!((p1, p2), (1, 2));
        clock.remove_peer(1);
        assert_eq!(clock.add_new_peer(), 1);
    }
}
