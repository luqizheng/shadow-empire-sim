//! 最小 JSON 值模型与解析器(C# `System.Text.Json` 的零依赖对应物)。
//!
//! 硬约束 1(零第三方依赖)下,`JsonLoader` 需要的解析面在这里自实现:
//! * 完整 JSON 语法(object / array / string / number / bool / null);
//! * `//` 行注释与 `/* */` 块注释跳过(C# `JsonCommentHandling.Skip`);
//! * 尾随逗号允许(C# `AllowTrailingCommas = true`);
//! * object 保持**文件顺序**(C# JsonDocument 枚举序 = 文件序)。
//!
//! 数字统一 f64(C# JsonElement.GetDouble 同);整形读回走 `as i32`
//! 截断语义与 C# `GetInt32` 的 checked 语义有差 —— 引擎侧读的种子/参数
//! 都在 i32 范围内,越界属调用方数据错误(读取面不做 silent clamp)。

use crate::error::SimError;

/// JSON 值。
#[derive(Debug, Clone, PartialEq)]
pub enum JsonValue {
    Null,
    Bool(bool),
    Number(f64),
    String(String),
    /// 保序键值对(查找线性;配置文件小,正确性优先)。
    Object(Vec<(String, JsonValue)>),
    Array(Vec<JsonValue>),
}

impl JsonValue {
    #[must_use]
    pub fn get(&self, key: &str) -> Option<&JsonValue> {
        match self {
            JsonValue::Object(entries) => entries.iter().find(|(k, _)| k == key).map(|(_, v)| v),
            _ => None,
        }
    }

    #[must_use]
    pub fn as_f64(&self) -> Option<f64> {
        match self {
            JsonValue::Number(n) => Some(*n),
            _ => None,
        }
    }

    #[must_use]
    pub fn as_str(&self) -> Option<&str> {
        match self {
            JsonValue::String(s) => Some(s),
            _ => None,
        }
    }

    #[must_use]
    pub fn as_bool(&self) -> Option<bool> {
        match self {
            JsonValue::Bool(b) => Some(*b),
            _ => None,
        }
    }

    #[must_use]
    pub fn is_null(&self) -> bool {
        matches!(self, JsonValue::Null)
    }
}

/// 解析 JSON 文本。
///
/// # Errors
/// 语法错误 → `SimError::Data`(带行号偏移)。
pub fn parse(text: &str) -> Result<JsonValue, SimError> {
    let mut parser = Parser {
        bytes: text.as_bytes(),
        pos: 0,
    };
    parser.skip_ws();
    let value = parser.parse_value()?;
    parser.skip_ws();
    if parser.pos != parser.bytes.len() {
        return Err(SimError::Data(format!(
            "Trailing characters at offset {}",
            parser.pos
        )));
    }
    Ok(value)
}

struct Parser<'a> {
    bytes: &'a [u8],
    pos: usize,
}

