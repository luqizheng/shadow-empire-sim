using System.Collections.Generic;

namespace ShadowEmpire.Sim
{
    public class CausalNode
    {
        public int Id { get; set; }
        public int TickNumber { get; set; }
        public string EventType { get; set; }
        public string Description { get; set; }
        public List<int> CauseIds { get; set; } = new();
        public Dictionary<string, string> StateChanges { get; set; } = new();
    }

    public class WorldHistory
    {
        private readonly List<CausalNode> _nodes = new();
        private int _nextId = 1;

        // ====================================================================
        // ADR-0006 D7 · 投递记录（MessageNode）
        //
        // 「入队即写世界史；在途消息是世界史的一个投影（view），不是独立数据结构。」
        //
        // 为什么不能各存一份队列：若队列是独立的可变状态，则"队列里有什么"
        // 不在世界史里 → 重放到第 N tick 时队列状态无法重建 → 同种子不可复现
        // （破 ADR-0001 D1）+ 公理 5 的因果回溯断裂。
        //
        // append-only 纪律（公理 5 / control-manifest §一）：
        //   本区只有 Record* 写入与 Get* 读取，**不得出现 Update/Delete/Clear/Remove**。
        //   "已投递"不写成 Message 上的可变布尔位（那等于 Update），
        //   而是**追加**一条台账键（_deliveredKeys），使投递本身也是世界史事实。
        // ====================================================================

        private readonly List<Message> _messages = new();
        private readonly HashSet<string> _deliveredKeys = new();

        public CausalNode RecordEvent(
            int tickNumber,
            string eventType,
            string description,
            List<int> causeIds = null,
            Dictionary<string, string> stateChanges = null)
        {
            var node = new CausalNode
            {
                Id = _nextId++,
                TickNumber = tickNumber,
                EventType = eventType,
                Description = description,
                CauseIds = causeIds ?? new List<int>(),
                StateChanges = stateChanges ?? new Dictionary<string, string>(),
            };
            _nodes.Add(node);
            return node;
        }

        public List<CausalNode> GetAllNodes() => new(_nodes);

        public CausalNode GetNode(int id) =>
            _nodes.Find(n => n.Id == id);

        public List<CausalNode> GetNodesByTick(int tick) =>
            _nodes.FindAll(n => n.TickNumber == tick);

        // ====================================================================
        // ADR-0006 D7 · 投递记录读写（append-only）
        // ====================================================================

        /// <summary>
        /// 记录一条新入队的消息（ADR-0006 D1/D7）。入队即入史。
        /// 同 (eventId, listenerId) 重复入队 = 调用方 bug，**报错不静默覆盖**。
        /// </summary>
        public Message RecordMessage(Message message)
        {
            if (message == null) throw new System.ArgumentNullException(nameof(message));
            if (message.ListenerId == null)
                throw new System.ArgumentException(
                    "Message.ListenerId 不得为 null（ADR-0006 D1）", nameof(message));
            if (_messages.Exists(m => m.Key == message.Key))
                throw new System.InvalidOperationException(
                    "重复入队：" + message.Key
                    + "（同一事件对同一 listener 只应有一条 Message，ADR-0006 D1）");
            _messages.Add(message);
            return message;
        }

        /// <summary>全部消息（含已投递）。供给在途投影与 UI 回放。</summary>
        public List<Message> GetAllMessages() => new(_messages);

        /// <summary>
        /// **在途消息投影**（ADR-0006 D7）：
        /// <c>tOccur ≤ tick &lt; tArrive</c> —— "已经发生、但还没送到"。
        ///
        /// 这是"消息在路上"的唯一查询入口（S-D-02「玩家比对手早 87 tick」的取数点）。
        /// 它是**投影**，不持有独立队列状态。
        /// </summary>
        public List<Message> InFlightMessages(int tick)
        {
            var list = new List<Message>();
            for (int i = 0; i < _messages.Count; i++)
            {
                if (_messages[i].IsInFlightAt(tick)) list.Add(_messages[i]);
            }
            return list;
        }

        /// <summary>
        /// 已到期但尚未投递的消息（ADR-0006 D7 + D8 稳定序）：
        /// <c>tArrive ≤ tick</c> 且未在投递台账中。
        ///
        /// 排序 = <c>(tArrive, listenerId 序数, eventId)</c>，
        /// **禁止依赖集合插入序**（ADR-0006 D8 · R-13 教训）。
        /// "listenerId 序数"取字符串序（<see cref="System.StringComparer.Ordinal"/>），
        /// 使顺序与注册顺序无关 —— 新增/删除一个 listener 不改变其余消息的处理次序。
        /// </summary>
        public List<Message> DueMessages(int tick)
        {
            var list = new List<Message>();
            for (int i = 0; i < _messages.Count; i++)
            {
                var m = _messages[i];
                if (m.TArrive <= tick && !_deliveredKeys.Contains(m.Key)) list.Add(m);
            }
            list.Sort(CompareMessageStable);
            return list;
        }

        private static int CompareMessageStable(Message a, Message b)
        {
            if (a.TArrive != b.TArrive) return a.TArrive.CompareTo(b.TArrive);
            int byListener = System.StringComparer.Ordinal.Compare(
                a.ListenerId ?? "", b.ListenerId ?? "");
            if (byListener != 0) return byListener;
            return a.EventId.CompareTo(b.EventId);
        }

        /// <summary>
        /// 追记一条投递台账（append-only）：某消息已在某 tick 交到某 listener 手上。
        /// 与 <see cref="RecordMessage"/> 配对，构成 D7「队列 = 世界史投影」的完整闭环。
        /// </summary>
        public void RecordMessageDelivered(int eventId, string listenerId, int tick)
        {
            if (listenerId == null)
                throw new System.ArgumentException(
                    "listenerId 不得为 null（ADR-0006 D1）", nameof(listenerId));
            _deliveredKeys.Add(eventId + ":" + listenerId);
        }

        /// <summary>投递台账的快照（供复现 / 对账）。</summary>
        public HashSet<string> GetDeliveredMessageKeys() => new(_deliveredKeys);

        public bool IsMessageDelivered(int eventId, string listenerId)
        {
            return _deliveredKeys.Contains(eventId + ":" + (listenerId ?? ""));
        }

        public string FormatCausalChain(int nodeId, int indent = 0)
        {
            var node = GetNode(nodeId);
            if (node == null) return "";

            string prefix = new string(' ', indent * 2);
            var sb = new System.Text.StringBuilder();
            sb.AppendLine($"{prefix}[T{node.TickNumber}] {node.EventType}: {node.Description}");

            foreach (var kvp in node.StateChanges)
            {
                sb.AppendLine($"{prefix}  {kvp.Key}: {kvp.Value}");
            }

            foreach (var causeId in node.CauseIds)
            {
                sb.Append(FormatCausalChain(causeId, indent + 1));
            }

            return sb.ToString();
        }
    }
}
