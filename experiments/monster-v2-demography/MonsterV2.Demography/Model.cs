using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace MonsterV2.Demography
{
    public enum SimulationMode { Deterministic, Stochastic }

    /// <summary>
    /// One initial age bucket: [MinAge, MaxAgeInclusive] receives InitialShare of
    /// InitialPopulation, spread uniformly per year of age. The open 95+ terminal
    /// bucket cannot be initialized through a bucket (0 &lt;= ages &lt;= 94).
    /// </summary>
    public sealed class AgeBucket
    {
        public string Name { get; set; } = "";
        public int MinAge { get; set; }
        public int MaxAgeInclusive { get; set; }
        public double InitialShare { get; set; }
    }

    /// <summary>One birth contribution coefficient applied per capita per year to [MinAge, MaxAgeInclusive].</summary>
    public sealed class BirthCoefficientRange
    {
        public int MinAge { get; set; }
        public int MaxAgeInclusive { get; set; }
        public double Coefficient { get; set; }
    }

    public sealed class DemographyConfig
    {
        public const int SchemaVersion = 1;
        public double InitialPopulation { get; set; } = 50000000;
        public int Years { get; set; } = 30;
        public int WestLevel { get; set; } = 7;
        public double EventMortalityRate { get; set; } = 0;
        public SimulationMode Mode { get; set; } = SimulationMode.Deterministic;
        public int Seed { get; set; } = 1000;
        public List<AgeBucket> AgeBuckets { get; set; } = DefaultAgeBuckets();
        public List<BirthCoefficientRange> BirthCoefficientRanges { get; set; } = DefaultBirthCoefficientRanges();

        /// <summary>Baseline Day-0 structure; the 65+ share is provisionally spread uniformly over 65-84 (ASSUMPTION).</summary>
        public static List<AgeBucket> DefaultAgeBuckets() => new List<AgeBucket>
        {
            new AgeBucket { Name = "0-14", MinAge = 0, MaxAgeInclusive = 14, InitialShare = 0.36 },
            new AgeBucket { Name = "15-24", MinAge = 15, MaxAgeInclusive = 24, InitialShare = 0.18 },
            new AgeBucket { Name = "25-44", MinAge = 25, MaxAgeInclusive = 44, InitialShare = 0.27 },
            new AgeBucket { Name = "45-64", MinAge = 45, MaxAgeInclusive = 64, InitialShare = 0.15 },
            new AgeBucket { Name = "65-84", MinAge = 65, MaxAgeInclusive = 84, InitialShare = 0.04 }
        };

        /// <summary>Baseline birth contribution coefficients (PROPOSED calibration values).</summary>
        public static List<BirthCoefficientRange> DefaultBirthCoefficientRanges() => new List<BirthCoefficientRange>
        {
            new BirthCoefficientRange { MinAge = 15, MaxAgeInclusive = 19, Coefficient = 0.0107 },
            new BirthCoefficientRange { MinAge = 20, MaxAgeInclusive = 24, Coefficient = 0.0837 },
            new BirthCoefficientRange { MinAge = 25, MaxAgeInclusive = 29, Coefficient = 0.1477 },
            new BirthCoefficientRange { MinAge = 30, MaxAgeInclusive = 34, Coefficient = 0.1271 },
            new BirthCoefficientRange { MinAge = 35, MaxAgeInclusive = 39, Coefficient = 0.1109 },
            new BirthCoefficientRange { MinAge = 40, MaxAgeInclusive = 44, Coefficient = 0.0513 }
        };

        public void Validate()
        {
            if (InitialPopulation <= 0 || double.IsNaN(InitialPopulation) || double.IsInfinity(InitialPopulation))
                throw new ArgumentOutOfRangeException(nameof(InitialPopulation),
                    "InitialPopulation must be a finite value greater than 0.");
            if (Years < 1 || Years > 500) throw new ArgumentOutOfRangeException(nameof(Years), "Years must be within [1, 500].");
            if (WestLevel < 5 || WestLevel > 7) throw new ArgumentOutOfRangeException(nameof(WestLevel), "WestLevel must be 5, 6, or 7.");
            if (EventMortalityRate < 0 || EventMortalityRate >= 1 ||
                double.IsNaN(EventMortalityRate) || double.IsInfinity(EventMortalityRate))
                throw new ArgumentOutOfRangeException(nameof(EventMortalityRate),
                    "EventMortalityRate must be finite and within [0, 1).");

            if (AgeBuckets == null || AgeBuckets.Count == 0)
                throw new ArgumentException("AgeBuckets must define at least one bucket.");
            double shareSum = 0;
            foreach (var bucket in AgeBuckets)
            {
                if (bucket == null) throw new ArgumentException("AgeBuckets must not contain null entries.");
                if (bucket.MinAge < 0 || bucket.MaxAgeInclusive > 94 || bucket.MinAge > bucket.MaxAgeInclusive)
                    throw new ArgumentException(
                        $"AgeBucket '{bucket.Name}' must satisfy 0 <= minAge <= maxAgeInclusive <= 94 (got [{bucket.MinAge},{bucket.MaxAgeInclusive}]).");
                if (double.IsNaN(bucket.InitialShare) || double.IsInfinity(bucket.InitialShare) || bucket.InitialShare < 0)
                    throw new ArgumentException($"AgeBucket '{bucket.Name}' initialShare must be a finite value >= 0.");
                shareSum += bucket.InitialShare;
            }
            var orderedBuckets = AgeBuckets.OrderBy(b => b.MinAge).ToList();
            for (int i = 1; i < orderedBuckets.Count; i++)
            {
                if (orderedBuckets[i].MinAge <= orderedBuckets[i - 1].MaxAgeInclusive)
                    throw new ArgumentException(
                        $"AgeBuckets overlap: '{orderedBuckets[i - 1].Name}' and '{orderedBuckets[i].Name}'.");
            }
            if (Math.Abs(shareSum - 1.0) > 1e-9)
                throw new ArgumentException(
                    $"AgeBucket initialShare values must sum to 1 within 1e-9 (got {shareSum.ToString("R", CultureInfo.InvariantCulture)}).");

            if (BirthCoefficientRanges == null)
                throw new ArgumentException("BirthCoefficientRanges must not be null.");
            var orderedRanges = BirthCoefficientRanges.OrderBy(r => r.MinAge).ToList();
            foreach (var range in orderedRanges)
            {
                if (range == null) throw new ArgumentException("BirthCoefficientRanges must not contain null entries.");
                if (range.MinAge < 0 || range.MaxAgeInclusive > 94 || range.MinAge > range.MaxAgeInclusive)
                    throw new ArgumentException(
                        $"BirthCoefficientRange [{range.MinAge},{range.MaxAgeInclusive}] must satisfy 0 <= minAge <= maxAgeInclusive <= 94.");
                if (double.IsNaN(range.Coefficient) || double.IsInfinity(range.Coefficient) ||
                    range.Coefficient < 0 || range.Coefficient > 1)
                    throw new ArgumentException(
                        $"BirthCoefficientRange [{range.MinAge},{range.MaxAgeInclusive}] coefficient must be finite and within [0, 1].");
            }
            for (int i = 1; i < orderedRanges.Count; i++)
            {
                if (orderedRanges[i].MinAge <= orderedRanges[i - 1].MaxAgeInclusive)
                    throw new ArgumentException(
                        $"BirthCoefficientRanges overlap: [{orderedRanges[i - 1].MinAge},{orderedRanges[i - 1].MaxAgeInclusive}] and [{orderedRanges[i].MinAge},{orderedRanges[i].MaxAgeInclusive}].");
            }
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
        private readonly Rng _rng;
        private double[] _population = new double[96];

        public DemographyModel(DemographyConfig config)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _config.Validate();
            _birthCoefficients = new double[96];
            foreach (var range in _config.BirthCoefficientRanges)
                for (int age = range.MinAge; age <= range.MaxAgeInclusive; age++)
                    _birthCoefficients[age] = range.Coefficient;
            _rng = new Rng(_config.Seed);
            BuildMortalityCurve();
            InitializePopulation();
        }

        public double[] Population => (double[])_population.Clone();
        public double TotalPopulation => _population.Sum();

        /// <summary>
        /// Annualized death risk per single year of age (index 95 = open 95+ bucket),
        /// derived from the selected West curve. Exposed read-only so tests and the
        /// validation report can audit the mortality table without touching model state.
        /// </summary>
        public System.Collections.Generic.IReadOnlyList<double> AnnualDeathRisk => _annualDeathRisk;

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
            // Day-0 structure comes from the configured age buckets; the baseline
            // spreads 65+ uniformly over 65-84 (ASSUMPTION), leaving 85+ empty.
            foreach (var bucket in _config.AgeBuckets)
                AddUniform(bucket.MinAge, bucket.MaxAgeInclusive + 1, _config.InitialPopulation * bucket.InitialShare);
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
                ? birthsExpected : Sampling.Poisson(_rng, birthsExpected);

            var survivorsByAge = new double[96];
            double naturalDeaths = 0;
            for (int age = 0; age < 96; age++)
            {
                double count = _population[age];
                double risk = _annualDeathRisk[age];
                double deaths = _config.Mode == SimulationMode.Deterministic
                    ? count * risk : Sampling.Binomial(_rng, count, risk);
                deaths = Math.Max(0, Math.Min(count, deaths));
                naturalDeaths += deaths;
                survivorsByAge[age] = count - deaths;
            }

            // Event deaths are budgeted from start-of-year population, after natural deaths.
            double eventBudget = start * _config.EventMortalityRate;
            double postNatural = survivorsByAge.Sum();
            double eventDeaths = Math.Min(postNatural, eventBudget);
            if (_config.Mode == SimulationMode.Stochastic)
                eventDeaths = Sampling.Binomial(_rng, postNatural,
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
