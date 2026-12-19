//! `Netcode` 容器类型编解码（`NetArray`, `NetList`, `NetDictionary`, `NetHashSet`）。

use std::collections::{HashMap, HashSet};
use std::hash::Hash;

use crate::error::{NetcodeError, Result};
use crate::io::{NetReader, NetWriter};
use crate::primitives::NetSerializable;
use crate::version::NetVersion;

/// `NetArray<TField>`：Delta 使用 `BitArray`，Full 为 `i32 count` + 逐项 Full。
#[derive(Debug, Clone)]
pub struct NetArray<F> {
    pub elements: Vec<F>,
}

impl<F: NetSerializable + Default> NetArray<F> {
    /// 创建指定长度数组。
    pub fn new(len: usize) -> Self {
        Self {
            elements: (0..len).map(|_| F::default()).collect(),
        }
    }
}

impl<F: NetSerializable + Default> NetSerializable for NetArray<F> {
    fn is_dirty(&self) -> bool {
        self.elements.iter().any(|e| e.is_dirty())
    }

    fn mark_clean(&mut self) {
        for e in &mut self.elements {
            e.mark_clean();
        }
    }

    fn write_delta(&mut self, writer: &mut NetWriter) {
        let bits: Vec<bool> = self.elements.iter().map(|e| e.is_dirty()).collect();
        writer.write_bit_array(&bits);
        for (i, e) in self.elements.iter_mut().enumerate() {
            if bits[i] {
                e.write_delta(writer);
            }
        }
    }

    fn read_delta(&mut self, reader: &mut NetReader<'_>, version: &NetVersion) -> Result<()> {
        let bits = reader.read_bit_array()?;
        for (i, &dirty) in bits.iter().enumerate() {
            if dirty {
                if let Some(elem) = self.elements.get_mut(i) {
                    elem.read_delta(reader, version)?;
                } else {
                    return Err(NetcodeError::FieldCountMismatch {
                        expected: self.elements.len(),
                        actual: bits.len(),
                    });
                }
            }
        }
        Ok(())
    }

    fn write_full(&self, writer: &mut NetWriter) {
        writer.write_i32(self.elements.len() as i32);
        for e in &self.elements {
            e.write_full(writer);
        }
    }

    fn read_full(&mut self, reader: &mut NetReader<'_>, version: &NetVersion) -> Result<()> {
        let count = reader.read_i32()? as usize;
        self.elements = Vec::with_capacity(count);
        for _ in 0..count {
            let mut elem = F::default();
            elem.read_full(reader, version)?;
            self.elements.push(elem);
        }
        Ok(())
    }
}

/// `NetList<F>`（含 `NetObjectList`）线缆格式：`[i32 count][NetRef<NetArray> Delta/Full]`。
#[derive(Debug, Clone)]
pub struct NetList<F> {
    pub count: i32,
    pub array: NetArray<F>,
    pub reassigned: NetVersion,
}

impl<F: NetSerializable + Default> NetList<F> {
    /// 读取 `NetList` Delta 帧。
    pub fn read_delta(
        &mut self,
        reader: &mut NetReader<'_>,
        version: &NetVersion,
        type_name_reader: impl FnOnce(&mut NetReader<'_>) -> Result<String>,
    ) -> Result<()> {
        self.count = reader.read_i32()?;
        let delta_type = reader.read_u8()?;
        if delta_type == 1 {
            reader.read_skippable(|r| {
                let other = NetVersion::read(r)?;
                let _type_name = type_name_reader(r)?;
                if !_type_name.is_empty() {
                    self.array.read_full(r, version)?;
                }
                self.reassigned = other;
                Ok(())
            })
        } else {
            reader.read_skippable(|r| {
                if version.is_preceded_by(&self.reassigned) {
                    self.array.read_delta(r, version)?;
                }
                Ok(())
            })
        }
    }

    /// 写出 `NetList` Full 帧（使用指定 `NetArray` 类型名）。
    pub fn write_full(&self, writer: &mut NetWriter, array_type_name: &str) {
        writer.write_i32(self.count);
        self.reassigned.write(writer);
        writer.write_string(array_type_name);
        if !array_type_name.is_empty() {
            self.array.write_full(writer);
        }
    }
}

/// `NetDictionary` 变更操作码（严格对齐原版：`0=Add`, `1=Remove`）。
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
#[repr(u8)]
pub enum DictChangeOp {
    Add = 0,
    Remove = 1,
}

/// `NetDictionary` 通用两段式 Delta / Full 编解码器。
#[derive(Debug, Clone)]
pub struct NetDictionary<K, F> {
    pub entries: HashMap<K, (NetVersion, F)>,
    outgoing_changes: Vec<(DictChangeOp, K, NetVersion, Option<F>)>,
}

impl<K: Eq + Hash + Clone, F: NetSerializable + Default + Clone> Default for NetDictionary<K, F> {
    fn default() -> Self {
        Self::new()
    }
}

impl<K: Eq + Hash + Clone, F: NetSerializable + Default + Clone> NetDictionary<K, F> {
    /// 创建空字典。
    pub fn new() -> Self {
        Self {
            entries: HashMap::new(),
            outgoing_changes: Vec::new(),
        }
    }

