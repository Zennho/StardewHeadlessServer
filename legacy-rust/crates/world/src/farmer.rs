//! `Character`（21 项）+ `Farmer`（137 项）= 158 项 `NetFields` 精确顺序编码与 Delta 更新。

use netcode::{
    Color, NetClock, NetReader, NetRefBaseValue, NetRoot, NetVersion, NetWriter, Vector2,
};

use crate::error::{Result, WorldError};
use crate::types::{
    read_animated_sprite_ref_full, read_buff_manager_full, read_empty_object_list,
    read_expected_empty_dict_or_set, read_expected_null_net_ref, read_inventory_ref_full,
    read_net_dance_partner_full, read_net_farmer_ref_full, read_net_location_ref_full,
    read_net_position_full, read_net_string, read_point_list_full, read_string_list_full,
    write_default_buff_manager_full, write_empty_count, write_empty_object_list,
    write_empty_string_list, write_farmer_sprite_ref_full, write_inventory_ref_full,
    write_net_dance_partner_full, write_net_farmer_ref_full, write_net_location_ref_full,
    write_net_position_full, write_net_string, write_net_list_stub_point, FarmerRendererState,
    ARRAY_TOKENS_COMPANION, ARRAY_TOKENS_ITEM, ARRAY_TOKENS_QUEST, ARRAY_TOKENS_TRINKET,
};

/// 最小合法 `<Farmer>` XML 生成器（供 `NetFarmerRoot` 的 `XmlSerializer` 分支使用）。
pub fn build_minimal_farmer_xml(
    name: &str,
    unique_id: i64,
    farm_name: &str,
    home_location: &str,
    days_played: u32,
) -> String {
    let esc_name = escape_xml(name);
    let esc_farm = escape_xml(farm_name);
    let esc_home = escape_xml(home_location);
    format!(
        r#"<?xml version="1.0" encoding="utf-8"?><Farmer xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance" xmlns:xsd="http://www.w3.org/2001/XMLSchema"><name>{esc_name}</name><isEmoting>false</isEmoting><UniqueMultiplayerID>{unique_id}</UniqueMultiplayerID><health>100</health><maxHealth>100</maxHealth><homeLocation>{esc_home}</homeLocation><farmName>{esc_farm}</farmName><favoriteThing>Farming</favoriteThing><stats><Values><item><key><string>daysPlayed</string></key><value><unsignedInt>{days_played}</unsignedInt></value></item></Values></stats></Farmer>"#
    )
}

fn escape_xml(s: &str) -> String {
    let mut out = String::with_capacity(s.len());
    for ch in s.chars() {
        match ch {
            '&' => out.push_str("&amp;"),
            '<' => out.push_str("&lt;"),
            '>' => out.push_str("&gt;"),
            '"' => out.push_str("&quot;"),
            '\'' => out.push_str("&apos;"),
            _ => out.push(ch),
        }
    }
    out
}

/// 农夫核心状态（完整覆盖 158 个 `NetFields` 注册顺序及原始 XML/字节快照）。
#[derive(Debug, Clone)]
pub struct FarmerState {
    // 关键语义字段
    pub unique_multiplayer_id: i64,
    pub name: String,
    pub farm_name: String,
    pub home_location: String,
    pub current_location: String,
    pub is_structure: bool,
    pub position: Vector2,
    pub moving: bool,
    pub facing_direction: i32,
    pub speed: i32,
    pub hidden: bool,
    pub is_customized: bool,
    pub gender: i16,
    pub hairstyle: i32,
    pub skin: i32,
    pub accessory: i32,
    pub facial_hair: i32,
    pub hairstyle_color: Color,
    pub pants_color: Color,
    pub eye_color: Color,
    pub shirt: String,
    pub pants: String,
    pub shoes: String,
    pub renderer: FarmerRendererState,
    pub disconnect_day: i32,
    pub disconnect_location: String,
    pub disconnect_position: Vector2,
    pub last_sleep_location: String,
    pub xml_bytes: Vec<u8>,
    pub reassigned: NetVersion,
    /// 客户端提交 `msg 2` 后保留的 158 项原始 `NetFields` Full 载荷（确保向其他端原样转发捏人外观）。
    pub raw_fields_override: Option<Vec<u8>>,
}

