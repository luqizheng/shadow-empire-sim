using MonsterV2.SocialSim.Model;

namespace MonsterV2.SocialSim.Phases;

/// <summary>
/// 阶段 1：World Update —— 推进客观世界（时间、信息板、道路修复）。
/// 只改客观世界与信息，不碰任何人口主观状态。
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

        // 道路修复倒计时（洪水灾害的结构性后果，在事件阶段设置）
        if (!w.RoadPassable)
        {
            w.RoadBlockedRemainingDays -= 1;
            if (w.RoadBlockedRemainingDays <= 0)
            {
                w.RoadPassable = true;
                state.TickNotes.Add("道路水退恢复通行（救济运输与迁徙恢复）。");
            }
        }
        // 信息滞后一 Tick：村民今天知道的是昨天黄昏的道路状态
        state.Info.RoadPassableKnown = w.RoadPassable;

        // 信息按日程揭示（观望人群可提前一 Tick 获知）
        int revealShift = state.ObserveLastTick ? cfg.Actions.Observe.RevealAccelerationTicks : 0;
        if (state.FloodOccurred)
        {
            if (!state.Info.LordGranaryKnown &&
                w.Tick >= cfg.Flood.LordGranaryInfoRevealDay - revealShift)
            {
                state.Info.LordGranaryKnown = true;
                state.TickNotes.Add("村民获知领主粮仓尚有存粮（信息揭示）。");
            }
            if (!state.Info.NeighborVillageKnown &&
                w.Tick >= cfg.Flood.NeighborVillageInfoRevealDay - revealShift)
            {
                state.Info.NeighborVillageKnown = true;
                state.TickNotes.Add("村民获知邻村愿意接收移民（信息揭示）。");
            }
        }
        if (!state.Info.LevyAnnounced && w.Tick >= cfg.Levy.DueDay - 2)
        {
            state.Info.LevyAnnounced = true;
            state.TickNotes.Add($"领主宣布“{cfg.Levy.Name}”，{cfg.Levy.DueDay} 日按丁征收。");
        }
    }
}
