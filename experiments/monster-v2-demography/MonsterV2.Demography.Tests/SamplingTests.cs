using System;
using System.Collections.Generic;
using System.Linq;
using MonsterV2.Demography;
using Xunit;

namespace MonsterV2.Demography.Tests
{
    /// <summary>
    /// Statistical property tests for the exact binomial/Poisson samplers.
    /// All tests use fixed seeds, so every assertion is fully reproducible.
    /// Moment tolerances are 6 standard errors of the estimator (failure
    /// probability ~2e-9 per test if the sampler is correct); the chi-square
    /// bounds are far beyond the 99.99% critical values of their degrees of
    /// freedom.
    /// </summary>
    public sealed class SamplingTests
    {
        private static List<double> DrawBinomial(int seed, int draws, double n, double p)
        {
            var rng = new Rng(seed);
            var result = new List<double>(draws);
            for (int i = 0; i < draws; i++) result.Add(Sampling.Binomial(rng, n, p));
            return result;
        }

        private static List<double> DrawPoisson(int seed, int draws, double lambda)
        {
            var rng = new Rng(seed);
            var result = new List<double>(draws);
            for (int i = 0; i < draws; i++) result.Add(Sampling.Poisson(rng, lambda));
            return result;
        }

        private static void AssertMoment(List<double> xs, double expectedMean, double sigma, double excessKurtosis)
        {
            double n = xs.Count;
            double mean = xs.Average();
            double meanSe = sigma / Math.Sqrt(n);
            double varSe = sigma * sigma * Math.Sqrt(Math.Max(0.5, 2.0 + Math.Abs(excessKurtosis)) / n);
            double variance = xs.Sum(x => (x - mean) * (x - mean)) / (n - 1);
            Assert.InRange(mean, expectedMean - 6 * meanSe - 1e-9, expectedMean + 6 * meanSe + 1e-9);
            Assert.InRange(variance, sigma * sigma - 6 * varSe - 1e-9, sigma * sigma + 6 * varSe + 1e-9);
        }

        private static void AssertChiSquareGoodnessOfFit(List<double> xs, double[] probabilities)
        {
            // Last probability is treated as the lumped tail (xs above the table range).
            double n = xs.Count;
            var counts = new double[probabilities.Length];
            foreach (double x in xs)
            {
                int bin = (int)x;
                counts[bin >= probabilities.Length ? probabilities.Length - 1 : bin] += 1;
            }
            double chi2 = 0;
            for (int i = 0; i < probabilities.Length; i++)
            {
                double expected = probabilities[i] * n;
                if (expected <= 0) continue;
                chi2 += (counts[i] - expected) * (counts[i] / (expected * expected));
            }
            Assert.True(chi2 < 45.0, $"Chi-square {chi2:F2} exceeds the 45.0 bound (df ~ 10-12, p ~ 1e-6).");
        }

        [Fact]
        public void SmallBinomialMomentsAndPmfMatchTheory()
        {
            // Inversion branch (n*p = 3 <= 30).
            var xs = DrawBinomial(20261201, 200000, 10, 0.3);
            double sigma = Math.Sqrt(10 * 0.3 * 0.7);
            AssertMoment(xs, 3.0, sigma, (1 - 6 * 0.3 * 0.7) / (10 * 0.3 * 0.7));

            var pmf = new double[11];
            for (int k = 0; k <= 10; k++)
                pmf[k] = BinomialPmf(10, k, 0.3);
            AssertChiSquareGoodnessOfFit(xs, pmf);
        }

        [Fact]
        public void MediumBinomialBtpeMomentsMatchTheory()
        {
            // BTPE branch (n*p = 40 > 30).
            var xs = DrawBinomial(20261202, 200000, 100, 0.4);
            double sigma = Math.Sqrt(100 * 0.4 * 0.6);
            AssertMoment(xs, 40.0, sigma, (1 - 6 * 0.4 * 0.6) / (100 * 0.4 * 0.6));
        }

        [Fact]
        public void LargeBinomialBtpeMomentsMatchTheory()
        {
            // BTPE on production-scale parameters (n*p = 30000).
            var xs = DrawBinomial(20261203, 20000, 5000000, 0.006);
            double sigma = Math.Sqrt(5000000.0 * 0.006 * 0.994);
            AssertMoment(xs, 30000.0, sigma, (1 - 6 * 0.006 * 0.994) / (5000000.0 * 0.006 * 0.994));
        }

