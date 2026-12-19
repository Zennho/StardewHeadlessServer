//! 服务端 `NewDaySynchronizer` 过夜结算状态机（21 个命名屏障 + 6 个同步变量）。

use std::collections::{HashMap, HashSet};

use netcode::NetClock;
use protocol::NewDaySyncPayload;

use crate::world_state::NetWorldStateData;

/// `Game1._newDayAfterFade()` 中的全部 21 个命名屏障（按原版精确顺序）。
pub const NEW_DAY_BARRIERS: [&str; 21] = [
    "start",
    "date",
    "sleep",
    "dishOfTheDay",
    "handleMiniShippingBins",
    "player.dayupdate",
    "player.divorce",
    "player.finishDivorce",
    "updateFarmLayout",
    "player.wallets",
    "clearShipping",
    "sendFarmhands",
    "saveFarmhands",
    "specialOrders",
    "processOrders",
    "questOfTheDay",
    "updateWeather",
    "buildingUpgrades",
    "removeItemsFromWorld",
    "mail",
    "checkcompletion",
];

/// 过夜流程阶段。
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum NewDayPhase {
    /// 正常白天游玩中。
    Idle,
    /// 正在推进 21 个命名屏障与夜间变量。
    RunningBarriers,
    /// 等待客户端达成 `"ready_for_save"`。
    WaitingForSave,
    /// 已保存并广播 `"saved"=true`，等待客户端达成 `"wakeup"`。
    WaitingForWakeup,
}

/// 放行某屏障后需要服务端发出的输出指令集合。
#[derive(Debug, Default)]
pub struct NewDayStepOutput {
    /// 是否刚刚推进了日期（需要同步发送 `msg 12 worldDelta`）。
    pub date_advanced: bool,
    /// 需要广播给全部在线客户端的 `msg 14 (newDaySync)` 列表。
    pub sync_messages: Vec<NewDaySyncPayload>,
    /// 本次是否触发了保存信号（在 `"ready_for_save"` 完成时置位）。
    pub should_save: bool,
    /// 本次过夜是否彻底完成（`"wakeup"` 完成后置位）。
    pub completed: bool,
}

/// 服务端过夜状态机控制器。
#[derive(Debug)]
pub struct NewDaySynchronizer {
    phase: NewDayPhase,
    arrived: HashMap<String, HashSet<i64>>,
    host_released: HashSet<String>,
}

impl Default for NewDaySynchronizer {
    fn default() -> Self {
        Self::new()
    }
}

impl NewDaySynchronizer {
    /// 创建初始空闲态的过夜控制器。
    pub fn new() -> Self {
        Self {
            phase: NewDayPhase::Idle,
            arrived: HashMap::new(),
            host_released: HashSet::new(),
        }
    }

    /// 返回当前过夜阶段。
    #[inline]
    pub fn phase(&self) -> NewDayPhase {
        self.phase
    }

    /// 是否处于过夜同步流程中。
    #[inline]
    pub fn is_active(&self) -> bool {
        self.phase != NewDayPhase::Idle
    }

    /// 开启新一轮过夜同步（上层应随即广播 `msg 30 startNewDaySync`）。
    pub fn begin(&mut self) -> bool {
        if self.phase != NewDayPhase::Idle {
            return false;
        }
        self.phase = NewDayPhase::RunningBarriers;
        self.arrived.clear();
        self.host_released.clear();
        true
    }

    /// 收到某位客户端到达命名屏障的消息，并检查是否可放行主机屏障及附加夜间变量。
    pub fn on_barrier(
        &mut self,
        farmer_id: i64,
        barrier_name: &str,
        online_farmers: &[i64],
        world_state: &mut NetWorldStateData,
        clock: &mut NetClock,
    ) -> NewDayStepOutput {
        // 若客户端先一步发起过夜屏障，允许隐式激活状态
        if self.phase == NewDayPhase::Idle {
            self.begin();
        }
        self.arrived
            .entry(barrier_name.to_string())
            .or_default()
            .insert(farmer_id);
        self.try_release_ready_barriers(online_farmers, world_state, clock)
    }

    /// 玩家断线后重新评估全部未放行屏障；若全员下线则安全复位。
    pub fn on_player_disconnected(
        &mut self,
        farmer_id: i64,
        online_farmers: &[i64],
        world_state: &mut NetWorldStateData,
        clock: &mut NetClock,
    ) -> NewDayStepOutput {
        if online_farmers.is_empty() {
            self.reset();
            return NewDayStepOutput::default();
        }
        for set in self.arrived.values_mut() {
            set.remove(&farmer_id);
        }
        if self.phase == NewDayPhase::RunningBarriers {
            self.try_release_ready_barriers(online_farmers, world_state, clock)
        } else {
            NewDayStepOutput::default()
        }
    }

    /// 当 `ReadySynchronizer` 完成某项就绪检查时推进阶段。
    pub fn on_ready_finished(&mut self, check_id: &str) -> NewDayStepOutput {
        let mut out = NewDayStepOutput::default();
        match check_id {
            "ready_for_save" if self.phase != NewDayPhase::Idle => {
                out.should_save = true;
                out.sync_messages
                    .push(NewDaySyncPayload::var_net_bool("saved", true));
                self.phase = NewDayPhase::WaitingForWakeup;
            }
            "wakeup" if self.phase != NewDayPhase::Idle => {
                out.sync_messages
                    .push(NewDaySyncPayload::var_net_bool("finished", true));
                out.completed = true;
                self.reset();
            }
            _ => {}
        }
        out
    }

    /// 复位至空闲态。
    pub fn reset(&mut self) {
        self.phase = NewDayPhase::Idle;
        self.arrived.clear();
        self.host_released.clear();
    }

    fn try_release_ready_barriers(
        &mut self,
        online_farmers: &[i64],
        world_state: &mut NetWorldStateData,
        clock: &mut NetClock,
    ) -> NewDayStepOutput {
        let mut out = NewDayStepOutput::default();
        if online_farmers.is_empty() {
            return out;
        }
        for &barrier in &NEW_DAY_BARRIERS {
            if self.host_released.contains(barrier) {
                continue;
            }
            let Some(set) = self.arrived.get(barrier) else {
                continue;
            };
            if !online_farmers.iter().all(|uid| set.contains(uid)) {
                continue;
            }

            // 全部在线客户端已抵达当前屏障，放行主机对应动作
            self.host_released.insert(barrier.to_string());

            if barrier == "date" {
                world_state.advance_new_day();
                clock.tick();
                out.date_advanced = true;
                out.sync_messages.push(NewDaySyncPayload::barrier(barrier));
                let seed = ((world_state.unique_id_for_this_game / 100) as i32)
                    .wrapping_add(world_state.days_played.wrapping_mul(10 + 1));
                out.sync_messages
                    .push(NewDaySyncPayload::var_net_int("seed", seed));
            } else if barrier == "dishOfTheDay" {
                out.sync_messages.push(NewDaySyncPayload::barrier(barrier));
                out.sync_messages
                    .push(NewDaySyncPayload::var_empty_weddings());
                out.sync_messages
                    .push(NewDaySyncPayload::var_empty_additional_shipped_items());
            } else if barrier == "removeItemsFromWorld" {
                out.sync_messages.push(NewDaySyncPayload::barrier(barrier));
                out.sync_messages
                    .push(NewDaySyncPayload::var_null_farm_event());
            } else {
                out.sync_messages.push(NewDaySyncPayload::barrier(barrier));
            }

            if barrier == "checkcompletion" {
                self.phase = NewDayPhase::WaitingForSave;
            }
        }
        out
    }
}
