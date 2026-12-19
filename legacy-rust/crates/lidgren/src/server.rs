//! 异步 `LidgrenServer` 实现（兼容 `Lidgren.Network 2012.1.7.0` 与《星露谷物语》1.6.15）。

use std::collections::{HashMap, VecDeque};
use std::net::SocketAddr;
use std::sync::Arc;
use std::time::{Duration, Instant};

use rand::Rng;
use tokio::net::UdpSocket;
use tokio::sync::mpsc;
use tracing::{debug, info, warn};

use crate::error::{LidgrenError, Result};
use crate::fragment::{FragmentAssembler, FragmentSender};
use crate::handshake::{self, HandshakePayload};
use crate::packet::{
    decode_datagram, pack_datagrams, NetMessageType, RawPacket, HEADER_BYTE_SIZE,
    RELIABLE_ORDERED_CHANNEL_0,
};
use crate::reliable::{ReliableOrderedReceiver, ReliableSenderChannel};

/// 连接唯一句柄（本地自增）。
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash)]
pub struct PeerId(pub u64);

/// `LidgrenServer` 运行配置。
#[derive(Debug, Clone)]
pub struct LidgrenConfig {
    /// 绑定地址（默认 `0.0.0.0:24642`）。
    pub bind_addr: SocketAddr,
    /// 应用标识符（星露谷固定 `"StardewValley"`）。
    pub app_identifier: String,
    /// 发现响应返回的协议版本号（星露谷 1.6.15 为 `"1.6.15"`）。
    pub protocol_version: String,
    /// 发现响应返回的服务器名。
    pub server_name: String,
    /// 最大传输单元（星露谷覆盖为 `1200`）。
    pub mtu: usize,
    /// 最大并发连接数（星露谷默认 `playerLimit * 2 = 16`）。
    pub max_connections: usize,
    /// 心跳间隔（星露谷覆盖为 `5s`）。
    pub ping_interval: Duration,
    /// 连接超时时间（星露谷覆盖为 `30s`）。
    pub connection_timeout: Duration,
    /// 握手重发间隔（Lidgren 默认 `3s`）。
    pub resend_handshake_interval: Duration,
    /// 最大握手重发次数（Lidgren 默认 `5`）。
    pub max_handshake_attempts: u32,
}

impl Default for LidgrenConfig {
    fn default() -> Self {
        Self {
            bind_addr: "0.0.0.0:24642".parse().unwrap(),
            app_identifier: "StardewValley".to_string(),
            protocol_version: "1.6.15".to_string(),
            server_name: "StardewValley".to_string(),
            mtu: 1200,
            max_connections: 16,
            ping_interval: Duration::from_secs(5),
            connection_timeout: Duration::from_secs(30),
            resend_handshake_interval: Duration::from_secs(3),
            max_handshake_attempts: 5,
        }
    }
}

/// 服务端向上层抛出的网络事件。
#[derive(Debug, Clone)]
pub enum LidgrenEvent {
    /// 新客户端完成三步握手并进入 `Connected` 状态。
    Connected {
        peer_id: PeerId,
        addr: SocketAddr,
        remote_unique_id: i64,
        connection_id: String,
    },
    /// 收到来自客户端的一条完整业务消息（已完成 `ReliableOrdered` 排序与分片重组）。
    Data { peer_id: PeerId, payload: Vec<u8> },
    /// 客户端断开连接或超时。
    Disconnected { peer_id: PeerId, reason: String },
}

/// 上层向 `LidgrenServer` 发送的控制指令。
#[derive(Debug)]
enum ServerCommand {
    SendReliable { peer_id: PeerId, payload: Vec<u8> },
    Disconnect { peer_id: PeerId, reason: String },
    Shutdown { reason: String },
}

/// 可克隆的 `LidgrenServer` 控制句柄。
#[derive(Debug, Clone)]
pub struct LidgrenServerHandle {
    cmd_tx: mpsc::UnboundedSender<ServerCommand>,
    local_addr: SocketAddr,
}

impl LidgrenServerHandle {
    /// 返回实际监听地址。
    pub fn local_addr(&self) -> SocketAddr {
        self.local_addr
    }

    /// 通过 `ReliableOrdered`（Channel 0）向指定 peer 发送业务字节流。
    pub fn send_reliable(&self, peer_id: PeerId, payload: Vec<u8>) -> Result<()> {
        self.cmd_tx
            .send(ServerCommand::SendReliable { peer_id, payload })
            .map_err(|_| LidgrenError::PeerNotConnected)
    }

