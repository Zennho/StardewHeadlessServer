//! `Building`（27 项）与子类（`GreenhouseBuilding`、`ShippingBin`、`PetBowl`）及 `BuildingPaintColor`（13 项）精确 Full 编解码。

use netcode::{Guid, NetReader, NetRoot, NetVersion, NetWriter, Point};

use crate::error::{Result, WorldError};
use crate::types::{
    read_empty_object_list, read_expected_empty_dict_or_set, read_expected_null_net_ref,
    read_net_string, write_empty_count, write_empty_object_list, write_net_string,
    ARRAY_TOKENS_CHEST,
};

/// `BuildingPaintColor`（13 项精确顺序，类型名 `"StardewValley.BuildingPaintColor"`）。
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct BuildingPaintColorState {
    pub color_name: Option<String>,
    pub color1_default: bool,
    pub color2_default: bool,
    pub color3_default: bool,
    pub color1_hue: i32,
    pub color1_saturation: i32,
    pub color1_lightness: i32,
    pub color2_hue: i32,
    pub color2_saturation: i32,
    pub color2_lightness: i32,
    pub color3_hue: i32,
    pub color3_saturation: i32,
    pub color3_lightness: i32,
}

impl Default for BuildingPaintColorState {
    fn default() -> Self {
        Self {
            color_name: None,
            color1_default: true,
            color2_default: true,
            color3_default: true,
            color1_hue: 0,
            color1_saturation: 0,
            color1_lightness: 0,
            color2_hue: 0,
            color2_saturation: 0,
            color2_lightness: 0,
            color3_hue: 0,
            color3_saturation: 0,
            color3_lightness: 0,
        }
    }
}

impl BuildingPaintColorState {
    /// 以 `NetRef<BuildingPaintColor>.WriteFull` 格式写出完整 13 项。
    pub fn write_ref_full(&self, w: &mut NetWriter) {
        NetVersion::new().write(w);
        w.write_string("StardewValley.BuildingPaintColor");
        write_net_string(w, self.color_name.as_deref()); // 0: ColorName
        w.write_bool(self.color1_default); // 1: Color1Default
        w.write_bool(self.color2_default); // 2: Color2Default
        w.write_bool(self.color3_default); // 3: Color3Default
        w.write_i32(self.color1_hue); // 4: Color1Hue
        w.write_i32(self.color1_saturation); // 5: Color1Saturation
        w.write_i32(self.color1_lightness); // 6: Color1Lightness
        w.write_i32(self.color2_hue); // 7: Color2Hue
        w.write_i32(self.color2_saturation); // 8: Color2Saturation
        w.write_i32(self.color2_lightness); // 9: Color2Lightness
        w.write_i32(self.color3_hue); // 10: Color3Hue
        w.write_i32(self.color3_saturation); // 11: Color3Saturation
        w.write_i32(self.color3_lightness); // 12: Color3Lightness
    }

    /// 读取 `NetRef<BuildingPaintColor>.ReadFull`。
    pub fn read_ref_full(r: &mut NetReader<'_>) -> Result<Option<Self>> {
        let (_ver, base) = NetRoot::read_full_header(r, false)?;
        if base.is_null() {
            return Ok(None);
        }
        let color_name = read_net_string(r)?;
        let color1_default = r.read_bool()?;
        let color2_default = r.read_bool()?;
        let color3_default = r.read_bool()?;
        let color1_hue = r.read_i32()?;
        let color1_saturation = r.read_i32()?;
        let color1_lightness = r.read_i32()?;
        let color2_hue = r.read_i32()?;
        let color2_saturation = r.read_i32()?;
        let color2_lightness = r.read_i32()?;
        let color3_hue = r.read_i32()?;
        let color3_saturation = r.read_i32()?;
        let color3_lightness = r.read_i32()?;
        Ok(Some(Self {
            color_name,
            color1_default,
            color2_default,
            color3_default,
            color1_hue,
            color1_saturation,
            color1_lightness,
            color2_hue,
            color2_saturation,
            color2_lightness,
            color3_hue,
            color3_saturation,
            color3_lightness,
        }))
    }
}

