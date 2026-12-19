//! 《星露谷物语》1.6.15 复合 `NetFields` 类型精确 Full/Delta 编解码辅助。

use netcode::{
    read_net_list_full, write_empty_net_list_full, write_net_list_full, write_null_net_ref_full,
    Color, Guid, NetReader, NetRoot, NetVersion, NetWriter, Point, Rectangle, Vector2,
};

use crate::error::{Result, WorldError};

// --- 常用 NetList<T, TField> 对应的 NetArray 泛型类型 tokens ---

pub const ARRAY_TOKENS_STRING: [&str; 3] = ["Netcode.NetArray`2", "System.String", "Netcode.NetString"];
pub const ARRAY_TOKENS_POINT: [&str; 3] = [
    "Netcode.NetArray`2",
    "Microsoft.Xna.Framework.Point",
    "Netcode.NetPoint",
];
pub const ARRAY_TOKENS_ITEM: [&str; 4] = [
    "Netcode.NetArray`2",
    "StardewValley.Item",
    "Netcode.NetRef`1",
    "StardewValley.Item",
];
pub const ARRAY_TOKENS_QUEST: [&str; 4] = [
    "Netcode.NetArray`2",
    "StardewValley.Quests.Quest",
    "Netcode.NetRef`1",
    "StardewValley.Quests.Quest",
];
pub const ARRAY_TOKENS_TRINKET: [&str; 4] = [
    "Netcode.NetArray`2",
    "StardewValley.Objects.Trinkets.Trinket",
    "Netcode.NetRef`1",
    "StardewValley.Objects.Trinkets.Trinket",
];
pub const ARRAY_TOKENS_COMPANION: [&str; 4] = [
    "Netcode.NetArray`2",
    "StardewValley.Companions.Companion",
    "Netcode.NetRef`1",
    "StardewValley.Companions.Companion",
];
pub const ARRAY_TOKENS_MOVIE_INVITATION: [&str; 4] = [
    "Netcode.NetArray`2",
    "StardewValley.MovieInvitation",
    "Netcode.NetRef`1",
    "StardewValley.MovieInvitation",
];
pub const ARRAY_TOKENS_SPECIAL_ORDER: [&str; 4] = [
    "Netcode.NetArray`2",
    "StardewValley.SpecialOrders.SpecialOrder",
    "Netcode.NetRef`1",
    "StardewValley.SpecialOrders.SpecialOrder",
];
pub const ARRAY_TOKENS_LEADERBOARD_ENTRY: [&str; 4] = [
    "Netcode.NetArray`2",
    "StardewValley.Minigames.NetLeaderboardsEntry",
    "Netcode.NetRef`1",
    "StardewValley.Minigames.NetLeaderboardsEntry",
];
pub const ARRAY_TOKENS_WARP: [&str; 4] = [
    "Netcode.NetArray`2",
    "StardewValley.Warp",
    "Netcode.NetRef`1",
    "StardewValley.Warp",
];
pub const ARRAY_TOKENS_MAP_SEAT: [&str; 4] = [
    "Netcode.NetArray`2",
    "StardewValley.MapSeat",
    "Netcode.NetRef`1",
    "StardewValley.MapSeat",
];
pub const ARRAY_TOKENS_CHEST: [&str; 4] = [
    "Netcode.NetArray`2",
    "StardewValley.Objects.Chest",
    "Netcode.NetRef`1",
    "StardewValley.Objects.Chest",
];
pub const ARRAY_TOKENS_FARM_ANIMAL: [&str; 4] = [
    "Netcode.NetArray`2",
    "StardewValley.FarmAnimal",
    "Netcode.NetRef`1",
    "StardewValley.FarmAnimal",
];
pub const ARRAY_TOKENS_RECTANGLE: [&str; 3] = [
    "Netcode.NetArray`2",
    "Microsoft.Xna.Framework.Rectangle",
    "Netcode.NetRectangle",
];

// --- 基础 NetString 读写（含 nonNull 1B 标志） ---

#[inline]
pub fn write_net_string(w: &mut NetWriter, val: Option<&str>) {
    match val {
        Some(s) => {
            w.write_bool(true);
            w.write_string(s);
        }
        None => w.write_bool(false),
    }
}

#[inline]
pub fn read_net_string(r: &mut NetReader<'_>) -> Result<Option<String>> {
    if r.read_bool()? {
        Ok(Some(r.read_string()?))
    } else {
        Ok(None)
    }
}

