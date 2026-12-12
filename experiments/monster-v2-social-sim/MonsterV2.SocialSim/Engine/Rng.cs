namespace MonsterV2.SocialSim.Engine;

/// <summary>
/// 唯一随机源（SplitMix64）。全模拟只允许通过它取随机数；
/// 相同种子 + 相同消耗顺序 ⇒ 完全可复现。禁止 new Random()。
/// </summary>
public sealed class Rng
{
    private ulong _state;

    public Rng(ulong seed) => _state = seed;

    /// <summary>[0,1) 均匀分布。</summary>
    public double NextDouble()
    {
        _state += 0x9E3779B97F4A7C15UL;
        ulong z = _state;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return (z ^ (z >> 31)) / 18446744073709551616.0;
    }

    /// <summary>
    /// 二项抽样（聚合人口分组用：n 人按概率 p 分配，不逐人模拟个体身份）。
    /// CDF 反演，逐项 pmf 递推，n≤10^5 级别足够快，且完全确定。
    /// </summary>
    public int Binomial(int n, double p)
    {
        if (n <= 0) return 0;
        if (p <= 0) return 0;
        if (p >= 1) return n;

        double u = NextDouble();
        // pmf(k) 递推：pmf(k) = pmf(k-1) * (n-k+1)/k * (1-p)/p
        double q = 1.0 - p;
        double pmf = Math.Pow(q, n);
        double cdf = pmf;
        for (int k = 0; k < n; k++)
        {
            if (u < cdf) return k;
            pmf = pmf * ((n - k) / (double)(k + 1)) * (p / q);
            cdf += pmf;
            if (cdf >= 1.0) return k + 1; // 浮点封顶，剩余概率全部归 n
        }
        return n;
    }
}