/// 建筑子类枚举（对应不同 `.NET FullName` 与追加 `NetFields`）。
#[derive(Debug, Clone, PartialEq, Eq)]
pub enum BuildingKind {
    /// `StardewValley.Buildings.Building`（+0）。
    Generic,
    /// `StardewValley.Buildings.GreenhouseBuilding`（+0）。
    Greenhouse,
    /// `StardewValley.Buildings.ShippingBin`（+0）。
    ShippingBin,
    /// `StardewValley.Buildings.PetBowl`（+2：`watered`, `petId`）。
    PetBowl { watered: bool, pet_id: Guid },
}

impl BuildingKind {
    /// 返回精确的 `.NET FullName`。
    pub const fn type_name(&self) -> &'static str {
        match self {
            Self::Generic => "StardewValley.Buildings.Building",
            Self::Greenhouse => "StardewValley.Buildings.GreenhouseBuilding",
            Self::ShippingBin => "StardewValley.Buildings.ShippingBin",
            Self::PetBowl { .. } => "StardewValley.Buildings.PetBowl",
        }
    }
}

/// 建筑同步状态（`Building` 27 项基类字段 + 子类扩展字段）。
#[derive(Debug, Clone, PartialEq)]
pub struct BuildingState {
    pub id: Guid,
    pub kind: BuildingKind,
    pub non_instanced_indoors_name: Option<String>,
    pub tile_x: i32,
    pub tile_y: i32,
    pub tiles_wide: i32,
    pub tiles_high: i32,
    pub max_occupants: i32,
    pub building_type: String,
    pub human_door: Point,
    pub animal_door: Point,
    pub fade_when_player_is_behind: bool,
    pub paint_color: BuildingPaintColorState,
    pub parent_location_name: Option<String>,
    pub skin_id: Option<String>,
}

impl BuildingState {
    /// 标准农场主农舍（坐标 `(59, 12)`，尺寸 `9x5`，门 `(5, 2)`，关联全局地点 `"FarmHouse"`）。
    pub fn starter_farmhouse() -> Self {
        let mut id = [0u8; 16];
        id[0] = 0x10;
        Self {
            id: Guid(id),
            kind: BuildingKind::Generic,
            non_instanced_indoors_name: Some("FarmHouse".to_string()),
            tile_x: 59,
            tile_y: 12,
            tiles_wide: 9,
            tiles_high: 5,
            max_occupants: 20,
            building_type: "Farmhouse".to_string(),
            human_door: Point { x: 5, y: 2 },
            animal_door: Point { x: -1, y: -1 },
            fade_when_player_is_behind: true,
            paint_color: BuildingPaintColorState::default(),
            parent_location_name: Some("Farm".to_string()),
            skin_id: None,
        }
    }

    /// 标准农场温室（坐标 `(25, 10)`，尺寸 `7x6`，门 `(3, 5)`，关联全局地点 `"Greenhouse"`）。
    pub fn starter_greenhouse() -> Self {
        let mut id = [0u8; 16];
        id[0] = 0x11;
        Self {
            id: Guid(id),
            kind: BuildingKind::Greenhouse,
            non_instanced_indoors_name: Some("Greenhouse".to_string()),
            tile_x: 25,
            tile_y: 10,
            tiles_wide: 7,
            tiles_high: 6,
            max_occupants: 20,
            building_type: "Greenhouse".to_string(),
            human_door: Point { x: 3, y: 5 },
            animal_door: Point { x: -1, y: -1 },
            fade_when_player_is_behind: true,
            paint_color: BuildingPaintColorState::default(),
            parent_location_name: Some("Farm".to_string()),
            skin_id: None,
        }
    }

