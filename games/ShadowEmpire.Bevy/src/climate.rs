//! 气候系统 v1 —— C# `verify/ShadowEmpire.WarCore/Climate.cs` 的镜像。
//!
//! 分层纪律(与 C# 侧逐条对应):
//!   * 季节/温度期望 = tick 的**纯函数** —— 零存储、零随机。
//!   * 天气 = 期望 + 扰动 —— 独立分域流 `"world.climate"`(流名与 C# 一致,
//!     同种子必得同一串天气 —— 跨语言对拍由集成测试钉死)。
//!   * 天气翻转 = 世界自治动作 —— 由 `plugin::step_sim` 的气候相位下单,
//!     变了才下单,不变连动作都不产生。
//!
//! 两层状态,短暂不同步是刻意的:
//!   * `current`   物理真相 —— 规则读侧(视野/弓兵)立刻生效
//!   * `committed` 已入史值 —— resolver 结算成功后推进
//!
//! **未镜像的两张表**(C# ClimateRules 有、这里没有):
//!   `FordWeights`(渡口水文)与 `OffFortDelta`(冬季补给)—— 本样板没有
//!   世界自治地形与补给漂移相位,表搬过来就是死代码。等补齐那两段时一起镜像。

use shadow_empire_sim::events::envelope::PayloadRef;
use shadow_empire_sim::rng::SimRng;

/// 四季。判别值即查表索引:0 春 1 夏 2 秋 3 冬。
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
pub enum Season {
    #[default]
    Spring = 0,
    Summer = 1,
    Autumn = 2,
    Winter = 3,
}

impl Season {
    pub fn name(self) -> &'static str {
        match self {
            Season::Spring => "春",
            Season::Summer => "夏",
            Season::Autumn => "秋",
            Season::Winter => "冬",
        }
    }
}

/// 天气三态。引擎不认识它 —— 它只是载荷里的一个整数。
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
pub enum WeatherKind {
    #[default]
    Clear = 0,
    Rain = 1,
    Snow = 2,
}

impl WeatherKind {
    pub fn name(self) -> &'static str {
        match self {
            WeatherKind::Clear => "晴",
            WeatherKind::Rain => "雨",
            WeatherKind::Snow => "雪",
        }
    }

    pub fn ordinal(self) -> i32 {
        self as i32
    }
}

/// 消息种类:世界自治广播(C# `BattleRouter.KindAutonomy` 同名同值)。
/// 路由器对"无来源(from=0)"的消息走全图广播分支 —— 气候广播免费获得该行为。
pub const KIND_AUTONOMY: &str = "autonomy";
/// 载荷模式(游戏侧约定;引擎不解析载荷)。
pub const PAYLOAD_CLIMATE: &str = "climate.v1";

/// 气候广播的载荷编码:weather 序数原样进 `content_id`(引擎只当一个 i64 搬运)。
pub fn pack_weather(w: WeatherKind) -> PayloadRef {
    PayloadRef {
        schema: PAYLOAD_CLIMATE.to_string(),
        content_id: w.ordinal() as i64,
        size_bytes: 4,
    }
}

/// 载荷解码(只有游戏侧能解)。
pub fn unpack_weather(payload: &PayloadRef) -> Option<WeatherKind> {
    if payload.schema != PAYLOAD_CLIMATE {
        return None;
    }
    match payload.content_id {
        0 => Some(WeatherKind::Clear),
        1 => Some(WeatherKind::Rain),
        2 => Some(WeatherKind::Snow),
        _ => None,
    }
}

/// 动作载荷解析(结算侧用;与 C# `Payload.TryParseWeather` 同构)。
pub fn parse_weather(s: Option<&str>) -> Option<WeatherKind> {
    match s?.trim() {
        "0" => Some(WeatherKind::Clear),
        "1" => Some(WeatherKind::Rain),
        "2" => Some(WeatherKind::Snow),
        _ => None,
    }
}

