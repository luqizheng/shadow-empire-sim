using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Json;

namespace MonsterV2.Demography
{
    /// <summary>
    /// Structured annual result output (schemaVersion 1), written as a standalone JSON file
    /// independent of any console/log text. Numbers use the same invariant round-trip ("R")
    /// formatting as the CSV export, so CSV and JSON values are identical. age_cohorts holds
    /// the end-of-year single-year cohorts (index 95 = open 95+ bucket) and must sum to
    /// end_population; the writer verifies that and the annual conservation identity before
    /// finishing the file.
    /// </summary>
    public static class JsonResultWriter
    {
        public static void Write(string path, IReadOnlyList<YearResult> rows, DemographyConfig config)
        {
            if (string.IsNullOrWhiteSpace(path))
                throw new ArgumentException("JSON output path must not be empty.", nameof(path));
            if (rows == null) throw new ArgumentNullException(nameof(rows));
            if (config == null) throw new ArgumentNullException(nameof(config));

            using (var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
            {
                string mode = config.Mode.ToString();
                writer.WriteStartObject();
                writer.WriteNumber("schemaVersion", DemographyConfig.SchemaVersion);
                writer.WriteNumber("curveLevel", config.WestLevel);
                writer.WriteNumber("seed", config.Seed);
                writer.WriteString("simulationMode", mode);
                WriteNumberRaw(writer, "eventMortalityRate", config.EventMortalityRate);
                WriteNumberRaw(writer, "initialPopulation", config.InitialPopulation);
                writer.WriteStartArray("years");
                foreach (var r in rows)
                    WriteYear(writer, r, mode, config);
                writer.WriteEndArray();
                writer.WriteEndObject();
            }
        }

        private static void WriteYear(Utf8JsonWriter writer, YearResult r, string mode, DemographyConfig config)
        {
            double cohortSum = 0;
            foreach (double value in r.AgePopulation) cohortSum += value;
            double cohortError = Math.Abs(cohortSum - r.EndPopulation);
            if (cohortError > Math.Max(0.01, Math.Abs(r.EndPopulation) * 1e-12))
                throw new InvalidOperationException(
                    $"JSON output rejected: age cohorts sum {cohortSum.ToString("R", CultureInfo.InvariantCulture)} " +
                    $"does not match end_population {r.EndPopulation.ToString("R", CultureInfo.InvariantCulture)} for year {r.Year}.");
            double conservationDelta =
                r.EndPopulation - (r.StartPopulation + r.Births - r.NaturalDeaths - r.EventDeaths);
            if (Math.Abs(conservationDelta) > Math.Max(0.01, Math.Abs(r.StartPopulation) * 1e-12))
                throw new InvalidOperationException(
                    $"JSON output rejected: conservation delta {conservationDelta.ToString("R", CultureInfo.InvariantCulture)} " +
                    $"violates the annual identity for year {r.Year}.");

            writer.WriteStartObject();
            writer.WriteNumber("year", r.Year);
            WriteNumberRaw(writer, "start_population", r.StartPopulation);
            WriteNumberRaw(writer, "births", r.Births);
            WriteNumberRaw(writer, "natural_deaths", r.NaturalDeaths);
            WriteNumberRaw(writer, "event_deaths", r.EventDeaths);
            WriteNumberRaw(writer, "end_population", r.EndPopulation);
            writer.WriteStartArray("age_cohorts");
            foreach (double value in r.AgePopulation)
                WriteNumberRaw(writer, value);
            writer.WriteEndArray();
            WriteNumberRaw(writer, "conservation_delta", conservationDelta);
            writer.WriteNumber("curve_level", config.WestLevel);
            writer.WriteNumber("seed", config.Seed);
            writer.WriteString("simulation_mode", mode);
            writer.WriteEndObject();
        }

        private static void WriteNumberRaw(Utf8JsonWriter writer, string name, double value)
        {
            writer.WritePropertyName(name);
            WriteNumberRaw(writer, value);
        }

        // Same round-trip formatting as the CSV export, so shared fields are textually equal.
        private static void WriteNumberRaw(Utf8JsonWriter writer, double value)
        {
            writer.WriteRawValue(value.ToString("R", CultureInfo.InvariantCulture));
        }
    }
}