impl FarmerState {
    /// 创建默认农夫状态（农舍门前 `(64*64, 15*64)`，12 格空背包）。
    pub fn new(
        unique_id: i64,
        name: impl Into<String>,
        farm_name: impl Into<String>,
        days_played: i32,
        is_customized: bool,
    ) -> Self {
        let name = name.into();
        let farm_name = farm_name.into();
        let spawn = Vector2 {
            x: 64.0 * 64.0,
            y: 15.0 * 64.0,
        };
        let xml = build_minimal_farmer_xml(
            &name,
            unique_id,
            &farm_name,
            "FarmHouse",
            days_played.max(1) as u32,
        );
        Self {
            unique_multiplayer_id: unique_id,
            name,
            farm_name,
            home_location: "FarmHouse".to_string(),
            current_location: "Farm".to_string(),
            is_structure: false,
            position: spawn,
            moving: false,
            facing_direction: 2, // 朝下
            speed: 5,
            hidden: false,
            is_customized,
            gender: 0,
            hairstyle: 0,
            skin: 0,
            accessory: -1,
            facial_hair: -1,
            hairstyle_color: Color::from_rgba(193, 90, 50, 255),
            pants_color: Color::from_rgba(46, 85, 183, 255),
            eye_color: Color::from_rgba(122, 68, 52, 255),
            shirt: "1000".to_string(),
            pants: "0".to_string(),
            shoes: "0".to_string(),
            renderer: FarmerRendererState::default(),
            disconnect_day: days_played,
            disconnect_location: "Farm".to_string(),
            disconnect_position: spawn,
            last_sleep_location: "FarmHouse".to_string(),
            xml_bytes: xml.into_bytes(),
            reassigned: NetVersion::new(),
            raw_fields_override: None,
        }
    }

    /// 创建虚拟专用主机农夫（隐藏且不可见）。
    pub fn new_host(unique_id: i64, farm_name: impl Into<String>, days_played: i32) -> Self {
        let mut host = Self::new(unique_id, "ServerHost", farm_name, days_played, true);
        host.hidden = true;
        host.current_location = "FarmHouse".to_string();
        host.disconnect_location = "FarmHouse".to_string();
        host
    }

