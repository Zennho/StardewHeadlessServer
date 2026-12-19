//! M2 + M3 多人会话世界状态机（时钟推进、暂停、互斥、睡觉过夜同步与原子存档）。

use std::collections::{BTreeMap, BTreeSet, HashMap};
use std::net::SocketAddr;
use std::path::PathBuf;

use lidgren::PeerId;
use netcode::{NetClock, Vector2};
use protocol::{
    AvailableFarmhandsPayload, ChatInfoMessagePayload, ChatMessagePayload, ChestHitSyncPayload,
    FarmerDeltaPayload, LocationIntroductionPayload, MessageType, NewDaySyncPayload,
    PassoutPayload, PlayerIntroductionC2S, PlayerIntroductionS2C, RawGameMessage,
    ReadySyncPayload, RequestPassoutPayload, ServerIntroductionPayload, WarpFarmerPayload,
    ALL_PLAYERS, DEFAULT_HOST_FARMER_ID,
};
use tracing::{debug, info, warn};

use crate::error::Result;
use crate::farmer::FarmerState;
use crate::location::LocationRegistry;
use crate::mutex::{handle_chest_hit, MutexRegistry};
use crate::new_day::{NewDayPhase, NewDayStepOutput, NewDaySynchronizer};
use crate::persistence::{load_with_fallback, save_atomic, SaveFile, SavedFarmer};
use crate::ready::ReadySynchronizer;
use crate::team::FarmerTeamState;
use crate::world_state::{NetWorldStateData, WorldDeltaMask};

/// `SessionWorld` 向上层网络驱动发射的动作指令。
#[derive(Debug, Clone)]
pub enum ServerAction {
    /// 定向发往指定 peer。
    SendToPeer(PeerId, RawGameMessage),
    /// 向除指定 peer 外的所有已进入世界的在线玩家广播。
    BroadcastExcept(PeerId, RawGameMessage),
    /// 向全部已进入世界的在线玩家广播。
    BroadcastAll(RawGameMessage),
    /// 断开并踢出指定 peer。
    KickPeer(PeerId, String),
}

/// `SessionWorld` 初始化配置。
#[derive(Debug, Clone)]
pub struct SessionConfig {
    pub farm_name: String,
    pub year: i32,
    pub season: i32,
    pub day: i32,
    pub farmhand_count: usize,
    pub precustomized: bool,
    /// 每个游戏 10 分钟对应的现实毫秒数（原版默认 `7000` ms）。
    pub ten_minute_ms: u64,
    /// 可选存档目录（启用后自动加载旧档，并在过夜、`!save` 和停服时原子落盘）。
    pub save_dir: Option<PathBuf>,
    /// 启动时指定的管理员玩家 `farmer_id` 列表。
    pub admin_ids: Vec<i64>,
}

impl Default for SessionConfig {
    fn default() -> Self {
        Self {
            farm_name: "Stardew".to_string(),
            year: 1,
            season: 0,
            day: 1,
            farmhand_count: 4,
            precustomized: false,
            ten_minute_ms: 7000,
            save_dir: None,
            admin_ids: Vec::new(),
        }
    }
}

#[derive(Debug, Clone)]
struct OnlinePeer {
    peer_id: PeerId,
    farmer_id: i64,
    user_name: String,
    assigned_net_id: u8,
}

/// M2 + M3 完整世界与多人会话控制器。
pub struct SessionWorld {
    pub farm_name: String,
    pub host_farmer: FarmerState,
    pub world_state: NetWorldStateData,
    pub team: FarmerTeamState,
    pub locations: LocationRegistry,
    pub clock: NetClock,
    pub ready_sync: ReadySynchronizer,
    pub new_day_sync: NewDaySynchronizer,
    pub mutexes: MutexRegistry,
    pub admin_ids: BTreeSet<i64>,
    save_dir: Option<PathBuf>,
    ten_minute_ticks: u64,
    clock_accum_ticks: u64,
    passout_grace_ticks: u64,
    manual_paused: bool,
    farmhand_slots: BTreeMap<i64, FarmerState>,
    online_by_peer: HashMap<PeerId, OnlinePeer>,
    peer_by_farmer: HashMap<i64, PeerId>,
    ticks: u64,
}

impl SessionWorld {
    /// 根据配置创建世界；若 `save_dir` 中存在存档则自动恢复进度与农夫外观。
    pub fn new(cfg: SessionConfig) -> Self {
        let mut farm_name = cfg.farm_name.clone();
        let days_played = ((cfg.year - 1).max(0) * 112
            + cfg.season.clamp(0, 3) * 28
            + cfg.day.clamp(1, 28))
        .max(1);
        let mut world_state = NetWorldStateData {
            year: cfg.year,
            season: cfg.season.clamp(0, 3) as i16,
            day_of_month: cfg.day.clamp(1, 28),
            days_played,
            is_paused: true, // 初始无人在线，自动暂停
            ..Default::default()
        };
        let mut team = FarmerTeamState::default();
        let mut farmhand_slots = BTreeMap::new();
        let mut admin_ids: BTreeSet<i64> = cfg.admin_ids.into_iter().collect();

        // 若存在持久化存档，则优先恢复
        let loaded = cfg
            .save_dir
            .as_deref()
            .and_then(|dir| load_with_fallback(dir).ok().flatten());
        if let Some(save) = loaded {
            farm_name = save.farm_name;
            world_state.year = save.year;
            world_state.season = save.season;
            world_state.day_of_month = save.day_of_month;
            world_state.time_of_day = save.time_of_day;
            world_state.days_played = save.days_played;
            team.money = save.money;
            team.total_money_earned = save.total_money_earned;
            admin_ids.extend(save.admin_ids);
            for sf in save.farmhands {
                let mut fh = FarmerState::new(
                    sf.unique_multiplayer_id,
                    sf.name,
                    &farm_name,
                    sf.disconnect_day,
                    sf.is_customized,
                );
                fh.disconnect_location = sf.disconnect_location.clone();
                fh.current_location = sf.disconnect_location;
                fh.disconnect_position = Vector2 {
                    x: sf.disconnect_x,
                    y: sf.disconnect_y,
                };
                fh.position = fh.disconnect_position;
                fh.last_sleep_location = sf.last_sleep_location;
                if !sf.xml_bytes.is_empty() {
                    fh.xml_bytes = sf.xml_bytes;
                }
                fh.raw_fields_override = sf.raw_fields_override;
                farmhand_slots.insert(sf.unique_multiplayer_id, fh);
            }
        } else {
            let count = cfg.farmhand_count.min(7);
            for i in 0..count {
                let uid = 1001 + i as i64;
                let name = if cfg.precustomized {
                    format!("Farmhand{}", i + 1)
                } else {
                    String::new()
                };
                let fh = FarmerState::new(uid, name, &farm_name, days_played, cfg.precustomized);
                farmhand_slots.insert(uid, fh);
            }
        }

        let host_farmer =
            FarmerState::new_host(DEFAULT_HOST_FARMER_ID, &farm_name, world_state.days_played);
        let mut clock = NetClock::new();
        clock.interpolation_ticks = 15;
        let ten_minute_ticks = ((cfg.ten_minute_ms.max(100) * 60) / 1000).max(1);

        let locations = LocationRegistry::new_for_season(world_state.season);
        Self {
            farm_name,
            host_farmer,
            world_state,
            team,
            locations,
            clock,
            ready_sync: ReadySynchronizer::default(),
            new_day_sync: NewDaySynchronizer::new(),
            mutexes: MutexRegistry::default(),
            admin_ids,
            save_dir: cfg.save_dir,
            ten_minute_ticks,
            clock_accum_ticks: 0,
            passout_grace_ticks: 0,
            manual_paused: false,
            farmhand_slots,
            online_by_peer: HashMap::new(),
            peer_by_farmer: HashMap::new(),
            ticks: 0,
        }
    }

