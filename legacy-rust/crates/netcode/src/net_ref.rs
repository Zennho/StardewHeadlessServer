//! `NetRef` / `NetRefTypes` / `NetRoot<T>` 多态引用与根对象包裹编解码。

use crate::error::{NetcodeError, Result};
use crate::io::{NetReader, NetWriter};
use crate::version::{NetClock, NetVersion};

/// `NetRefBase` 的基础类型表示分支。
#[derive(Debug, Clone, PartialEq, Eq)]
pub enum NetRefBaseValue {
    /// 常规分支：UTF-8 类型全名（`""` 表示 `null`）。
    TypeName(String),
    /// `XmlSerializer` 分支（如 `NetFarmerRoot`）：`[i32 len][XML bytes]`。
    XmlBytes(Vec<u8>),
}

impl NetRefBaseValue {
    /// 写出类型名或 XML 字节块。
    pub fn write(&self, writer: &mut NetWriter) {
        match self {
            Self::TypeName(name) => writer.write_string(name),
            Self::XmlBytes(bytes) => {
                writer.write_i32(bytes.len() as i32);
                writer.write_bytes(bytes);
            }
        }
    }

    /// 按 XML 分支读取（适用于 `NetFarmerRoot`）。
    pub fn read_xml(reader: &mut NetReader<'_>) -> Result<Self> {
        let len = reader.read_i32()? as usize;
        let bytes = reader.read_bytes(len)?.to_vec();
        Ok(Self::XmlBytes(bytes))
    }

    /// 按类型名分支读取（非泛型简单类型名）。
    pub fn read_type_name(reader: &mut NetReader<'_>) -> Result<Self> {
        Ok(Self::TypeName(reader.read_string()?))
    }

    /// 是否表示 `null`。
    pub fn is_null(&self) -> bool {
        match self {
            Self::TypeName(s) => s.is_empty(),
            Self::XmlBytes(b) => b.is_empty(),
        }
    }
}

/// `NetRefBase` Delta 操作码（`0=ChildDelta`, `1=Reassigned`）。
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
#[repr(u8)]
pub enum RefDeltaType {
    ChildDelta = 0,
    Reassigned = 1,
}

/// 解析后的 `NetRef` Delta 载荷。
#[derive(Debug, Clone, PartialEq, Eq)]
pub enum NetRefDelta {
    /// 子字段增量（`0`）：`Skippable` 内原始字节。
    ChildDelta { payload: Vec<u8> },
    /// 重新赋值（`1`）：`reassigned` + `base_value` + 可选对象 Full 字节。
    Reassigned {
        reassigned: NetVersion,
        base_value: NetRefBaseValue,
        full_body: Vec<u8>,
    },
}

/// 原始 `NetRef` 通用包装器（支持在不知道具体游戏类全字段时透传/校验外层结构）。
#[derive(Debug, Clone)]
pub struct NetRef {
    pub reassigned: NetVersion,
    pub base_value: NetRefBaseValue,
    pub body: Vec<u8>,
    pub use_xml: bool,
}

impl NetRef {
    /// 创建常规类型名分支的 `NetRef`。
    pub fn with_type(reassigned: NetVersion, type_name: impl Into<String>, body: Vec<u8>) -> Self {
        Self {
            reassigned,
            base_value: NetRefBaseValue::TypeName(type_name.into()),
            body,
            use_xml: false,
        }
    }

    /// 创建 XML 分支的 `NetRef`（用于 `NetFarmerRoot`）。
    pub fn with_xml(reassigned: NetVersion, xml_bytes: Vec<u8>, body: Vec<u8>) -> Self {
        Self {
            reassigned,
            base_value: NetRefBaseValue::XmlBytes(xml_bytes),
            body,
            use_xml: true,
        }
    }

    /// 写出 Full 格式（无 `deltaType` 字节、无 `Skippable` 包装）。
    pub fn write_full(&self, writer: &mut NetWriter) {
        self.reassigned.write(writer);
        self.base_value.write(writer);
        if !self.base_value.is_null() {
            writer.write_bytes(&self.body);
        }
    }