    /// 精确写出 `Character` (21) + `Farmer` (137) = 158 个顶级 `NetFields`（Full 格式）。
    pub fn write_fields_full(&self, w: &mut NetWriter) {
        if let Some(ref raw) = self.raw_fields_override {
            w.write_bytes(raw);
            return;
        }

        // ====== Character (0..=20, 共 21 项) ======
        write_farmer_sprite_ref_full(w, "Characters\\Farmer\\farmer_base"); // 0: sprite
        write_net_position_full(w, self.position, self.moving); // 1: position.NetFields
        w.write_i32(self.facing_direction); // 2: facingDirection (NetDirection)
        w.write_i32(self.speed); // 3: netSpeed
        w.write_f32(0.0); // 4: netAddedSpeed
        write_net_string(w, Some(&self.name)); // 5: name
        w.write_f32(1.0); // 6: scale
        write_net_location_ref_full(w, &self.current_location, self.is_structure); // 7: currentLocationRef
        w.write_bool(false); // 8: swimming
        w.write_bool(false); // 9: collidesWithOtherCharacters
        w.write_i32(-1); // 10: facingDirectionBeforeSpeakingToPlayer
        w.write_i32(0); // 11: faceTowardFarmerRadius
        w.write_bool(false); // 12: faceAwayFromFarmer
        write_net_farmer_ref_full(w, None); // 13: whoToFace.NetFields
        // 14: faceTowardFarmerEvent (NetEvent1Field Full = 0B)
        w.write_bool(false); // 15: _willDestroyObjectsUnderfoot
        w.write_bool(false); // 16: forceOneTileWide
        w.write_bool(false); // 17: simpleNonVillagerNPC
        w.write_bool(false); // 18: hideFromAnimalSocialMenu
        w.write_bool(false); // 19: netEventActor
        write_empty_count(w); // 20: modData

        // ====== Farmer (0..=136, 共 137 项) ======
        w.write_i64(self.unique_multiplayer_id); // 0: uniqueMultiplayerID
        write_net_string(w, Some("")); // 1: userID
        write_net_string(w, Some("")); // 2: platformType
        write_net_string(w, Some("")); // 3: platformID
        w.write_bool(false); // 4: hasMenuOpen
        self.renderer.write_ref_full(w); // 5: farmerRenderer
        w.write_enum_i16(self.gender); // 6: netGender
        w.write_bool(false); // 7: bathingClothes
        write_net_string(w, Some(&self.shirt)); // 8: shirt
        write_net_string(w, Some(&self.pants)); // 9: pants
        w.write_i32(self.hairstyle); // 10: hair
        w.write_i32(self.skin); // 11: skin
        write_net_string(w, Some(&self.shoes)); // 12: shoes
        w.write_i32(self.accessory); // 13: accessory
        w.write_i32(self.facial_hair); // 14: facialHair
        w.write_color(self.hairstyle_color); // 15: hairstyleColor
        w.write_color(self.pants_color); // 16: pantsColor
        w.write_color(self.eye_color); // 17: newEyeColor
        write_inventory_ref_full(w, 12, 12); // 18: netItems (默认 12 个空背包格)
        w.write_i32(0); // 19: currentToolIndex
        netcode::write_null_net_ref_full(w); // 20: temporaryItem
        netcode::write_null_net_ref_full(w); // 21: cursorSlotItem
        w.write_i32(0); // 22: fireToolEvent (NetEvent0)
        w.write_i32(0); // 23: beginUsingToolEvent (NetEvent0)
        w.write_i32(0); // 24: endUsingToolEvent (NetEvent0)
        netcode::write_null_net_ref_full(w); // 25: hat
        netcode::write_null_net_ref_full(w); // 26: boots
        netcode::write_null_net_ref_full(w); // 27: leftRing
        netcode::write_null_net_ref_full(w); // 28: rightRing
        w.write_bool(self.hidden); // 29: hidden
        w.write_bool(false); // 30: usingTool
        w.write_bool(false); // 31: isInBed
        w.write_i32(-1); // 32: bobberStyle
        w.write_i32(0); // 33: caveChoice
        w.write_i32(0); // 34: houseUpgradeLevel
        w.write_i32(-1); // 35: daysUntilHouseUpgrade
        write_net_string(w, None); // 36: netSpouse
        write_empty_count(w); // 37: mailReceived
        write_empty_count(w); // 38: mailForTomorrow
        write_empty_string_list(w); // 39: mailbox
        write_empty_count(w); // 40: triggerActionsRun
        write_empty_count(w); // 41: eventsSeen
        write_empty_count(w); // 42: locationsVisited
        write_empty_count(w); // 43: secretNotesSeen
        netcode::write_null_net_ref_full(w); // 44: netMount
        write_net_dance_partner_full(w); // 45: dancePartner.NetFields
        w.write_bool(false); // 46: divorceTonight
        w.write_bool(false); // 47: changeWalletTypeTonight
        w.write_bool(self.is_customized); // 48: isCustomized
        write_net_string(w, Some(&self.home_location)); // 49: homeLocation
        write_net_string(w, Some(&self.farm_name)); // 50: farmName
        write_net_string(w, Some("Farming")); // 51: favoriteThing
        write_net_string(w, None); // 52: horseName
        w.write_i64(0); // 53: netMillisecondsPlayed
        w.write_i32(0); // 54: netFestivalScore
        write_empty_count(w); // 55: friendshipData
        // 56..=57: drinkAnimationEvent, eatAnimationEvent (NetEvent1Field = 0B)
        w.write_i32(0); // 58: sickAnimationEvent (NetEvent0)
        w.write_i32(0); // 59: passOutEvent (NetEvent0)
        // 60: doEmoteEvent (NetEvent1Field = 0B)
        write_empty_object_list(w, &ARRAY_TOKENS_QUEST); // 61: questLog
        write_empty_count(w); // 62: professions
        write_net_list_stub_point(w); // 63: newLevels
        // 64: experiencePoints (NetArray<int, NetInt> 长度 6)
        w.write_i32(6);
        for _ in 0..6 {
            w.write_i32(0);
        }
        write_empty_count(w); // 65: dialogueQuestionsAnswered
        write_empty_count(w); // 66: cookingRecipes
        write_empty_count(w); // 67: craftingRecipes
        write_empty_count(w); // 68: activeDialogueEvents
        write_empty_count(w); // 69: previousActiveDialogueEvents
        write_empty_count(w); // 70: achievements
        write_empty_string_list(w); // 71: specialItems
        write_empty_string_list(w); // 72: specialBigCraftables
        w.write_i32(0); // 73: farmingLevel
        w.write_i32(0); // 74: miningLevel
        w.write_i32(0); // 75: combatLevel
        w.write_i32(0); // 76: foragingLevel
        w.write_i32(0); // 77: fishingLevel
        w.write_i32(0); // 78: luckLevel
        w.write_i32(270); // 79: maxStamina
        w.write_f32(270.0); // 80: netStamina
        w.write_i32(12); // 81: maxItems
        write_empty_count(w); // 82: chestConsumedMineLevels
        netcode::write_null_net_ref_full(w); // 83: toolBeingUpgraded
        w.write_i32(0); // 84: daysLeftForToolUpgrade
        w.write_bool(false); // 85: exhausted
        w.write_i32(0); // 86: netDeepestMineLevel
        w.write_i32(0); // 87: netTimesReachedMineBottom
        w.write_bool(false); // 88: netItemStowed
        w.write_bool(false); // 89: acceptedDailyQuest
        w.write_i32(-1); // 90: lastSeenMovieWeek
        netcode::write_null_net_ref_full(w); // 91: shirtItem
        netcode::write_null_net_ref_full(w); // 92: pantsItem
        write_inventory_ref_full(w, 0, 10); // 93: personalShippingBin
        write_net_string(w, None); // 94: viewingLocation
        // 95: kissFarmerEvent (NetEvent1Field = 0B)
        w.write_i32(0); // 96: haltAnimationEvent (NetEvent0)
        // 97: synchronizedJumpEvent (NetEvent1Field = 0B)
        write_empty_count(w); // 98: tailoredItems
        write_empty_count(w); // 99: basicShipped
        write_empty_count(w); // 100: mineralsFound
        write_empty_count(w); // 101: recipesCooked
        write_empty_count(w); // 102: archaeologyFound
        write_empty_count(w); // 103: fishCaught
        w.write_i32(-1); // 104: biteChime
        netcode::write_null_net_ref_full(w); // 105: _recoveredItem
        write_empty_object_list(w, &ARRAY_TOKENS_ITEM); // 106: itemsLostLastDeath
        // 107: renovateEvent (NetEvent1Field = 0B)
        write_empty_count(w); // 108: callsReceived
        w.write_bool(false); // 109: onBridge
        write_net_string(w, Some(&self.last_sleep_location)); // 110: lastSleepLocation
        w.write_point(netcode::Point { x: 9, y: 9 }); // 111: lastSleepPoint
        w.write_bool(false); // 112: sleptInTemporaryBed
        w.write_i32(0); // 113: timeWentToBed
        w.write_bool(false); // 114: hasUsedDailyRevive
        netcode::write_null_net_ref_full(w); // 115: jotpkProgress
        w.write_bool(false); // 116: requestingTimePause
        w.write_bool(false); // 117: isSitting
        w.write_vector2(Vector2 { x: -1.0, y: -1.0 }); // 118: mapChairSitPosition
        w.write_i32(0); // 119: netQiGems (NetIntDelta)
        write_net_string(w, None); // 120: locationBeforeForcedEvent
        w.write_bool(false); // 121: hasCompletedAllMonsterSlayerQuests
        write_default_buff_manager_full(w); // 122: buffs.NetFields
        write_empty_object_list(w, &ARRAY_TOKENS_TRINKET); // 123: trinketItems
        write_empty_object_list(w, &ARRAY_TOKENS_COMPANION); // 124: companions
        w.write_bool(false); // 125: prismaticHair
        w.write_i32(self.disconnect_day); // 126: disconnectDay
        write_net_string(w, Some(&self.disconnect_location)); // 127: disconnectLocation
        w.write_vector2(self.disconnect_position); // 128: disconnectPosition
        write_net_string(w, None); // 129: tempFoodItemTextureName
        w.write_rectangle(netcode::Rectangle::default()); // 130: tempFoodItemSourceRect
        w.write_i32(0); // 131: toolHoldStartTime
        w.write_i32(0); // 132: toolHold
        w.write_i32(0); // 133: toolPower
        w.write_bool(false); // 134: netCanReleaseTool
        netcode::write_null_net_ref_full(w); // 135: lastGotPrizeFromGil
        netcode::write_null_net_ref_full(w); // 136: lastDesertFestivalFishingQuest
    }

