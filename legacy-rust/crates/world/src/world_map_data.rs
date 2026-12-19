//! `Warp`（7 项）精确 Full 编解码、43 张核心地图传送/门蓝图与确定性农场初始地貌生成器。

use std::collections::HashSet;

use netcode::{Guid, NetReader, NetRoot, NetVersion, NetWriter, Point, Vector2};

use crate::error::Result;
use crate::item::WorldObjectState;
use crate::location::{LocationKind, LocationState};
use crate::terrain::{GrassState, ResourceClumpState, TerrainFeatureState, TreeState};
use crate::types::{read_net_string, write_net_string};

/// `StardewValley.Warp`（精确 7 项 `NetFields` 顺序）。
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct WarpState {
    pub x: i32,
    pub y: i32,
    pub target_x: i32,
    pub target_y: i32,
    pub target_name: String,
    pub flip_farmer: bool,
    pub npc_only: bool,
}

impl WarpState {
    /// 构造普通玩家传送点。
    pub fn new(x: i32, y: i32, target_name: impl Into<String>, target_x: i32, target_y: i32) -> Self {
        Self {
            x,
            y,
            target_x,
            target_y,
            target_name: target_name.into(),
            flip_farmer: false,
            npc_only: false,
        }
    }

    /// 构造仅限 NPC 使用的传送点（对应地图 `NPCWarp` 属性）。
    pub fn npc_only(
        x: i32,
        y: i32,
        target_name: impl Into<String>,
        target_x: i32,
        target_y: i32,
    ) -> Self {
        Self {
            x,
            y,
            target_x,
            target_y,
            target_name: target_name.into(),
            flip_farmer: false,
            npc_only: true,
        }
    }

    /// 以 `NetRef<Warp>.WriteFull` 格式写出完整 7 项。
    pub fn write_ref_full(&self, w: &mut NetWriter) {
        NetVersion::new().write(w);
        w.write_string("StardewValley.Warp");
        w.write_i32(self.x); // 0: x
        w.write_i32(self.y); // 1: y
        w.write_i32(self.target_x); // 2: targetX
        w.write_i32(self.target_y); // 3: targetY
        write_net_string(w, Some(&self.target_name)); // 4: targetName
        w.write_bool(self.flip_farmer); // 5: flipFarmer
        w.write_bool(self.npc_only); // 6: npcOnly
    }

    /// 读取 `NetRef<Warp>.ReadFull`。
    pub fn read_ref_full(r: &mut NetReader<'_>) -> Result<Option<Self>> {
        let (_ver, base) = NetRoot::read_full_header(r, false)?;
        if base.is_null() {
            return Ok(None);
        }
        Ok(Some(Self {
            x: r.read_i32()?,
            y: r.read_i32()?,
            target_x: r.read_i32()?,
            target_y: r.read_i32()?,
            target_name: read_net_string(r)?.unwrap_or_default(),
            flip_farmer: r.read_bool()?,
            npc_only: r.read_bool()?,
        }))
    }
}

/// 标准农场 10 条边界/入口传送点。
pub fn farm_warps() -> Vec<WarpState> {
    vec![
        WarpState::new(80, 15, "BusStop", 11, 23),
        WarpState::new(80, 18, "BusStop", 11, 24),
        WarpState::new(80, 16, "BusStop", 11, 23),
        WarpState::new(80, 17, "BusStop", 11, 23),
        WarpState::new(40, 65, "Forest", 68, 0),
        WarpState::new(41, 65, "Forest", 68, 0),
        WarpState::new(42, 65, "Forest", 68, 0),
        WarpState::new(40, -1, "Backwoods", 14, 39),
        WarpState::new(41, -1, "Backwoods", 14, 39),
        WarpState::new(34, 5, "FarmCave", 8, 11),
    ]
}

