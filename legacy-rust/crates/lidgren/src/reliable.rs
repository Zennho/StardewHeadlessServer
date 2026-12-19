//! Lidgren `ReliableOrdered` 滑动窗口、序列号回绕与重传通道。

use std::collections::VecDeque;
use std::time::{Duration, Instant};

use crate::packet::{
    RawPacket, NUM_SEQUENCE_NUMBERS, RELIABLE_ORDERED_CHANNEL_0, RELIABLE_ORDERED_WINDOW_SIZE,
};

/// 计算两个模 `1024` 序列号的有符号相对距离（严格对齐 `NetUtility.RelativeSequenceNumber`）。
#[inline]
pub fn relative_sequence_number(nr: u16, expected: u16) -> i32 {
    ((nr as i32 - expected as i32 + NUM_SEQUENCE_NUMBERS as i32 + 512)
        % NUM_SEQUENCE_NUMBERS as i32)
        - 512
}

/// `ReliableOrdered` 接收窗口：去重、缓存乱序包并按序向上交付。
#[derive(Debug)]
pub struct ReliableOrderedReceiver {
    window_start: u16,
    window_size: usize,
    withheld: Vec<Option<RawPacket>>,
}

impl Default for ReliableOrderedReceiver {
    fn default() -> Self {
        Self::new(RELIABLE_ORDERED_WINDOW_SIZE)
    }
}

impl ReliableOrderedReceiver {
    /// 创建指定窗口大小的接收端。
    pub fn new(window_size: usize) -> Self {
        Self {
            window_start: 0,
            window_size,
            withheld: vec![None; window_size],
        }
    }

    /// 接收一条可靠有序包，返回 `(是否需要回复 ACK, 本次可按序交付的消息列表)`。
    pub fn receive(&mut self, pkt: RawPacket) -> (bool, Vec<RawPacket>) {
        let seq = pkt.sequence_number % NUM_SEQUENCE_NUMBERS;
        let rel = relative_sequence_number(seq, self.window_start);
        // 与 Lidgren 原版一致：收到任何包都立即排队回复 ACK，避免发送端重传旧包卡死
        let mut delivered = Vec::new();
        if rel == 0 {
            self.window_start = (self.window_start + 1) % NUM_SEQUENCE_NUMBERS;
            delivered.push(pkt);
            loop {
                let slot = (self.window_start as usize) % self.window_size;
                if let Some(next_pkt) = self.withheld[slot].take() {
                    self.window_start = (self.window_start + 1) % NUM_SEQUENCE_NUMBERS;
                    delivered.push(next_pkt);
                } else {
                    break;
                }
            }
        } else if rel > 0 && (rel as usize) < self.window_size {
            let slot = (seq as usize) % self.window_size;
            self.withheld[slot] = Some(pkt);
        }
        (true, delivered)
    }
}

/// 在途可靠消息缓存槽位。
#[derive(Debug, Clone)]
struct StoredMessage {
    packet: RawPacket,
    last_sent: Instant,
    num_sent: u32,
}

/// `ReliableOrdered` 发送窗口：控制并发窗口、超时重传与快速重传。
#[derive(Debug)]
pub struct ReliableSenderChannel {
    channel_type: u8,
    window_start: u16,
    send_start: u16,
    window_size: usize,
    received_acks: [bool; NUM_SEQUENCE_NUMBERS as usize],
    stored: Vec<Option<StoredMessage>>,
    queued: VecDeque<RawPacket>,
    resend_delay: Duration,
}

impl Default for ReliableSenderChannel {
    fn default() -> Self {
        Self::new(RELIABLE_ORDERED_CHANNEL_0, RELIABLE_ORDERED_WINDOW_SIZE)
    }
}

impl ReliableSenderChannel {
    /// 创建发送通道。
    pub fn new(channel_type: u8, window_size: usize) -> Self {
        Self {
            channel_type,
            window_start: 0,
            send_start: 0,
            window_size,
            received_acks: [false; NUM_SEQUENCE_NUMBERS as usize],
            stored: vec![None; window_size],
            queued: VecDeque::new(),
            resend_delay: Duration::from_millis(300),
        }
    }

    /// 根据平均 RTT 更新重传延迟（对齐 Lidgren `GetResendDelay` 公式）。
    pub fn update_rtt(&mut self, avg_rtt: Duration) {
        let secs = avg_rtt.as_secs_f64();
        let delay = (0.025 + secs * 2.1).max(0.05);
        self.resend_delay = Duration::from_secs_f64(delay);
    }

    /// 当前允许继续发出的新包槽位数。
    pub fn allowed_sends(&self) -> usize {
        let in_flight = (self.send_start as usize + NUM_SEQUENCE_NUMBERS as usize
            - self.window_start as usize)
            % NUM_SEQUENCE_NUMBERS as usize;
        self.window_size.saturating_sub(in_flight)
    }

    /// 将一条已分片或未分片的业务消息排入待发送队列。
    pub fn enqueue(&mut self, mut pkt: RawPacket) {
        pkt.msg_type = self.channel_type;
        self.queued.push_back(pkt);
    }

