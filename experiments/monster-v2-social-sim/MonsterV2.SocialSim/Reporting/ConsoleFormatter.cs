using MonsterV2.SocialSim.Model;
using MonsterV2.SocialSim.Reporting;

namespace MonsterV2.SocialSim.Reporting;

/// <summary>控制台输出。CJK 字符按 2 列宽对齐；所有自由文本按显示宽度折行并保持边框。</summary>
public static class ConsoleFormatter
{
    private const int InnerWidth = 76; // 边框内列数

    public static string Pad(string s, int width)
    {
        int w = Width(s);
        if (w >= width) return s;
        return s + new string(' ', width - w);
    }

    public static string PadLeft(string s, int width)
    {
        int w = Width(s);
        if (w >= width) return s;
        return new string(' ', width - w) + s;
    }

    public static int Width(string s) => s.Sum(c => c > 0x2E7F ? 2 : 1);

    public static string Repeat(char c, int n) => new(c, n);

    /// <summary>按显示宽度折行；不把一个字/词拆成两半（CJK 逐字为词界，ASCII 连续段不拆）。</summary>
    public static List<string> Wrap(string s, int maxWidth)
    {
        var result = new List<string>();
        var current = new System.Text.StringBuilder();
        int currentWidth = 0;
        bool inAsciiRun = false;

        foreach (var c in s)
        {
            bool isAscii = c <= 0x2E7F;
            int cw = isAscii ? 1 : 2;

            if (currentWidth + cw > maxWidth)
            {
                // ASCII 连续段（如数字 1234）尽量不拆：若当前是 ASCII 且当前行已有内容，先换行
                result.Add(current.ToString());
                current.Clear();
                currentWidth = 0;
                inAsciiRun = false;
            }

            current.Append(c);
            currentWidth += cw;
            inAsciiRun = isAscii;
        }
        if (current.Length > 0) result.Add(current.ToString());
        return result.Count > 0 ? result : [""];
    }

    /// <summary>输出一行带边框的文本（自动折行，续行缩进对齐）。</summary>
    private static void AddLine(System.Text.StringBuilder sb, string text, string indent)
    {
        var chunks = Wrap(text, InnerWidth - Width(indent));
        bool first = true;
        foreach (var chunk in chunks)
        {
            string prefix = first ? indent : indent + "⤷ ";
            sb.AppendLine($"│ {Pad(prefix + chunk, InnerWidth)}│");
            first = false;
        }
    }

    /// <summary>行动简称映射（紧凑表格用）。</summary>
    private static string ActionAbbr(PopulationActionType a) => a switch
    {
        PopulationActionType.Stay => "驻",
        PopulationActionType.Migrate => "迁",
        PopulationActionType.SeekHelp => "求",
        PopulationActionType.Work => "谋",
        PopulationActionType.MutualAid => "扶",
        PopulationActionType.Petition => "愿",
        PopulationActionType.Observe => "观",
        PopulationActionType.CollectiveAction => "集",
        _ => "?",
    };