impl Parser<'_> {
    fn peek(&self) -> Option<u8> {
        self.bytes.get(self.pos).copied()
    }

    fn skip_ws(&mut self) {
        loop {
            while matches!(self.peek(), Some(b' ' | b'\t' | b'\n' | b'\r')) {
                self.pos += 1;
            }
            // 注释跳过(JsonCommentHandling.Skip)
            if self.peek() == Some(b'/') && self.bytes.get(self.pos + 1) == Some(&b'/') {
                while let Some(c) = self.peek() {
                    self.pos += 1;
                    if c == b'\n' {
                        break;
                    }
                }
                continue;
            }
            if self.peek() == Some(b'/') && self.bytes.get(self.pos + 1) == Some(&b'*') {
                self.pos += 2;
                while self.pos + 1 < self.bytes.len()
                    && !(self.bytes[self.pos] == b'*' && self.bytes[self.pos + 1] == b'/')
                {
                    self.pos += 1;
                }
                self.pos = (self.pos + 2).min(self.bytes.len());
                continue;
            }
            break;
        }
    }

    fn parse_value(&mut self) -> Result<JsonValue, SimError> {
        self.skip_ws();
        match self.peek() {
            Some(b'{') => self.parse_object(),
            Some(b'[') => self.parse_array(),
            Some(b'"') => Ok(JsonValue::String(self.parse_string()?)),
            Some(b't') => self.parse_literal("true", JsonValue::Bool(true)),
            Some(b'f') => self.parse_literal("false", JsonValue::Bool(false)),
            Some(b'n') => self.parse_literal("null", JsonValue::Null),
            Some(c) if c == b'-' || c.is_ascii_digit() => self.parse_number(),
            other => Err(SimError::Data(format!(
                "Unexpected character {other:?} at offset {}",
                self.pos
            ))),
        }
    }

    fn parse_literal(&mut self, lit: &str, value: JsonValue) -> Result<JsonValue, SimError> {
        if self.bytes[self.pos..].starts_with(lit.as_bytes()) {
            self.pos += lit.len();
            Ok(value)
        } else {
            Err(SimError::Data(format!(
                "Invalid literal at offset {}",
                self.pos
            )))
        }
    }

    fn parse_object(&mut self) -> Result<JsonValue, SimError> {
        self.pos += 1; // '{'
        let mut entries = Vec::new();
        self.skip_ws();
        if self.peek() == Some(b'}') {
            self.pos += 1;
            return Ok(JsonValue::Object(entries));
        }
        loop {
            self.skip_ws();
            let key = self.parse_string()?;
            self.skip_ws();
            if self.peek() != Some(b':') {
                return Err(SimError::Data(format!(
                    "Expected ':' at offset {}",
                    self.pos
                )));
            }
            self.pos += 1;
            let value = self.parse_value()?;
            entries.push((key, value));

            self.skip_ws();
            match self.peek() {
                Some(b',') => {
                    self.pos += 1;
                    self.skip_ws();
                    // 尾随逗号(AllowTrailingCommas)
                    if self.peek() == Some(b'}') {
                        self.pos += 1;
                        return Ok(JsonValue::Object(entries));
                    }
                }
                Some(b'}') => {
                    self.pos += 1;
                    return Ok(JsonValue::Object(entries));
                }
                _ => {
                    return Err(SimError::Data(format!(
                        "Expected ',' or '}}' at offset {}",
                        self.pos
                    )))
                }
            }
        }
    }

    fn parse_array(&mut self) -> Result<JsonValue, SimError> {
        self.pos += 1; // '['
        let mut items = Vec::new();
        self.skip_ws();
        if self.peek() == Some(b']') {
            self.pos += 1;
            return Ok(JsonValue::Array(items));
        }
        loop {
            let value = self.parse_value()?;
            items.push(value);

            self.skip_ws();
            match self.peek() {
                Some(b',') => {
                    self.pos += 1;
                    self.skip_ws();
                    if self.peek() == Some(b']') {
                        self.pos += 1;
                        return Ok(JsonValue::Array(items));
                    }
                }
                Some(b']') => {
                    self.pos += 1;
                    return Ok(JsonValue::Array(items));
                }
                _ => {
                    return Err(SimError::Data(format!(
                        "Expected ',' or ']' at offset {}",
                        self.pos
                    )))
                }
            }
        }
    }

    fn parse_string(&mut self) -> Result<String, SimError> {
        if self.peek() != Some(b'"') {
            return Err(SimError::Data(format!(
                "Expected string at offset {}",
                self.pos
            )));
        }
        self.pos += 1;
        let mut out = String::new();
        loop {
            match self.peek() {
                None => {
                    return Err(SimError::Data("Unterminated string".into()));
                }
                Some(b'"') => {
                    self.pos += 1;
                    return Ok(out);
                }
                Some(b'\\') => {
                    self.pos += 1;
                    let esc = self
                        .peek()
                        .ok_or_else(|| SimError::Data("Unterminated escape".into()))?;
                    self.pos += 1;
                    match esc {
                        b'"' => out.push('"'),
                        b'\\' => out.push('\\'),
                        b'/' => out.push('/'),
                        b'b' => out.push('\u{0008}'),
                        b'f' => out.push('\u{000C}'),
                        b'n' => out.push('\n'),
                        b'r' => out.push('\r'),
                        b't' => out.push('\t'),
                        b'u' => {
                            if self.pos + 4 > self.bytes.len() {
                                return Err(SimError::Data("Bad \\u escape".into()));
                            }
                            let hex = std::str::from_utf8(&self.bytes[self.pos..self.pos + 4])
                                .map_err(|_| SimError::Data("Bad \\u escape".into()))?;
                            let mut code = u32::from_str_radix(hex, 16)
                                .map_err(|_| SimError::Data("Bad \\u escape".into()))?;
                            self.pos += 4;
                            // 代理对
                            if (0xD800..0xDC00).contains(&code)
                                && self.bytes.get(self.pos) == Some(&b'\\')
                                && self.bytes.get(self.pos + 1) == Some(&b'u')
                            {
                                let hex2 =
                                    std::str::from_utf8(&self.bytes[self.pos + 2..self.pos + 6])
                                        .map_err(|_| SimError::Data("Bad \\u escape".into()))?;
                                let low = u32::from_str_radix(hex2, 16)
                                    .map_err(|_| SimError::Data("Bad \\u escape".into()))?;
                                if (0xDC00..0xE000).contains(&low) {
                                    code = 0x10000 + ((code - 0xD800) << 10) + (low - 0xDC00);
                                    self.pos += 6;
                                }
                            }
                            out.push(
                                char::from_u32(code)
                                    .ok_or_else(|| SimError::Data("Bad code point".into()))?,
                            );
                        }
                        _ => return Err(SimError::Data("Bad escape".into())),
                    }
                }
                Some(_) => {
                    // UTF-8 连续字节直接消费
                    let start = self.pos;
                    let width = utf8_width(self.bytes[self.pos]);
                    self.pos = (self.pos + width).min(self.bytes.len());
                    let chunk = std::str::from_utf8(&self.bytes[start..self.pos])
                        .map_err(|_| SimError::Data("Invalid UTF-8".into()))?;
                    out.push_str(chunk);
                }
            }
        }
    }

    fn parse_number(&mut self) -> Result<JsonValue, SimError> {
        let start = self.pos;
        if self.peek() == Some(b'-') {
            self.pos += 1;
        }
        while matches!(self.peek(), Some(c) if c.is_ascii_digit() || matches!(c, b'.' | b'e' | b'E' | b'+' | b'-'))
        {
            self.pos += 1;
        }
        let text = std::str::from_utf8(&self.bytes[start..self.pos])
            .map_err(|_| SimError::Data("Invalid number".into()))?;
        text.parse::<f64>()
            .map(JsonValue::Number)
            .map_err(|_| SimError::Data(format!("Invalid number '{text}'")))
    }
}