    /// 读取 `RefDelta` 外层框架。
    pub fn read_delta_raw(reader: &mut NetReader<'_>, use_xml: bool) -> Result<NetRefDelta> {
        let op = reader.read_u8()?;
        match op {
            0 => {
                let payload = reader.read_skippable_bytes()?;
                Ok(NetRefDelta::ChildDelta { payload })
            }
            1 => {
                let block = reader.read_skippable_bytes()?;
                let mut sub = NetReader::new(&block);
                let reassigned = NetVersion::read(&mut sub)?;
                let base_value = if use_xml {
                    NetRefBaseValue::read_xml(&mut sub)?
                } else {
                    NetRefBaseValue::read_type_name(&mut sub)?
                };
                let full_body = sub.remaining_slice().to_vec();
                Ok(NetRefDelta::Reassigned {
                    reassigned,
                    base_value,
                    full_body,
                })
            }
            other => Err(NetcodeError::InvalidValue(format!(
                "NetRef 非法 RefDeltaType: {other}"
            ))),
        }
    }
}

/// 顶层 `NetRoot<T>` 线缆包裹器（支持常规 Delta、Full 与 ConnectionPacket 三种形态）。
#[derive(Debug, Clone)]
pub struct NetRoot {
    pub clock: NetClock,
    pub inner: NetRef,
}

impl NetRoot {
    /// 构造 `NetRoot`。
    pub fn new(clock: NetClock, inner: NetRef) -> Self {
        Self { clock, inner }
    }

    /// 写出常规 Delta 包（`[NetVersion][RefDelta]`）。
    pub fn write_delta_reassigned(&self, writer: &mut NetWriter) {
        self.clock.net_version.write(writer);
        writer.write_u8(RefDeltaType::Reassigned as u8);
        writer.write_skippable(|w| {
            self.inner.write_full(w);
        });
    }

    /// 写出 Full 包（直接透出 `NetRefBase.WriteFull`，无外层 `Clock.netVersion` 前缀）。
    pub fn write_full(&self, writer: &mut NetWriter) {
        self.inner.write_full(writer);
    }

    /// 写出连接初始化包：`[u8 assignedLocalId][NetVersion][NetRefBase.WriteFull]`。
    pub fn write_connection_packet(&self, assigned_local_id: u8, writer: &mut NetWriter) {
        writer.write_u8(assigned_local_id);
        self.clock.net_version.write(writer);
        self.inner.write_full(writer);
    }

    /// 读取常规 Delta 包外层，返回 `(远端 NetVersion, NetRefDelta)`。
    pub fn read_delta_envelope(
        reader: &mut NetReader<'_>,
        use_xml: bool,
    ) -> Result<(NetVersion, NetRefDelta)> {
        let ver = NetVersion::read(reader)?;
        let delta = NetRef::read_delta_raw(reader, use_xml)?;
        Ok((ver, delta))
    }

    /// 读取 Full 包头（返回 `reassigned` 版本与 `base_value`，剩余游标指向对象 Full 字段体）。
    pub fn read_full_header(
        reader: &mut NetReader<'_>,
        use_xml: bool,
    ) -> Result<(NetVersion, NetRefBaseValue)> {
        let reassigned = NetVersion::read(reader)?;
        let base_value = if use_xml {
            NetRefBaseValue::read_xml(reader)?
        } else {
            NetRefBaseValue::read_type_name(reader)?
        };
        Ok((reassigned, base_value))
    }
}

/// 按 `NetRefTypes.WriteType` 格式写出类型全名序列（含开放泛型定义及各参数）。
pub fn write_type_tokens(writer: &mut NetWriter, tokens: &[&str]) {
    for &t in tokens {
        writer.write_string(t);
    }
}

/// 按 `NetRefTypes.ReadType` 格式递归读取类型全名序列（空字符串 `""` 返回空 Vec 表示 `null`）。
pub fn read_type_tokens(reader: &mut NetReader<'_>) -> Result<Vec<String>> {
    let head = reader.read_string()?;
    if head.is_empty() {
        return Ok(Vec::new());
    }
    let mut out = vec![head.clone()];
    // 解析开放泛型参数个数，如 `Netcode.NetArray`2` -> 2
    if let Some(pos) = head.rfind('`') {
        if let Ok(arity) = head[pos + 1..].parse::<usize>() {
            for _ in 0..arity {
                let sub = read_type_tokens(reader)?;
                out.extend(sub);
            }
        }
    }
    Ok(out)
}

/// 写出空 `NetRef<T>` Full（`[NetVersion(0)][""]`，固定 2 字节 `0x00, 0x00`）。
pub fn write_null_net_ref_full(writer: &mut NetWriter) {
    writer.write_u8(0);
    writer.write_u8(0);
}