/// 气候数值表 —— 全部是本游戏的内容,引擎一行不持有。
pub mod climate_rules {
    use super::{Season, WeatherKind};

    /// 界河纬度(北纬,度)。温带季风区 —— 这张表的全部由来。
    pub const LATITUDE: i32 = 36;

    /// 一季多少刻(C# `Rules.MaxTicks = 320`,恰好一年)。
    pub const TICKS_PER_SEASON: i32 = 80;

    /// 天气窗口:每 8 刻掷一次。
    pub const WINDOW_TICKS: i32 = 8;

    /// 第一个天气窗口在第 8 刻 —— 开局那一窗是"晴",不必掷。
    pub const FIRST_WINDOW_AT: i32 = 8;

    /// 上一窗有降水 → 本窗再降的加成(%/100)。雨有惯性。
    pub const PERSISTENCE_BONUS: i32 = 15;

    /// 温度期望(°C,按季查表)。夏 26 / 冬 -2:温带季风的大陆性全在这两个数里。
    pub fn expected_temp(s: Season) -> i32 {
        match s {
            Season::Summer => 26,
            Season::Winter => -2,
            _ => 12,
        }
    }

    /// 降水概率(%,每窗一掷)。夏 65 / 冬 12:季风的形状 —— 夏湿冬干。
    pub fn precip_chance(s: Season) -> i32 {
        match s {
            Season::Summer => 65,
            Season::Winter => 12,
            Season::Autumn => 35,
            Season::Spring => 30,
        }
    }

    /// 雨雪蔽目:视野 -1(最低 1 由调用方保证)。
    pub fn sight_penalty(w: WeatherKind) -> i32 {
        match w {
            WeatherKind::Clear => 0,
            _ => 1,
        }
    }

    /// 弓弦怕潮更怕冻:雨天 -2,雪天 -3,别兵种无修正。
    pub fn atk_penalty(kind: crate::game::UnitKind, w: WeatherKind) -> f32 {
        if kind != crate::game::UnitKind::Archer || w == WeatherKind::Clear {
            return 0.0;
        }
        match w {
            WeatherKind::Rain => -2.0,
            _ => -3.0,
        }
    }

    /// 季节是 tick 的纯函数 —— 不存储,不掷随机。
    pub fn season_of(tick: i32) -> Season {
        match (tick / TICKS_PER_SEASON) % 4 {
            0 => Season::Spring,
            1 => Season::Summer,
            2 => Season::Autumn,
            _ => Season::Winter,
        }
    }

    /// 降水形态由温度期望决定:&gt;0 落雨,≤0 落雪。
    pub fn precip_kind(tick: i32) -> WeatherKind {
        if expected_temp(season_of(tick)) > 0 {
            WeatherKind::Rain
        } else {
            WeatherKind::Snow
        }
    }
}

/// 气候状态机 —— 世界自治的一支,`plugin::step_sim` 在察觉之后、意图之前调用。
pub struct Climate {
    rng: SimRng,
    next_window_at: i32,
    last_was_wet: bool,
    current: WeatherKind,
    committed: WeatherKind,
}

impl Climate {
    pub fn new(seed: i32) -> Self {
        Climate {
            // 流名与 C# 一致 —— (种子, "world.climate") 派生同一序列,
            // 引擎的 RNG 黄金向量已把逐位一致钉死,于是天气序列跨语言一致。
            rng: SimRng::new(seed, Some("world.climate")),
            next_window_at: climate_rules::FIRST_WINDOW_AT,
            last_was_wet: false,
            current: WeatherKind::Clear,
            committed: WeatherKind::Clear,
        }
    }

    /// 当前天气(物理真相)。开局为晴。
    pub fn current(&self) -> WeatherKind {
        self.current
    }

    /// 已写进世界史的天气 —— 结算前它落后 `current` 一拍。
    pub fn committed(&self) -> WeatherKind {
        self.committed
    }

    /// 结算成功后由 resolver 调用 —— 世界史追上物理真相。
    pub fn commit(&mut self, w: WeatherKind) {
        self.committed = w;
    }

