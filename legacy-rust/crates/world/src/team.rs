//! `FarmerTeam`（77 项 `NetFields` 精确顺序 Full 编解码）。

use netcode::{NetClock, NetReader, NetVersion, NetWriter};

use crate::error::Result;
use crate::types::{
    read_empty_farmer_collection_full, read_empty_object_list, read_empty_player_status_list_full,
    read_empty_shop_stock_full, read_expected_empty_dict_or_set, read_net_leaderboards_full,
    read_net_mutex_full, read_net_witnessed_lock_full, read_string_list_full,
    write_empty_count, write_empty_farmer_collection_full, write_empty_object_list,
    write_empty_player_status_list_full, write_empty_shop_stock_full, write_empty_string_list,
    write_net_leaderboards_full, write_net_mutex_full, write_net_witnessed_lock_full,
    ARRAY_TOKENS_MOVIE_INVITATION, ARRAY_TOKENS_SPECIAL_ORDER,
};

/// 团队共享状态（`StardewValley.FarmerTeam`）。
#[derive(Debug, Clone)]
pub struct FarmerTeamState {
    pub money: i32,
    pub total_money_earned: i32,
    pub use_separate_wallets: bool,
    pub sleep_announce_mode: i16,
    pub theater_build_date: i64,
    pub queen_of_sauce_rerun_week: i32,
    pub last_day_queen_of_sauce_rerun_updated: i32,
    pub shared_daily_luck: f64,
    pub spawn_monsters_at_night: bool,
    pub use_legacy_random: bool,
    pub allow_chat_cheats: bool,
    pub has_dedicated_host: bool,
    pub farmhands_can_move_buildings: i16,
    pub new_lost_and_found_items: bool,
    pub toggle_mine_shrine_overnight: bool,
    pub mine_shrine_activated: bool,
    pub toggle_skull_shrine_overnight: bool,
    pub skull_shrine_activated: bool,
    pub farm_perfect: bool,
    pub calico_egg_skull_cavern_rating: i32,
    pub highest_calico_egg_rating_today: i32,
}

impl Default for FarmerTeamState {
    fn default() -> Self {
        Self {
            money: 500,
            total_money_earned: 500,
            use_separate_wallets: false,
            sleep_announce_mode: 0,
            theater_build_date: -1,
            queen_of_sauce_rerun_week: 1,
            last_day_queen_of_sauce_rerun_updated: 0,
            shared_daily_luck: 0.0,
            spawn_monsters_at_night: false,
            use_legacy_random: false,
            allow_chat_cheats: false,
            has_dedicated_host: false,
            farmhands_can_move_buildings: 0, // OwnedBuildings
            new_lost_and_found_items: false,
            toggle_mine_shrine_overnight: false,
            mine_shrine_activated: false,
            toggle_skull_shrine_overnight: false,
            skull_shrine_activated: false,
            farm_perfect: false,
            calico_egg_skull_cavern_rating: 0,
            highest_calico_egg_rating_today: 0,
        }
    }
}

