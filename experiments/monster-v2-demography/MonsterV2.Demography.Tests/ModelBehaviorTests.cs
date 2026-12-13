using System;
using System.Collections.Generic;
using System.Linq;
using MonsterV2.Demography;
using Xunit;

namespace MonsterV2.Demography.Tests
{
    /// <summary>
    /// Behavioral tests of the age-cohort model beyond final population totals:
    /// Day-0 initialization, aging, births, natural and event deaths, the open
    /// 95+ bucket, conservation, and West-level monotonicity.
    /// </summary>
    public sealed class ModelBehaviorTests
    {
        private const double DayZeroPopulation = 50000000;

        [Fact]
        public void DayZeroBucketsMatchCalibratedShares()
        {
            var model = new DemographyModel(new DemographyConfig { Years = 1 });
            var pop = model.Population;

            for (int age = 0; age <= 14; age++)
                Assert.Equal(DayZeroPopulation * 0.36 / 15, pop[age], 6);
            for (int age = 15; age <= 24; age++)
                Assert.Equal(DayZeroPopulation * 0.18 / 10, pop[age], 6);
            for (int age = 25; age <= 44; age++)
                Assert.Equal(DayZeroPopulation * 0.27 / 20, pop[age], 6);
            for (int age = 45; age <= 64; age++)
                Assert.Equal(DayZeroPopulation * 0.15 / 20, pop[age], 6);
            Assert.Equal(DayZeroPopulation, model.TotalPopulation, 3);
        }

        [Fact]
        public void ElderlyShareIsSpreadUniformlyOverSixtyFiveToEightyFour()
        {
            var model = new DemographyModel(new DemographyConfig { Years = 1 });
            var pop = model.Population;
            double expectedEach = DayZeroPopulation * 0.04 / 20;
            for (int age = 65; age <= 84; age++)
                Assert.Equal(expectedEach, pop[age], 6);
            // Ages 85-94 and the open 95+ bucket start empty.
            for (int age = 85; age <= 95; age++)
                Assert.Equal(0, pop[age]);
        }

        [Fact]
        public void NewbornsEnterAgeZeroAndOnlyBirthsOccupyIt()
        {
            var model = new DemographyModel(new DemographyConfig { Years = 2 });
            var initial = model.Population;
            double expectedBirths = 0;
            var ranges = new DemographyConfig().BirthCoefficientRanges;
            for (int age = 0; age < 96; age++)
                expectedBirths += initial[age] * ranges.Where(r => age >= r.MinAge && age <= r.MaxAgeInclusive)
                    .Sum(r => r.Coefficient);

            var row = model.Step(1);
            Assert.Equal(expectedBirths, row.Births, 3);
            // Age 0 after settlement contains exactly the newborns (previous age 0 moved to age 1).
            Assert.Equal(row.Births, model.Population[0], 3);
            // Previous age 0 survivors moved to age 1.
            double risk0 = model.AnnualDeathRisk[0];
            Assert.Equal(initial[0] * (1 - risk0), model.Population[1], 3);
        }

        [Fact]
        public void NaturalDeathsMatchAnnualRiskTable()
        {
            var model = new DemographyModel(new DemographyConfig { Years = 1 });
            var initial = model.Population;
            var expectedDeaths = 0.0;
            for (int age = 0; age < 96; age++)
                expectedDeaths += initial[age] * model.AnnualDeathRisk[age];

            var row = model.Step(1);
            Assert.Equal(expectedDeaths, row.NaturalDeaths, 3);
        }

        [Fact]
        public void EventDeathsEqualStartPopulationTimesRate()
        {
            var model = new DemographyModel(new DemographyConfig { Years = 2, EventMortalityRate = 0.006 });
            var row = model.Step(1);
            // Budget = 50M * 0.006 = 300000, far below post-natural population, so the
            // full budget is applied.
            Assert.Equal(DayZeroPopulation * 0.006, row.EventDeaths, 3);
        }

        [Fact]
        public void AgingAdvancesEveryClosedCohortByOneYear()
        {
            // With no event deaths and deterministic settlement, survivors of age a
            // land exactly in a+1 (no double-counted sources for a+1 <= 94).
            var model = new DemographyModel(new DemographyConfig { Years = 3, EventMortalityRate = 0 });
            model.Step(1);
            var before = model.Population;
            var row = model.Step(2);
            var after = model.Population;
            for (int age = 0; age <= 93; age++)
            {
                double expected = before[age] * (1 - model.AnnualDeathRisk[age]);
                Assert.Equal(expected, after[age + 1], 6);
            }
        }

        [Fact]
        public void OpenBucketRetainsPopulationAcrossYears()
        {
            // Long-run check: after ~40 years the 95+ bucket is populated, and its
            // annual death fraction equals the open-bucket risk (about 0.53), NOT 1.
            // The open bucket must never be emptied in a single settlement year.
            var model = new DemographyModel(new DemographyConfig { Years = 41, EventMortalityRate = 0 });
            var results = model.Run();
            var final = results.Last();
            double openBucket = final.AgePopulation[95];
            Assert.True(openBucket > 1000, $"Open bucket unexpectedly small: {openBucket}");

            model.Step(42);
            var next = model.Population;
            double startOfYear = openBucket;
            double expectedSurvivors = startOfYear * (1 - model.AnnualDeathRisk[95]);
            // Inflow from age 94 also lands in the open bucket, so next[95] >= expected.
            Assert.True(next[95] >= expectedSurvivors * 0.999,
                $"Open bucket lost too much in one year: {startOfYear} -> {next[95]}");
            Assert.True(next[95] < startOfYear, "Open bucket should still lose people annually.");
        }