    /// 精确读取并校验全部 158 个顶级 `NetFields`（Full 格式）。
    pub fn read_fields_full(r: &mut NetReader<'_>) -> Result<Self> {
        // ====== Character (0..=20) ======
        let _sprite = read_animated_sprite_ref_full(r)?; // 0
        let (position, moving) = read_net_position_full(r)?; // 1
        let facing_direction = r.read_i32()?; // 2
        let speed = r.read_i32()?; // 3
        let _added_speed = r.read_f32()?; // 4
        let name = read_net_string(r)?.unwrap_or_default(); // 5
        let _scale = r.read_f32()?; // 6
        let (cur_loc, is_structure) = read_net_location_ref_full(r)?; // 7
        let _swimming = r.read_bool()?; // 8
        let _collides = r.read_bool()?; // 9
        let _ = r.read_i32()?; // 10
        let _ = r.read_i32()?; // 11
        let _ = r.read_bool()?; // 12
        let _ = read_net_farmer_ref_full(r)?; // 13
        // 14: faceTowardFarmerEvent (0B)
        for _ in 15..=19 {
            let _ = r.read_bool()?;
        }
        read_expected_empty_dict_or_set(r, "Character.modData")?; // 20

        // ====== Farmer (0..=136) ======
        let unique_multiplayer_id = r.read_i64()?; // 0
        let _ = read_net_string(r)?; // 1
        let _ = read_net_string(r)?; // 2
        let _ = read_net_string(r)?; // 3
        let _ = r.read_bool()?; // 4
        let renderer = FarmerRendererState::read_ref_full(r)?.unwrap_or_default(); // 5
        let gender = r.read_enum_i16()?; // 6
        let _ = r.read_bool()?; // 7
        let shirt = read_net_string(r)?.unwrap_or_default(); // 8
        let pants = read_net_string(r)?.unwrap_or_default(); // 9
        let hairstyle = r.read_i32()?; // 10
        let skin = r.read_i32()?; // 11
        let shoes = read_net_string(r)?.unwrap_or_default(); // 12
        let accessory = r.read_i32()?; // 13
        let facial_hair = r.read_i32()?; // 14
        let hairstyle_color = r.read_color()?; // 15
        let pants_color = r.read_color()?; // 16
        let eye_color = r.read_color()?; // 17
        read_inventory_ref_full(r)?; // 18
        let _ = r.read_i32()?; // 19
        read_expected_null_net_ref(r, "Farmer.temporaryItem")?; // 20
        read_expected_null_net_ref(r, "Farmer.cursorSlotItem")?; // 21
        let _ = r.read_i32()?; // 22
        let _ = r.read_i32()?; // 23
        let _ = r.read_i32()?; // 24
        read_expected_null_net_ref(r, "Farmer.hat")?; // 25
        read_expected_null_net_ref(r, "Farmer.boots")?; // 26
        read_expected_null_net_ref(r, "Farmer.leftRing")?; // 27
        read_expected_null_net_ref(r, "Farmer.rightRing")?; // 28
        let hidden = r.read_bool()?; // 29
        let _ = r.read_bool()?; // 30
        let _ = r.read_bool()?; // 31
        let _ = r.read_i32()?; // 32
        let _ = r.read_i32()?; // 33
        let _ = r.read_i32()?; // 34
        let _ = r.read_i32()?; // 35
        let _ = read_net_string(r)?; // 36
        read_expected_empty_dict_or_set(r, "Farmer.mailReceived")?; // 37
        read_expected_empty_dict_or_set(r, "Farmer.mailForTomorrow")?; // 38
        let _ = read_string_list_full(r)?; // 39
        read_expected_empty_dict_or_set(r, "Farmer.triggerActionsRun")?; // 40
        read_expected_empty_dict_or_set(r, "Farmer.eventsSeen")?; // 41
        read_expected_empty_dict_or_set(r, "Farmer.locationsVisited")?; // 42
        read_expected_empty_dict_or_set(r, "Farmer.secretNotesSeen")?; // 43
        read_expected_null_net_ref(r, "Farmer.netMount")?; // 44
        read_net_dance_partner_full(r)?; // 45
        let _ = r.read_bool()?; // 46
        let _ = r.read_bool()?; // 47
        let is_customized = r.read_bool()?; // 48
        let home_location = read_net_string(r)?.unwrap_or_else(|| "FarmHouse".to_string()); // 49
        let farm_name = read_net_string(r)?.unwrap_or_default(); // 50
        let _ = read_net_string(r)?; // 51
        let _ = read_net_string(r)?; // 52
        let _ = r.read_i64()?; // 53
        let _ = r.read_i32()?; // 54
        read_expected_empty_dict_or_set(r, "Farmer.friendshipData")?; // 55
        // 56..=57 (0B)
        let _ = r.read_i32()?; // 58
        let _ = r.read_i32()?; // 59
        // 60 (0B)
        read_empty_object_list(r, "Farmer.questLog")?; // 61
        read_expected_empty_dict_or_set(r, "Farmer.professions")?; // 62
        let _ = read_point_list_full(r)?; // 63
        let exp_len = r.read_i32()?; // 64
        if exp_len != 6 {
            return Err(WorldError::InvalidStructure(format!(
                "experiencePoints 长度应为 6，实际 {exp_len}"
            )));
        }
        for _ in 0..6 {
            let _ = r.read_i32()?;
        }
        read_expected_empty_dict_or_set(r, "Farmer.dialogueQuestionsAnswered")?; // 65
        read_expected_empty_dict_or_set(r, "Farmer.cookingRecipes")?; // 66
        read_expected_empty_dict_or_set(r, "Farmer.craftingRecipes")?; // 67
        read_expected_empty_dict_or_set(r, "Farmer.activeDialogueEvents")?; // 68
        read_expected_empty_dict_or_set(r, "Farmer.previousActiveDialogueEvents")?; // 69
        read_expected_empty_dict_or_set(r, "Farmer.achievements")?; // 70
        let _ = read_string_list_full(r)?; // 71
        let _ = read_string_list_full(r)?; // 72
        for _ in 73..=79 {
            let _ = r.read_i32()?;
        }
        let _ = r.read_f32()?; // 80
        let _ = r.read_i32()?; // 81
        read_expected_empty_dict_or_set(r, "Farmer.chestConsumedMineLevels")?; // 82
        read_expected_null_net_ref(r, "Farmer.toolBeingUpgraded")?; // 83
        let _ = r.read_i32()?; // 84
        let _ = r.read_bool()?; // 85
        let _ = r.read_i32()?; // 86
        let _ = r.read_i32()?; // 87
        let _ = r.read_bool()?; // 88
        let _ = r.read_bool()?; // 89
        let _ = r.read_i32()?; // 90
        read_expected_null_net_ref(r, "Farmer.shirtItem")?; // 91
        read_expected_null_net_ref(r, "Farmer.pantsItem")?; // 92
        read_inventory_ref_full(r)?; // 93
        let _ = read_net_string(r)?; // 94
        // 95 (0B)
        let _ = r.read_i32()?; // 96
        // 97 (0B)
        read_expected_empty_dict_or_set(r, "Farmer.tailoredItems")?; // 98
        read_expected_empty_dict_or_set(r, "Farmer.basicShipped")?; // 99
        read_expected_empty_dict_or_set(r, "Farmer.mineralsFound")?; // 100
        read_expected_empty_dict_or_set(r, "Farmer.recipesCooked")?; // 101
        read_expected_empty_dict_or_set(r, "Farmer.archaeologyFound")?; // 102
        read_expected_empty_dict_or_set(r, "Farmer.fishCaught")?; // 103
        let _ = r.read_i32()?; // 104
        read_expected_null_net_ref(r, "Farmer._recoveredItem")?; // 105
        read_empty_object_list(r, "Farmer.itemsLostLastDeath")?; // 106
        // 107 (0B)
        read_expected_empty_dict_or_set(r, "Farmer.callsReceived")?; // 108
        let _ = r.read_bool()?; // 109
        let last_sleep_location = read_net_string(r)?.unwrap_or_else(|| "FarmHouse".to_string()); // 110
        let _ = r.read_point()?; // 111
        let _ = r.read_bool()?; // 112
        let _ = r.read_i32()?; // 113
        let _ = r.read_bool()?; // 114
        read_expected_null_net_ref(r, "Farmer.jotpkProgress")?; // 115
        let _ = r.read_bool()?; // 116
        let _ = r.read_bool()?; // 117
        let _ = r.read_vector2()?; // 118
        let _ = r.read_i32()?; // 119
        let _ = read_net_string(r)?; // 120
        let _ = r.read_bool()?; // 121
        read_buff_manager_full(r)?; // 122
        read_empty_object_list(r, "Farmer.trinketItems")?; // 123
        read_empty_object_list(r, "Farmer.companions")?; // 124
        let _ = r.read_bool()?; // 125
        let disconnect_day = r.read_i32()?; // 126
        let disconnect_location = read_net_string(r)?.unwrap_or_else(|| "Farm".to_string()); // 127
        let disconnect_position = r.read_vector2()?; // 128
        let _ = read_net_string(r)?; // 129
        let _ = r.read_rectangle()?; // 130
        let _ = r.read_i32()?; // 131
        let _ = r.read_i32()?; // 132
        let _ = r.read_i32()?; // 133
        let _ = r.read_bool()?; // 134
        read_expected_null_net_ref(r, "Farmer.lastGotPrizeFromGil")?; // 135
        read_expected_null_net_ref(r, "Farmer.lastDesertFestivalFishingQuest")?; // 136

        Ok(Self {
            unique_multiplayer_id,
            name,
            farm_name,
            home_location,
            current_location: cur_loc.unwrap_or_else(|| "Farm".to_string()),
            is_structure,
            position,
            moving,
            facing_direction,
            speed,
            hidden,
            is_customized,
            gender,
            hairstyle,
            skin,
            accessory,
            facial_hair,
            hairstyle_color,
            pants_color,
            eye_color,
            shirt,
            pants,
            shoes,
            renderer,
            disconnect_day,
            disconnect_location,
            disconnect_position,
            last_sleep_location,
            xml_bytes: Vec::new(),
            reassigned: NetVersion::new(),
            raw_fields_override: None,
        })
    }

