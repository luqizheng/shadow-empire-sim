using System.Collections.Generic;

namespace ShadowEmpire.Sim
{
    /// <summary>
    /// 世界状态快照（引擎侧核心数据形状）。
    ///
    /// <para>
    /// 历史：原本与 <c>NationState</c> 共存于 <c>NationState.cs</c>。
    /// 2026-XX 评审把 <c>NationState</c> 判定为游戏内容、迁出到 policy 项目
    /// <c>Nirvana.Core/Domain/NationState.cs</c>；本类（<c>WorldState</c>）属
    /// 引擎侧基础设施（事件引擎 / 世界历史 / 世界读取器 / 种子加载都依赖它），
    /// 留 sim 引擎。文件因此拆分。
    /// </para>
    ///
    /// <para>
    /// <b>2026-XX 评审字段</b>：<c>Nations</c> 字典的 value 类型从 <c>NationState</c> 改为
    /// <c>object</c> —— sim 引擎不持有 game-rule 类型；调用方把 <c>NationState</c> 实例
    /// 作为 object 塞入。WorldStateReader / ImpactResolver 等需要访问字段的代码同样不再
    /// 直接读字段，要么走 <see cref="WorldStateReader"/> 的字段映射表，要么走
    /// <see cref="IImpactResolver"/> 的回调。
    /// </para>
    /// </summary>
    public class WorldState
    {
        public int CurrentTick { get; set; }
        public Dictionary<string, object> Nations { get; set; } = new();
        public SimRNG RNG { get; set; }

        /// <summary>
        /// 世界种子（只读）。
        ///
        /// <para>
        /// <b>2026-09-25 新增留痕</b>：原构造参数 <c>seed</c> 只用于派生
        /// <see cref="RNG"/>，**不留存**。事件引擎需要按域派生同一 tick 排序的
        /// tiebreak 键（<c>tiebreak.&lt;pendingId&gt;</c> · 用户「必要的随机」），
        /// 而分域流必须由种子派生（ADR-0001 D2），故在此显式保留种子。
        /// 只读：种子在一局内不可变（改种子 = 换一局 = 换 WorldState）。
        /// </para>
        /// </summary>
        public int Seed { get; private set; }

        public WorldState(int seed = 42, string rngDomain = "world.bootstrap")
        {
            Seed = seed;
            RNG = new SimRNG(seed, rngDomain);
            CurrentTick = 0;
        }

        public object GetNation(string name)
        {
            return Nations.TryGetValue(name, out var n) ? n : null;
        }
    }
}