    /// 掷一窗。返回 `Some((新天气, 事由))` 表示翻转了 —— **调用方**负责下单与广播。
    ///
    /// 拆开返回而不是内部直接下单:动作提交与消息发送都要独占引擎句柄,
    /// 本方法不该碰它们(也避免在持有借用时再借)。
    pub fn consider(&mut self, tick: i32) -> Option<(WeatherKind, &'static str)> {
        if tick < self.next_window_at {
            return None;
        }
        // 下一窗时刻也走本流 —— 同种子必得同一串天气时刻。
        self.next_window_at = tick + climate_rules::WINDOW_TICKS;

        let mut chance = climate_rules::precip_chance(climate_rules::season_of(tick));
        if self.last_was_wet {
            chance += climate_rules::PERSISTENCE_BONUS;
        }

        let wet = self.rng.next_int(0, 100) < chance;
        self.last_was_wet = wet;

        let next = if wet {
            climate_rules::precip_kind(tick)
        } else {
            WeatherKind::Clear
        };
        if next == self.current {
            return None;
        }

        self.current = next;
        Some((next, describe(next, climate_rules::season_of(tick))))
    }
}

fn describe(w: WeatherKind, s: Season) -> &'static str {
    match (w, s) {
        (WeatherKind::Rain, Season::Summer) => "季风骤雨,河面起浪",
        (WeatherKind::Rain, _) => "冷雨连绵",
        (WeatherKind::Snow, _) => "寒潮过境,落雪封野",
        (WeatherKind::Clear, _) => "云开天清",
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn season_is_pure_in_tick() {
        // 移植自 C# ClimateRules:80 刻一季,320 刻恰一年(不存储,只除法)
        assert_eq!(climate_rules::season_of(0), Season::Spring);
        assert_eq!(climate_rules::season_of(79), Season::Spring);
        assert_eq!(climate_rules::season_of(80), Season::Summer);
        assert_eq!(climate_rules::season_of(239), Season::Autumn);
        assert_eq!(climate_rules::season_of(240), Season::Winter);
        assert_eq!(climate_rules::season_of(319), Season::Winter);
        assert_eq!(climate_rules::season_of(320), Season::Spring);
    }

    #[test]
    fn precip_kind_follows_temperature() {
        // 温度门槛:夏(26°)落雨,冬(-2°)落雪 —— 所以雪只出现在冬季
        assert_eq!(climate_rules::precip_kind(100), WeatherKind::Rain);
        assert_eq!(climate_rules::precip_kind(250), WeatherKind::Snow);
    }

    #[test]
    fn same_seed_same_weather_sequence() {
        // 同种子两台状态机,同 tick 演进必得同一串翻转 —— 分域流的承诺
        let flips = |seed: i32| -> Vec<(i32, WeatherKind)> {
            let mut c = Climate::new(seed);
            let mut out = Vec::new();
            for tick in 0..320 {
                if let Some((w, _)) = c.consider(tick) {
                    out.push((tick, w));
                }
            }
            out
        };
        assert_eq!(flips(20261027), flips(20261027));
        // 种子 20261027 的一年必然有翻转(夏 65% × 十窗)
        assert!(!flips(20261027).is_empty());
    }

    #[test]
    fn weather_payload_roundtrip() {
        for w in [WeatherKind::Clear, WeatherKind::Rain, WeatherKind::Snow] {
            assert_eq!(unpack_weather(&pack_weather(w)), Some(w));
            assert_eq!(parse_weather(Some(&w.ordinal().to_string())), Some(w));
        }
        assert_eq!(parse_weather(Some("9")), None);
        // schema 不认识的载荷不解(空载荷 content_id=0 会被当成 Clear,这是约定)
        let stranger = PayloadRef {
            schema: "contact.v1".to_string(),
            content_id: 1,
            size_bytes: 8,
        };
        assert_eq!(unpack_weather(&stranger), None);
    }
}