    /// 编码为 `msg 9 (availableFarmhands)` 内的 `NetRef<Farmer>.WriteFull`（无 `assignedLocalId` 与外层时钟）。
    pub fn encode_available_farmhand_full(&self) -> Vec<u8> {
        let mut w = NetWriter::new();
        self.reassigned.write(&mut w);
        w.write_i32(self.xml_bytes.len() as i32);
        w.write_bytes(&self.xml_bytes);
        self.write_fields_full(&mut w);
        w.into_bytes()
    }

    /// 编码为 `NetFarmerRoot.CreateConnectionPacket`（用于 `msg 1` 主机与 `msg 2 S2C`）。
    pub fn encode_connection_packet(&self, assigned_local_id: u8, clock: &NetClock) -> Vec<u8> {
        let mut w = NetWriter::new();
        w.write_u8(assigned_local_id);
        clock.net_version.write(&mut w);
        self.reassigned.write(&mut w);
        w.write_i32(self.xml_bytes.len() as i32);
        w.write_bytes(&self.xml_bytes);
        self.write_fields_full(&mut w);
        w.into_bytes()
    }

    /// 解析客户端发来的 `msg 2 (C2S)` `NetFarmerRoot.CreateConnectionPacket`。
    ///
    /// 提取 `UniqueMultiplayerID`、XML 与全部原始 `NetFields` 字节，便于向其他玩家精准广播捏人外观。
    pub fn decode_connection_packet_lenient(data: &[u8]) -> Result<(u8, i64, Vec<u8>, Vec<u8>)> {
        let mut r = NetReader::new(data);
        let assigned_id = r.read_u8()?;
        let _clock_ver = NetVersion::read(&mut r)?;
        let (_reassigned, base) = NetRoot::read_full_header(&mut r, true)?;
        let xml_bytes = match base {
            NetRefBaseValue::XmlBytes(b) => b,
            NetRefBaseValue::TypeName(_) => Vec::new(),
        };
        let raw_fields = r.remaining_slice().to_vec();
        let xml_str = String::from_utf8_lossy(&xml_bytes);
        let uid = extract_xml_tag(&xml_str, "UniqueMultiplayerID")
            .and_then(|s| s.parse::<i64>().ok())
            .ok_or_else(|| WorldError::InvalidStructure("Farmer XML 缺少 UniqueMultiplayerID".into()))?;
        Ok((assigned_id, uid, xml_bytes, raw_fields))
    }