    /// 断开指定 peer 并携带原因字符串（踢出使用 `"KICKED"`）。
    pub fn disconnect(&self, peer_id: PeerId, reason: impl Into<String>) -> Result<()> {
        self.cmd_tx
            .send(ServerCommand::Disconnect {
                peer_id,
                reason: reason.into(),
            })
            .map_err(|_| LidgrenError::PeerNotConnected)
    }

    /// 优雅关闭整个 `LidgrenServer`。
    pub fn shutdown(&self, reason: impl Into<String>) -> Result<()> {
        self.cmd_tx
            .send(ServerCommand::Shutdown {
                reason: reason.into(),
            })
            .map_err(|_| LidgrenError::PeerNotConnected)
    }
}

#[derive(Debug)]
struct HandshakeState {
    remote_unique_id: i64,
    last_sent: Instant,
    attempts: u32,
}

#[derive(Debug)]
struct PeerSession {
    peer_id: PeerId,
    addr: SocketAddr,
    remote_unique_id: i64,
    sender: ReliableSenderChannel,
    receiver: ReliableOrderedReceiver,
    frag_sender: FragmentSender,
    frag_assembler: FragmentAssembler,
    outgoing_acks: VecDeque<(u8, u16)>,
    last_ping_sent: Instant,
    sent_ping_number: u8,
    timeout_deadline: Instant,
    avg_rtt: Option<Duration>,
}

/// 异步 `LidgrenServer` 本体。
pub struct LidgrenServer {
    config: LidgrenConfig,
    socket: Arc<UdpSocket>,
    local_unique_id: i64,
    start_instant: Instant,
    next_peer_id: u64,
    handshakes: HashMap<SocketAddr, HandshakeState>,
    sessions_by_addr: HashMap<SocketAddr, PeerSession>,
    addr_by_peer: HashMap<PeerId, SocketAddr>,
    event_tx: mpsc::UnboundedSender<LidgrenEvent>,
    cmd_rx: mpsc::UnboundedReceiver<ServerCommand>,
}

impl LidgrenServer {
    /// 绑定 UDP 端口并启动，返回 `(控制句柄, 事件接收通道, 服务端运行Future本体)`。
    pub async fn bind(
        config: LidgrenConfig,
    ) -> Result<(
        LidgrenServerHandle,
        mpsc::UnboundedReceiver<LidgrenEvent>,
        Self,
    )> {
        let socket = Arc::new(UdpSocket::bind(config.bind_addr).await?);
        let local_addr = socket.local_addr()?;
        let (event_tx, event_rx) = mpsc::unbounded_channel();
        let (cmd_tx, cmd_rx) = mpsc::unbounded_channel();
        let local_unique_id: i64 = rand::thread_rng().gen();

        let server = Self {
            config,
            socket,
            local_unique_id,
            start_instant: Instant::now(),
            next_peer_id: 1,
            handshakes: HashMap::new(),
            sessions_by_addr: HashMap::new(),
            addr_by_peer: HashMap::new(),
            event_tx,
            cmd_rx,
        };
        let handle = LidgrenServerHandle { cmd_tx, local_addr };
        Ok((handle, event_rx, server))
    }

    #[inline]
    fn now_secs(&self) -> f32 {
        self.start_instant.elapsed().as_secs_f32()
    }

    /// 运行服务端主循环直至收到 `Shutdown` 命令。
    pub async fn run(mut self) {
        let mut recv_buf = vec![0u8; 4096];
        let mut tick = tokio::time::interval(Duration::from_millis(10));
        tick.set_missed_tick_behavior(tokio::time::MissedTickBehavior::Skip);

        loop {
            tokio::select! {
                recv_res = self.socket.recv_from(&mut recv_buf) => {
                    match recv_res {
                        Ok((len, addr)) => {
                            if len >= HEADER_BYTE_SIZE {
                                self.handle_datagram(addr, &recv_buf[..len]).await;
                            }
                        }
                        Err(err) => {
                            warn!(error = %err, "Lidgren UDP 接收异常");
                        }
                    }
                }
                cmd_opt = self.cmd_rx.recv() => {
                    match cmd_opt {
                        Some(ServerCommand::SendReliable { peer_id, payload }) => {
                            self.handle_send_reliable(peer_id, &payload).await;
                        }
                        Some(ServerCommand::Disconnect { peer_id, reason }) => {
                            self.disconnect_peer(peer_id, reason, true).await;
                        }
                        Some(ServerCommand::Shutdown { reason }) => {
                            self.shutdown_all(reason).await;
                            break;
                        }
                        None => {
                            self.shutdown_all("Server handle dropped".to_string()).await;
                            break;
                        }
                    }
                }
                _ = tick.tick() => {
                    self.heartbeat().await;
                }
            }
        }
    }

