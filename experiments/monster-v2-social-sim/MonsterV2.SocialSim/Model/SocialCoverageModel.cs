namespace MonsterV2.SocialSim.Model;

/// <summary>群体社会关系覆盖档位。覆盖只表示可建立联系的范围，不表示信任或服从。</summary>
public enum SocialGroupType { RuralHousehold, VillageCommunity, MerchantNetwork, Military, NobleHouse, ReligiousOrganization }

/// <summary>
/// 群体类型登记表。新增 SocialGroupType 时必须在此登记区间并补充测试；
/// 未登记类型直接失败，不允许静默使用默认值。区间为游戏初始参数，不是历史统计数据。
/// </summary>
public static class SocialCoverageModel
{
    public static (double Min, double Max) RangeFor(SocialGroupType type) => type switch
    {
        SocialGroupType.RuralHousehold => (0.10, 0.20),
        SocialGroupType.VillageCommunity or SocialGroupType.MerchantNetwork => (0.20, 0.40),
        SocialGroupType.Military or SocialGroupType.NobleHouse or SocialGroupType.ReligiousOrganization => (0.40, 0.70),
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, "群体类型尚未登记社会关系覆盖区间"),
    };

    public static double SampleRate(SocialGroupType type, Engine.Rng rng)
    {
        var (min, max) = RangeFor(type);
        return min + rng.NextDouble() * (max - min);
    }

    public static int ReachCount(int eligibleCohorts, double sampledRate)
    {
        if (eligibleCohorts < 0) throw new ArgumentOutOfRangeException(nameof(eligibleCohorts));
        if (sampledRate is < 0 or > 1) throw new ArgumentOutOfRangeException(nameof(sampledRate));
        if (eligibleCohorts == 0) return 0;
        return Math.Clamp((int)Math.Ceiling(eligibleCohorts * sampledRate), 1, eligibleCohorts);
    }
}
