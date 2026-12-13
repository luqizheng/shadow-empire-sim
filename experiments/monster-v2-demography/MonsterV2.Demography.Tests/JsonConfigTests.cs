using System;
using System.IO;
using System.Linq;
using MonsterV2.Demography;
using Xunit;

namespace MonsterV2.Demography.Tests
{
    /// <summary>
    /// Tests for the strict JSON configuration loader (schemaVersion 1):
    /// required fields, unknown fields, type/range validation, and parity
    /// between the baseline JSON file and the in-code default configuration.
    /// </summary>
    public sealed class JsonConfigTests
    {
        private static string BaselineJson()
        {
            // Mirrors config/monster-v2-human-baseline-west7.json (kept inline so the
            // tests do not depend on the repository working directory).
            return @"{
              ""schemaVersion"": 1,
              ""initialPopulation"": 50000000,
              ""ageBuckets"": [
                { ""name"": ""0-14"", ""minAge"": 0, ""maxAgeInclusive"": 14, ""initialShare"": 0.36 },
                { ""name"": ""15-24"", ""minAge"": 15, ""maxAgeInclusive"": 24, ""initialShare"": 0.18 },
                { ""name"": ""25-44"", ""minAge"": 25, ""maxAgeInclusive"": 44, ""initialShare"": 0.27 },
                { ""name"": ""45-64"", ""minAge"": 45, ""maxAgeInclusive"": 64, ""initialShare"": 0.15 },
                { ""name"": ""65-84"", ""minAge"": 65, ""maxAgeInclusive"": 84, ""initialShare"": 0.04 }
              ],
              ""birthCoefficients"": [
                { ""minAge"": 15, ""maxAgeInclusive"": 19, ""coefficient"": 0.0107 },
                { ""minAge"": 20, ""maxAgeInclusive"": 24, ""coefficient"": 0.0837 },
                { ""minAge"": 25, ""maxAgeInclusive"": 29, ""coefficient"": 0.1477 },
                { ""minAge"": 30, ""maxAgeInclusive"": 34, ""coefficient"": 0.1271 },
                { ""minAge"": 35, ""maxAgeInclusive"": 39, ""coefficient"": 0.1109 },
                { ""minAge"": 40, ""maxAgeInclusive"": 44, ""coefficient"": 0.0513 }
              ],
              ""westLevel"": 7,
              ""eventMortalityRate"": 0.0,
              ""years"": 30,
              ""mode"": ""Deterministic"",
              ""seed"": 1000,
              ""parameterStatus"": {
                ""initialPopulation"": ""CONFIRMED"",
                ""ageBuckets.65-84"": ""ASSUMPTION"",
                ""birthCoefficients"": ""PROPOSED"",
                ""westLevel"": ""PROPOSED"",
                ""eventMortalityRate"": ""PRESSURE-TEST-INPUT""
              }
            }";
        }

        [Fact]
        public void BaselineConfigurationParsesAndMatchesDefaults()
        {
            var config = JsonConfigLoader.Parse(BaselineJson());
            Assert.Equal(50000000, config.InitialPopulation);
            Assert.Equal(7, config.WestLevel);
            Assert.Equal(0, config.EventMortalityRate);
            Assert.Equal(30, config.Years);
            Assert.Equal(SimulationMode.Deterministic, config.Mode);
            Assert.Equal(1000, config.Seed);
            Assert.Equal(5, config.AgeBuckets.Count);
            Assert.Equal(6, config.BirthCoefficientRanges.Count);

            // Loading must not depend on a particular working directory.
            var temp = Path.Combine(Path.GetTempPath(), "monster-v2-demography-tests-config.json");
            File.WriteAllText(temp, BaselineJson());
            try
            {
                var loaded = JsonConfigLoader.Load(temp);
                Assert.Equal(config.InitialPopulation, loaded.InitialPopulation);
            }
            finally
            {
                File.Delete(temp);
            }
        }

        [Fact]
        public void LoadedConfigurationProducesModelIdenticalToCodeDefaults()
        {
            var fromJson = JsonConfigLoader.Parse(BaselineJson());
            var inCode = new DemographyConfig { Years = 30 };
            var a = new DemographyModel(fromJson).Run().Last().EndPopulation;
            var b = new DemographyModel(inCode).Run().Last().EndPopulation;
            Assert.Equal(b, a);
        }

