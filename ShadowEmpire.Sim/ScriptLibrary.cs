using System;
using System.Collections.Generic;

namespace ShadowEmpire.Sim
{
    /// <summary>
    /// v0.53.5 #34 历史质感剧本库（2026-09-23 W4-2 落地 · 最小可用实现）
    ///
    /// <para>
    /// §19 第五幕落档 1936 西安事变 + §19 附录 B 新增 5-10 个关键节点。
    /// Q12-A 拍板：8 节点 = 1 西安事变 + 7 附录 B 节点。
    /// </para>
    ///
    /// <para>
    /// 剧本结构 5 部分：①历史背景 ②玩家可做动作 3-5 个 ③系统反应（§16.4 / §15.6 / §16.4 家族利益）④涌现后果 ⑤反设计警告
    /// 公理 8 + 10 强化：公理 8 化名独立创造 + 不写历史评价
    /// 玩家决策空间保护：5 个玩家动作中至少 3 个可用（公理 6 多人博弈）
    /// </para>
    /// </summary>
    public static class ScriptLibrary
    {
        public const int TotalNodeCount = 8;
        public const int CoreXiAnCount = 1;
        public const int AppendixBCount = 7;
        public const int MinPlayerActions = 3;  // 玩家决策空间下限

        /// <summary>
        /// 历史剧本节点（§19 第五幕 + 附录 B · Q12-A 拍板）。
        /// </summary>
        public sealed class ScriptNode
        {
            /// <summary>节点 ID（西安事变 = 1，附录 B = 2-8）。</summary>
            public int Id { get; set; }

            /// <summary>节点名称（公理 8 化名）。</summary>
            public string Name { get; set; }

            /// <summary>时段（公理 8 化名）。</summary>
            public string Era { get; set; }

            /// <summary>类型（政治/军事/外交/民生/复合）。</summary>
            public ScriptNodeType Type { get; set; }

            /// <summary>触发复杂度（高/中/低）。</summary>
            public ScriptComplexity Complexity { get; set; }

            /// <summary>玩家可做动作列表（3-5 个）。</summary>
            public List<PlayerAction> PlayerActions { get; set; }

            /// <summary>5 部分结构：①历史背景 ②玩家动作 ③系统反应 ④涌现后果 ⑤反设计警告。</summary>
            public ScriptStructure Structure { get; set; }
        }

        /// <summary>剧本节点类型。</summary>
        public enum ScriptNodeType
        {
            /// <summary>政治事件（清洗/政变/法案）。</summary>
            Political,

            /// <summary>军事事件（战役/兵变/调动）。</summary>
            Military,

            /// <summary>外交事件（条约/通牒/制裁）。</summary>
            Diplomatic,

            /// <summary>民生事件（饥荒/工运/学运）。</summary>
            Civil,

            /// <summary>政治/军事复合（如西安事变）。</summary>
            PoliticalMilitaryComplex,
        }

        /// <summary>剧本节点复杂度（决定触发频率 · 数值序：Low < Medium < High）。</summary>
        public enum ScriptComplexity
        {
            /// <summary>低复杂度（辅助节点 · 1-3 次/局）。</summary>
            Low = 0,

            /// <summary>中复杂度（次要节点 · 1-2 次/局）。</summary>
            Medium = 1,

            /// <summary>高复杂度（核心节点 · 1 次/局）。</summary>
            High = 2,
        }

        /// <summary>玩家可做动作（公理 6 多人博弈 · 5 个候选）。</summary>
        public enum PlayerAction
        {
            /// <summary>情报刺探（Lv.0+ 可见）。</summary>
            IntelligenceProbe,

            /// <summary>人事影响（Lv.2+ 可见）。</summary>
            PersonnelInfluence,

            /// <summary>暗中支持（Lv.3+ 可见 · 模糊）。</summary>
            CovertSupport,

            /// <summary>直接阻止（Lv.4+ 可见 · 清晰）。</summary>
            DirectIntervention,

            /// <summary>任其自然（无情报等级要求 · 涌现）。</summary>
            LetItDevelop,
        }

        /// <summary>5 部分剧本结构（每部分独立字符串）。</summary>
        public sealed class ScriptStructure
        {
            public string HistoricalBackground { get; set; }
            public List<PlayerAction> PlayerActionsSummary { get; set; }
            public string SystemReaction { get; set; }
            public string EmergentConsequence { get; set; }
            public string AntiDesignWarnings { get; set; }
        }

        /// <summary>
        /// §19 第五幕核心节点（1936 西安事变 · Q12-A 拍板）。
        /// </summary>
        public static ScriptNode XiAnIncident1936()
        {
            return new ScriptNode
            {
                Id = 1,
                Name = "1936 西安事变（公理 8 化名版）",
                Era = "1936-12-12",
                Type = ScriptNodeType.PoliticalMilitaryComplex,
                Complexity = ScriptComplexity.High,
                PlayerActions = new List<PlayerAction>
                {
                    PlayerAction.IntelligenceProbe,
                    PlayerAction.PersonnelInfluence,
                    PlayerAction.CovertSupport,
                    PlayerAction.DirectIntervention,
                    PlayerAction.LetItDevelop,
                },
                Structure = new ScriptStructure
                {
                    HistoricalBackground = "西北军统帅扣留中央军政首脑 · 要求停止内战 · 公理 8 化名",
                    PlayerActionsSummary = new List<PlayerAction>
                    {
                        PlayerAction.IntelligenceProbe,
                        PlayerAction.PersonnelInfluence,
                        PlayerAction.CovertSupport,
                        PlayerAction.DirectIntervention,
                        PlayerAction.LetItDevelop,
                    },
                    SystemReaction = "§16.4 七势力联动 + §15.6 三个月级联 + §16.4 家族利益 4 维权衡",
                    EmergentConsequence = "公理 0 · 玩家绝对不可预知完整结果",
                    AntiDesignWarnings = "不许做成历史预测 + 不许写成流程图 + 不许写历史评价",
                },
            };
        }