impl FarmerTeamState {
    /// 按 `0..=76` 精确顺序写出 77 个 `NetFields`。
    pub fn write_fields_full(&self, w: &mut NetWriter) {
        w.write_i32(self.money); // 0: money (NetIntDelta)
        w.write_i32(self.total_money_earned); // 1: totalMoneyEarned (NetIntDelta)
        write_empty_count(w); // 2: proposals
        write_empty_count(w); // 3: luauIngredients
        write_empty_count(w); // 4: grangeDisplay
        write_net_mutex_full(w, -1); // 5: grangeMutex.NetFields
        // 6: festivalPropRemovalEvent (NetEvent1Field Full = 0B)
        write_empty_count(w); // 7: friendshipData
        write_net_witnessed_lock_full(w, false); // 8: demolishLock.NetFields
        write_net_mutex_full(w, -1); // 9: buildLock.NetFields
        write_empty_object_list(w, &ARRAY_TOKENS_MOVIE_INVITATION); // 10: movieInvitations
        write_net_mutex_full(w, -1); // 11: movieMutex.NetFields
        // 12..=15: 4 个 NetEvent1Field Full = 0B
        // requestMovieEndEvent, endMovieEvent, requestSpouseSleepEvent, requestNPCGoHome
        w.write_bool(self.use_separate_wallets); // 16: useSeparateWallets
        write_empty_count(w); // 17: individualMoney
        write_empty_farmer_collection_full(w); // 18: announcedSleepingFarmers.NetFields
        w.write_enum_i16(self.sleep_announce_mode); // 19: sleepAnnounceMode
        w.write_i64(self.theater_build_date); // 20: theaterBuildDate
        // 21..=23: buildingConstructedEvent, buildingMovedEvent, buildingDemolishedEvent (NetEventBinary = 0B)
        w.write_i32(self.queen_of_sauce_rerun_week); // 24: queenOfSauceRerunWeek
        w.write_i32(self.last_day_queen_of_sauce_rerun_updated); // 25: lastDayQueenOfSauceRerunUpdated
        write_empty_count(w); // 26: broadcastedMail
        write_empty_count(w); // 27: constructedBuildings
        w.write_f64(self.shared_daily_luck); // 28: sharedDailyLuck
        w.write_bool(self.spawn_monsters_at_night); // 29: spawnMonstersAtNight
        w.write_bool(self.use_legacy_random); // 30: useLegacyRandom
        w.write_bool(self.allow_chat_cheats); // 31: allowChatCheats
        w.write_bool(self.has_dedicated_host); // 32: hasDedicatedHost
        write_net_leaderboards_full(w, 10); // 33: junimoKartScores.NetFields
        write_empty_count(w); // 34: cellarAssignments
        write_empty_shop_stock_full(w); // 35: synchronizedShopStock.NetFields
        write_empty_player_status_list_full(w); // 36: junimoKartStatus.NetFields
        write_empty_player_status_list_full(w); // 37: endOfNightStatus.NetFields
        write_empty_player_status_list_full(w); // 38: festivalScoreStatus.NetFields
        write_empty_player_status_list_full(w); // 39: sleepStatus.NetFields
        w.write_enum_i16(self.farmhands_can_move_buildings); // 40: farmhandsCanMoveBuildings
        // 41..=42: requestPetWarpHomeEvent, ringPhoneEvent (NetEvent1Field = 0B)
        write_empty_object_list(w, &ARRAY_TOKENS_SPECIAL_ORDER); // 43: specialOrders
        write_empty_count(w); // 44: returnedDonations
        write_net_mutex_full(w, -1); // 45: returnedDonationsMutex.NetFields
        write_net_mutex_full(w, -1); // 46: goldenCoconutMutex.NetFields
        // 47..=49: requestNutDrop, requestSetSimpleFlag, requestSetMail (NetEvent1 = 0B)
        write_empty_count(w); // 50: limitedNutDrops
        write_empty_object_list(w, &ARRAY_TOKENS_SPECIAL_ORDER); // 51: availableSpecialOrders
        write_empty_count(w); // 52: acceptedSpecialOrderTypes
        write_net_mutex_full(w, -1); // 53: ordersBoardMutex.NetFields
        write_net_mutex_full(w, -1); // 54: qiChallengeBoardMutex.NetFields
        write_empty_count(w); // 55: completedSpecialOrders
        // 56..=57: addCharacterEvent, requestAddCharacterEvent (NetEvent1Field = 0B)
        w.write_i32(0); // 58: requestLeoMove (NetEvent0 = 4B i32)
        write_empty_count(w); // 59: collectedNutTracker
        write_empty_string_list(w); // 60: itemsToRemoveOvernight
        write_empty_string_list(w); // 61: mailToRemoveOvernight
        w.write_bool(self.new_lost_and_found_items); // 62: newLostAndFoundItems
        write_empty_count(w); // 63: globalInventories
        write_empty_count(w); // 64: globalInventoryMutexes
        // 65..=66: requestHorseWarpEvent, kickOutOfMinesEvent (NetEvent1Field = 0B)
        w.write_bool(self.toggle_mine_shrine_overnight); // 67: toggleMineShrineOvernight
        w.write_bool(self.mine_shrine_activated); // 68: mineShrineActivated
        w.write_bool(self.toggle_skull_shrine_overnight); // 69: toggleSkullShrineOvernight
        w.write_bool(self.skull_shrine_activated); // 70: skullShrineActivated
        write_empty_string_list(w); // 71: specialRulesRemovedToday
        // 72: addQiGemsToTeam (NetEvent1Field = 0B)
        w.write_bool(self.farm_perfect); // 73: farmPerfect
        w.write_i32(self.calico_egg_skull_cavern_rating); // 74: calicoEggSkullCavernRating
        w.write_i32(self.highest_calico_egg_rating_today); // 75: highestCalicoEggRatingToday
        write_empty_count(w); // 76: calicoStatueEffects
    }

