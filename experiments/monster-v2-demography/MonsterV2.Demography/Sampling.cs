using System;
using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("MonsterV2.Demography.Tests")]

namespace MonsterV2.Demography
{
    /// <summary>
    /// SplitMix64 uniform generator (Steele, Lea &amp; Black 2012, public-domain algorithm).
    /// State is derived only from the explicit integer seed; system time is never used,
    /// so a fixed seed always reproduces the same stream. Consecutive 64-bit outputs are
    /// passed through the SplitMix64 finalizer, which is adequate for the Monte Carlo
    /// statistical tests in this experiment.
    /// </summary>
    internal sealed class Rng
    {
        private ulong _state;

        public Rng(int seed)
        {
            // Mix the seed through SplitMix64 itself so adjacent seeds (1000 vs 1001)
            // start from well-separated states.
            _state = Mix((ulong)(unchecked((uint)seed)) + 0x9E3779B97F4A7C15UL);
        }

        private static ulong Mix(ulong z)
        {
            unchecked
            {
                z += 0x9E3779B97F4A7C15UL;
                z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
                z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
                return z ^ (z >> 31);
            }
        }

        public ulong NextUInt64()
        {
            unchecked
            {
                _state += 0x9E3779B97F4A7C15UL;
                ulong z = _state;
                z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
                z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
                return z ^ (z >> 31);
            }
        }

        /// <summary>Uniform double in [0, 1) with 53-bit resolution.</summary>
        public double NextUniform() => (NextUInt64() >> 11) * (1.0 / 9007199254740992.0);
    }

    /// <summary>
    /// Exact integer-valued binomial and Poisson samplers; no normal approximation is used
    /// anywhere. Algorithms (all published, implemented here from the papers — no third-party
    /// dependency):
    ///
    /// - Binomial, n*min(p,1-p) &lt;= 30: CDF inversion by sequential search with restart guard
    ///   (exact; expected O(n*min(p,1-p)) work, bounded by n*p + 10*sqrt(npq+1)).
    /// - Binomial, n*min(p,1-p) &gt; 30: BTPE (Kachitvichyanukul &amp; Schmeiser, "Binomial Random
    ///   Variate Generation", Communications of the ACM 31(2), 1988) — triangle/parallelogram/
    ///   exponential-tail rejection, O(1) amortized per draw, valid for n*min(p,1-p) &gt; 30.
    ///   Stirling correction terms follow the published 1988 algorithm with the sign correction
    ///   noted in the NumPy reference implementation (third and fourth terms subtracted).
    /// - Poisson, 0 &lt; lambda &lt; 10: multiplication (product-of-uniforms) method (Knuth),
    ///   exact; expected lambda+1 uniform draws.
    /// - Poisson, lambda &gt;= 10: PTRS (Hoermann, "The transformed rejection method for
    ///   generating Poisson random variables", Insurance: Mathematics and Economics 12, 1993)
    ///   with the Loader (2002) Stirling-error / bd0 log-pmf evaluation — O(1) amortized.
    ///
    /// Fractional population counts (possible after proportional event-death scaling) use the
    /// split n = floor(n) + f: Binomial(floor(n), p) plus one Bernoulli(f*p) draw, which is
    /// exact in mean; the result is clamped to n so survivors never go negative.
    /// </summary>
    internal static class Sampling
    {
        /// <summary>Poisson draw for lambda &gt;= 0. Returns a non-negative integer value.</summary>
        public static long Poisson(Rng rng, double lambda)
        {
            if (double.IsNaN(lambda) || double.IsInfinity(lambda) || lambda < 0)
                throw new ArgumentOutOfRangeException(nameof(lambda), "Poisson lambda must be a finite value >= 0.");
            if (lambda == 0) return 0;
            if (lambda < 10) return PoissonMultiplication(rng, lambda);
            return PoissonPtrs(rng, lambda);
        }