#[inline]
pub fn write_net_nullable_enum(w: &mut NetWriter, val: Option<i16>) {
    match val {
        Some(v) => {
            w.write_bool(true);
            w.write_enum_i16(v);
        }
        None => w.write_bool(false),
    }
}

#[inline]
pub fn read_net_nullable_enum(r: &mut NetReader<'_>) -> Result<Option<i16>> {
    if r.read_bool()? {
        Ok(Some(r.read_enum_i16()?))
    } else {
        Ok(None)
    }
}

/// 写出空字典 / 空哈希集 Full（`i32(0)`）。
#[inline]
pub fn write_empty_count(w: &mut NetWriter) {
    w.write_i32(0);
}

/// 断言读取到空容器计数 `0`。
pub fn read_expected_empty_dict_or_set(r: &mut NetReader<'_>, label: &str) -> Result<()> {
    let n = r.read_i32()?;
    if n != 0 {
        return Err(WorldError::InvalidStructure(format!(
            "容器 {label} 当前仅支持空全量读取，收到 count={n}"
        )));
    }
    Ok(())
}

/// 断言读取到空 `NetRef<T>`（允许消费 `null`）。
pub fn read_expected_null_net_ref(r: &mut NetReader<'_>, label: &str) -> Result<()> {
    let (_ver, base) = NetRoot::read_full_header(r, false)?;
    if !base.is_null() {
        return Err(WorldError::InvalidStructure(format!(
            "NetRef {label} 预期为 null，实际收到 {base:?}"
        )));
    }
    Ok(())
}

/// 写出空 `NetStringList`（容量 10）。
pub fn write_empty_string_list(w: &mut NetWriter) {
    write_empty_net_list_full(w, &ARRAY_TOKENS_STRING, |wr| write_net_string(wr, None));
}

/// 读取 `NetStringList` Full。
pub fn read_string_list_full(r: &mut NetReader<'_>) -> Result<Vec<Option<String>>> {
    let mut vals = Vec::new();
    let (count, _, _) = read_net_list_full(r, |rd, _| {
        let s = if rd.read_bool()? {
            Some(rd.read_string()?)
        } else {
            None
        };
        vals.push(s);
        Ok(())
    })?;
    vals.truncate(count.max(0) as usize);
    Ok(vals)
}

/// 写出空 `NetObjectList`（容量 10）。
pub fn write_empty_object_list(w: &mut NetWriter, array_tokens: &[&str]) {
    write_empty_net_list_full(w, array_tokens, write_null_net_ref_full);
}

/// 读取预期元素全为 null 的 `NetObjectList` Full。
pub fn read_empty_object_list(r: &mut NetReader<'_>, label: &str) -> Result<()> {
    let (count, _, _) = read_net_list_full(r, |rd, _| {
        let (_ver, base) = NetRoot::read_full_header(rd, false)?;
        if !base.is_null() {
            return Err(netcode::NetcodeError::InvalidValue(format!(
                "NetRef {label} 预期为 null，实际收到 {base:?}"
            )));
        }
        Ok(())
    })?;
    if count != 0 {
        return Err(WorldError::InvalidStructure(format!(
            "NetObjectList {label} 预期 count=0，实际 {count}"
        )));
    }
    Ok(())
}

/// 写出空 `NetList<Point, NetPoint>`（容量 10）。
pub fn write_net_list_stub_point(w: &mut NetWriter) {
    write_empty_net_list_full(w, &ARRAY_TOKENS_POINT, |wr| wr.write_point(Point::default()));
}

/// 读取 `NetList<Point, NetPoint>` Full。
pub fn read_point_list_full(r: &mut NetReader<'_>) -> Result<Vec<Point>> {
    let mut vals = Vec::new();
    let (count, _, _) = read_net_list_full(r, |rd, _| {
        vals.push(rd.read_point()?);
        Ok(())
    })?;
    vals.truncate(count.max(0) as usize);
    Ok(vals)
}

/// 写出空 `NetList<Rectangle, NetRectangle>`（容量 10）。
pub fn write_net_list_stub_rectangle(w: &mut NetWriter) {
    write_empty_net_list_full(w, &ARRAY_TOKENS_RECTANGLE, |wr| {
        wr.write_rectangle(Rectangle::default())
    });
}

