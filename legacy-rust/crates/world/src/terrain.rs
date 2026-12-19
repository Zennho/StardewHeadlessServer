//! 地形植被（`Tree`、`Grass`）与大型资源块（`ResourceClump`）精确 Full 编解码。

use netcode::{NetReader, NetRoot, NetVersion, NetWriter, Vector2};

use crate::error::{Result, WorldError};
use crate::types::{read_expected_empty_dict_or_set, read_net_string, write_empty_count, write_net_string};

/// 野生树木 `StardewValley.TerrainFeatures.Tree`（`TerrainFeature 1 + Tree 16 = 17` 项）。
#[derive(Debug, Clone, PartialEq)]
pub struct TreeState {
    pub growth_stage: i32,
    pub tree_type: String,
    pub health: f32,
    pub flipped: bool,
}

impl TreeState {
    /// 构造默认野生树（`"1"`=橡树, `"2"`=枫树, `"3"`=松树）。
    pub fn new(tree_type: &str, growth_stage: i32, flipped: bool) -> Self {
        Self {
            growth_stage,
            tree_type: tree_type.to_string(),
            health: 10.0,
            flipped,
        }
    }

    fn write_fields_full(&self, w: &mut NetWriter) {
        // TerrainFeature (1 项)
        write_empty_count(w); // 0: modData
        // Tree (16 项精确顺序)
        w.write_i32(self.growth_stage); // 0: growthStage
        write_net_string(w, Some(&self.tree_type)); // 1: treeType
        w.write_f32(self.health); // 2: health
        w.write_bool(self.flipped); // 3: flipped
        w.write_bool(false); // 4: stump
        w.write_bool(false); // 5: tapped
        w.write_bool(false); // 6: hasSeed
        w.write_bool(false); // 7: fertilized
        w.write_bool(false); // 8: shakeLeft
        w.write_bool(false); // 9: falling
        w.write_bool(false); // 10: destroy
        w.write_i64(0); // 11: lastPlayerToHit
        w.write_bool(false); // 12: wasShakenToday
        w.write_bool(false); // 13: hasMoss
        w.write_bool(false); // 14: isTemporaryGreenRainTree
        w.write_bool(false); // 15: stopGrowingMoss
    }

    fn read_fields_full(r: &mut NetReader<'_>) -> Result<Self> {
        read_expected_empty_dict_or_set(r, "Tree.modData")?;
        let growth_stage = r.read_i32()?; // 0
        let tree_type = read_net_string(r)?.unwrap_or_default(); // 1
        let health = r.read_f32()?; // 2
        let flipped = r.read_bool()?; // 3
        for _ in 4..=10 {
            let _ = r.read_bool()?;
        }
        let _ = r.read_i64()?; // 11
        for _ in 12..=15 {
            let _ = r.read_bool()?;
        }
        Ok(Self {
            growth_stage,
            tree_type,
            health,
            flipped,
        })
    }
}

/// 草丛 `StardewValley.TerrainFeatures.Grass`（`TerrainFeature 1 + Grass 3 = 4` 项）。
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct GrassState {
    pub grass_type: u8,
    pub number_of_weeds: i32,
    pub grass_source_offset: i32,
}

impl GrassState {
    /// 构造默认普通草丛（`grass_type = 1`，偏移按季节 `0=春, 20=夏, 40=秋, 80=冬`）。
    pub fn seasonal(season: i16, number_of_weeds: i32) -> Self {
        let grass_source_offset = match season {
            1 => 20,
            2 => 40,
            3 => 80,
            _ => 0,
        };
        Self {
            grass_type: 1,
            number_of_weeds,
            grass_source_offset,
        }
    }

    fn write_fields_full(&self, w: &mut NetWriter) {
        write_empty_count(w); // TerrainFeature#0: modData
        w.write_u8(self.grass_type); // 0: grassType
        w.write_i32(self.number_of_weeds); // 1: numberOfWeeds
        w.write_i32(self.grass_source_offset); // 2: grassSourceOffset
    }

    fn read_fields_full(r: &mut NetReader<'_>) -> Result<Self> {
        read_expected_empty_dict_or_set(r, "Grass.modData")?;
        Ok(Self {
            grass_type: r.read_u8()?,
            number_of_weeds: r.read_i32()?,
            grass_source_offset: r.read_i32()?,
        })
    }
}

/// 地点 `terrainFeatures` 多态容器元素枚举。
#[derive(Debug, Clone, PartialEq)]
pub enum TerrainFeatureState {
    Tree(TreeState),
    Grass(GrassState),
}

