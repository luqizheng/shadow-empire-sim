// Orders.cs · 界河 · 动作 schema、载荷编解码、数值表
//
// 这里全是**游戏词汇**：march / fire / brace / 骑兵 / 士气 / 补给。
// 引擎一个都不认识 —— 引擎只看到：
//   * ResolvedAction.Schema   一个不透明字符串
//   * ResolvedAction.Payload 一个不透明字符串
//   * ImpactEvent.Type       一个 int
//   * ImpactResult.Changes   一组「调用方自己命名的字段名 → 前后值」
//
// 载荷一律用最短可读编码：整数用不变文化格式化，逗号分隔。

using System;
using System.Globalization;
using ShadowEmpire.Sim;

namespace ShadowEmpire.WarCore
{
    /// <summary>动作 schema —— 约定即契约。引擎不解析它。</summary>
    public static class Schema
    {
        /// <summary>走一格。载荷 "dx,dy"，dx/dy ∈ {-1,0,1}。</summary>
        public const string March = "march.v1";

        /// <summary>向某格开火。载荷 "x,y"。雾里可以往空格子上打。</summary>
        public const string Fire = "fire.v1";

        /// <summary>整备：原地回气，不移动不还击。</summary>
        public const string Brace = "brace.v1";

        /// <summary>世界自治：地形自己变。载荷 "x,y,tile"。</summary>
        public const string Terrain = "terrain.v1";

        /// <summary>补给与士气漂移。载荷 ""。</summary>
        public const string Upkeep = "upkeep.v1";

        /// <summary>援军入场 —— 世界自治给的。载荷 ""。</summary>
        public const string Muster = "muster.v1";

        /// <summary>天气翻转 —— 世界自治给的。载荷 "w"(WeatherKind 的序数)。</summary>
        public const string Climate = "climate.v1";
    }

    /// <summary>ImpactEvent.Type 的取值。引擎把它当不透明 int 原样回显。</summary>
    public static class ImpactType
    {
        public const int March = 1;
        public const int Fire = 2;
        public const int Brace = 3;
        public const int Terrain = 4;
        public const int Upkeep = 5;
        public const int Muster = 6;
        public const int Climate = 7;
    }

    /// <summary>
    /// 状态字段名 —— 这些键会进 append-only 世界史（路径 <c>entities.&lt;id&gt;.&lt;field&gt;</c>）。
    /// 引擎只按键写事实，不解释、不校验。
    /// </summary>
    public static class Field
    {
        public const string Hp = "hp";
        public const string Morale = "morale";
        public const string Supply = "supply";
        public const string X = "x";
        public const string Y = "y";
        public const string Routed = "routed";

        /// <summary>兵种（整军时写，复盘据此认出这个单位）。</summary>
        public const string Kind = "kind";

        /// <summary>
        /// 天气（打在河界锚点 900 上，全图一份）。
        /// 复盘据此还原天色 —— 数值表与状态机在 Climate.cs。
        /// </summary>
        public const string Weather = "weather";

        /// <summary>地形变更：字段名带坐标，复盘时按名字还原地图。</summary>
        public static string TileAt(int x, int y)
        {
            return "tile_" + x.ToString(CultureInfo.InvariantCulture)
                       + "_" + y.ToString(CultureInfo.InvariantCulture);
        }
    }

    /// <summary>数值表与全局约定。全部是本游戏的内容，一行都不进引擎。</summary>
    public static class Rules
    {
        /// <summary>「河界」伪目标：地形变更打在这个 id 上（无单位）。</summary>
        public const int MapAgentId = 900;

        /// <summary>世界自治事件的发件人 id —— 引擎允许 from=0 表示内部触发。</summary>
        public const int WorldAgentId = 0;

        // ---- 时间 ----

        /// <summary>一个回合 = 多少 tick。回合只是**输入权窗口**，世界在这一段里照跑。</summary>
        public const int TurnLength = 20;

        /// <summary>开局一方 4 个单位，双方 8 个。再多控制台就看不下了。</summary>
        public const int SquadSize = 4;

        // ---- 情报 ----

        /// <summary>
        /// 情报保鲜期（tick）。超过就算"曾经有敌人在那"，不再开火。
        /// 这是本 demo 的核心张力：报告在路上时敌人已经动了。
        /// </summary>
        public const int FreshTicks = 6;

        /// <summary>非相邻目击的报告延迟区间（下界含，上界不含）。</summary>
        public const int ReportDelayMin = 1;
        public const int ReportDelayMax = 4;

