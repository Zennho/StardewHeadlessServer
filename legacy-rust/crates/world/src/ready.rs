//! 服务端两阶段 `ReadySynchronizer` 实现（对应 `msg 31` / `ServerReadyCheck`）。

use std::collections::{HashMap, HashSet};

use protocol::ReadySyncPayload;

/// 单个玩家在某项就绪检查中的状态。
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum ReadyState {
    NotReady = 0,
    Ready = 1,
    Locked = 2,
}

/// 单个命名就绪检查的两阶段状态机。
#[derive(Debug)]
struct ServerReadyCheck {
    id: String,
    ready_states: HashMap<i64, ReadyState>,
    required_farmers: HashSet<i64>,
    locking: bool,
    active_lock_id: i32,
    is_ready: bool,
    number_ready: i32,
    number_required: i32,
}

impl ServerReadyCheck {
    fn new(id: String) -> Self {
        Self {
            id,
            ready_states: HashMap::new(),
            required_farmers: HashSet::new(),
            locking: false,
            active_lock_id: 0,
            is_ready: false,
            number_ready: 0,
            number_required: 0,
        }
    }

    fn is_required(&self, uid: i64) -> bool {
        self.required_farmers.is_empty() || self.required_farmers.contains(&uid)
    }

    fn process(&mut self, farmer_id: i64, msg: ReadySyncPayload) {
        match msg {
            ReadySyncPayload::Ready { .. } => {
                if !self.locking {
                    self.ready_states.insert(farmer_id, ReadyState::Ready);
                }
            }
            ReadySyncPayload::Cancel { .. } => {
                if !self.locking {
                    self.ready_states.insert(farmer_id, ReadyState::NotReady);
                }
            }
            ReadySyncPayload::AcceptLock { lock_id, .. } => {
                if lock_id == self.active_lock_id {
                    self.ready_states.insert(farmer_id, ReadyState::Locked);
                }
            }
            ReadySyncPayload::RejectLock { lock_id, .. } => {
                if lock_id == self.active_lock_id {
                    self.ready_states.insert(farmer_id, ReadyState::NotReady);
                }
            }
            ReadySyncPayload::RequireFarmers { farmer_ids, .. } => {
                self.required_farmers.clear();
                if let Some(ids) = farmer_ids {
                    for id in ids {
                        self.required_farmers.insert(id);
                    }
                }
            }
            _ => {}
        }
    }

    /// 根据当前在线真人玩家集合重新收敛状态，返回 `(待广播消息列表, 是否刚达到 Finish)`。
    fn reconcile(&mut self, online_farmers: &[i64]) -> (Vec<ReadySyncPayload>, bool) {
        if self.is_ready {
            return (Vec::new(), false);
        }
        let mut out = Vec::new();
        let mut num_ready = 0i32;
        let mut num_required = 0i32;
        let mut num_locked = 0i32;

        for &uid in online_farmers {
            if !self.is_required(uid) {
                continue;
            }
            let st = *self
                .ready_states
                .entry(uid)
                .or_insert(ReadyState::NotReady);
            num_required += 1;
            match st {
                ReadyState::NotReady => {}
                ReadyState::Ready => num_ready += 1,
                ReadyState::Locked => {
                    num_ready += 1;
                    num_locked += 1;
                }
            }
        }

        if num_required == 0 {
            self.number_ready = 0;
            self.number_required = 0;
            return (out, false);
        }

        if num_ready != self.number_ready || num_required != self.number_required {
            out.push(ReadySyncPayload::UpdateAmounts {
                check_id: self.id.clone(),
                num_ready,
                num_required,
            });
            if num_ready == num_required {
                if !self.locking {
                    self.active_lock_id += 1;
                    self.locking = true;
                    out.push(ReadySyncPayload::Lock {
                        check_id: self.id.clone(),
                        lock_id: self.active_lock_id,
                    });
                }
            } else if self.locking {
                self.locking = false;
                for (&uid, st) in &mut self.ready_states {
                    if *st == ReadyState::Locked
                        && (self.required_farmers.is_empty() || self.required_farmers.contains(&uid))
                    {
                        *st = ReadyState::Ready;
                    }
                }
                num_locked = 0;
                out.push(ReadySyncPayload::Release {
                    check_id: self.id.clone(),
                    lock_id: self.active_lock_id,
                });
            }
        }

        let mut finished_now = false;
        if self.locking && num_locked == num_required {
            self.is_ready = true;
            finished_now = true;
            out.push(ReadySyncPayload::Finish {
                check_id: self.id.clone(),
            });
        }
        self.number_ready = num_ready;
        self.number_required = num_required;
        (out, finished_now)
    }
}

