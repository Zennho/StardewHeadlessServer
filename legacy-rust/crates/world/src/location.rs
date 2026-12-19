//! `GameLocation`（44 项）及全部核心原版地点子类、`warps`/`doors`/`buildings`/植被/杂物编解码与注册表。

use std::collections::HashMap;

use netcode::{
    read_net_list_full, write_net_list_full, write_null_net_ref_full, Color, Guid, NetClock,
    NetReader, NetRoot, NetVersion, NetWriter, Point, Vector2,
};

use crate::building::BuildingState;
use crate::error::{Result, WorldError};
use crate::item::{BedFurnitureState, ChestState, WorldObjectState};
use crate::terrain::{ResourceClumpState, TerrainFeatureState};
use crate::types::{
    read_empty_object_list, read_expected_empty_dict_or_set, read_expected_null_net_ref,
    read_inventory_ref_full, read_net_audio_full, read_net_farmer_ref_full, read_net_mutex_full,
    read_net_mutex_queue_full, read_net_string, read_rectangle_list_full, read_string_list_full,
    write_empty_count, write_empty_object_list, write_empty_string_list, write_inventory_ref_full,
    write_net_audio_full, write_net_farmer_ref_full, write_net_list_stub_rectangle,
    write_net_mutex_full, write_net_mutex_queue_full, write_net_string, ARRAY_TOKENS_FARM_ANIMAL,
    ARRAY_TOKENS_ITEM, ARRAY_TOKENS_MAP_SEAT, ARRAY_TOKENS_WARP,
};
use crate::world_map_data::{build_location, farm_warps, populate_default_farm_debris, WarpState};

/// 地点子类枚举（对应精确 `.NET FullName` 与追加 `NetFields`）。
#[derive(Debug, Clone, PartialEq, Eq)]
pub enum LocationKind {
    /// 通用 `StardewValley.GameLocation`（44 项）。
    Generic,
    /// `StardewValley.Farm`（44 + 7 = 51 项）。
    Farm {
        grandpa_score: i32,
        greenhouse_unlocked: bool,
        greenhouse_moved: bool,
        farm_cave_ready: bool,
    },
    /// `StardewValley.Locations.FarmHouse`（44 + 4 + 3 = 51 项，含默认冰箱 `Chest`）。
    FarmHouse {
        crib_style: i32,
        synchronized_displayed_level: i32,
        fridge: ChestState,
    },
    /// `StardewValley.Locations.Cabin`（44 + 4 + 3 + 2 = 53 项）。
    Cabin {
        crib_style: i32,
        synchronized_displayed_level: i32,
        fridge: ChestState,
        farmhand_uid: Option<i64>,
    },
    /// `StardewValley.Locations.Town`（+1）。
    Town { days_until_community_upgrade: i32 },
    /// `StardewValley.Locations.Mountain`（+3）。
    Mountain {
        ore_boulder_present: bool,
        railroad_area_blocked: bool,
        landslide: bool,
    },
    /// `StardewValley.Locations.Beach`（+2）。
    Beach { bridge_fixed: bool },
    /// `StardewValley.Locations.Forest`（+5）。
    Forest {
        net_traveling_merchant_day: bool,
        stump_fixed: bool,
    },
    /// `StardewValley.Locations.Railroad`（+4）。
    Railroad {
        has_train_passed: bool,
        witch_statue_gone: bool,
        train_timer: i32,
    },
    /// `StardewValley.Locations.Woods`（+3）。
    Woods {
        added_slimes_today: bool,
        has_unlocked_statue: bool,
    },
    /// `StardewValley.Locations.SeedShop`（继承 `ShopLocation` +2）。
    SeedShop,
    /// `StardewValley.Locations.CommunityCenter`（+16）。
    CommunityCenter {
        warehouse: bool,
        areas_complete: [bool; 6],
        number_of_stars_on_plaque: i32,
        missed_rewards_chest_visible: bool,
    },
    /// 以下 10 个子类均无额外 `NetFields`，仅需精确 `.NET FullName`。
    BusStop,
    FarmCave,
    Mine,
    Desert,
    Sewer,
    AdventureGuild,
    Club,
    BoatTunnel,
    Summit,
    ManorHouse,
}

