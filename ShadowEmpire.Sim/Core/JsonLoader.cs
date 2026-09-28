using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace ShadowEmpire.Sim
{
    /// <summary>
    /// JSON 读取与基础类型校验（ADR-0002 D1 + D2）。
    ///
    /// <para>
    /// 引擎只提供**通用原语**：<see cref="Load"/> 读文件，
    /// <c>GetString</c> / <c>GetDouble</c> / <c>GetInt</c> / <c>GetBool</c> /
    /// <c>Require</c> / <c>ParseEnum</c> 按名取值。
    /// 引擎**不持有任何游戏 JSON 的结构知识**——调参与 seed 的字段布局属游戏内容，
    /// 由调用方用上述原语自行解析。
    /// </para>
    /// </summary>
    public static class JsonLoader
    {
        // ====================================================================
        // JSON loading + basic validation
        // ====================================================================

        public static JsonDocument Load(string path)
        {
            if (!File.Exists(path))
                throw new FileNotFoundException($"JSON file not found: {path}");

            var stream = File.OpenRead(path);
            try
            {
                return JsonDocument.Parse(stream,
                    new JsonDocumentOptions
                    {
                        CommentHandling = JsonCommentHandling.Skip,
                        AllowTrailingCommas = true,
                    });
            }
            finally
            {
                stream.Dispose();
            }
        }

        /// <summary>
        /// Require a top-level property and throw if missing.
        /// </summary>
        public static JsonElement Require(JsonElement parent, string propertyName)
        {
            if (!parent.TryGetProperty(propertyName, out var prop))
                throw new InvalidDataException(
                    $"Missing required property '{propertyName}'");
            return prop;
        }

        public static string GetString(JsonElement parent, string propertyName, string fallback = null)
        {
            if (!parent.TryGetProperty(propertyName, out var prop))
                return fallback;
            return prop.ValueKind == JsonValueKind.String ? prop.GetString() : fallback;
        }

        public static double GetDouble(JsonElement parent, string propertyName, double fallback = 0.0)
        {
            if (!parent.TryGetProperty(propertyName, out var prop))
                return fallback;
            return prop.ValueKind == JsonValueKind.Number ? prop.GetDouble() : fallback;
        }

        public static int GetInt(JsonElement parent, string propertyName, int fallback = 0)
        {
            if (!parent.TryGetProperty(propertyName, out var prop))
                return fallback;
            return prop.ValueKind == JsonValueKind.Number ? prop.GetInt32() : fallback;
        }

        public static bool GetBool(JsonElement parent, string propertyName, bool fallback = false)
        {
            if (!parent.TryGetProperty(propertyName, out var prop))
                return fallback;
            return prop.ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                _ => fallback
            };
        }

        // ====================================================================
        // Seed loader（replaces hardcoded multi-entity data in SeedLoader.cs）
        //
        // 2026-XX 评审：本方法的实现已**整体迁出引擎**
        // （落点由调用方决定），
        // 因为 seed JSON 解析需要的 `NationState` / `NpcStance` / `AxisVector`
        // 全是 game-rule 类型，sim 引擎不再持有。本方法作为 sim 仓 API 接缝
        // 保留，调用时抛 NotImplementedException —— 调用方应改走调用方侧实现。
        // ====================================================================

        /// <summary>
        /// 从 seed JSON 载入世界状态。
        ///
        /// <para>
        /// <b>2026-XX 评审</b>：seed 解析已下沉到调用方层（policy 项目），本方法
        /// 作为 sim 仓 API 接缝保留，调用时抛 <see cref="NotImplementedException"/>。
        /// 调用方（游戏层）应改走调用方侧的 <c>GameSeedLoader</c> 实现。
        /// </para>
        /// </summary>
        public static WorldState LoadSeed(string path, int seed)
        {
            throw new NotImplementedException(
                "JsonLoader.LoadSeed 已下沉到调用方层（policy 项目 Nirvana.Core/Domain/）。"
                + " sim 引擎不再持有 seed 解析所需的 NationState / NpcStance / AxisVector。"
                + " 请改用调用方侧 GameSeedLoader 载入 seed JSON（path=" + path + "）。");
        }
        public static T ParseEnum<T>(string s) where T : struct, Enum
        {
            if (Enum.TryParse<T>(s, out var v)) return v;
            throw new InvalidDataException(
                $"Unknown {typeof(T).Name} value: '{s}'");
        }
    }
}