/// 统一管理全部命名就绪检查（`"sleep"`, `"ready_for_save"`, `"wakeup"` 等）。
#[derive(Debug, Default)]
pub struct ReadySynchronizer {
    checks: HashMap<String, ServerReadyCheck>,
}

impl ReadySynchronizer {
    /// 处理来自某位客户端的 `ReadySync` 消息，返回 `(待广播消息列表, 本次达成 Finish 的 check_id 列表)`。
    pub fn process_message(
        &mut self,
        farmer_id: i64,
        payload: ReadySyncPayload,
        online_farmers: &[i64],
    ) -> (Vec<ReadySyncPayload>, Vec<String>) {
        let check_id = match &payload {
            ReadySyncPayload::Ready { check_id }
            | ReadySyncPayload::Cancel { check_id }
            | ReadySyncPayload::Lock { check_id, .. }
            | ReadySyncPayload::Release { check_id, .. }
            | ReadySyncPayload::AcceptLock { check_id, .. }
            | ReadySyncPayload::RejectLock { check_id, .. }
            | ReadySyncPayload::UpdateAmounts { check_id, .. }
            | ReadySyncPayload::RequireFarmers { check_id, .. }
            | ReadySyncPayload::Finish { check_id } => check_id.clone(),
        };
        let check = self
            .checks
            .entry(check_id.clone())
            .or_insert_with(|| ServerReadyCheck::new(check_id.clone()));
        check.process(farmer_id, payload);
        let (msgs, finished) = check.reconcile(online_farmers);
        let done_ids = if finished { vec![check_id] } else { Vec::new() };
        (msgs, done_ids)
    }

    /// 玩家断线后移除其状态并重新收敛所有进行中的检查。
    pub fn on_farmer_disconnected(
        &mut self,
        farmer_id: i64,
        online_farmers: &[i64],
    ) -> (Vec<ReadySyncPayload>, Vec<String>) {
        let mut all_msgs = Vec::new();
        let mut done = Vec::new();
        for (id, check) in &mut self.checks {
            check.ready_states.remove(&farmer_id);
            check.required_farmers.remove(&farmer_id);
            let (msgs, finished) = check.reconcile(online_farmers);
            all_msgs.extend(msgs);
            if finished {
                done.push(id.clone());
            }
        }
        (all_msgs, done)
    }

    /// 重置全部就绪检查（过夜完成后调用）。
    pub fn reset_all(&mut self) {
        self.checks.clear();
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn two_phase_lock_release_and_finish() {
        let mut sync = ReadySynchronizer::default();
        let online = [1001, 1002];

        let (m1, d1) = sync.process_message(1001, ReadySyncPayload::Ready { check_id: "sleep".into() }, &online);
        assert!(d1.is_empty());
        assert!(matches!(&m1[0], ReadySyncPayload::UpdateAmounts { num_ready: 1, num_required: 2, .. }));

        let (m2, d2) = sync.process_message(1002, ReadySyncPayload::Ready { check_id: "sleep".into() }, &online);
        assert!(d2.is_empty());
        assert!(matches!(&m2[1], ReadySyncPayload::Lock { lock_id: 1, .. }));

        // 1002 拒绝锁，应触发 Release
        let (m3, d3) = sync.process_message(1002, ReadySyncPayload::RejectLock { check_id: "sleep".into(), lock_id: 1 }, &online);
        assert!(d3.is_empty());
        assert!(m3.iter().any(|p| matches!(p, ReadySyncPayload::Release { lock_id: 1, .. })));

        // 1002 再次 Ready 并双端确认 lock_id=2
        let (m4, _) = sync.process_message(1002, ReadySyncPayload::Ready { check_id: "sleep".into() }, &online);
        assert!(m4.iter().any(|p| matches!(p, ReadySyncPayload::Lock { lock_id: 2, .. })));
        let (_, d5) = sync.process_message(1001, ReadySyncPayload::AcceptLock { check_id: "sleep".into(), lock_id: 2 }, &online);
        assert!(d5.is_empty());
        let (m6, d6) = sync.process_message(1002, ReadySyncPayload::AcceptLock { check_id: "sleep".into(), lock_id: 2 }, &online);
        assert_eq!(d6, vec!["sleep"]);
        assert!(m6.iter().any(|p| matches!(p, ReadySyncPayload::Finish { .. })));
    }
}