    /// 判断指定 `farmer_id` 是否拥有管理员权限。
    pub fn is_admin(&self, farmer_id: i64) -> bool {
        self.admin_ids.contains(&farmer_id)
    }

    /// 导出当前存档快照。
    pub fn snapshot(&self) -> SaveFile {
        let farmhands = self
            .farmhand_slots
            .values()
            .map(|fh| SavedFarmer {
                unique_multiplayer_id: fh.unique_multiplayer_id,
                name: fh.name.clone(),
                is_customized: fh.is_customized,
                disconnect_day: fh.disconnect_day,
                disconnect_location: fh.disconnect_location.clone(),
                disconnect_x: fh.disconnect_position.x,
                disconnect_y: fh.disconnect_position.y,
                last_sleep_location: fh.last_sleep_location.clone(),
                xml_bytes: fh.xml_bytes.clone(),
                raw_fields_override: fh.raw_fields_override.clone(),
            })
            .collect();
        SaveFile {
            version: 1,
            farm_name: self.farm_name.clone(),
            year: self.world_state.year,
            season: self.world_state.season,
            day_of_month: self.world_state.day_of_month,
            time_of_day: self.world_state.time_of_day,
            days_played: self.world_state.days_played,
            money: self.team.money,
            total_money_earned: self.team.total_money_earned,
            admin_ids: self.admin_ids.iter().copied().collect(),
            farmhands,
        }
    }

    /// 将当前世界原子保存至 `--save-dir`（未配置目录时返回 `Ok(false)`）。
    pub fn save_to_disk(&self) -> Result<bool> {
        let Some(ref dir) = self.save_dir else {
            return Ok(false);
        };
        save_atomic(dir, &self.snapshot())?;
        Ok(true)
    }

    /// 60Hz Tick 驱动：自动暂停/恢复、10 分钟时钟步进、`msg 12 worldDelta` 与 26:00 强制过夜。
    pub fn tick(&mut self) -> Vec<ServerAction> {
        self.ticks += 1;
        let mut actions = Vec::new();

        // 无人在线时自动暂停
        if self.online_by_peer.is_empty() {
            if !self.world_state.is_paused {
                self.world_state.is_paused = true;
            }
            self.clock_accum_ticks = 0;
            self.passout_grace_ticks = 0;
            return actions;
        }

        // 有人在线且不在手动暂停、不在过夜阶段时推进游戏时钟
        if self.world_state.is_paused || self.manual_paused || self.new_day_sync.is_active() {
            return actions;
        }

        if self.world_state.time_of_day >= 2600 {
            self.passout_grace_ticks += 1;
            if self.passout_grace_ticks >= 180 {
                self.passout_grace_ticks = 0;
                actions.extend(self.start_new_day());
            }
            return actions;
        }

        self.clock_accum_ticks += 1;
        if self.clock_accum_ticks >= self.ten_minute_ticks {
            self.clock_accum_ticks = 0;
            self.world_state.advance_ten_minutes();
            self.clock.tick();
            actions.push(self.build_world_delta_action(WorldDeltaMask::TIME));
            if self.world_state.time_of_day >= 2600 {
                self.passout_grace_ticks = 0;
            }
        }
        actions
    }

    /// 当前在线真人玩家 ID 列表（排序以保证确定性）。
    pub fn online_farmer_ids(&self) -> Vec<i64> {
        let mut ids: Vec<i64> = self.peer_by_farmer.keys().copied().collect();
        ids.sort_unstable();
        ids
    }

    /// 返回当前已进入世界的在线玩家数量。
    pub fn online_count(&self) -> usize {
        self.online_by_peer.len()
    }

    /// 构造包含所有未被占用槽位的 `msg 9 (availableFarmhands)`。
    pub fn build_available_farmhands_msg(&self) -> RawGameMessage {
        let mut raw_farmhands = Vec::new();
        let mut count: u8 = 0;
        for (&uid, fh) in &self.farmhand_slots {
            if !self.peer_by_farmer.contains_key(&uid) {
                raw_farmhands.extend_from_slice(&fh.encode_available_farmhand_full());
                count = count.saturating_add(1);
            }
        }
        let payload = AvailableFarmhandsPayload {
            year: self.world_state.year,
            season_index: self.world_state.season as i32,
            day_of_month: self.world_state.day_of_month,
            count,
            raw_farmhands_bytes: raw_farmhands,
        };
        RawGameMessage::new(
            MessageType::AvailableFarmhands,
            DEFAULT_HOST_FARMER_ID,
            payload.encode(),
        )
    }

    /// 处理底层 Lidgren 建连事件：立即下发 `msg 9 (availableFarmhands)`。
    pub fn on_peer_connected(&self, peer_id: PeerId, _addr: SocketAddr) -> Vec<ServerAction> {
        vec![ServerAction::SendToPeer(
            peer_id,
            self.build_available_farmhands_msg(),
        )]
    }

    /// 处理单条来自客户端的游戏层消息。
    pub fn on_game_message(
        &mut self,
        peer_id: PeerId,
        addr: SocketAddr,
        msg: RawGameMessage,
    ) -> Vec<ServerAction> {
        // 1. 尚未登录的客户端仅响应 msg 2 (playerIntroduction C2S)
        if !self.online_by_peer.contains_key(&peer_id) {
            if msg.kind() == Some(MessageType::PlayerIntroduction) {
                return self.handle_farmhand_request(peer_id, addr, &msg.payload);
            }
            debug!(
                peer_id = peer_id.0,
                msg_type = msg.message_type,
                "忽略未登录客户端的非 msg02 消息"
            );
            return Vec::new();
        }

        // 2. 已在线客户端消息分发
        match msg.kind() {
            Some(MessageType::FarmerDelta) => self.handle_farmer_delta(peer_id, msg),
            Some(MessageType::WarpFarmer) => self.handle_warp_farmer(peer_id, &msg.payload),
            Some(MessageType::ChatMessage) => self.handle_chat_message(peer_id, &msg.payload),
            Some(MessageType::NewDaySync) => self.handle_new_day_sync(peer_id, msg),
            Some(MessageType::RequestPassout) => self.handle_request_passout(peer_id, &msg.payload),
            Some(MessageType::ReadySync) => self.handle_ready_sync(peer_id, &msg.payload),
            Some(MessageType::ChestHitSync) => self.handle_chest_hit_msg(peer_id, &msg.payload),
            Some(MessageType::Disconnecting) => self.on_peer_disconnected(peer_id),
            Some(kind) if kind.is_client_broadcast() => {
                vec![ServerAction::BroadcastExcept(peer_id, msg)]
            }
            _ => {
                debug!(
                    peer_id = peer_id.0,
                    msg_type = msg.message_type,
                    "暂未处理的上行消息"
                );
                Vec::new()
            }
        }
    }

