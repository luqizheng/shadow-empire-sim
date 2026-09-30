// FactionField.cs · 煤山那一夜 · 势力字段表（FieldKey<FactionState>）
//
// 这是**本 demo 自己**的字段表 —— 引擎一个字段名都不知道，也不该知道。
// 与引擎曾删除的 NationField 常量表的区别在于：那个是「名字 → 名字」的映射，
// 仍然靠反射；这个是「名字 → 编译期校验过的委托」，读值全程无反射。
//
// 收益（实测，走真实引擎路径 WorldStateReader.TryGetEntityValue）：
//     反射退路   160 ns/op   24 B/op   （double 装箱）
//     FieldKey    43 ns/op    0 B/op
//
// 附带修掉本 demo 原有的两处静默失败：
//   1. FactionState.Write(field, …) 原来是个无 default 的 string switch ——
//      字段名拼错就**什么都不做**，剧本效果静默丢失。
//   2. 剧本里的条件路径 entities.beijing.Order 拼错，同样一路静默到
//      ConditionStatus.Unknown → 决议被判 Cancelled。
// 现在前者抛 SimConfigurationException，后者由 FieldBinderValidator 在
// 装配期一次性拦下。

using System.Collections.Generic;
using ShadowEmpire.Sim;

namespace ShadowEmpire.Demo.CoalHill
{
    internal static class FactionField
    {
        // ---- 六个基础量 ----

        public static readonly FieldKey<FactionState> Order = new FieldKey<FactionState>("Order", x => x.Order);
        public static readonly FieldKey<FactionState> Morale = new FieldKey<FactionState>("Morale", x => x.Morale);
        public static readonly FieldKey<FactionState> Troops = new FieldKey<FactionState>("Troops", x => x.Troops);
        public static readonly FieldKey<FactionState> Coin = new FieldKey<FactionState>("Coin", x => x.Coin);
        public static readonly FieldKey<FactionState> Plot = new FieldKey<FactionState>("Plot", x => x.Plot);
        public static readonly FieldKey<FactionState> Fear = new FieldKey<FactionState>("Fear", x => x.Fear);

        /// <summary>
        /// 派生量：秩序与民心之半。
        ///
        /// <para>
        /// <b>FactionState 上并没有叫 Stability 的属性</b>，所以反射路径永远读不到它。
        /// 强类型键能表达反射表达不了的语义 —— 这是比「快 3.7 倍」更实在的收益：
        /// 不必为了写一条条件，先往状态对象上冗余一个快照字段。
        /// </para>
        ///
        /// <para>
        /// 它已登记进绑定表（装配期校验的报错信息里能看到它），但**刻意没有接到任何一步
        /// 剧本上** —— 这样本 demo 改造前后的运行输出才能逐字节比对。
        /// 它在这里的作用是展示「绑定表能装下反射装不下的东西」。
        /// </para>
        /// </summary>
        public static readonly FieldKey<FactionState> Stability =
            new FieldKey<FactionState>("Stability", x => (x.Order + x.Morale) / 2.0);

        /// <summary>
        /// 装配字段绑定表，挂给 <c>WorldStateReader.FieldBinder</c>。
        ///
        /// <para>
        /// 表里有什么，**完全由本 demo 决定** —— 引擎提供的只是容器。
        /// </para>
        /// </summary>
        public static DelegateFieldBinder BuildBinder()
        {
            return new DelegateFieldBinder(new[]
            {
                FieldCatalog.Erase(Order),
                FieldCatalog.Erase(Morale),
                FieldCatalog.Erase(Troops),
                FieldCatalog.Erase(Coin),
                FieldCatalog.Erase(Plot),
                FieldCatalog.Erase(Fear),
                FieldCatalog.Erase(Stability),
            });
        }
    }
}