    /// 尝试应用 `msg 0 (farmerDelta)` 字节流，更新服务端内存中的位置、朝向、地图与名称。
    ///
    /// 若遇到暂未完全建模的深层嵌套脏字段，立即停止解析并返回 `Ok(false)`，不影响原样转发。
    pub fn apply_delta_best_effort(&mut self, delta_bytes: &[u8]) -> Result<bool> {
        let mut r = NetReader::new(delta_bytes);
        let _ver = NetVersion::read(&mut r)?;
        let op = r.read_u8()?;
        if op == 1 {
            // Reassigned
            let block = r.read_skippable_bytes()?;
            let mut sub = NetReader::new(&block);
            let reassigned = NetVersion::read(&mut sub)?;
            let base = NetRefBaseValue::read_xml(&mut sub)?;
            if let NetRefBaseValue::XmlBytes(xml) = base {
                self.xml_bytes = xml;
            }
            self.reassigned = reassigned;
            self.raw_fields_override = Some(sub.remaining_slice().to_vec());
            return Ok(true);
        }
        let block = r.read_skippable_bytes()?;
        if block.is_empty() {
            return Ok(true);
        }
        let mut sub = NetReader::new(&block);
        let bits = sub.read_bit_array()?;
        if bits.len() != 158 {
            return Ok(false);
        }
        for (idx, &dirty) in bits.iter().enumerate() {
            if !dirty {
                continue;
            }
            match idx {
                // Character#1: position.NetFields (NetVector2 + pauseEvent + moving)
                1 => {
                    let inner = sub.read_bit_array()?;
                    if inner.len() != 3 {
                        return Ok(false);
                    }
                    if inner[0] {
                        self.position = sub.read_vector2()?;
                        self.disconnect_position = self.position;
                    }
                    if inner[1] {
                        let cnt = sub.read_7bit_u32()? as usize;
                        for _ in 0..cnt {
                            let _ts = sub.read_u32()?;
                            let _pause = sub.read_bool()?;
                        }
                    }
                    if inner[2] {
                        self.moving = sub.read_bool()?;
                    }
                }
                // Character#2: facingDirection
                2 => self.facing_direction = sub.read_i32()?,
                // Character#3: netSpeed
                3 => self.speed = sub.read_i32()?,
                // Character#5: name
                5 => {
                    if let Some(n) = read_net_string(&mut sub)? {
                        self.name = n;
                    }
                }
                // Character#7: currentLocationRef
                7 => {
                    let inner = sub.read_bit_array()?;
                    if inner.len() != 2 {
                        return Ok(false);
                    }
                    if inner[0] {
                        if let Some(loc) = read_net_string(&mut sub)? {
                            self.current_location = loc.clone();
                            self.disconnect_location = loc;
                        }
                    }
                    if inner[1] {
                        self.is_structure = sub.read_bool()?;
                    }
                }
                // Farmer#48 (index 21 + 48 = 69): isCustomized
                69 => self.is_customized = sub.read_bool()?,
                // 其余脏字段出现位置若在前面已完成关键字段更新，则安全退出容错
                _ => return Ok(false),
            }
        }
        Ok(true)
    }