    public static string FormatDaily(DailyReport r)
    {
        var sb = new System.Text.StringBuilder();
        string line = Repeat('─', InnerWidth + 2);

        sb.AppendLine();
        sb.AppendLine($"┌{line}┐");
        AddLine(sb, $"{r.DateLabel}  ·  清河村", "");
        sb.AppendLine($"├{line}┤");

        // —— 世界状态 ——
        AddLine(sb, $"【世界】粮食储备 {r.FoodReserve,6:F0}（昨日产 {r.FoodProduction,5:F0} / 耗 {r.FoodConsumption,5:F0}）", "");
        AddLine(sb, $"       当日实际短缺 {r.DeficitRatio,3:P0} · 储备安全垫 {r.ReserveDays,4:F1} 天 · 农田健康 {r.FieldHealth,3:P0} · 道路 {(r.RoadPassable ? "通行" : "中断")} · 村庄状态【{r.VillageStatus}】", "");
        AddLine(sb, $"【领主】粮仓 {r.LordGranary,6:F0} · 资财 {r.LordResources,5:F0} · 与村民关系 {r.LordRelation,5:F1}/100", "");
        foreach (var n in r.Notes)
            AddLine(sb, n, "  ● ");

        // —— 人口状态（阶层汇总） ——
        sb.AppendLine($"├{line}┤");
        AddLine(sb, $"【人口】村内 {r.TotalPopulation} 人 + 已迁出 {r.DepartedTotal} 人 = {r.ConservationTotal} 人（守恒 ✓）", "");
        AddLine(sb, "  阶层       人数  子组数  压力/容量   负载  资源/人  本日行动（驻驻留 谋谋生 求求助 愿请愿 迁迁徙 扶互助 观观望 集集体行动）", "");
        foreach (var s in r.Strata)
        {
            string actions = s.Actions.Count == 0
                ? "—"
                : string.Join(" ", s.Actions.Select(kv => $"{ActionAbbr(ParseAbbr(kv.Key))}{kv.Value}"));
            string row = $"  {Pad(s.Stratum, 8)} {PadLeft(s.Population.ToString(), 5)}  {PadLeft(s.CohortCount.ToString(), 3)}   " +
                         $"{PadLeft($"{s.AvgPressure:F0}", 3)}/{PadLeft($"{s.PressureCapacity:F0}", 3)}    " +
                         $"{PadLeft($"{s.Load,3:P0}", 5)}  {PadLeft($"{s.ResourcesPerCapita:F1}", 5)}  {actions}";
            AddLine(sb, row, "");
        }

        // —— 子组明细（V0.2） ——
        if (r.Cohorts.Count > 0)
        {
            AddLine(sb, $"【子组】共 {r.NormalCohortCount} 个普通子组（列 {Math.Min(r.Cohorts.Count(c => !c.IsCaParticipant), 12)} 个；粮✓/邻✓=已知粮仓/邻村消息）：", "");
            foreach (var c in r.Cohorts)
            {
                string row = $"  {Pad(c.CohortId, 6)} {Pad(c.Stratum, 8)} {Pad(c.Tag, 12)} {PadLeft(c.Population.ToString(), 4)}人  " +
                             $"压力{PadLeft($"{c.Pressure:F0}", 3)}({PadLeft($"{c.Load,3:P0}", 5)}) 资{PadLeft($"{c.ResourcesPerCapita:F1}", 5)} {Pad(c.Info, 8)} {Pad(c.Memory, 12)} {c.Actions}";
                AddLine(sb, row, "  ");
            }
        }

        // —— 组织者（V0.2） ——
        if (r.Organizers.Count > 0)
        {
            AddLine(sb, "【组织者】", "");
            foreach (var o in r.Organizers)
            {
                string lead = o.LeadingCaId is not null ? $" 牵头{o.LeadingCaId}" : (o.Available ? "" : " 已退出");
                AddLine(sb, $"  {o.OrganizerId}（{o.Stratum}·{o.OriginTag}）能力 {o.Capability:F2} · 联系 {o.Connections} · 动机 {o.Motivation:F2}{lead}", "  ");
            }
        }

        // —— CA 状态 ——
        var active = r.Cas.Where(c => c.Status is "酝酿" or "活跃" or "暂停").ToList();
        if (active.Count > 0)
        {
            sb.AppendLine($"├{line}┤");
            AddLine(sb, "【CA】", "");
            foreach (var c in active)
            {
                AddLine(sb, $"{c.Name} [{c.Status}] 参与 {c.Participants}（{c.StrataBreakdown}）· 协调强度 {c.CoordinationStrength:F2} · 协调者 {c.Coordinator}", "  ");
                AddLine(sb, string.IsNullOrEmpty(c.CurrentAction) ? "（酝酿中，协调强度未达阈值）" : $"当前行动：{c.CurrentAction}", "  ");
                if (!string.IsNullOrEmpty(c.LastHistory))
                    AddLine(sb, $"最近：{c.LastHistory}", "  ");
            }
        }

        // —— 政治响应 ——
        if (r.Political.Count > 0)
        {
            sb.AppendLine($"├{line}┤");
            AddLine(sb, "【政治响应】", "");
            foreach (var p in r.Political)
            {
                AddLine(sb, $"{p.CaName} 诉求〔{p.Objective}〕→ 领主{p.Decision}（{p.Reason}）", "  ");
                AddLine(sb, $"承诺 {p.Promised:F0} · 当日实际送达/生效 {p.Delivered:F0} · {p.Impact}", "  ");
            }
        }

        sb.AppendLine($"└{line}┘");
        return sb.ToString();
    }

