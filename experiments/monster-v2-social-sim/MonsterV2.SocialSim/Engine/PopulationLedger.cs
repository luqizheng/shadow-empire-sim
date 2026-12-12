namespace MonsterV2.SocialSim.Engine;

/// <summary>人口迁出/迁入事件记录（人口守恒台账的一部分，append-only）。</summary>
public readonly record struct MigrationRecord(int Tick, string Stratum, int Count, bool Success, string Note);

/// <summary>
/// 人口守恒台账。不变式：初始总人口 == 村内人口（普通聚合组 + CA 参与组）+ 已迁出人口。
/// 出生/死亡/迁入/迁出/分组变化都必须在这里留痕；本阶段无出生死亡。
/// </summary>
public sealed class PopulationLedger
{
    public int InitialTotal { get; }
    public List<MigrationRecord> Migrations { get; } = new();

    /// <summary>累计决定迁徙的人数（成功 + 失败，迁徙率分母）。</summary>
    public int MigrationAttemptedPeople { get; private set; }

    /// <summary>本 Tick 各阶层分离进 CA 的人数（报告用，每 Tick 重置）。</summary>
    public Dictionary<string, int> LastTickCaTransfers { get; } = new();

    public int DepartedTotal => Migrations.Where(m => m.Success).Sum(m => m.Count);

    public void RecordAttempt(int count) => MigrationAttemptedPeople += Math.Max(0, count);

    public PopulationLedger(int initialTotal) => InitialTotal = initialTotal;

    public void RecordMigration(int tick, string stratum, int count, bool success, string note)
        => Migrations.Add(new MigrationRecord(tick, stratum, count, success, note));

    public void NoteCaTransfer(int tick, string fromGroup, int count)
    {
        var key = $"T{tick:D2}:{fromGroup}";
        LastTickCaTransfers[key] = count;
    }

    public void BeginTick() => LastTickCaTransfers.Clear();
}
