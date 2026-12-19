//! 15 种基础 `NetField` 类型与 `NetFields` 注册表（严格对齐 1.6.15 Delta/Full 格式）。

use crate::error::{NetcodeError, Result};
use crate::io::{Color, Guid, NetReader, NetWriter, Point, Rectangle, Vector2};
use crate::version::NetVersion;

/// 所有可序列化的 `Netcode` 节点公共接口。
pub trait NetSerializable {
    /// 当前字段是否为脏（需要随 Delta 写出）。
    fn is_dirty(&self) -> bool;

    /// 清除脏标记。
    fn mark_clean(&mut self);

    /// 写出 Delta 增量格式。
    fn write_delta(&mut self, writer: &mut NetWriter);

    /// 读取 Delta 增量格式。
    fn read_delta(&mut self, reader: &mut NetReader<'_>, version: &NetVersion) -> Result<()>;

    /// 写出 Full 全量格式。
    fn write_full(&self, writer: &mut NetWriter);

    /// 读取 Full 全量格式。
    fn read_full(&mut self, reader: &mut NetReader<'_>, version: &NetVersion) -> Result<()>;
}

/// 通用 `NetField<T>` 基础包装：携带脏标志与 `ChangeVersion`，支持向量时钟冲突裁决。
#[derive(Debug, Clone)]
pub struct NetField<T> {
    value: T,
    dirty: bool,
    change_version: NetVersion,
}

impl<T: Default> Default for NetField<T> {
    fn default() -> Self {
        Self::new(T::default())
    }
}

impl<T> NetField<T> {
    /// 以初始值创建字段（默认干净）。
    pub fn new(value: T) -> Self {
        Self {
            value,
            dirty: false,
            change_version: NetVersion::new(),
        }
    }

    /// 读取当前值引用。
    #[inline]
    pub fn get(&self) -> &T {
        &self.value
    }

    /// 更新值并标脏。
    pub fn set(&mut self, value: T) {
        self.value = value;
        self.dirty = true;
    }

    /// 直接设置值并保持干净。
    pub fn set_clean(&mut self, value: T) {
        self.value = value;
        self.dirty = false;
    }

    /// 查看最近变更版本。
    pub fn change_version(&self) -> &NetVersion {
        &self.change_version
    }

    /// 应用带版本检查的远端赋值，始终合并版本。
    fn apply_versioned(&mut self, new_value: T, version: &NetVersion) {
        if version.is_priority_over(&self.change_version) {
            self.value = new_value;
        }
        self.change_version.merge(version);
    }
}

macro_rules! impl_simple_net_field {
    ($name:ident, $inner:ty, $read_fn:ident, $write_fn:ident) => {
        /// 基础网络字段类型。
        #[derive(Debug, Clone, Default)]
        pub struct $name(pub NetField<$inner>);

        impl $name {
            pub fn new(v: $inner) -> Self {
                Self(NetField::new(v))
            }
            pub fn get(&self) -> $inner {
                self.0.value
            }
            pub fn set(&mut self, v: $inner) {
                self.0.set(v);
            }
        }

        impl NetSerializable for $name {
            fn is_dirty(&self) -> bool {
                self.0.dirty
            }
            fn mark_clean(&mut self) {
                self.0.dirty = false;
            }
            fn write_delta(&mut self, writer: &mut NetWriter) {
                writer.$write_fn(self.0.value);
            }
            fn read_delta(
                &mut self,
                reader: &mut NetReader<'_>,
                version: &NetVersion,
            ) -> Result<()> {
                let v = reader.$read_fn()?;
                self.0.apply_versioned(v, version);
                Ok(())
            }
            fn write_full(&self, writer: &mut NetWriter) {
                writer.$write_fn(self.0.value);
            }
            fn read_full(
                &mut self,
                reader: &mut NetReader<'_>,
                version: &NetVersion,
            ) -> Result<()> {
                let v = reader.$read_fn()?;
                self.0.value = v;
                self.0.change_version.merge(version);
                Ok(())
            }
        }
    };
}

impl_simple_net_field!(NetBool, bool, read_bool, write_bool);
impl_simple_net_field!(NetByte, u8, read_u8, write_u8);
impl_simple_net_field!(NetInt, i32, read_i32, write_i32);
impl_simple_net_field!(NetLong, i64, read_i64, write_i64);
impl_simple_net_field!(NetFloat, f32, read_f32, write_f32);
impl_simple_net_field!(NetDouble, f64, read_f64, write_f64);
impl_simple_net_field!(NetVector2, Vector2, read_vector2, write_vector2);
impl_simple_net_field!(NetPoint, Point, read_point, write_point);
impl_simple_net_field!(NetRectangle, Rectangle, read_rectangle, write_rectangle);
impl_simple_net_field!(NetColor, Color, read_color, write_color);
impl_simple_net_field!(NetGuid, Guid, read_guid, write_guid);
impl_simple_net_field!(NetEnum, i16, read_enum_i16, write_enum_i16);

/// `NetIntDelta`：Delta 模式下发送差值（`target - network`）且**不**做版本裁决。
#[derive(Debug, Clone, Default)]
pub struct NetIntDelta {
    value: i32,
    network_value: i32,
    pub minimum: Option<i32>,
    pub maximum: Option<i32>,
    pub dirty_threshold: i32,
    dirty: bool,
    change_version: NetVersion,
}

impl NetIntDelta {
    /// 创建 `NetIntDelta` 字段。
    pub fn new(v: i32) -> Self {
        Self {
            value: v,
            network_value: v,
            minimum: None,
            maximum: None,
            dirty_threshold: 0,
            dirty: false,
            change_version: NetVersion::new(),
        }
    }

    fn fix_range(&self, mut v: i32) -> i32 {
        if let Some(min) = self.minimum {
            v = v.max(min);
        }
        if let Some(max) = self.maximum {
            v = v.min(max);
        }
        v
    }

    /// 读取当前值。
    pub fn get(&self) -> i32 {
        self.value
    }

    /// 更新值，仅当与上次网络基准之差超过 `dirty_threshold` 时标脏。
    pub fn set(&mut self, v: i32) {
        let clamped = self.fix_range(v);
        if clamped != self.value {
            self.value = clamped;
            if (clamped - self.network_value).abs() > self.dirty_threshold {
                self.dirty = true;
            }
        }
    }
}

impl NetSerializable for NetIntDelta {
    fn is_dirty(&self) -> bool {
        self.dirty
    }
    fn mark_clean(&mut self) {
        self.dirty = false;
    }
    fn write_delta(&mut self, writer: &mut NetWriter) {
        let delta = self.value.wrapping_sub(self.network_value);
        self.network_value = self.value;
        writer.write_i32(delta);
    }
    fn read_delta(&mut self, reader: &mut NetReader<'_>, version: &NetVersion) -> Result<()> {
        let delta = reader.read_i32()?;
        // 严格对齐原版：不检查 IsPriorityOver，直接累加并钳制范围
        self.network_value = self.fix_range(self.network_value.wrapping_add(delta));
        self.value = self.fix_range(self.value.wrapping_add(delta));
        self.change_version.merge(version);
        Ok(())
    }
    fn write_full(&self, writer: &mut NetWriter) {
        writer.write_i32(self.value);
    }
    fn read_full(&mut self, reader: &mut NetReader<'_>, version: &NetVersion) -> Result<()> {
        let v = reader.read_i32()?;
        self.value = v;
        self.network_value = v;
        self.change_version.merge(version);
        Ok(())
    }
}

/// `NetString`：前置 1 字节 `nonNull` 布尔标志，为 `true` 时紧跟 .NET 字符串。
#[derive(Debug, Clone, Default)]
pub struct NetString(pub NetField<Option<String>>);

impl NetString {
    pub fn new(v: Option<String>) -> Self {
        Self(NetField::new(v))
    }
    pub fn get(&self) -> Option<&str> {
        self.0.value.as_deref()
    }
    pub fn set(&mut self, v: Option<String>) {
        self.0.set(v);
    }
}

impl NetSerializable for NetString {
    fn is_dirty(&self) -> bool {
        self.0.dirty
    }
    fn mark_clean(&mut self) {
        self.0.dirty = false;
    }
    fn write_delta(&mut self, writer: &mut NetWriter) {
        self.write_full(writer);
    }
    fn read_delta(&mut self, reader: &mut NetReader<'_>, version: &NetVersion) -> Result<()> {
        let has_val = reader.read_bool()?;
        let val = if has_val {
            Some(reader.read_string()?)
        } else {
            None
        };
        self.0.apply_versioned(val, version);
        Ok(())
    }
    fn write_full(&self, writer: &mut NetWriter) {
        match &self.0.value {
            Some(s) => {
                writer.write_bool(true);
                writer.write_string(s);
            }
            None => writer.write_bool(false),
        }
    }
    fn read_full(&mut self, reader: &mut NetReader<'_>, version: &NetVersion) -> Result<()> {
        let has_val = reader.read_bool()?;
        let val = if has_val {
            Some(reader.read_string()?)
        } else {
            None
        };
        self.0.value = val;
        self.0.change_version.merge(version);
        Ok(())
    }
}

/// `NetNullableEnum<T>`：前置 1 字节 `hasValue` 布尔标志，为 `true` 时紧跟 `int16` 枚举值。
#[derive(Debug, Clone, Default)]
pub struct NetNullableEnum(pub NetField<Option<i16>>);

impl NetNullableEnum {
    pub fn new(v: Option<i16>) -> Self {
        Self(NetField::new(v))
    }
    pub fn get(&self) -> Option<i16> {
        self.0.value
    }
    pub fn set(&mut self, v: Option<i16>) {
        self.0.set(v);
    }
}

impl NetSerializable for NetNullableEnum {
    fn is_dirty(&self) -> bool {
        self.0.dirty
    }
    fn mark_clean(&mut self) {
        self.0.dirty = false;
    }
    fn write_delta(&mut self, writer: &mut NetWriter) {
        self.write_full(writer);
    }
    fn read_delta(&mut self, reader: &mut NetReader<'_>, version: &NetVersion) -> Result<()> {
        let has_val = reader.read_bool()?;
        let val = if has_val {
            Some(reader.read_enum_i16()?)
        } else {
            None
        };
        self.0.apply_versioned(val, version);
        Ok(())
    }
    fn write_full(&self, writer: &mut NetWriter) {
        match self.0.value {
            Some(v) => {
                writer.write_bool(true);
                writer.write_enum_i16(v);
            }
            None => writer.write_bool(false),
        }
    }
    fn read_full(&mut self, reader: &mut NetReader<'_>, version: &NetVersion) -> Result<()> {
        let has_val = reader.read_bool()?;
        let val = if has_val {
            Some(reader.read_enum_i16()?)
        } else {
            None
        };
        self.0.value = val;
        self.0.change_version.merge(version);
        Ok(())
    }
}

/// `NetFields` 注册表辅助：按严格顺序编解码 Dirty 位图 Delta 与无前缀 Full。
pub struct NetFields;

impl NetFields {
    /// 写出 Delta：`[BitArray dirty][各脏字段 WriteDelta]`。
    pub fn write_delta(fields: &mut [&mut dyn NetSerializable], writer: &mut NetWriter) {
        let bits: Vec<bool> = fields.iter().map(|f| f.is_dirty()).collect();
        writer.write_bit_array(&bits);
        for (i, field) in fields.iter_mut().enumerate() {
            if bits[i] {
                field.write_delta(writer);
            }
        }
    }

    /// 读取 Delta：严格校验位图长度等于字段注册总数。
    pub fn read_delta(
        fields: &mut [&mut dyn NetSerializable],
        reader: &mut NetReader<'_>,
        version: &NetVersion,
    ) -> Result<()> {
        let bits = reader.read_bit_array()?;
        if bits.len() != fields.len() {
            return Err(NetcodeError::FieldCountMismatch {
                expected: fields.len(),
                actual: bits.len(),
            });
        }
        for (i, field) in fields.iter_mut().enumerate() {
            if bits[i] {
                field.read_delta(reader, version)?;
            }
        }
        Ok(())
    }

    /// 写出 Full：按注册顺序直接拼接，无位图与长度前缀。
    pub fn write_full(fields: &[&dyn NetSerializable], writer: &mut NetWriter) {
        for field in fields {
            field.write_full(writer);
        }
    }

    /// 读取 Full：按注册顺序直接读取。
    pub fn read_full(
        fields: &mut [&mut dyn NetSerializable],
        reader: &mut NetReader<'_>,
        version: &NetVersion,
    ) -> Result<()> {
        for field in fields {
            field.read_full(reader, version)?;
        }
        Ok(())
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn net_int_delta_accumulates_without_version_check() {
        let mut sender = NetIntDelta::new(100);
        sender.set(125);
        let mut w = NetWriter::new();
        sender.write_delta(&mut w);
        sender.mark_clean();

        let mut receiver = NetIntDelta::new(100);
        let mut r = NetReader::new(w.as_slice());
        // 即便传入更低版本也必须叠加差值
        receiver.read_delta(&mut r, &NetVersion::new()).unwrap();
        assert_eq!(receiver.get(), 125);
    }

    #[test]
    fn net_fields_delta_checks_count() {
        let mut a = NetInt::new(42);
        let mut b = NetString::new(Some("farm".into()));
        let mut c = NetBool::new(true);
        a.set(99);
        c.set(false);

        let mut w = NetWriter::new();
        NetFields::write_delta(&mut [&mut a, &mut b, &mut c], &mut w);

        let mut a2 = NetInt::new(0);
        let mut b2 = NetString::new(Some("keep".into()));
        let mut c2 = NetBool::new(true);
        let mut r = NetReader::new(w.as_slice());
        let ver = NetVersion::from_vec(vec![1]);
        NetFields::read_delta(&mut [&mut a2, &mut b2, &mut c2], &mut r, &ver).unwrap();
        assert_eq!(a2.get(), 99);
        assert_eq!(b2.get(), Some("keep"));
        assert!(!c2.get());

        // 字段数不一致必须报错
        let mut r_bad = NetReader::new(w.as_slice());
        assert!(NetFields::read_delta(&mut [&mut a2, &mut b2], &mut r_bad, &ver).is_err());
    }
}