    async fn send_raw(&self, addr: SocketAddr, pkt: &RawPacket) {
        let bytes = pkt.encode();
        if let Err(err) = self.socket.send_to(&bytes, addr).await {
            debug!(addr = %addr, error = %err, "Lidgren UDP 发送失败");
        }
    }

    async fn send_packets_packed(&self, addr: SocketAddr, packets: &[RawPacket]) {
        if packets.is_empty() {
            return;
        }
        for dgram in pack_datagrams(packets, self.config.mtu) {
            if let Err(err) = self.socket.send_to(&dgram, addr).await {
                debug!(addr = %addr, error = %err, "Lidgren UDP 打包发送失败");
            }
        }
    }

    async fn handle_datagram(&mut self, addr: SocketAddr, data: &[u8]) {
        let packets = match decode_datagram(data) {
            Ok(p) => p,
            Err(err) => {
                warn!(addr = %addr, error = %err, "丢弃畸形 Lidgren 数据报");
                return;
            }
        };
        for pkt in packets {
            if NetMessageType::is_library_message(pkt.msg_type) {
                self.handle_library_message(addr, pkt).await;
            } else if pkt.msg_type == RELIABLE_ORDERED_CHANNEL_0 {
                self.handle_data_message(addr, pkt).await;
            } else {
                debug!(addr = %addr, msg_type = pkt.msg_type, "忽略未知业务通道消息");
            }
        }
    }

    async fn handle_library_message(&mut self, addr: SocketAddr, pkt: RawPacket) {
        match NetMessageType::from_known(pkt.msg_type) {
            Some(NetMessageType::Discovery) => {
                debug!(addr = %addr, "收到 Discovery 请求，回复版本信息");
                let resp = handshake::encode_discovery_response(
                    &self.config.protocol_version,
                    &self.config.server_name,
                );
                self.send_raw(addr, &resp).await;
            }
            Some(NetMessageType::Connect) => {
                self.handle_connect(addr, &pkt.payload).await;
            }
            Some(NetMessageType::ConnectionEstablished) => {
                self.handle_connection_established(addr).await;
            }
            Some(NetMessageType::Ping) => {
                if let Ok(num) = handshake::decode_ping(&pkt.payload) {
                    if let Some(session) = self.sessions_by_addr.get_mut(&addr) {
                        session.timeout_deadline = Instant::now() + self.config.connection_timeout;
                    }
                    let pong = handshake::encode_pong(num, self.now_secs());
                    self.send_raw(addr, &pong).await;
                }
            }
            Some(NetMessageType::Pong) => {
                if let Ok((num, _remote_time)) = handshake::decode_pong(&pkt.payload) {
                    let now = Instant::now();
                    if let Some(session) = self.sessions_by_addr.get_mut(&addr) {
                        if num == session.sent_ping_number {
                            let rtt = now.duration_since(session.last_ping_sent);
                            let avg = match session.avg_rtt {
                                Some(prev) => prev.mul_f64(0.7) + rtt.mul_f64(0.3),
                                None => rtt,
                            };
                            session.avg_rtt = Some(avg);
                            session.sender.update_rtt(avg);
                            session.timeout_deadline = now + self.config.connection_timeout;
                        }
                    }
                }
            }
            Some(NetMessageType::Acknowledge) => {
                if let Ok(acks) = handshake::decode_acknowledge(&pkt.payload) {
                    let now = Instant::now();
                    let mut fast_resends = Vec::new();
                    if let Some(session) = self.sessions_by_addr.get_mut(&addr) {
                        for (ch, seq) in acks {
                            if ch == RELIABLE_ORDERED_CHANNEL_0 {
                                let (reset_timeout, resends) =
                                    session.sender.receive_ack(now, seq);
                                if reset_timeout {
                                    session.timeout_deadline =
                                        now + self.config.connection_timeout;
                                }
                                fast_resends.extend(resends);
                            }
                        }
                    }
                    if !fast_resends.is_empty() {
                        self.send_packets_packed(addr, &fast_resends).await;
                    }
                }
            }
            Some(NetMessageType::Disconnect) => {
                let reason = handshake::decode_disconnect(&pkt.payload);
                self.handshakes.remove(&addr);
                if let Some(peer_id) = self.sessions_by_addr.get(&addr).map(|s| s.peer_id) {
                    self.disconnect_peer(peer_id, reason, false).await;
                }
            }
            Some(NetMessageType::ExpandMTURequest) => {
                let resp = handshake::encode_expand_mtu_success(pkt.payload.len() as i32);
                self.send_raw(addr, &resp).await;
            }
            _ => {
                debug!(addr = %addr, msg_type = pkt.msg_type, "忽略未处理的控制消息");
            }
        }
    }