        /// <summary>
        /// §19 附录 B 节点列表（7 个 · Q12-A 拍板）。
        /// </summary>
        public static List<ScriptNode> AppendixBNodes()
        {
            return new List<ScriptNode>
            {
                AppendixBNode(2, "412 政变", "1927-04-12", ScriptNodeType.Political, ScriptComplexity.Medium),
                AppendixBNode(3, "918 事变", "1931-09-18", ScriptNodeType.Diplomatic, ScriptComplexity.High),
                AppendixBNode(4, "济南惨案", "1928-05-03", ScriptNodeType.Diplomatic, ScriptComplexity.Medium),
                AppendixBNode(5, "长征", "1934-10", ScriptNodeType.Military, ScriptComplexity.High),
                AppendixBNode(6, "128 淞沪抗战", "1932-01-28", ScriptNodeType.Military, ScriptComplexity.Medium),
                AppendixBNode(7, "孙中山逝世", "1925-03-12", ScriptNodeType.Political, ScriptComplexity.Low),
                AppendixBNode(8, "临城劫车案", "1923-05-06", ScriptNodeType.Civil, ScriptComplexity.Low),
            };
        }

        /// <summary>
        /// 附录 B 节点工厂（避免重复代码）。
        /// </summary>
        private static ScriptNode AppendixBNode(int id, string name, string era,
                                                 ScriptNodeType type, ScriptComplexity complexity)
        {
            return new ScriptNode
            {
                Id = id,
                Name = name + "（公理 8 化名版）",
                Era = era,
                Type = type,
                Complexity = complexity,
                PlayerActions = new List<PlayerAction>
                {
                    PlayerAction.IntelligenceProbe,
                    PlayerAction.PersonnelInfluence,
                    PlayerAction.CovertSupport,
                    PlayerAction.DirectIntervention,
                    PlayerAction.LetItDevelop,
                },
                Structure = new ScriptStructure
                {
                    HistoricalBackground = name + " · 公理 8 化名",
                    PlayerActionsSummary = new List<PlayerAction>
                    {
                        PlayerAction.IntelligenceProbe,
                        PlayerAction.PersonnelInfluence,
                        PlayerAction.CovertSupport,
                        PlayerAction.DirectIntervention,
                        PlayerAction.LetItDevelop,
                    },
                    SystemReaction = "§16.4 七势力联动 + §15.6 涟漪通道",
                    EmergentConsequence = "公理 0 · 涌现",
                    AntiDesignWarnings = "不许历史预测 + 不许历史评价",
                },
            };
        }

        /// <summary>
        /// 获取所有剧本节点（1 + 7 = 8）。
        /// </summary>
        public static List<ScriptNode> AllNodes()
        {
            var nodes = new List<ScriptNode> { XiAnIncident1936() };
            nodes.AddRange(AppendixBNodes());
            return nodes;
        }

        /// <summary>
        /// §15.0 L3 标准 1（自治性）实现 — 玩家决策空间保护。
        ///   5 个玩家动作中至少 3 个可用
        /// </summary>
        public static bool IsPlayerDecisionSpaceProtected(ScriptNode node)
        {
            if (node == null || node.PlayerActions == null) return false;
            return node.PlayerActions.Count >= MinPlayerActions;
        }

        /// <summary>
        /// H_hq_01 主测 — 触发判据公式。
        ///   触发 = (历史背景匹配) AND (玩家可做动作 ≥ 3 个) AND (涌现复杂度 ≥ 中)
        ///   上限 = 8 节点（Q12-A 拍板锁定）
        ///   下限 = 0（不强制触发）
        /// </summary>
        public static bool ShouldTrigger(ScriptNode node, bool backgroundMatch, ScriptComplexity minComplexity)
        {
            if (node == null) return false;
            if (!backgroundMatch) return false;
            if (node.PlayerActions == null || node.PlayerActions.Count < MinPlayerActions) return false;
            return (int)node.Complexity >= (int)minComplexity;
        }

        /// <summary>
        /// §13.1 #5 占位 — 与 §13.1 #5 "联合协会/京官系统" 正交（不重叠）。
        /// </summary>
        public static readonly string[] RelationshipWith_13_1_5 = new[]
        {
            "§13.1 #5 = 玩家内部政治战场（联合协会/京官系统）",
            "§19 第五幕 + 附录 B = 历史质感剧本节点",
            "正交关系（不重叠）：前者是政治系统，后者是历史事件触发器",
        };
    }
}