    /// 标准农场出货箱（坐标 `(71, 14)`，尺寸 `2x1`）。
    pub fn starter_shipping_bin() -> Self {
        let mut id = [0u8; 16];
        id[0] = 0x12;
        Self {
            id: Guid(id),
            kind: BuildingKind::ShippingBin,
            non_instanced_indoors_name: None,
            tile_x: 71,
            tile_y: 14,
            tiles_wide: 2,
            tiles_high: 1,
            max_occupants: 20,
            building_type: "Shipping Bin".to_string(),
            human_door: Point { x: -1, y: -1 },
            animal_door: Point { x: -1, y: -1 },
            fade_when_player_is_behind: true,
            paint_color: BuildingPaintColorState::default(),
            parent_location_name: Some("Farm".to_string()),
            skin_id: None,
        }
    }

    /// 标准农场宠物碗（坐标 `(53, 7)`，尺寸 `2x2`）。
    pub fn starter_pet_bowl() -> Self {
        let mut id = [0u8; 16];
        id[0] = 0x13;
        Self {
            id: Guid(id),
            kind: BuildingKind::PetBowl {
                watered: false,
                pet_id: Guid([0u8; 16]),
            },
            non_instanced_indoors_name: None,
            tile_x: 53,
            tile_y: 7,
            tiles_wide: 2,
            tiles_high: 2,
            max_occupants: 20,
            building_type: "Pet Bowl".to_string(),
            human_door: Point { x: -1, y: -1 },
            animal_door: Point { x: -1, y: -1 },
            fade_when_player_is_behind: false,
            paint_color: BuildingPaintColorState::default(),
            parent_location_name: Some("Farm".to_string()),
            skin_id: None,
        }
    }

    /// 以 `NetRef<Building>.WriteFull` 格式写出完整字段。
    pub fn write_ref_full(&self, w: &mut NetWriter) {
        NetVersion::new().write(w);
        w.write_string(self.kind.type_name());

        // --- Building (27 项精确顺序) ---
        w.write_guid(self.id); // 0: id
        netcode::write_null_net_ref_full(w); // 1: indoors (null)
        write_net_string(w, self.non_instanced_indoors_name.as_deref()); // 2: nonInstancedIndoorsName
        w.write_i32(self.tile_x); // 3: tileX
        w.write_i32(self.tile_y); // 4: tileY
        w.write_i32(self.tiles_wide); // 5: tilesWide
        w.write_i32(self.tiles_high); // 6: tilesHigh
        w.write_i32(self.max_occupants); // 7: maxOccupants
        w.write_i32(0); // 8: currentOccupants
        w.write_i32(0); // 9: daysOfConstructionLeft
        w.write_i32(0); // 10: daysUntilUpgrade
        write_net_string(w, Some(&self.building_type)); // 11: buildingType
        w.write_point(self.human_door); // 12: humanDoor
        w.write_point(self.animal_door); // 13: animalDoor
        w.write_bool(false); // 14: magical
        w.write_bool(self.fade_when_player_is_behind); // 15: fadeWhenPlayerIsBehind
        w.write_bool(false); // 16: animalDoorOpen
        w.write_i64(0); // 17: owner
        w.write_i32(0); // 18: newConstructionTimer
        self.paint_color.write_ref_full(w); // 19: netBuildingPaintColor（必须非 null）
        write_empty_object_list(w, &ARRAY_TOKENS_CHEST); // 20: buildingChests
        w.write_f32(0.0); // 21: animalDoorOpenAmount
        w.write_i32(0); // 22: hayCapacity
        write_net_string(w, self.parent_location_name.as_deref()); // 23: parentLocationName
        write_net_string(w, None); // 24: upgradeName
        write_net_string(w, self.skin_id.as_deref()); // 25: skinId
        write_empty_count(w); // 26: modData

        // --- 子类追加字段 ---
        if let BuildingKind::PetBowl { watered, pet_id } = &self.kind {
            w.write_bool(*watered);
            w.write_guid(*pet_id);
        }
    }

