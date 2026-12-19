//! `Item`（10 项）+ `Object`（32 项）+ `Chest`（20 项）/ `BedFurniture`（+12 项）精确 Full 编码。
//!
//! 覆盖 `FarmHouse.fridge`、`BedFurniture` 及 `GameLocation.netObjects` 中的杂草/石头/树枝。

use netcode::{Color, NetReader, NetVersion, NetWriter, Rectangle, Vector2};

use crate::error::Result;
use crate::types::{
    read_expected_empty_dict_or_set, read_expected_null_net_ref, read_inventory_ref_full,
    read_net_mutex_full, read_net_nullable_enum, read_net_string, write_empty_count,
    write_inventory_ref_full, write_net_mutex_full, write_net_nullable_enum, write_net_string,
};

/// `Chest` 状态（主要用于 `FarmHouse.fridge`）。
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct ChestState {
    pub player_chest: bool,
    pub fridge: bool,
    pub special_chest_type: i16,
    pub global_inventory_id: Option<String>,
}

impl Default for ChestState {
    fn default() -> Self {
        Self {
            player_chest: true,
            fridge: true,
            special_chest_type: 0,
            global_inventory_id: None,
        }
    }
}

impl ChestState {
    /// 以 `NetRef<Chest>.WriteFull` 格式写出完整 62 个字段。
    pub fn write_ref_full(&self, w: &mut NetWriter) {
        NetVersion::new().write(w);
        w.write_string("StardewValley.Objects.Chest");

        // --- Item (10 项) ---
        w.write_i32(0); // 0: specialVariable
        w.write_i32(0); // 1: category
        write_net_string(w, None); // 2: netName
        w.write_i32(130); // 3: parentSheetIndex (Chest = 130)
        w.write_bool(false); // 4: hasbeenInInventory
        write_net_string(w, Some("130")); // 5: itemId
        w.write_i32(1); // 6: stack
        w.write_i32(0); // 7: quality
        w.write_bool(false); // 8: isRecipe
        write_empty_count(w); // 9: modData

        // --- Object (32 项) ---
        w.write_vector2(Vector2::default()); // 0: tileLocation
        w.write_i64(0); // 1: owner
        write_net_string(w, Some("Crafting")); // 2: type
        w.write_bool(true); // 3: canBeSetDown
        w.write_bool(false); // 4: canBeGrabbed
        w.write_bool(false); // 5: isSpawnedObject
        w.write_bool(false); // 6: questItem
        write_net_string(w, None); // 7: questId
        w.write_bool(true); // 8: isOn
        w.write_i32(0); // 9: fragility
        w.write_i32(0); // 10: price
        w.write_i32(-300); // 11: edibility
        w.write_i32(0); // 12: uses
        w.write_bool(true); // 13: bigCraftable
        w.write_bool(true); // 14: setOutdoors
        w.write_bool(true); // 15: setIndoors
        w.write_bool(false); // 16: readyForHarvest
        w.write_bool(false); // 17: showNextIndex
        w.write_bool(false); // 18: flipped
        w.write_bool(false); // 19: isLamp
        netcode::write_null_net_ref_full(w); // 20: heldObject
        netcode::write_null_net_ref_full(w); // 21: lastInputItem
        write_net_string(w, None); // 22: lastOutputRuleId
        w.write_i32(0); // 23: minutesUntilReady (NetIntDelta Full)
        w.write_rectangle(Rectangle::default()); // 24: boundingBox
        write_net_nullable_enum(w, None); // 25: preserve
        write_net_string(w, None); // 26: preservedParentSheetIndex
        write_net_string(w, None); // 27: netDisplayNameFormat
        netcode::write_null_net_ref_full(w); // 28: netLightSource
        write_net_string(w, None); // 29: orderData
        w.write_bool(false); // 30: _destroyOvernight
        write_net_string(w, None); // 31: signText

        // --- Chest (20 项) ---
        w.write_i32(130); // 0: startingLidFrame
        w.write_i32(-1); // 1: frameCounter
        write_inventory_ref_full(w, 0, 10); // 2: netItems
        w.write_color(Color::from_rgba(255, 255, 255, 255)); // 3: tint
        w.write_color(Color::from_rgba(0, 0, 0, 255)); // 4: playerChoiceColor
        w.write_bool(self.player_chest); // 5: playerChest
        w.write_bool(self.fridge); // 6: fridge
        w.write_bool(false); // 7: giftbox
        w.write_i32(0); // 8: giftboxIndex
        w.write_bool(false); // 9: giftboxIsStarterGift
        write_net_mutex_full(w, -1); // 10: mutex.NetFields
        w.write_i32(5); // 11: lidFrameCount
        w.write_i32(0); // 12: bigCraftableSpriteIndex
        w.write_bool(false); // 13: dropContents
        w.write_i32(0); // 14: openChestEvent (NetEvent0)
        w.write_bool(false); // 15: synchronized
        w.write_enum_i16(self.special_chest_type); // 16: specialChestType
        w.write_vector2(Vector2 { x: -1.0, y: -1.0 }); // 17: kickStartTile
        write_empty_count(w); // 18: separateWalletItems
        write_net_string(w, self.global_inventory_id.as_deref()); // 19: globalInventoryId
    }