impl LocationKind {
    /// 返回客户端 `NetRefTypes.ReadType` 所需的精确 `.NET FullName`。
    pub const fn type_name(&self) -> &'static str {
        match self {
            Self::Generic => "StardewValley.GameLocation",
            Self::Farm { .. } => "StardewValley.Farm",
            Self::FarmHouse { .. } => "StardewValley.Locations.FarmHouse",
            Self::Cabin { .. } => "StardewValley.Locations.Cabin",
            Self::Town { .. } => "StardewValley.Locations.Town",
            Self::Mountain { .. } => "StardewValley.Locations.Mountain",
            Self::Beach { .. } => "StardewValley.Locations.Beach",
            Self::Forest { .. } => "StardewValley.Locations.Forest",
            Self::Railroad { .. } => "StardewValley.Locations.Railroad",
            Self::Woods { .. } => "StardewValley.Locations.Woods",
            Self::SeedShop => "StardewValley.Locations.SeedShop",
            Self::CommunityCenter { .. } => "StardewValley.Locations.CommunityCenter",
            Self::BusStop => "StardewValley.Locations.BusStop",
            Self::FarmCave => "StardewValley.Locations.FarmCave",
            Self::Mine => "StardewValley.Locations.Mine",
            Self::Desert => "StardewValley.Locations.Desert",
            Self::Sewer => "StardewValley.Locations.Sewer",
            Self::AdventureGuild => "StardewValley.Locations.AdventureGuild",
            Self::Club => "StardewValley.Locations.Club",
            Self::BoatTunnel => "StardewValley.Locations.BoatTunnel",
            Self::Summit => "StardewValley.Locations.Summit",
            Self::ManorHouse => "StardewValley.Locations.ManorHouse",
        }
    }
}

/// 地点同步状态。
#[derive(Debug, Clone)]
pub struct LocationState {
    pub map_path: String,
    pub unique_name: Option<String>,
    pub name: String,
    pub is_farm: bool,
    pub is_outdoors: bool,
    pub is_structure: bool,
    pub is_always_active: bool,
    pub is_greenhouse: bool,
    pub water_color: Color,
    pub parent_location_name: Option<String>,
    pub warps: Vec<WarpState>,
    pub doors: Vec<(Point, String)>,
    pub net_objects: Vec<(Vector2, WorldObjectState)>,
    pub terrain_features: Vec<(Vector2, TerrainFeatureState)>,
    pub resource_clumps: Vec<(Guid, ResourceClumpState)>,
    pub furniture: Vec<(Guid, BedFurnitureState)>,
    pub buildings: Vec<(Guid, BuildingState)>,
    pub kind: LocationKind,
}

impl LocationState {
    /// 创建标准农场（默认春季种子）。
    pub fn new_farm() -> Self {
        Self::new_farm_for_season(0)
    }

    /// 按指定季节创建标准农场（含 4 栋默认建筑、10 条传送点与确定性初始树木/草丛/杂草/石头/树枝/资源块）。
    pub fn new_farm_for_season(season: i16) -> Self {
        let buildings = vec![
            BuildingState::starter_farmhouse(),
            BuildingState::starter_greenhouse(),
            BuildingState::starter_shipping_bin(),
            BuildingState::starter_pet_bowl(),
        ]
        .into_iter()
        .map(|b| (b.id, b))
        .collect();
        let (net_objects, terrain_features, resource_clumps) =
            populate_default_farm_debris(season, 0x2026_0615);

        Self {
            map_path: "Maps\\Farm".to_string(),
            unique_name: None,
            name: "Farm".to_string(),
            is_farm: true,
            is_outdoors: true,
            is_structure: false,
            is_always_active: true,
            is_greenhouse: false,
            water_color: Color::from_rgba(84, 84, 84, 84), // Color.White * 0.33f
            parent_location_name: None,
            warps: farm_warps(),
            doors: Vec::new(),
            net_objects,
            terrain_features,
            resource_clumps,
            furniture: Vec::new(),
            buildings,
            kind: LocationKind::Farm {
                grandpa_score: 0,
                greenhouse_unlocked: false,
                greenhouse_moved: false,
                farm_cave_ready: false,
            },
        }
    }

    /// 创建主农舍（`FarmHouse`，常驻激活，内置出口传送点、`(9, 8)` 默认单人床与默认冰箱）。
    pub fn new_farm_house() -> Self {
        let mut bed_guid = [0u8; 16];
        bed_guid[0] = 0x01;
        Self {
            map_path: "Maps\\FarmHouse".to_string(),
            unique_name: None,
            name: "FarmHouse".to_string(),
            is_farm: false,
            is_outdoors: false,
            is_structure: false,
            is_always_active: true,
            is_greenhouse: false,
            water_color: Color::from_rgba(84, 84, 84, 84),
            parent_location_name: None,
            warps: vec![WarpState::new(3, 12, "Farm", 64, 15)],
            doors: Vec::new(),
            net_objects: Vec::new(),
            terrain_features: Vec::new(),
            resource_clumps: Vec::new(),
            furniture: vec![(Guid(bed_guid), BedFurnitureState::default())],
            buildings: Vec::new(),
            kind: LocationKind::FarmHouse {
                crib_style: 1,
                synchronized_displayed_level: 0,
                fridge: ChestState::default(),
            },
        }
    }

    /// 创建通用游戏地点。
    pub fn new_generic(name: &str, is_outdoors: bool, is_structure: bool) -> Self {
        Self {
            map_path: format!("Maps\\{name}"),
            unique_name: None,
            name: name.to_string(),
            is_farm: false,
            is_outdoors,
            is_structure,
            is_always_active: false,
            is_greenhouse: false,
            water_color: Color::from_rgba(84, 84, 84, 84),
            parent_location_name: None,
            warps: Vec::new(),
            doors: Vec::new(),
            net_objects: Vec::new(),
            terrain_features: Vec::new(),
            resource_clumps: Vec::new(),
            furniture: Vec::new(),
            buildings: Vec::new(),
            kind: LocationKind::Generic,
        }
    }

