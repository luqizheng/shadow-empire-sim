using System;
using System.Collections.Generic;

namespace ShadowEmpire.Sim
{
    /// <summary>
    /// #34 R1 · 三层人口。
    ///
    /// <para>
    /// 干部层全预制（唯一进 P 合成的成员项、#14 棋盘唯一棋子来源）；活跃层是具名
    /// 「生活卡」、惰性实例化；背景层是纯统计量（不具名），只在需要时按
    /// <c>social.roster.bg.&lt;faction_id&gt;.&lt;index&gt;</c> 确定性提拔升层。
    /// </para>
    /// </summary>
    public enum NpcTier
    {
        /// <summary>干部层（每帮 3–6 人，全预制）。</summary>
        Cadre = 0,

        /// <summary>活跃层（具名生活卡，惰性实例化）。</summary>
        Active = 1,

        /// <summary>背景层（纯统计量，需提拔时才成卡）。</summary>
        Background = 2,
    }

    /// <summary>
    /// #34 状态表 · NPC 状态。
    ///
    /// <para>
    /// <see cref="Promoted"/> 是「背景层按需提拔」的瞬态。本实现把提拔做成**原子操作**
    /// （提拔返回的卡直接落 <see cref="Alive"/>，故 #36 F1/F2 的 <c>status = alive</c>
    /// 谓词对提拔卡成立）；保留该成员供 #14 棋盘与存档表达「此人由提拔而来」。
    /// </para>
    /// </summary>
    public enum NpcStatus
    {
        /// <summary>在册可用（默认）。</summary>
        Alive = 0,

        /// <summary>背景层提拔升层的瞬态（见类型注释）。</summary>
        Promoted = 1,

        /// <summary>#12 逮捕 / #13 抓现行；移出采样池。</summary>
        Arrested = 2,

        /// <summary>#11 事件后果 / #14 斩首。终态。</summary>
        Dead = 3,

        /// <summary>#8 策反变节；其关系边按新雇主重写。</summary>
        Defected = 4,
    }

    /// <summary>
    /// #34 R3 · 关系边类型：七类**生活边** + 两类**外部引用边**。
    ///
    /// <para>
    /// 生活边与高权重靶标边的**分类按靶标身份、不按边类型**（见
    /// <see cref="NpcRelationEdge.IsHighWeightTarget"/>）：<c>patron</c> / <c>client</c>
    /// 是外部引用节点专用的边类型，只出现在靶标序列里。
    /// </para>
    /// </summary>
    public enum RelationKind
    {
        /// <summary>亲属（血缘，不可选、不可解除）。</summary>
        Kin = 0,

        /// <summary>同乡。</summary>
        Home = 1,

        /// <summary>雇佣。</summary>
        Employ = 2,

        /// <summary>债务。</summary>
        Debt = 3,

        /// <summary>共用客户。</summary>
        SharedClient = 4,

        /// <summary>旧怨（#15 矛盾素材）。</summary>
        Grudge = 5,

        /// <summary>亲密（伴侣 / 情人 / 女伴；可建立可解除，唯一高概率跨帮的边）。</summary>
        Intimate = 6,

        /// <summary>保护伞（外部引用边：指向 #8 指挥官一类非名册节点）。</summary>
        Patron = 7,

        /// <summary>客户（外部引用边：指向 #21 财团 / 媒体线人一类非名册节点）。</summary>
        Client = 8,
    }

    /// <summary>
    /// 关系边类型的**确定性顺序表**。
    ///
    /// <para>
    /// 抽取顺序冻结在此：改动数组顺序或长度即改变
    /// <c>social.edges.&lt;npc_id&gt;.&lt;k&gt;</c> 的抽取结果、**破确定性重放**
    /// （#34 接缝②「抽取顺序即契约」）。
    /// </para>
    /// </summary>
    public static class RelationKinds
    {
        /// <summary>七类生活边（R3 列举序，冻结）。</summary>
        public static readonly RelationKind[] LifeEdges =
        {
            RelationKind.Kin,
            RelationKind.Home,
            RelationKind.Employ,
            RelationKind.Debt,
            RelationKind.SharedClient,
            RelationKind.Grudge,
            RelationKind.Intimate,
        };

        /// <summary>高权重靶标边允许的类型 = 七类 ∪ {patron, client}（R3，冻结）。</summary>
        public static readonly RelationKind[] TargetEdges =
        {
            RelationKind.Kin,
            RelationKind.Home,
            RelationKind.Employ,
            RelationKind.Debt,
            RelationKind.SharedClient,
            RelationKind.Grudge,
            RelationKind.Intimate,
            RelationKind.Patron,
            RelationKind.Client,
        };

        /// <summary>是否属七类生活边。</summary>
        public static bool IsLifeEdge(RelationKind kind)
        {
            return (int)kind >= (int)RelationKind.Kin && (int)kind <= (int)RelationKind.Intimate;
        }
    }