    /// 构造一条仅包含 `position`、`facingDirection` 与 `currentLocation` 脏标记的测试/同步 Delta。
    pub fn encode_movement_delta(
        &self,
        clock: &NetClock,
        pos: Vector2,
        moving: bool,
        facing: i32,
        location: Option<(&str, bool)>,
    ) -> Vec<u8> {
        let mut w = NetWriter::new();
        clock.net_version.write(&mut w);
        w.write_u8(0); // ChildDelta
        w.write_skippable(|bw| {
            let mut bits = vec![false; 158];
            bits[1] = true;
            bits[2] = true;
            if location.is_some() {
                bits[7] = true;
            }
            bw.write_bit_array(&bits);
            // #1 position.NetFields
            bw.write_bit_array(&[true, false, true]);
            bw.write_vector2(pos);
            bw.write_bool(moving);
            // #2 facingDirection
            bw.write_i32(facing);
            // #7 currentLocationRef
            if let Some((loc_name, is_struct)) = location {
                bw.write_bit_array(&[true, true]);
                write_net_string(bw, Some(loc_name));
                bw.write_bool(is_struct);
            }
        });
        w.into_bytes()
    }
}

/// 从简单 XML 文本提取指定标签内容。
pub fn extract_xml_tag<'a>(xml: &'a str, tag: &str) -> Option<&'a str> {
    let open = format!("<{tag}>");
    let close = format!("</{tag}>");
    let start = xml.find(&open)? + open.len();
    let end = xml[start..].find(&close)? + start;
    Some(xml[start..end].trim())
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn farmer_158_fields_roundtrip_zero_remainder() {
        let farmer = FarmerState::new(1001, "Alice", "Stardew", 1, false);
        let clock = NetClock::new();
        let conn = farmer.encode_connection_packet(1, &clock);
        let mut r = NetReader::new(&conn);
        assert_eq!(r.read_u8().unwrap(), 1);
        let _cv = NetVersion::read(&mut r).unwrap();
        let (_rv, base) = NetRoot::read_full_header(&mut r, true).unwrap();
        match base {
            NetRefBaseValue::XmlBytes(xml) => {
                let s = String::from_utf8(xml).unwrap();
                assert!(s.contains("<UniqueMultiplayerID>1001</UniqueMultiplayerID>"));
            }
            _ => panic!("Farmer 根对象必须走 XML 分支"),
        }
        let parsed = FarmerState::read_fields_full(&mut r).unwrap();
        assert_eq!(r.remaining(), 0);
        assert_eq!(parsed.unique_multiplayer_id, 1001);
        assert_eq!(parsed.name, "Alice");
        assert_eq!(parsed.current_location, "Farm");
        assert_eq!(parsed.home_location, "FarmHouse");
    }

    #[test]
    fn farmer_movement_delta_updates_state() {
        let mut farmer = FarmerState::new(1001, "Alice", "Stardew", 1, true);
        let mut clock = NetClock::new();
        clock.tick();
        let new_pos = Vector2 {
            x: 1024.0,
            y: 2048.0,
        };
        let delta = farmer.encode_movement_delta(&clock, new_pos, true, 1, Some(("Town", false)));
        assert!(farmer.apply_delta_best_effort(&delta).unwrap());
        assert_eq!(farmer.position, new_pos);
        assert!(farmer.moving);
        assert_eq!(farmer.facing_direction, 1);
        assert_eq!(farmer.current_location, "Town");
    }
}
