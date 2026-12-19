//! `NetWorldState`（56 项 `NetFields` 精确顺序 Full 编解码）。

use std::collections::HashMap;

use netcode::{NetClock, NetReader, NetRoot, NetVersion, NetWriter};

use crate::error::{Result, WorldError};
use crate::types::{
    read_expected_empty_dict_or_set, read_expected_null_net_ref, read_net_string,
    write_empty_count, write_net_string, LocationWeatherState,
};

/// 《星露谷物语》1.6.15 全局世界状态（`StardewValley.Network.NetWorldState`）。
#[derive(Debug, Clone)]
pub struct NetWorldStateData {
    pub unique_id_for_this_game: i64,
    pub server_privacy: i16,
    pub which_farm: i32,
    pub which_mod_farm: Option<String>,
    pub shuffle_mine_chests: i16,
    pub mines_difficulty: i32,
    pub skull_caves_difficulty: i32,
    pub highest_player_limit: i32,
    pub current_player_limit: i32,
    pub year: i32,
    pub season: i16,
    pub day_of_month: i32,
    pub time_of_day: i32,
    pub days_played: i32,
    pub visits_until_y1_guarantee: i32,
    pub is_paused: bool,
    pub is_time_paused: bool,
    pub location_weather: HashMap<String, LocationWeatherState>,
    pub is_raining: bool,
    pub is_snowing: bool,
    pub is_lightning: bool,
    pub is_debris_weather: bool,
    pub weather_for_tomorrow: Option<String>,
    pub raccoon_bundles: [bool; 2],
    pub season_of_current_raccoon_bundle: i32,
    pub parrot_platforms_unlocked: bool,
    pub goblin_removed: bool,
    pub submarine_locked: bool,
    pub lowest_mine_level: i32,
    pub lowest_mine_level_for_order: i32,
    pub lost_books_found: i32,
    pub golden_walnuts: i32,
    pub golden_walnuts_found: i32,
    pub golden_coconut_cracked: bool,
    pub mini_shipping_bins_obtained: i32,
    pub perfection_waivers: i32,
    pub times_fed_raccoons: i32,
    pub treasure_totems_used: i32,
    pub activated_golden_parrot: bool,
    pub days_played_when_last_raccoon_bundle_was_finished: i32,
    pub can_drive_yourself_today: bool,
    pub golden_clocks_turned_off: bool,
}

impl Default for NetWorldStateData {
    fn default() -> Self {
        let mut weather = HashMap::new();
        weather.insert("Default".to_string(), LocationWeatherState::default());
        Self {
            unique_id_for_this_game: 123_456_789,
            server_privacy: 1, // FriendsOnly / LAN
            which_farm: 0,     // Standard Farm
            which_mod_farm: Some(String::new()),
            shuffle_mine_chests: 0,
            mines_difficulty: 0,
            skull_caves_difficulty: 0,
            highest_player_limit: 8,
            current_player_limit: 8,
            year: 1,
            season: 0, // Spring
            day_of_month: 1,
            time_of_day: 600,
            days_played: 1,
            visits_until_y1_guarantee: -1,
            is_paused: false,
            is_time_paused: false,
            location_weather: weather,
            is_raining: false,
            is_snowing: false,
            is_lightning: false,
            is_debris_weather: false,
            weather_for_tomorrow: Some("Sun".to_string()),
            raccoon_bundles: [false, false],
            season_of_current_raccoon_bundle: 0,
            parrot_platforms_unlocked: false,
            goblin_removed: false,
            submarine_locked: false,
            lowest_mine_level: 0,
            lowest_mine_level_for_order: 0,
            lost_books_found: 0,
            golden_walnuts: 0,
            golden_walnuts_found: 0,
            golden_coconut_cracked: false,
            mini_shipping_bins_obtained: 0,
            perfection_waivers: 0,
            times_fed_raccoons: 0,
            treasure_totems_used: 0,
            activated_golden_parrot: false,
            days_played_when_last_raccoon_bundle_was_finished: 0,
            can_drive_yourself_today: false,
            golden_clocks_turned_off: false,
        }
    }
}

