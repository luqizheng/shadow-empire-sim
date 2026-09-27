using System;
using System.Collections.Generic;
using System.Linq;

namespace ShadowEmpire.Sim
{
    /// <summary>
    /// ADR-0012 D1 - 5-axis root contradiction vector (External / Land / Central / Industrial / Organization).
    /// Each axis range [-3, +3], orthogonal, no coupling.
    /// CORE PIVOT: regime/political-tendency is no longer a primary classification axis.
    /// Instead it is a derived UI short-name computed from the absolute-maximum axis.
    /// PLACEHOLDER: R5+ calibration pending.
    /// </summary>
    public struct AxisVector : IEquatable<AxisVector>
    {
        public float ExternalPressure;   // A1
        public float LandBase;           // A2
        public float CentralLocal;       // A3
        public float Industrialization;  // A4
        public float Organization;       // A5

        public static readonly int Dim = 5;
        public static readonly AxisVector Zero = new AxisVector();

        public float this[int i]
        {
            get => i switch { 0 => ExternalPressure, 1 => LandBase, 2 => CentralLocal, 3 => Industrialization, 4 => Organization, _ => throw new ArgumentOutOfRangeException(nameof(i)) };
            set { switch (i) { case 0: ExternalPressure = value; break; case 1: LandBase = value; break; case 2: CentralLocal = value; break; case 3: Industrialization = value; break; case 4: Organization = value; break; default: throw new ArgumentOutOfRangeException(nameof(i)); } }
        }

        public float WeightedDistanceTo(AxisVector other) => Tension.Compute(this, other);

        public float EuclideanDistanceTo(AxisVector other)
        {
            float s = 0f;
            for (int i = 0; i < Dim; i++) { float d = this[i] - other[i]; s += d * d; }
            return (float)Math.Sqrt(s);
        }

        public bool Equals(AxisVector other) =>
            ExternalPressure == other.ExternalPressure && LandBase == other.LandBase &&
            CentralLocal == other.CentralLocal && Industrialization == other.Industrialization &&
            Organization == other.Organization;

        public override bool Equals(object obj) => obj is AxisVector v && Equals(v);
        public override int GetHashCode() => HashCode.Combine(ExternalPressure, LandBase, CentralLocal, Industrialization, Organization);
        public override string ToString() =>
            string.Format("[A1={0:+0.0;-0.0;0} A2={1:+0.0;-0.0;0} A3={2:+0.0;-0.0;0} A4={3:+0.0;-0.0;0} A5={4:+0.0;-0.0;0}]",
                ExternalPressure, LandBase, CentralLocal, Industrialization, Organization);

        public static AxisVector Median(IEnumerable<AxisVector> vectors)
        {
            if (vectors == null || !vectors.Any()) return Zero;
            var arrs = new float[Dim][];
            int total = vectors.Count();
            for (int i = 0; i < Dim; i++) arrs[i] = new float[total];
            int idx = 0;
            foreach (var v in vectors) { for (int i = 0; i < Dim; i++) arrs[i][idx] = v[i]; idx++; }
            var result = Zero;
            for (int i = 0; i < Dim; i++) { Array.Sort(arrs[i]); result[i] = arrs[i][total / 2]; }
            return result;
        }

        public static AxisVector WeightedAverage(IEnumerable<(AxisVector v, float w)> samples)
        {
            if (samples == null) return Zero;
            float totalW = 0f;
            var sum = Zero;
            foreach (var (v, w) in samples) { if (w <= 0f) continue; for (int i = 0; i < Dim; i++) sum[i] += v[i] * w; totalW += w; }
            if (totalW <= 0f) return Zero;
            for (int i = 0; i < Dim; i++) sum[i] /= totalW;
            return sum;
        }
    }

    public static class DominantAxisLabel
    {
        public enum Kind { Balanced, ExternalDominated, LandDominated, CentralDominated, IndustrialDominated, OrganizationDominated }
        public const float MinDominanceThreshold = 0.5f;

        public static Kind Compute(AxisVector v)
        {
            int bestIdx = -1;
            float bestMag = MinDominanceThreshold - 0.01f;
            for (int i = 0; i < AxisVector.Dim; i++) { float mag = Math.Abs(v[i]); if (mag > bestMag) { bestMag = mag; bestIdx = i; } }
            if (bestIdx < 0) return Kind.Balanced;
            return bestIdx switch { 0 => Kind.ExternalDominated, 1 => Kind.LandDominated, 2 => Kind.CentralDominated, 3 => Kind.IndustrialDominated, 4 => Kind.OrganizationDominated, _ => Kind.Balanced };
        }