    /// 读取 `NetRef<Chest>.ReadFull`。
    pub fn read_ref_full(r: &mut NetReader<'_>) -> Result<Option<Self>> {
        let (_ver, base) = netcode::NetRoot::read_full_header(r, false)?;
        if base.is_null() {
            return Ok(None);
        }

        // Item (10)
        let _ = r.read_i32()?;
        let _ = r.read_i32()?;
        let _ = read_net_string(r)?;
        let _ = r.read_i32()?;
        let _ = r.read_bool()?;
        let _ = read_net_string(r)?;
        let _ = r.read_i32()?;
        let _ = r.read_i32()?;
        let _ = r.read_bool()?;
        read_expected_empty_dict_or_set(r, "Item.modData")?;

        // Object (32)
        let _ = r.read_vector2()?;
        let _ = r.read_i64()?;
        let _ = read_net_string(r)?;
        for _ in 0..4 {
            let _ = r.read_bool()?;
        }
        let _ = read_net_string(r)?;
        let _ = r.read_bool()?;
        for _ in 0..4 {
            let _ = r.read_i32()?;
        }
        for _ in 0..7 {
            let _ = r.read_bool()?;
        }
        read_expected_null_net_ref(r, "Object.heldObject")?;
        read_expected_null_net_ref(r, "Object.lastInputItem")?;
        let _ = read_net_string(r)?;
        let _ = r.read_i32()?;
        let _ = r.read_rectangle()?;
        let _ = read_net_nullable_enum(r)?;
        let _ = read_net_string(r)?;
        let _ = read_net_string(r)?;
        read_expected_null_net_ref(r, "Object.netLightSource")?;
        let _ = read_net_string(r)?;
        let _ = r.read_bool()?;
        let _ = read_net_string(r)?;

        // Chest (20)
        let _ = r.read_i32()?;
        let _ = r.read_i32()?;
        read_inventory_ref_full(r)?;
        let _ = r.read_color()?;
        let _ = r.read_color()?;
        let player_chest = r.read_bool()?;
        let fridge = r.read_bool()?;
        let _ = r.read_bool()?;
        let _ = r.read_i32()?;
        let _ = r.read_bool()?;
        let _ = read_net_mutex_full(r)?;
        let _ = r.read_i32()?;
        let _ = r.read_i32()?;
        let _ = r.read_bool()?;
        let _ = r.read_i32()?; // openChestEvent
        let _ = r.read_bool()?;
        let special_chest_type = r.read_enum_i16()?;
        let _ = r.read_vector2()?;
        read_expected_empty_dict_or_set(r, "Chest.separateWalletItems")?;
        let global_inventory_id = read_net_string(r)?;

        Ok(Some(Self {
            player_chest,
            fridge,
            special_chest_type,
            global_inventory_id,
        }))
    }
}