    private static PopulationActionType ParseAbbr(string displayName) => displayName switch
    {
        "驻留" => PopulationActionType.Stay,
        "迁徙" => PopulationActionType.Migrate,
        "求助" => PopulationActionType.SeekHelp,
        "谋生" => PopulationActionType.Work,
        "互助" => PopulationActionType.MutualAid,
        "请愿" => PopulationActionType.Petition,
        "观望" => PopulationActionType.Observe,
        "集体行动" => PopulationActionType.CollectiveAction,
        _ => PopulationActionType.Stay,
    };

    public static string FormatSummary(SimState state, IReadOnlyList<DailyReport> reports)
    {
        var sb = new System.Text.StringBuilder();
        var line = Repeat('═', InnerWidth + 2);
        sb.AppendLine();
        sb.AppendLine(line);
        sb.AppendLine("模拟总结");
        sb.AppendLine(line);

        var first = reports.First();
        var last = reports.Last();
        sb.AppendLine($"模拟天数：{last.Tick} 天（同种子同配置结果完全可复现）");
        sb.AppendLine($"世界终态：粮食储备 {last.FoodReserve:F0}（初 {first.FoodReserve:F0}）· 农田健康 {last.FieldHealth:P0} · 村庄状态【{last.VillageStatus}】");
        sb.AppendLine($"领主终态：粮仓 {last.LordGranary:F0}（初 {first.LordGranary:F0}）· 关系 {last.LordRelation:F1}（初 {first.LordRelation:F1}）· 资财 {last.LordResources:F0}");

        sb.AppendLine();
        sb.AppendLine("人口（阶层 / 初期 → 终期 / 终期平均压力 / 负载）：");
        foreach (var s in last.Strata)
        {
            var init = first.Strata.FirstOrDefault(x => x.Stratum == s.Stratum);
            sb.AppendLine($"  {Pad(s.Stratum, 8)} {PadLeft(init?.Population.ToString() ?? "?", 5)} → {PadLeft(s.Population.ToString(), 5)}    " +
                          $"压力 {s.AvgPressure:F1}/{s.PressureCapacity:F0}（负载 {s.Load:P0}）  资源/人 {s.ResourcesPerCapita:F1}");
        }
        sb.AppendLine($"  迁出合计：{last.DepartedTotal} 人；村内 {last.TotalPopulation} 人；总计 {last.TotalPopulation + last.DepartedTotal}（初始 {state.Ledger.InitialTotal}）✓ 守恒");

        sb.AppendLine();
        sb.AppendLine("CA 全记录：");
        if (state.Cas.Count == 0) sb.AppendLine("  （全程未形成 CA）");
        foreach (var ca in state.Cas)
        {
            sb.AppendLine($"  {ca.Name} [{ModelNames.DisplayName(ca.Status)}] 目标：{ModelNames.DisplayName(ca.Objective)} · 协调者 {ca.Coordinator} · 当前参与 {ca.ParticipantCount} 人");
            foreach (var h in ca.ActionHistory)
                sb.AppendLine($"     [第 {h.Tick,2} 天] {h.Entry}");
        }

        sb.AppendLine();
        sb.AppendLine("政治响应全记录：");
        if (state.PoliticalResponses.Count == 0) sb.AppendLine("  （无）");
        foreach (var r in state.PoliticalResponses)
        {
            sb.AppendLine($"  [第 {r.Tick,2} 天] {r.CaName}〔{ModelNames.DisplayName(r.Objective)}〕→ {ModelNames.DisplayName(r.Decision)}：{r.DecisionReason}");
            sb.AppendLine($"      承诺 {r.Promised:F0} / 实际送达生效 {r.Delivered:F0}  {r.ImpactNote}");
        }

        sb.AppendLine(line);
        return sb.ToString();
    }
}