    /// 按 `GameLocation` `0..=43` + 子类追加字段顺序写出 Full。
    pub fn write_fields_full(&self, w: &mut NetWriter) {
        // ====== GameLocation (0..=43, 共 44 项) ======
        write_net_string(w, Some(&self.map_path)); // 0: mapPath
        write_net_string(w, self.unique_name.as_deref()); // 1: uniqueName
        write_net_string(w, Some(&self.name)); // 2: name
        w.write_f32(0.0); // 3: lightLevel
        write_empty_count(w); // 4: sharedLights
        w.write_bool(self.is_farm); // 5: isFarm
        w.write_bool(self.is_outdoors); // 6: isOutdoors
        w.write_bool(self.is_structure); // 7: isStructure
        w.write_bool(false); // 8: ignoreDebrisWeather
        w.write_bool(false); // 9: ignoreOutdoorLighting
        w.write_bool(false); // 10: ignoreLights
        w.write_bool(false); // 11: treatAsOutdoors
        // 12: warps (NetObjectList<Warp>)
        let warp_count = self.warps.len();
        let warp_cap = warp_count.max(10);
        write_net_list_full(w, warp_count, warp_cap, &ARRAY_TOKENS_WARP, |wr, i| {
            if let Some(warp) = self.warps.get(i) {
                warp.write_ref_full(wr);
            } else {
                write_null_net_ref_full(wr);
            }
        });
        // 13: doors (NetPointDictionary<string, NetString>)
        w.write_i32(self.doors.len() as i32);
        for (pt, target) in &self.doors {
            w.write_point(*pt);
            NetVersion::new().write(w);
            write_net_string(w, Some(target));
        }
        write_empty_count(w); // 14: interiorDoors
        w.write_color(self.water_color); // 15: waterColor
        // 16: netObjects (NetVector2Dictionary<Object, NetRef<Object>>)
        w.write_i32(self.net_objects.len() as i32);
        for (tile, obj) in &self.net_objects {
            w.write_vector2(*tile);
            NetVersion::new().write(w);
            obj.write_ref_full(w);
        }
        write_empty_count(w); // 17: projectiles
        write_empty_count(w); // 18: largeTerrainFeatures
        // 19: terrainFeatures (NetVector2Dictionary<TerrainFeature, NetRef<TerrainFeature>>)
        w.write_i32(self.terrain_features.len() as i32);
        for (tile, tf) in &self.terrain_features {
            w.write_vector2(*tile);
            NetVersion::new().write(w);
            tf.write_ref_full(w);
        }
        write_empty_count(w); // 20: characters
        write_empty_count(w); // 21: debris
        write_net_audio_full(w); // 22: netAudio.NetFields
        // 23..=25: removeTemporarySpritesWithIDEvent, rumbleAndFadeEvent, damagePlayersEvent (0B)
        write_empty_count(w); // 26: lightGlows
        w.write_point(Point::default()); // 27: fishSplashPoint
        write_net_string(w, None); // 28: fishFrenzyFish
        w.write_point(Point::default()); // 29: orePanPoint
        w.write_bool(self.is_greenhouse); // 30: isGreenhouse
        w.write_i32(0); // 31: miniJukeboxCount
        write_net_string(w, None); // 32: miniJukeboxTrack
        write_net_string(w, None); // 33: randomMiniJukeboxTrack
        // 34: resourceClumps (NetCollection<ResourceClump>)
        w.write_i32(self.resource_clumps.len() as i32);
        for (guid, clump) in &self.resource_clumps {
            w.write_guid(*guid);
            NetVersion::new().write(w);
            clump.write_ref_full(w);
        }
        w.write_bool(self.is_always_active); // 35: isAlwaysActive
        // 36: furniture (NetCollection<Furniture>)
        w.write_i32(self.furniture.len() as i32);
        for (guid, bed) in &self.furniture {
            w.write_guid(*guid);
            NetVersion::new().write(w);
            bed.write_ref_full(w);
        }
        write_net_mutex_queue_full(w); // 37: furnitureToRemove.NetFields
        write_net_string(w, self.parent_location_name.as_deref()); // 38: parentLocationName
        // 39: buildings (NetCollection<Building>)
        w.write_i32(self.buildings.len() as i32);
        for (guid, b) in &self.buildings {
            w.write_guid(*guid);
            NetVersion::new().write(w);
            b.write_ref_full(w);
        }
        write_empty_count(w); // 40: animals
        w.write_i32(0); // 41: piecesOfHay
        write_empty_object_list(w, &ARRAY_TOKENS_MAP_SEAT); // 42: mapSeats
        write_empty_count(w); // 43: modData

        // ====== 子类追加字段 ======
        match &self.kind {
            LocationKind::Generic
            | LocationKind::BusStop
            | LocationKind::FarmCave
            | LocationKind::Mine
            | LocationKind::Desert
            | LocationKind::Sewer
            | LocationKind::AdventureGuild
            | LocationKind::Club
            | LocationKind::BoatTunnel
            | LocationKind::Summit
            | LocationKind::ManorHouse => {}
            LocationKind::Farm {
                grandpa_score,
                greenhouse_unlocked,
                greenhouse_moved,
                farm_cave_ready,
            } => {
                // Farm (+7 项)
                write_inventory_ref_full(w, 0, 10); // 0: sharedShippingBin
                // 1..=2: spawnCrowEvent, lightningStrikeEvent (0B)
                w.write_i32(*grandpa_score); // 3: grandpaScore
                w.write_bool(*greenhouse_unlocked); // 4: greenhouseUnlocked
                w.write_bool(*greenhouse_moved); // 5: greenhouseMoved
                w.write_bool(*farm_cave_ready); // 6: farmCaveReady
            }
            LocationKind::FarmHouse {
                crib_style,
                synchronized_displayed_level,
                fridge,
            } => {
                write_decoratable_fields_full(w);
                fridge.write_ref_full(w); // FarmHouse#0: fridge
                w.write_i32(*crib_style); // FarmHouse#1: cribStyle
                w.write_i32(*synchronized_displayed_level); // FarmHouse#2: synchronizedDisplayedLevel
            }
            LocationKind::Cabin {
                crib_style,
                synchronized_displayed_level,
                fridge,
                farmhand_uid,
            } => {
                write_decoratable_fields_full(w);
                fridge.write_ref_full(w); // FarmHouse#0
                w.write_i32(*crib_style); // FarmHouse#1
                w.write_i32(*synchronized_displayed_level); // FarmHouse#2
                write_net_farmer_ref_full(w, *farmhand_uid); // Cabin#0: farmhandReference.NetFields
                write_net_mutex_full(w, -1); // Cabin#1: inventoryMutex.NetFields
            }
            LocationKind::Town {
                days_until_community_upgrade,
            } => {
                w.write_i32(*days_until_community_upgrade); // 0: daysUntilCommunityUpgrade
            }
            LocationKind::Mountain {
                ore_boulder_present,
                railroad_area_blocked,
                landslide,
            } => {
                w.write_bool(*ore_boulder_present); // 0: oreBoulderPresent
                w.write_bool(*railroad_area_blocked); // 1: railroadAreaBlocked
                w.write_bool(*landslide); // 2: landslide
            }
            LocationKind::Beach { bridge_fixed } => {
                w.write_bool(*bridge_fixed); // 0: bridgeFixed
                write_net_mutex_full(w, -1); // 1: derbyMutex.NetFields
            }
            LocationKind::Forest {
                net_traveling_merchant_day,
                stump_fixed,
            } => {
                write_empty_object_list(w, &ARRAY_TOKENS_FARM_ANIMAL); // 0: marniesLivestock
                write_net_list_stub_rectangle(w); // 1: travelingMerchantBounds
                w.write_bool(*net_traveling_merchant_day); // 2: netTravelingMerchantDay
                w.write_bool(*stump_fixed); // 3: stumpFixed
                write_net_mutex_full(w, -1); // 4: derbyMutex.NetFields
            }
            LocationKind::Railroad {
                has_train_passed,
                witch_statue_gone,
                train_timer,
            } => {
                write_null_net_ref_full(w); // 0: train
                w.write_bool(*has_train_passed); // 1: hasTrainPassed
                w.write_bool(*witch_statue_gone); // 2: witchStatueGone
                w.write_i32(*train_timer); // 3: trainTimer
            }
            LocationKind::Woods {
                added_slimes_today,
                has_unlocked_statue,
            } => {
                w.write_bool(*added_slimes_today); // 0: addedSlimesToday
                w.write_i32(0); // 1: statueAnimationEvent (NetEvent0)
                w.write_bool(*has_unlocked_statue); // 2: hasUnlockedStatue
            }
            LocationKind::SeedShop => {
                write_empty_object_list(w, &ARRAY_TOKENS_ITEM); // 0: itemsFromPlayerToSell
                write_empty_object_list(w, &ARRAY_TOKENS_ITEM); // 1: itemsToStartSellingTomorrow
            }
            LocationKind::CommunityCenter {
                warehouse,
                areas_complete,
                number_of_stars_on_plaque,
                missed_rewards_chest_visible,
            } => {
                w.write_bool(*warehouse); // 0: warehouse
                w.write_i32(6); // 1: areasComplete (NetArray<bool, NetBool>(6))
                for &flag in areas_complete {
                    w.write_bool(flag);
                }
                w.write_i32(*number_of_stars_on_plaque); // 2: numberOfStarsOnPlaque
                w.write_i32(0); // 3: newJunimoNoteCheckEvent (NetEvent0)
                // 4..=5: restoreAreaCutsceneEvent, areaCompleteRewardEvent (NetEvent1, 0B)
                ChestState {
                    player_chest: true,
                    fridge: false,
                    special_chest_type: 0,
                    global_inventory_id: None,
                }
                .write_ref_full(w); // 6: missedRewardsChest
                // 7: showMissedRewardsChestEvent (NetEvent1, 0B)
                w.write_bool(*missed_rewards_chest_visible); // 8: missedRewardsChestVisible
                for _ in 0..7 {
                    write_net_mutex_full(w, -1); // 9..=15: 7 个 bundleMutexes
                }
            }
        }
    }

