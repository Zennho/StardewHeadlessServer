//! 纯 Rust 实现的《星露谷物语》`Netcode` 二进制序列化与向量时钟引擎。
//!
//! 严格对齐 1.6.15 线缆格式，不依赖任何游戏程序集。

pub mod containers;
pub mod error;
pub mod events;
pub mod io;
pub mod net_ref;
pub mod primitives;
pub mod version;

pub use containers::{NetArray, NetDictionary, NetHashSet, NetList};
pub use error::{NetcodeError, Result};
pub use events::{NetEvent0, NetEvent1, NetEventBinary};
pub use io::{Color, Guid, NetReader, NetWriter, Point, Rectangle, Vector2};
pub use net_ref::{
    read_net_list_full, read_type_tokens, write_empty_net_list_full, write_net_list_full,
    write_null_net_ref_full, write_type_tokens, NetRef, NetRefBaseValue, NetRefDelta, NetRoot,
};
pub use primitives::{
    NetBool, NetByte, NetColor, NetDouble, NetEnum, NetField, NetFields, NetFloat, NetGuid, NetInt,
    NetIntDelta, NetLong, NetNullableEnum, NetPoint, NetRectangle, NetSerializable, NetString,
    NetVector2,
};
pub use version::{NetClock, NetVersion};
