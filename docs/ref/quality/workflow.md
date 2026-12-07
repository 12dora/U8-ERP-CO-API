---
title: 审批流
summary: 来料、产品检验单和来料、产品不良品处理单的审批：查询状态、历史、待办，提交和审批动作。
types: qm_incoming_check, qm_product_check, qm_incoming_reject, qm_product_reject
---

只接入四种质量单据：来料检验单（`qm_incoming_check`，QM03）、产品检验单（`qm_product_check`，QM04）、来料不良品处理单（`qm_incoming_reject`，QM05）、产品不良品处理单（`qm_product_reject`，QM06）。其他类型 `400` 该单据类型未接入审批流。其他检验单、其他报检单没有审批流（`IsWfControlled` 恒为 0），也返回 400。

审批流本身（节点、审批人、条件分支）在 U8 里配置，接口只按 U8 的规则推进。受审批流控制的检验单不能用 `vouchers/verify` 审核；不良品处理单受控时同样走本页路由。单据见 [检验单](check.md)、[不良品处理单](reject.md)。

| 路由 | 请求 | 作用 |
| --- | --- | --- |
| `workflow/state` | `type`、`id` | [审批状态](#state) |
| `workflow/history` | `type`、`id` | [审批历史](#history) |
| `workflow/tasks` | 可选 `type` | [待办](#tasks) |
| `workflow/submit` | `type`、`id` | [提交](#submit)，不能带 `opinion` |
| `workflow/withdraw` | `type`、`id` | [撤销提交](#withdraw)，不能带 `opinion` |
| `workflow/approve` | `type`、`id`，可选 `opinion` | [同意](#approve) |
| `workflow/disagree` | `type`、`id`、`opinion` 必填 | [不同意并继续](#disagree) |
| `workflow/return` | `type`、`id`、`opinion` 必填 | [退回提交人](#return) |
| `workflow/abandon` | `type`、`id`，可选 `opinion` | [弃审](#abandon) |
| `workflow/resubmit` | `type`、`id` | [退回后重新提交](#resubmit) |

`opinion` 最长 500 字，不写审计。动作类路由支持[预演](../../guide/writes.md#dry-run)和[幂等键](../../guide/writes.md#idempotency)。

## wf 对象 {#wf}

`wf` 是 `workflow/state` 的响应，也出现在 `vouchers/load` 和各审批动作的响应里。

| 字段 | 说明 |
| --- | --- |
| `controlled` | 是否受审批流控制 |
| `status` | `not_submitted` 未提交、`in_approval` 审批中、`approved` 已通过、`not_approved` 不通过、`returned` 已退回、`not_controlled` 未启用审批流 |
| `verify_state`、`verify_state_new` | 表头 `IVERIFYSTATE`、`iVerifyStateNew`（0 未提交，1 审批中，2 已通过，−1 不通过） |
| `return_count` | 退回次数 |
| `current_auditor`、`verifier`、`verified_at` | 当前审核人姓名、终审人、终审日期 |
| `instance` | 流程实例 `{piid, running, started_by, started_at}`，未提交或已撤销时为空 |
| `pending` | 待办 `[{task_id, activity_id, person, operator, task_type, node_name, mobile}]`；`task_type` 1 审批、4 弃审后重审、5 退回后重提 |
| `pending[].node_name`、`mobile` | 节点显示名，和该节点是否推送 U8 移动审批（流程定义里该活动带「移动审批」延时任务）。取自实例所跑版本的已发布定义，该版本的定义读不到时按当前发布的定义；定义里找不到该节点时 `node_name` 省略（响应不带 null 字段）、`mobile` 为 false |

## 响应形状 {#responses}

| 路由 | 响应 |
| --- | --- |
| `history` | `{"ok":true,"type","id","code","history":[…]}`。每项 `action`（U8 动作编号）、`action_name`（`submit`、`agree`、`disagree`、`reject`、`withdraw`、`return`、`abandon`、`resubmit`，其他为 `other`）、`task`、`opinion`、`person`、`operator`、`name`、`at` |
| `tasks` | `{"ok":true,"operator","person","tasks":[…],"other_count"}`。每项 `task_id`、`type`、`biz`（U8 业务对象，如 `QM04`）、`id`、`code`、`task_type`、`activity_id`、`from`（上一处理人）、`created_at`（待办到达时间）、`title`（待办标题，即 U8 消息中心显示的那一句）、`piid`（同 `wf.instance.piid`）、`node_name`、`mobile`（同 `wf.pending`）。`other_count` 是业务对象无法映射到已知类型的待办条数。操作员没有关联人员时返回空列表 |
| 审批动作 | `{"ok":true,"type","id","code","action","u8_message","wf"}`，`wf` 是动作之后重新读到的状态。接口清理了本次审批留下的 U8 孤儿任务行时多一个 `orphan_tasks_cleaned`（行数，只在大于 0 时出现） |

## 错误 {#errors}

通用错误见 [错误码](../../guide/errors.md)。审批相关：

| 状态与代码 | 含义 |
| --- | --- |
| `409 workflow_disabled` | 单据未启用审批流 |
| `409 already_submitted` | 已经提交 |
| `409 not_submitted` | 未提交或没有在途实例 |
| `409 not_current_approver` | 当前操作员不是待办人；操作员未关联人员时 `message` 为「操作员未关联人员」 |
| `504 outcome_unknown` | U8 的审批服务自行提交，返回成功（或调用异常）后在新连接上回读审批状态，既不是目标状态也不是原状态。先用 [`workflow/state`](#state) 核对，不要直接重试 |

回读仍是原状态且调用异常时，按 U8 拒绝 `409` 处理。

## 对接待办系统 {#integration}

给即时通讯或待办系统建待办：订阅事件服务的 `workflow` 事件（见 [事件](../../events.md)）得知哪张单据的审批状态或当前审核人变了，再用 `workflow/state` 的 `pending`（每个待办人的 `person`、`operator`、`task_id`）决定给谁建、撤哪条。某个操作员自己的待办清单用 [`workflow/tasks`](#tasks)。

审批引擎会尝试向 U8 移动端推送消息：缺省拦下；桥配置 `config.json` 设 `"mobilePush": true` 后照常推送（见 [配置](../../configuration.md)）。这个开关只管经本接口审批时是否推送，与待办上的 `mobile`（节点在 U8 里是否配了移动审批）无关。

## 查询审批状态 {#state}

查询审批状态：是否受控、当前节点和待办。

```op
POST workflow/state
type: qm_incoming_check, qm_product_check, qm_incoming_reject, qm_product_reject
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "qm_incoming_check", "id": 1000123}
```

```json 响应
{"ok": true, "type": "qm_incoming_check", "id": 1000123, "code": "0000000123",
 "wf": {"controlled": true, "status": "in_approval", "verify_state": 1, "verify_state_new": 1, "return_count": 0,
        "current_auditor": "审批人甲",
        "instance": {"piid": "9F1C…", "running": true, "started_by": "op001", "started_at": "2026-01-16 09:30:00"},
        "pending": [{"task_id": "1000901", "activity_id": "A2", "person": "P001", "operator": "op002", "task_type": 1, "node_name": "质检主管", "mobile": false}]}}
```

- 响应 `wf` 见 [wf 对象](#wf)。

## 查询审批历史 {#history}

按时间返回审批记录。

```op
POST workflow/history
type: qm_incoming_check, qm_product_check, qm_incoming_reject, qm_product_reject
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "qm_incoming_check", "id": 1000123}
```

```json 响应
{"ok": true, "type": "qm_incoming_check", "id": 1000123, "code": "0000000123",
 "history": [{"action": 1, "action_name": "submit", "task": "1000900", "opinion": "", "person": "P001", "operator": "op001", "name": "操作员甲", "at": "2026-01-16 09:30:00"}]}
```

## 查询待办 {#tasks}

返回当前操作员的待办。`type` 可省略；给出时必须是已接入的四种类型，否则在登录前 `400`。

```op
POST workflow/tasks
type: qm_incoming_check, qm_product_check, qm_incoming_reject, qm_product_reject
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op002", "password": "…", "type": "qm_incoming_check"}
```

```json 响应
{"ok": true, "operator": "op002", "person": "P002",
 "tasks": [{"task_id": "1000901", "type": "qm_incoming_check", "biz": "QM03", "id": 1000123, "code": "0000000123", "task_type": 1,
            "activity_id": "A2", "from": "op001", "created_at": "2026-01-16 09:30:00", "title": "请审批来料检验单 0000000123",
            "piid": "9F1C…", "node_name": "质检主管", "mobile": false}],
 "other_count": 0}
```

## 提交审批 {#submit}

把质量单据提交到审批流。不能带 `opinion`。

```op
POST workflow/submit
type: qm_incoming_check, qm_product_check, qm_incoming_reject, qm_product_reject
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "qm_incoming_check", "id": 1000123}
```

```json 响应
{"ok": true, "type": "qm_incoming_check", "id": 1000123, "code": "0000000123", "action": "submit", "u8_message": "",
 "wf": {"controlled": true, "status": "in_approval", "verify_state": 1, "verify_state_new": 1}}
```

- 单据须受审批流控制（否则 `409 workflow_disabled`）且未提交（否则 `409 already_submitted`）。新生成的检验单、不良品处理单未提交审批，生成后用本路由提交。

## 撤销提交 {#withdraw}

撤回尚未审完的提交。不能带 `opinion`。

```op
POST workflow/withdraw
type: qm_incoming_check, qm_product_check, qm_incoming_reject, qm_product_reject
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "qm_incoming_check", "id": 1000123}
```

```json 响应
{"ok": true, "type": "qm_incoming_check", "id": 1000123, "code": "0000000123", "action": "withdraw", "u8_message": "",
 "wf": {"controlled": true, "status": "not_submitted", "verify_state": 0, "verify_state_new": 0}}
```

- 未提交或没有在途实例 `409 not_submitted`。

## 同意 {#approve}

审批同意。`opinion` 可省略，最长 500 字。

```op
POST workflow/approve
type: qm_incoming_check, qm_product_check, qm_incoming_reject, qm_product_reject
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op002", "password": "…", "type": "qm_incoming_check", "id": 1000123, "opinion": "同意"}
```

```json 响应
{"ok": true, "type": "qm_incoming_check", "id": 1000123, "code": "0000000123", "action": "approve", "u8_message": "",
 "wf": {"controlled": true, "status": "approved", "verify_state": 2, "verify_state_new": 2, "verifier": "op002", "verified_at": "2026-01-16"}}
```

- 当前操作员不是待办人 `409 not_current_approver`。

## 不同意并继续 {#disagree}

不同意，并继续往后流转。`opinion` 必填，最长 500 字。

```op
POST workflow/disagree
type: qm_incoming_check, qm_product_check, qm_incoming_reject, qm_product_reject
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op002", "password": "…", "type": "qm_incoming_check", "id": 1000123, "opinion": "数据需复核"}
```

```json 响应
{"ok": true, "type": "qm_incoming_check", "id": 1000123, "code": "0000000123", "action": "disagree", "u8_message": "",
 "wf": {"controlled": true, "status": "in_approval", "verify_state": 1, "verify_state_new": 1}}
```

- 在末节点不同意时，流程以「不通过」结束（`status` 为 `not_approved`）。

## 退回提交人 {#return}

把单据退回提交人。`opinion` 必填，最长 500 字。

```op
POST workflow/return
type: qm_incoming_check, qm_product_check, qm_incoming_reject, qm_product_reject
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op002", "password": "…", "type": "qm_incoming_check", "id": 1000123, "opinion": "请补充检验值"}
```

```json 响应
{"ok": true, "type": "qm_incoming_check", "id": 1000123, "code": "0000000123", "action": "return", "u8_message": "",
 "wf": {"controlled": true, "status": "returned", "verify_state": 0, "verify_state_new": 0, "return_count": 1,
        "pending": [{"task_id": "1000902", "activity_id": "A1", "person": "P001", "operator": "op001", "task_type": 5}]}}
```

- 退回后提交人可在[审批中修改](check.md#update-in-workflow)单据，再用 [`workflow/resubmit`](#resubmit) 重新提交。

## 弃审 {#abandon}

撤回本人上一次同意，终审后也可。`opinion` 可省略，最长 500 字。

```op
POST workflow/abandon
type: qm_incoming_check, qm_product_check, qm_incoming_reject, qm_product_reject
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op002", "password": "…", "type": "qm_incoming_check", "id": 1000123}
```

```json 响应
{"ok": true, "type": "qm_incoming_check", "id": 1000123, "code": "0000000123", "action": "abandon", "u8_message": "",
 "wf": {"controlled": true, "status": "in_approval", "verify_state": 1, "verify_state_new": 1,
        "pending": [{"task_id": "1000903", "activity_id": "A2", "person": "P002", "operator": "op002", "task_type": 4}]}}
```

- 弃审后待办的 `task_type` 为 4（弃审后重审）。

## 退回后重新提交 {#resubmit}

退回提交人之后重新提交。不能带 `opinion`。

```op
POST workflow/resubmit
type: qm_incoming_check, qm_product_check, qm_incoming_reject, qm_product_reject
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "qm_incoming_check", "id": 1000123}
```

```json 响应
{"ok": true, "type": "qm_incoming_check", "id": 1000123, "code": "0000000123", "action": "resubmit", "u8_message": "",
 "wf": {"controlled": true, "status": "in_approval", "verify_state": 1, "verify_state_new": 1}}
```

- 退回后待重新提交的待办 `task_type` 为 5；当前操作员不是待办人 `409 not_current_approver`。

<details markdown="1"><summary>U8 实现</summary>

- 审批动作经 U8 的审批服务，U8 自行提交，不在桥的事务里。返回成功（或调用异常）后桥在新连接上回读审批状态；既不是目标状态也不是原状态时 `504 outcome_unknown`。
- 回读仍是原状态且调用异常时按 U8 拒绝 `409` 返回。
- 桥清理本次审批留下的 U8 孤儿任务行，数量在响应 `orphan_tasks_cleaned`。
- `pending[].node_name`、`mobile` 取自实例所跑版本的已发布流程定义。
- 审批引擎向 U8 移动端的推送缺省被拦下，`mobilePush` 开关在桥的 `config.json`。

</details>
