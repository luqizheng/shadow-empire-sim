using MonsterV2.SocialSim.Engine;
using MonsterV2.SocialSim.Model;

namespace MonsterV2.SocialSim.Phases;

/// <summary>
/// 阶段 1：World Update —— 推进客观世界（时间、公共信息板、道路修复）与私有信息传播。
/// 私有信息（领主粮仓/邻村收留）按"传播波"逐子组获得：覆盖率不足时子组按人数分裂为
/// 已知/未知两部分（信息传播造成认知差异 —— §3.3 分裂动因之一），全部获知后可再合并。
/// </summary>
public static class WorldUpdatePhase
{
    public static void Run(SimState state)
    {
        var w = state.World;
        w.Tick += 1;
        state.TickNotes.Clear();
        state.Ledger.BeginTick();
        state.PendingHelpRequests = 0;
        state.HelpRequestsReachedLord = false;

        var cfg = state.Config;

        // —— 道路（公共事实）：状态滞后一 Tick 为村民所知 ——
        if (!w.RoadPassable)
        {
            w.RoadBlockedRemainingDays -= 1;
            if (w.RoadBlockedRemainingDays <= 0)
            {
                w.RoadPassable = true;
                state.TickNotes.Add("道路水退恢复通行（救济运输与迁徙恢复）。");
            }
        }
        state.Info.RoadPassableKnown = w.RoadPassable;

        // —— 带征宣布（公共布告）：全村知晓 ——
        if (!state.Info.LevyAnnounced && w.Tick >= cfg.Levy.DueDay - 2)
        {
            state.Info.LevyAnnounced = true;
            state.TickNotes.Add($"领主宣布“{cfg.Levy.Name}”，{cfg.Levy.DueDay} 日按丁征收。");
        }

        // —— 私有信息传播波（粮仓 / 邻村） ——
        double wave = Math.Clamp(
            cfg.Info.PropagationBasePerTick + (state.ObserveLastTick ? cfg.Info.ObserverBonus : 0), 0, 1);

        Propagate(state, Cohort => Cohort.GranaryKnown,
            (c, v) => c.GranaryKnown = v,
            state.FloodOccurred && w.Tick >= cfg.Info.GranaryRevealDay,
            wave, "领主粮仓尚有存粮");
        Propagate(state, c => c.NeighborKnown,
            (c, v) => c.NeighborKnown = v,
            state.FloodOccurred && w.Tick >= cfg.Info.NeighborRevealDay,
            wave, "邻村愿意接收移民");
    }

    private static void Propagate(
        SimState state,
        Func<Cohort, bool> hasInfo,
        Action<Cohort, bool> setInfo,
        bool waveActive,
        double waveShare,
        string factName)
    {
        if (!waveActive) return;

        var targets = state.Cohorts.Where(c => c.PopulationCount > 0 && !hasInfo(c)).ToList();
        if (targets.Count == 0) return;

        foreach (var cohort in targets)
        {
            // CA 参与子组的信息在组织内部共享：整组同知（不分裂——分裂会造成成员凭空脱离 CA）
            int informed = cohort.IsCaParticipant
                ? cohort.PopulationCount
                : state.Rng.Binomial(cohort.PopulationCount, waveShare);
            if (informed <= 0) continue;

            if (informed >= cohort.PopulationCount)
            {
                // 全员获知
                setInfo(cohort, true);
                state.TickNotes.Add($"{cohort.CohortId}（{cohort.PopulationCount} 人）获知“{factName}”。");
            }
            else
            {
                // 部分获知 → 按信息状态分裂（认知差异不得被同一子组携带）
                int before = cohort.PopulationCount;
                string sourceId = cohort.CohortId;
                var informedPart = CohortOps.Split(state, cohort, informed, $"知{factName[..2]}",
                    $"“{factName}”消息传入 {informed}/{before} 人");
                setInfo(cohort, false);
                setInfo(informedPart, true);
                state.TickNotes.Add(
                    $"消息“{factName}”传入 {sourceId}：{informed}/{before} 人知晓，子组分裂为 {sourceId}（未知）+ {informedPart.CohortId}（已知）。");
            }
        }
    }
}
