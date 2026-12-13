using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Json;

namespace MonsterV2.Demography
{
    /// <summary>
    /// Strict JSON configuration loader (schemaVersion 1). Every field is required except
    /// parameterStatus; missing fields fail with a named error, unknown fields (including
    /// typos) are rejected, and NaN/Infinity/negative values fail validation. The loader
    /// performs structural checks; numeric-range checks are shared with the in-code defaults
    /// through DemographyConfig.Validate().
    ///
    /// Schema:
    /// {
    ///   "schemaVersion": 1,
    ///   "initialPopulation": number > 0,
    ///   "ageBuckets": [ { "name": string, "minAge": int >= 0, "maxAgeInclusive": int <= 94,
    ///                     "initialShare": number >= 0 } ],           // shares sum to 1, no overlaps
    ///   "birthCoefficients": [ { "minAge": int, "maxAgeInclusive": int,
    ///                            "coefficient": number in [0,1] } ], // no overlaps
    ///   "westLevel": 5 | 6 | 7,
    ///   "eventMortalityRate": number in [0,1),
    ///   "years": int in [1,500],
    ///   "mode": "Deterministic" | "Stochastic",
    ///   "seed": int,
    ///   "parameterStatus": { "<parameter>": "CONFIRMED" | "ASSUMPTION" | "PROPOSED"
    ///                                     | "PRESSURE-TEST-INPUT" }   // optional, documentation
    /// }
    /// </summary>
    public static class JsonConfigLoader
    {
        private static readonly HashSet<string> AllowedStatuses = new HashSet<string>
        {
            "CONFIRMED", "ASSUMPTION", "PROPOSED", "PRESSURE-TEST-INPUT"
        };

        public static DemographyConfig Load(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                throw new ArgumentException("Configuration file path must not be empty.", nameof(path));
            string json;
            try
            {
                json = File.ReadAllText(path);
            }
            catch (Exception ex) when (
                ex is FileNotFoundException || ex is DirectoryNotFoundException ||
                ex is IOException || ex is UnauthorizedAccessException)
            {
                throw new InvalidOperationException($"Cannot read configuration file '{path}': {ex.Message}", ex);
            }
            return Parse(json);
        }

        public static DemographyConfig Parse(string json)
        {
            JsonDocument document;
            try
            {
                document = JsonDocument.Parse(json);
            }
            catch (JsonException ex)
            {
                throw new ArgumentException($"Configuration JSON is invalid at line {ex.LineNumber}: {ex.Message}", ex);
            }
            using (document)
            {
                return ParseDocument(document);
            }
        }

        private static DemographyConfig ParseDocument(JsonDocument document)
        {
            var config = new DemographyConfig();
            var seen = new HashSet<string>();

            if (document.RootElement.ValueKind != JsonValueKind.Object)
                throw new ArgumentException("Configuration JSON root must be an object.");

            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (!seen.Add(property.Name))
                    throw new ArgumentException($"Configuration field '{property.Name}' is specified more than once.");
                switch (property.Name)
                {
                    case "schemaVersion":
                        RequireInt(property.Value, property.Name);
                        if (property.Value.GetInt32() != DemographyConfig.SchemaVersion)
                            throw new ArgumentException(
                                $"Configuration field 'schemaVersion' must be {DemographyConfig.SchemaVersion} (got {property.Value.GetInt32()}).");
                        break;
                    case "initialPopulation":
                        config.InitialPopulation = ReadPositiveNumber(property.Value, property.Name);
                        break;
                    case "ageBuckets":
                        config.AgeBuckets = ReadAgeBuckets(property.Value);
                        break;
                    case "birthCoefficients":
                        config.BirthCoefficientRanges = ReadBirthCoefficients(property.Value);
                        break;
                    case "westLevel":
                        config.WestLevel = ReadIntInRange(property.Value, property.Name, 5, 7);
                        break;
                    case "eventMortalityRate":
                        double rate = ReadNumber(property.Value, property.Name);
                        if (rate < 0 || rate >= 1)
                            throw new ArgumentException($"Configuration field 'eventMortalityRate' must be within [0, 1) (got {Format(rate)}).");
                        config.EventMortalityRate = rate;
                        break;
                    case "years":
                        config.Years = ReadIntInRange(property.Value, property.Name, 1, 500);
                        break;
                    case "mode":
                        config.Mode = ReadMode(property.Value);
                        break;
                    case "seed":
                        RequireInt(property.Value, property.Name);
                        config.Seed = property.Value.GetInt32();
                        break;
                    case "parameterStatus":
                        ReadParameterStatus(property.Value);
                        break;
                    default:
                        throw new ArgumentException($"Unknown configuration field '{property.Name}'.");
                }
            }