impl NetWorldStateData {
    /// 按 0..=55 精确顺序写出 56 个 `NetFields`（不含外层 `NetRoot` 头）。
    pub fn write_fields_full(&self, w: &mut NetWriter) {
        w.write_i64(self.unique_id_for_this_game); // 0: uniqueIDForThisGame
        w.write_enum_i16(self.server_privacy); // 1: serverPrivacy
        w.write_i32(self.which_farm); // 2: whichFarm
        write_net_string(w, self.which_mod_farm.as_deref()); // 3: whichModFarm
        w.write_enum_i16(self.shuffle_mine_chests); // 4: shuffleMineChests
        w.write_i32(self.mines_difficulty); // 5: minesDifficulty
        w.write_i32(self.skull_caves_difficulty); // 6: skullCavesDifficulty
        w.write_i32(self.highest_player_limit); // 7: highestPlayerLimit
        w.write_i32(self.current_player_limit); // 8: currentPlayerLimit
        w.write_i32(self.year); // 9: year
        w.write_enum_i16(self.season); // 10: season
        w.write_i32(self.day_of_month); // 11: dayOfMonth
        w.write_i32(self.time_of_day); // 12: timeOfDay
        w.write_i32(self.days_played); // 13: daysPlayed
        w.write_i32(self.visits_until_y1_guarantee); // 14: visitsUntilY1Guarantee
        w.write_bool(self.is_paused); // 15: isPaused
        w.write_bool(self.is_time_paused); // 16: isTimePaused

        // 17: locationWeather (NetStringDictionary<LocationWeather, NetRef<LocationWeather>>)
        w.write_i32(self.location_weather.len() as i32);
        for (loc_key, weather) in &self.location_weather {
            w.write_string(loc_key);
            NetVersion::new().write(w);
            weather.write_ref_full(w);
        }

        w.write_bool(self.is_raining); // 18: isRaining
        w.write_bool(self.is_snowing); // 19: isSnowing
        w.write_bool(self.is_lightning); // 20: isLightning
        w.write_bool(self.is_debris_weather); // 21: isDebrisWeather
        write_net_string(w, self.weather_for_tomorrow.as_deref()); // 22: weatherForTomorrow
        write_empty_count(w); // 23: bundles (NetBundles)
        write_empty_count(w); // 24: bundleRewards
        write_empty_count(w); // 25: netBundleData

        // 26: raccoonBundles (NetArray<bool, NetBool> 长度固定 2)
        w.write_i32(2);
        w.write_bool(self.raccoon_bundles[0]);
        w.write_bool(self.raccoon_bundles[1]);

        w.write_i32(self.season_of_current_raccoon_bundle); // 27: seasonOfCurrentRacconBundle
        w.write_bool(self.parrot_platforms_unlocked); // 28: parrotPlatformsUnlocked
        w.write_bool(self.goblin_removed); // 29: goblinRemoved
        w.write_bool(self.submarine_locked); // 30: submarineLocked
        w.write_i32(self.lowest_mine_level); // 31: lowestMineLevel
        w.write_i32(self.lowest_mine_level_for_order); // 32: lowestMineLevelForOrder
        write_empty_count(w); // 33: museumPieces
        w.write_i32(self.lost_books_found); // 34: lostBooksFound (NetIntDelta)
        w.write_i32(self.golden_walnuts); // 35: goldenWalnuts (NetIntDelta)
        w.write_i32(self.golden_walnuts_found); // 36: goldenWalnutsFound (NetIntDelta)
        w.write_bool(self.golden_coconut_cracked); // 37: goldenCoconutCracked
        write_empty_count(w); // 38: foundBuriedNuts
        w.write_i32(self.mini_shipping_bins_obtained); // 39: miniShippingBinsObtained (NetIntDelta)
        w.write_i32(self.perfection_waivers); // 40: perfectionWaivers (NetIntDelta)
        w.write_i32(self.times_fed_raccoons); // 41: timesFedRaccoons (NetIntDelta)
        w.write_i32(self.treasure_totems_used); // 42: treasureTotemsUsed (NetIntDelta)
        write_empty_count(w); // 43: farmhandData
        write_empty_count(w); // 44: locationsWithBuildings
        write_empty_count(w); // 45: builders
        write_empty_count(w); // 46: activePassiveFestivals
        write_empty_count(w); // 47: worldStateIDs
        write_empty_count(w); // 48: islandVisitors
        write_empty_count(w); // 49: checkedGarbage
        netcode::write_null_net_ref_full(w); // 50: dishOfTheDay
        netcode::write_null_net_ref_full(w); // 51: netQuestOfTheDay
        w.write_bool(self.activated_golden_parrot); // 52: activatedGoldenParrot
        w.write_i32(self.days_played_when_last_raccoon_bundle_was_finished); // 53
        w.write_bool(self.can_drive_yourself_today); // 54: canDriveYourselfToday
        w.write_bool(self.golden_clocks_turned_off); // 55: goldenClocksTurnedOff
    }

