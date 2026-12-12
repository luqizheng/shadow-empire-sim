# 组织者与 CA 形成机制说明 — V0.2

对应任务书 §五、§六、§七、§九.1。实现：`Model/Organizer.cs`、`Phases/CaPhase.cs`
（Emergence / TryFormCa / ContactAndJoin / ProcessExistingCa）。

## 1. 废除阶层资格（§五、§九.1）

V0.1 的 `StratumConfig.CanCoordinate` 已**删除**（配置、代码、测试三处均不复存在，
`OrganizerTests.Organizer_Capability_Is_Stratum_Independent` 钉死）。
组织者能力与阶层身份是两回事：贫农、普通农民、富农都可能产生组织者。

## 2. 组织者（聚合候选，不逐人模拟）

| 字段 | 含义 |
|---|---|
| OrganizerId / RegionId / SocialStratum / SourceCohortId / OriginTag | 出处（组织者始终带着来源子组，不代表整个阶层） |
| CoordinationCapability | 协调能力，产生时在配置区间 [capabilityMin, capabilityMax] 确定性抽样——**与阶层无关** |
| SocialConnections | 社会联系 = 基数 + 挫败感加成（决定每 Tick 可联络子组数） |
| KnownInformation | Granary/NeighborKnown（随传播更新） |
| Motivation | 动机 [0,1]：由真实动因点燃（挫败感加成），闲置衰减，低于下限退出 |
| Availability | 同一时刻只牵头一个 CA |

## 3. 组织者产生（§5.2：明确来源与因果，不随机造能人）

两条途径（`config.organizer`）：

1. **初始组织者**：明确配置（本剧本：普通农民·Plain，能力 0.80，联系 7，消息灵通）——
   表达"村中素有威望者"；
2. **涌现**（`CaPhase.Emergence`）：子组有真实动因——**挫败感 ≥ emergenceFrustrationThreshold**
   ——时按挫败降序扫描产生。约束：
   - 每 Tick 全村 ≤ 1 名（EmergencePerTickCap）、每阶层冷却 4 天、
     每阶层同时活跃 ≤ 1 名（MaxActivePerStratum）——防组织者通胀；
   - 能力与阶层无关地抽样；联系数与动机由动因（挫败感）决定；
   - **不得规定贫农不能成为组织者**——涌现逻辑对任何阶层一致
     （测试 `T08`：全贫农村涌现贫农组织者并牵头 CA；`T09`：主剧本组织者来自 ≥2 个阶层）。

## 4. CA 形成七步（§六）

`CaPhase.TryFormCa` 逐步判定，任何一步不满足就只留观察记录、绝不形成：

| 步 | 判定 | 实现 |
|---|---|---|
| ① 共同诉求 | 同一 Tick 围绕同一目标选择请愿/集体行动的子组池非空 | `TickIntents`（按子组记录） |
| ② 信息 | 参与**子组**已获得对应信息（救济→知粮仓；迁徙→知邻村） | `ObjectiveGateInformed`（按子组，非全村） |
| ③ 组织者发起 | 存在可用、能力 ≥ 牵头门槛、动机达标、信息对口的组织者 | `PickLeader`（按能力降序稳定排序） |
| ④ 参与意愿 | 知情**且有真实动员动因**（子组挫败 ≥1 或带征怨气）的池 ≥ minParticipants | 法定人数按过滤后池判定——任何原始意向总和都不算数 |
| ⑤ 实际联络 | 组织者逐子组建立联系（每 Tick ≤ min(contactPerTick, SocialConnections) 个，按意向人数降序），联络记录在 CA 史与结构事件 | `ContactAndJoin` / `FormCa` |
| ⑥ 协调条件 | 协调强度达标（酝酿期逐 Tick 累积，速率 × (0.5 + 组织者能力)——组织者能力现实地决定协调效率） | `ProcessExistingCa` |
| ⑦ 正式形成 | Forming → Active → 发起行动 | `BeginAction` |

**不得形成的情形**（§六负面清单，全部有测试或剧本钉住）：

- 压力超阈值 → 压力不在任何判据里（测试 `High_Pressure_Alone_Still_Forms_No_CA`）；
- 同属贫农 / 同属一个村庄 → 阶层与地区不在判据里；
- 同时选择了请愿 → 法定人数按"知情+有动因"过滤池判定，仅"同时请愿"不够；
- 同时经历洪水 → 洪水只改世界状态，从不写任何意向；
- **无组织者** → `T10`（关闭涌现+无初始组织者：几十人共同意向也不成 CA）。

## 5. 多目标与意向分化（§七）

同一阶层的不同子组按自身状态选择不同目标（贫农：救济/迁徙折返/谋生/观望各有其人）；
不同目标的人数分别入池（`TickIntents` 按 objective 分桶）；**只有共同目标与协调关系
真实成立才并成同一个 CA**——测试 `T12`（两目标同日成立两 CA，组织者各自牵头、参与者不混）。

跨阶层共同参与（§6.1）：参与子组保留原阶层与来源 CohortId；主剧本减税 CA
构成"普通农民 54 + 富农 13"（峰值快照见 `CollectiveActor.PeakStrata`）。

## 6. 生命周期与进出（§6.2）

Forming / Active / Paused / Completed / Dissolved 全支持；参与者可加入（组织者联络）、
退出（按领主决定与 CA 势头的概率抽样）、改变诉求（子组下一 Tick 重新选择）、
返回原子组（`ReturnMembers` 按谱系解析回来源子组线，`T13`）、实际迁出
（集体迁徙 CA 结算）。

**解散不导致参与者消失**：Complete/Dissolve 前全员回归来源子组（校验器断言
终态 CA 子组计数为 0 且四级账目闭合）。

## 7. 主剧本（种子 42）中的实际表现

| 组织者 | 来源 | 能力 | 结局 |
|---|---|---|---|
| O-01 | 初始（普通农民·Plain） | 0.80 | 牵头 CA-1 救济请愿（峰值 214 = 普 150 + 贫 62 + 富 2）→ 第 8 天领主全额接受 437 → 第 29 天完成 |
| O-02 | 涌现（**贫农**·Plain·折返，第 3 天） | 0.70 | 涌现后待命（CA-1 的普通农民组织者先一步联络到位） |
| O-03 | 涌现（富农·Plain·知领主·知邻村·折返） | 0.77 | 牵头 CA-2 减税（峰值 82 = 普 66 + 富 16）→ 第 14 天延期 → 第 16 天部分接受退还 275 → 第 17 天完成 |
| O-04/O-05 | 后期涌现（贫农/普通农民） | 0.70/0.80 | 待命或动机衰减退出 |

组织者构成跨种子稳定为"富 1-2、普 1-3、贫 2-3"（见 SENSITIVITY.md 基线带）。