        [Fact]
        public void AnnualRiskIsAnnualizedNotOpenGroupQuotient()
        {
            // The 95+ risk must be the annualized average intensity (~0.53), not 1.
            var model = new DemographyModel(new DemographyConfig { Years = 1 });
            Assert.InRange(model.AnnualDeathRisk[95], 0.50, 0.56);
            // No single-year closed-interval risk may be 1 (qx=1 of the open group is
            // not an annual probability).
            Assert.All(model.AnnualDeathRisk, risk => Assert.True(risk < 1.0));
        }

        [Fact]
        public void CohortSumEqualsTotalPopulationEveryYear()
        {
            var model = new DemographyModel(new DemographyConfig { Years = 30, EventMortalityRate = 0.006 });
            var rows = model.Run();
            foreach (var row in rows)
            {
                double sum = row.AgePopulation.Sum();
                Assert.InRange(sum, row.EndPopulation - Math.Max(0.01, row.EndPopulation * 1e-12),
                    row.EndPopulation + Math.Max(0.01, row.EndPopulation * 1e-12));
            }
            Assert.Equal(rows.Last().EndPopulation, model.TotalPopulation, 6);
        }

        [Fact]
        public void WestCurvesAreMonotonicallyOrdered()
        {
            double RunFinal(int level)
            {
                var config = new DemographyConfig { WestLevel = level, Years = 30 };
                return new DemographyModel(config).Run().Last().EndPopulation;
            }
            double west5 = RunFinal(5);
            double west6 = RunFinal(6);
            double west7 = RunFinal(7);
            Assert.True(west5 < west6, $"West5 {west5} should be below West6 {west6}");
            Assert.True(west6 < west7, $"West6 {west6} should be below West7 {west7}");
        }

        [Fact]
        public void StochasticWithoutEventsMatchesDeterministicExpectation()
        {
            double deterministic = new DemographyModel(new DemographyConfig
            {
                Years = 30, EventMortalityRate = 0, Mode = SimulationMode.Deterministic
            }).Run().Last().EndPopulation;

            var finals = new System.Collections.Generic.List<double>();
            for (int seed = 1000; seed < 1009; seed++)
            {
                finals.Add(new DemographyModel(new DemographyConfig
                {
                    Years = 30, EventMortalityRate = 0, Mode = SimulationMode.Stochastic, Seed = seed
                }).Run().Last().EndPopulation);
            }
            double mean = finals.Average();
            // Cumulative relative noise of a 30-year run is well below 1%; 1% is ~5 sigma.
            Assert.InRange(mean / deterministic, 0.99, 1.01);
        }

        [Fact]
        public void StochasticCohortsStayNonNegativeWithEventDeaths()
        {
            for (int seed = 1000; seed < 1005; seed++)
            {
                var model = new DemographyModel(new DemographyConfig
                {
                    Years = 30, WestLevel = 7, EventMortalityRate = 0.006,
                    Mode = SimulationMode.Stochastic, Seed = seed
                });
                foreach (var row in model.Run())
                    Assert.All(row.AgePopulation, value => Assert.True(value >= 0, $"Negative cohort {value} at seed {seed}."));
            }
        }

        [Fact]
        public void EventDeathBudgetCannotExceedRemainingPopulation()
        {
            // A stress-test rate of 0.6: budget = 30M exceeds post-natural survivors
            // only in pathological cases; here it must clamp to survivors and conserve.
            var model = new DemographyModel(new DemographyConfig { Years = 1, EventMortalityRate = 0.6 });
            var row = model.Step(1);
            Assert.True(row.EventDeaths <= row.StartPopulation - row.NaturalDeaths + 1e-6);
            Assert.InRange(
                Math.Abs(row.EndPopulation - (row.StartPopulation + row.Births - row.NaturalDeaths - row.EventDeaths)),
                0, Math.Max(0.01, row.StartPopulation * 1e-12));
        }

        [Fact]
        public void CustomConfigurationRunsAndConserves()
        {
            // A config-driven single bucket over 0-84 must initialize, settle and conserve.
            var config = new DemographyConfig
            {
                Years = 25,
                InitialPopulation = 12345678,
                EventMortalityRate = 0.003,
                WestLevel = 6,
                AgeBuckets = new List<AgeBucket>
                {
                    new AgeBucket { Name = "all", MinAge = 0, MaxAgeInclusive = 84, InitialShare = 1.0 }
                }
            };
            var model = new DemographyModel(config);
            Assert.Equal(12345678, model.TotalPopulation, 3);
            foreach (var row in model.Run())
            {
                Assert.InRange(
                    Math.Abs(row.EndPopulation - (row.StartPopulation + row.Births - row.NaturalDeaths - row.EventDeaths)),
                    0, Math.Max(0.01, row.StartPopulation * 1e-12));
                Assert.All(row.AgePopulation, value => Assert.True(value >= 0));
            }
        }
    }
}