    /// 读回完整 `GameLocation` 及其子类字段（供严格零残留单元测试）。
    pub fn read_fields_full(r: &mut NetReader<'_>, type_name: &str) -> Result<Self> {
        let map_path = read_net_string(r)?.unwrap_or_default(); // 0
        let unique_name = read_net_string(r)?; // 1
        let name = read_net_string(r)?.unwrap_or_default(); // 2
        let _light_level = r.read_f32()?; // 3
        read_expected_empty_dict_or_set(r, "GameLocation.sharedLights")?; // 4
        let is_farm = r.read_bool()?; // 5
        let is_outdoors = r.read_bool()?; // 6
        let is_structure = r.read_bool()?; // 7
        for _ in 8..=11 {
            let _ = r.read_bool()?;
        }
        // 12: warps
        let mut warps_raw = Vec::new();
        let (warp_count, _, _) = read_net_list_full(r, |rd, _| {
            let parsed = WarpState::read_ref_full(rd)
                .map_err(|e| netcode::NetcodeError::InvalidValue(e.to_string()))?;
            warps_raw.push(parsed);
            Ok(())
        })?;
        warps_raw.truncate(warp_count.max(0) as usize);
        let warps: Vec<WarpState> = warps_raw.into_iter().flatten().collect();

        // 13: doors
        let doors_count = r.read_i32()? as usize;
        let mut doors = Vec::with_capacity(doors_count);
        for _ in 0..doors_count {
            let pt = r.read_point()?;
            let _ver = NetVersion::read(r)?;
            let target = read_net_string(r)?.unwrap_or_default();
            doors.push((pt, target));
        }
        read_expected_empty_dict_or_set(r, "GameLocation.interiorDoors")?; // 14
        let water_color = r.read_color()?; // 15

        // 16: netObjects
        let obj_count = r.read_i32()? as usize;
        let mut net_objects = Vec::with_capacity(obj_count);
        for _ in 0..obj_count {
            let tile = r.read_vector2()?;
            let _ver = NetVersion::read(r)?;
            if let Some(obj) = WorldObjectState::read_ref_full(r)? {
                net_objects.push((tile, obj));
            }
        }
        read_expected_empty_dict_or_set(r, "GameLocation.projectiles")?; // 17
        read_expected_empty_dict_or_set(r, "GameLocation.largeTerrainFeatures")?; // 18

        // 19: terrainFeatures
        let tf_count = r.read_i32()? as usize;
        let mut terrain_features = Vec::with_capacity(tf_count);
        for _ in 0..tf_count {
            let tile = r.read_vector2()?;
            let _ver = NetVersion::read(r)?;
            if let Some(tf) = TerrainFeatureState::read_ref_full(r)? {
                terrain_features.push((tile, tf));
            }
        }
        read_expected_empty_dict_or_set(r, "GameLocation.characters")?; // 20
        read_expected_empty_dict_or_set(r, "GameLocation.debris")?; // 21
        read_net_audio_full(r)?; // 22
        // 23..=25 (0B)
        read_expected_empty_dict_or_set(r, "GameLocation.lightGlows")?; // 26
        let _ = r.read_point()?; // 27
        let _ = read_net_string(r)?; // 28
        let _ = r.read_point()?; // 29
        let is_greenhouse = r.read_bool()?; // 30
        let _ = r.read_i32()?; // 31
        let _ = read_net_string(r)?; // 32
        let _ = read_net_string(r)?; // 33

        // 34: resourceClumps
        let rc_count = r.read_i32()? as usize;
        let mut resource_clumps = Vec::with_capacity(rc_count);
        for _ in 0..rc_count {
            let guid = r.read_guid()?;
            let _ver = NetVersion::read(r)?;
            if let Some(rc) = ResourceClumpState::read_ref_full(r)? {
                resource_clumps.push((guid, rc));
            }
        }
        let is_always_active = r.read_bool()?; // 35

        // 36: furniture
        let furn_count = r.read_i32()? as usize;
        let mut furniture = Vec::with_capacity(furn_count);
        for _ in 0..furn_count {
            let guid = r.read_guid()?;
            let _dict_ver = NetVersion::read(r)?;
            if let Some(bed) = BedFurnitureState::read_ref_full(r)? {
                furniture.push((guid, bed));
            }
        }
        let _ = read_net_mutex_queue_full(r)?; // 37
        let parent_location_name = read_net_string(r)?; // 38

        // 39: buildings
        let bld_count = r.read_i32()? as usize;
        let mut buildings = Vec::with_capacity(bld_count);
        for _ in 0..bld_count {
            let guid = r.read_guid()?;
            let _ver = NetVersion::read(r)?;
            if let Some(b) = BuildingState::read_ref_full(r)? {
                buildings.push((guid, b));
            }
        }
        read_expected_empty_dict_or_set(r, "GameLocation.animals")?; // 40
        let _ = r.read_i32()?; // 41
        read_empty_object_list(r, "GameLocation.mapSeats")?; // 42
        read_expected_empty_dict_or_set(r, "GameLocation.modData")?; // 43

        let kind = match type_name {
            "StardewValley.GameLocation" => LocationKind::Generic,
            "StardewValley.Farm" => {
                read_inventory_ref_full(r)?;
                let grandpa_score = r.read_i32()?;
                let greenhouse_unlocked = r.read_bool()?;
                let greenhouse_moved = r.read_bool()?;
                let farm_cave_ready = r.read_bool()?;
                LocationKind::Farm {
                    grandpa_score,
                    greenhouse_unlocked,
                    greenhouse_moved,
                    farm_cave_ready,
                }
            }
            "StardewValley.Locations.FarmHouse" => {
                read_decoratable_fields_full(r)?;
                let fridge = ChestState::read_ref_full(r)?.unwrap_or_default();
                let crib_style = r.read_i32()?;
                let synchronized_displayed_level = r.read_i32()?;
                LocationKind::FarmHouse {
                    crib_style,
                    synchronized_displayed_level,
                    fridge,
                }
            }
            "StardewValley.Locations.Cabin" => {
                read_decoratable_fields_full(r)?;
                let fridge = ChestState::read_ref_full(r)?.unwrap_or_default();
                let crib_style = r.read_i32()?;
                let synchronized_displayed_level = r.read_i32()?;
                let farmhand_uid = read_net_farmer_ref_full(r)?;
                let _ = read_net_mutex_full(r)?;
                LocationKind::Cabin {
                    crib_style,
                    synchronized_displayed_level,
                    fridge,
                    farmhand_uid,
                }
            }
            "StardewValley.Locations.Town" => LocationKind::Town {
                days_until_community_upgrade: r.read_i32()?,
            },
            "StardewValley.Locations.Mountain" => LocationKind::Mountain {
                ore_boulder_present: r.read_bool()?,
                railroad_area_blocked: r.read_bool()?,
                landslide: r.read_bool()?,
            },
            "StardewValley.Locations.Beach" => {
                let bridge_fixed = r.read_bool()?;
                let _ = read_net_mutex_full(r)?;
                LocationKind::Beach { bridge_fixed }
            }
            "StardewValley.Locations.Forest" => {
                read_empty_object_list(r, "Forest.marniesLivestock")?;
                let _ = read_rectangle_list_full(r)?;
                let net_traveling_merchant_day = r.read_bool()?;
                let stump_fixed = r.read_bool()?;
                let _ = read_net_mutex_full(r)?;
                LocationKind::Forest {
                    net_traveling_merchant_day,
                    stump_fixed,
                }
            }
            "StardewValley.Locations.Railroad" => {
                read_expected_null_net_ref(r, "Railroad.train")?;
                let has_train_passed = r.read_bool()?;
                let witch_statue_gone = r.read_bool()?;
                let train_timer = r.read_i32()?;
                LocationKind::Railroad {
                    has_train_passed,
                    witch_statue_gone,
                    train_timer,
                }
            }
            "StardewValley.Locations.Woods" => {
                let added_slimes_today = r.read_bool()?;
                let _ = r.read_i32()?; // statueAnimationEvent
                let has_unlocked_statue = r.read_bool()?;
                LocationKind::Woods {
                    added_slimes_today,
                    has_unlocked_statue,
                }
            }
            "StardewValley.Locations.SeedShop" => {
                read_empty_object_list(r, "ShopLocation.itemsFromPlayerToSell")?;
                read_empty_object_list(r, "ShopLocation.itemsToStartSellingTomorrow")?;
                LocationKind::SeedShop
            }
            "StardewValley.Locations.CommunityCenter" => {
                let warehouse = r.read_bool()?;
                let areas_len = r.read_i32()?;
                if areas_len != 6 {
                    return Err(WorldError::InvalidStructure(format!(
                        "CommunityCenter.areasComplete 预期长度 6，实际 {areas_len}"
                    )));
                }
                let mut areas_complete = [false; 6];
                for slot in &mut areas_complete {
                    *slot = r.read_bool()?;
                }
                let number_of_stars_on_plaque = r.read_i32()?;
                let _ = r.read_i32()?; // newJunimoNoteCheckEvent
                let _ = ChestState::read_ref_full(r)?; // missedRewardsChest
                let missed_rewards_chest_visible = r.read_bool()?;
                for _ in 0..7 {
                    let _ = read_net_mutex_full(r)?;
                }
                LocationKind::CommunityCenter {
                    warehouse,
                    areas_complete,
                    number_of_stars_on_plaque,
                    missed_rewards_chest_visible,
                }
            }
            "StardewValley.Locations.BusStop" => LocationKind::BusStop,
            "StardewValley.Locations.FarmCave" => LocationKind::FarmCave,
            "StardewValley.Locations.Mine" => LocationKind::Mine,
            "StardewValley.Locations.Desert" => LocationKind::Desert,
            "StardewValley.Locations.Sewer" => LocationKind::Sewer,
            "StardewValley.Locations.AdventureGuild" => LocationKind::AdventureGuild,
            "StardewValley.Locations.Club" => LocationKind::Club,
            "StardewValley.Locations.BoatTunnel" => LocationKind::BoatTunnel,
            "StardewValley.Locations.Summit" => LocationKind::Summit,
            "StardewValley.Locations.ManorHouse" => LocationKind::ManorHouse,
            other => {
                return Err(WorldError::InvalidStructure(format!(
                    "不支持的 GameLocation 子类: {other}"
                )));
            }
        };

        Ok(Self {
            map_path,
            unique_name,
            name,
            is_farm,
            is_outdoors,
            is_structure,
            is_always_active,
            is_greenhouse,
            water_color,
            parent_location_name,
            warps,
            doors,
            net_objects,
            terrain_features,
            resource_clumps,
            furniture,
            buildings,
            kind,
        })
    }