    fn build_world_delta_action(&self, mask: WorldDeltaMask) -> ServerAction {
        let delta = self.world_state.encode_delta_packet(&self.clock, mask);
        ServerAction::BroadcastAll(RawGameMessage::new(
            MessageType::WorldDelta,
            DEFAULT_HOST_FARMER_ID,
            delta,
        ))
    }

    fn start_new_day(&mut self) -> Vec<ServerAction> {
        if !self.new_day_sync.begin() {
            return Vec::new();
        }
        self.clock_accum_ticks = 0;
        self.passout_grace_ticks = 0;
        info!(
            year = self.world_state.year,
            season = self.world_state.season,
            day = self.world_state.day_of_month,
            "发起过夜同步（广播 msg30 startNewDaySync）"
        );
        vec![ServerAction::BroadcastAll(RawGameMessage::new(
            MessageType::StartNewDaySync,
            DEFAULT_HOST_FARMER_ID,
            Vec::new(),
        ))]
    }

    fn apply_new_day_output(&mut self, out: NewDayStepOutput) -> Vec<ServerAction> {
        let mut actions = Vec::new();
        if out.date_advanced {
            actions.push(self.build_world_delta_action(WorldDeltaMask::NEW_DAY));
        }
        if out.should_save {
            if let Err(err) = self.save_to_disk() {
                warn!(error = %err, "过夜自动存档失败");
            }
        }
        for payload in out.sync_messages {
            actions.push(ServerAction::BroadcastAll(RawGameMessage::new(
                MessageType::NewDaySync,
                DEFAULT_HOST_FARMER_ID,
                payload.encode(),
            )));
        }
        if out.completed {
            self.ready_sync.reset_all();
            self.clock_accum_ticks = 0;
            self.passout_grace_ticks = 0;
            for fh in self.farmhand_slots.values_mut() {
                fh.disconnect_day = self.world_state.days_played;
            }
            info!(
                year = self.world_state.year,
                season = self.world_state.season,
                day = self.world_state.day_of_month,
                "过夜结算完成，已进入新的一天"
            );
        }
        actions
    }

    fn handle_new_day_sync(&mut self, peer_id: PeerId, msg: RawGameMessage) -> Vec<ServerAction> {
        let mut actions = Vec::new();
        let farmer_id = self
            .online_by_peer
            .get(&peer_id)
            .map(|p| p.farmer_id)
            .unwrap_or(msg.farmer_id);
        let parsed = NewDaySyncPayload::decode(&msg.payload).ok();
        // 先原样转发给其余在线客户端（匹配 isClientBroadcastType(14)）
        actions.push(ServerAction::BroadcastExcept(peer_id, msg));

        if let Some(NewDaySyncPayload::Barrier { barrier_name }) = parsed {
            let online = self.online_farmer_ids();
            let out = self.new_day_sync.on_barrier(
                farmer_id,
                &barrier_name,
                &online,
                &mut self.world_state,
                &mut self.clock,
            );
            actions.extend(self.apply_new_day_output(out));
        }
        actions
    }

    fn handle_request_passout(&mut self, peer_id: PeerId, payload: &[u8]) -> Vec<ServerAction> {
        let target_uid = RequestPassoutPayload::decode(payload)
            .map(|p| p.farmer_id)
            .unwrap_or(0);
        let Some(target_peer) = self.peer_by_farmer.get(&target_uid).copied().or(Some(peer_id))
        else {
            return Vec::new();
        };
        let bed_loc = self
            .farmhand_slots
            .get(&target_uid)
            .map(|f| f.last_sleep_location.clone())
            .unwrap_or_else(|| "FarmHouse".to_string());
        let resp = PassoutPayload {
            bed_location: bed_loc,
            bed_x: 10,
            bed_y: 9,
            has_bed: true,
        };
        vec![ServerAction::SendToPeer(
            target_peer,
            RawGameMessage::new(
                MessageType::Passout,
                DEFAULT_HOST_FARMER_ID,
                resp.encode(),
            ),
        )]
    }

    fn handle_ready_sync(&mut self, peer_id: PeerId, payload: &[u8]) -> Vec<ServerAction> {
        let Ok(ready_msg) = ReadySyncPayload::decode(payload) else {
            return Vec::new();
        };
        let Some(farmer_id) = self.online_by_peer.get(&peer_id).map(|p| p.farmer_id) else {
            return Vec::new();
        };
        let online = self.online_farmer_ids();
        let (outbound, finished_ids) = self
            .ready_sync
            .process_message(farmer_id, ready_msg, &online);
        let mut actions: Vec<ServerAction> = outbound
            .into_iter()
            .map(|p| {
                ServerAction::BroadcastAll(RawGameMessage::new(
                    MessageType::ReadySync,
                    DEFAULT_HOST_FARMER_ID,
                    p.encode(),
                ))
            })
            .collect();

        for check_id in finished_ids {
            actions.extend(self.handle_ready_check_finished(&check_id));
        }
        actions
    }

    fn handle_ready_check_finished(&mut self, check_id: &str) -> Vec<ServerAction> {
        match check_id {
            "sleep" if self.new_day_sync.phase() == NewDayPhase::Idle => self.start_new_day(),
            "ready_for_save" | "wakeup" => {
                let out = self.new_day_sync.on_ready_finished(check_id);
                self.apply_new_day_output(out)
            }
            _ => Vec::new(),
        }
    }

    fn handle_chest_hit_msg(&mut self, peer_id: PeerId, payload: &[u8]) -> Vec<ServerAction> {
        let farmer_id = self
            .online_by_peer
            .get(&peer_id)
            .map(|p| p.farmer_id)
            .unwrap_or(0);
        if let Ok(parsed) = ChestHitSyncPayload::decode(payload) {
            handle_chest_hit(farmer_id, &parsed);
        }
        Vec::new()
    }