/// 读取 `NetList<Rectangle, NetRectangle>` Full。
pub fn read_rectangle_list_full(r: &mut NetReader<'_>) -> Result<Vec<Rectangle>> {
    let mut vals = Vec::new();
    let (count, _, _) = read_net_list_full(r, |rd, _| {
        vals.push(rd.read_rectangle()?);
        Ok(())
    })?;
    vals.truncate(count.max(0) as usize);
    Ok(vals)
}

// --- 游戏专用复合 NetFields 类型 ---

/// `NetPosition`（3 项：`NetVector2`, `NetEvent1Field<bool>`(Full 0B), `NetBool moving`）。
pub fn write_net_position_full(w: &mut NetWriter, pos: Vector2, moving: bool) {
    w.write_vector2(pos);
    // pauseEvent: Full 固定 0B
    w.write_bool(moving);
}

pub fn read_net_position_full(r: &mut NetReader<'_>) -> Result<(Vector2, bool)> {
    let pos = r.read_vector2()?;
    let moving = r.read_bool()?;
    Ok((pos, moving))
}

/// `NetLocationRef`（2 项：`NetString locationName`, `NetBool isStructure`）。
pub fn write_net_location_ref_full(w: &mut NetWriter, loc_name: &str, is_structure: bool) {
    write_net_string(w, Some(loc_name));
    w.write_bool(is_structure);
}

pub fn read_net_location_ref_full(r: &mut NetReader<'_>) -> Result<(Option<String>, bool)> {
    let name = read_net_string(r)?;
    let is_structure = r.read_bool()?;
    Ok((name, is_structure))
}

/// `NetFarmerRef`（2 项：`NetBool defined`, `NetLong uid`）。
pub fn write_net_farmer_ref_full(w: &mut NetWriter, uid: Option<i64>) {
    match uid {
        Some(id) => {
            w.write_bool(true);
            w.write_i64(id);
        }
        None => {
            w.write_bool(false);
            w.write_i64(0);
        }
    }
}

pub fn read_net_farmer_ref_full(r: &mut NetReader<'_>) -> Result<Option<i64>> {
    let defined = r.read_bool()?;
    let uid = r.read_i64()?;
    Ok(if defined { Some(uid) } else { None })
}

/// `NetDancePartner`（2 项：`NetFarmerRef`, `NetString villager`）。
pub fn write_net_dance_partner_full(w: &mut NetWriter) {
    write_net_farmer_ref_full(w, None);
    write_net_string(w, None);
}

pub fn read_net_dance_partner_full(r: &mut NetReader<'_>) -> Result<()> {
    let _ = read_net_farmer_ref_full(r)?;
    let _ = read_net_string(r)?;
    Ok(())
}

/// `NetMutex`（2 项：`NetLong owner` 默认 `-1`, `NetEvent1Field<long>` Full 0B）。
pub fn write_net_mutex_full(w: &mut NetWriter, owner: i64) {
    w.write_i64(owner);
}

pub fn read_net_mutex_full(r: &mut NetReader<'_>) -> Result<i64> {
    Ok(r.read_i64()?)
}

/// `NetFarmerCollection`（1 项：`NetLongDictionary<bool, NetBool>`）。
pub fn write_empty_farmer_collection_full(w: &mut NetWriter) {
    write_empty_count(w);
}

pub fn read_empty_farmer_collection_full(r: &mut NetReader<'_>) -> Result<()> {
    read_expected_empty_dict_or_set(r, "NetFarmerCollection.uids")
}

/// `NetWitnessedLock`（2 项：`NetBool requested`, `NetFarmerCollection witnesses`）。
pub fn write_net_witnessed_lock_full(w: &mut NetWriter, requested: bool) {
    w.write_bool(requested);
    write_empty_farmer_collection_full(w);
}

pub fn read_net_witnessed_lock_full(r: &mut NetReader<'_>) -> Result<bool> {
    let requested = r.read_bool()?;
    read_empty_farmer_collection_full(r)?;
    Ok(requested)
}

/// `NetMutexQueue`（2 项：`NetLongDictionary<bool, NetBool>`, `NetLong currentOwner`）。
pub fn write_net_mutex_queue_full(w: &mut NetWriter) {
    write_empty_count(w);
    w.write_i64(-1);
}

pub fn read_net_mutex_queue_full(r: &mut NetReader<'_>) -> Result<i64> {
    read_expected_empty_dict_or_set(r, "NetMutexQueue.requests")?;
    Ok(r.read_i64()?)
}