/// `BedFurniture`（`Item 10 + Object 32 + Furniture 10 + BedFurniture 2 = 54` 项）精确 Full 编码。
#[derive(Debug, Clone, PartialEq)]
pub struct BedFurnitureState {
    pub item_id: String,
    pub parent_sheet_index: i32,
    pub tile_location: Vector2,
    pub bed_type: i16, // -1=Any, 0=Single, 1=Double, 2=Child
}

impl Default for BedFurnitureState {
    fn default() -> Self {
        Self {
            item_id: "2048".to_string(),
            parent_sheet_index: 2048,
            tile_location: Vector2 { x: 9.0, y: 8.0 },
            bed_type: 0,
        }
    }
}

impl BedFurnitureState {
    /// 以 `NetRef<Furniture>.WriteFull` 格式写出完整 54 个字段。
    pub fn write_ref_full(&self, w: &mut NetWriter) {
        NetVersion::new().write(w);
        w.write_string("StardewValley.Objects.BedFurniture");

        // --- Item (10 项) ---
        w.write_i32(0); // 0: specialVariable
        w.write_i32(-24); // 1: category (furnitureCategory = -24)
        write_net_string(w, Some("Single Bed")); // 2: netName
        w.write_i32(self.parent_sheet_index); // 3: parentSheetIndex
        w.write_bool(false); // 4: hasbeenInInventory
        write_net_string(w, Some(&self.item_id)); // 5: itemId
        w.write_i32(1); // 6: stack
        w.write_i32(0); // 7: quality
        w.write_bool(false); // 8: isRecipe
        write_empty_count(w); // 9: modData

        let px = self.tile_location.x * 64.0;
        let py = self.tile_location.y * 64.0;
        let bbox = Rectangle {
            x: px as i32,
            y: py as i32,
            width: 128,
            height: 192,
        };
        let src = Rectangle {
            x: 0,
            y: 0,
            width: 32,
            height: 48,
        };

        // --- Object (32 项) ---
        w.write_vector2(self.tile_location); // 0: tileLocation
        w.write_i64(0); // 1: owner
        write_net_string(w, Some("Decor")); // 2: type
        w.write_bool(true); // 3: canBeSetDown
        w.write_bool(false); // 4: canBeGrabbed
        w.write_bool(false); // 5: isSpawnedObject
        w.write_bool(false); // 6: questItem
        write_net_string(w, None); // 7: questId
        w.write_bool(false); // 8: isOn
        w.write_i32(0); // 9: fragility
        w.write_i32(0); // 10: price
        w.write_i32(-300); // 11: edibility
        w.write_i32(0); // 12: uses
        w.write_bool(false); // 13: bigCraftable
        w.write_bool(false); // 14: setOutdoors
        w.write_bool(true); // 15: setIndoors
        w.write_bool(false); // 16: readyForHarvest
        w.write_bool(false); // 17: showNextIndex
        w.write_bool(false); // 18: flipped
        w.write_bool(false); // 19: isLamp
        netcode::write_null_net_ref_full(w); // 20: heldObject
        netcode::write_null_net_ref_full(w); // 21: lastInputItem
        write_net_string(w, None); // 22: lastOutputRuleId
        w.write_i32(0); // 23: minutesUntilReady
        w.write_rectangle(bbox); // 24: boundingBox
        write_net_nullable_enum(w, None); // 25: preserve
        write_net_string(w, None); // 26: preservedParentSheetIndex
        write_net_string(w, None); // 27: netDisplayNameFormat
        netcode::write_null_net_ref_full(w); // 28: netLightSource
        write_net_string(w, None); // 29: orderData
        w.write_bool(false); // 30: _destroyOvernight
        write_net_string(w, None); // 31: signText

        // --- Furniture (10 项) ---
        w.write_i32(15); // 0: furniture_type (Furniture.bed = 15)
        w.write_i32(1); // 1: rotations
        w.write_i32(0); // 2: currentRotation
        w.write_i32(0); // 3: sourceIndexOffset
        w.write_vector2(Vector2 { x: px, y: py }); // 4: drawPosition
        w.write_rectangle(src); // 5: sourceRect
        w.write_rectangle(src); // 6: defaultSourceRect
        w.write_rectangle(bbox); // 7: defaultBoundingBox
        w.write_bool(false); // 8: drawHeldObjectLow
        write_empty_count(w); // 9: sittingFarmers

        // --- BedFurniture (2 项) ---
        w.write_enum_i16(self.bed_type); // 0: _bedType
        write_net_mutex_full(w, -1); // 1: mutex.NetFields
    }