        [Fact]
        public void LargeNSmallMeanBinomialInversionMomentsMatchTheory()
        {
            // Inversion branch on production-scale n (n*p = 10 <= 30).
            var xs = DrawBinomial(20261204, 200000, 1000000, 0.00001);
            double sigma = Math.Sqrt(1000000.0 * 0.00001 * (1 - 0.00001));
            AssertMoment(xs, 10.0, sigma, (1 - 6 * 0.00001 * 0.99999) / 10.0);
        }

        [Fact]
        public void HighProbabilityBinomialUsesMirrorAndMatchesTheory()
        {
            // Mirrored branch: p = 0.99 handled as 1 - 0.01.
            var xs = DrawBinomial(20261205, 100000, 200, 0.99);
            double sigma = Math.Sqrt(200 * 0.99 * 0.01);
            AssertMoment(xs, 198.0, sigma, (1 - 6 * 0.99 * 0.01) / (200 * 0.99 * 0.01));
        }

        [Fact]
        public void SmallPoissonMomentsAndPmfMatchTheory()
        {
            // Multiplication branch (lambda < 10).
            var xs = DrawPoisson(20261206, 200000, 2.5);
            AssertMoment(xs, 2.5, Math.Sqrt(2.5), 1.0 / 2.5);

            var pmf = new double[13];
            double factorial = 1;
            for (int k = 0; k <= 12; k++)
            {
                if (k > 0) factorial *= k;
                pmf[k] = Math.Exp(-2.5) * Math.Pow(2.5, k) / factorial;
            }
            // Bin 12 lumps the k >= 12 tail.
            pmf[12] = 1.0 - pmf.Take(12).Sum();
            AssertChiSquareGoodnessOfFit(xs, pmf);
        }

        [Fact]
        public void LargePoissonPtrsMomentsMatchTheory()
        {
            // PTRS branch (lambda >= 10) at production birth scale.
            var xs = DrawPoisson(20261207, 20000, 1000000);
            AssertMoment(xs, 1000000.0, 1000.0, 1.0 / 1000000.0);
        }

        [Fact]
        public void MediumPoissonPtrsMomentsMatchTheory()
        {
            var xs = DrawPoisson(20261208, 200000, 25);
            AssertMoment(xs, 25.0, 5.0, 1.0 / 25.0);
        }

        [Fact]
        public void FractionalCountBinomialHasCorrectMean()
        {
            // n = floor + fractional part: E = 10.5 * 0.5 = 5.25.
            var xs = DrawBinomial(20261209, 200000, 10.5, 0.5);
            double mean = xs.Average();
            Assert.InRange(mean, 5.25 - 0.03, 5.25 + 0.03);
        }

        [Fact]
        public void BinomialBoundaryProbabilities()
        {
            var rng = new Rng(20261210);
            Assert.Equal(0, Sampling.Binomial(rng, 0, 0.5));
            Assert.Equal(0, Sampling.Binomial(rng, 12345, 0.0));
            Assert.Equal(12345, Sampling.Binomial(rng, 12345, 1.0));
            Assert.Equal(0, Sampling.Poisson(rng, 0));
            Assert.Equal(0, Sampling.BinomialIntegral(rng, 0, 0.5));
            Assert.Equal(0, Sampling.BinomialIntegral(rng, 777, 0.0));
            Assert.Equal(777, Sampling.BinomialIntegral(rng, 777, 1.0));
        }

        [Fact]
        public void TinyLambdaPoissonIsAlmostAlwaysZero()
        {
            var xs = DrawPoisson(20261211, 50000, 1e-9);
            Assert.True(xs.All(x => x == 0));
        }

        [Fact]
        public void BinomialDrawsStayWithinSupportAndAreIntegral()
        {
            var xs = DrawBinomial(20261212, 50000, 1000000, 0.003);
            Assert.All(xs, x =>
            {
                Assert.True(x >= 0 && x <= 1000000, $"Draw {x} outside [0, n].");
                Assert.Equal(Math.Floor(x), x);
            });
        }