/// 写出完整 `NetList` Full 格式（支持指定 `count`、`capacity` 与泛型 `NetArray` 类型 tokens）。
pub fn write_net_list_full<F>(
    writer: &mut NetWriter,
    count: usize,
    capacity: usize,
    array_type_tokens: &[&str],
    mut write_elem: F,
) where
    F: FnMut(&mut NetWriter, usize),
{
    writer.write_i32(count as i32);
    // NetRef<NetArray<T, TField>>.WriteFull: [NetVersion(0)][type tokens][i32 capacity][elements...]
    writer.write_u8(0);
    write_type_tokens(writer, array_type_tokens);
    writer.write_i32(capacity as i32);
    for i in 0..capacity {
        write_elem(writer, i);
    }
}

/// 写出默认初始容量 `10` 的空 `NetList` Full 格式（对齐原版 `NetList` `initialSize = 10`）。
pub fn write_empty_net_list_full<F>(
    writer: &mut NetWriter,
    array_type_tokens: &[&str],
    mut write_default_elem: F,
) where
    F: FnMut(&mut NetWriter),
{
    write_net_list_full(writer, 0, 10, array_type_tokens, |w, _| {
        write_default_elem(w);
    });
}

/// 读取 `NetList` Full 格式并调用回调消费每个数组槽位。
pub fn read_net_list_full<F>(
    reader: &mut NetReader<'_>,
    mut read_elem: F,
) -> Result<(i32, Vec<String>, i32)>
where
    F: FnMut(&mut NetReader<'_>, usize) -> Result<()>,
{
    let count = reader.read_i32()?;
    let _reassigned = NetVersion::read(reader)?;
    let tokens = read_type_tokens(reader)?;
    if tokens.is_empty() {
        return Ok((count, tokens, 0));
    }
    let capacity = reader.read_i32()? as usize;
    for i in 0..capacity {
        read_elem(reader, i)?;
    }
    Ok((count, tokens, capacity as i32))
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn net_root_connection_packet_and_delta() {
        let mut clock = NetClock::new();
        clock.tick();
        let inner = NetRef::with_xml(
            clock.net_version.clone(),
            b"<Farmer />".to_vec(),
            vec![1, 2, 3, 4],
        );
        let root = NetRoot::new(clock, inner);

        let mut w_conn = NetWriter::new();
        root.write_connection_packet(1, &mut w_conn);
        let mut r_conn = NetReader::new(w_conn.as_slice());
        assert_eq!(r_conn.read_u8().unwrap(), 1);
        let ver = NetVersion::read(&mut r_conn).unwrap();
        assert_eq!(ver.get(0), 1);
        let (_, base) = NetRoot::read_full_header(&mut r_conn, true).unwrap();
        assert_eq!(base, NetRefBaseValue::XmlBytes(b"<Farmer />".to_vec()));
        assert_eq!(r_conn.remaining_slice(), &[1, 2, 3, 4]);

        let tokens = [
            "Netcode.NetArray`2",
            "StardewValley.Item",
            "Netcode.NetRef`1",
            "StardewValley.Item",
        ];
        let mut w_list = NetWriter::new();
        write_empty_net_list_full(&mut w_list, &tokens, write_null_net_ref_full);
        let mut r_list = NetReader::new(w_list.as_slice());
        let (cnt, parsed_tokens, cap) = read_net_list_full(&mut r_list, |r, _| {
            let (_v, base) = NetRoot::read_full_header(r, false)?;
            assert!(base.is_null());
            Ok(())
        })
        .unwrap();
        assert_eq!(cnt, 0);
        assert_eq!(cap, 10);
        assert_eq!(parsed_tokens, tokens);
        assert_eq!(r_list.remaining(), 0);

        let mut w_delta = NetWriter::new();
        root.write_delta_reassigned(&mut w_delta);
        let mut r_delta = NetReader::new(w_delta.as_slice());
        let (_v, delta) = NetRoot::read_delta_envelope(&mut r_delta, true).unwrap();
        match delta {
            NetRefDelta::Reassigned {
                base_value,
                full_body,
                ..
            } => {
                assert_eq!(base_value, NetRefBaseValue::XmlBytes(b"<Farmer />".to_vec()));
                assert_eq!(full_body, vec![1, 2, 3, 4]);
            }
            _ => panic!("期望 Reassigned"),
        }
    }
}