    /// 读取 `NetRef<Building>.ReadFull`。
    pub fn read_ref_full(r: &mut NetReader<'_>) -> Result<Option<Self>> {
        let (_ver, base) = NetRoot::read_full_header(r, false)?;
        let type_name = match base {
            netcode::NetRefBaseValue::TypeName(n) if n.is_empty() => return Ok(None),
            netcode::NetRefBaseValue::TypeName(n) => n,
            other => {
                return Err(WorldError::InvalidStructure(format!(
                    "Building 预期类型名头，实际收到 {other:?}"
                )));
            }
        };

        let id = r.read_guid()?; // 0
        read_expected_null_net_ref(r, "Building.indoors")?; // 1
        let non_instanced_indoors_name = read_net_string(r)?; // 2
        let tile_x = r.read_i32()?; // 3
        let tile_y = r.read_i32()?; // 4
        let tiles_wide = r.read_i32()?; // 5
        let tiles_high = r.read_i32()?; // 6
        let max_occupants = r.read_i32()?; // 7
        let _ = r.read_i32()?; // 8
        let _ = r.read_i32()?; // 9
        let _ = r.read_i32()?; // 10
        let building_type = read_net_string(r)?.unwrap_or_default(); // 11
        let human_door = r.read_point()?; // 12
        let animal_door = r.read_point()?; // 13
        let _ = r.read_bool()?; // 14
        let fade_when_player_is_behind = r.read_bool()?; // 15
        let _ = r.read_bool()?; // 16
        let _ = r.read_i64()?; // 17
        let _ = r.read_i32()?; // 18
        let paint_color = BuildingPaintColorState::read_ref_full(r)?.unwrap_or_default(); // 19
        read_empty_object_list(r, "Building.buildingChests")?; // 20
        let _ = r.read_f32()?; // 21
        let _ = r.read_i32()?; // 22
        let parent_location_name = read_net_string(r)?; // 23
        let _ = read_net_string(r)?; // 24
        let skin_id = read_net_string(r)?; // 25
        read_expected_empty_dict_or_set(r, "Building.modData")?; // 26

        let kind = match type_name.as_str() {
            "StardewValley.Buildings.Building" => BuildingKind::Generic,
            "StardewValley.Buildings.GreenhouseBuilding" => BuildingKind::Greenhouse,
            "StardewValley.Buildings.ShippingBin" => BuildingKind::ShippingBin,
            "StardewValley.Buildings.PetBowl" => BuildingKind::PetBowl {
                watered: r.read_bool()?,
                pet_id: r.read_guid()?,
            },
            other => {
                return Err(WorldError::InvalidStructure(format!(
                    "不支持的 Building 子类: {other}"
                )));
            }
        };

        Ok(Some(Self {
            id,
            kind,
            non_instanced_indoors_name,
            tile_x,
            tile_y,
            tiles_wide,
            tiles_high,
            max_occupants,
            building_type,
            human_door,
            animal_door,
            fade_when_player_is_behind,
            paint_color,
            parent_location_name,
            skin_id,
        }))
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn starter_buildings_roundtrip_zero_remainder() {
        let buildings = [
            BuildingState::starter_farmhouse(),
            BuildingState::starter_greenhouse(),
            BuildingState::starter_shipping_bin(),
            BuildingState::starter_pet_bowl(),
        ];
        for b in buildings {
            let mut w = NetWriter::new();
            b.write_ref_full(&mut w);
            let bytes = w.into_bytes();
            let mut r = NetReader::new(&bytes);
            let decoded = BuildingState::read_ref_full(&mut r).unwrap().unwrap();
            assert_eq!(r.remaining(), 0, "Building {} 残留字节", b.building_type);
            assert_eq!(decoded, b);
        }
    }
}