fn push_warps_x_range(
    out: &mut Vec<WarpState>,
    xs: std::ops::RangeInclusive<i32>,
    y: i32,
    target: &str,
    tx: i32,
    ty: i32,
) {
    for x in xs {
        out.push(WarpState::new(x, y, target, tx, ty));
    }
}

fn push_warps_y_range(
    out: &mut Vec<WarpState>,
    x: i32,
    ys: std::ops::RangeInclusive<i32>,
    target: &str,
    tx: i32,
    ty: i32,
) {
    for y in ys {
        out.push(WarpState::new(x, y, target, tx, ty));
    }
}

fn door(x: i32, y: i32, target: &str) -> (Point, String) {
    (Point { x, y }, target.to_string())
}

/// 根据 1.6.15 实测核验的蓝图构造 43 张核心地图（除 `Farm`/`FarmHouse` 外按需调用）。
pub fn build_location(name: &str) -> Option<LocationState> {
    let mut warps = Vec::new();
    let mut doors = Vec::new();
    let mut map_path = format!("Maps\\{name}");
    let mut is_outdoors = false;
    let mut is_always_active = false;
    let mut is_greenhouse = false;
    let kind;

    match name {
        "Greenhouse" => {
            is_always_active = true;
            is_greenhouse = true;
            warps.push(WarpState::new(10, 24, "Farm", 28, 16));
            kind = LocationKind::Generic;
        }
        "FarmCave" => {
            is_always_active = true;
            warps.push(WarpState::new(8, 12, "Farm", 34, 6));
            kind = LocationKind::FarmCave;
        }
        "BusStop" => {
            is_outdoors = true;
            push_warps_y_range(&mut warps, 44, 22..=25, "Town", 0, 54);
            push_warps_y_range(&mut warps, 65, 22..=25, "Town", 0, 54);
            push_warps_y_range(&mut warps, 9, 22..=25, "Farm", 79, 17);
            push_warps_y_range(&mut warps, -1, 22..=26, "Farm", 79, 17);
            push_warps_y_range(&mut warps, 11, 6..=9, "Backwoods", 49, 30);
            warps.push(WarpState::npc_only(22, 8, "Desert", 18, 27));
            kind = LocationKind::BusStop;
        }
        "Town" => {
            is_outdoors = true;
            push_warps_y_range(&mut warps, -1, 53..=54, "BusStop", 42, 23);
            warps.push(WarpState::new(-1, 55, "BusStop", 42, 24));
            push_warps_x_range(&mut warps, 79..=83, -1, "Mountain", 15, 40);
            push_warps_y_range(&mut warps, -1, 89..=92, "Forest", 118, 25);
            warps.push(WarpState::new(-1, 93, "Forest", 118, 26));
            push_warps_x_range(&mut warps, 53..=55, 110, "Beach", 38, 0);
            warps.push(WarpState::new(90, -1, "Mountain", 57, 40));
            warps.push(WarpState::new(98, -1, "Mountain", 85, 40));
            warps.push(WarpState::new(94, 110, "Beach", 67, 0));
            doors = vec![
                door(10, 85, "SamHouse"),
                door(20, 88, "HaleyHouse"),
                door(36, 55, "Hospital"),
                door(43, 56, "SeedShop"),
                door(44, 56, "SeedShop"),
                door(45, 70, "Saloon"),
                door(52, 19, "CommunityCenter"),
                door(53, 19, "CommunityCenter"),
                door(57, 63, "JoshHouse"),
                door(58, 85, "ManorHouse"),
                door(59, 85, "ManorHouse"),
                door(72, 68, "Trailer"),
                door(94, 81, "Blacksmith"),
                door(95, 50, "JojaMart"),
                door(96, 50, "JojaMart"),
                door(101, 89, "ArchaeologyHouse"),
            ];
            kind = LocationKind::Town {
                days_until_community_upgrade: 0,
            };
        }
        "Forest" => {
            is_outdoors = true;
            push_warps_y_range(&mut warps, 120, 24..=27, "Town", 0, 90);
            push_warps_x_range(&mut warps, 67..=72, -1, "Farm", 41, 64);
            push_warps_y_range(&mut warps, -1, 6..=7, "Woods", 59, 15);
            doors = vec![
                door(5, 26, "WizardHouse"),
                door(90, 15, "AnimalShop"),
                door(104, 32, "LeahHouse"),
            ];
            kind = LocationKind::Forest {
                net_traveling_merchant_day: false,
                stump_fixed: false,
            };
        }
        "Mountain" => {
            is_outdoors = true;
            warps.push(WarpState::new(29, 6, "Tent", 2, 5));
            push_warps_x_range(&mut warps, 14..=16, 41, "Town", 81, 0);
            warps.push(WarpState::new(54, 4, "Mine", 18, 13));
            push_warps_x_range(&mut warps, 9..=10, -1, "Railroad", 29, 59);
            push_warps_y_range(&mut warps, -1, 12..=14, "Backwoods", 49, 14);
            warps.push(WarpState::new(103, 15, "Mine", 67, 17));
            warps.push(WarpState::new(57, 41, "Town", 90, 0));
            warps.push(WarpState::new(85, 41, "Town", 98, 0));
            // 严格对齐 GameLocation.updateDoors：跳过 (8, 20)
            doors = vec![door(12, 25, "ScienceHouse"), door(76, 8, "AdventureGuild")];
            kind = LocationKind::Mountain {
                ore_boulder_present: true,
                railroad_area_blocked: true,
                landslide: true,
            };
        }
        "Beach" => {
            is_outdoors = true;
            push_warps_x_range(&mut warps, 38..=40, -1, "Town", 54, 108);
            warps.push(WarpState::new(67, -1, "Town", 94, 109));
            doors = vec![door(30, 33, "FishShop"), door(49, 10, "ElliottHouse")];
            kind = LocationKind::Beach {
                bridge_fixed: false,
            };
        }
        "Backwoods" => {
            is_outdoors = true;
            push_warps_y_range(&mut warps, 50, 10..=17, "Mountain", 0, 13);
            push_warps_x_range(&mut warps, 13..=15, 40, "Farm", 40, 0);
            push_warps_y_range(&mut warps, 50, 28..=32, "BusStop", 14, 8);
            push_warps_y_range(&mut warps, 22, 29..=32, "Tunnel", 39, 9);
            kind = LocationKind::Generic;
        }
        "Railroad" => {
            is_outdoors = true;
            push_warps_x_range(&mut warps, 27..=30, 62, "Mountain", 9, 0);
            push_warps_x_range(&mut warps, 32..=34, -1, "Summit", 10, 29);
            warps.push(WarpState::new(54, 33, "WitchWarpCave", 4, 9));
            doors = vec![door(10, 56, "BathHouse_Entry")];
            kind = LocationKind::Railroad {
                has_train_passed: false,
                witch_statue_gone: false,
                train_timer: 0,
            };
        }
        "Desert" => {
            is_outdoors = true;
            warps.push(WarpState::new(8, 5, "SkullCave", 7, 8));
            warps.push(WarpState::npc_only(18, 26, "BusStop", 22, 10));
            doors = vec![door(6, 51, "SandyHouse")];
            kind = LocationKind::Desert;
        }
        "Woods" => {
            is_outdoors = true;
            push_warps_y_range(&mut warps, 60, 15..=16, "Forest", 0, 7);
            kind = LocationKind::Woods {
                added_slimes_today: false,
                has_unlocked_statue: false,
            };
        }
        "Summit" => {
            is_outdoors = true;
            push_warps_x_range(&mut warps, 3..=18, 30, "Railroad", 33, 0);
            kind = LocationKind::Summit;
        }
        "SeedShop" => {
            warps.push(WarpState::new(6, 30, "Town", 43, 57));
            doors = vec![door(32, 3, "Sunroom")];
            kind = LocationKind::SeedShop;
        }
        "Saloon" => {
            warps.push(WarpState::new(14, 25, "Town", 45, 71));
            kind = LocationKind::Generic;
        }
        "ScienceHouse" => {
            warps.push(WarpState::new(6, 25, "Mountain", 12, 26));
            warps.push(WarpState::new(3, 9, "Mountain", 8, 21));
            warps.push(WarpState::new(12, 23, "SebastianRoom", 1, 1));
            warps.push(WarpState::new(13, 23, "SebastianRoom", 1, 1));
            kind = LocationKind::Generic;
        }
        "Blacksmith" => {
            warps.push(WarpState::new(5, 20, "Town", 94, 82));
            kind = LocationKind::Generic;
        }
        "Hospital" => {
            warps.push(WarpState::new(10, 20, "Town", 36, 56));
            warps.push(WarpState::new(9, 1, "HarveyRoom", 6, 12));
            warps.push(WarpState::new(10, 1, "HarveyRoom", 6, 12));
            kind = LocationKind::Generic;
        }
        "AnimalShop" => {
            warps.push(WarpState::new(13, 20, "Forest", 90, 16));
            kind = LocationKind::Generic;
        }
        "LeahHouse" => {
            warps.push(WarpState::new(7, 10, "Forest", 104, 33));
            kind = LocationKind::Generic;
        }
        "WizardHouse" => {
            warps.push(WarpState::new(8, 25, "Forest", 5, 27));
            kind = LocationKind::Generic;
        }
        "JoshHouse" => {
            warps.push(WarpState::new(9, 25, "Town", 57, 64));
            kind = LocationKind::Generic;
        }
        "HaleyHouse" => {
            warps.push(WarpState::new(2, 25, "Town", 20, 89));
            kind = LocationKind::Generic;
        }
        "SamHouse" => {
            warps.push(WarpState::new(4, 24, "Town", 10, 86));
            kind = LocationKind::Generic;
        }
        "Trailer" => {
            warps.push(WarpState::new(12, 10, "Town", 72, 69));
            kind = LocationKind::Generic;
        }
        "ManorHouse" => {
            warps.push(WarpState::new(4, 12, "Town", 58, 86));
            warps.push(WarpState::new(5, 12, "Town", 59, 86));
            kind = LocationKind::ManorHouse;
        }
        "ArchaeologyHouse" => {
            warps.push(WarpState::new(3, 15, "Town", 101, 90));
            kind = LocationKind::Generic;
        }
        "JojaMart" => {
            warps.push(WarpState::new(13, 30, "Town", 95, 51));
            warps.push(WarpState::new(14, 30, "Town", 96, 51));
            kind = LocationKind::Generic;
        }
        "CommunityCenter" => {
            map_path = "Maps\\CommunityCenter_Ruins".to_string();
            warps.push(WarpState::new(32, 24, "Town", 52, 21));
            warps.push(WarpState::new(33, 24, "Town", 53, 21));
            kind = LocationKind::CommunityCenter {
                warehouse: false,
                areas_complete: [false; 6],
                number_of_stars_on_plaque: 0,
                missed_rewards_chest_visible: false,
            };
        }
        "Mine" => {
            warps.push(WarpState::new(18, 14, "Mountain", 54, 5));
            warps.push(WarpState::new(67, 18, "Mountain", 103, 17));
            kind = LocationKind::Mine;
        }
        "AdventureGuild" => {
            warps.push(WarpState::new(6, 20, "Mountain", 76, 9));
            kind = LocationKind::AdventureGuild;
        }
        "FishShop" => {
            warps.push(WarpState::new(5, 10, "Beach", 30, 34));
            doors = vec![door(4, 3, "BoatTunnel")];
            kind = LocationKind::Generic;
        }
        "ElliottHouse" => {
            warps.push(WarpState::new(3, 10, "Beach", 49, 11));
            kind = LocationKind::Generic;
        }
        "Sewer" => {
            warps.push(WarpState::new(3, 49, "Forest", 94, 100));
            warps.push(WarpState::new(3, 18, "BugLand", 15, 53));
            kind = LocationKind::Sewer;
        }
        "BathHouse_Entry" => {
            warps.push(WarpState::new(5, 10, "Railroad", 10, 57));
            doors = vec![
                door(2, 3, "BathHouse_WomensLocker"),
                door(7, 3, "BathHouse_MensLocker"),
            ];
            kind = LocationKind::Generic;
        }
        "SandyHouse" => {
            warps.push(WarpState::new(4, 10, "Desert", 6, 52));
            warps.push(WarpState::new(17, 1, "Club", 8, 13));
            kind = LocationKind::Generic;
        }
        "Club" => {
            warps.push(WarpState::new(8, 14, "SandyHouse", 17, 2));
            kind = LocationKind::Club;
        }
        "Tent" => {
            warps.push(WarpState::new(2, 6, "Mountain", 29, 7));
            kind = LocationKind::Generic;
        }
        "BoatTunnel" => {
            warps.push(WarpState::new(6, 13, "FishShop", 4, 4));
            kind = LocationKind::BoatTunnel;
        }
        "Sunroom" => {
            warps.push(WarpState::new(5, 14, "SeedShop", 32, 4));
            kind = LocationKind::Generic;
        }
        "HarveyRoom" => {
            warps.push(WarpState::new(6, 13, "Hospital", 10, 2));
            kind = LocationKind::Generic;
        }
        "SebastianRoom" => {
            warps.push(WarpState::new(1, 0, "ScienceHouse", 12, 21));
            kind = LocationKind::Generic;
        }
        "WizardHouseBasement" => {
            doors = vec![door(4, 3, "WizardHouse")];
            kind = LocationKind::Generic;
        }
        "Tunnel" => {
            push_warps_y_range(&mut warps, 40, 7..=12, "Backwoods", 23, 30);
            kind = LocationKind::Generic;
        }
        _ => return None,
    }

    let mut loc = LocationState::new_generic(name, is_outdoors, false);
    loc.map_path = map_path;
    loc.is_always_active = is_always_active;
    loc.is_greenhouse = is_greenhouse;
    loc.warps = warps;
    loc.doors = doors;
    loc.kind = kind;
    Some(loc)
}

