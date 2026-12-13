using System;
using System.Globalization;
using System.IO;
using System.Linq;
using MonsterV2.Demography;

internal static class Program
{
    private static int Main(string[] args)
    {
        try
        {
            DemographyConfig config = new DemographyConfig();
            string? output = null;
            string? jsonOutput = null;
            for (int i = 0; i < args.Length; i++)
            {
                string Value() => i + 1 < args.Length ? args[++i] : throw new ArgumentException("Missing value for " + args[i]);
                switch (args[i])
                {
                    case "--config": config = JsonConfigLoader.Load(Value()); break;
                    case "--years": config.Years = int.Parse(Value(), CultureInfo.InvariantCulture); break;
                    case "--curve": config.WestLevel = int.Parse(Value(), CultureInfo.InvariantCulture); break;
                    case "--event-rate": config.EventMortalityRate = double.Parse(Value(), CultureInfo.InvariantCulture); break;
                    case "--seed": config.Seed = int.Parse(Value(), CultureInfo.InvariantCulture); break;
                    case "--mode": config.Mode = Enum.Parse<SimulationMode>(Value(), true); break;
                    case "--output": output = Value(); break;
                    case "--json-output": jsonOutput = Value(); break;
                    case "--help":
                        Console.WriteLine("Usage: [--config path.json] --years N --curve 5|6|7 --event-rate 0.006 --mode Deterministic|Stochastic --seed N [--output path.csv] [--json-output path.json]");
                        Console.WriteLine("--config loads a complete JSON configuration (schemaVersion 1); flags given after it override individual fields.");
                        Console.WriteLine("--output writes the CSV annual results; --json-output writes structured JSON results (schemaVersion 1).");
                        return 0;
                    default: throw new ArgumentException("Unknown argument: " + args[i]);
                }
            }

            var model = new DemographyModel(config);
            var results = model.Run();
            if (output != null) CsvWriter.Write(output, results);
            if (jsonOutput != null) JsonResultWriter.Write(jsonOutput, results, config);
            Console.WriteLine("year,population_millions,births,natural_deaths,event_deaths,birth_rate‰,natural_death_rate‰,net_growth‰");
            foreach (var r in results.Where(x => x.Year == 1 || x.Year == 10 || x.Year == 20 || x.Year == config.Years))
            {
                Console.WriteLine(string.Join(",", new[]
                {
                    r.Year.ToString(CultureInfo.InvariantCulture),
                    (r.EndPopulation / 1_000_000).ToString("F3", CultureInfo.InvariantCulture),
                    r.Births.ToString("F0", CultureInfo.InvariantCulture),
                    r.NaturalDeaths.ToString("F0", CultureInfo.InvariantCulture),
                    r.EventDeaths.ToString("F0", CultureInfo.InvariantCulture),
                    r.BirthRatePerThousand.ToString("F3", CultureInfo.InvariantCulture),
                    r.NaturalDeathRatePerThousand.ToString("F3", CultureInfo.InvariantCulture),
                    r.NetGrowthPerThousand.ToString("F3", CultureInfo.InvariantCulture)
                }));
            }
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 2;
        }
    }
}
