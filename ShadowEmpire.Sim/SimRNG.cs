using System;
using System.Collections.Generic;

namespace ShadowEmpire.Sim
{
    /// <summary>
    /// Self-contained private PRNG (sfc32) per ADR-0001 D1.
    ///
    /// Why sfc32:
    ///   * Reference implementation ~10 lines
    ///   * No big-integer multiplication
    ///   * Passes PractRand-level statistical tests
    ///   * Trivially portable: identical bit-level output across
    ///     C# / TypeScript / Python implementations.
    ///
    /// This class is the SOLE entry point for randomness in ShadowEmpire.Sim.
    /// The CI scan in control-manifest.md forbids `new Random(` anywhere in
    /// sim/ShadowEmpire.Sim.
    /// </summary>
    public class SimRNG
    {
        // sfc32 state
        private uint _a, _b, _c, _d;

        /// <summary>
        /// Construct a domain-leased RNG stream.
        /// The 4 uint state is derived from (worldSeed, streamName) via FNV-1a hash,
        /// per ADR-0001 D2 + D7 (deterministic, stream-per-domain).
        /// </summary>
        public SimRNG(int worldSeed, string streamName)
        {
            uint[] derived = DeriveSeed(worldSeed, streamName);
            _a = derived[0];
            _b = derived[1];
            _c = derived[2];
            _d = derived[3];
        }

        // sfc32 algorithm (verbatim from reference)
        private uint NextRaw()
        {
            unchecked
            {
                uint t = (_a + _b) | 0;
                _a = _b ^ (_b >> 9);
                _b = (_c + (_c << 3)) | 0;
                _c = (_c << 21) | (_c >> 11);
                _d = (_d + 1) | 0;
                t = (t + _d) | 0;
                _c = (_c + t) | 0;
                return t;
            }
        }

        // Public domain methods

        public float NextFloat(float min, float max)
        {
            // Map uint to [0, 1) then linearly interpolate.
            double u = NextRaw() / 4294967296.0;  // 2^32
            return (float)(u * (max - min) + min);
        }

        public int NextInt(int min, int max)
        {
            // half-open [min, max)
            uint range = (uint)(max - min);
            return (int)(NextRaw() % range) + min;
        }

        public T WeightedRandom<T>(Dictionary<T, float> weights)
        {
            float total = 0;
            foreach (var w in weights.Values) total += w;
            double pick = NextRaw() / 4294967296.0 * total;
            double acc = 0;
            T lastKey = default(T);
            foreach (var kvp in weights)
            {
                acc += kvp.Value;
                lastKey = kvp.Key;
                if (pick < acc) return kvp.Key;
            }
            return lastKey;
        }

        // Seed derivation (FNV-1a 32-bit, self-implemented per ADR-0001 D1)
        // Reference: http://www.isthe.com/chongo/tech/comp/fnv/
        private static uint[] DeriveSeed(int worldSeed, string streamName)
        {
            const uint FNV_OFFSET = 2166136261u;
            const uint FNV_PRIME = 16777619u;
            uint h = FNV_OFFSET;
            byte[] seedBytes = BitConverter.GetBytes(worldSeed);
            for (int i = 0; i < seedBytes.Length; i++)
            {
                h ^= seedBytes[i];
                h *= FNV_PRIME;
            }
            if (streamName != null)
            {
                byte[] nameBytes = System.Text.Encoding.UTF8.GetBytes(streamName);
                for (int i = 0; i < nameBytes.Length; i++)
                {
                    h ^= nameBytes[i];
                    h *= FNV_PRIME;
                }
            }
            // 4 uint state (sfc32). Stretch 32-bit hash to 4x32 via splitmix32.
            uint[] state = new uint[4];
            state[0] = h;
            for (int i = 1; i < 4; i++)
            {
                state[i] = SplitMix32(ref state[i - 1]);
            }
            return state;
        }

        private static uint SplitMix32(ref uint x)
        {
            unchecked
            {
                x = (x + 0x9E3779B9u) | 0;
                uint z = x;
                z = ((z ^ (z >> 16)) * 0x85ebca6bu) | 0;
                z = ((z ^ (z >> 13)) * 0xc2b2ae35u) | 0;
                return (z ^ (z >> 16)) | 0;
            }
        }
    }
}