/// `NetAudio`（2 项：`NetEventBinary` Full 0B, `NetStringDictionary<bool, NetBool>`）。
pub fn write_net_audio_full(w: &mut NetWriter) {
    write_empty_count(w);
}

pub fn read_net_audio_full(r: &mut NetReader<'_>) -> Result<()> {
    read_expected_empty_dict_or_set(r, "NetAudio.activeCues")
}

/// `PlayerStatusList`（1 项：`NetLongDictionary<string, NetString>`）。
pub fn write_empty_player_status_list_full(w: &mut NetWriter) {
    write_empty_count(w);
}

pub fn read_empty_player_status_list_full(r: &mut NetReader<'_>) -> Result<()> {
    read_expected_empty_dict_or_set(r, "PlayerStatusList._statusList")
}

/// `SynchronizedShopStock`（1 项：`NetStringDictionary<int, NetInt>`）。
pub fn write_empty_shop_stock_full(w: &mut NetWriter) {
    write_empty_count(w);
}

pub fn read_empty_shop_stock_full(r: &mut NetReader<'_>) -> Result<()> {
    read_expected_empty_dict_or_set(r, "SynchronizedShopStock.stockDictionary")
}

/// `NetLeaderboards`（2 项：`NetObjectList<NetLeaderboardsEntry>`, `NetInt maxEntries`）。
pub fn write_net_leaderboards_full(w: &mut NetWriter, max_entries: i32) {
    write_empty_object_list(w, &ARRAY_TOKENS_LEADERBOARD_ENTRY);
    w.write_i32(max_entries);
}

pub fn read_net_leaderboards_full(r: &mut NetReader<'_>) -> Result<i32> {
    read_empty_object_list(r, "NetLeaderboards.entries")?;
    Ok(r.read_i32()?)
}

/// `BuffEffects`（18 个 `NetFloat`）。
pub fn write_default_buff_effects_full(w: &mut NetWriter) {
    for _ in 0..18 {
        w.write_f32(0.0);
    }
}

pub fn read_buff_effects_full(r: &mut NetReader<'_>) -> Result<[f32; 18]> {
    let mut arr = [0.0f32; 18];
    for slot in &mut arr {
        *slot = r.read_f32()?;
    }
    Ok(arr)
}

/// `BuffManager`（2 项：`NetStringList AppliedBuffIds`, `BuffEffects CombinedEffects`）。
pub fn write_default_buff_manager_full(w: &mut NetWriter) {
    write_empty_string_list(w);
    write_default_buff_effects_full(w);
}

pub fn read_buff_manager_full(r: &mut NetReader<'_>) -> Result<()> {
    let _ = read_string_list_full(r)?;
    let _ = read_buff_effects_full(r)?;
    Ok(())
}

/// `FarmerSprite` / `AnimatedSprite`（3 项：`textureName`, `spriteWidth`, `spriteHeight`）。
pub fn write_farmer_sprite_ref_full(w: &mut NetWriter, texture_name: &str) {
    NetVersion::new().write(w);
    w.write_string("StardewValley.FarmerSprite");
    write_net_string(w, Some(texture_name));
    w.write_i32(16);
    w.write_i32(32);
}

pub fn read_animated_sprite_ref_full(r: &mut NetReader<'_>) -> Result<Option<(Option<String>, i32, i32)>> {
    let (_ver, base) = NetRoot::read_full_header(r, false)?;
    if base.is_null() {
        return Ok(None);
    }
    let tex = read_net_string(r)?;
    let width = r.read_i32()?;
    let height = r.read_i32()?;
    Ok(Some((tex, width, height)))
}

/// `FarmerRenderer`（7 项）。
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct FarmerRendererState {
    pub texture_name: Option<String>,
    pub height_offset: i32,
    pub eyes: Color,
    pub skin: i32,
    pub shoes: Option<String>,
    pub shirt: Option<String>,
    pub pants: Option<String>,
}

impl Default for FarmerRendererState {
    fn default() -> Self {
        Self {
            texture_name: Some("Characters\\Farmer\\farmer_base".to_string()),
            height_offset: 0,
            eyes: Color::from_rgba(122, 68, 52, 255),
            skin: 0,
            shoes: Some("0".to_string()),
            shirt: Some("0".to_string()),
            pants: Some("0".to_string()),
        }
    }
}

