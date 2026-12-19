//! M2 + M3 独立无头服务器主循环（时钟推进、过夜结算、存档持久化与优雅停服）。

use std::collections::HashMap;
use std::net::SocketAddr;
use std::path::PathBuf;
use std::time::Duration;

use anyhow::{Context, Result};
use lidgren::{LidgrenConfig, LidgrenEvent, LidgrenServer, LidgrenServerHandle, PeerId};
use protocol::{
    decode_lidgren_frames, decode_summary, ConnectionMessagePayload, Direction, MessageType,
    PlayerIntroductionC2S, RawGameMessage, APP_IDENTIFIER, DEFAULT_HOST_FARMER_ID, DEFAULT_MTU,
    MAX_CONNECTIONS, PROTOCOL_VERSION,
};
use tracing::{info, warn};
use world::{ServerAction, SessionConfig, SessionWorld};

/// `run` 子命令配置。
#[derive(Debug, Clone)]
pub struct AppConfig {
    pub bind: SocketAddr,
    pub server_name: String,
    pub farm_name: String,
    pub year: i32,
    pub season: i32,
    pub day: i32,
    pub farmhands: usize,
    pub precustomized: bool,
    pub ten_minute_ms: u64,
    pub save_dir: Option<PathBuf>,
    pub admins: Vec<i64>,
    pub wait_message: Option<String>,
    pub farmhands_fixture: Option<PathBuf>,
    pub reoffer_on_reject: bool,
}

/// 启动并运行 M3 无头服务器直至收到 `Ctrl+C`。
pub async fn run_server(cfg: AppConfig) -> Result<()> {
    let fixture_bytes = if let Some(ref fixture_path) = cfg.farmhands_fixture {
        let bytes = std::fs::read(fixture_path)
            .with_context(|| format!("读取农夫列表 fixture 失败: {}", fixture_path.display()))?;
        info!(path = %fixture_path.display(), len = bytes.len(), "已加载 availableFarmhands fixture（M1 兼容模式）");
        Some(bytes)
    } else {
        None
    };

    let mut world = SessionWorld::new(SessionConfig {
        farm_name: cfg.farm_name.clone(),
        year: cfg.year,
        season: cfg.season,
        day: cfg.day,
        farmhand_count: cfg.farmhands,
        precustomized: cfg.precustomized,
        ten_minute_ms: cfg.ten_minute_ms,
        save_dir: cfg.save_dir.clone(),
        admin_ids: cfg.admins.clone(),
    });
    let mut peer_addrs: HashMap<PeerId, SocketAddr> = HashMap::new();

    let lidgren_cfg = LidgrenConfig {
        bind_addr: cfg.bind,
        app_identifier: APP_IDENTIFIER.to_string(),
        protocol_version: PROTOCOL_VERSION.to_string(),
        server_name: cfg.server_name.clone(),
        mtu: DEFAULT_MTU,
        max_connections: MAX_CONNECTIONS,
        ..LidgrenConfig::default()
    };

    let (handle, mut event_rx, server) = LidgrenServer::bind(lidgren_cfg).await?;
    let local_addr = handle.local_addr();
    let server_task = tokio::spawn(server.run());

    info!(
        addr = %local_addr,
        protocol = PROTOCOL_VERSION,
        server_name = %cfg.server_name,
        farm_name = %cfg.farm_name,
        year = world.world_state.year,
        season = world.world_state.season,
        day = world.world_state.day_of_month,
        farmhands = cfg.farmhands,
        default_slot_ids = "1001..",
        admins = ?world.admin_ids,
        ten_minute_ms = cfg.ten_minute_ms,
        save_dir = ?cfg.save_dir,
        "StardewServer M3 已启动（按 Ctrl+C 保存并优雅停止）"
    );

    let mut tick = tokio::time::interval(Duration::from_micros(16_667));
    tick.set_missed_tick_behavior(tokio::time::MissedTickBehavior::Skip);

    let ctrl_c = tokio::signal::ctrl_c();
    tokio::pin!(ctrl_c);

    loop {
        tokio::select! {
            _ = &mut ctrl_c => {
                info!("收到退出信号，正在保存进度并关闭服务器...");
                if fixture_bytes.is_none() {
                    if let Err(err) = world.save_to_disk() {
                        warn!(error = %err, "停服自动保存失败");
                    }
                }
                let _ = handle.shutdown("Server shutting down...");
                break;
            }
            _ = tick.tick() => {
                if fixture_bytes.is_none() {
                    let actions = world.tick();
                    dispatch_actions(&handle, &world, actions);
                }
            }
            ev_opt = event_rx.recv() => {
                let Some(ev) = ev_opt else {
                    break;
                };
                match ev {
                    LidgrenEvent::Connected { peer_id, addr, remote_unique_id, connection_id } => {
                        peer_addrs.insert(peer_id, addr);
                        info!(
                            peer_id = peer_id.0,
                            addr = %addr,
                            remote_unique_id,
                            %connection_id,
                            "新客户端完成握手"
                        );
                        if let Some(ref wait_key) = cfg.wait_message {
                            let wait_msg = RawGameMessage::new(
                                MessageType::ConnectionMessage,
                                DEFAULT_HOST_FARMER_ID,
                                ConnectionMessagePayload { translation_key: wait_key.clone() }.encode(),
                            );
                            let _ = handle.send_reliable(peer_id, wait_msg.encode_for_lidgren());
                        }
                        if let Some(ref raw_fixture) = fixture_bytes {
                            let msg = RawGameMessage::new(
                                MessageType::AvailableFarmhands,
                                DEFAULT_HOST_FARMER_ID,
                                raw_fixture.clone(),
                            );
                            let wire = msg.encode_for_lidgren();
                            info!(peer_id = peer_id.0, wire_len = wire.len(), "下发 fixture msg09(availableFarmhands)");
                            let _ = handle.send_reliable(peer_id, wire);
                        } else {
                            let actions = world.on_peer_connected(peer_id, addr);
                            dispatch_actions(&handle, &world, actions);
                        }
                    }
                    LidgrenEvent::Data { peer_id, payload } => {
                        let addr = peer_addrs
                            .get(&peer_id)
                            .copied()
                            .unwrap_or_else(|| "127.0.0.1:0".parse().unwrap());
                        match decode_lidgren_frames(&payload) {
                            Ok(frames) => {
                                for frame in frames {
                                    let msg = frame.message;
                                    info!(
                                        peer_id = peer_id.0,
                                        wire_len = frame.wire_len,
                                        lz4 = frame.was_compressed,
                                        "{}",
                                        decode_summary(&msg, Direction::C2S)
                                    );
                                    if let Some(ref raw_fixture) = fixture_bytes {
                                        if msg.kind() == Some(MessageType::PlayerIntroduction) {
                                            let p = PlayerIntroductionC2S::decode(&msg.payload);
                                            if let Ok((local_id, xml)) = p.extract_farmer_xml() {
                                                info!(peer_id = peer_id.0, local_id, xml_len = xml.len(), "收到选角请求 Farmer XML");
                                            }
                                            if cfg.reoffer_on_reject {
                                                let reoffer = RawGameMessage::new(
                                                    MessageType::AvailableFarmhands,
                                                    DEFAULT_HOST_FARMER_ID,
                                                    raw_fixture.clone(),
                                                );
                                                let _ = handle.send_reliable(peer_id, reoffer.encode_for_lidgren());
                                            }
                                        }
                                    } else {
                                        let actions = world.on_game_message(peer_id, addr, msg);
                                        dispatch_actions(&handle, &world, actions);
                                    }
                                }
                            }
                            Err(err) => {
                                warn!(peer_id = peer_id.0, len = payload.len(), error = %err, "游戏消息帧解码失败");
                            }
                        }
                    }
                    LidgrenEvent::Disconnected { peer_id, reason } => {
                        peer_addrs.remove(&peer_id);
                        info!(peer_id = peer_id.0, %reason, "客户端已断开");
                        if fixture_bytes.is_none() {
                            let actions = world.on_peer_disconnected(peer_id);
                            dispatch_actions(&handle, &world, actions);
                        }
                    }
                }
            }
        }
    }

    let _ = server_task.await;
    info!("StardewServer 已停止");
    Ok(())
}