/// 判定标准农场瓦片 `(x, y)` 是否允许生成初始植物、杂物或资源块。
pub fn is_valid_farm_spawn_tile(x: i32, y: i32) -> bool {
    if !(6..=72).contains(&x) || !(10..=58).contains(&y) {
        return false;
    }
    // 西侧山崖缩进与右下角山崖
    if x < 10 && (20..=36).contains(&y) {
        return false;
    }
    if x >= 66 && y >= 54 {
        return false;
    }
    // 默认建筑占地与门前广场
    if x >= 56 && y <= 20 {
        return false;
    }
    if (50..=60).contains(&x) && y <= 14 {
        return false;
    }
    if (23..=34).contains(&x) && y <= 19 {
        return false;
    }
    if x <= 14 && y <= 14 {
        return false;
    }
    if (32..=38).contains(&x) && y <= 12 {
        return false;
    }
    // 北/南出口通道
    if (38..=44).contains(&x) && y <= 16 {
        return false;
    }
    if (38..=44).contains(&x) && y >= 56 {
        return false;
    }
    // 东侧小水塘与南侧大水塘（含岸边 1 格缓冲）
    if x >= 68 && (26..=36).contains(&y) {
        return false;
    }
    if (28..=49).contains(&x) && (46..=60).contains(&y) {
        return false;
    }
    true
}