        public static string ShortName(Kind k, AxisVector v)
        {
            return k switch
            {
                Kind.Balanced => "Balanced",
                Kind.ExternalDominated => v.ExternalPressure > 0 ? "Xenophobe-led" : "Outsider-led",
                Kind.LandDominated => v.LandBase > 0 ? "LandReform-led" : "Landlord-led",
                Kind.CentralDominated => v.CentralLocal > 0 ? "Pivotal-led" : "Fragmented-led",
                Kind.IndustrialDominated => v.Industrialization > 0 ? "Statist-led" : "Comprador-led",
                Kind.OrganizationDominated => v.Organization switch
                {
                    > 2 => "MassMobilization-led",
                    > 1 => "PartyRule-led",
                    > 0 => "Parliamentary-led",
                    > -1 => "MilitaryCivic-led",
                    > -2 => "Military-led",
                    _ => "Bureaucratic-led"
                },
                _ => "Balanced"
            };
        }
    }

    public static class Tension
    {
        public static readonly float[] DefaultWeights = { 1.5f, 2.0f, 1.5f, 1.0f, 1.5f };
        public enum Band { Ally, Rival, Foe, Nemesis }

        public static float Compute(AxisVector a, AxisVector b, float[] weights = null)
        {
            weights ??= DefaultWeights;
            float s = 0f;
            for (int i = 0; i < AxisVector.Dim; i++) s += weights[i] * Math.Abs(a[i] - b[i]);
            return s;
        }

        public static Band Classify(float tension)
        {
            // range [-3, +3], default weights, single-axis-3 diff => 22.5; full-spread (3 vs -3) => 45.
            if (tension <  8f) return Band.Ally;
            if (tension < 16f) return Band.Rival;
            if (tension < 22f) return Band.Foe;
            return Band.Nemesis;
        }
    }

    public static class FactionEmergence
    {
        public sealed record EmergentFaction(Guid Id, string NarrativeLabel, Guid[] MemberNpcIds, AxisVector CentroidStance, float Cohesion, int SampleSize);

        
        /// <summary>
        /// Single-linkage hierarchical clustering on NpcStance[] by WeightedDistance.
        /// At each step, the two clusters with the smallest pairwise distance merge
        /// if that distance is within distanceThreshold. Clusters with size >=
        /// minClusterSize (default 2) become EmergentFaction outputs; singletons
        /// are discarded (no faction from a lone NPC).
        /// PLACEHOLDER: R5+ tune distanceThreshold and minClusterSize.
        /// </summary>
        public static List<EmergentFaction> Compute(NpcStance[] npcs, float distanceThreshold = 8.0f, int minClusterSize = 2)
        {
            var result = new List<EmergentFaction>();
            if (npcs == null || npcs.Length < minClusterSize) return result;
            var clusters = new List<List<NpcStance>>();
            foreach (var n in npcs) clusters.Add(new List<NpcStance> { n });
            bool merged;
            int safety = 0;
            do
            {
                merged = false;
                float bestDist = float.MaxValue;
                int bestI = -1, bestJ = -1;
                for (int i = 0; i < clusters.Count; i++)
                    for (int j = i + 1; j < clusters.Count; j++)
                        foreach (var ci in clusters[i])
                            foreach (var cj in clusters[j])
                            {
                                float d = ci.Stance.WeightedDistanceTo(cj.Stance);
                                if (d < bestDist) { bestDist = d; bestI = i; bestJ = j; }
                            }
                if (bestI >= 0 && bestDist <= distanceThreshold)
                {
                    clusters[bestI].AddRange(clusters[bestJ]);
                    clusters.RemoveAt(bestJ);
                    merged = true;
                }
                safety++;
            } while (merged && safety < 1000);

            int seedCounter = 0;
            foreach (var cluster in clusters)
            {
                if (cluster.Count < minClusterSize) continue;
                var centroid = AxisVector.Median(cluster.Select(c => c.Stance));
                float cohesion = cluster.Select(c => c.Stance.EuclideanDistanceTo(centroid)).DefaultIfEmpty(0f).Average();
                result.Add(new EmergentFaction(
                    Guid.NewGuid(),
                    "Faction-" + (++seedCounter),
                    cluster.Select(c => c.NpcId).ToArray(),
                    centroid,
                    cohesion,
                    cluster.Count));
            }
            return result;
        }
    }

    public sealed class NpcStance
    {
        public Guid NpcId { get; set; }
        public AxisVector Stance { get; set; }
        public float Influence { get; set; } = 1f;
        public int LastUpdatedTick { get; set; }
        public NpcStance() { }
        public NpcStance(Guid npcId, AxisVector stance, float influence = 1f) { NpcId = npcId; Stance = stance; Influence = influence; }
    }
}