        // Multiplication method, exact for small lambda.
        private static long PoissonMultiplication(Rng rng, double lambda)
        {
            double limit = Math.Exp(-lambda);
            double product = 1.0;
            long k = 0;
            while (true)
            {
                product *= rng.NextUniform();
                if (product > limit) k++;
                else return k;
            }
        }

        // PTRS (Hoermann 1993), exact transformed rejection for lambda >= 10.
        private static long PoissonPtrs(Rng rng, double lambda)
        {
            double slam = Math.Sqrt(lambda);
            double b = 0.931 + 2.53 * slam;
            double a = -0.059 + 0.02483 * b;
            double invalpha = 1.1239 + 1.1328 / (b - 3.4);
            double vr = 0.9277 - 3.6224 / (b - 2);

            while (true)
            {
                double u = rng.NextUniform() - 0.5;
                double v = rng.NextUniform();
                double us = 0.5 - Math.Abs(u);
                if (us <= 0) continue; // u == 0 exactly: candidate is undefined, draw again.
                long k = (long)Math.Floor((2 * a / us + b) * u + lambda + 0.43);
                if (us >= 0.07 && v <= vr) return k;
                if (k < 0 || (us < 0.013 && v > us)) continue;
                if (Math.Log(v) + Math.Log(invalpha) - Math.Log(a / (us * us) + b)
                    <= PoissonLogPmf(k, lambda)) return k;
            }
        }

        // Log pmf of Poisson via Loader's stable evaluation (no lgamma cancellation).
        private static double PoissonLogPmf(long k, double lambda)
        {
            if (k == 0) return -lambda;
            return -StirlingError(k) - Bd0((double)k, lambda) - 0.91893853320467267 - 0.5 * Math.Log((double)k);
        }

        // Stirling error: log(n!) - log(sqrt(2*pi*n)*(n/e)^n), valid for n >= 1.
        private static double StirlingError(long n)
        {
            if (n < 16)
            {
                switch (n)
                {
                    case 0: return 0.0;
                    case 1: return 0.081061466795327258219670264;
                    case 2: return 0.041340695955409294093822081;
                    case 3: return 0.0276779256849983391487892927;
                    case 4: return 0.020790672103765093111522771;
                    case 5: return 0.0166446911898211921631948653;
                    case 6: return 0.013876128823070747998745727;
                    case 7: return 0.0118967099458917700950557241;
                    case 8: return 0.010411265261972096497478567;
                    case 9: return 0.0092554621827127329177286366;
                    case 10: return 0.008330563433362871256469318;
                    case 11: return 0.0075736754879518407949720242;
                    case 12: return 0.006942840107209529865664152;
                    case 13: return 0.0064089941880042070684396310;
                    case 14: return 0.005951370112758847735624416;
                    default: return 0.0055547335519628013710386899;
                }
            }
            double nn = (double)n * (double)n;
            const double s0 = 0.083333333333333333333, s1 = 0.00277777777777777777778;
            const double s2 = 0.00079365079365079365079365, s3 = 0.000595238095238095238095238;
            const double s4 = 0.0008417508417508417508417508;
            if (n > 500) return (s0 - s1 / nn) / (double)n;
            if (n > 80) return (s0 - (s1 - s2 / nn) / nn) / (double)n;
            if (n > 35) return (s0 - (s1 - (s2 - s3 / nn) / nn) / nn) / (double)n;
            return (s0 - (s1 - (s2 - (s3 - s4 / nn) / nn) / nn) / nn) / (double)n;
        }

        // x*log(x/np) + np - x evaluated without cancellation when x is close to np.
        private static double Bd0(double x, double np)
        {
            if (Math.Abs(x - np) < 0.1 * (x + np))
            {
                double s = (x - np) * (x - np) / (x + np);
                double v = (x - np) / (x + np);
                double ej = 2.0 * x * v;
                v *= v;
                for (int j = 1; ; j++)
                {
                    ej *= v;
                    double s1 = s + ej / (2 * j + 1);
                    if (s1 == s) return s1;
                    s = s1;
                }
            }
            return x * Math.Log(x / np) + np - x;
        }

