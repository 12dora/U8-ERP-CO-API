---
title: 不良品处理单
summary: 来料和产品不良品处理单：对检验单中的不良数量逐项登记处理方式，可再参照入库。
types: qm_incoming_reject, qm_product_reject
---

不良品处理单是质量单据的第三环：[报检单](inspect.md) → [检验单](check.md) → 不良品处理单。来料不良品处理单（QM05）参照来料检验单，产品不良品处理单（QM06）参照产品检验单，只能[参照生单](#generate)，不能无来源新增。

一张检验单只能生成一张处理单，每行登记一种处理方式和数量，各行数量之和等于检验单的不良数量。处理流程为降级、让步接收、升级的行可再参照处理单入库：[采购入库](../stock/purchase-in.md#generate)、[产成品入库](../stock/product-in.md#generate)。

不受审批流控制的处理单用[审核与弃审](#verify)；受控的（`IsWfControlled=1`）走 [审批流](workflow.md)。

## 读取 {#load}

读取一张不良品处理单。通用规则见 [读取](../../guide/vouchers.md#load)。

```op
POST vouchers/load
type: qm_incoming_reject, qm_product_reject
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "qm_product_reject", "id": 1000123}
```

```json 响应
{"ok": true, "type": "qm_product_reject", "id": 1000123, "code": "0000000123",
 "head": {"CHECKID": "1000321", "FSUMQUANTITY": "3"},
 "lines": [{"AUTOID": "1000501", "FQUANTITY": "3", "CSCRAPDISCODE": "Sys01", "CREASONCODE": "01"}],
 "state": {"verified": false, "verifier": "", "verified_at": ""},
 "wf": {"controlled": false, "status": "not_controlled", "verify_state": 0, "verify_state_new": 0}}
```

- 响应另有 `wf`：审批状态，结构见 [`wf` 对象](workflow.md#wf)。
- 账套建有扩展自定义项时另带表头 `chdefineN`、表体 `cbdefineN`（`<表>_extradefine`，键名小写；没有行时不带）。

## 列表 {#list}

按条件列出不良品处理单。通用规则见 [列表](../../guide/vouchers.md#list)。

```op
POST vouchers/list
type: qm_incoming_reject, qm_product_reject
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "qm_incoming_reject", "limit": 20}
```

```json 响应
{"ok": true, "items": [{"id": 1000123, "code": "0000000123", "ufts": "10597059"}], "next": null, "watermark": "10597060"}
```

## 修改 {#update}

修改未审核处理单的表头，并按 `op` 增删改处理行。`head`、`lines` 至少一个非空。

```op
POST vouchers/update
type: qm_incoming_reject, qm_product_reject
```

<!-- fields update qm_incoming_reject -->

两种处理单的可写字段相同。

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "qm_product_reject", "id": 1000123,
 "head": {"chDefine15": "文本A"},
 "lines": [
   {"op": "update", "line_id": 1000501, "quantity": 1},
   {"op": "add", "quantity": 2, "cScrapDisCode": "Sys03", "cReasonCode": "01", "cDimInvCode": "I0002"}
 ]}
```

```json 响应
{"ok": true, "type": "qm_product_reject", "id": 1000123, "code": "0000000123", "state": {"verified": false, "verifier": "", "verified_at": ""},
 "lines": 2, "source_type": "qm_product_check", "source_id": 1000321, "wf": {"controlled": false, "verify_state_new": 0}}
```

`lines` 是修改后的表体行数，`source_id` 是检验单 `ID`。

| 位置 | 字段 | 说明 |
| --- | --- | --- |
| 行 `add` | `quantity`、`cscrapdiscode`、`creasoncode` | 必填，不能带 `line_id` |
| 行 `add` | `cdiminvcode`、`fdimquantity`、`cbwhcode` | 可选。新给的 `cdiminvcode`（按存货）、`cbwhcode`（按仓库）须在操作员的数据权限内，否则 403 |
| 行 `update` | `line_id`（表体 `AUTOID`）和上述字段至少一个 | 只改送了的字段 |
| 行 `delete` | `line_id` | 只有 `op` 和 `line_id` |

表头 `chdefine11`–`chdefine16` 须是本账套已有的扩展自定义项列，没有 400 `head.chdefineN`。`line_id` 不能重复，不在单据上 400。检验单、存货、来源字段（`checkid`、`source_line_id`、`cinvcode` 等）一律 400「不能设置字段」。

改完的整单按生单规则核对（400，`field` 为对应的 `lines.<i>.*` 或 `lines`）：

- 处理方式、不良原因（质量管理类）、处理后存货、仓库按档案核对。
- 处理流程 2（降级、让步接收、升级）须有 `cdiminvcode`，`fdimquantity` 大于 0；缺省：新增行、改了数量或刚改成降级的行取本行数量，其余保留原值。改成其他处理方式时处理后存货与数量随之清除，此时再送 `cdiminvcode` / `fdimquantity` 400。
- 不良原因加处理方式不能重复（U8「不能出现相同的'不良品原因'和'不良品处理方式'的处理」）；至少保留一行。
- 改后行数不超过桥 `maxLines`；单据原有行数已超过时不能再增加。超过 2000 行的单据 409 `state_mismatch`。
- 各行数量之和须等于本处理单的待处理不良品数量（U8 生单时写入；合并检验时是所属合并明细的不良数量）。

状态：

| 情形 | 错误 |
| --- | --- |
| 受审批流控制且已提交或已审核（或 `iVerifyStateNew` 不为 0） | `409 workflow_enabled` |
| 已审核 | `409 state_mismatch` 单据已审核，不能修改；先[弃审](#verify)，接口不自动弃审 |
| 有下游（出入库、报废、到货、报检、领料申请引用，同[删除](#delete)） | `409 state_mismatch` 已被下游单据引用，不能修改 |
| 表体已处理（`BFLAG`）或已有返工数量 | `409 state_mismatch` 不良品已处理（已入库或已返工），不能修改 |

通用规则见 [修改](../../guide/vouchers.md#update)。

## 删除 {#delete}

删除一张未审核、未提交审批、没有下游的处理单。通用规则见 [删除](../../guide/vouchers.md#delete)。

```op
POST vouchers/delete
type: qm_incoming_reject, qm_product_reject
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "qm_incoming_reject", "id": 1000123}
```

```json 响应
{"ok": true, "type": "qm_incoming_reject", "id": 1000123, "deleted": true}
```

| 情形 | 错误 |
| --- | --- |
| 已审核、已提交审批（`iVerifyStateNew` 非 0） | `409 state_mismatch` |
| 表体行已被出入库单、报废单、到货单、报检单行引用；有报检单指向它；领料申请单行写着它的单号 | `409 state_mismatch` 已被下游单据引用，不能删除 |
| 表体已处理（`BFLAG=1`）或已有返工数量 | `409 state_mismatch` 不良品已处理（已入库或已返工），不能删除 |

- U8 删除后回退检验单的「已生成处理单」标记（合并检验的处理单回退所属合并明细的），此后可重新参照该检验单生单。
- 删除由 U8 自行提交，调用异常且回读不清 `504 outcome_unknown`：先[读取](#load)核对再决定是否重发。表头已删但表体或标记未回退同样 `504 outcome_unknown`，需在 U8 中核对。

## 审核与弃审 {#verify}

审核或弃审不受审批流控制的处理单；受控的走 [审批流](workflow.md)。

```op
POST vouchers/verify
type: qm_incoming_reject, qm_product_reject
action: verify, unverify
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "qm_incoming_reject", "id": 1000123, "action": "verify"}
```

```json 响应
{"ok": true, "type": "qm_incoming_reject", "id": 1000123, "action": "verify", "verified_by": "op001", "verified_at": "2026-01-16"}
```

| 情形 | 错误 |
| --- | --- |
| 受审批流控制（`IsWfControlled=1`）或已提交审批（`iVerifyStateNew` 非 0） | `409 workflow_enabled`，请用 `workflow/*` |
| 审核时已审核；弃审时未审核或有下游（同删除的下游判断） | `409 state_mismatch` |
| U8 拒绝 | `409 u8_rejected`（`ErrBag` 原文） |
| U8 报单据不存在或没有数据权限 | `404` |
| 回读审核人失败，或调用异常且状态未到 | `504 outcome_unknown` |

- 响应另有顶层 `verified_by`、`verified_at`（弃审后为空串）。
- `dry_run` 只做校验。通用规则见 [审核](../../guide/vouchers.md#verify)。

## 参照生单 {#generate}

参照已审核的检验单生成处理单，每行一种处理方式。合并检验的检验单按合并明细逐条生成，每条明细一张处理单。

```op
POST vouchers/generate
type: qm_incoming_reject, qm_product_reject
```

<!-- params -->

<!-- fields generate qm_incoming_check qm_incoming_reject -->

<!-- fields generate qm_product_check qm_product_reject -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "qm_product_reject", "source_type": "qm_product_check", "id": 1000321,
 "head": {"dDate": "2026-01-10", "cDefine1": "批次复核"},
 "lines": [
   {"source_line_id": 1000321, "quantity": 1, "cScrapDisCode": "Sys01", "cReasonCode": "01"},
   {"source_line_id": 1000321, "quantity": 2, "cScrapDisCode": "Sys03", "cReasonCode": "01", "cDimInvCode": "I0002", "cbWhCode": "W01"}
 ]}
```

```json 响应
{"ok": true, "type": "qm_product_reject", "id": 1000123, "code": "0000000123",
 "source_type": "qm_product_check", "source_id": 1000321, "state": {"verified": false, "verifier": "", "verified_at": ""}, "lines": 2,
 "wf": {"controlled": false, "verify_state_new": 0}}
```

| 项 | 说明 |
| --- | --- |
| `source_type` | 省略取对应的检验单类型：`qm_incoming_reject` 取 `qm_incoming_check`，`qm_product_reject` 取 `qm_product_check` |
| `id` | 检验单 `ID` |
| `lines` | 行数上限随桥 `maxLines`（缺省 500），每行一种处置；各行 `source_line_id` 相同：检验单 ID，合并检验的检验单是合并明细 `AUTOID`（取自检验单读取响应的 [`merge_sources`](check.md#load)），不符 400（`field` 为 `lines.0.source_line_id`）；各行 `quantity` 之和须等于来源的不良品数量，否则 400（`field` 为 `lines`） |
| 可处理数量 | 检验单 `FDISQUANTITYS`（不良数量，同 U8 参照视图口径）；合并检验取所选明细的 |
| 表头可写 | `dDate`、`cDefine1`–`cDefine16`、`chDefine11`–`chDefine16` |
| 表体可写 | `cScrapDisCode`（处理方式，必填）、`cReasonCode`（不良原因，必填，只收质量管理类）、`cDimInvCode`（处理后存货，降级类必填）、`cbWhCode` |

检验单的状态要求（`409 state_mismatch`）：

| 情形 | 消息 |
| --- | --- |
| 检验单未审核（受审批流控制的须审批完成）、来源行已关闭（到货行或生产订单行已关闭）、不良品数量为 0 | 按具体原因 |
| 已有处理单指向它（合并检验是指向该明细） | 检验单已生成不良品处理单 / 合并明细已生成不良品处理单 |
| 检验单已标记生成处理单却找不到处理单 | 检验单已标记生成不良品处理单，但找不到对应单据，需在 U8 中核对 |

- 处理方式、不良原因、处理后存货、仓库不存在 400。处理流程为 2（降级、让步接收、升级）的处理方式须给 `cDimInvCode`，接口把处理后数量写成本行数量；其他处理方式给了 `cDimInvCode` 也 400。
- 表头、表体都没有备注列，`cMemo`、`cbMemo` 400「不能设置字段」。表体的部门、件数、处理后单位与件数由接口按检验单、报检单和存货补齐。
- `chDefine11`–`chDefine16` 须是账套已有的扩展自定义项列，否则调用 U8 前 400（`field` 为 `head.chdefineN`）；按 U8 模板字段名的原样大小写。模板设为必输的扩展自定义项缺少时 400「缺少必输字段 chDefine15（示例标题）（U8 单据模板设置为必输）」，括号内是该项在账套里的标题。
- 参照合并检验时响应另带 `merge_sources`（键同检验单读取），`reject_remaining` 是各明细还没有生成处理单的数量。操作员不能读取该检验单（没有查询权限或不在数据权限内）时只返回所选的一条明细；字段权限同检验单读取。
- 新单 `IsWfControlled` 按 QM05 / QM06 是否有已启用的审批流程写 1 或 0；受控的新单之后走 `workflow/submit`。
- 单号按账套里该单据的 U8 编号规则取（前缀、日期、流水位数由账套设置），取号不退。U8 单据模板必输项未填满 400「缺少必输字段 …」。

保存由 U8 自行提交：找不到新单且 U8 报错 `409 u8_rejected`；回读失败或不符 `504 outcome_unknown`，先用[列表](#list)按检验单核对，不要直接重投。预演在 U8 参照带入、必输项核对之后、取号之前停止。通用规则见 [参照生单](../../guide/vouchers.md#generate)。

## 权限 {#permissions}

写入时在调用 U8 之前检查功能权限，没有 `403 no_permission`。数据权限按表头供应商、存货、仓库（生单按检验单的供应商、部门、存货、仓库；合并检验时检验单表头和所选明细的仓库都要有权限）。其余通用规则见 [U8 权限](../../guide/permissions.md)。

| 操作 | 来料不良品处理单 | 产品不良品处理单 |
| --- | --- | --- |
| 参照生单、修改 | `QM02010303` | `QM02020303` |
| 删除 | `QM02010304` | `QM02020304` |
| 审核 | `QM02010305` | `QM02020305` |
| 弃审 | `QM02010307` | `QM02020307` |

<details markdown="1"><summary>U8 实现</summary>

- 生单走 U8 质量管理组件 `clsArrRejectCO`（来料）/ `clsProRejectCO`（产品）的 `AddVoucher`，登录子系统 `QM`；单据模板 VT 355 / 356。
- 合并检验按视图 `QM_MergeDetail4Rej`（来料）/ `QM_QPROMergeDetail4Rej`（产品）的明细行带入，处理单 `BMERGECHECKFLAG=1`、`MERGECHECKAUTOID` 指向明细，U8 把明细的 `BREJFLAG` 置 1。
- 保存后在新连接上按检验单查找新单，核对单号、制单人、表体行数和不良品处理标记 `BREJFLAG=1`（U8 保存后置 1）；标记在检验单上，合并检验时在所选的合并明细上。
- 生单表体字段：处理流程、处理方式（`QMSCRAPDISPOSE`）、不良原因（`Reason`，质量管理类 `iReasontype=1`，U8 按名称核对）、存货；处理流程 2（降级）另写处理后存货与数量。
- U8 参照生单不带部门和计量列，桥按 U8 客户端的结果补齐：
  - `CDEPCODE` 取检验单所属报检单的部门（读不到用检验单 `CINSPECTDEPCODE`）。
  - 检验单有辅计量时 `FNUM` = 数量 / 检验单 `FCHANGRATE`（按件数小数位 `iNumDecDgt`）。
  - 降级行 `CDIMUNITID` 取处理后存货的库存单位（没有时主计量单位），`FDIMNUM` = 处理后数量 / 换算率；处理后存货无换算（`iGroupType=0`）时不写辅计量三列。
- 修改经 U8 质量管理组件的 `GetTheVoucher` + `UpdateVoucher`，由 U8 自行提交；`dry_run` 只做校验（模式 `validate`，`detail.input` 带要写的表头字段、合并后的处理数量和交给 U8 的表体）。
- 修改结果确认：回读到 `ufts` 已变且表头字段、表体、检验单标记与请求一致才算成功。`ufts` 未变：U8 报错时 `409 u8_rejected`（原文），否则 `504`；`ufts` 已变但有不符或 U8 报错 `504 outcome_unknown`（已修改，先回读核对，不要重投）。
- 审核、弃审用 U8 质量管理组件的 `AuditVoucher` / `UnAuditVoucher`（先 `GetTheVoucher` 载入），由 U8 自己提交（不在桥的事务里）。调用后在新连接上回读审核人（`CVERIFIER`）。
- 删除：`GetTheVoucher` 载入后 `DelVoucher`；桥在新连接上核对表头、表体已不在且 `BREJFLAG` 已回 0。
- 下游判断的表和列：出入库单 `rdrecords01/08/09/10/11/32/34.iRejectIds`、报废单 `ScrapVouchs.iRejectIds`、到货单 `PU_ArrivalVouchs.irejectautoid`、报检单行 `QMINSPECTVOUCHERS.REJECTAUTOID`、报检单 `QMINSPECTVOUCHER.REJECTID`、领料申请单行 `MaterialAppVouchs.crejectcode`。
- 参照生单、修改的预演在 U8 参照带入、必输项核对之后、取号之前停止。
- 列名对照：检验单状态判断用 `cbcloser`（到货行）、`CloseUser`（生产订单行）、`CHECKID`（处理单指向检验单）、`BREJFLAG`（检验单已生成处理单标记）、`BMERGECHECKFLAG`（合并检验）；待处理不良品数量是表头 `FSUMQUANTITY`；扩展自定义项列在 `QMREJECTVOUCHER_extradefine`。

</details>