    /// 按 0..=55 精确顺序读回 56 个 `NetFields`。
    pub fn read_fields_full(r: &mut NetReader<'_>) -> Result<Self> {
        let unique_id_for_this_game = r.read_i64()?;
        let server_privacy = r.read_enum_i16()?;
        let which_farm = r.read_i32()?;
        let which_mod_farm = read_net_string(r)?;
        let shuffle_mine_chests = r.read_enum_i16()?;
        let mines_difficulty = r.read_i32()?;
        let skull_caves_difficulty = r.read_i32()?;
        let highest_player_limit = r.read_i32()?;
        let current_player_limit = r.read_i32()?;
        let year = r.read_i32()?;
        let season = r.read_enum_i16()?;
        let day_of_month = r.read_i32()?;
        let time_of_day = r.read_i32()?;
        let days_played = r.read_i32()?;
        let visits_until_y1_guarantee = r.read_i32()?;
        let is_paused = r.read_bool()?;
        let is_time_paused = r.read_bool()?;

        let w_count = r.read_i32()? as usize;
        let mut location_weather = HashMap::with_capacity(w_count);
        for _ in 0..w_count {
            let key = r.read_string()?;
            let _ver = NetVersion::read(r)?;
            if let Some(lw) = LocationWeatherState::read_ref_full(r)? {
                location_weather.insert(key, lw);
            }
        }

        let is_raining = r.read_bool()?;
        let is_snowing = r.read_bool()?;
        let is_lightning = r.read_bool()?;
        let is_debris_weather = r.read_bool()?;
        let weather_for_tomorrow = read_net_string(r)?;
        read_expected_empty_dict_or_set(r, "NetWorldState.bundles")?;
        read_expected_empty_dict_or_set(r, "NetWorldState.bundleRewards")?;
        read_expected_empty_dict_or_set(r, "NetWorldState.netBundleData")?;

        let rb_len = r.read_i32()?;
        if rb_len != 2 {
            return Err(WorldError::InvalidStructure(format!(
                "raccoonBundles 长度应为 2，实际 {rb_len}"
            )));
        }
        let raccoon_bundles = [r.read_bool()?, r.read_bool()?];

        let season_of_current_raccoon_bundle = r.read_i32()?;
        let parrot_platforms_unlocked = r.read_bool()?;
        let goblin_removed = r.read_bool()?;
        let submarine_locked = r.read_bool()?;
        let lowest_mine_level = r.read_i32()?;
        let lowest_mine_level_for_order = r.read_i32()?;
        read_expected_empty_dict_or_set(r, "NetWorldState.museumPieces")?;
        let lost_books_found = r.read_i32()?;
        let golden_walnuts = r.read_i32()?;
        let golden_walnuts_found = r.read_i32()?;
        let golden_coconut_cracked = r.read_bool()?;
        read_expected_empty_dict_or_set(r, "NetWorldState.foundBuriedNuts")?;
        let mini_shipping_bins_obtained = r.read_i32()?;
        let perfection_waivers = r.read_i32()?;
        let times_fed_raccoons = r.read_i32()?;
        let treasure_totems_used = r.read_i32()?;
        read_expected_empty_dict_or_set(r, "NetWorldState.farmhandData")?;
        read_expected_empty_dict_or_set(r, "NetWorldState.locationsWithBuildings")?;
        read_expected_empty_dict_or_set(r, "NetWorldState.builders")?;
        read_expected_empty_dict_or_set(r, "NetWorldState.activePassiveFestivals")?;
        read_expected_empty_dict_or_set(r, "NetWorldState.worldStateIDs")?;
        read_expected_empty_dict_or_set(r, "NetWorldState.islandVisitors")?;
        read_expected_empty_dict_or_set(r, "NetWorldState.checkedGarbage")?;
        read_expected_null_net_ref(r, "NetWorldState.dishOfTheDay")?;
        read_expected_null_net_ref(r, "NetWorldState.netQuestOfTheDay")?;
        let activated_golden_parrot = r.read_bool()?;
        let days_played_when_last_raccoon_bundle_was_finished = r.read_i32()?;
        let can_drive_yourself_today = r.read_bool()?;
        let golden_clocks_turned_off = r.read_bool()?;

        Ok(Self {
            unique_id_for_this_game,
            server_privacy,
            which_farm,
            which_mod_farm,
            shuffle_mine_chests,
            mines_difficulty,
            skull_caves_difficulty,
            highest_player_limit,
            current_player_limit,
            year,
            season,
            day_of_month,
            time_of_day,
            days_played,
            visits_until_y1_guarantee,
            is_paused,
            is_time_paused,
            location_weather,
            is_raining,
            is_snowing,
            is_lightning,
            is_debris_weather,
            weather_for_tomorrow,
            raccoon_bundles,
            season_of_current_raccoon_bundle,
            parrot_platforms_unlocked,
            goblin_removed,
            submarine_locked,
            lowest_mine_level,
            lowest_mine_level_for_order,
            lost_books_found,
            golden_walnuts,
            golden_walnuts_found,
            golden_coconut_cracked,
            mini_shipping_bins_obtained,
            perfection_waivers,
            times_fed_raccoons,
            treasure_totems_used,
            activated_golden_parrot,
            days_played_when_last_raccoon_bundle_was_finished,
            can_drive_yourself_today,
            golden_clocks_turned_off,
        })
    }

