using System.Collections.Generic;
using System.Text;
using ShadowEmpire.Sim;

namespace ShadowEmpire.Sim
{
    /// <summary>
    /// 事件格式化接缝（**引擎侧展示职责的抽出**）。
    ///
    /// <para>
    /// <b>2026-XX 抽象清理</b>：
    /// </para>
    /// <list type="bullet">
    ///   <item>删除 <c>RetractionChanges</c> 方法 —— 引擎不持有 target 撤回判定（已下沉调用方层）</item>
    ///   <item><c>BuildEvidenceChanges</c> 移除 retraction / progress 字段（无对应数据）</item>
    /// </list>
    ///
    /// <para>
    /// <b>零侵入</b>：<see cref="DefaultEventFormatter"/> 与旧实现字节级等价（针对保留字段）。
    /// </para>
    /// </summary>
    public interface IEventFormatter
    {
        string DescribeResolution(Resolution r);
        string DescribeOccurred(OccurredEvent e);
        Dictionary<string, string> BuildOccurredChanges(OccurredEvent e);
        Dictionary<string, string> BuildEvidenceChanges(PendingOccurrence p);
    }

    /// <summary>
    /// <see cref="IEventFormatter"/> 的引擎兜底实现。
    /// </summary>
    public sealed class DefaultEventFormatter : IEventFormatter
    {
        public string DescribeResolution(Resolution r)
        {
            var sb = new StringBuilder();
            sb.Append("决议#").Append(r.Id);
            sb.Append(" [").Append(r.Outcome).Append(']');
            if (r.Initiator != null) sb.Append(" 发起=").Append(r.Initiator.Id ?? "<null>");
            sb.Append(" 决议=T").Append(r.ResolvedTick);
            sb.Append(" 预定=T").Append(r.ScheduledTick);
            if (r.Targets != null && r.Targets.Count > 0)
            {
                sb.Append(" 目标=[");
                for (int i = 0; i < r.Targets.Count; i++)
                {
                    if (i > 0) sb.Append(", ");
                    sb.Append(r.Targets[i]?.Id ?? "<null>");
                }
                sb.Append(']');
            }
            return sb.ToString();
        }

        public string DescribeOccurred(OccurredEvent e)
        {
            var sb = new StringBuilder();
            sb.Append("事件#").Append(e.Id);
            sb.Append(" [").Append(e.EventType).Append(']');
            if (e.Initiator != null) sb.Append(" 发起=").Append(e.Initiator.Id ?? "<null>");
            sb.Append(" 发生=T").Append(e.TOccur);
            sb.Append(" (决议=T").Append(e.ResolvedTick).Append(')');
            if (e.Targets != null && e.Targets.Count > 0)
            {
                sb.Append(" 目标=[");
                for (int i = 0; i < e.Targets.Count; i++)
                {
                    if (i > 0) sb.Append(", ");
                    sb.Append(e.Targets[i]?.Id ?? "<null>");
                }
                sb.Append(']');
            }
            return sb.ToString();
        }

        public Dictionary<string, string> BuildOccurredChanges(OccurredEvent e)
        {
            var d = new Dictionary<string, string>();
            d["tOccur"] = e.TOccur.ToString();
            d["resolvedTick"] = e.ResolvedTick.ToString();
            d["leadTime"] = (e.TOccur - e.ResolvedTick).ToString();
            if (e.Initiator != null) d["initiator"] = e.Initiator.Id ?? "";
            d["targetCount"] = (e.Targets == null ? 0 : e.Targets.Count).ToString();
            return d;
        }

        public Dictionary<string, string> BuildEvidenceChanges(PendingOccurrence p)
        {
            var d = new Dictionary<string, string>();
            d["closedBy"] = p.ClosedBy ?? "";
            if (p.Evidence != null)
            {
                d["evidence.conditionId"] = p.Evidence.ConditionId ?? "";
                d["evidence.expected"] = p.Evidence.Expected ?? "";
                d["evidence.actual"] = p.Evidence.Actual ?? "";
            }
            return d;
        }
    }
}