    /// 封装为 `NetRoot<GameLocation>.CreateConnectionPacket`（用于 `msg 3`）。
    pub fn encode_connection_packet(&self, assigned_local_id: u8, clock: &NetClock) -> Vec<u8> {
        let mut w = NetWriter::new();
        w.write_u8(assigned_local_id);
        clock.net_version.write(&mut w);
        NetVersion::new().write(&mut w);
        w.write_string(self.kind.type_name());
        self.write_fields_full(&mut w);
        w.into_bytes()
    }

    /// 从 `CreateConnectionPacket` 解码（供测试使用）。
    pub fn decode_connection_packet(data: &[u8]) -> Result<(u8, Self)> {
        let mut r = NetReader::new(data);
        let local_id = r.read_u8()?;
        let _clock_ver = NetVersion::read(&mut r)?;
        let (_rv, base) = NetRoot::read_full_header(&mut r, false)?;
        let type_name = match base {
            netcode::NetRefBaseValue::TypeName(n) => n,
            _ => "StardewValley.GameLocation".to_string(),
        };
        let state = Self::read_fields_full(&mut r, &type_name)?;
        Ok((local_id, state))
    }
}

/// `DecoratableLocation`（4 项：`appliedWallpaper`, `appliedFloor`, `floorIDs`, `wallpaperIDs`）。
fn write_decoratable_fields_full(w: &mut NetWriter) {
    write_empty_count(w);
    write_empty_count(w);
    write_empty_string_list(w);
    write_empty_string_list(w);
}