    /// 封装为 `NetRoot<NetWorldState>.CreateConnectionPacket`（用于 `msg 1`）。
    pub fn encode_connection_packet(&self, assigned_local_id: u8, clock: &NetClock) -> Vec<u8> {
        let mut w = NetWriter::new();
        w.write_u8(assigned_local_id);
        clock.net_version.write(&mut w);
        NetVersion::new().write(&mut w); // reassigned
        w.write_string("StardewValley.Network.NetWorldState");
        self.write_fields_full(&mut w);
        w.into_bytes()
    }

    /// 推进 10 分钟游戏时间（`600 -> 610 -> ... -> 2600`），返回是否刚刚触及或处于 `2600` 晕倒线。
    pub fn advance_ten_minutes(&mut self) -> bool {
        if self.time_of_day >= 2600 {
            return true;
        }
        self.time_of_day += 10;
        if self.time_of_day % 100 >= 60 {
            self.time_of_day = (self.time_of_day / 100 + 1) * 100;
        }
        self.time_of_day >= 2600
    }

    /// 推进至下一天早上 `06:00`（自动处理 28 日换季与跨年）。
    pub fn advance_new_day(&mut self) {
        self.day_of_month += 1;
        self.days_played += 1;
        if self.day_of_month > 28 {
            self.day_of_month = 1;
            self.season += 1;
            if self.season > 3 {
                self.season = 0;
                self.year += 1;
            }
        }
        self.time_of_day = 600;
    }