            foreach (string required in new[]
            {
                "schemaVersion", "initialPopulation", "ageBuckets", "birthCoefficients",
                "westLevel", "eventMortalityRate", "years", "mode", "seed"
            })
            {
                if (!seen.Contains(required))
                    throw new ArgumentException($"Configuration is missing required field '{required}'.");
            }

            config.Validate();
            return config;
        }

        private static SimulationMode ReadMode(JsonElement element)
        {
            if (element.ValueKind != JsonValueKind.String)
                throw new ArgumentException("Configuration field 'mode' must be the string \"Deterministic\" or \"Stochastic\".");
            string text = element.GetString()!;
            if (Enum.TryParse<SimulationMode>(text, ignoreCase: true, out var mode)) return mode;
            throw new ArgumentException($"Configuration field 'mode' must be \"Deterministic\" or \"Stochastic\" (got \"{text}\").");
        }

        private static List<AgeBucket> ReadAgeBuckets(JsonElement element)
        {
            if (element.ValueKind != JsonValueKind.Array)
                throw new ArgumentException("Configuration field 'ageBuckets' must be an array.");
            var buckets = new List<AgeBucket>();
            foreach (var item in element.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                    throw new ArgumentException("Each ageBuckets entry must be an object.");
                string? name = null;
                int minAge = 0, maxAge = 0;
                double share = 0;
                bool hasMin = false, hasMax = false, hasShare = false;
                foreach (var field in item.EnumerateObject())
                {
                    switch (field.Name)
                    {
                        case "name":
                            if (field.Value.ValueKind != JsonValueKind.String)
                                throw new ArgumentException("ageBuckets[].name must be a string.");
                            name = field.Value.GetString()!;
                            break;
                        case "minAge":
                            minAge = ReadIntInRange(field.Value, "ageBuckets[].minAge", 0, 94);
                            hasMin = true;
                            break;
                        case "maxAgeInclusive":
                            maxAge = ReadIntInRange(field.Value, "ageBuckets[].maxAgeInclusive", 0, 94);
                            hasMax = true;
                            break;
                        case "initialShare":
                            share = ReadNumber(field.Value, "ageBuckets[].initialShare");
                            if (share < 0)
                                throw new ArgumentException($"Configuration field 'ageBuckets[].initialShare' must be >= 0 (got {Format(share)}).");
                            hasShare = true;
                            break;
                        default:
                            throw new ArgumentException($"Unknown field '{field.Name}' inside ageBuckets[].");
                    }
                }
                if (name == null || !hasMin || !hasMax || !hasShare)
                    throw new ArgumentException("Each ageBuckets entry requires 'name', 'minAge', 'maxAgeInclusive' and 'initialShare'.");
                buckets.Add(new AgeBucket { Name = name, MinAge = minAge, MaxAgeInclusive = maxAge, InitialShare = share });
            }
            return buckets;
        }