fn read_decoratable_fields_full(r: &mut NetReader<'_>) -> Result<()> {
    read_expected_empty_dict_or_set(r, "DecoratableLocation.appliedWallpaper")?;
    read_expected_empty_dict_or_set(r, "DecoratableLocation.appliedFloor")?;
    let _ = read_string_list_full(r)?;
    let _ = read_string_list_full(r)?;
    Ok(())
}

/// 地点注册表：预热 4 张常驻地点（`Farm`, `FarmHouse`, `Greenhouse`, `FarmCave`），并按蓝图懒创建 43 张核心地图。
#[derive(Debug, Default)]
pub struct LocationRegistry {
    locations: HashMap<String, LocationState>,
}

impl LocationRegistry {
    /// 创建并按春季初始化默认注册表。
    pub fn new_default() -> Self {
        Self::new_for_season(0)
    }

    /// 按指定季节创建并预热 4 张常驻激活地点。
    pub fn new_for_season(season: i16) -> Self {
        let mut reg = Self {
            locations: HashMap::new(),
        };
        reg.insert(LocationState::new_farm_for_season(season));
        reg.insert(LocationState::new_farm_house());
        if let Some(gh) = build_location("Greenhouse") {
            reg.insert(gh);
        }
        if let Some(fc) = build_location("FarmCave") {
            reg.insert(fc);
        }
        reg
    }

