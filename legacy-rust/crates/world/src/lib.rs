//! 《星露谷物语》1.6.15 纯 Rust 世界状态树与多人会话状态机（M2 + M3）。
//!
//! 严格对齐 1.6.15 的 `NetFields` 注册顺序与多人协作子协议：
//! - `NetWorldState`（56 项，支持 56-bit `msg 12` Delta 与时钟推进）
//! - `FarmerTeam`（77 项）
//! - `Character` + `Farmer`（21 + 137 = 158 项 + 最小 `<Farmer>` XML）
//! - `GameLocation`（44 项）及 22 种原版地点子类（含 `Farm` 建筑/植被/杂物、`FarmHouse`、`Greenhouse`、`Town` 等）
//! - `Building`（27 项）/ `PetBowl` / `BuildingPaintColor`（13 项）、`Tree` / `Grass` / `ResourceClump`、`Warp`（7 项）
//! - `WorldObject`（42 项）、`Chest`（62 项）与 `BedFurniture`（54 项）
//! - `ReadySynchronizer`（`msg 31` 两阶段提交）、`NewDaySynchronizer`（`msg 30` + `14` 21 屏障）、`MutexRegistry` / `ChestHit`（`msg 32`）与原子存档持久化

pub mod building;
pub mod error;
pub mod farmer;
pub mod item;
pub mod location;
pub mod mutex;
pub mod new_day;
pub mod persistence;
pub mod ready;
pub mod session_world;
pub mod team;
pub mod terrain;
pub mod types;
pub mod world_map_data;
pub mod world_state;

pub use building::{BuildingKind, BuildingPaintColorState, BuildingState};
pub use error::{Result, WorldError};
pub use farmer::{build_minimal_farmer_xml, FarmerState};
pub use item::{BedFurnitureState, ChestState, WorldObjectState};
pub use location::{LocationKind, LocationRegistry, LocationState};
pub use mutex::{handle_chest_hit, MutexRegistry};
pub use new_day::{NewDayPhase, NewDayStepOutput, NewDaySynchronizer, NEW_DAY_BARRIERS};
pub use persistence::{load_with_fallback, save_atomic, SaveFile, SavedFarmer};
pub use ready::{ReadyState, ReadySynchronizer};
pub use session_world::{ServerAction, SessionConfig, SessionWorld};
pub use team::FarmerTeamState;
pub use terrain::{GrassState, ResourceClumpState, TerrainFeatureState, TreeState};
pub use types::LocationWeatherState;
pub use world_map_data::{
    build_location, farm_warps, is_valid_farm_spawn_tile, populate_default_farm_debris, WarpState,
};
pub use world_state::{NetWorldStateData, WorldDeltaMask};
