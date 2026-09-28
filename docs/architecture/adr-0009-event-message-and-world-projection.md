# ADR-0009 · 事件/消息系统 & "在途消息属于世界"

> ⚠️ **本文件已废弃 / 编号冲突**
>
> 原误创建于 `docs/architecture/`，与 `docs/engine/adr-0009-event-message-system.md` 编号冲突。
>
> 本文件涉及的决策**已分别归属到正确的 ADR**：
>
> | 原决策 | 正确 ADR |
> |---|---|
> | D1. `InFlightView` 属于世界 | ADR-0009 D6（[`docs/engine/adr-0009-event-message-system.md`](../engine/adr-0009-event-message-system.md)）+ ADR-0011 |
> | D2. envelope 取消 = 写新事实 | ADR-0009 D5 |
> | D3. 主体记忆 = per-agent 世界派生 | [ADR-0013 · `docs/engine/adr-0013-agent-memory-as-world-derivation.md`](../engine/adr-0013-agent-memory-as-world-derivation.md)（草案） |
>
> 此文件保留仅作为变更留痕（不构成决策）。
> 设计变更的最终文档请参考：
> - [`docs/engine/02-event-message-system.md`](../engine/02-event-message-system.md)
> - [`docs/engine/03-decision-system.md`](../engine/03-decision-system.md)
> - [`docs/engine/04-truth-world-state-system.md`](../engine/04-truth-world-state-system.md)