        [Fact]
        public void MissingRequiredFieldIsNamed()
        {
            var json = BaselineJson().Replace("\"westLevel\": 7,", "");
            var ex = Assert.Throws<ArgumentException>(() => JsonConfigLoader.Parse(json));
            Assert.Contains("westLevel", ex.Message);
        }

        [Fact]
        public void UnknownFieldIsRejected()
        {
            var json = BaselineJson().Replace("\"years\": 30,", "\"years\": 30, \"initalPopulation\": 1,");
            var ex = Assert.Throws<ArgumentException>(() => JsonConfigLoader.Parse(json));
            Assert.Contains("initalPopulation", ex.Message);
        }

        [Fact]
        public void WrongSchemaVersionIsRejected()
        {
            var json = BaselineJson().Replace("\"schemaVersion\": 1,", "\"schemaVersion\": 2,");
            Assert.Throws<ArgumentException>(() => JsonConfigLoader.Parse(json));
        }

        [Fact]
        public void NegativePopulationIsRejected()
        {
            var json = BaselineJson().Replace("\"initialPopulation\": 50000000", "\"initialPopulation\": -50000000");
            var ex = Assert.Throws<ArgumentException>(() => JsonConfigLoader.Parse(json));
            Assert.Contains("initialPopulation", ex.Message);
        }

        [Fact]
        public void ZeroPopulationIsRejected()
        {
            var json = BaselineJson().Replace("\"initialPopulation\": 50000000", "\"initialPopulation\": 0");
            Assert.Throws<ArgumentException>(() => JsonConfigLoader.Parse(json));
        }

        [Fact]
        public void NaNLiteralsAreInvalidJson()
        {
            Assert.Throws<ArgumentException>(() => JsonConfigLoader.Parse(BaselineJson().Replace("0.0107", "NaN")));
            Assert.Throws<ArgumentException>(() => JsonConfigLoader.Parse(BaselineJson().Replace("0.0107", "Infinity")));
        }

        [Fact]
        public void StringInsteadOfNumberIsRejected()
        {
            var json = BaselineJson().Replace("\"initialPopulation\": 50000000", "\"initialPopulation\": \"50000000\"");
            Assert.Throws<ArgumentException>(() => JsonConfigLoader.Parse(json));
        }

        [Fact]
        public void SharesMustSumToOne()
        {
            var json = BaselineJson().Replace("\"initialShare\": 0.36", "\"initialShare\": 0.40");
            var ex = Assert.Throws<ArgumentException>(() => JsonConfigLoader.Parse(json));
            Assert.Contains("sum to 1", ex.Message);
        }

        [Fact]
        public void OverlappingAgeBucketsAreRejected()
        {
            var json = BaselineJson().Replace("\"minAge\": 15,", "\"minAge\": 10,");
            var ex = Assert.Throws<ArgumentException>(() => JsonConfigLoader.Parse(json));
            Assert.Contains("overlap", ex.Message);
        }

        [Fact]
        public void BucketBeyondNinetyFourIsRejected()
        {
            var json = BaselineJson().Replace("{ \"name\": \"65-84\", \"minAge\": 65, \"maxAgeInclusive\": 84, \"initialShare\": 0.04 }",
                "{ \"name\": \"65-95\", \"minAge\": 65, \"maxAgeInclusive\": 95, \"initialShare\": 0.04 }");
            var ex = Assert.Throws<ArgumentException>(() => JsonConfigLoader.Parse(json));
            Assert.Contains("maxAgeInclusive", ex.Message);
        }

        [Fact]
        public void NegativeCoefficientIsRejected()
        {
            var json = BaselineJson().Replace("\"coefficient\": 0.0107", "\"coefficient\": -0.0107");
            Assert.Throws<ArgumentException>(() => JsonConfigLoader.Parse(json));
        }

        [Fact]
        public void CoefficientAboveOneIsRejected()
        {
            var json = BaselineJson().Replace("\"coefficient\": 0.0107", "\"coefficient\": 1.5");
            Assert.Throws<ArgumentException>(() => JsonConfigLoader.Parse(json));
        }