    /// 编码精确 56-bit `NetWorldState` Delta 包（用于 `msg 12 worldDelta`）。
    pub fn encode_delta_packet(&self, clock: &NetClock, mask: WorldDeltaMask) -> Vec<u8> {
        let mut bits = vec![false; 56];
        if mask.date {
            bits[9] = true; // year
            bits[10] = true; // season
            bits[11] = true; // dayOfMonth
            bits[13] = true; // daysPlayed
        }
        if mask.time_of_day {
            bits[12] = true;
        }
        if mask.is_paused {
            bits[15] = true;
        }
        if mask.is_time_paused {
            bits[16] = true;
        }
        if mask.weather {
            bits[18] = true;
            bits[19] = true;
            bits[20] = true;
            bits[21] = true;
            bits[22] = true;
        }

        let mut w = NetWriter::new();
        clock.net_version.write(&mut w);
        w.write_u8(0); // RefDeltaType::ChildDelta
        w.write_skippable(|bw| {
            bw.write_bit_array(&bits);
            if bits[9] {
                bw.write_i32(self.year);
            }
            if bits[10] {
                bw.write_enum_i16(self.season);
            }
            if bits[11] {
                bw.write_i32(self.day_of_month);
            }
            if bits[12] {
                bw.write_i32(self.time_of_day);
            }
            if bits[13] {
                bw.write_i32(self.days_played);
            }
            if bits[15] {
                bw.write_bool(self.is_paused);
            }
            if bits[16] {
                bw.write_bool(self.is_time_paused);
            }
            if bits[18] {
                bw.write_bool(self.is_raining);
            }
            if bits[19] {
                bw.write_bool(self.is_snowing);
            }
            if bits[20] {
                bw.write_bool(self.is_lightning);
            }
            if bits[21] {
                bw.write_bool(self.is_debris_weather);
            }
            if bits[22] {
                write_net_string(bw, self.weather_for_tomorrow.as_deref());
            }
        });
        w.into_bytes()
    }

    /// 应用 `msg 12 (worldDelta)` 中本服务端建模的核心字段（供单元测试校验）。
    pub fn apply_delta_packet(&mut self, data: &[u8]) -> Result<()> {
        let mut r = NetReader::new(data);
        let _ver = NetVersion::read(&mut r)?;
        let op = r.read_u8()?;
        if op != 0 {
            return Err(WorldError::InvalidStructure(format!(
                "预期 worldDelta ChildDelta(0)，实际 {op}"
            )));
        }
        let block = r.read_skippable_bytes()?;
        let mut sub = NetReader::new(&block);
        let bits = sub.read_bit_array()?;
        if bits.len() != 56 {
            return Err(WorldError::InvalidStructure(format!(
                "NetWorldState 位图长度应为 56，实际 {}",
                bits.len()
            )));
        }
        for (i, &dirty) in bits.iter().enumerate() {
            if !dirty {
                continue;
            }
            match i {
                9 => self.year = sub.read_i32()?,
                10 => self.season = sub.read_enum_i16()?,
                11 => self.day_of_month = sub.read_i32()?,
                12 => self.time_of_day = sub.read_i32()?,
                13 => self.days_played = sub.read_i32()?,
                15 => self.is_paused = sub.read_bool()?,
                16 => self.is_time_paused = sub.read_bool()?,
                18 => self.is_raining = sub.read_bool()?,
                19 => self.is_snowing = sub.read_bool()?,
                20 => self.is_lightning = sub.read_bool()?,
                21 => self.is_debris_weather = sub.read_bool()?,
                22 => self.weather_for_tomorrow = read_net_string(&mut sub)?,
                _ => {
                    return Err(WorldError::InvalidStructure(format!(
                        "暂不支持解析 worldDelta 脏字段下标 {i}"
                    )));
                }
            }
        }
        Ok(())
    }

