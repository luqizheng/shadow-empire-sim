using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using MonsterV2.Demography;
using Xunit;

namespace MonsterV2.Demography.Tests
{
    /// <summary>
    /// Tests for the structured JSON annual output (schemaVersion 1) and for
    /// consistency between the CSV and JSON exports of the same run.
    /// </summary>
    public sealed class JsonOutputTests
    {
        private static (IReadOnlyList<YearResult> Rows, DemographyConfig Config) RunSample(bool stochastic)
        {
            var config = new DemographyConfig
            {
                Years = 10,
                WestLevel = 7,
                EventMortalityRate = 0.006,
                Mode = stochastic ? SimulationMode.Stochastic : SimulationMode.Deterministic,
                Seed = 1042
            };
            return (new DemographyModel(config).Run(), config);
        }

        private static JsonDocument WriteAndParseJson(IReadOnlyList<YearResult> rows, DemographyConfig config)
        {
            string path = Path.Combine(Path.GetTempPath(), $"monster-v2-demography-test-{Guid.NewGuid():N}.json");
            try
            {
                JsonResultWriter.Write(path, rows, config);
                return JsonDocument.Parse(File.ReadAllText(path));
            }
            finally
            {
                File.Delete(path);
            }
        }

        private static JsonElement YearAt(JsonDocument document, int index) =>
            document.RootElement.GetProperty("years").EnumerateArray().ElementAt(index);

        [Fact]
        public void JsonHasSchemaVersionAndMetadata()
        {
            var (rows, config) = RunSample(stochastic: false);
            using var document = WriteAndParseJson(rows, config);
            Assert.Equal(1, document.RootElement.GetProperty("schemaVersion").GetInt32());
            Assert.Equal(7, document.RootElement.GetProperty("curveLevel").GetInt32());
            Assert.Equal(1042, document.RootElement.GetProperty("seed").GetInt32());
            Assert.Equal("Deterministic", document.RootElement.GetProperty("simulationMode").GetString());
        }

        [Fact]
        public void EveryYearContainsAllRequiredFields()
        {
            var (rows, config) = RunSample(stochastic: true);
            using var document = WriteAndParseJson(rows, config);
            var years = document.RootElement.GetProperty("years");
            Assert.Equal(rows.Count, years.GetArrayLength());

            int index = 0;
            foreach (var year in years.EnumerateArray())
            {
                var row = rows[index];
                Assert.Equal(row.Year, year.GetProperty("year").GetInt32());
                Assert.Equal(row.StartPopulation, year.GetProperty("start_population").GetDouble(), 9);
                Assert.Equal(row.Births, year.GetProperty("births").GetDouble(), 9);
                Assert.Equal(row.NaturalDeaths, year.GetProperty("natural_deaths").GetDouble(), 9);
                Assert.Equal(row.EventDeaths, year.GetProperty("event_deaths").GetDouble(), 9);
                Assert.Equal(row.EndPopulation, year.GetProperty("end_population").GetDouble(), 9);
                Assert.Equal(96, year.GetProperty("age_cohorts").GetArrayLength());
                Assert.Equal(7, year.GetProperty("curve_level").GetInt32());
                Assert.Equal(1042, year.GetProperty("seed").GetInt32());
                Assert.Equal("Stochastic", year.GetProperty("simulation_mode").GetString());
                Assert.True(Math.Abs(year.GetProperty("conservation_delta").GetDouble())
                    <= Math.Max(0.01, row.StartPopulation * 1e-12));
                index++;
            }
        }

        [Fact]
        public void AgeCohortsSumToEndPopulation()
        {
            foreach (bool stochastic in new[] { false, true })
            {
                var (rows, config) = RunSample(stochastic);
                using var document = WriteAndParseJson(rows, config);
                foreach (var year in document.RootElement.GetProperty("years").EnumerateArray())
                {
                    double sum = year.GetProperty("age_cohorts").EnumerateArray().Sum(v => v.GetDouble());
                    Assert.InRange(Math.Abs(sum - year.GetProperty("end_population").GetDouble()),
                        0, Math.Max(0.01, sum * 1e-12));
                }
            }
        }