    /// 读取 `NetRef<Furniture>.ReadFull`（`BedFurniture` 54 项）。
    pub fn read_ref_full(r: &mut NetReader<'_>) -> Result<Option<Self>> {
        let (_ver, base) = netcode::NetRoot::read_full_header(r, false)?;
        if base.is_null() {
            return Ok(None);
        }

        // Item (10)
        let _ = r.read_i32()?;
        let _ = r.read_i32()?;
        let _ = read_net_string(r)?;
        let parent_sheet_index = r.read_i32()?;
        let _ = r.read_bool()?;
        let item_id = read_net_string(r)?.unwrap_or_default();
        let _ = r.read_i32()?;
        let _ = r.read_i32()?;
        let _ = r.read_bool()?;
        read_expected_empty_dict_or_set(r, "BedFurniture.Item.modData")?;

        // Object (32)
        let tile_location = r.read_vector2()?;
        let _ = r.read_i64()?;
        let _ = read_net_string(r)?;
        for _ in 0..4 {
            let _ = r.read_bool()?;
        }
        let _ = read_net_string(r)?;
        let _ = r.read_bool()?;
        for _ in 0..4 {
            let _ = r.read_i32()?;
        }
        for _ in 0..7 {
            let _ = r.read_bool()?;
        }
        read_expected_null_net_ref(r, "BedFurniture.heldObject")?;
        read_expected_null_net_ref(r, "BedFurniture.lastInputItem")?;
        let _ = read_net_string(r)?;
        let _ = r.read_i32()?;
        let _ = r.read_rectangle()?;
        let _ = read_net_nullable_enum(r)?;
        let _ = read_net_string(r)?;
        let _ = read_net_string(r)?;
        read_expected_null_net_ref(r, "BedFurniture.netLightSource")?;
        let _ = read_net_string(r)?;
        let _ = r.read_bool()?;
        let _ = read_net_string(r)?;

        // Furniture (10)
        for _ in 0..4 {
            let _ = r.read_i32()?;
        }
        let _ = r.read_vector2()?;
        for _ in 0..3 {
            let _ = r.read_rectangle()?;
        }
        let _ = r.read_bool()?;
        read_expected_empty_dict_or_set(r, "BedFurniture.sittingFarmers")?;

        // BedFurniture (2)
        let bed_type = r.read_enum_i16()?;
        let _ = read_net_mutex_full(r)?;

        Ok(Some(Self {
            item_id,
            parent_sheet_index,
            tile_location,
            bed_type,
        }))
    }
}

impl Eq for BedFurnitureState {}

/// 通用地面物体 `StardewValley.Object`（`Item 10 + Object 32 = 42` 项精确 Full 编码）。
///
/// 主要用于农场初始杂草（`Weeds`）、石头（`Stone`）与树枝（`Twig`）同步。
#[derive(Debug, Clone, PartialEq)]
pub struct WorldObjectState {
    pub item_id: String,
    pub parent_sheet_index: i32,
    pub name: String,
    pub object_type: String,
    pub category: i32,
    pub tile_location: Vector2,
    pub fragility: i32,
    pub flipped: bool,
}

