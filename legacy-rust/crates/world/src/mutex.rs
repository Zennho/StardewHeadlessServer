//! 轻量资源互斥锁追踪表与 `ChestHitSynchronizer`（`msg 32`）服务端协调。

use std::collections::HashMap;

use protocol::ChestHitSyncPayload;
use tracing::debug;

/// 追踪各资源锁当前持有者 `farmer_id`，在玩家断线时自动释放防死锁。
#[derive(Debug, Default)]
pub struct MutexRegistry {
    owners: HashMap<String, i64>,
}

impl MutexRegistry {
    /// 尝试获取锁；若空闲或已由同一玩家持有则成功。
    pub fn try_lock(&mut self, resource_key: impl Into<String>, farmer_id: i64) -> bool {
        let key = resource_key.into();
        match self.owners.get(&key).copied() {
            None => {
                self.owners.insert(key, farmer_id);
                true
            }
            Some(owner) => owner == farmer_id,
        }
    }

    /// 释放指定玩家持有的全部资源锁。
    pub fn release_all_for_farmer(&mut self, farmer_id: i64) -> usize {
        let before = self.owners.len();
        self.owners.retain(|_, owner| *owner != farmer_id);
        before - self.owners.len()
    }
}

/// 处理客户端发来的 `msg 32 (chestHitSync)` 事件。
pub fn handle_chest_hit(sender_farmer_id: i64, payload: &ChestHitSyncPayload) {
    match payload {
        ChestHitSyncPayload::Sync {
            loc_name,
            chest_x,
            chest_y,
            direction,
            ..
        } => {
            debug!(
                farmer_id = sender_farmer_id,
                %loc_name,
                chest_x,
                chest_y,
                direction,
                "收到箱子击退同步请求"
            );
        }
        other => {
            debug!(farmer_id = sender_farmer_id, ?other, "收到 chestHitSync 子消息");
        }
    }
}