    /// 插入或覆盖元素并记录 Add 变更。
    pub fn insert(&mut self, key: K, version: NetVersion, value: F) {
        self.entries.insert(key.clone(), (version.clone(), value.clone()));
        self.outgoing_changes
            .push((DictChangeOp::Add, key, version, Some(value)));
    }

    /// 删除元素并记录 Remove 变更。
    pub fn remove(&mut self, key: &K, version: NetVersion) {
        self.entries.remove(key);
        self.outgoing_changes
            .push((DictChangeOp::Remove, key.clone(), version, None));
    }

    /// 在 `CleanImpl` 时清空待发变更队列。
    pub fn mark_clean(&mut self) {
        self.outgoing_changes.clear();
        for (_, field) in self.entries.values_mut() {
            field.mark_clean();
        }
    }

    /// 写出两段 Delta：`[dictChanges]` + `[updates]`。
    pub fn write_delta(
        &mut self,
        writer: &mut NetWriter,
        write_key: impl Fn(&K, &mut NetWriter),
    ) {
        // 第一段：增删变更列表
        writer.write_7bit_u32(self.outgoing_changes.len() as u32);
        for (op, key, ver, val_opt) in &self.outgoing_changes {
            writer.write_u8(*op as u8);
            write_key(key, writer);
            ver.write(writer);
            if *op == DictChangeOp::Add {
                if let Some(val) = val_opt {
                    val.write_full(writer);
                }
            }
        }
        // 第二段：现有脏元素更新列表
        let dirty_keys: Vec<K> = self
            .entries
            .iter()
            .filter(|(_, (_, f))| f.is_dirty())
            .map(|(k, _)| k.clone())
            .collect();
        writer.write_7bit_u32(dirty_keys.len() as u32);
        for key in dirty_keys {
            if let Some((ver, field)) = self.entries.get_mut(&key) {
                write_key(&key, writer);
                ver.write(writer);
                writer.write_skippable(|w| {
                    field.write_delta(w);
                });
            }
        }
    }