        // ---- 胜负 ----

        /// <summary>补给断绝多少 tick 后判崩溃。</summary>
        public const int BreakTicks = 24;

        /// <summary>战斗最长 tick 数，超时按「未决」收卷。</summary>
        public const int MaxTicks = 320;

        // ---- 士气与补给 ----

        public const int MaxMorale = 100;
        public const int MaxSupply = 100;

        public const int MoraleFire = -2;      // 开一次火
        public const int MoraleBrace = 5;      // 整备一次
        public const int MoraleUnderPressure = -1;  // 挨着敌人却不还手
        public const int MoraleStarving = -2;  // 断补给

        public const int SupplyOnFort = 8;     // 站在自家砦上
        public const int SupplyOffFort = -1;    // 离砦

        public static int ClampMorale(int v) => v < 0 ? 0 : (v > MaxMorale ? MaxMorale : v);

        public static int ClampSupply(int v) => v < 0 ? 0 : (v > MaxSupply ? MaxSupply : v);
    }

    /// <summary>载荷编解码。引擎不碰这里的任何东西。</summary>
    public static class Payload
    {
        private static string N(int v) => v.ToString(CultureInfo.InvariantCulture);

        public static string Step(int dx, int dy) => N(dx) + "," + N(dy);

        public static string Tile(int x, int y, Tile t) => N(x) + "," + N(y) + "," + N((int)t);

        public static bool TryParseStep(string p, out int dx, out int dy)
        {
            dx = 0; dy = 0;
            if (string.IsNullOrEmpty(p)) return false;
            var parts = p.Split(',');
            if (parts.Length != 2) return false;
            return int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out dx)
                && int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out dy);
        }

        public static bool TryParseTile(string p, out int x, out int y, out int tileOrdinal)
        {
            x = 0; y = 0; tileOrdinal = 0;
            if (string.IsNullOrEmpty(p)) return false;
            var parts = p.Split(',');
            if (parts.Length != 3) return false;
            return int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out x)
                && int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out y)
                && int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out tileOrdinal);
        }

        public static bool TryParsePoint(string p, out int x, out int y)
        {
            return TryParseStep(p, out x, out y);
        }

        // ---- 战场情报（塞进 PayloadRef.ContentId；引擎只当一个 long 搬运）----

        /// <summary>
        /// 目击报告的打包：x(高) | y(中) | 实力档(低)。
        /// 接收方拿到的是「某处有敌人、看起来多强」，**不是敌人是谁、在不在动**。
        /// </summary>
        public static PayloadRef PackContact(int x, int y, int band)
        {
            long packed = ((long)x << 32) | ((long)y << 16) | (long)band;
            return new PayloadRef("contact.v1", packed, 8);
        }

        public static bool TryUnpackContact(PayloadRef p, out int x, out int y, out int band)
        {
            x = 0; y = 0; band = 0;
            if (!string.Equals(p.Schema, "contact.v1", StringComparison.Ordinal)) return false;
            long v = p.ContentId;
            x = (int)(v >> 32);
            y = (int)((v >> 16) & 0xFFFF);
            band = (int)(v & 0xFFFF);
            return true;
        }

        // ---- 天气（动作载荷是字符串序数；消息载荷塞进 PayloadRef.ContentId）----

        public static string Weather(WeatherKind w) => N((int)w);

        public static bool TryParseWeather(string p, out WeatherKind w)
        {
            w = WeatherKind.Clear;
            if (string.IsNullOrEmpty(p)) return false;
            int v;
            if (!int.TryParse(p, NumberStyles.Integer, CultureInfo.InvariantCulture, out v)) return false;
            if (v < 0 || v > (int)WeatherKind.Snow) return false;
            w = (WeatherKind)v;
            return true;
        }

        /// <summary>气候广播的打包:weather 序数原样进 ContentId(引擎只当一个 long 搬运)。</summary>
        public static PayloadRef PackWeather(WeatherKind w)
        {
            return new PayloadRef("climate.v1", (long)w, 4);
        }

        public static bool TryUnpackWeather(PayloadRef p, out WeatherKind w)
        {
            w = WeatherKind.Clear;
            if (!string.Equals(p.Schema, "climate.v1", StringComparison.Ordinal)) return false;
            long v = p.ContentId;
            if (v < 0 || v > (long)WeatherKind.Snow) return false;
            w = (WeatherKind)v;
            return true;
        }
    }
}