    /// 按 `0..=76` 精确顺序读回 77 个 `NetFields`。
    pub fn read_fields_full(r: &mut NetReader<'_>) -> Result<Self> {
        let money = r.read_i32()?; // 0
        let total_money_earned = r.read_i32()?; // 1
        read_expected_empty_dict_or_set(r, "FarmerTeam.proposals")?; // 2
        read_expected_empty_dict_or_set(r, "FarmerTeam.luauIngredients")?; // 3
        read_expected_empty_dict_or_set(r, "FarmerTeam.grangeDisplay")?; // 4
        let _ = read_net_mutex_full(r)?; // 5
        // 6
        read_expected_empty_dict_or_set(r, "FarmerTeam.friendshipData")?; // 7
        let _ = read_net_witnessed_lock_full(r)?; // 8
        let _ = read_net_mutex_full(r)?; // 9
        read_empty_object_list(r, "FarmerTeam.movieInvitations")?; // 10
        let _ = read_net_mutex_full(r)?; // 11
        // 12..=15
        let use_separate_wallets = r.read_bool()?; // 16
        read_expected_empty_dict_or_set(r, "FarmerTeam.individualMoney")?; // 17
        read_empty_farmer_collection_full(r)?; // 18
        let sleep_announce_mode = r.read_enum_i16()?; // 19
        let theater_build_date = r.read_i64()?; // 20
        // 21..=23
        let queen_of_sauce_rerun_week = r.read_i32()?; // 24
        let last_day_queen_of_sauce_rerun_updated = r.read_i32()?; // 25
        read_expected_empty_dict_or_set(r, "FarmerTeam.broadcastedMail")?; // 26
        read_expected_empty_dict_or_set(r, "FarmerTeam.constructedBuildings")?; // 27
        let shared_daily_luck = r.read_f64()?; // 28
        let spawn_monsters_at_night = r.read_bool()?; // 29
        let use_legacy_random = r.read_bool()?; // 30
        let allow_chat_cheats = r.read_bool()?; // 31
        let has_dedicated_host = r.read_bool()?; // 32
        let _ = read_net_leaderboards_full(r)?; // 33
        read_expected_empty_dict_or_set(r, "FarmerTeam.cellarAssignments")?; // 34
        read_empty_shop_stock_full(r)?; // 35
        read_empty_player_status_list_full(r)?; // 36
        read_empty_player_status_list_full(r)?; // 37
        read_empty_player_status_list_full(r)?; // 38
        read_empty_player_status_list_full(r)?; // 39
        let farmhands_can_move_buildings = r.read_enum_i16()?; // 40
        // 41..=42
        read_empty_object_list(r, "FarmerTeam.specialOrders")?; // 43
        read_expected_empty_dict_or_set(r, "FarmerTeam.returnedDonations")?; // 44
        let _ = read_net_mutex_full(r)?; // 45
        let _ = read_net_mutex_full(r)?; // 46
        // 47..=49
        read_expected_empty_dict_or_set(r, "FarmerTeam.limitedNutDrops")?; // 50
        read_empty_object_list(r, "FarmerTeam.availableSpecialOrders")?; // 51
        read_expected_empty_dict_or_set(r, "FarmerTeam.acceptedSpecialOrderTypes")?; // 52
        let _ = read_net_mutex_full(r)?; // 53
        let _ = read_net_mutex_full(r)?; // 54
        read_expected_empty_dict_or_set(r, "FarmerTeam.completedSpecialOrders")?; // 55
        // 56..=57
        let _ = r.read_i32()?; // 58: requestLeoMove
        read_expected_empty_dict_or_set(r, "FarmerTeam.collectedNutTracker")?; // 59
        let _ = read_string_list_full(r)?; // 60
        let _ = read_string_list_full(r)?; // 61
        let new_lost_and_found_items = r.read_bool()?; // 62
        read_expected_empty_dict_or_set(r, "FarmerTeam.globalInventories")?; // 63
        read_expected_empty_dict_or_set(r, "FarmerTeam.globalInventoryMutexes")?; // 64
        // 65..=66
        let toggle_mine_shrine_overnight = r.read_bool()?; // 67
        let mine_shrine_activated = r.read_bool()?; // 68
        let toggle_skull_shrine_overnight = r.read_bool()?; // 69
        let skull_shrine_activated = r.read_bool()?; // 70
        let _ = read_string_list_full(r)?; // 71
        // 72
        let farm_perfect = r.read_bool()?; // 73
        let calico_egg_skull_cavern_rating = r.read_i32()?; // 74
        let highest_calico_egg_rating_today = r.read_i32()?; // 75
        read_expected_empty_dict_or_set(r, "FarmerTeam.calicoStatueEffects")?; // 76

        Ok(Self {
            money,
            total_money_earned,
            use_separate_wallets,
            sleep_announce_mode,
            theater_build_date,
            queen_of_sauce_rerun_week,
            last_day_queen_of_sauce_rerun_updated,
            shared_daily_luck,
            spawn_monsters_at_night,
            use_legacy_random,
            allow_chat_cheats,
            has_dedicated_host,
            farmhands_can_move_buildings,
            new_lost_and_found_items,
            toggle_mine_shrine_overnight,
            mine_shrine_activated,
            toggle_skull_shrine_overnight,
            skull_shrine_activated,
            farm_perfect,
            calico_egg_skull_cavern_rating,
            highest_calico_egg_rating_today,
        })
    }

