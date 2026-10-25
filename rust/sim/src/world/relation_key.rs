//! `RelationKey.cs` 移植 —— 关系键强类型(u64)。
//!
//! 性能动机(C# 侧):2000 主体 × 2000 主体 = 4M 关系单元;
//! u64 键查表零拆箱。**顺序无关**:`RelationKey(a,b) == RelationKey(b,a)`。

/// 关系键。构造时把两个 id 排序后 combine,保证对称。
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash, PartialOrd, Ord)]
pub struct RelationKey {
    pub value: u64,
}

impl RelationKey {
    #[must_use]
    pub fn new(agent_id_a: i32, agent_id_b: i32) -> Self {
        // 排序后 combine → 顺序无关
        let (lo, hi) = if agent_id_a < agent_id_b {
            (agent_id_a, agent_id_b)
        } else {
            (agent_id_b, agent_id_a)
        };
        RelationKey {
            value: (lo as u32 as u64) | ((hi as u32 as u64) << 32),
        }
    }
}

impl std::fmt::Display for RelationKey {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        write!(f, "RelationKey(0x{:016X})", self.value)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    // 移植自 TestRelationKey 的语义(对称性 / 区分度)
    #[test]
    fn symmetric_and_distinct() {
        assert_eq!(RelationKey::new(1, 2), RelationKey::new(2, 1));
        assert_ne!(RelationKey::new(1, 2), RelationKey::new(1, 3));
        assert_ne!(RelationKey::new(1, 2), RelationKey::new(3, 4));
    }

    #[test]
    fn negative_ids_pack_like_csharp() {
        // C#: 排序后 unchecked((ulong)(uint)lo | ((ulong)(uint)hi << 32))
        let k = RelationKey::new(-1, -1);
        assert_eq!(k.value, 0xFFFF_FFFF_FFFF_FFFF);
        // -1 < 1 → lo=-1(低位),hi=1(高位)
        let k2 = RelationKey::new(1, -1);
        assert_eq!(k2.value, (0xFFFF_FFFFu64) | (1u64 << 32));
    }
}