        private static List<BirthCoefficientRange> ReadBirthCoefficients(JsonElement element)
        {
            if (element.ValueKind != JsonValueKind.Array)
                throw new ArgumentException("Configuration field 'birthCoefficients' must be an array.");
            var ranges = new List<BirthCoefficientRange>();
            foreach (var item in element.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                    throw new ArgumentException("Each birthCoefficients entry must be an object.");
                int minAge = 0, maxAge = 0;
                double coefficient = 0;
                bool hasMin = false, hasMax = false, hasCoefficient = false;
                foreach (var field in item.EnumerateObject())
                {
                    switch (field.Name)
                    {
                        case "minAge":
                            minAge = ReadIntInRange(field.Value, "birthCoefficients[].minAge", 0, 94);
                            hasMin = true;
                            break;
                        case "maxAgeInclusive":
                            maxAge = ReadIntInRange(field.Value, "birthCoefficients[].maxAgeInclusive", 0, 94);
                            hasMax = true;
                            break;
                        case "coefficient":
                            coefficient = ReadNumber(field.Value, "birthCoefficients[].coefficient");
                            if (coefficient < 0 || coefficient > 1)
                                throw new ArgumentException($"Configuration field 'birthCoefficients[].coefficient' must be within [0, 1] (got {Format(coefficient)}).");
                            hasCoefficient = true;
                            break;
                        default:
                            throw new ArgumentException($"Unknown field '{field.Name}' inside birthCoefficients[].");
                    }
                }
                if (!hasMin || !hasMax || !hasCoefficient)
                    throw new ArgumentException("Each birthCoefficients entry requires 'minAge', 'maxAgeInclusive' and 'coefficient'.");
                ranges.Add(new BirthCoefficientRange { MinAge = minAge, MaxAgeInclusive = maxAge, Coefficient = coefficient });
            }
            return ranges;
        }

        private static void ReadParameterStatus(JsonElement element)
        {
            if (element.ValueKind != JsonValueKind.Object)
                throw new ArgumentException("Configuration field 'parameterStatus' must be an object mapping parameter names to status labels.");
            foreach (var field in element.EnumerateObject())
            {
                if (field.Value.ValueKind != JsonValueKind.String)
                    throw new ArgumentException($"parameterStatus[\"{field.Name}\"] must be a string status label.");
                string status = field.Value.GetString()!;
                if (!AllowedStatuses.Contains(status))
                    throw new ArgumentException(
                        $"parameterStatus[\"{field.Name}\"] must be one of CONFIRMED, ASSUMPTION, PROPOSED, PRESSURE-TEST-INPUT (got \"{status}\").");
            }
        }

        private static double ReadNumber(JsonElement element, string field)
        {
            if (element.ValueKind != JsonValueKind.Number)
                throw new ArgumentException($"Configuration field '{field}' must be a JSON number.");
            double value;
            try
            {
                value = element.GetDouble();
            }
            catch (FormatException ex)
            {
                throw new ArgumentException($"Configuration field '{field}' is not representable as a finite double: {ex.Message}", ex);
            }
            if (!double.IsFinite(value))
                throw new ArgumentException($"Configuration field '{field}' must be finite (NaN and Infinity are not allowed).");
            return value;
        }

        private static double ReadPositiveNumber(JsonElement element, string field)
        {
            double value = ReadNumber(element, field);
            if (value <= 0)
                throw new ArgumentException($"Configuration field '{field}' must be greater than 0 (got {Format(value)}).");
            return value;
        }

        private static int ReadIntInRange(JsonElement element, string field, int min, int max)
        {
            RequireInt(element, field);
            int value = element.GetInt32();
            if (value < min || value > max)
                throw new ArgumentException($"Configuration field '{field}' must be within [{min}, {max}] (got {value}).");
            return value;
        }

        private static void RequireInt(JsonElement element, string field)
        {
            if (element.ValueKind != JsonValueKind.Number || !element.TryGetInt32(out _))
                throw new ArgumentException($"Configuration field '{field}' must be an integer.");
        }

        private static string Format(double value) => value.ToString("R", CultureInfo.InvariantCulture);
    }
}