    async fn handle_connect(&mut self, addr: SocketAddr, payload: &[u8]) {
        let hs = match HandshakePayload::decode(payload) {
            Ok(v) => v,
            Err(err) => {
                warn!(addr = %addr, error = %err, "Handshake 解码失败");
                let disc = handshake::encode_disconnect("Handshake data validation failed");
                self.send_raw(addr, &disc).await;
                return;
            }
        };
        if hs.app_identifier != self.config.app_identifier {
            warn!(
                addr = %addr,
                got = %hs.app_identifier,
                expected = %self.config.app_identifier,
                "AppIdentifier 不匹配，拒绝连接"
            );
            let disc = handshake::encode_disconnect("Wrong application identifier!");
            self.send_raw(addr, &disc).await;
            return;
        }
        // 已连接地址重复发 Connect，先静默重置旧会话（或按新连接处理）
        if !self.sessions_by_addr.contains_key(&addr)
            && !self.handshakes.contains_key(&addr)
            && self.handshakes.len() + self.sessions_by_addr.len() >= self.config.max_connections
        {
            let disc = handshake::encode_disconnect("Server full");
            self.send_raw(addr, &disc).await;
            return;
        }

        let now = Instant::now();
        let state = self.handshakes.entry(addr).or_insert(HandshakeState {
            remote_unique_id: hs.unique_identifier,
            last_sent: now,
            attempts: 0,
        });
        state.remote_unique_id = hs.unique_identifier;
        state.last_sent = now;
        state.attempts += 1;

        let resp = HandshakePayload {
            app_identifier: self.config.app_identifier.clone(),
            unique_identifier: self.local_unique_id,
            remote_time: self.now_secs(),
            hail: Vec::new(),
        }
        .into_connect_response();
        self.send_raw(addr, &resp).await;
    }

    async fn handle_connection_established(&mut self, addr: SocketAddr) {
        let Some(hs) = self.handshakes.remove(&addr) else {
            return;
        };
        let peer_id = PeerId(self.next_peer_id);
        self.next_peer_id += 1;

        let now = Instant::now();
        // 连接刚建立时给予 2 倍超时窗口（与 NetConnection.InitializePing 一致）
        let mut session = PeerSession {
            peer_id,
            addr,
            remote_unique_id: hs.remote_unique_id,
            sender: ReliableSenderChannel::default(),
            receiver: ReliableOrderedReceiver::default(),
            frag_sender: FragmentSender::default(),
            frag_assembler: FragmentAssembler::default(),
            outgoing_acks: VecDeque::new(),
            last_ping_sent: now,
            sent_ping_number: 1,
            timeout_deadline: now + self.config.connection_timeout * 2,
            avg_rtt: None,
        };
        let ping_pkt = handshake::encode_ping(session.sent_ping_number);
        let connection_id = format!("L_{}", session.remote_unique_id);
        session.last_ping_sent = now;
        self.addr_by_peer.insert(peer_id, addr);
        self.sessions_by_addr.insert(addr, session);

        self.send_raw(addr, &ping_pkt).await;
        info!(peer_id = peer_id.0, addr = %addr, %connection_id, "Lidgren 客户端已连接");
        let _ = self.event_tx.send(LidgrenEvent::Connected {
            peer_id,
            addr,
            remote_unique_id: hs.remote_unique_id,
            connection_id,
        });
    }

    async fn handle_data_message(&mut self, addr: SocketAddr, pkt: RawPacket) {
        let mut delivered_payloads = Vec::new();
        let peer_id_opt;
        {
            let Some(session) = self.sessions_by_addr.get_mut(&addr) else {
                return;
            };
            peer_id_opt = Some(session.peer_id);
            session.timeout_deadline = Instant::now() + self.config.connection_timeout;
            let seq = pkt.sequence_number;
            let msg_type = pkt.msg_type;
            let (need_ack, ordered) = session.receiver.receive(pkt);
            if need_ack {
                session.outgoing_acks.push_back((msg_type, seq));
            }
            for item in ordered {
                match session.frag_assembler.feed(item) {
                    Ok(Some(full)) => delivered_payloads.push(full),
                    Ok(None) => {}
                    Err(err) => {
                        warn!(peer_id = session.peer_id.0, error = %err, "分片重组失败");
                    }
                }
            }
        }
        if let Some(peer_id) = peer_id_opt {
            for payload in delivered_payloads {
                let _ = self.event_tx.send(LidgrenEvent::Data { peer_id, payload });
            }
        }
    }

