---
layout: home

hero:
  name: ShadowEmpire.Sim
  text: 引擎教学文档
  tagline: 确定性 · 可重放 · 无渲染 —— 一个把「世界怎么运转」交给你的模拟内核
  image:
    src: /logo.svg
    alt: ShadowEmpire.Sim
  actions:
    - theme: brand
      text: 从第 0 课开始
      link: /tutorial/00-orientation
    - theme: alt
      text: 先跑一个真实 Demo
      link: /case/coalhill
    - theme: alt
      text: 查接缝速查表
      link: /appendix/seams

features:
  - title: 它不是游戏
    details: 没有 UI、没有渲染、没有存档、没有网络、没有音频，也没有 Main。引擎主实现已是 Rust crate（rust/sim）；本教程讲解的 .NET 实现（net8.0 类库，居 verify/）现用于数据推演与数据测试。它只有机制，没有内容——要用它，先学会往七个接缝里填自己的东西。
  - title: 它不认识任何一款游戏
    details: 引擎里没有势力名、人名、地名、历法、数值表。字段叫什么、延迟几天、保真多少，全部由你定义。判据很简单：换一个政治模型完全不同的游戏，引擎应当零改动。
  - title: 它保证同种子同世界
    details: 没有真实时钟，没有 new Random()。所有随机都走按 (seed, 流名) 派生的 SimRNG，所有跨主体遍历都显式排序。同一颗种子重跑一百次，世界逐位相同。
---

<div class="course-intro">

## 这套文档教什么

这是一份**面向调用方开发者**的教程。你读完应该能独立完成三件事：

1. 把引擎装配起来，让一个最小世界跑起来（[第 2 课](/tutorial/02-first-assembly)）；
2. 讲清楚一个事件从「有人起意」到「世界改变」的完整链路（[第 3～6 课](/tutorial/03-event-pipeline)）；
3. 知道哪些事**绝对不能写进引擎**，以及为什么（[第 12 课](/tutorial/12-pitfalls)）。

它不教你游戏设计，也不教你 .NET。它教你**这套内核的心智模型**。

## 怎么用这份教程

::: tip 两条阅读路线
**路线 A · 我要把引擎接进我的游戏**（约 2 小时）
第 0 课 → 第 1 课 → 第 2 课 → 第 9 课（接缝清单）→ [案例精读](/case/coalhill) → [接缝速查表](/appendix/seams)

**路线 B · 我要读引擎源码 / 给引擎加功能**（约 4 小时）
按第 0 → 12 课顺序读完，重点是第 7 课（条件系统）与第 8 课（确定性），最后读 [测试纪律](/tutorial/11-testing)
:::

## 课程地图

### 第一部分 · 建立心智模型

| 课 | 主题 | 你会学到 |
| --- | --- | --- |
| [0](/tutorial/00-orientation) | 这是什么 | 引擎的边界、它拒绝做什么、七条硬约束 |
| [1](/tutorial/01-mental-model) | 三大系统与六阶段循环 | 事件/消息、世界状态、决策三者如何切分职责 |
| [2](/tutorial/02-first-assembly) | 第一次装配 | 写出第一个能跑起来的调用方程序 |

### 第二部分 · 逐层拆解

| 课 | 主题 | 你会学到 |
| --- | --- | --- |
| [3](/tutorial/03-event-pipeline) | 事件三段管道 | 决议 → 计划态 → 已发生，以及取消为什么是常态 |
| [4](/tutorial/04-message-perception) | 消息与感知 | 在途队列为什么是世界史的投影；保真度如何让故事走形 |
| [5](/tutorial/05-world-state) | 世界状态与因果链 | append-only 事实流、因果指针、朝会冻结 |
| [6](/tutorial/06-decision) | 决策层 | IAgent / IAiDriver / 内置 AI，以及 LLM 为什么在引擎之外 |
| [7](/tutorial/07-conditions) | 条件系统 | ICondition、WorldContext、以及那条不能破的扩展性红线 |

### 第三部分 · 用好它

| 课 | 主题 | 你会学到 |
| --- | --- | --- |
| [8](/tutorial/08-determinism) | 确定性 | tick、分域随机流、稳定排序——可复现性的全部依据 |
| [9](/tutorial/09-seams-checklist) | 接缝清单 | 你必须实现什么，引擎因此换人时改哪一行 |
| [10](/tutorial/10-extend) | 动手扩展 | 加一条自己的条件、加一种事件原型、接上 LLM |
| [11](/tutorial/11-testing) | 测试纪律 | 为什么引擎测试绝不能读数据文件 |
| [12](/tutorial/12-pitfalls) | 陷阱清单 | 从真实代码里挖出来的坑 |

## 一个 40 秒的直觉

::: details 先看懂它在干嘛，再看细节
假设你做了一个政治模拟：1644 年，某件事发生了。

**引擎负责的**只有机制——

- 有个人决定做一件事 → 记成**决议**；
- 决议被安排在第 7 天发生 → 记成**计划态**，这期间它可以被撤销、被推翻；
- 第 7 天到了，它真的发生了 → 记成**已发生事件**，从此不可修改；
- 事件发生的那一刻，引擎为每个「可能听见的人」各生成一份**消息副本**；
- 消息按渠道各有延迟与保真度，在各自的到达 tick 送到对方手上；
- 对方收到消息（可能走样了），据此决定下一步。

**引擎不负责的**是所有「像什么」的部分——谁会听见、用什么渠道、延迟几天、听来的版本信几分、听完做什么。

这些全部由你注入。引擎只保证：**同样的输入 + 同样的种子 = 逐位相同的输出**。
:::

## 相关文档

::: info 这份教程不替代什么
- [`CLAUDE.md`](https://github.com/) —— 编码标准与改代码前的检查清单（仓库根目录）
- [`docs/engine/`](https://github.com/) —— 引擎开发参考文档：架构分层、接缝契约、ADR
- [`verify/ShadowEmpire.Demo.CoalHill/README.md`](https://github.com/) —— 可运行 Demo 的说明

引擎主实现现为 Rust（`rust/sim`）；本教程围绕 .NET 镜像实现（`verify/ShadowEmpire.Sim`，用于数据推演与数据测试）讲解心智模型。
**本教程与代码冲突时，以 `ShadowEmpire.Sim/*.cs` 为准。**
:::

</div>

<style>
.course-intro {
  max-width: 1152px;
  margin: 0 auto;
  padding: 32px 24px 96px;
}
.course-intro h2 {
  margin: 48px 0 16px;
  padding-top: 24px;
  border-top: 1px solid var(--vp-c-divider);
  font-size: 24px;
  font-weight: 600;
}
</style>