    fn handle_farmhand_request(
        &mut self,
        peer_id: PeerId,
        addr: SocketAddr,
        payload: &[u8],
    ) -> Vec<ServerAction> {
        let c2s = PlayerIntroductionC2S::decode(payload);
        let Ok((_client_net_id, uid, xml_bytes, raw_fields)) =
            FarmerState::decode_connection_packet_lenient(&c2s.farmer_packet)
        else {
            warn!(peer_id = peer_id.0, "解析 msg02 C2S 失败，重发 msg09 拒绝");
            return vec![ServerAction::SendToPeer(
                peer_id,
                self.build_available_farmhands_msg(),
            )];
        };

        if !self.farmhand_slots.contains_key(&uid) || self.peer_by_farmer.contains_key(&uid) {
            warn!(
                peer_id = peer_id.0,
                uid, "请求的农夫槽位不存在或已在线，重发 msg09 拒绝"
            );
            return vec![ServerAction::SendToPeer(
                peer_id,
                self.build_available_farmhands_msg(),
            )];
        }

        let fh = self.farmhand_slots.get_mut(&uid).unwrap();
        if !xml_bytes.is_empty() {
            fh.xml_bytes = xml_bytes;
        }
        if !raw_fields.is_empty() {
            fh.raw_fields_override = Some(raw_fields);
        }
        let target_loc = fh.disconnect_location.clone();
        let target_name = if fh.name.is_empty() {
            format!("Farmer_{uid}")
        } else {
            fh.name.clone()
        };

        let assigned_net_id = (self.clock.add_new_peer() & 0xFF) as u8;
        let user_name = addr.ip().to_string();
        let was_empty = self.online_by_peer.is_empty();
        self.online_by_peer.insert(
            peer_id,
            OnlinePeer {
                peer_id,
                farmer_id: uid,
                user_name: user_name.clone(),
                assigned_net_id,
            },
        );
        self.peer_by_farmer.insert(uid, peer_id);

        // 首位玩家进入且未手动暂停时，自动解除暂停
        if was_empty && !self.manual_paused {
            self.world_state.is_paused = false;
        }

        info!(
            peer_id = peer_id.0,
            uid,
            assigned_net_id,
            %user_name,
            name = %target_name,
            loc = %target_loc,
            "批准农夫进服请求，发送初始世界快照"
        );

        let mut actions = Vec::new();
        let fh_packet = self
            .farmhand_slots
            .get(&uid)
            .unwrap()
            .encode_connection_packet(assigned_net_id, &self.clock);

        // 1. 广播新玩家加入 msg 2 (S2C)
        let s2c_join = RawGameMessage::new(
            MessageType::PlayerIntroduction,
            uid,
            PlayerIntroductionS2C {
                user_name: user_name.clone(),
                farmer_packet: fh_packet,
            }
            .encode(),
        );
        actions.push(ServerAction::BroadcastExcept(peer_id, s2c_join));

        // 2. 下发全部常驻地点 msg 3（Farm, FarmCave, FarmHouse, Greenhouse）
        let mut matched_current = false;
        for loc in self.locations.always_active_locations() {
            let force_current = loc.name == target_loc;
            if force_current {
                matched_current = true;
            }
            let loc_payload = LocationIntroductionPayload {
                force_current,
                location_root_bytes: loc.encode_connection_packet(assigned_net_id, &self.clock),
            };
            actions.push(ServerAction::SendToPeer(
                peer_id,
                RawGameMessage::new(
                    MessageType::LocationIntroduction,
                    DEFAULT_HOST_FARMER_ID,
                    loc_payload.encode(),
                ),
            ));
        }
        if !matched_current {
            let loc = self.locations.get_or_create(&target_loc, false);
            let loc_payload = LocationIntroductionPayload {
                force_current: true,
                location_root_bytes: loc.encode_connection_packet(assigned_net_id, &self.clock),
            };
            actions.push(ServerAction::SendToPeer(
                peer_id,
                RawGameMessage::new(
                    MessageType::LocationIntroduction,
                    DEFAULT_HOST_FARMER_ID,
                    loc_payload.encode(),
                ),
            ));
        }

        // 3. 下发 msg 1 (serverIntroduction)
        let intro = ServerIntroductionPayload {
            server_host_bytes: self
                .host_farmer
                .encode_connection_packet(assigned_net_id, &self.clock),
            team_root_bytes: self
                .team
                .encode_connection_packet(assigned_net_id, &self.clock),
            world_state_bytes: self
                .world_state
                .encode_connection_packet(assigned_net_id, &self.clock),
        };
        actions.push(ServerAction::SendToPeer(
            peer_id,
            RawGameMessage::new(
                MessageType::ServerIntroduction,
                DEFAULT_HOST_FARMER_ID,
                intro.encode(),
            ),
        ));

        // 4. 补发其他在线玩家的 msg 2 (S2C)
        for other in self.online_by_peer.values() {
            if other.peer_id == peer_id {
                continue;
            }
            if let Some(other_fh) = self.farmhand_slots.get(&other.farmer_id) {
                let pkt = other_fh.encode_connection_packet(other.assigned_net_id, &self.clock);
                actions.push(ServerAction::SendToPeer(
                    peer_id,
                    RawGameMessage::new(
                        MessageType::PlayerIntroduction,
                        other.farmer_id,
                        PlayerIntroductionS2C {
                            user_name: other.user_name.clone(),
                            farmer_packet: pkt,
                        }
                        .encode(),
                    ),
                ));
            }
        }

        // 5. 广播欢迎消息并定向提示本玩家 ID 与指令前缀
        actions.push(ServerAction::BroadcastExcept(
            peer_id,
            RawGameMessage::new(
                MessageType::ChatMessage,
                DEFAULT_HOST_FARMER_ID,
                ChatMessagePayload {
                    recipient_id: ALL_PLAYERS,
                    language_code: 0,
                    message: format!("{target_name} joined StardewServer."),
                }
                .encode(),
            ),
        ));
        let welcome = if self.is_admin(uid) {
            format!(
                "Welcome! Your ID is {uid} [ADMIN]. Use !help for commands (!pause, !resume, !settime, !sleep, !save, !kick, !admin)."
            )
        } else {
            format!(
                "Welcome! Your ID is {uid}. Use !help for commands (start server with --admin {uid} for admin privileges)."
            )
        };
        actions.push(ServerAction::SendToPeer(
            peer_id,
            RawGameMessage::new(
                MessageType::ChatMessage,
                DEFAULT_HOST_FARMER_ID,
                ChatMessagePayload {
                    recipient_id: uid,
                    language_code: 0,
                    message: welcome,
                }
                .encode(),
            ),
        ));

        actions
    }

    fn handle_farmer_delta(&mut self, peer_id: PeerId, msg: RawGameMessage) -> Vec<ServerAction> {
        if let Ok(parsed) = FarmerDeltaPayload::decode(&msg.payload) {
            if let Some(fh) = self.farmhand_slots.get_mut(&parsed.target_farmer_id) {
                let _ = fh.apply_delta_best_effort(&parsed.delta_bytes);
            }
        }
        vec![ServerAction::BroadcastExcept(peer_id, msg)]
    }

