// Climate.cs · 界河 · 气候系统 v1
//
// 分层纪律(与引擎"纯机制"裁定同源):
//   * 季节/温度期望 = tick 的**纯函数** —— 零存储、零随机,与条件求值四律同宗。
//   * 天气 = 期望 + 扰动 —— 独立分域流 "world.climate",持久持有,
//     不扰动 combat / dispatch / autonomy 任何一条既有流。
//   * 天气翻转 = 世界自治动作 —— QueueAnchor 进同一影响批次,
//     变了才下单,不变连动作都不产生(Upkeep 的"变了才入史"纪律)。
//
// 地理设定:界河地处温带季风区(华北型),纬度是常量不是网格。
// 季风的全部含义浓缩在两张表里:夏湿冬干的降水概率、夏汛冬枯的水文权重。
// 战略尺度的世界图(纬度带/海陆/山脉/雨影)是后续独立模块 ——
// 它复用的是这里同一条管线:分域流 → QueueAnchor → 影响批次 → 世界史 → 广播。
//
// 两层状态,短暂不同步是刻意的:
//   Current   物理真相 —— 规则读侧(视野/弓兵/补给)立刻生效
//   Committed 已入史值 —— resolver 结算成功后推进
// "考虑期先变天,结算期才入史"与"订单先收、影响后落"同构,同一 tick 内对齐。

using System;
using ShadowEmpire.Sim;

namespace ShadowEmpire.WarCore
{
    /// <summary>四季。序数即查表索引:0 春 1 夏 2 秋 3 冬。</summary>
    public enum Season
    {
        Spring = 0,
        Summer = 1,
        Autumn = 2,
        Winter = 3,
    }

    /// <summary>天气三态。引擎不认识它 —— 它只是载荷里的一个整数。</summary>
    public enum WeatherKind
    {
        Clear = 0,
        Rain = 1,
        Snow = 2,
    }

    public static class Seasons
    {
        public static string Name(this Season s)
        {
            switch (s)
            {
                case Season.Spring: return "春";
                case Season.Summer: return "夏";
                case Season.Autumn: return "秋";
                default: return "冬";
            }
        }
    }

    public static class Weathers
    {
        public static string Name(this WeatherKind w)
        {
            switch (w)
            {
                case WeatherKind.Rain: return "雨";
                case WeatherKind.Snow: return "雪";
                default: return "晴";
            }
        }
    }

    /// <summary>
    /// 气候数值表 —— 全部是本游戏的内容,一行都不进引擎。
    /// 引擎不认识"纬度""季风""降水概率",它只搬运 int 和字符串。
    /// </summary>
    public static class ClimateRules
    {
        /// <summary>界河纬度(北纬,度)。温带季风区 —— 这张表的全部由来,引擎不知纬度为何物。</summary>
        public const int Latitude = 36;

        /// <summary>一季多少刻。Rules.MaxTicks=320,恰好一年。</summary>
        public const int TicksPerSeason = 80;

        /// <summary>天气窗口:每 8 刻掷一次。窗口太密,世界史会被天色刷屏。</summary>
        public const int WindowTicks = 8;

        /// <summary>第一个天气窗口在第 8 刻 —— 开局那一窗是"晴",不必掷。</summary>
        public const int FirstWindowAt = 8;

        // ---- 温度期望(°C,按季查表) ----
        // 夏 26 / 冬 -2:年较差 28 度,温带季风的大陆性全在这两个数里。

        public static int ExpectedTemp(Season s)
        {
            switch (s)
            {
                case Season.Summer: return 26;
                case Season.Winter: return -2;
                default: return 12;   // 春秋同值:过渡带
            }
        }

        // ---- 降水概率(%,每窗一掷) ----
        // 夏 65 / 冬 12:季风的形状 —— 夏湿冬干。春秋是过渡带。

        public static int PrecipChance(Season s)
        {
            switch (s)
            {
                case Season.Summer: return 65;
                case Season.Winter: return 12;
                case Season.Autumn: return 35;
                default: return 30;
            }
        }

        /// <summary>上一窗有降水 → 本窗再降的加成(%)。雨有惯性,不是每窗独立掷硬币。</summary>
        public const int PersistenceBonus = 15;

        // ---- 读侧修正(规则函数租用;调的是数值,引擎不参与) ----

        /// <summary>雨雪蔽目:视野 -1(最低 1 由调用方保证)。</summary>
        public static int SightPenalty(WeatherKind w)
            => w == WeatherKind.Clear ? 0 : 1;