    async fn handle_send_reliable(&mut self, peer_id: PeerId, payload: &[u8]) {
        let Some(&addr) = self.addr_by_peer.get(&peer_id) else {
            return;
        };
        let to_send = {
            let Some(session) = self.sessions_by_addr.get_mut(&addr) else {
                return;
            };
            match session.frag_sender.packetize_reliable(payload, self.config.mtu) {
                Ok(parts) => {
                    for part in parts {
                        session.sender.enqueue(part);
                    }
                    session.sender.poll_sends(Instant::now())
                }
                Err(err) => {
                    warn!(peer_id = peer_id.0, error = %err, "Reliable 消息分片失败");
                    return;
                }
            }
        };
        self.send_packets_packed(addr, &to_send).await;
    }

    async fn disconnect_peer(&mut self, peer_id: PeerId, reason: String, send_bye: bool) {
        let Some(addr) = self.addr_by_peer.remove(&peer_id) else {
            return;
        };
        if let Some(mut session) = self.sessions_by_addr.remove(&addr) {
            session.frag_assembler.clear();
            if send_bye {
                let disc = handshake::encode_disconnect(&reason);
                self.send_raw(addr, &disc).await;
            }
            info!(peer_id = peer_id.0, addr = %addr, %reason, "Lidgren 客户端已断开");
            let _ = self
                .event_tx
                .send(LidgrenEvent::Disconnected { peer_id, reason });
        }
    }

    async fn shutdown_all(&mut self, reason: String) {
        let peer_ids: Vec<PeerId> = self.addr_by_peer.keys().copied().collect();
        for peer_id in peer_ids {
            self.disconnect_peer(peer_id, reason.clone(), true).await;
        }
        self.handshakes.clear();
    }

    async fn heartbeat(&mut self) {
        let now = Instant::now();

        // 1. 处理握手重发与超时
        let mut hs_resends = Vec::new();
        let mut hs_expired = Vec::new();
        for (&addr, state) in &mut self.handshakes {
            if now.duration_since(state.last_sent) >= self.config.resend_handshake_interval {
                if state.attempts >= self.config.max_handshake_attempts {
                    hs_expired.push(addr);
                } else {
                    state.attempts += 1;
                    state.last_sent = now;
                    hs_resends.push(addr);
                }
            }
        }
        for addr in hs_expired {
            self.handshakes.remove(&addr);
            let disc = handshake::encode_disconnect(
                "Failed to establish connection - no response from remote host",
            );
            self.send_raw(addr, &disc).await;
        }
        for addr in hs_resends {
            let resp = HandshakePayload {
                app_identifier: self.config.app_identifier.clone(),
                unique_identifier: self.local_unique_id,
                remote_time: self.now_secs(),
                hail: Vec::new(),
            }
            .into_connect_response();
            self.send_raw(addr, &resp).await;
        }

        // 2. 处理已连接会话：超时检查、Ping、ACK 冲刷、重传与待发数据
        let mut timed_out = Vec::new();
        let mut to_flush: Vec<(SocketAddr, Vec<RawPacket>)> = Vec::new();
        for session in self.sessions_by_addr.values_mut() {
            if now > session.timeout_deadline {
                timed_out.push(session.peer_id);
                continue;
            }
            let mut batch = Vec::new();
            // 冲刷待发 ACK
            if !session.outgoing_acks.is_empty() {
                let max_acks_per_pkt = (self.config.mtu.saturating_sub(HEADER_BYTE_SIZE)) / 3;
                while !session.outgoing_acks.is_empty() {
                    let mut chunk = Vec::with_capacity(max_acks_per_pkt.min(session.outgoing_acks.len()));
                    for _ in 0..max_acks_per_pkt {
                        if let Some(ack) = session.outgoing_acks.pop_front() {
                            chunk.push(ack);
                        } else {
                            break;
                        }
                    }
                    batch.push(handshake::encode_acknowledge(&chunk));
                }
            }
            // 发送心跳 Ping
            if now.duration_since(session.last_ping_sent) >= self.config.ping_interval {
                session.sent_ping_number = session.sent_ping_number.wrapping_add(1);
                session.last_ping_sent = now;
                batch.push(handshake::encode_ping(session.sent_ping_number));
            }
            // 发送新消息或重传超时消息
            let sends = session.sender.poll_sends(now);
            batch.extend(sends);
            if !batch.is_empty() {
                to_flush.push((session.addr, batch));
            }
        }
        for (addr, batch) in to_flush {
            self.send_packets_packed(addr, &batch).await;
        }
        for peer_id in timed_out {
            self.disconnect_peer(peer_id, "Connection timed out".to_string(), true)
                .await;
        }
    }
}