    /// 封装为 `NetRoot<FarmerTeam>.CreateConnectionPacket`（用于 `msg 1`）。
    pub fn encode_connection_packet(&self, assigned_local_id: u8, clock: &NetClock) -> Vec<u8> {
        let mut w = NetWriter::new();
        w.write_u8(assigned_local_id);
        clock.net_version.write(&mut w);
        NetVersion::new().write(&mut w);
        w.write_string("StardewValley.FarmerTeam");
        self.write_fields_full(&mut w);
        w.into_bytes()
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use netcode::NetRoot;

    #[test]
    fn farmer_team_77_fields_roundtrip_zero_remainder() {
        let team = FarmerTeamState::default();
        let clock = NetClock::new();
        let bytes = team.encode_connection_packet(1, &clock);
        let mut r = NetReader::new(&bytes);
        assert_eq!(r.read_u8().unwrap(), 1);
        let _cv = NetVersion::read(&mut r).unwrap();
        let (_rv, base) = NetRoot::read_full_header(&mut r, false).unwrap();
        assert_eq!(
            base,
            netcode::NetRefBaseValue::TypeName("StardewValley.FarmerTeam".into())
        );
        let parsed = FarmerTeamState::read_fields_full(&mut r).unwrap();
        assert_eq!(r.remaining(), 0);
        assert_eq!(parsed.money, 500);
        assert_eq!(parsed.theater_build_date, -1);
    }
}