impl Eq for WorldObjectState {}

impl WorldObjectState {
    /// 构造季节杂草（`Category = -999`, `Name = "Weeds"`, `Type = "Litter"`, `fragility = 2`）。
    pub fn weed(tile: Vector2, item_id: &str, flipped: bool) -> Self {
        Self {
            item_id: item_id.to_string(),
            parent_sheet_index: item_id.parse().unwrap_or(674),
            name: "Weeds".to_string(),
            object_type: "Litter".to_string(),
            category: -999,
            tile_location: tile,
            fragility: 2,
            flipped,
        }
    }

    /// 构造可敲碎石头（`Category = -999`, `Name = "Stone"`, `Type = "Litter"`, `fragility = 0`）。
    pub fn stone(tile: Vector2, item_id: &str, flipped: bool) -> Self {
        Self {
            item_id: item_id.to_string(),
            parent_sheet_index: item_id.parse().unwrap_or(343),
            name: "Stone".to_string(),
            object_type: "Litter".to_string(),
            category: -999,
            tile_location: tile,
            fragility: 0,
            flipped,
        }
    }

    /// 构造树枝杂物（`Category = -999`, `Name = "Twig"`, `Type = "Litter"`, `fragility = 2`）。
    pub fn twig(tile: Vector2, item_id: &str, flipped: bool) -> Self {
        Self {
            item_id: item_id.to_string(),
            parent_sheet_index: item_id.parse().unwrap_or(294),
            name: "Twig".to_string(),
            object_type: "Litter".to_string(),
            category: -999,
            tile_location: tile,
            fragility: 2,
            flipped,
        }
    }

    /// 以 `NetRef<Object>.WriteFull` 格式写出完整 42 个字段。
    pub fn write_ref_full(&self, w: &mut NetWriter) {
        NetVersion::new().write(w);
        w.write_string("StardewValley.Object");

        // --- Item (10 项) ---
        w.write_i32(0); // 0: specialVariable
        w.write_i32(self.category); // 1: category (-999 = litter)
        write_net_string(w, Some(&self.name)); // 2: netName
        w.write_i32(self.parent_sheet_index); // 3: parentSheetIndex
        w.write_bool(false); // 4: hasbeenInInventory
        write_net_string(w, Some(&self.item_id)); // 5: itemId
        w.write_i32(1); // 6: stack
        w.write_i32(0); // 7: quality
        w.write_bool(false); // 8: isRecipe
        write_empty_count(w); // 9: modData

        let bbox = Rectangle {
            x: (self.tile_location.x * 64.0) as i32,
            y: (self.tile_location.y * 64.0) as i32,
            width: 64,
            height: 64,
        };

        // --- Object (32 项) ---
        w.write_vector2(self.tile_location); // 0: tileLocation
        w.write_i64(0); // 1: owner
        write_net_string(w, Some(&self.object_type)); // 2: type
        w.write_bool(true); // 3: canBeSetDown
        w.write_bool(true); // 4: canBeGrabbed
        w.write_bool(false); // 5: isSpawnedObject
        w.write_bool(false); // 6: questItem
        write_net_string(w, None); // 7: questId
        w.write_bool(false); // 8: isOn
        w.write_i32(self.fragility); // 9: fragility
        w.write_i32(0); // 10: price
        w.write_i32(-300); // 11: edibility
        w.write_i32(0); // 12: uses
        w.write_bool(false); // 13: bigCraftable
        w.write_bool(true); // 14: setOutdoors
        w.write_bool(true); // 15: setIndoors
        w.write_bool(false); // 16: readyForHarvest
        w.write_bool(false); // 17: showNextIndex
        w.write_bool(self.flipped); // 18: flipped
        w.write_bool(false); // 19: isLamp
        netcode::write_null_net_ref_full(w); // 20: heldObject
        netcode::write_null_net_ref_full(w); // 21: lastInputItem
        write_net_string(w, None); // 22: lastOutputRuleId
        w.write_i32(0); // 23: minutesUntilReady (NetIntDelta Full)
        w.write_rectangle(bbox); // 24: boundingBox
        write_net_nullable_enum(w, None); // 25: preserve
        write_net_string(w, None); // 26: preservedParentSheetIndex
        write_net_string(w, None); // 27: netDisplayNameFormat
        netcode::write_null_net_ref_full(w); // 28: netLightSource
        write_net_string(w, None); // 29: orderData
        w.write_bool(false); // 30: _destroyOvernight
        write_net_string(w, None); // 31: signText
    }