    fn handle_warp_farmer(&mut self, peer_id: PeerId, payload: &[u8]) -> Vec<ServerAction> {
        let Ok(warp) = WarpFarmerPayload::decode(payload) else {
            return Vec::new();
        };
        let Some(online) = self.online_by_peer.get(&peer_id).cloned() else {
            return Vec::new();
        };
        if let Some(fh) = self.farmhand_slots.get_mut(&online.farmer_id) {
            fh.current_location = warp.name.clone();
            fh.disconnect_location = warp.name.clone();
            fh.is_structure = warp.flags.is_structure();
            fh.position = Vector2 {
                x: warp.x as f32 * 64.0,
                y: warp.y as f32 * 64.0,
            };
            fh.disconnect_position = fh.position;
        }
        if warp.flags.needs_info() {
            let loc = self
                .locations
                .get_or_create(&warp.name, warp.flags.is_structure());
            let intro = LocationIntroductionPayload {
                force_current: false,
                location_root_bytes: loc.encode_connection_packet(online.assigned_net_id, &self.clock),
            };
            return vec![ServerAction::SendToPeer(
                peer_id,
                RawGameMessage::new(
                    MessageType::LocationIntroduction,
                    DEFAULT_HOST_FARMER_ID,
                    intro.encode(),
                ),
            )];
        }
        Vec::new()
    }

    fn handle_chat_message(&mut self, peer_id: PeerId, payload: &[u8]) -> Vec<ServerAction> {
        let Ok(chat) = ChatMessagePayload::decode(payload) else {
            return Vec::new();
        };
        let Some(sender) = self.online_by_peer.get(&peer_id).cloned() else {
            return Vec::new();
        };
        let trimmed = chat.message.trim();
        if let Some(cmd_body) = trimmed
            .strip_prefix('!')
            .or_else(|| trimmed.strip_prefix('/'))
        {
            if !cmd_body.trim().is_empty() {
                return self.execute_chat_command(peer_id, sender.farmer_id, cmd_body.trim());
            }
        }

        let outbound = RawGameMessage::new(
            MessageType::ChatMessage,
            sender.farmer_id,
            chat.encode(),
        );
        if chat.recipient_id == ALL_PLAYERS {
            vec![ServerAction::BroadcastExcept(peer_id, outbound)]
        } else if let Some(&target_peer) = self.peer_by_farmer.get(&chat.recipient_id) {
            if target_peer != peer_id {
                vec![ServerAction::SendToPeer(target_peer, outbound)]
            } else {
                Vec::new()
            }
        } else {
            Vec::new()
        }
    }

    fn execute_chat_command(
        &mut self,
        peer_id: PeerId,
        sender_uid: i64,
        cmd_body: &str,
    ) -> Vec<ServerAction> {
        let mut parts = cmd_body.split_whitespace();
        let verb = parts.next().unwrap_or("").to_ascii_lowercase();
        let is_admin = self.is_admin(sender_uid);
        let mut actions = Vec::new();
        let deny = || {
            format!(
                "Permission denied: farmer ID {sender_uid} is not an admin. Pass --admin {sender_uid} when starting server."
            )
        };

        let reply = match verb.as_str() {
            "whoami" => {
                let fh = &self.farmhand_slots[&sender_uid];
                let name = if fh.name.is_empty() {
                    format!("Farmer_{sender_uid}")
                } else {
                    fh.name.clone()
                };
                format!(
                    "Name={name}, ID={sender_uid}, Role={}, Location={}",
                    if is_admin { "ADMIN" } else { "PLAYER" },
                    fh.current_location
                )
            }
            "who" => {
                let mut entries: Vec<(i64, String)> = self
                    .online_by_peer
                    .values()
                    .map(|p| {
                        let fh = &self.farmhand_slots[&p.farmer_id];
                        let n = if fh.name.is_empty() {
                            format!("Farmer_{}", p.farmer_id)
                        } else {
                            fh.name.clone()
                        };
                        let tag = if self.is_admin(p.farmer_id) {
                            " [ADMIN]"
                        } else {
                            ""
                        };
                        (
                            p.farmer_id,
                            format!("{n}({}){tag}@{}", p.farmer_id, fh.current_location),
                        )
                    })
                    .collect();
                entries.sort_by_key(|(id, _)| *id);
                let names: Vec<String> = entries.into_iter().map(|(_, s)| s).collect();
                format!("Online ({}): {}", names.len(), names.join(", "))
            }
            "time" => {
                let season = match self.world_state.season {
                    0 => "Spring",
                    1 => "Summer",
                    2 => "Fall",
                    _ => "Winter",
                };
                format!(
                    "Year {} {} {}, {:02}:{:02}{}",
                    self.world_state.year,
                    season,
                    self.world_state.day_of_month,
                    self.world_state.time_of_day / 100,
                    self.world_state.time_of_day % 100,
                    if self.world_state.is_paused || self.manual_paused {
                        " [PAUSED]"
                    } else {
                        ""
                    }
                )
            }
            "pause" => {
                if !is_admin {
                    deny()
                } else {
                    self.manual_paused = true;
                    self.world_state.is_paused = true;
                    self.clock.tick();
                    actions.push(self.build_world_delta_action(WorldDeltaMask::PAUSE));
                    actions.push(ServerAction::BroadcastAll(RawGameMessage::new(
                        MessageType::ChatInfoMessage,
                        DEFAULT_HOST_FARMER_ID,
                        ChatInfoMessagePayload {
                            message_key: "Paused".to_string(),
                            args: Vec::new(),
                        }
                        .encode(),
                    )));
                    "World paused.".to_string()
                }
            }
            "resume" => {
                if !is_admin {
                    deny()
                } else {
                    self.manual_paused = false;
                    self.world_state.is_paused = self.online_by_peer.is_empty();
                    self.clock.tick();
                    actions.push(self.build_world_delta_action(WorldDeltaMask::PAUSE));
                    actions.push(ServerAction::BroadcastAll(RawGameMessage::new(
                        MessageType::ChatInfoMessage,
                        DEFAULT_HOST_FARMER_ID,
                        ChatInfoMessagePayload {
                            message_key: "Resumed".to_string(),
                            args: Vec::new(),
                        }
                        .encode(),
                    )));
                    "World resumed.".to_string()
                }
            }
            "settime" => {
                if !is_admin {
                    deny()
                } else if let Some(Ok(t)) = parts.next().map(str::parse::<i32>) {
                    if (600..=2600).contains(&t) && t % 100 < 60 && t % 10 == 0 {
                        self.world_state.time_of_day = t;
                        self.clock_accum_ticks = 0;
                        self.clock.tick();
                        actions.push(self.build_world_delta_action(WorldDeltaMask::TIME));
                        format!("Time set to {:02}:{:02}.", t / 100, t % 100)
                    } else {
                        "Usage: !settime <600..2600 step 10, HHMM>".to_string()
                    }
                } else {
                    "Usage: !settime <600..2600 step 10, HHMM>".to_string()
                }
            }
            "sleep" => {
                if !is_admin {
                    deny()
                } else {
                    let start_actions = self.start_new_day();
                    if start_actions.is_empty() {
                        "NewDay sync already in progress.".to_string()
                    } else {
                        actions.extend(start_actions);
                        "Starting NewDay sync...".to_string()
                    }
                }
            }
            "save" => {
                if !is_admin {
                    deny()
                } else {
                    match self.save_to_disk() {
                        Ok(true) => "World saved.".to_string(),
                        Ok(false) => "Save disabled (no --save-dir configured).".to_string(),
                        Err(err) => format!("Save failed: {err}"),
                    }
                }
            }
            "kick" => {
                if !is_admin {
                    deny()
                } else if let Some(Ok(target_uid)) = parts.next().map(str::parse::<i64>) {
                    if target_uid == sender_uid {
                        "Cannot kick yourself.".to_string()
                    } else if let Some(&target_peer) = self.peer_by_farmer.get(&target_uid) {
                        let reason_words: Vec<&str> = parts.collect();
                        let reason = if reason_words.is_empty() {
                            "Kicked by admin.".to_string()
                        } else {
                            reason_words.join(" ")
                        };
                        actions.push(ServerAction::KickPeer(target_peer, reason.clone()));
                        format!("Kicked farmer {target_uid}: {reason}")
                    } else {
                        format!("Farmer {target_uid} is not online.")
                    }
                } else {
                    "Usage: !kick <farmer_id> [reason]".to_string()
                }
            }
            "admin" => {
                if !is_admin {
                    deny()
                } else {
                    match parts.next().unwrap_or("list").to_ascii_lowercase().as_str() {
                        "list" => {
                            let ids: Vec<String> =
                                self.admin_ids.iter().map(i64::to_string).collect();
                            format!("Admins ({}): {}", ids.len(), ids.join(", "))
                        }
                        "add" => {
                            if let Some(Ok(target_uid)) = parts.next().map(str::parse::<i64>) {
                                self.admin_ids.insert(target_uid);
                                format!("Added admin {target_uid}.")
                            } else {
                                "Usage: !admin add <farmer_id>".to_string()
                            }
                        }
                        "remove" => {
                            if let Some(Ok(target_uid)) = parts.next().map(str::parse::<i64>) {
                                if self.admin_ids.remove(&target_uid) {
                                    if self.admin_ids.is_empty() {
                                        format!("Removed admin {target_uid}. Warning: no admins remain.")
                                    } else {
                                        format!("Removed admin {target_uid}.")
                                    }
                                } else {
                                    format!("Farmer {target_uid} is not an admin.")
                                }
                            } else {
                                "Usage: !admin remove <farmer_id>".to_string()
                            }
                        }
                        _ => "Usage: !admin <list|add <id>|remove <id>>".to_string(),
                    }
                }
            }
            _ => {
                if is_admin {
                    "Commands (use ! prefix): !whoami, !who, !time, !help, !pause, !resume, !settime, !sleep, !save, !kick, !admin".to_string()
                } else {
                    "Commands (use ! prefix): !whoami, !who, !time, !help (admin: !pause, !resume, !settime, !sleep, !save, !kick, !admin)".to_string()
                }
            }
        };

        actions.push(ServerAction::SendToPeer(
            peer_id,
            RawGameMessage::new(
                MessageType::ChatMessage,
                DEFAULT_HOST_FARMER_ID,
                ChatMessagePayload {
                    recipient_id: sender_uid,
                    language_code: 0,
                    message: reply,
                }
                .encode(),
            ),
        ));
        actions
    }