        [Fact]
        public void CsvAndJsonValuesAreIdentical()
        {
            var (rows, config) = RunSample(stochastic: true);
            string csvPath = Path.Combine(Path.GetTempPath(), $"monster-v2-demography-test-{Guid.NewGuid():N}.csv");
            string jsonPath = Path.Combine(Path.GetTempPath(), $"monster-v2-demography-test-{Guid.NewGuid():N}.json");
            try
            {
                CsvWriter.Write(csvPath, rows);
                JsonResultWriter.Write(jsonPath, rows, config);

                var csvLines = File.ReadAllLines(csvPath);
                Assert.Equal(rows.Count + 1, csvLines.Length);
                var csvHeader = csvLines[0].Split(',');
                using var document = JsonDocument.Parse(File.ReadAllText(jsonPath));
                var years = document.RootElement.GetProperty("years");

                int yearIndex = 0;
                foreach (var year in years.EnumerateArray())
                {
                    string[] csvCells = csvLines[yearIndex + 1].Split(',');
                    Assert.Equal(year.GetProperty("year").GetInt32().ToString(CultureInfo.InvariantCulture), csvCells[0]);
                    Assert.Equal(year.GetProperty("start_population").GetDouble(),
                        double.Parse(csvCells[Array.IndexOf(csvHeader, "start_population")], CultureInfo.InvariantCulture));
                    Assert.Equal(year.GetProperty("births").GetDouble(),
                        double.Parse(csvCells[Array.IndexOf(csvHeader, "births")], CultureInfo.InvariantCulture));
                    Assert.Equal(year.GetProperty("natural_deaths").GetDouble(),
                        double.Parse(csvCells[Array.IndexOf(csvHeader, "natural_deaths")], CultureInfo.InvariantCulture));
                    Assert.Equal(year.GetProperty("event_deaths").GetDouble(),
                        double.Parse(csvCells[Array.IndexOf(csvHeader, "event_deaths")], CultureInfo.InvariantCulture));
                    Assert.Equal(year.GetProperty("end_population").GetDouble(),
                        double.Parse(csvCells[Array.IndexOf(csvHeader, "end_population")], CultureInfo.InvariantCulture));

                    var cohorts = year.GetProperty("age_cohorts").EnumerateArray().ToList();
                    Assert.Equal(96, cohorts.Count);
                    for (int age = 0; age < 95; age++)
                    {
                        Assert.Equal(cohorts[age].GetDouble(),
                            double.Parse(csvCells[Array.IndexOf(csvHeader, $"age_{age}")], CultureInfo.InvariantCulture));
                    }
                    Assert.Equal(cohorts[95].GetDouble(),
                        double.Parse(csvCells[Array.IndexOf(csvHeader, "age_95_plus")], CultureInfo.InvariantCulture));
                    yearIndex++;
                }
            }
            finally
            {
                File.Delete(csvPath);
                File.Delete(jsonPath);
            }
        }

        [Fact]
        public void JsonIsStandaloneAndParseable()
        {
            // The JSON file must parse on its own; it does not depend on console output.
            var (rows, config) = RunSample(stochastic: false);
            string path = Path.Combine(Path.GetTempPath(), $"monster-v2-demography-test-{Guid.NewGuid():N}.json");
            try
            {
                JsonResultWriter.Write(path, rows, config);
                string text = File.ReadAllText(path);
                Assert.StartsWith("{", text.TrimStart());
                using var document = JsonDocument.Parse(text);
                Assert.Equal(rows.Count, document.RootElement.GetProperty("years").GetArrayLength());
            }
            finally
            {
                File.Delete(path);
            }
        }

        [Fact]
        public void JsonRejectsPathologicalConservationViolations()
        {
            // A hand-corrupted row must be rejected by the writer's internal audit.
            var (rows, config) = RunSample(stochastic: false);
            var corrupted = rows.Select(r => r).ToList();
            var copy = new YearResult
            {
                Year = corrupted[0].Year,
                StartPopulation = corrupted[0].StartPopulation,
                Births = corrupted[0].Births,
                NaturalDeaths = corrupted[0].NaturalDeaths,
                EventDeaths = corrupted[0].EventDeaths,
                EndPopulation = corrupted[0].EndPopulation + 1e6,
                AgePopulation = corrupted[0].AgePopulation
            };
            var broken = new System.Collections.Generic.List<YearResult> { copy };
            string path = Path.Combine(Path.GetTempPath(), $"monster-v2-demography-test-{Guid.NewGuid():N}.json");
            try
            {
                Assert.Throws<InvalidOperationException>(() => JsonResultWriter.Write(path, broken, config));
            }
            finally
            {
                File.Delete(path);
            }
        }
    }
}