    /// <summary>
    /// #34 R3 · 一张生活卡的一条关系边。
    ///
    /// <para>
    /// 边的两端二选一：名册内 NPC（<see cref="TargetNpcId"/>）或外部引用节点
    /// （<see cref="ExternalTargetId"/>：#8 指挥官 / #21 财团 / 媒体线人）。外部引用
    /// 节点不持有 <see cref="NpcCard"/>，其 alive 与效忠由各自系统给（#8 / #21 落章前
    /// 用桩节点，见 #34 AC）。
    /// </para>
    /// </summary>
    public sealed class NpcRelationEdge
    {
        /// <summary>边类型。</summary>
        public RelationKind Kind { get; set; }

        /// <summary>边另一端的名册 NPC id；外部引用节点为 null。</summary>
        public string TargetNpcId { get; set; }

        /// <summary>外部引用节点 id；名册内的边为 null。</summary>
        public string ExternalTargetId { get; set; }

        /// <summary>边强度，取 1–3（`relations.strength_range`，CONSTANT）。</summary>
        public int Strength { get; set; }

        /// <summary>
        /// 是否为**高权重靶标边**（终点 ∈ 干部层成员 / 保护伞·#8 指挥官 /
        /// 客户·#21 财团与媒体线人）。
        ///
        /// <para>
        /// 分类**按靶标身份、不按边类型**——干部层成员同时持有 <see cref="NpcCard"/>，
        /// 但指向它的边仍是靶标边、不因「终点有卡」被误判为生活边（#34 R3 / AC）。
        /// </para>
        /// </summary>
        public bool IsHighWeightTarget { get; set; }
    }

    /// <summary>
    /// #34 R2 · 生活卡（NPC 名册的最小单位）。
    ///
    /// <para>
    /// <b>字段口径</b>：<see cref="Position"/> 是 <b>R2「十一个字段」之外</b>的第 12 个字段
    /// ——R1 明确干部层名册含「职位」，而 #36 的 <c>position_weight</c>（F2 的
    /// <c>authority</c> 项）与 F3 的「长老 = 干部层非 Leader」判定都硬依赖它，但 R2 的字段表
    /// 漏列。仅干部层有值，活跃层 / 提拔卡为 null。
    /// </para>
    ///
    /// <para>
    /// <b>惰性求值</b>：活跃层卡只在被抽样或沿关系边唤醒时才实例化（见
    /// <see cref="FactionRoster.Materialize"/>）。卡上的静态字段（街区 / 谋生 / 声望 /
    /// 中心性 / 关系边）全部由 seed 派生，同一 <see cref="NpcId"/> 恒得同卡。
    /// </para>
    /// </summary>
    public sealed class NpcCard
    {
        /// <summary>确定性 id（`cadre-&lt;faction_id&gt;-&lt;index&gt;` / `active-…` / `bg-…`）。</summary>
        public string NpcId { get; set; }

        /// <summary>所属帮派 id。</summary>
        public string FactionId { get; set; }

        /// <summary>所属人口层。</summary>
        public NpcTier Tier { get; set; }

        /// <summary>谋生方式（取值来自配置的 `livelihood.list`，同时决定「生意重叠」）。</summary>
        public string Livelihood { get; set; }

        /// <summary>常驻街区 id（#24 落章前由配置 / seed 兜底给）。</summary>
        public string DistrictId { get; set; }

        /// <summary>街区语义标签（供 #35 选角槽 `district_tag` 解析；与街区 id 一一对应）。</summary>
        public string DistrictTag { get; set; }

        /// <summary>关系边（生活边 + 高权重靶标边）。</summary>
        public List<NpcRelationEdge> Relations { get; set; } = new List<NpcRelationEdge>();

        /// <summary>个人仇恨，0–10（tick 末统一衰减 −1，clamp ≥ 0）。</summary>
        public int PersonalH { get; set; }

        /// <summary>声望，0–100。</summary>
        public float Prestige { get; set; }

        /// <summary>关系网度中心性，≥ 0（进 P 合成与 F2 时开平方）。</summary>
        public float Centrality { get; set; }

        /// <summary>当前状态。</summary>
        public NpcStatus Status { get; set; }

        /// <summary>
        /// 干部层职位（R1「职位」；见类型注释的「字段口径」）。活跃层 / 提拔卡为 null。
        /// </summary>
        public FactionPosition? Position { get; set; }

        /// <summary>生活边（终点不是高权重节点的边），只读视图。</summary>
        public IEnumerable<NpcRelationEdge> LifeEdges()
        {
            for (int i = 0; i < Relations.Count; i++)
            {
                if (!Relations[i].IsHighWeightTarget) yield return Relations[i];
            }
        }

        /// <summary>高权重靶标边（终点是高权重节点的边），只读视图。</summary>
        public IEnumerable<NpcRelationEdge> TargetEdges()
        {
            for (int i = 0; i < Relations.Count; i++)
            {
                if (Relations[i].IsHighWeightTarget) yield return Relations[i];
            }
        }
    }
}
