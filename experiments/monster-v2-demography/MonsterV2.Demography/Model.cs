using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace MonsterV2.Demography
{
    public enum SimulationMode { Deterministic, Stochastic }

    public sealed class DemographyConfig
    {
        public double InitialPopulation { get; set; } = 50000000;
        public int Years { get; set; } = 30;
        public int WestLevel { get; set; } = 7;
        public double EventMortalityRate { get; set; } = 0;
        public SimulationMode Mode { get; set; } = SimulationMode.Deterministic;
        public int Seed { get; set; } = 1000;
        public double[] BirthCoefficients { get; set; } = new double[]
        {
            0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,
            0.0107,0.0107,0.0107,0.0107,0.0107,
            0.0837,0.0837,0.0837,0.0837,0.0837,
            0.1477,0.1477,0.1477,0.1477,0.1477,
            0.1271,0.1271,0.1271,0.1271,0.1271,
            0.1109,0.1109,0.1109,0.1109,0.1109,
            0.0513,0.0513,0.0513,0.0513,0.0513
        };

        public void Validate()
        {
            if (InitialPopulation <= 0 || double.IsNaN(InitialPopulation) || double.IsInfinity(InitialPopulation))
                throw new ArgumentOutOfRangeException(nameof(InitialPopulation));
            if (Years < 1 || Years > 500) throw new ArgumentOutOfRangeException(nameof(Years));
            if (WestLevel < 5 || WestLevel > 7) throw new ArgumentOutOfRangeException(nameof(WestLevel));
            if (EventMortalityRate < 0 || EventMortalityRate >= 1 ||
                double.IsNaN(EventMortalityRate) || double.IsInfinity(EventMortalityRate))
                throw new ArgumentOutOfRangeException(nameof(EventMortalityRate));
            if (BirthCoefficients == null || BirthCoefficients.Length != 45 ||
                BirthCoefficients.Any(x => x < 0 || double.IsNaN(x) || double.IsInfinity(x)))
                throw new ArgumentException("BirthCoefficients must contain 45 non-negative annual coefficients.");
        }
    }

    public sealed class YearResult
    {
        public int Year { get; set; }
        public double StartPopulation { get; set; }
        public double Births { get; set; }
        public double NaturalDeaths { get; set; }
        public double EventDeaths { get; set; }
        public double EndPopulation { get; set; }
        public double BirthRatePerThousand => StartPopulation == 0 ? 0 : Births / StartPopulation * 1000;
        public double NaturalDeathRatePerThousand => StartPopulation == 0 ? 0 : NaturalDeaths / StartPopulation * 1000;
        public double EventDeathRatePerThousand => StartPopulation == 0 ? 0 : EventDeaths / StartPopulation * 1000;
        public double NetGrowthPerThousand => StartPopulation == 0 ? 0 : (EndPopulation - StartPopulation) / StartPopulation * 1000;
        public double[] AgePopulation { get; set; } = Array.Empty<double>();
    }

    public sealed class DemographyModel
    {
        private readonly DemographyConfig _config;
        private readonly double[] _annualDeathRisk = new double[96];
        private readonly double[] _birthCoefficients;
        private readonly DeterministicRandom _random;
        private double[] _population = new double[96];

        public DemographyModel(DemographyConfig config)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _config.Validate();
            _birthCoefficients = new double[96];
            Array.Copy(_config.BirthCoefficients, _birthCoefficients, _config.BirthCoefficients.Length);
            _random = new DeterministicRandom(_config.Seed);
            BuildMortalityCurve();
            InitializePopulation();
        }

        public double[] Population => (double[])_population.Clone();
        public double TotalPopulation => _population.Sum();

        private void BuildMortalityCurve()
        {
            // nqx by closed age interval, transcribed from the MONSTER calibration report.
            double[,] q =
            {
                { .27639, .17761, .04859, .03652, .04863, .06461, .07224, .08242, .09335, .10638, .11901, .15037, .18485, .25365, .32802, .43921, .39050 },
                { .25319, .16107, .04425, .03327, .04446, .05914, .06611, .07541, .08556, .09782, .11013, .13980, .17306, .23840, .31072, .41911, .36906 },
                { .23174, .14578, .04025, .03027, .04062, .05409, .06043, .06894, .07835, .08989, .10190, .13002, .16214, .22430, .29471, .40053, .35024 }
            };
            int row = _config.WestLevel - 5;
            SetRisk(0, 1, q[row, 0], 1);
            SetRisk(1, 5, q[row, 1], 4);
            int age = 5;
            for (int column = 2; column < 17; column++, age += 5)
                SetRisk(age, age + 5, q[row, column], 5);

            double[,] oldAge =
            {
                { .57539, .70780, .84483 },
                { .55364, .69037, .83190 },
                { .53352, .67375, .81956 }
            };
            for (int i = 0; i < 3; i++)
                SetRisk(80 + i * 5, 85 + i * 5, oldAge[row, i], 5);

            double[] openAgeAnnualRisk = { .53477, .53552, .52788 };
            _annualDeathRisk[95] = openAgeAnnualRisk[row];
        }

        private void SetRisk(int startAge, int endAgeExclusive, double nqx, int width)
        {
            if (nqx < 0 || nqx >= 1) throw new InvalidOperationException("Invalid interval qx.");
            double annual = 1.0 - Math.Pow(1.0 - nqx, 1.0 / width);
            for (int age = startAge; age < endAgeExclusive; age++)
                _annualDeathRisk[age] = annual;
        }

        private void InitializePopulation()
        {
            // Day-0 structure; the 65+ share is provisionally spread uniformly over 65–84.
            AddUniform(0, 15, _config.InitialPopulation * .36);
            AddUniform(15, 25, _config.InitialPopulation * .18);
            AddUniform(25, 45, _config.InitialPopulation * .27);
            AddUniform(45, 65, _config.InitialPopulation * .15);
            AddUniform(65, 85, _config.InitialPopulation * .04);
            double difference = _config.InitialPopulation - _population.Sum();
            _population[0] += difference;
        }

        private void AddUniform(int start, int endExclusive, double amount)
        {
            double each = amount / (endExclusive - start);
            for (int age = start; age < endExclusive; age++) _population[age] += each;
        }

        public YearResult Step(int year)
        {
            double start = _population.Sum();
            double birthsExpected = 0;
            for (int age = 0; age < _birthCoefficients.Length; age++)
                birthsExpected += _population[age] * _birthCoefficients[age];

            double births = _config.Mode == SimulationMode.Deterministic
                ? birthsExpected : _random.Poisson(birthsExpected);

            var survivorsByAge = new double[96];
            double naturalDeaths = 0;
            for (int age = 0; age < 96; age++)
            {
                double count = _population[age];
                double risk = _annualDeathRisk[age];
                double deaths = _config.Mode == SimulationMode.Deterministic
                    ? count * risk : _random.BinomialApprox(count, risk);
                deaths = Math.Max(0, Math.Min(count, deaths));
                naturalDeaths += deaths;
                survivorsByAge[age] = count - deaths;
            }

            // Event deaths are budgeted from start-of-year population, after natural deaths.
            double eventBudget = start * _config.EventMortalityRate;
            double postNatural = survivorsByAge.Sum();
            double eventDeaths = Math.Min(postNatural, eventBudget);
            if (_config.Mode == SimulationMode.Stochastic)
                eventDeaths = _random.BinomialApprox(postNatural,
                    postNatural <= 0 ? 0 : Math.Min(1, eventBudget / postNatural));
            double eventScale = postNatural <= 0 ? 0 : (postNatural - eventDeaths) / postNatural;
            for (int age = 0; age < survivorsByAge.Length; age++)
                survivorsByAge[age] *= eventScale;

            // Age survivors by one year; age 95+ remains in the open terminal bucket.
            var next = new double[96];
            for (int age = 0; age < 95; age++) next[age + 1] += survivorsByAge[age];
            next[95] += survivorsByAge[95];
            next[0] += births;
            _population = next;

            double end = _population.Sum();
            double expectedEnd = start + births - naturalDeaths - eventDeaths;
            if (Math.Abs(end - expectedEnd) > Math.Max(0.01, start * 1e-12))
                throw new InvalidOperationException("Population conservation failed.");

            return new YearResult
            {
                Year = year,
                StartPopulation = start,
                Births = births,
                NaturalDeaths = naturalDeaths,
                EventDeaths = eventDeaths,
                EndPopulation = end,
                AgePopulation = (double[])_population.Clone()
            };
        }

        public IReadOnlyList<YearResult> Run()
        {
            var results = new List<YearResult>();
            for (int year = 1; year <= _config.Years; year++) results.Add(Step(year));
            return results;
        }
    }

    // Small deterministic PRNG. Large-count binomial/Poisson draws use a normal approximation.
    internal sealed class DeterministicRandom
    {
        private uint _state;
        public DeterministicRandom(int seed) { _state = unchecked((uint)seed) + 0x9E3779B9u; }
        private uint NextUInt()
        {
            unchecked
            {
                _state += 0x6D2B79F5u;
                uint z = _state;
                z = (z ^ (z >> 15)) * (z | 1);
                z ^= z + (z ^ (z >> 7)) * (z | 61);
                return z ^ (z >> 14);
            }
        }
        private double Uniform() => (NextUInt() + 0.5) / 4294967296.0;
        private double Normal()
        {
            double u1 = Math.Max(1e-15, Uniform());
            double u2 = Uniform();
            return Math.Sqrt(-2 * Math.Log(u1)) * Math.Cos(2 * Math.PI * u2);
        }
        public double BinomialApprox(double n, double p)
        {
            if (n <= 0 || p <= 0) return 0;
            if (p >= 1) return n;
            double mean = n * p;
            double variance = mean * (1 - p);
            return Math.Max(0, Math.Min(n, Math.Round(mean + Math.Sqrt(variance) * Normal())));
        }
        public double Poisson(double lambda)
        {
            if (lambda <= 0) return 0;
            if (lambda < 30)
            {
                double limit = Math.Exp(-lambda), product = 1;
                int k = 0;
                do { k++; product *= Uniform(); } while (product > limit);
                return k - 1;
            }
            return Math.Max(0, Math.Round(lambda + Math.Sqrt(lambda) * Normal()));
        }
    }

    public static class CsvWriter
    {
        public static void Write(string path, IReadOnlyList<YearResult> rows)
        {
            using (var writer = new StreamWriter(path, false, new UTF8Encoding(false)))
            {
                var header = new List<string> { "year", "start_population", "births", "natural_deaths", "event_deaths", "birth_rate_per_1000", "natural_death_rate_per_1000", "event_death_rate_per_1000", "net_growth_per_1000", "end_population" };
                for (int age = 0; age < 95; age++) header.Add("age_" + age.ToString(CultureInfo.InvariantCulture));
                header.Add("age_95_plus");
                writer.WriteLine(string.Join(",", header));
                foreach (var r in rows)
                {
                    writer.WriteLine(string.Join(",", new[]
                    {
                        r.Year.ToString(CultureInfo.InvariantCulture),
                        r.StartPopulation.ToString("R", CultureInfo.InvariantCulture),
                        r.Births.ToString("R", CultureInfo.InvariantCulture),
                        r.NaturalDeaths.ToString("R", CultureInfo.InvariantCulture),
                        r.EventDeaths.ToString("R", CultureInfo.InvariantCulture),
                        r.BirthRatePerThousand.ToString("R", CultureInfo.InvariantCulture),
                        r.NaturalDeathRatePerThousand.ToString("R", CultureInfo.InvariantCulture),
                        r.EventDeathRatePerThousand.ToString("R", CultureInfo.InvariantCulture),
                        r.NetGrowthPerThousand.ToString("R", CultureInfo.InvariantCulture),
                        r.EndPopulation.ToString("R", CultureInfo.InvariantCulture)
                    }.Concat(r.AgePopulation.Select(x => x.ToString("R", CultureInfo.InvariantCulture)))));
                }
            }
        }
    }
}
