//! 世界与农夫数据原子存档持久化（`.tmp` → `.old` → `world.json`）。

use std::path::Path;

use serde::{Deserialize, Serialize};
use tracing::{info, warn};

use crate::error::{Result, WorldError};

const SAVE_FILE_NAME: &str = "world.json";
const BACKUP_FILE_NAME: &str = "world.json.old";
const TMP_FILE_NAME: &str = "world.json.tmp";

/// 可序列化的农夫快照。
#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct SavedFarmer {
    pub unique_multiplayer_id: i64,
    pub name: String,
    pub is_customized: bool,
    pub disconnect_day: i32,
    pub disconnect_location: String,
    pub disconnect_x: f32,
    pub disconnect_y: f32,
    pub last_sleep_location: String,
    pub xml_bytes: Vec<u8>,
    pub raw_fields_override: Option<Vec<u8>>,
}

/// 顶层 JSON 存档文件结构。
#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct SaveFile {
    pub version: u32,
    pub farm_name: String,
    pub year: i32,
    pub season: i16,
    pub day_of_month: i32,
    pub time_of_day: i32,
    pub days_played: i32,
    pub money: i32,
    pub total_money_earned: i32,
    #[serde(default)]
    pub admin_ids: Vec<i64>,
    pub farmhands: Vec<SavedFarmer>,
}

/// 原子写入存档文件（先写 `.tmp`，将旧正式档保留为 `.old`，再原子重命名替换）。
pub fn save_atomic(save_dir: &Path, snapshot: &SaveFile) -> Result<()> {
    std::fs::create_dir_all(save_dir).map_err(|e| {
        WorldError::InvalidStructure(format!("创建存档目录失败 {}: {e}", save_dir.display()))
    })?;
    let json = serde_json::to_vec_pretty(snapshot)
        .map_err(|e| WorldError::InvalidStructure(format!("序列化存档 JSON 失败: {e}")))?;

    let tmp_path = save_dir.join(TMP_FILE_NAME);
    let main_path = save_dir.join(SAVE_FILE_NAME);
    let old_path = save_dir.join(BACKUP_FILE_NAME);

    std::fs::write(&tmp_path, &json).map_err(|e| {
        WorldError::InvalidStructure(format!("写入临时存档失败 {}: {e}", tmp_path.display()))
    })?;
    if main_path.exists() {
        let _ = std::fs::rename(&main_path, &old_path);
    }
    std::fs::rename(&tmp_path, &main_path).map_err(|e| {
        WorldError::InvalidStructure(format!("原子替换正式存档失败 {}: {e}", main_path.display()))
    })?;
    info!(
        path = %main_path.display(),
        year = snapshot.year,
        season = snapshot.season,
        day = snapshot.day_of_month,
        farmhands = snapshot.farmhands.len(),
        "世界存档已原子落盘"
    );
    Ok(())
}

/// 按“主档 → `.old` 备份 → `.tmp` 临时档”顺序容错加载存档。
pub fn load_with_fallback(save_dir: &Path) -> Result<Option<SaveFile>> {
    for candidate in [SAVE_FILE_NAME, BACKUP_FILE_NAME, TMP_FILE_NAME] {
        let path = save_dir.join(candidate);
        if !path.exists() {
            continue;
        }
        match std::fs::read(&path).and_then(|bytes| {
            serde_json::from_slice::<SaveFile>(&bytes).map_err(std::io::Error::other)
        }) {
            Ok(save) => {
                info!(
                    path = %path.display(),
                    year = save.year,
                    season = save.season,
                    day = save.day_of_month,
                    "已从存档恢复世界状态"
                );
                return Ok(Some(save));
            }
            Err(err) => {
                warn!(path = %path.display(), error = %err, "存档文件读取失败，尝试回退备份");
            }
        }
    }
    Ok(None)
}
