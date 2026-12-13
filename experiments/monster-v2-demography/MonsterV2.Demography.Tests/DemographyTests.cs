using System;
using System.Collections.Generic;
using System.Linq;
using MonsterV2.Demography;
using Xunit;

namespace MonsterV2.Demography.Tests
{
    public sealed class DemographyTests
    {
        [Theory]
        [InlineData(5, 30.50)]
        [InlineData(6, 28.02)]
        [InlineData(7, 25.75)]
        public void DayZeroNaturalMortalityMatchesCalibration(int level, double expectedPerThousand)
        {
            var config = new DemographyConfig { WestLevel = level, Years = 1 };
            var row = new DemographyModel(config).Step(1);
            Assert.InRange(row.NaturalDeathRatePerThousand, expectedPerThousand - 0.02, expectedPerThousand + 0.02);
        }

        [Fact]
        public void DayZeroBirthRateMatchesCalibration()
        {
            var row = new DemographyModel(new DemographyConfig { Years = 1 }).Step(1);
            Assert.InRange(row.BirthRatePerThousand, 37.9835, 38.0035);
        }

        [Theory]
        [InlineData(5, 5849.1)]
        [InlineData(6, 6258.4)]
        [InlineData(7, 6657.8)]
        public void ThirtyYearNoEventPopulationMatchesCalibration(int level, double expectedTenThousand)
        {
            var config = new DemographyConfig { WestLevel = level, Years = 30 };
            var last = new DemographyModel(config).Run().Last();
            Assert.InRange(last.EndPopulation / 10000.0, expectedTenThousand - 0.15, expectedTenThousand + 0.15);
        }

        [Theory]
        [InlineData(5, 4872.3)]
        [InlineData(6, 5216.3)]
        [InlineData(7, 5552.1)]
        public void ThirtyYearSixPerThousandEventPopulationMatchesCalibration(int level, double expectedTenThousand)
        {
            var config = new DemographyConfig { WestLevel = level, Years = 30, EventMortalityRate = 0.006 };
            var last = new DemographyModel(config).Run().Last();
            Assert.InRange(last.EndPopulation / 10000.0, expectedTenThousand - 0.15, expectedTenThousand + 0.15);
        }

        [Fact]
        public void EveryYearConservesPopulation()
        {
            var rows = new DemographyModel(new DemographyConfig
            {
                WestLevel = 7, Years = 30, EventMortalityRate = 0.006
            }).Run();
            foreach (var row in rows)
            {
                Assert.InRange(
                    Math.Abs(row.EndPopulation - (row.StartPopulation + row.Births - row.NaturalDeaths - row.EventDeaths)),
                    0, Math.Max(0.01, row.StartPopulation * 1e-12));
            }
        }

        [Fact]
        public void SameSeedProducesIdenticalStochasticTrajectory()
        {
            var configA = new DemographyConfig { Mode = SimulationMode.Stochastic, Seed = 1042, Years = 30, WestLevel = 7 };
            var configB = new DemographyConfig { Mode = SimulationMode.Stochastic, Seed = 1042, Years = 30, WestLevel = 7 };
            var a = new DemographyModel(configA).Run();
            var b = new DemographyModel(configB).Run();
            Assert.Equal(a.Select(x => x.EndPopulation), b.Select(x => x.EndPopulation));
            Assert.Equal(a.Select(x => x.NaturalDeaths), b.Select(x => x.NaturalDeaths));
            Assert.Equal(a.Select(x => x.Births), b.Select(x => x.Births));
        }

        [Fact]
        public void OpenAgeBucketIsRetainedAndPopulationDoesNotVanishAtNinetyFive()
        {
            var model = new DemographyModel(new DemographyConfig { Years = 1 });
            var before = model.Population[95];
            Assert.Equal(0, before);
            model.Step(1);
            Assert.True(model.TotalPopulation > 0);
        }

        [Fact]
        public void InvalidConfigurationFailsFast()
        {
            Assert.Throws<ArgumentOutOfRangeException>(() =>
                new DemographyModel(new DemographyConfig { InitialPopulation = -1 }));
            Assert.Throws<ArgumentOutOfRangeException>(() =>
                new DemographyModel(new DemographyConfig { EventMortalityRate = 1 }));
            Assert.Throws<ArgumentOutOfRangeException>(() =>
                new DemographyModel(new DemographyConfig { InitialPopulation = double.PositiveInfinity }));
            Assert.Throws<ArgumentOutOfRangeException>(() =>
                new DemographyModel(new DemographyConfig { EventMortalityRate = double.NaN }));
            Assert.Throws<ArgumentException>(() =>
                new DemographyModel(new DemographyConfig
                {
                    BirthCoefficientRanges = new List<BirthCoefficientRange>
                    {
                        new BirthCoefficientRange { MinAge = 15, MaxAgeInclusive = 19, Coefficient = double.PositiveInfinity }
                    }
                }));
            Assert.Throws<ArgumentException>(() =>
                new DemographyModel(new DemographyConfig
                {
                    AgeBuckets = new List<AgeBucket>
                    {
                        new AgeBucket { Name = "all", MinAge = 0, MaxAgeInclusive = 84, InitialShare = 0.5 }
                    }
                }));
        }
    }
}