    /// 处理玩家断线：释放互斥锁、重收敛 `ReadySynchronizer` / `NewDaySynchronizer`、保留槽位数据。
    pub fn on_peer_disconnected(&mut self, peer_id: PeerId) -> Vec<ServerAction> {
        let Some(online) = self.online_by_peer.remove(&peer_id) else {
            return Vec::new();
        };
        self.peer_by_farmer.remove(&online.farmer_id);
        self.clock.remove_peer(online.assigned_net_id as usize);
        self.mutexes.release_all_for_farmer(online.farmer_id);
        if let Some(fh) = self.farmhand_slots.get_mut(&online.farmer_id) {
            fh.disconnect_day = self.world_state.days_played;
        }
        if self.online_by_peer.is_empty() {
            self.world_state.is_paused = true;
            self.clock_accum_ticks = 0;
            self.passout_grace_ticks = 0;
        }

        let mut actions = vec![ServerAction::BroadcastExcept(
            peer_id,
            RawGameMessage::new(MessageType::Disconnecting, online.farmer_id, Vec::new()),
        )];

        let remaining_online = self.online_farmer_ids();
        let (ready_msgs, finished_ids) = self
            .ready_sync
            .on_farmer_disconnected(online.farmer_id, &remaining_online);
        for p in ready_msgs {
            actions.push(ServerAction::BroadcastAll(RawGameMessage::new(
                MessageType::ReadySync,
                DEFAULT_HOST_FARMER_ID,
                p.encode(),
            )));
        }
        for cid in finished_ids {
            actions.extend(self.handle_ready_check_finished(&cid));
        }

        let nd_out = self.new_day_sync.on_player_disconnected(
            online.farmer_id,
            &remaining_online,
            &mut self.world_state,
            &mut self.clock,
        );
        actions.extend(self.apply_new_day_output(nd_out));

        info!(
            peer_id = peer_id.0,
            uid = online.farmer_id,
            online = remaining_online.len(),
            "玩家已断开，锁已释放且槽位数据已保留支持重连"
        );
        actions
    }

    /// 列出全部已在线 peer 句柄。
    pub fn online_peers(&self) -> Vec<PeerId> {
        self.online_by_peer.keys().copied().collect()
    }

