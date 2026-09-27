// FactionEmergenceTests.cs - ADR-0012 - S-X-12 faction emergence regression
// Scenario: player stuffs NPCs into a faction with differing 5-axis stances;
// algorithm should cluster them WITHOUT a stored Faction entity.
// Axiom 4 strongest test: faction is a COMPUTATION PRODUCT, not storage.

using System;
using System.Linq;
using Xunit;
using ShadowEmpire.Sim;

namespace ShadowEmpire.Sim.Tests
{
    public class FactionEmergenceTests
    {
        // ---- S-X-12 main test: two clearly-separated groups -> 2 factions ----
        [Fact]
        public void Scenario_S_X_12_TwoGroupClusteringProducesOneFaction()
        {
            var npcs = new[]
            {
                new NpcStance(Guid.NewGuid(), new AxisVector { LandBase = +2, Organization = +1 }, influence: 2f),
                new NpcStance(Guid.NewGuid(), new AxisVector { LandBase = +2, Organization = +2 }, influence: 1f),
                new NpcStance(Guid.NewGuid(), new AxisVector { CentralLocal = +3, LandBase = -1 }, influence: 2f),
            };
            var factions = FactionEmergence.Compute(npcs, distanceThreshold: 8.0f);
            Assert.Single(factions);
            Assert.Equal(2, factions[0].SampleSize);
        }

        // ---- S-X-12 derivative: two distinct groups -> 2 factions ----
        [Fact]
        public void Scenario_S_X_12_DistinctGroupsProduceTwoFactions()
        {
            var npcs = new[]
            {
                new NpcStance(Guid.NewGuid(), new AxisVector { LandBase = +3, Organization = +3 }, 2f),
                new NpcStance(Guid.NewGuid(), new AxisVector { LandBase = +3, Organization = +2 }, 1f),
                new NpcStance(Guid.NewGuid(), new AxisVector { CentralLocal = +3, Organization = -3 }, 2f),
                new NpcStance(Guid.NewGuid(), new AxisVector { CentralLocal = +3, Organization = -2 }, 1f),
            };
            var factions = FactionEmergence.Compute(npcs, distanceThreshold: 8.0f);
            Assert.Equal(2, factions.Count);
            Assert.All(factions, f => Assert.Equal(2, f.SampleSize));
            Assert.Contains(factions, f => f.CentroidStance.LandBase > 2);
            Assert.Contains(factions, f => f.CentroidStance.CentralLocal > 2);
        }

        // ---- S-X-12 derivative: single-link transitive clustering ----
        // distance A->B = 3.5 (<=8), B->C = 3.5 (<=8), A->C = 8.5 (>8)
        // single-link should merge (A,B) then (AB,C) into one faction.
        [Fact]
        public void Scenario_S_X_12_SingleLinkTransitivityAllInOne()
        {
            var a = new AxisVector { ExternalPressure = +2, LandBase = 0 };
            var b = new AxisVector { ExternalPressure = +1, LandBase = -1 };
            var c = new AxisVector { ExternalPressure = 0,  LandBase = -2 };
            var npcs = new[]
            {
                new NpcStance(Guid.NewGuid(), a, 1f),
                new NpcStance(Guid.NewGuid(), b, 1f),
                new NpcStance(Guid.NewGuid(), c, 1f),
            };
            var factions = FactionEmergence.Compute(npcs, distanceThreshold: 8.0f);
            Assert.Single(factions);
            Assert.Equal(3, factions[0].SampleSize);
        }

        // ---- DominantAxisLabel (D3): each axis can be picked as dominant ----
        [Fact]
        public void DominantAxisLabel_DistinguishesAllFiveAxes()
        {
            Assert.Equal(DominantAxisLabel.Kind.ExternalDominated,
                DominantAxisLabel.Compute(new AxisVector { ExternalPressure = 3 }));
            Assert.Equal(DominantAxisLabel.Kind.LandDominated,
                DominantAxisLabel.Compute(new AxisVector { LandBase = 3 }));
            Assert.Equal(DominantAxisLabel.Kind.CentralDominated,
                DominantAxisLabel.Compute(new AxisVector { CentralLocal = 3 }));
            Assert.Equal(DominantAxisLabel.Kind.IndustrialDominated,
                DominantAxisLabel.Compute(new AxisVector { Industrialization = 3 }));
            Assert.Equal(DominantAxisLabel.Kind.OrganizationDominated,
                DominantAxisLabel.Compute(new AxisVector { Organization = 3 }));
        }

        [Fact]
        public void DominantAxisLabel_BalancedBelowThresholdReturnsBalanced()
        {
            var balanced = new AxisVector { ExternalPressure = 0.2f, LandBase = 0.1f };
            Assert.Equal(DominantAxisLabel.Kind.Balanced,
                DominantAxisLabel.Compute(balanced));
        }