fn dispatch_actions(
    handle: &LidgrenServerHandle,
    world: &SessionWorld,
    actions: Vec<ServerAction>,
) {
    for action in actions {
        match action {
            ServerAction::SendToPeer(peer_id, msg) => {
                let wire = msg.encode_for_lidgren();
                info!(
                    peer_id = peer_id.0,
                    wire_len = wire.len(),
                    lz4 = wire.first() == Some(&protocol::LZ4_MAGIC),
                    "{}",
                    decode_summary(&msg, Direction::S2C)
                );
                let _ = handle.send_reliable(peer_id, wire);
            }
            ServerAction::BroadcastExcept(except, msg) => {
                let wire = msg.encode_for_lidgren();
                let targets = world.online_peers_except(except);
                if !targets.is_empty() {
                    info!(
                        except_peer = except.0,
                        targets = targets.len(),
                        wire_len = wire.len(),
                        "{}",
                        decode_summary(&msg, Direction::S2C)
                    );
                }
                for target in targets {
                    let _ = handle.send_reliable(target, wire.clone());
                }
            }
            ServerAction::BroadcastAll(msg) => {
                let wire = msg.encode_for_lidgren();
                let targets = world.online_peers();
                if !targets.is_empty() {
                    info!(
                        targets = targets.len(),
                        wire_len = wire.len(),
                        "{}",
                        decode_summary(&msg, Direction::S2C)
                    );
                }
                for target in targets {
                    let _ = handle.send_reliable(target, wire.clone());
                }
            }
            ServerAction::KickPeer(peer_id, reason) => {
                let _ = handle.disconnect(peer_id, reason);
            }
        }
    }
}