    /// 列出除指定 peer 外的全部已在线 peer 句柄。
    pub fn online_peers_except(&self, except: PeerId) -> Vec<PeerId> {
        self.online_by_peer
            .keys()
            .copied()
            .filter(|&id| id != except)
            .collect()
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::new_day::NEW_DAY_BARRIERS;
    use protocol::WarpFlags;

    #[test]
    fn m3_full_day_sleep_new_day_and_persistence() {
        let tmp_dir = std::env::temp_dir().join(format!(
            "stardew_m3_test_{}_{}",
            std::process::id(),
            std::time::SystemTime::now()
                .duration_since(std::time::UNIX_EPOCH)
                .unwrap()
                .as_nanos()
        ));

        let mut world = SessionWorld::new(SessionConfig {
            farmhand_count: 2,
            precustomized: true,
            ten_minute_ms: 100, // 6 ticks = 10 分钟
            save_dir: Some(tmp_dir.clone()),
            ..SessionConfig::default()
        });
        // 无人在线时自动暂停
        assert!(world.world_state.is_paused);
        assert!(world.tick().is_empty());

        let p1 = PeerId(1);
        let p2 = PeerId(2);
        let a1: SocketAddr = "127.0.0.1:50001".parse().unwrap();
        let a2: SocketAddr = "127.0.0.1:50002".parse().unwrap();

        let c2s_1 = FarmerState::new(1001, "Alice", "Stardew", 1, true)
            .encode_connection_packet(0, &NetClock::new());
        let c2s_2 = FarmerState::new(1002, "Bob", "Stardew", 1, true)
            .encode_connection_packet(0, &NetClock::new());
        let _ = world.on_game_message(p1, a1, RawGameMessage::new(MessageType::PlayerIntroduction, 1001, c2s_1));
        let _ = world.on_game_message(p2, a2, RawGameMessage::new(MessageType::PlayerIntroduction, 1002, c2s_2));
        assert!(!world.world_state.is_paused);

        // 推进 6 tick 触发一次 10 分钟 worldDelta
        let mut saw_time_delta = false;
        for _ in 0..6 {
            let acts = world.tick();
            if acts.iter().any(|a| matches!(a, ServerAction::BroadcastAll(m) if m.message_type == 12)) {
                saw_time_delta = true;
            }
        }
        assert!(saw_time_delta);
        assert_eq!(world.world_state.time_of_day, 610);

        // msg 28 -> msg 29
        let po = world.on_game_message(
            p1,
            a1,
            RawGameMessage::new(
                MessageType::RequestPassout,
                1001,
                RequestPassoutPayload { farmer_id: 1001 }.encode(),
            ),
        );
        assert!(matches!(&po[0], ServerAction::SendToPeer(p, m) if *p == p1 && m.message_type == 29));

        // 双方完成 sleep 两阶段检查 -> 触发 msg 30
        let _ = world.on_game_message(p1, a1, RawGameMessage::new(MessageType::ReadySync, 1001, ReadySyncPayload::Ready { check_id: "sleep".into() }.encode()));
        let _ = world.on_game_message(p2, a2, RawGameMessage::new(MessageType::ReadySync, 1002, ReadySyncPayload::Ready { check_id: "sleep".into() }.encode()));
        let _ = world.on_game_message(p1, a1, RawGameMessage::new(MessageType::ReadySync, 1001, ReadySyncPayload::AcceptLock { check_id: "sleep".into(), lock_id: 1 }.encode()));
        let fin = world.on_game_message(p2, a2, RawGameMessage::new(MessageType::ReadySync, 1002, ReadySyncPayload::AcceptLock { check_id: "sleep".into(), lock_id: 1 }.encode()));
        assert!(fin.iter().any(|a| matches!(a, ServerAction::BroadcastAll(m) if m.message_type == 30)));
        assert_eq!(world.new_day_sync.phase(), NewDayPhase::RunningBarriers);

        // 依次发送全部 21 个命名屏障，验证发出 4 个夜间变量与 Day 2 worldDelta
        let mut vars_seen = Vec::new();
        for &barrier in &NEW_DAY_BARRIERS {
            let _ = world.on_game_message(p1, a1, RawGameMessage::new(MessageType::NewDaySync, 1001, NewDaySyncPayload::barrier(barrier).encode()));
            let out = world.on_game_message(p2, a2, RawGameMessage::new(MessageType::NewDaySync, 1002, NewDaySyncPayload::barrier(barrier).encode()));
            for act in out {
                if let ServerAction::BroadcastAll(m) = act {
                    if m.message_type == 14 {
                        if let Ok(NewDaySyncPayload::Var { var_name, .. }) = NewDaySyncPayload::decode(&m.payload) {
                            vars_seen.push(var_name);
                        }
                    }
                }
            }
        }
        assert_eq!(
            vars_seen,
            vec!["seed", "weddingsToday", "additional_shipped_items", "farmEvent"]
        );
        assert_eq!(world.world_state.day_of_month, 2);
        assert_eq!(world.world_state.time_of_day, 600);
        assert_eq!(world.new_day_sync.phase(), NewDayPhase::WaitingForSave);

        // 完成 ready_for_save -> 自动保存 + saved=true
        let _ = world.on_game_message(p1, a1, RawGameMessage::new(MessageType::ReadySync, 1001, ReadySyncPayload::Ready { check_id: "ready_for_save".into() }.encode()));
        let _ = world.on_game_message(p2, a2, RawGameMessage::new(MessageType::ReadySync, 1002, ReadySyncPayload::Ready { check_id: "ready_for_save".into() }.encode()));
        let _ = world.on_game_message(p1, a1, RawGameMessage::new(MessageType::ReadySync, 1001, ReadySyncPayload::AcceptLock { check_id: "ready_for_save".into(), lock_id: 1 }.encode()));
        let saved_acts = world.on_game_message(p2, a2, RawGameMessage::new(MessageType::ReadySync, 1002, ReadySyncPayload::AcceptLock { check_id: "ready_for_save".into(), lock_id: 1 }.encode()));
        assert!(saved_acts.iter().any(|a| matches!(a, ServerAction::BroadcastAll(m) if m.message_type == 14 && matches!(NewDaySyncPayload::decode(&m.payload), Ok(NewDaySyncPayload::Var { var_name, .. }) if var_name == "saved"))));

        // 完成 wakeup -> finished=true & 回到 Idle
        let _ = world.on_game_message(p1, a1, RawGameMessage::new(MessageType::ReadySync, 1001, ReadySyncPayload::Ready { check_id: "wakeup".into() }.encode()));
        let _ = world.on_game_message(p2, a2, RawGameMessage::new(MessageType::ReadySync, 1002, ReadySyncPayload::Ready { check_id: "wakeup".into() }.encode()));
        let _ = world.on_game_message(p1, a1, RawGameMessage::new(MessageType::ReadySync, 1001, ReadySyncPayload::AcceptLock { check_id: "wakeup".into(), lock_id: 1 }.encode()));
        let wake_acts = world.on_game_message(p2, a2, RawGameMessage::new(MessageType::ReadySync, 1002, ReadySyncPayload::AcceptLock { check_id: "wakeup".into(), lock_id: 1 }.encode()));
        assert!(wake_acts.iter().any(|a| matches!(a, ServerAction::BroadcastAll(m) if m.message_type == 14 && matches!(NewDaySyncPayload::decode(&m.payload), Ok(NewDaySyncPayload::Var { var_name, .. }) if var_name == "finished"))));
        assert_eq!(world.new_day_sync.phase(), NewDayPhase::Idle);

        // 重建世界并从存档恢复
        let _ = world.on_game_message(
            p1,
            a1,
            RawGameMessage::new(
                MessageType::WarpFarmer,
                1001,
                WarpFarmerPayload {
                    x: 10,
                    y: 20,
                    name: "Town".into(),
                    flags: WarpFlags(WarpFlags::NEEDS_INFO),
                }
                .encode(),
            ),
        );
        assert!(world.save_to_disk().unwrap());
        let restored = SessionWorld::new(SessionConfig {
            save_dir: Some(tmp_dir.clone()),
            ..SessionConfig::default()
        });
        assert_eq!(restored.world_state.day_of_month, 2);
        assert_eq!(restored.farmhand_slots[&1001].disconnect_location, "Town");
        let _ = std::fs::remove_dir_all(&tmp_dir);
    }

    #[test]
    fn always_active_locations_warp_and_admin_commands() {
        let tmp_dir = std::env::temp_dir().join(format!(
            "stardew_admin_test_{}_{}",
            std::process::id(),
            std::time::SystemTime::now()
                .duration_since(std::time::UNIX_EPOCH)
                .unwrap()
                .as_nanos()
        ));

        let mut world = SessionWorld::new(SessionConfig {
            farmhand_count: 2,
            precustomized: true,
            save_dir: Some(tmp_dir.clone()),
            admin_ids: vec![1001],
            ..SessionConfig::default()
        });
        let p1 = PeerId(1);
        let p2 = PeerId(2);
        let a1: SocketAddr = "127.0.0.1:50101".parse().unwrap();
        let a2: SocketAddr = "127.0.0.1:50102".parse().unwrap();

        let c2s_1 = FarmerState::new(1001, "Alice", "Stardew", 1, true)
            .encode_connection_packet(0, &NetClock::new());
        let c2s_2 = FarmerState::new(1002, "Bob", "Stardew", 1, true)
            .encode_connection_packet(0, &NetClock::new());
        let join_acts = world.on_game_message(
            p1,
            a1,
            RawGameMessage::new(MessageType::PlayerIntroduction, 1001, c2s_1),
        );
        let loc_msgs: Vec<_> = join_acts
            .iter()
            .filter_map(|a| match a {
                ServerAction::SendToPeer(p, m) if *p == p1 && m.message_type == 3 => {
                    let payload = protocol::LocationIntroductionPayload::decode(&m.payload).unwrap();
                    let (_lid, loc) =
                        crate::location::LocationState::decode_connection_packet(
                            &payload.location_root_bytes,
                        )
                        .unwrap();
                    Some((loc.name, payload.force_current))
                }
                _ => None,
            })
            .collect();
        assert_eq!(loc_msgs.len(), 4);
        assert!(loc_msgs.contains(&("Farm".into(), true)));
        assert!(loc_msgs.contains(&("FarmCave".into(), false)));
        assert!(loc_msgs.contains(&("FarmHouse".into(), false)));
        assert!(loc_msgs.contains(&("Greenhouse".into(), false)));
        // 进服定向欢迎消息包含 farmer_id 与 ADMIN 标记
        assert!(join_acts.iter().any(|a| match a {
            ServerAction::SendToPeer(p, m) if *p == p1 && m.message_type == 10 => {
                let c = ChatMessagePayload::decode(&m.payload).unwrap();
                c.recipient_id == 1001 && c.message.contains("1001") && c.message.contains("ADMIN")
            }
            _ => false,
        }));

        let _ = world.on_game_message(
            p2,
            a2,
            RawGameMessage::new(MessageType::PlayerIntroduction, 1002, c2s_2),
        );

        // 切图 msg 5 (Town, NEEDS_INFO) 返回含 16 扇 doors 的 Town msg 3
        let warp_acts = world.on_game_message(
            p1,
            a1,
            RawGameMessage::new(
                MessageType::WarpFarmer,
                1001,
                WarpFarmerPayload {
                    x: 0,
                    y: 54,
                    name: "Town".into(),
                    flags: WarpFlags(WarpFlags::NEEDS_INFO),
                }
                .encode(),
            ),
        );
        assert!(warp_acts.iter().any(|a| match a {
            ServerAction::SendToPeer(p, m) if *p == p1 && m.message_type == 3 => {
                let payload = protocol::LocationIntroductionPayload::decode(&m.payload).unwrap();
                let (_lid, loc) = crate::location::LocationState::decode_connection_packet(
                    &payload.location_root_bytes,
                )
                .unwrap();
                loc.name == "Town" && loc.doors.len() == 16 && !loc.warps.is_empty()
            }
            _ => false,
        }));

        let send_chat = |w: &mut SessionWorld, peer: PeerId, uid: i64, text: &str| {
            let addr = if peer == p1 { a1 } else { a2 };
            w.on_game_message(
                peer,
                addr,
                RawGameMessage::new(
                    MessageType::ChatMessage,
                    uid,
                    ChatMessagePayload {
                        recipient_id: ALL_PLAYERS,
                        language_code: 0,
                        message: text.to_string(),
                    }
                    .encode(),
                ),
            )
        };

        // 公开指令所有人可用且不广播原文
        let whoami_p2 = send_chat(&mut world, p2, 1002, "!whoami");
        assert_eq!(whoami_p2.len(), 1);
        assert!(matches!(&whoami_p2[0], ServerAction::SendToPeer(p, m) if *p == p2 && ChatMessagePayload::decode(&m.payload).unwrap().message.contains("ID=1002")));

        // 非管理员执行管理指令全部被拒且不修改世界状态
        for cmd in [
            "!pause",
            "!resume",
            "!settime 1200",
            "!sleep",
            "!save",
            "!kick 1001",
            "!admin add 1002",
        ] {
            let acts = send_chat(&mut world, p2, 1002, cmd);
            assert_eq!(acts.len(), 1, "命令 {cmd} 不应广播");
            match &acts[0] {
                ServerAction::SendToPeer(p, m) if *p == p2 && m.message_type == 10 => {
                    let msg = ChatMessagePayload::decode(&m.payload).unwrap().message;
                    assert!(msg.contains("Permission denied"), "cmd={cmd}, msg={msg}");
                }
                other => panic!("意外动作: {other:?}"),
            }
        }
        assert!(!world.world_state.is_paused);
        assert_eq!(world.world_state.time_of_day, 600);

        // 管理员 !pause / !resume 发出 msg 12 + msg 15
        let pause_acts = send_chat(&mut world, p1, 1001, "!pause");
        assert!(world.world_state.is_paused);
        assert!(pause_acts.iter().any(|a| matches!(a, ServerAction::BroadcastAll(m) if m.message_type == 12)));
        assert!(pause_acts.iter().any(|a| matches!(a, ServerAction::BroadcastAll(m) if m.message_type == 15 && ChatInfoMessagePayload::decode(&m.payload).unwrap().message_key == "Paused")));

        let resume_acts = send_chat(&mut world, p1, 1001, "!resume");
        assert!(!world.world_state.is_paused);
        assert!(resume_acts.iter().any(|a| matches!(a, ServerAction::BroadcastAll(m) if m.message_type == 12)));
        assert!(resume_acts.iter().any(|a| matches!(a, ServerAction::BroadcastAll(m) if m.message_type == 15 && ChatInfoMessagePayload::decode(&m.payload).unwrap().message_key == "Resumed")));

        // 管理员 !admin add 1002 后立即生效且持久化保存
        let _ = send_chat(&mut world, p1, 1001, "!admin add 1002");
        assert!(world.is_admin(1002));
        let p2_pause = send_chat(&mut world, p2, 1002, "!pause");
        assert!(world.world_state.is_paused);
        assert!(p2_pause.iter().any(|a| matches!(a, ServerAction::BroadcastAll(m) if m.message_type == 15)));

        // !kick 发射 KickPeer
        let kick_acts = send_chat(&mut world, p1, 1001, "!kick 1002 bye");
        assert!(kick_acts.iter().any(|a| matches!(a, ServerAction::KickPeer(p, r) if *p == p2 && r == "bye")));

        // 重载存档验证 admin_ids 保留
        assert!(world.save_to_disk().unwrap());
        let reloaded = SessionWorld::new(SessionConfig {
            save_dir: Some(tmp_dir.clone()),
            ..SessionConfig::default()
        });
        assert!(reloaded.is_admin(1001));
        assert!(reloaded.is_admin(1002));
        let _ = std::fs::remove_dir_all(&tmp_dir);
    }
}