impl TerrainFeatureState {
    /// 以 `NetRef<TerrainFeature>.WriteFull` 格式写出。
    pub fn write_ref_full(&self, w: &mut NetWriter) {
        NetVersion::new().write(w);
        match self {
            Self::Tree(t) => {
                w.write_string("StardewValley.TerrainFeatures.Tree");
                t.write_fields_full(w);
            }
            Self::Grass(g) => {
                w.write_string("StardewValley.TerrainFeatures.Grass");
                g.write_fields_full(w);
            }
        }
    }

    /// 读取 `NetRef<TerrainFeature>.ReadFull`。
    pub fn read_ref_full(r: &mut NetReader<'_>) -> Result<Option<Self>> {
        let (_ver, base) = NetRoot::read_full_header(r, false)?;
        let type_name = match base {
            netcode::NetRefBaseValue::TypeName(n) if n.is_empty() => return Ok(None),
            netcode::NetRefBaseValue::TypeName(n) => n,
            other => {
                return Err(WorldError::InvalidStructure(format!(
                    "TerrainFeature 预期类型名头，实际收到 {other:?}"
                )));
            }
        };
        match type_name.as_str() {
            "StardewValley.TerrainFeatures.Tree" => {
                Ok(Some(Self::Tree(TreeState::read_fields_full(r)?)))
            }
            "StardewValley.TerrainFeatures.Grass" => {
                Ok(Some(Self::Grass(GrassState::read_fields_full(r)?)))
            }
            other => Err(WorldError::InvalidStructure(format!(
                "不支持的 TerrainFeature 子类: {other}"
            ))),
        }
    }
}

/// 大型资源块 `StardewValley.TerrainFeatures.ResourceClump`（`TerrainFeature 1 + ResourceClump 6 = 7` 项）。
#[derive(Debug, Clone, PartialEq)]
pub struct ResourceClumpState {
    pub width: i32,
    pub height: i32,
    pub parent_sheet_index: i32,
    pub health: f32,
    pub tile: Vector2,
    pub texture_name: Option<String>,
}

impl ResourceClumpState {
    /// 构造 2x2 资源块（`600`=大树桩, `602`=空心大木头, `672`=大巨石）。
    pub fn new_2x2(parent_sheet_index: i32, tile: Vector2) -> Self {
        let health = match parent_sheet_index {
            602 => 20.0,
            600 | 672 => 10.0,
            _ => 10.0,
        };
        Self {
            width: 2,
            height: 2,
            parent_sheet_index,
            health,
            tile,
            texture_name: None,
        }
    }

    /// 以 `NetRef<ResourceClump>.WriteFull` 格式写出完整 7 项。
    pub fn write_ref_full(&self, w: &mut NetWriter) {
        NetVersion::new().write(w);
        w.write_string("StardewValley.TerrainFeatures.ResourceClump");
        write_empty_count(w); // TerrainFeature#0: modData
        w.write_i32(self.width); // 0: width
        w.write_i32(self.height); // 1: height
        w.write_i32(self.parent_sheet_index); // 2: parentSheetIndex
        w.write_f32(self.health); // 3: health
        w.write_vector2(self.tile); // 4: netTile
        write_net_string(w, self.texture_name.as_deref()); // 5: textureName
    }

    /// 读取 `NetRef<ResourceClump>.ReadFull`。
    pub fn read_ref_full(r: &mut NetReader<'_>) -> Result<Option<Self>> {
        let (_ver, base) = NetRoot::read_full_header(r, false)?;
        if base.is_null() {
            return Ok(None);
        }
        read_expected_empty_dict_or_set(r, "ResourceClump.modData")?;
        Ok(Some(Self {
            width: r.read_i32()?,
            height: r.read_i32()?,
            parent_sheet_index: r.read_i32()?,
            health: r.read_f32()?,
            tile: r.read_vector2()?,
            texture_name: read_net_string(r)?,
        }))
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn terrain_and_resource_clump_roundtrip_zero_remainder() {
        let tree = TerrainFeatureState::Tree(TreeState::new("2", 5, true));
        let grass = TerrainFeatureState::Grass(GrassState::seasonal(1, 3));
        for tf in [tree, grass] {
            let mut w = NetWriter::new();
            tf.write_ref_full(&mut w);
            let bytes = w.into_bytes();
            let mut r = NetReader::new(&bytes);
            let decoded = TerrainFeatureState::read_ref_full(&mut r).unwrap().unwrap();
            assert_eq!(r.remaining(), 0);
            assert_eq!(decoded, tf);
        }

        for idx in [600, 602, 672] {
            let rc = ResourceClumpState::new_2x2(idx, Vector2 { x: 20.0, y: 30.0 });
            let mut w = NetWriter::new();
            rc.write_ref_full(&mut w);
            let bytes = w.into_bytes();
            let mut r = NetReader::new(&bytes);
            let decoded = ResourceClumpState::read_ref_full(&mut r).unwrap().unwrap();
            assert_eq!(r.remaining(), 0);
            assert_eq!(decoded, rc);
        }
    }
}
