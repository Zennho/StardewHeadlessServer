//! 透明 UDP 协议代理与实时流量解码器。
//!
//! 原封不动转发客户端 ↔ 原版星露谷主机之间的所有 UDP 数据报，
//! 并使用双向 [`LidgrenInspector`] 旁路重组、解压与打印全部往来游戏消息摘要。

use std::collections::HashMap;
use std::net::SocketAddr;
use std::path::{Path, PathBuf};
use std::sync::Arc;

use anyhow::{Context, Result};
use lidgren::{InspectedPacket, LidgrenInspector};
use protocol::{decode_lidgren_frames, decode_summary, Direction};
use tokio::net::UdpSocket;
use tracing::{info, warn};

struct ClientTunnel {
    upstream_socket: Arc<UdpSocket>,
    c2s_inspector: LidgrenInspector,
    s2c_inspector: LidgrenInspector,
}

/// 运行透明 UDP 抓包代理直至收到 `Ctrl+C`。
pub async fn run_proxy(
    listen: SocketAddr,
    upstream: SocketAddr,
    dump_dir: Option<PathBuf>,
) -> Result<()> {
    if let Some(ref dir) = dump_dir {
        std::fs::create_dir_all(dir)
            .with_context(|| format!("创建 dump 目录失败: {}", dir.display()))?;
        info!(dir = %dir.display(), "将解码后的游戏消息原始帧落盘至目录");
    }

    let frontend = Arc::new(UdpSocket::bind(listen).await?);
    let actual_listen = frontend.local_addr()?;
    info!(listen = %actual_listen, upstream = %upstream, "透明 UDP 协议代理已启动（按 Ctrl+C 退出）");

    let (upstream_tx, mut upstream_rx) = tokio::sync::mpsc::unbounded_channel::<(SocketAddr, Vec<u8>)>();
    let mut tunnels: HashMap<SocketAddr, ClientTunnel> = HashMap::new();
    let mut recv_buf = vec![0u8; 4096];
    let mut dump_seq: u64 = 1;

    let ctrl_c = tokio::signal::ctrl_c();
    tokio::pin!(ctrl_c);

    loop {
        tokio::select! {
            _ = &mut ctrl_c => {
                info!("代理收到退出信号，停止转发");
                break;
            }
            res = frontend.recv_from(&mut recv_buf) => {
                let (len, client_addr) = res?;
                let data = &recv_buf[..len];

                if let std::collections::hash_map::Entry::Vacant(e) = tunnels.entry(client_addr) {
                    let up_sock = Arc::new(UdpSocket::bind("0.0.0.0:0").await?);
                    up_sock.connect(upstream).await?;
                    info!(client = %client_addr, "为新客户端建立上游转发通道");

                    let up_clone = Arc::clone(&up_sock);
                    let tx_clone = upstream_tx.clone();
                    tokio::spawn(async move {
                        let mut buf = vec![0u8; 4096];
                        loop {
                            match up_clone.recv(&mut buf).await {
                                Ok(n) => {
                                    if tx_clone.send((client_addr, buf[..n].to_vec())).is_err() {
                                        break;
                                    }
                                }
                                Err(err) => {
                                    warn!(client = %client_addr, error = %err, "上游 UDP 读取异常");
                                    break;
                                }
                            }
                        }
                    });

                    e.insert(ClientTunnel {
                        upstream_socket: up_sock,
                        c2s_inspector: LidgrenInspector::default(),
                        s2c_inspector: LidgrenInspector::default(),
                    });
                }

                let tunnel = tunnels.get_mut(&client_addr).unwrap();
                // 优先无延迟转发
                if let Err(err) = tunnel.upstream_socket.send(data).await {
                    warn!(client = %client_addr, error = %err, "向客户端上游转发失败");
                }
                inspect_and_log(
                    &mut tunnel.c2s_inspector,
                    data,
                    Direction::C2S,
                    client_addr,
                    dump_dir.as_deref(),
                    &mut dump_seq,
                );
            }
            Some((client_addr, data)) = upstream_rx.recv() => {
                // 优先无延迟回传客户端
                if let Err(err) = frontend.send_to(&data, client_addr).await {
                    warn!(client = %client_addr, error = %err, "向客户端回传失败");
                }
                if let Some(tunnel) = tunnels.get_mut(&client_addr) {
                    inspect_and_log(
                        &mut tunnel.s2c_inspector,
                        &data,
                        Direction::S2C,
                        client_addr,
                        dump_dir.as_deref(),
                        &mut dump_seq,
                    );
                }
            }
        }
    }
    Ok(())
}

fn inspect_and_log(
    inspector: &mut LidgrenInspector,
    datagram: &[u8],
    dir: Direction,
    client_addr: SocketAddr,
    dump_dir: Option<&Path>,
    dump_seq: &mut u64,
) {
    let dir_tag = match dir {
        Direction::C2S => "c2s",
        Direction::S2C => "s2c",
    };
    let events = match inspector.inspect_datagram(datagram) {
        Ok(ev) => ev,
        Err(err) => {
            warn!(%client_addr, dir = dir_tag, error = %err, "Lidgren 旁路解析失败");
            return;
        }
    };

    for ev in events {
        match ev {
            InspectedPacket::GameData { payload } => {
                if let Ok(frames) = decode_lidgren_frames(&payload) {
                    for frame in frames {
                        let summary = decode_summary(&frame.message, dir);
                        info!(
                            %client_addr,
                            wire_len = frame.wire_len,
                            lz4 = frame.was_compressed,
                            "{summary}"
                        );
                        if let Some(dir_path) = dump_dir {
                            let name = frame
                                .message
                                .kind()
                                .map(|k| k.as_name())
                                .unwrap_or("unknown");
                            let file_name = format!(
                                "{dir_tag}_{:04}_msg{:02}_{name}.bin",
                                *dump_seq, frame.message.message_type
                            );
                            *dump_seq += 1;
                            let raw_msg = frame.message.encode();
                            if let Err(err) = std::fs::write(dir_path.join(&file_name), &raw_msg) {
                                warn!(file = %file_name, error = %err, "落盘消息帧失败");
                            }
                        }
                    }
                } else {
                    warn!(%client_addr, dir = dir_tag, len = payload.len(), "游戏消息帧解码失败");
                }
            }
            InspectedPacket::Ping(_) | InspectedPacket::Pong(_) | InspectedPacket::Acknowledge(_) => {}
            other => {
                info!(%client_addr, dir = dir_tag, event = ?other, "Lidgren 控制消息");
            }
        }
    }
}