        /// <summary>弓弦怕潮更怕冻:雨天 -2,雪天 -3,别兵种无修正。</summary>
        public static int AtkPenalty(UnitKind kind, WeatherKind w)
        {
            if (kind != UnitKind.Archer || w == WeatherKind.Clear) return 0;
            return w == WeatherKind.Rain ? -2 : -3;
        }

        /// <summary>冬季离砦的补给衰减 —— 雪天同样 -2(封野),其余 -1。</summary>
        public static int OffFortDelta(Season s, WeatherKind w)
            => (s == Season.Winter || w == WeatherKind.Snow) ? SupplyOffFortWinter : Rules.SupplyOffFort;

        private const int SupplyOffFortWinter = -2;

        // ---- 水文:渡口事件的季节权重(关/开/援军,份) ----
        // 夏汛关渡多、冬枯开渡多 —— Autonomy.Fire 查这张表,而不是掷均匀骰。

        public static void FordWeights(Season s, out int close, out int open, out int muster)
        {
            switch (s)
            {
                case Season.Summer: close = 45; open = 10; muster = 45; return;
                case Season.Winter: close = 10; open = 45; muster = 45; return;
                default: close = 25; open = 25; muster = 50; return;   // 春秋:旧均匀概率的节奏
            }
        }

        /// <summary>季节是 tick 的纯函数 —— 不存储,不掷随机。</summary>
        public static Season SeasonOf(int tick)
        {
            return (Season)((tick / TicksPerSeason) % 4);
        }

        /// <summary>降水形态由温度期望决定:&gt;0 落雨,≤0 落雪。</summary>
        public static WeatherKind PrecipKind(int tick)
            => ExpectedTemp(SeasonOf(tick)) > 0 ? WeatherKind.Rain : WeatherKind.Snow;
    }

    /// <summary>
    /// 气候状态机 —— 世界自治的一支,Battle.Step 的 ③ 相位里先于 Autonomy 被调用
    /// (水文概率要读当季)。
    /// </summary>
    internal sealed class Climate
    {
        private readonly Battle _battle;
        private readonly SimRNG _rng;      // "world.climate" 独立分域流,长期持有

        private int _nextWindowAt;
        private bool _lastWasWet;

        public Climate(Battle battle, int seed)
        {
            _battle = battle;
            _rng = new SimRNG(seed, "world.climate");
            _nextWindowAt = ClimateRules.FirstWindowAt;
        }

        /// <summary>当前天气(物理真相)。开局为晴。</summary>
        public WeatherKind Current { get; private set; }

        /// <summary>已写进世界史的天气 —— 结算前它落后 Current 一拍。</summary>
        public WeatherKind Committed { get; private set; }

        public Season Season => ClimateRules.SeasonOf(_battle.Tick);

        /// <summary>本 tick 天候变了什么(给渲染层用;与 Autonomy.LastEvent 同一性质)。</summary>
        public string LastEvent { get; private set; } = "";

        /// <summary>
        /// 每 WindowTicks 刻掷一次窗。变了才下单:天气没变的窗口
        /// 连动作都不产生,更不进世界史。
        /// </summary>
        public void Consider()
        {
            LastEvent = "";
            if (_battle.Tick < _nextWindowAt) return;

            // 下一窗时刻也走本流 —— 同种子必得同一串天气时刻。
            _nextWindowAt = _battle.Tick + ClimateRules.WindowTicks;

            int chance = ClimateRules.PrecipChance(Season);
            if (_lastWasWet) chance += ClimateRules.PersistenceBonus;

            bool wet = _rng.NextInt(0, 100) < chance;
            _lastWasWet = wet;

            WeatherKind next = wet ? ClimateRules.PrecipKind(_battle.Tick) : WeatherKind.Clear;
            if (next == Current) return;

            Current = next;
            LastEvent = Describe(next, Season);
            _battle.QueueAnchor(Schema.Climate, Payload.Weather(next));
            _battle.AnnounceWeather(next);
        }

        /// <summary>结算成功后由 resolver 调用 —— 世界史追上物理真相。</summary>
        public void Commit(WeatherKind w)
        {
            Committed = w;
        }

        private static string Describe(WeatherKind w, Season s)
        {
            switch (w)
            {
                case WeatherKind.Rain: return s == Season.Summer ? "季风骤雨,河面起浪" : "冷雨连绵";
                case WeatherKind.Snow: return "寒潮过境,落雪封野";
                default: return "云开天清";
            }
        }
    }
}
