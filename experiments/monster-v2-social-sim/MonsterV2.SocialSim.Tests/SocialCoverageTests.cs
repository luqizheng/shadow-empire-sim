using MonsterV2.SocialSim.Engine;
using MonsterV2.SocialSim.Model;

namespace MonsterV2.SocialSim.Tests;

public class SocialCoverageTests
{
    [Theory]
    [InlineData(SocialGroupType.RuralHousehold, 0.10, 0.20)]
    [InlineData(SocialGroupType.VillageCommunity, 0.20, 0.40)]
    [InlineData(SocialGroupType.MerchantNetwork, 0.20, 0.40)]
    [InlineData(SocialGroupType.Military, 0.40, 0.70)]
    [InlineData(SocialGroupType.NobleHouse, 0.40, 0.70)]
    [InlineData(SocialGroupType.ReligiousOrganization, 0.40, 0.70)]
    public void Every_Group_Type_Has_An_Explicit_Coverage_Range(SocialGroupType type, double min, double max)
    {
        Assert.Equal((min, max), SocialCoverageModel.RangeFor(type));
    }

    [Fact]
    public void Every_Declared_Group_Type_Must_Be_Registered()
    {
        foreach (var type in Enum.GetValues<SocialGroupType>())
            Assert.True(SocialCoverageModel.RangeFor(type).Max > SocialCoverageModel.RangeFor(type).Min,
                $"群体类型 {type} 缺少有效覆盖区间");
    }

    [Fact]
    public void Unregistered_Group_Type_Fails_Instead_Of_Using_A_Default()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => SocialCoverageModel.RangeFor((SocialGroupType)999));
    }

    [Fact]
    public void Coverage_Sampling_Is_Reproducible_And_Stays_Inside_Its_Range()
    {
        var first = new Rng(20261213);
        var second = new Rng(20261213);
        var range = SocialCoverageModel.RangeFor(SocialGroupType.RuralHousehold);

        for (int i = 0; i < 100; i++)
        {
            var a = SocialCoverageModel.SampleRate(SocialGroupType.RuralHousehold, first);
            var b = SocialCoverageModel.SampleRate(SocialGroupType.RuralHousehold, second);
            Assert.Equal(a, b);
            Assert.InRange(a, range.Min, range.Max);
        }
    }

    [Theory]
    [InlineData(0, 0.15, 0)]
    [InlineData(1, 0.15, 1)]
    [InlineData(10, 0.10, 1)]
    [InlineData(10, 0.20, 2)]
    [InlineData(10, 0.40, 4)]
    [InlineData(10, 0.70, 7)]
    [InlineData(10, 1.00, 10)]
    public void Reach_Count_Uses_Coverage_Rate(int cohorts, double rate, int expected)
    {
        Assert.Equal(expected, SocialCoverageModel.ReachCount(cohorts, rate));
    }

    [Fact]
    public void Organizer_Uses_Rural_Household_Coverage_In_The_Current_Experiment()
    {
        var state = new SimState(TestEnv.LoadShippedConfig(), 123);
        Assert.NotEmpty(state.Organizers);
        Assert.All(state.Organizers, organizer =>
        {
            Assert.Equal(SocialGroupType.RuralHousehold, organizer.GroupType);
            Assert.InRange(organizer.SocialCoverageRate, 0.10, 0.20);
        });
    }

    [Fact]
    public void Ten_Thousand_Cohort_Reach_Calculation_Is_Bounded()
    {
        // 10,000 Cohort 的覆盖换算不建立成员级边，只按聚合子组数量计算。
        var timer = System.Diagnostics.Stopwatch.StartNew();
        int reachable = SocialCoverageModel.ReachCount(10_000, 0.15);
        timer.Stop();

        Assert.Equal(1_500, reachable);
        Assert.True(timer.ElapsedMilliseconds < 1000,
            $"10,000 Cohort 覆盖换算耗时异常：{timer.ElapsedMilliseconds} ms");
    }
}