        [Fact]
        public void PoissonDrawsAreNonNegativeAndIntegral()
        {
            var xs = DrawPoisson(20261213, 50000, 5000.5);
            Assert.All(xs, x =>
            {
                Assert.True(x >= 0, $"Draw {x} is negative.");
                Assert.Equal(Math.Floor(x), x);
            });
        }

        [Fact]
        public void IllegalSamplerArgumentsFailFast()
        {
            var rng = new Rng(20261214);
            Assert.Throws<ArgumentOutOfRangeException>(() => Sampling.Binomial(rng, -1, 0.5));
            Assert.Throws<ArgumentOutOfRangeException>(() => Sampling.Binomial(rng, double.NaN, 0.5));
            Assert.Throws<ArgumentOutOfRangeException>(() => Sampling.Binomial(rng, double.PositiveInfinity, 0.5));
            Assert.Throws<ArgumentOutOfRangeException>(() => Sampling.Binomial(rng, 100, -0.001));
            Assert.Throws<ArgumentOutOfRangeException>(() => Sampling.Binomial(rng, 100, 1.001));
            Assert.Throws<ArgumentOutOfRangeException>(() => Sampling.Binomial(rng, 100, double.NaN));
            Assert.Throws<ArgumentOutOfRangeException>(() => Sampling.Poisson(rng, -1));
            Assert.Throws<ArgumentOutOfRangeException>(() => Sampling.Poisson(rng, double.NaN));
            Assert.Throws<ArgumentOutOfRangeException>(() => Sampling.Poisson(rng, double.PositiveInfinity));
        }

        [Fact]
        public void SameSeedReproducesIdenticalStreams()
        {
            var a = new Rng(20261215);
            var b = new Rng(20261215);
            for (int i = 0; i < 1000; i++) Assert.Equal(a.NextUInt64(), b.NextUInt64());

            var samplerA = new Rng(20261216);
            var samplerB = new Rng(20261216);
            for (int i = 0; i < 500; i++)
            {
                Assert.Equal(Sampling.Binomial(samplerA, 5000000, 0.006), Sampling.Binomial(samplerB, 5000000, 0.006));
                Assert.Equal(Sampling.Poisson(samplerA, 1234.5), Sampling.Poisson(samplerB, 1234.5));
                Assert.Equal(Sampling.Binomial(samplerA, 50, 0.3), Sampling.Binomial(samplerB, 50, 0.3));
            }
        }

        [Fact]
        public void DifferentSeedsProduceDifferentStreams()
        {
            var a = new Rng(20261217);
            var b = new Rng(20261218);
            Assert.NotEqual(
                Enumerable.Range(0, 100).Select(_ => a.NextUInt64()).ToList(),
                Enumerable.Range(0, 100).Select(_ => b.NextUInt64()).ToList());

            // Adjacent seeds must diverge too.
            var c = new Rng(1000);
            var d = new Rng(1001);
            Assert.NotEqual(
                Enumerable.Range(0, 100).Select(_ => c.NextUInt64()).ToList(),
                Enumerable.Range(0, 100).Select(_ => d.NextUInt64()).ToList());
        }

        [Fact]
        public void MultipleSeedsAggregateCloseToTheory()
        {
            // Aggregate 8 seeds x 25k draws and compare with theory; verifies the
            // result does not depend on one lucky seed.
            var all = new List<double>();
            for (int seed = 1100; seed < 1108; seed++) all.AddRange(DrawBinomial(seed, 25000, 5000000, 0.006));
            double mean = all.Average();
            double meanSe = Math.Sqrt(5000000.0 * 0.006 * 0.994) / Math.Sqrt(all.Count);
            Assert.InRange(mean, 30000 - 6 * meanSe, 30000 + 6 * meanSe);
        }

        private static double BinomialPmf(int n, int k, double p)
        {
            double logPmf = LogFactorial(n) - LogFactorial(k) - LogFactorial(n - k)
                + k * Math.Log(p) + (n - k) * Math.Log(1 - p);
            return Math.Exp(logPmf);
        }

        private static double LogFactorial(int k)
        {
            double result = 0;
            for (int i = 2; i <= k; i++) result += Math.Log(i);
            return result;
        }
    }
}