        /// <summary>
        /// Binomial draw for a non-negative count n (double) and probability p in [0, 1].
        /// Handles fractional n as floor(n) plus one Bernoulli(frac(n)*p); the result is
        /// clamped to n so that n - result stays non-negative. Returns an integer value.
        /// </summary>
        public static double Binomial(Rng rng, double n, double p)
        {
            if (double.IsNaN(n) || double.IsInfinity(n) || n < 0)
                throw new ArgumentOutOfRangeException(nameof(n), "Binomial n must be a finite value >= 0.");
            if (double.IsNaN(p) || double.IsInfinity(p) || p < 0 || p > 1)
                throw new ArgumentOutOfRangeException(nameof(p), "Binomial p must lie in [0, 1].");
            if (n == 0 || p == 0) return 0;

            double intPart = Math.Floor(n);
            double frac = n - intPart;
            if (intPart > 9.0e18) throw new ArgumentOutOfRangeException(nameof(n), "Binomial n exceeds the supported range.");
            long result = BinomialIntegral(rng, (long)intPart, p);
            if (frac > 0)
            {
                double fracProbability = frac * p;
                if (fracProbability >= 1 || rng.NextUniform() < fracProbability) result += 1;
            }
            // Clamp: the fractional Bernoulli unit must never push deaths above n.
            if (result > n) result = (long)intPart;
            return result;
        }

        /// <summary>
        /// Exact binomial for integral n: CDF inversion when n*min(p,1-p) &lt;= 30,
        /// BTPE otherwise. p is mirrored to the small side first, matching the
        /// published dispatch.
        /// </summary>
        public static long BinomialIntegral(Rng rng, long n, double p)
        {
            if (n <= 0 || p <= 0) return 0;
            if (p >= 1) return n;
            if (p <= 0.5)
                return n * p <= 30 ? BinomialInversion(rng, n, p) : BinomialBtpe(rng, n, p);
            return n - (n * (1 - p) <= 30 ? BinomialInversion(rng, n, 1 - p) : BinomialBtpe(rng, n, 1 - p));
        }

        // CDF inversion by sequential search; used for small means. Exact.
        private static long BinomialInversion(Rng rng, long n, double p)
        {
            double q = 1.0 - p;
            double np = n * p;
            double qn = Math.Exp(n * Log1pMinus(p));
            double bound = Math.Min((double)n, np + 10.0 * Math.Sqrt(np * q + 1.0));
            long boundInt = (long)bound;

            while (true)
            {
                double u = rng.NextUniform();
                double px = qn;
                long x = 0;
                while (u > px)
                {
                    x++;
                    if (x > boundInt)
                    {
                        // Roundoff exhaustion (astronomically rare): restart with a fresh uniform.
                        x = 0;
                        px = qn;
                        u = rng.NextUniform();
                    }
                    else
                    {
                        u -= px;
                        px = ((double)(n - x + 1) * p * px) / ((double)x * q);
                    }
                }
                return x;
            }
        }

        // log(1 - p) computed stably for small p.
        private static double Log1pMinus(double p)
        {
            if (p < 1e-4) return -p - 0.5 * p * p - p * p * p / 3.0;
            return Math.Log(1.0 - p);
        }