impl FarmerRendererState {
    pub fn write_ref_full(&self, w: &mut NetWriter) {
        NetVersion::new().write(w);
        w.write_string("StardewValley.FarmerRenderer");
        write_net_string(w, self.texture_name.as_deref());
        w.write_i32(self.height_offset);
        w.write_color(self.eyes);
        w.write_i32(self.skin);
        write_net_string(w, self.shoes.as_deref());
        write_net_string(w, self.shirt.as_deref());
        write_net_string(w, self.pants.as_deref());
    }

    pub fn read_ref_full(r: &mut NetReader<'_>) -> Result<Option<Self>> {
        let (_ver, base) = NetRoot::read_full_header(r, false)?;
        if base.is_null() {
            return Ok(None);
        }
        Ok(Some(Self {
            texture_name: read_net_string(r)?,
            height_offset: r.read_i32()?,
            eyes: r.read_color()?,
            skin: r.read_i32()?,
            shoes: read_net_string(r)?,
            shirt: read_net_string(r)?,
            pants: read_net_string(r)?,
        }))
    }
}

/// `Inventory`（1 项：`NetObjectList<Item>`）。
pub fn write_inventory_ref_full(w: &mut NetWriter, slot_count: usize, capacity: usize) {
    NetVersion::new().write(w);
    w.write_string("StardewValley.Inventories.Inventory");
    write_net_list_full(w, slot_count, capacity, &ARRAY_TOKENS_ITEM, |wr, _| {
        write_null_net_ref_full(wr);
    });
}

pub fn read_inventory_ref_full(r: &mut NetReader<'_>) -> Result<()> {
    let (_ver, base) = NetRoot::read_full_header(r, false)?;
    if base.is_null() {
        return Ok(());
    }
    let (_count, _tokens, _cap) = read_net_list_full(r, |rd, _| {
        let (_v, b) = NetRoot::read_full_header(rd, false)?;
        if !b.is_null() {
            return Err(netcode::NetcodeError::InvalidValue(format!(
                "Inventory.Items 预期为 null，实际收到 {b:?}"
            )));
        }
        Ok(())
    })?;
    Ok(())
}

/// `LocationWeather`（8 项）。
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct LocationWeatherState {
    pub weather_for_tomorrow: String,
    pub weather: String,
    pub is_raining: bool,
    pub is_snowing: bool,
    pub is_lightning: bool,
    pub is_debris_weather: bool,
    pub is_green_rain: bool,
    pub monthly_non_rainy_day_count: i32,
}

impl Default for LocationWeatherState {
    fn default() -> Self {
        Self {
            weather_for_tomorrow: "Sun".to_string(),
            weather: "Sun".to_string(),
            is_raining: false,
            is_snowing: false,
            is_lightning: false,
            is_debris_weather: false,
            is_green_rain: false,
            monthly_non_rainy_day_count: 0,
        }
    }
}

impl LocationWeatherState {
    pub fn write_ref_full(&self, w: &mut NetWriter) {
        NetVersion::new().write(w);
        w.write_string("StardewValley.Network.LocationWeather");
        write_net_string(w, Some(&self.weather_for_tomorrow));
        write_net_string(w, Some(&self.weather));
        w.write_bool(self.is_raining);
        w.write_bool(self.is_snowing);
        w.write_bool(self.is_lightning);
        w.write_bool(self.is_debris_weather);
        w.write_bool(self.is_green_rain);
        w.write_i32(self.monthly_non_rainy_day_count);
    }

    pub fn read_ref_full(r: &mut NetReader<'_>) -> Result<Option<Self>> {
        let (_ver, base) = NetRoot::read_full_header(r, false)?;
        if base.is_null() {
            return Ok(None);
        }
        Ok(Some(Self {
            weather_for_tomorrow: read_net_string(r)?.unwrap_or_default(),
            weather: read_net_string(r)?.unwrap_or_default(),
            is_raining: r.read_bool()?,
            is_snowing: r.read_bool()?,
            is_lightning: r.read_bool()?,
            is_debris_weather: r.read_bool()?,
            is_green_rain: r.read_bool()?,
            monthly_non_rainy_day_count: r.read_i32()?,
        }))
    }
}

/// 跳过/读取 `NetGuid` 字段（辅助封装）。
#[inline]
pub fn read_guid_val(r: &mut NetReader<'_>) -> Result<Guid> {
    Ok(r.read_guid()?)
}