/// SplitMix64 确定性伪随机数生成器。
struct SplitMix64(u64);

impl SplitMix64 {
    fn next_u64(&mut self) -> u64 {
        self.0 = self.0.wrapping_add(0x9E37_79B9_7F4A_7C15);
        let mut z = self.0;
        z = (z ^ (z >> 30)).wrapping_mul(0xBF58_476D_1CE4_E5B9);
        z = (z ^ (z >> 27)).wrapping_mul(0x94D0_49BB_1331_11EB);
        z ^ (z >> 31)
    }

    fn range(&mut self, lo: i32, hi_inclusive: i32) -> i32 {
        let span = (hi_inclusive - lo + 1) as u64;
        lo + (self.next_u64() % span) as i32
    }

    fn chance(&mut self, num: u64, den: u64) -> bool {
        (self.next_u64() % den) < num
    }
}

/// 生成标准农场的确定性初始树木、草丛、杂草、石头、树枝与 2x2 资源块。
#[allow(clippy::type_complexity)]
pub fn populate_default_farm_debris(
    season: i16,
    seed: u64,
) -> (
    Vec<(Vector2, WorldObjectState)>,
    Vec<(Vector2, TerrainFeatureState)>,
    Vec<(Guid, ResourceClumpState)>,
) {
    let mut rng = SplitMix64(seed);
    let mut occupied: HashSet<(i32, i32)> = HashSet::new();
    let mut tree_tiles: HashSet<(i32, i32)> = HashSet::new();

    let mut objects = Vec::new();
    let mut features = Vec::new();
    let mut clumps = Vec::new();

    // 1. 放置 2x2 资源块（10 个树桩、8 块巨石、4 根空心木头）
    let mut clump_idx: u8 = 0;
    for (sheet_idx, target_count) in [(600, 10usize), (672, 8usize), (602, 4usize)] {
        let mut placed = 0;
        let mut attempts = 0;
        while placed < target_count && attempts < 2000 {
            attempts += 1;
            let x = rng.range(6, 71);
            let y = rng.range(10, 57);
            let footprint = [(x, y), (x + 1, y), (x, y + 1), (x + 1, y + 1)];
            if footprint
                .iter()
                .all(|&(fx, fy)| is_valid_farm_spawn_tile(fx, fy) && !occupied.contains(&(fx, fy)))
            {
                for p in footprint {
                    occupied.insert(p);
                }
                clump_idx = clump_idx.wrapping_add(1);
                let mut g = [0u8; 16];
                g[0] = 0x20;
                g[1] = clump_idx;
                clumps.push((
                    Guid(g),
                    ResourceClumpState::new_2x2(
                        sheet_idx,
                        Vector2 {
                            x: x as f32,
                            y: y as f32,
                        },
                    ),
                ));
                placed += 1;
            }
        }
    }

    // 2. 放置约 85 棵野生树木（保证周围 1 格无其他树，80% 成年、20% 幼树）
    let mut trees_placed = 0;
    let mut attempts = 0;
    while trees_placed < 85 && attempts < 5000 {
        attempts += 1;
        let x = rng.range(6, 72);
        let y = rng.range(10, 58);
        if !is_valid_farm_spawn_tile(x, y) || occupied.contains(&(x, y)) {
            continue;
        }
        let mut near_tree = false;
        'outer: for dx in -1..=1 {
            for dy in -1..=1 {
                if tree_tiles.contains(&(x + dx, y + dy)) {
                    near_tree = true;
                    break 'outer;
                }
            }
        }
        if near_tree {
            continue;
        }
        occupied.insert((x, y));
        tree_tiles.insert((x, y));
        let tree_type = match rng.range(1, 3) {
            1 => "1",
            2 => "2",
            _ => "3",
        };
        let stage = if rng.chance(4, 5) {
            5
        } else {
            rng.range(2, 3)
        };
        let flipped = rng.chance(1, 2);
        features.push((
            Vector2 {
                x: x as f32,
                y: y as f32,
            },
            TerrainFeatureState::Tree(TreeState::new(tree_type, stage, flipped)),
        ));
        trees_placed += 1;
    }

    // 3. 以 20 个簇心向外扩散放置约 130 簇草丛
    let mut grass_placed = 0;
    let mut cluster_attempts = 0;
    while grass_placed < 130 && cluster_attempts < 80 {
        cluster_attempts += 1;
        let cx = rng.range(10, 68);
        let cy = rng.range(14, 54);
        let per_cluster = rng.range(5, 9);
        for _ in 0..per_cluster {
            if grass_placed >= 130 {
                break;
            }
            let gx = cx + rng.range(-3, 3);
            let gy = cy + rng.range(-3, 3);
            if is_valid_farm_spawn_tile(gx, gy) && !occupied.contains(&(gx, gy)) {
                occupied.insert((gx, gy));
                let weeds = rng.range(3, 4);
                features.push((
                    Vector2 {
                        x: gx as f32,
                        y: gy as f32,
                    },
                    TerrainFeatureState::Grass(GrassState::seasonal(season, weeds)),
                ));
                grass_placed += 1;
            }
        }
    }

    // 4. 放置季节杂草（冬季跳过）、石头与树枝
    let weed_target = if season == 3 { 0 } else { 140 };
    let weed_ids: [&str; 3] = match season {
        1 => ["785", "676", "677"],
        2 => ["786", "678", "679"],
        _ => ["784", "674", "675"],
    };
    for (target_count, kind) in [(weed_target, 0u8), (95usize, 1u8), (60usize, 2u8)] {
        let mut placed = 0;
        let mut tries = 0;
        while placed < target_count && tries < 6000 {
            tries += 1;
            let x = rng.range(6, 72);
            let y = rng.range(10, 58);
            if !is_valid_farm_spawn_tile(x, y) || occupied.contains(&(x, y)) {
                continue;
            }
            occupied.insert((x, y));
            let tile = Vector2 {
                x: x as f32,
                y: y as f32,
            };
            let flipped = rng.chance(1, 2);
            let obj = match kind {
                0 => {
                    let id = weed_ids[rng.range(0, 2) as usize];
                    WorldObjectState::weed(tile, id, flipped)
                }
                1 => {
                    let id = if rng.chance(1, 2) { "343" } else { "450" };
                    WorldObjectState::stone(tile, id, flipped)
                }
                _ => {
                    let id = if rng.chance(1, 2) { "294" } else { "295" };
                    WorldObjectState::twig(tile, id, flipped)
                }
            };
            objects.push((tile, obj));
            placed += 1;
        }
    }

    (objects, features, clumps)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn warp_roundtrip_zero_remainder() {
        for warp in [
            WarpState::new(80, 15, "BusStop", 11, 23),
            WarpState::npc_only(22, 8, "Desert", 18, 27),
        ] {
            let mut w = NetWriter::new();
            warp.write_ref_full(&mut w);
            let bytes = w.into_bytes();
            let mut r = NetReader::new(&bytes);
            let decoded = WarpState::read_ref_full(&mut r).unwrap().unwrap();
            assert_eq!(r.remaining(), 0);
            assert_eq!(decoded, warp);
        }
    }

    #[test]
    fn farm_debris_stays_inside_valid_tiles() {
        let (objects, features, clumps) = populate_default_farm_debris(0, 0x2026_0615);
        assert_eq!(clumps.len(), 22);
        assert!(!objects.is_empty());
        assert!(!features.is_empty());
        for (tile, _) in &objects {
            assert!(
                is_valid_farm_spawn_tile(tile.x as i32, tile.y as i32),
                "物体越界: {tile:?}"
            );
        }
        for (tile, _) in &features {
            assert!(
                is_valid_farm_spawn_tile(tile.x as i32, tile.y as i32),
                "植被越界: {tile:?}"
            );
        }
        for (_, rc) in &clumps {
            let bx = rc.tile.x as i32;
            let by = rc.tile.y as i32;
            for dx in 0..2 {
                for dy in 0..2 {
                    assert!(
                        is_valid_farm_spawn_tile(bx + dx, by + dy),
                        "资源块越界: ({}, {})",
                        bx + dx,
                        by + dy
                    );
                }
            }
        }
    }
}