    /// 读取两段 Delta。
    pub fn read_delta(
        &mut self,
        reader: &mut NetReader<'_>,
        version: &NetVersion,
        read_key: impl Fn(&mut NetReader<'_>) -> Result<K>,
    ) -> Result<()> {
        let change_count = reader.read_7bit_u32()? as usize;
        for _ in 0..change_count {
            let op = reader.read_u8()?;
            let key = read_key(reader)?;
            let reassigned = NetVersion::read(reader)?;
            match op {
                0 => {
                    let mut field = F::default();
                    field.read_full(reader, version)?;
                    let apply = match self.entries.get(&key) {
                        Some((cur_ver, _)) => reassigned.is_priority_over(cur_ver),
                        None => true,
                    };
                    if apply {
                        self.entries.insert(key, (reassigned, field));
                    }
                }
                1 => {
                    let apply = match self.entries.get(&key) {
                        Some((cur_ver, _)) => reassigned.is_priority_over(cur_ver),
                        None => false,
                    };
                    if apply {
                        self.entries.remove(&key);
                    }
                }
                other => {
                    return Err(NetcodeError::InvalidValue(format!(
                        "NetDictionary 非法操作码: {other}"
                    )));
                }
            }
        }

        let update_count = reader.read_7bit_u32()? as usize;
        for _ in 0..update_count {
            let key = read_key(reader)?;
            let reassigned = NetVersion::read(reader)?;
            reader.read_skippable(|r| {
                if let Some((cur_ver, field)) = self.entries.get_mut(&key) {
                    if *cur_ver == reassigned {
                        field.read_delta(r, version)?;
                    }
                }
                Ok(())
            })?;
        }
        Ok(())
    }

    /// 写出 Full：`[i32 count]` × `[Key][NetVersion][Field.WriteFull]`。
    pub fn write_full(&self, writer: &mut NetWriter, write_key: impl Fn(&K, &mut NetWriter)) {
        writer.write_i32(self.entries.len() as i32);
        for (key, (ver, field)) in &self.entries {
            write_key(key, writer);
            ver.write(writer);
            field.write_full(writer);
        }
    }

    /// 读取 Full。
    pub fn read_full(
        &mut self,
        reader: &mut NetReader<'_>,
        version: &NetVersion,
        read_key: impl Fn(&mut NetReader<'_>) -> Result<K>,
    ) -> Result<()> {
        let count = reader.read_i32()? as usize;
        self.entries.clear();
        for _ in 0..count {
            let key = read_key(reader)?;
            let reassigned = NetVersion::read(reader)?;
            let mut field = F::default();
            field.read_full(reader, version)?;
            self.entries.insert(key, (reassigned, field));
        }
        Ok(())
    }
}

/// `NetHashSet<T>`：Delta 每项为 `[bool is_removal][value]`，无版本与 Skippable。
#[derive(Debug, Clone)]
pub struct NetHashSet<T> {
    pub items: HashSet<T>,
    outgoing_changes: Vec<(bool, T)>,
}

impl<T: Eq + Hash + Clone> Default for NetHashSet<T> {
    fn default() -> Self {
        Self::new()
    }
}

impl<T: Eq + Hash + Clone> NetHashSet<T> {
    /// 创建空集合。
    pub fn new() -> Self {
        Self {
            items: HashSet::new(),
            outgoing_changes: Vec::new(),
        }
    }

    /// 添加元素。
    pub fn add(&mut self, value: T) {
        if self.items.insert(value.clone()) {
            self.outgoing_changes.push((false, value));
        }
    }

    /// 删除元素。
    pub fn remove(&mut self, value: &T) {
        if self.items.remove(value) {
            self.outgoing_changes.push((true, value.clone()));
        }
    }

    /// 在 `CleanImpl` 时清空待发变更。
    pub fn mark_clean(&mut self) {
        self.outgoing_changes.clear();
    }

    /// 写出 Delta。
    pub fn write_delta(&self, writer: &mut NetWriter, write_val: impl Fn(&T, &mut NetWriter)) {
        writer.write_7bit_u32(self.outgoing_changes.len() as u32);
        for (is_removal, val) in &self.outgoing_changes {
            writer.write_bool(*is_removal);
            write_val(val, writer);
        }
    }

    /// 读取 Delta。
    pub fn read_delta(
        &mut self,
        reader: &mut NetReader<'_>,
        read_val: impl Fn(&mut NetReader<'_>) -> Result<T>,
    ) -> Result<()> {
        let count = reader.read_7bit_u32()? as usize;
        for _ in 0..count {
            let is_removal = reader.read_bool()?;
            let val = read_val(reader)?;
            if is_removal {
                self.items.remove(&val);
            } else {
                self.items.insert(val);
            }
        }
        Ok(())
    }

    /// 写出 Full：`[i32 count]` × `[value]`。
    pub fn write_full(&self, writer: &mut NetWriter, write_val: impl Fn(&T, &mut NetWriter)) {
        writer.write_i32(self.items.len() as i32);
        for val in &self.items {
            write_val(val, writer);
        }
    }

    /// 读取 Full。
    pub fn read_full(
        &mut self,
        reader: &mut NetReader<'_>,
        read_val: impl Fn(&mut NetReader<'_>) -> Result<T>,
    ) -> Result<()> {
        let count = reader.read_i32()? as usize;
        self.items.clear();
        for _ in 0..count {
            self.items.insert(read_val(reader)?);
        }
        Ok(())
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::primitives::NetInt;

    #[test]
    fn net_dictionary_delta_two_segments() {
        let mut d = NetDictionary::<String, NetInt>::new();
        let v1 = NetVersion::from_vec(vec![1]);
        d.insert("parsnip".to_string(), v1.clone(), NetInt::new(10));
        let mut w = NetWriter::new();
        d.write_delta(&mut w, |k, wr| wr.write_string(k));
        d.mark_clean();

        let mut d2 = NetDictionary::<String, NetInt>::new();
        let mut r = NetReader::new(w.as_slice());
        d2.read_delta(&mut r, &v1, |rd| rd.read_string()).unwrap();
        assert_eq!(d2.entries["parsnip"].1.get(), 10);

        // 单独修改元素走 updates 段
        d.entries.get_mut("parsnip").unwrap().1.set(42);
        let mut w2 = NetWriter::new();
        d.write_delta(&mut w2, |k, wr| wr.write_string(k));
        let mut r2 = NetReader::new(w2.as_slice());
        d2.read_delta(&mut r2, &NetVersion::from_vec(vec![2]), |rd| rd.read_string())
            .unwrap();
        assert_eq!(d2.entries["parsnip"].1.get(), 42);
    }
}