        [Fact]
        public void OverlappingBirthCoefficientRangesAreRejected()
        {
            var json = BaselineJson().Replace("{ \"minAge\": 20,", "{ \"minAge\": 17,");
            Assert.Throws<ArgumentException>(() => JsonConfigLoader.Parse(json));
        }

        [Fact]
        public void UnknownModeIsRejected()
        {
            var json = BaselineJson().Replace("\"mode\": \"Deterministic\"", "\"mode\": \"Sometimes\"");
            Assert.Throws<ArgumentException>(() => JsonConfigLoader.Parse(json));
        }

        [Fact]
        public void EventRateAboveOneIsRejected()
        {
            var json = BaselineJson().Replace("\"eventMortalityRate\": 0.0", "\"eventMortalityRate\": 1.5");
            Assert.Throws<ArgumentException>(() => JsonConfigLoader.Parse(json));
        }

        [Fact]
        public void YearsOutOfRangeIsRejected()
        {
            Assert.Throws<ArgumentException>(() =>
                JsonConfigLoader.Parse(BaselineJson().Replace("\"years\": 30", "\"years\": 0")));
            Assert.Throws<ArgumentException>(() =>
                JsonConfigLoader.Parse(BaselineJson().Replace("\"years\": 30", "\"years\": 501")));
        }

        [Fact]
        public void NonIntegerYearsIsRejected()
        {
            Assert.Throws<ArgumentException>(() =>
                JsonConfigLoader.Parse(BaselineJson().Replace("\"years\": 30", "\"years\": 30.5")));
        }

        [Fact]
        public void UnknownParameterStatusLabelIsRejected()
        {
            var json = BaselineJson().Replace("\"birthCoefficients\": \"PROPOSED\"", "\"birthCoefficients\": \"GUESSED\"");
            Assert.Throws<ArgumentException>(() => JsonConfigLoader.Parse(json));
        }

        [Fact]
        public void MissingBucketEntryFieldIsRejected()
        {
            var json = BaselineJson().Replace("{ \"name\": \"15-24\", \"minAge\": 15, \"maxAgeInclusive\": 24, \"initialShare\": 0.18 }",
                "{ \"name\": \"15-24\", \"minAge\": 15, \"initialShare\": 0.18 }");
            Assert.Throws<ArgumentException>(() => JsonConfigLoader.Parse(json));
        }

        [Fact]
        public void UnknownFieldInsideBucketIsRejected()
        {
            var json = BaselineJson().Replace("{ \"name\": \"15-24\", \"minAge\": 15, \"maxAgeInclusive\": 24, \"initialShare\": 0.18 }",
                "{ \"name\": \"15-24\", \"minAge\": 15, \"maxAgeInclusive\": 24, \"initialShare\": 0.18, \"note\": \"x\" }");
            Assert.Throws<ArgumentException>(() => JsonConfigLoader.Parse(json));
        }

        [Fact]
        public void MalformedJsonReportsLineInformation()
        {
            var json = BaselineJson().Replace("\"westLevel\": 7,", "\"westLevel\":");
            var ex = Assert.Throws<ArgumentException>(() => JsonConfigLoader.Parse(json));
            Assert.Contains("line", ex.Message, StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public void MissingFileProducesReadableError()
        {
            var ex = Assert.Throws<InvalidOperationException>(() =>
                JsonConfigLoader.Load(Path.Combine(Path.GetTempPath(), "monster-v2-demography-does-not-exist.json")));
            Assert.Contains("Cannot read configuration file", ex.Message);
        }

        [Fact]
        public void EmptyConfigurationIsRejected()
        {
            Assert.Throws<ArgumentException>(() => JsonConfigLoader.Parse("{}"));
        }

        [Fact]
        public void NonObjectRootIsRejected()
        {
            Assert.Throws<ArgumentException>(() => JsonConfigLoader.Parse("[1, 2, 3]"));
        }

        [Fact]
        public void StochasticModeParsesCaseInsensitively()
        {
            var config = JsonConfigLoader.Parse(BaselineJson().Replace("\"mode\": \"Deterministic\"", "\"mode\": \"stochastic\""));
            Assert.Equal(SimulationMode.Stochastic, config.Mode);
        }
    }
}