    /// 收集当前需要发出的新包及需要超时重传的在途包。
    pub fn poll_sends(&mut self, now: Instant) -> Vec<RawPacket> {
        let mut out = Vec::new();
        for stored in self.stored.iter_mut().flatten() {
            if now.duration_since(stored.last_sent) > self.resend_delay {
                stored.last_sent = now;
                stored.num_sent += 1;
                out.push(stored.packet.clone());
            }
        }
        let mut allowed = self.allowed_sends();
        while allowed > 0 {
            let Some(mut pkt) = self.queued.pop_front() else {
                break;
            };
            let seq = self.send_start;
            self.send_start = (self.send_start + 1) % NUM_SEQUENCE_NUMBERS;
            pkt.sequence_number = seq;
            let slot = (seq as usize) % self.window_size;
            self.stored[slot] = Some(StoredMessage {
                packet: pkt.clone(),
                last_sent: now,
                num_sent: 1,
            });
            out.push(pkt);
            allowed -= 1;
        }
        out
    }

    /// 处理收到的 ACK，推进滑动窗口并按需触发快速重传。
    pub fn receive_ack(&mut self, now: Instant, seq_nr: u16) -> (bool, Vec<RawPacket>) {
        let seq = seq_nr % NUM_SEQUENCE_NUMBERS;
        let rel = relative_sequence_number(seq, self.window_start);
        if rel < 0 {
            return (false, Vec::new());
        }
        if rel == 0 {
            let mut reset_timeout = false;
            self.received_acks[self.window_start as usize] = false;
            reset_timeout |= self.clear_slot(now, (self.window_start as usize) % self.window_size);
            self.window_start = (self.window_start + 1) % NUM_SEQUENCE_NUMBERS;
            while self.received_acks[self.window_start as usize] {
                self.received_acks[self.window_start as usize] = false;
                reset_timeout |=
                    self.clear_slot(now, (self.window_start as usize) % self.window_size);
                self.window_start = (self.window_start + 1) % NUM_SEQUENCE_NUMBERS;
            }
            return (reset_timeout, Vec::new());
        }

        let rel_send = relative_sequence_number(seq, self.send_start);
        if rel_send > 0 {
            return (false, Vec::new());
        }
        self.received_acks[seq as usize] = true;

        // 触发快速重传：对 seq 之前尚未确认且仅发过 1 次的消息在 0.35 * resend_delay 后重传
        let mut fast_resends = Vec::new();
        let fast_threshold = self.resend_delay.mul_f64(0.35);
        let mut cur = seq;
        while cur != self.window_start {
            cur = if cur == 0 {
                NUM_SEQUENCE_NUMBERS - 1
            } else {
                cur - 1
            };
            if self.received_acks[cur as usize] {
                continue;
            }
            let slot = (cur as usize) % self.window_size;
            if let Some(stored) = &mut self.stored[slot] {
                if stored.num_sent == 1 && now.duration_since(stored.last_sent) >= fast_threshold {
                    stored.last_sent = now;
                    stored.num_sent += 1;
                    fast_resends.push(stored.packet.clone());
                }
            }
        }
        (false, fast_resends)
    }

    fn clear_slot(&mut self, now: Instant, slot: usize) -> bool {
        if let Some(stored) = self.stored[slot].take() {
            stored.num_sent == 1 && now.duration_since(stored.last_sent) < Duration::from_secs(2)
        } else {
            false
        }
    }

    /// 是否有尚未确认或排队等待发送的消息。
    pub fn has_pending(&self) -> bool {
        !self.queued.is_empty() || self.stored.iter().any(|s| s.is_some())
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn sequence_wraparound() {
        assert_eq!(relative_sequence_number(2, 1022), 4);
        assert_eq!(relative_sequence_number(1022, 2), -4);
        assert_eq!(relative_sequence_number(5, 5), 0);
    }

    #[test]
    fn receiver_reorders_and_acks_duplicates() {
        let mut rx = ReliableOrderedReceiver::default();
        let (ack1, del1) = rx.receive(RawPacket::unfragmented(67, 2, vec![2]));
        assert!(ack1);
        assert!(del1.is_empty());

        let (ack2, del2) = rx.receive(RawPacket::unfragmented(67, 1, vec![1]));
        assert!(ack2);
        assert!(del2.is_empty());

        let (ack0, del0) = rx.receive(RawPacket::unfragmented(67, 0, vec![0]));
        assert!(ack0);
        assert_eq!(del0.len(), 3);
        assert_eq!(del0[0].payload, vec![0]);
        assert_eq!(del0[1].payload, vec![1]);
        assert_eq!(del0[2].payload, vec![2]);

        // 重复旧包仍需回复 ACK，但不再重复交付
        let (ack_dup, del_dup) = rx.receive(RawPacket::unfragmented(67, 1, vec![1]));
        assert!(ack_dup);
        assert!(del_dup.is_empty());
    }

    #[test]
    fn sender_retransmits_after_delay_and_advances_on_ack() {
        let mut tx = ReliableSenderChannel::default();
        let t0 = Instant::now();
        tx.enqueue(RawPacket::unfragmented(67, 0, vec![10]));
        tx.enqueue(RawPacket::unfragmented(67, 0, vec![20]));

        let sent = tx.poll_sends(t0);
        assert_eq!(sent.len(), 2);
        assert_eq!(sent[0].sequence_number, 0);
        assert_eq!(sent[1].sequence_number, 1);

        // 提前触发无重传
        assert!(tx.poll_sends(t0 + Duration::from_millis(50)).is_empty());

        // 超时后重传两个
        let resent = tx.poll_sends(t0 + Duration::from_millis(350));
        assert_eq!(resent.len(), 2);

        // 确认 0 和 1 后队列清空
        tx.receive_ack(t0 + Duration::from_millis(360), 0);
        tx.receive_ack(t0 + Duration::from_millis(360), 1);
        assert!(!tx.has_pending());
    }
}