    /// 注册地点。
    pub fn insert(&mut self, loc: LocationState) {
        let key = loc.unique_name.clone().unwrap_or_else(|| loc.name.clone());
        self.locations.insert(key, loc);
    }

    /// 按名称获取或懒创建标准地点（优先命中 `world_map_data` 蓝图）。
    pub fn get_or_create(&mut self, name: &str, is_structure: bool) -> &LocationState {
        if !self.locations.contains_key(name) {
            let loc = match name {
                "Farm" => LocationState::new_farm(),
                "FarmHouse" => LocationState::new_farm_house(),
                _ => build_location(name)
                    .unwrap_or_else(|| LocationState::new_generic(name, false, is_structure)),
            };
            self.locations.insert(name.to_string(), loc);
        }
        self.locations.get(name).unwrap()
    }

    /// 按名称稳定排序返回全部常驻激活地点列表。
    pub fn always_active_locations(&self) -> Vec<&LocationState> {
        let mut list: Vec<&LocationState> = self
            .locations
            .values()
            .filter(|l| l.is_always_active)
            .collect();
        list.sort_by(|a, b| a.name.cmp(&b.name));
        list
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn assert_roundtrip(loc: &LocationState, clock: &NetClock) -> LocationState {
        let bytes = loc.encode_connection_packet(1, clock);
        let mut r = NetReader::new(&bytes);
        assert_eq!(r.read_u8().unwrap(), 1);
        let _cv = NetVersion::read(&mut r).unwrap();
        let (_rv, base) = NetRoot::read_full_header(&mut r, false).unwrap();
        let tname = match base {
            netcode::NetRefBaseValue::TypeName(n) => n,
            _ => panic!("expected type name"),
        };
        assert_eq!(tname, loc.kind.type_name());
        let parsed = LocationState::read_fields_full(&mut r, &tname).unwrap();
        assert_eq!(r.remaining(), 0, "残留字节非零: {}", loc.name);
        assert_eq!(parsed.name, loc.name);
        assert_eq!(parsed.warps.len(), loc.warps.len(), "warps 数量不一致: {}", loc.name);
        assert_eq!(parsed.doors.len(), loc.doors.len(), "doors 数量不一致: {}", loc.name);
        assert_eq!(parsed.buildings.len(), loc.buildings.len(), "buildings 数量不一致: {}", loc.name);
        parsed
    }

    #[test]
    fn farm_full_payload_roundtrip_and_lz4_size() {
        let clock = NetClock::new();
        let farm = LocationState::new_farm();
        assert_eq!(farm.buildings.len(), 4);
        assert_eq!(farm.warps.len(), 10);
        assert!(!farm.net_objects.is_empty());
        assert!(!farm.terrain_features.is_empty());
        assert_eq!(farm.resource_clumps.len(), 22);

        let parsed = assert_roundtrip(&farm, &clock);
        assert_eq!(parsed.net_objects.len(), farm.net_objects.len());
        assert_eq!(parsed.terrain_features.len(), farm.terrain_features.len());
        assert_eq!(parsed.resource_clumps.len(), farm.resource_clumps.len());

        let wire = protocol::RawGameMessage::new(
            protocol::MessageType::LocationIntroduction,
            protocol::DEFAULT_HOST_FARMER_ID,
            protocol::LocationIntroductionPayload {
                force_current: true,
                location_root_bytes: farm.encode_connection_packet(1, &clock),
            }
            .encode(),
        )
        .encode_for_lidgren();
        assert!(
            wire.len() < 32_768,
            "Farm LZ4 压缩后体积过高: {} B",
            wire.len()
        );
    }

    #[test]
    fn core_locations_and_subclasses_roundtrip_zero_remainder() {
        let clock = NetClock::new();
        let farm_house = LocationState::new_farm_house();
        assert!(farm_house.is_always_active);
        assert_eq!(farm_house.warps.len(), 1);
        assert_roundtrip(&farm_house, &clock);

        let cabin = LocationState {
            map_path: "Maps\\Cabin".into(),
            unique_name: Some("Cabin1".into()),
            name: "Cabin".into(),
            is_farm: false,
            is_outdoors: false,
            is_structure: true,
            is_always_active: false,
            is_greenhouse: false,
            water_color: Color::from_rgba(84, 84, 84, 84),
            parent_location_name: Some("Farm".into()),
            warps: vec![WarpState::new(3, 12, "Farm", 50, 15)],
            doors: Vec::new(),
            net_objects: Vec::new(),
            terrain_features: Vec::new(),
            resource_clumps: Vec::new(),
            furniture: Vec::new(),
            buildings: Vec::new(),
            kind: LocationKind::Cabin {
                crib_style: 1,
                synchronized_displayed_level: 0,
                fridge: ChestState::default(),
                farmhand_uid: Some(1001),
            },
        };
        assert_roundtrip(&cabin, &clock);

        for name in [
            "Greenhouse",
            "FarmCave",
            "BusStop",
            "Town",
            "Forest",
            "Mountain",
            "Beach",
            "Backwoods",
            "Railroad",
            "Desert",
            "Woods",
            "Summit",
            "SeedShop",
            "Saloon",
            "ScienceHouse",
            "Blacksmith",
            "Hospital",
            "AnimalShop",
            "LeahHouse",
            "WizardHouse",
            "JoshHouse",
            "HaleyHouse",
            "SamHouse",
            "Trailer",
            "ManorHouse",
            "ArchaeologyHouse",
            "JojaMart",
            "CommunityCenter",
            "Mine",
            "AdventureGuild",
            "FishShop",
            "ElliottHouse",
            "Sewer",
            "BathHouse_Entry",
            "SandyHouse",
            "Club",
            "Tent",
            "BoatTunnel",
            "Sunroom",
            "HarveyRoom",
            "SebastianRoom",
            "WizardHouseBasement",
            "Tunnel",
        ] {
            let loc = build_location(name).unwrap_or_else(|| panic!("缺少蓝图: {name}"));
            let parsed = assert_roundtrip(&loc, &clock);
            if name == "Town" {
                assert_eq!(parsed.doors.len(), 16);
            }
        }
    }
}