fn utf8_width(first: u8) -> usize {
    match first {
        0x00..=0x7F => 1,
        0xC0..=0xDF => 2,
        0xE0..=0xEF => 3,
        _ => 4,
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn parses_object_array_number_string_bool_null() {
        let v = parse(r#"{ "a": 1, "b": [true, false, null], "c": "hi" }"#).unwrap();
        assert_eq!(v.get("a").unwrap().as_f64(), Some(1.0));
        assert_eq!(v.get("c").unwrap().as_str(), Some("hi"));
        match v.get("b").unwrap() {
            JsonValue::Array(items) => {
                assert_eq!(items.len(), 3);
                assert_eq!(items[0], JsonValue::Bool(true));
                assert!(items[2].is_null());
            }
            _ => panic!("应为数组"),
        }
    }

    #[test]
    fn comments_and_trailing_commas_allowed() {
        let text = r#"{
            // 行注释
            /* 块注释 */
            "seed": 42,
            "items": [1, 2, 3,],
        }"#;
        let v = parse(text).unwrap();
        assert_eq!(v.get("seed").unwrap().as_f64(), Some(42.0));
        assert_eq!(v.get("items").unwrap().as_f64(), None);
    }

    #[test]
    fn unicode_and_escapes() {
        let v = parse(r#""中文 \u00e9 \n \t""#).unwrap();
        assert_eq!(v.as_str(), Some("中文 é \n \t"));
    }

    #[test]
    fn preserves_file_order() {
        let v = parse(r#"{"z": 1, "a": 2, "m": 3}"#).unwrap();
        match v {
            JsonValue::Object(entries) => {
                let keys: Vec<&str> = entries.iter().map(|(k, _)| k.as_str()).collect();
                assert_eq!(keys, vec!["z", "a", "m"], "保文件序(非字典序)");
            }
            _ => panic!("应为对象"),
        }
    }

    #[test]
    fn syntax_errors_reported() {
        assert!(parse("{").is_err());
        assert!(parse("[1, 2").is_err());
        assert!(parse("{\"a\" 1}").is_err());
        assert!(parse("nul").is_err());
    }
}