    /// 从 `CreateConnectionPacket` 字节解码。
    pub fn decode_connection_packet(data: &[u8]) -> Result<(u8, Self)> {
        let mut r = NetReader::new(data);
        let local_id = r.read_u8()?;
        let _clock_ver = NetVersion::read(&mut r)?;
        let (_reassigned, _base) = NetRoot::read_full_header(&mut r, false)?;
        let state = Self::read_fields_full(&mut r)?;
        Ok((local_id, state))
    }
}

/// 指定单次 `msg 12 (worldDelta)` 广播要同步的字段分组掩码。
#[derive(Debug, Clone, Copy, Default, PartialEq, Eq)]
pub struct WorldDeltaMask {
    pub date: bool,
    pub time_of_day: bool,
    pub is_paused: bool,
    pub is_time_paused: bool,
    pub weather: bool,
}

impl WorldDeltaMask {
    pub const TIME: Self = Self {
        date: false,
        time_of_day: true,
        is_paused: false,
        is_time_paused: false,
        weather: false,
    };

    pub const PAUSE: Self = Self {
        date: false,
        time_of_day: false,
        is_paused: true,
        is_time_paused: false,
        weather: false,
    };

    pub const NEW_DAY: Self = Self {
        date: true,
        time_of_day: true,
        is_paused: false,
        is_time_paused: false,
        weather: false,
    };
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn world_delta_and_calendar_rollover() {
        let mut ws = NetWorldStateData::default();
        assert!(!ws.advance_ten_minutes());
        assert_eq!(ws.time_of_day, 610);
        ws.time_of_day = 650;
        ws.advance_ten_minutes();
        assert_eq!(ws.time_of_day, 700);
        ws.time_of_day = 2550;
        assert!(ws.advance_ten_minutes());
        assert_eq!(ws.time_of_day, 2600);

        ws.season = 3;
        ws.day_of_month = 28;
        ws.advance_new_day();
        assert_eq!((ws.year, ws.season, ws.day_of_month, ws.time_of_day), (2, 0, 1, 600));

        let mut clock = NetClock::new();
        clock.tick();
        ws.is_paused = true;
        let delta = ws.encode_delta_packet(
            &clock,
            WorldDeltaMask {
                date: true,
                time_of_day: true,
                is_paused: true,
                is_time_paused: false,
                weather: true,
            },
        );
        let mut peer = NetWorldStateData::default();
        peer.apply_delta_packet(&delta).unwrap();
        assert_eq!(peer.year, 2);
        assert_eq!(peer.season, 0);
        assert_eq!(peer.day_of_month, 1);
        assert_eq!(peer.time_of_day, 600);
        assert!(peer.is_paused);
    }

    #[test]
    fn world_state_56_fields_roundtrip_zero_remainder() {
        let ws = NetWorldStateData::default();
        let clock = NetClock::new();
        let bytes = ws.encode_connection_packet(1, &clock);
        let mut r = NetReader::new(&bytes);
        assert_eq!(r.read_u8().unwrap(), 1);
        let _cv = NetVersion::read(&mut r).unwrap();
        let (_rv, base) = NetRoot::read_full_header(&mut r, false).unwrap();
        assert_eq!(
            base,
            netcode::NetRefBaseValue::TypeName("StardewValley.Network.NetWorldState".into())
        );
        let parsed = NetWorldStateData::read_fields_full(&mut r).unwrap();
        assert_eq!(r.remaining(), 0);
        assert_eq!(parsed.year, ws.year);
        assert_eq!(parsed.time_of_day, ws.time_of_day);
        assert_eq!(parsed.location_weather["Default"].weather, "Sun");
    }
}