    /// 读取 `NetRef<Object>.ReadFull`（42 项）。
    pub fn read_ref_full(r: &mut NetReader<'_>) -> Result<Option<Self>> {
        let (_ver, base) = netcode::NetRoot::read_full_header(r, false)?;
        if base.is_null() {
            return Ok(None);
        }

        // Item (10 项)
        let _ = r.read_i32()?; // 0: specialVariable
        let category = r.read_i32()?; // 1: category
        let name = read_net_string(r)?.unwrap_or_default(); // 2: netName
        let parent_sheet_index = r.read_i32()?; // 3: parentSheetIndex
        let _ = r.read_bool()?; // 4: hasbeenInInventory
        let item_id = read_net_string(r)?.unwrap_or_default(); // 5: itemId
        let _ = r.read_i32()?; // 6: stack
        let _ = r.read_i32()?; // 7: quality
        let _ = r.read_bool()?; // 8: isRecipe
        read_expected_empty_dict_or_set(r, "WorldObject.Item.modData")?; // 9

        // Object (32 项)
        let tile_location = r.read_vector2()?; // 0
        let _ = r.read_i64()?; // 1
        let object_type = read_net_string(r)?.unwrap_or_default(); // 2
        for _ in 3..=6 {
            let _ = r.read_bool()?;
        }
        let _ = read_net_string(r)?; // 7
        let _ = r.read_bool()?; // 8
        let fragility = r.read_i32()?; // 9
        for _ in 10..=12 {
            let _ = r.read_i32()?;
        }
        for _ in 13..=17 {
            let _ = r.read_bool()?;
        }
        let flipped = r.read_bool()?; // 18
        let _ = r.read_bool()?; // 19
        read_expected_null_net_ref(r, "WorldObject.heldObject")?; // 20
        read_expected_null_net_ref(r, "WorldObject.lastInputItem")?; // 21
        let _ = read_net_string(r)?; // 22
        let _ = r.read_i32()?; // 23
        let _ = r.read_rectangle()?; // 24
        let _ = read_net_nullable_enum(r)?; // 25
        let _ = read_net_string(r)?; // 26
        let _ = read_net_string(r)?; // 27
        read_expected_null_net_ref(r, "WorldObject.netLightSource")?; // 28
        let _ = read_net_string(r)?; // 29
        let _ = r.read_bool()?; // 30
        let _ = read_net_string(r)?; // 31

        Ok(Some(Self {
            item_id,
            parent_sheet_index,
            name,
            object_type,
            category,
            tile_location,
            fragility,
            flipped,
        }))
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn world_object_roundtrip_zero_remainder() {
        let samples = [
            WorldObjectState::weed(Vector2 { x: 15.0, y: 20.0 }, "674", false),
            WorldObjectState::stone(Vector2 { x: 16.0, y: 21.0 }, "343", true),
            WorldObjectState::twig(Vector2 { x: 17.0, y: 22.0 }, "294", false),
        ];
        for obj in samples {
            let mut w = NetWriter::new();
            obj.write_ref_full(&mut w);
            let bytes = w.into_bytes();
            let mut r = NetReader::new(&bytes);
            let decoded = WorldObjectState::read_ref_full(&mut r).unwrap().unwrap();
            assert_eq!(r.remaining(), 0, "WorldObject {:?} 残留字节", obj.name);
            assert_eq!(decoded, obj);
        }
    }
}