        // BTPE rejection sampler for n*p > 30 (p already mirrored to <= 0.5).
        // Transcribed from the published BTPE algorithm; step labels follow the paper.
        private static long BinomialBtpe(Rng rng, long n, double p)
        {
            double q = 1.0 - p;
            double nrq = n * p * q; // n*p*q, constant for this draw

            // Setup: mode region and envelope areas.
            double fm = n * p + p;            // fm = (n+1)*p
            long m = (long)Math.Floor(fm);
            double xm = m + 0.5;
            double p1 = Math.Floor(2.195 * Math.Sqrt(n * p * q) - 4.6 * q) + 0.5;
            double xl = xm - p1;
            double xr = xm + p1;
            double c = 0.134 + 20.5 / (15.3 + m);
            double a = (fm - xl) / (fm - xl * p);
            double laml = a * (1.0 + a / 2.0);
            a = (xr - fm) / (xr * q);
            double lamr = a * (1.0 + a / 2.0);
            double p2 = p1 * (1.0 + 2.0 * c);
            double p3 = p2 + c / laml;
            double p4 = p3 + c / lamr;

            while (true)
            {
                double u = rng.NextUniform() * p4;
                double v = rng.NextUniform();
                long y;

                if (u > p1)
                {
                    if (u > p2)
                    {
                        if (u > p3)
                        {
                            // Right exponential tail.
                            if (v == 0.0) continue;
                            y = (long)Math.Floor(xr - Math.Log(v) / lamr);
                            if (y > n || v == 0.0) continue;
                            v = v * (u - p3) * lamr;
                        }
                        else
                        {
                            // Left exponential tail.
                            if (v == 0.0) continue;
                            y = (long)Math.Floor(xl + Math.Log(v) / laml);
                            if (y < 0 || v == 0.0) continue;
                            v = v * (u - p2) * laml;
                        }
                    }
                    else
                    {
                        // Parallelogram region.
                        double x = xl + (u - p1) / c;
                        v = v * c + 1.0 - Math.Abs(m - x + 0.5) / p1;
                        if (v > 1.0) continue;
                        y = (long)Math.Floor(x);
                        if (y < 0 || y > n) continue;
                    }
                }
                else
                {
                    // Triangular region.
                    y = (long)Math.Floor(xm - p1 * v + u);
                    if (y < 0 || y > n) continue;
                    goto Accept;
                }

                // Acceptance test: v <= f(y)/f(m).
                long k = Math.Abs(y - m);
                if (k > 20 && k < nrq / 2.0 - 1)
                {
                    // Squeeze bounds on log f(y)/f(m).
                    double rho = (k / nrq) * ((k * (k / 3.0 + 0.625) + 0.16666666666666666) / nrq + 0.5);
                    double t = -k * k / (2 * nrq);
                    double logV = Math.Log(v);
                    if (logV < t - rho) goto Accept;
                    if (logV > t + rho) continue;
                    // Full log test with Stirling correction terms.
                    double x1 = (double)y + 1;
                    double f1 = (double)m + 1;
                    double z = (double)n + 1 - m;
                    double w = (double)n - y + 1;
                    double x2 = x1 * x1, f2 = f1 * f1, z2 = z * z, w2 = w * w;
                    if (logV > (xm * Math.Log(f1 / x1) + (n - m + 0.5) * Math.Log(z / w)
                        + (y - m) * Math.Log(w * p / (x1 * q))
                        + Stirl(f2) / f1 + Stirl(z2) / z - Stirl(x2) / x1 - Stirl(w2) / w))
                        continue;
                    goto Accept;
                }
                else
                {
                    // Product-ratio test for |y - m| <= 20 or k >= nrq/2 - 1.
                    double s = p / q;
                    double alpha = s * (n + 1);
                    double f = 1.0;
                    if (m < y)
                    {
                        for (long i = m + 1; i <= y; i++) f *= (alpha / i - s);
                    }
                    else if (m > y)
                    {
                        for (long i = y + 1; i <= m; i++) f /= (alpha / i - s);
                    }
                    if (v > f) continue;
                    goto Accept;
                }

            Accept:
                return y;
            }
        }

        // 13860/y*(1 - (462 - (132 - (99 - 140/y)/y)/y)/y)/166320 written on y^2 form.
        private static double Stirl(double ySquared)
        {
            double y2 = ySquared;
            return (13860.0 - (462.0 - (132.0 - (99.0 - 140.0 / y2) / y2) / y2) / y2) / 166320.0;
        }
    }
}