        // ---- D3.4 Axiom 8 compliance: UI short names avoid sensitive terms ----
        [Fact]
        public void DominantAxisLabel_ShortName_AvoidsSensitiveTerms()
        {
            var allKind = Enum.GetValues<DominantAxisLabel.Kind>();
            foreach (var k in allKind)
            {
                foreach (var v in new[] {
                    new AxisVector { ExternalPressure = +3 },
                    new AxisVector { ExternalPressure = -3 },
                    new AxisVector { LandBase = +3 },
                    new AxisVector { LandBase = -3 },
                    new AxisVector { CentralLocal = +3 },
                    new AxisVector { CentralLocal = -3 },
                    new AxisVector { Industrialization = +3 },
                    new AxisVector { Industrialization = -3 },
                    new AxisVector { Organization = +3 },
                    new AxisVector { Organization = 0 },
                    new AxisVector { Organization = -3 },
                })
                {
                    var name = DominantAxisLabel.ShortName(k, v);
                    Assert.DoesNotContain("Republic", name);
                    Assert.DoesNotContain("Monarchy", name);
                    Assert.DoesNotContain("Autocracy", name);
                    Assert.DoesNotContain("Populist", name);
                    Assert.DoesNotContain("Theocracy", name);
                }
            }
        }

        // ---- Tension (D4) ----
        [Fact]
        public void Tension_FullSpreadBecomesNemesis()
        {
            var a = new AxisVector { ExternalPressure = -3, LandBase = -3, CentralLocal = -3, Industrialization = -3, Organization = -3 };
            var b = new AxisVector { ExternalPressure = +3, LandBase = +3, CentralLocal = +3, Industrialization = +3, Organization = +3 };
            float t = Tension.Compute(a, b);
            Assert.True(t > 44 && t < 46, "full-axis extreme diff should be Nemesis, got " + t);
            Assert.Equal(Tension.Band.Nemesis, Tension.Classify(t));
        }

        [Fact]
        public void Tension_NearZeroIsAlly()
        {
            var a = AxisVector.Zero;
            var b = new AxisVector { ExternalPressure = 1 };
            float tension = Tension.Compute(a, b);
            Assert.True(tension < 8, "near-zero should be Ally, got " + tension);
        }

        [Fact]
        public void Tension_SymmetricAndWeighted()
        {
            var a = new AxisVector { LandBase = 1, Organization = 2 };
            var b = AxisVector.Zero;
            Assert.Equal(Tension.Compute(a, b), Tension.Compute(b, a));
            float t = Tension.Compute(a, b);
            // 1*2 + 2*1.5 = 2 + 3 = 5
            Assert.Equal(5f, t, 2);
        }

        // ---- NationState derived (D2.3) ----
        [Fact]
        public void NationState_MedianStance_ComputesFromNpcsOnly()
        {
            // ADR-0012 v0.55+: Npcs is the ONLY source (PoliticalSystem removed).
            // Use 3 NPCs so median picks middle value (true median, not 2-element avg).
            var nation = new NationState();
            nation.Npcs.Add(new NpcStance(Guid.NewGuid(),
                new AxisVector { LandBase = +3, CentralLocal = -3, ExternalPressure = 0f }, 1f));
            nation.Npcs.Add(new NpcStance(Guid.NewGuid(),
                new AxisVector { LandBase = +3, CentralLocal = -3, ExternalPressure = +1f }, 1f));
            nation.Npcs.Add(new NpcStance(Guid.NewGuid(),
                new AxisVector { LandBase = +3, CentralLocal = -3, ExternalPressure = +2f }, 1f));
            Assert.Equal(3f, nation.MedianStance.LandBase);
            Assert.Equal(-3f, nation.MedianStance.CentralLocal);
            Assert.Equal(1f, nation.MedianStance.ExternalPressure);
        }

        [Fact]
        public void NationState_MedianStance_DefaultsToZeroWhenNoNpcs()
        {
            // ADR-0012 v0.55+: no Npcs => MedianStance = Zero (position undefined).
            var nation = new NationState();
            var median = nation.MedianStance;
            Assert.Equal(0f, median.ExternalPressure);
            Assert.Equal(0f, median.LandBase);
            Assert.Equal(0f, median.CentralLocal);
            Assert.Equal(0f, median.Industrialization);
            Assert.Equal(0f, median.Organization);
            Assert.Equal(DominantAxisLabel.Kind.Balanced, nation.DominantLabelKind);
        }

        // ---- AxisVector Median / WeightedAverage ----
        [Fact]
        public void AxisVector_Median_OutlierResistant()
        {
            var samples = new[] {
                new AxisVector { LandBase = 0 },
                new AxisVector { LandBase = 1 },
                new AxisVector { LandBase = 100 },
            };
            var median = AxisVector.Median(samples);
            Assert.Equal(1f, median.LandBase);
        }

        [Fact]
        public void AxisVector_WeightedAverage_WeightedTowardHigherInfluence()
        {
            var samples = new (AxisVector, float)[] {
                (new AxisVector { LandBase = -3 }, 1f),
                (new AxisVector { LandBase = +3 }, 9f),
            };
            var avg = AxisVector.WeightedAverage(samples);
            Assert.Equal(2.4f, avg.LandBase, 2);
        }

        [Fact]
        public void AxisVector_WeightedDistanceMatchesTensionFormula()
        {
            var a = new AxisVector { LandBase = 0 };
            var b = new AxisVector { LandBase = 1 };
            float d1 = a.WeightedDistanceTo(b);
            float d2 = Tension.Compute(a, b);
            Assert.Equal(d1, d2);
        }
    }
}
