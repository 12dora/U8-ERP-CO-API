---
title: 检验单
summary: 来料、产品和其他检验单：对报检单的检验结果，来料、产品检验单经审批流审核。
types: qm_incoming_check, qm_product_check, qm_other_check
---

检验单是质量单据的第二环：[报检单](inspect.md) → 检验单 → [不良品处理单](reject.md)。三种检验单都只能参照已审核的报检单[生成](#generate)，没有无来源新增，不能关闭。

| 类型 | 单据 | 来源 | 审核 |
| --- | --- | --- | --- |
| `qm_incoming_check` | 来料检验单（QM03） | 来料报检单 | 走 [审批流](workflow.md)，`vouchers/verify` 不收 |
| `qm_product_check` | 产品检验单（QM04） | 产品报检单，可[合并检验](#merge-check) | 同来料检验单 |
| `qm_other_check` | 其他检验单（QM15） | 其他报检单 | 没有审批流（`workflow/*` 返回 400），用[审核与弃审](#verify) |

三种检验单都可以修改表头和检验项目（不收 `lines`）。检验单有下游（入库单、不良品处理单）时不能弃审、修改、删除。合格、让步、不良数量之和必须等于检验数量。

## 读取 {#load}

读取一张检验单。通用规则见 [读取](../../guide/vouchers.md#load)。

```op
POST vouchers/load
type: qm_incoming_check, qm_product_check, qm_other_check
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "qm_incoming_check", "id": 1000123}
```

```json 响应
{"ok": true, "type": "qm_incoming_check", "id": 1000123, "code": "0000000123",
 "head": {"CCHECKPERSONCODE": "op001", "FQUANTITY": "100", "FREGQUANTITY": "100", "INSPECTID": "1000321"},
 "lines": [{"CCHKITEMCODE": "01", "CCHKGUIDECODE": "01", "CCHECKVALUE": "5"}],
 "state": {"verified": false, "verifier": "", "verified_at": ""},
 "wf": {"controlled": true, "status": "not_submitted", "verify_state": 0, "verify_state_new": 0}}
```

响应的表头是整行，表体是检验项目。账套建有扩展自定义项时另带表头 `chdefineN`、表体 `cbdefineN`（`<表>_extradefine`，键名小写；没有行时不带）。另有：

| 字段 | 说明 |
| --- | --- |
| `wf` | 仅来料、产品检验单：审批状态，结构见 [`wf` 对象](workflow.md#wf)。其他检验单没有 `wf` |
| `merge_sources` | 仅合并检验（`BMERGECHECKFLAG=1`）的来料、产品检验单，每条合并明细一项，键见下表。非合并检验没有这个键 |

`merge_sources` 每项：

| 键 | 说明 |
| --- | --- |
| `source_line_id` | 合并明细 `AUTOID`，参照生成[采购入库](../stock/purchase-in.md#generate-qm-incoming-check)（来料）、[产成品入库](../stock/product-in.md#generate)（产品）、[不良品处理单](reject.md#generate)时用 |
| `mo_code`、`mo_seq`、`mo_detail_id` | 产品检验单：生产订单号、行号、`MoDId` |
| `arrival_code`、`arrival_line_id` | 来料检验单：到货单号、到货行 `Autoid` |
| `inspect_code` | 来源报检单号 |
| `qualified`、`concession`、`stocked` | 合格、让步接收、累计入库数量 |
| `remaining` | 合格 + 让步 − 累计入库，不小于 0 |
| `done` | U8 已标为入库完毕（来料 `BPUINFLAG=1`，产品 `BPROINFLAG=1`） |
| `unqualified` | 不良数量 |
| `reject_remaining` | 还没有生成不良品处理单的不良数量，已生成时为 0 |

操作员按 U8 字段权限不能查看检验单的数量、单号列时，`merge_sources` 里对应的键省略，键名列在 `masked_fields`。

## 列表 {#list}

按条件列出检验单。通用规则见 [列表](../../guide/vouchers.md#list)。

```op
POST vouchers/list
type: qm_incoming_check, qm_product_check, qm_other_check
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "qm_product_check", "limit": 20}
```

```json 响应
{"ok": true, "items": [{"id": 1000123, "code": "0000000123", "ufts": "10597059"}], "next": null, "watermark": "10597060"}
```

## 修改 {#update}

修改未审核检验单的表头和检验项目结果。

```op
POST vouchers/update
type: qm_incoming_check, qm_product_check, qm_other_check
```

<!-- fields update qm_incoming_check -->

三种检验单的可写字段相同。

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "qm_incoming_check", "id": 1000123,
 "head": {"ddate": "2026-01-16", "cchkconclusion": "合格",
          "items": [{"cchkitemcode": "01", "cchkguidecode": "01", "ccheckvalue": "5", "ctargetqjug": "合格"}]}}
```

```json 响应
{"ok": true, "type": "qm_incoming_check", "id": 1000123, "code": "0000000123", "state": {"verified": false, "verifier": "", "verified_at": ""}, "lines": 1}
```

只收 `head`；非空 `lines` 是 400「质量单据修改只收表头 head（检验项目放在 head.items），不收 lines」。字段名不分大小写，名单外 400「不能设置字段 x」。

| 字段 | 约束 |
| --- | --- |
| `ccheckpersoncode` | 检验员；接口同时写姓名；送了不能是空串，不存在 400 |
| `cchkconclusion`、`creasoncode` | 不能是空串；结论最长 60 |
| `fregquantity`、`fconquantiy`、`fdisquantity` | 合格、让步、不良数量，见[数量](#update-quantity) |
| `cyieldercode`、`dyielddate` | 核准人的人员编码（接口按人员档案写姓名，不存在 400）；核准日期 `yyyy-MM-dd`，送了核准人而未送日期时取请求的 `ddate`，再无则取登录日期 |
| `items` | 检验项目，见[检验项目](#update-items) |

检验数量 `fquantity`、存货、仓库、检验方案、抽检量、报检单关联不能改（400）。`lines` 是检验项目行数。

### 数量 {#update-quantity}

- 送了三个数量中任一个，就按单据已有检验数量 `FQUANTITY` 核对：未送的让步、不良取 0，未送的合格 = 检验数量 − 让步 − 不良，三者之和须等于检验数量，否则 400。
- 改了数量又未送结论时，结论按不良数量取「合格」或「不合格」。有辅计量单位的单据按单据换算率同时改件数。
- 单据模板把让步接收原因设为必输时，让步数量大于 0 须有 `creasoncode`（请求带或单据已有，400）；只有不良数量不要求原因。其他检验单修改后没有让步数量时不能填原因，400。
- 修改后让步数量大于 0 时，产品检验单须有让步接收核准人（请求带 `cyieldercode` 或单据已有），来料检验单在单据模板把它设为必输时须有，否则 400。让步数量改回 0 时接口不清核准人。
- 单据已有的 `chdefine11`–`chdefine16` 原样写回。

### 检验项目 {#update-items}

`items` 为 1 到 50 项 `{cchkitemcode, cchkguidecode, ccheckvalue?, ctargetqjug?}`，按检验项目和指标对到单据已有的检验项目行，覆盖检验值和单项判定，不增删行；对不上 400「单据中没有检验项目 x 指标 y」。单项判定变化时，该行抽检量挪到指标合格数或不合格数（同生单）。

### 状态 {#update-state}

只改未提交审批、未审核、没有下游的单据。

| 情形 | 错误 |
| --- | --- |
| 来料、产品检验单受审批流控制且已提交或已审核（或 `iVerifyStateNew` 不为 0） | `409 workflow_enabled`，先在 `workflow/*` 撤回或弃审 |
| 已审核 | `409 state_mismatch`；其他检验单先用 [弃审](#verify)，接口不自动弃审 |
| 已入库、已生成不良品处理单 | `409 state_mismatch` |

### 审批中修改 {#update-in-workflow}

仅来料、产品检验单。单据受审批流控制、已提交（含退回）、未审核且审批流在途时，下面四项都满足才修改，否则按上表 409。已结束、终止的单据不查权限，直接 409 `workflow_enabled`。

1. 另有「审批中修改单据」功能权限（来料 `QM02010211`、产品 `QM02020211`，与修改权限各自独立），缺失 `403`「没有审核中修改单据的权限」。
2. 该单据审批流实例对应的已发布流程设置了允许审核中修改，否则 `409 workflow_enabled`「流程设置审核中不允许修改」。
3. 操作员是当前待办人（待审任务），或单据被退回而操作员是待重新提交的人（任务类型 1、4、5，通知类任务不算），否则 `409 not_current_approver`「只有当前审批人或退回后的提交人可以修改」。操作员未关联人员同样 409。
4. 已审核仍按上表 409。

修改不改变审批状态和待办任务。`dry_run` 做完检查、载入与 U8 核对后即停，不写入，响应 `detail.in_workflow` 为 true。其他检验单不开放审批中修改。

通用规则见 [修改](../../guide/vouchers.md#update)。

## 删除 {#delete}

删除一张未审核、未提交审批、没有下游的检验单。通用规则见 [删除](../../guide/vouchers.md#delete)。

```op
POST vouchers/delete
type: qm_incoming_check, qm_product_check, qm_other_check
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "qm_incoming_check", "id": 1000123}
```

```json 响应
{"ok": true, "type": "qm_incoming_check", "id": 1000123, "deleted": true, "code": "0000000123"}
```

| 类型 | 拒绝条件（`409 state_mismatch`） |
| --- | --- |
| 来料、产品检验单 | 已审核（`CVERIFIER` 非空）、已提交审批（`iVerifyStateNew` 非 0）、已被采购入库或产成品入库引用、已有不良品处理单、累计入库数大于 0 |
| 其他检验单 | 已审核、已提交审批，或有[弃审](#verify)所列的下游 |

- U8 删除后回退报检单行 `FSUMCHECKQTY` 和 `BFLAG`（其他检验单只回退 `BFLAG`）。
- 删除由 U8 自行提交，调用异常且回读不清时 `504 outcome_unknown`：先[读取](#load)核对再决定是否重发。响应另带 `code`（被删单号）。
- 合并检验的检验单（`BMERGECHECKFLAG=1`）删除时 U8 回退每条合并来源；回退没成功 `504 outcome_unknown`（单据已删，需在 U8 中核对）。

## 审核与弃审 {#verify}

审核或弃审其他检验单。来料、产品检验单不在此：它们的审核走 [审批流](workflow.md)，`vouchers/verify` 经 API 请求校验就失败（`400`「请求参数无效」），直接调桥是 `400`「该单据类型不支持直接审核」。

```op
POST vouchers/verify
type: qm_other_check
action: verify, unverify
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "qm_other_check", "id": 1000123, "action": "verify"}
```

```json 响应
{"ok": true, "type": "qm_other_check", "id": 1000123, "action": "verify", "verified_by": "op001", "verified_at": "2026-01-16"}
```

- 审核要求未审核；弃审要求已审核且没有下游，否则 `409 state_mismatch`。弃审的下游：累计入库数大于 0、被入库单引用、已有不良品处理单。
- 不支持审批流；单据处于审批流受控或已提交状态时 `409 workflow_enabled`。
- U8 拒绝 `409 u8_rejected`（原文）；单据不存在或没有数据权限 `404`；回读审核人失败或调用异常且状态未到 `504 outcome_unknown`。
- 响应另有顶层 `verified_by`、`verified_at`（弃审后为空串）。`dry_run` 只做校验。通用规则见 [审核](../../guide/vouchers.md#verify)。

## 参照生单 {#generate}

参照已审核的报检单生成检验单；一个报检单行生成一张。

```op
POST vouchers/generate
type: qm_incoming_check, qm_product_check, qm_other_check
```

<!-- params -->

<!-- fields generate qm_incoming_inspect qm_incoming_check -->

<!-- fields generate qm_product_inspect qm_product_check -->

<!-- fields generate qm_other_inspect qm_other_check -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "qm_incoming_check", "id": 1000321,
 "head": {"cCheckPersonCode": "op001", "project_code": "P01"},
 "lines": [{"source_line_id": 1000456, "quantity": 100, "fRegQuantity": 98, "fConQuantiy": 0, "fDisQuantity": 2}]}
```

```json 响应
{"ok": true, "type": "qm_incoming_check", "id": 1000123, "code": "0000000123",
 "source_type": "qm_incoming_inspect", "source_id": 1000321, "state": {"verified": false, "verifier": "", "verified_at": ""}, "lines": 1,
 "wf": {"controlled": true, "verify_state_new": 0}}
```

| 项 | 来料、产品检验单 | 其他检验单 |
| --- | --- | --- |
| 来源（`id`） | 已审核的来料、产品报检单（报检单 `ID`） | 已审核的其他报检单（`ID`），404 不存在、409 未审核 |
| `lines` | 恰好 1 行，`source_line_id` 是报检单表体 `AUTOID`，`quantity` 是本次检验数量 | 恰好 1 行，`source_line_id` 是报检单表体 `AUTOID`；不是本单的行 400 |
| 可检数量 | `FQUANTITY - isnull(FSUMCHECKQTY,0)` | 行 `FQUANTITY`，`quantity` 不能超过；一行只能生成一张（已有检验单或 `BFLAG=1` 409「已生成其他检验单」） |
| 表头必填 | 按单据模板：检验员 `cCheckPersonCode` 设为必输时缺了 400 | 同左 |
| 检验部门 | `cDepCode`，缺省报检部门 | `cDepCode`，省略时取检验员（`Person`）的所属部门，都没有 400（`field` 为 `head.cdepcode`）；不以报检部门代替 |
| 检验方案 | `project_code`；省略时取同一存货最近一张同类检验单的方案，一张都没有 400「请指定检验方案 project_code」 | 缺省取同存货最近一张其他检验单的方案 |
| 审批流 | 响应带 `wf`，新单未提交审批，之后走 `workflow/submit` | 没有审批流，响应没有 `wf`；新单未审核，可用[审核](#verify) |
| 响应另有 | `wf` | `items`（检验项目行数） |

表头缺省：`cChkConclusion` 不良数为 0 时「合格」，否则「不合格」；`fDtQuantity`（抽检量）缺省 1，大于 0；`dYieldDate` 缺省检验日期。有让步数量时，产品检验单必须有 `cYielderCode`，来料检验单在单据模板把它设为必输时必须有，否则 400。

- 一张检验单一个存货，只能 1 行。三个数量都不小于 0，三者之和须等于 `quantity`（400）；省略 `fRegQuantity` 时取 `quantity` 减另外两项。给了 `cCheckPersonCode` 须是存在的人员编码，否则 400。
- `items`：1 到 50 项，每项 `cChkItemCode`、`cChkGuideCode` 必填，可带 `cCheckValue`（检验值）、`cTargetQJug`（只能是「合格」或「不合格」），字符串最长 60，同一项目加指标重复 400。带 `items` 时整组替换；缺省为方案里的全部项目，检验值取标准值、判定「合格」。
- 来料、产品检验单的单号由接口按单据编号规则分配。U8 回写报检单行的累计检验数量，检完时标记已检验；其他检验单只回写已检验标记，累计检验数量不变。
- U8 单据模板必输而请求未给、接口也推不出的字段一次列出全部：`400 bad_request` 缺少必输字段 x（U8 单据模板设置为必输）。账套模板常把扩展自定义项（如 `chDefine11`–`chDefine13`）设为必输，须由调用方传入。U8 拒绝 `409 u8_rejected`，`message` 是 U8 原文。
- 保存由 U8 自行提交：调用异常且回读不到新单 `504 outcome_unknown`，先按报检单核对再决定是否重发。预演在必输项核对之后、取号之前停止。

通用规则见 [参照生单](../../guide/vouchers.md#generate)。

### 合并检验 {#merge-check}

一张来料或产品检验单（`BMERGECHECKFLAG=1`）检验多条同类报检行，每条来源一行合并明细；之后可按明细参照生成[不良品处理单](reject.md#generate)；来料检验单还可按明细生成[采购入库](../stock/purchase-in.md#generate-qm-incoming-check)，产品检验单可按明细生成[产成品入库](../stock/product-in.md#generate)。请求用 `source_ids` 代替 `id`，`type` 是 `qm_incoming_check` 或 `qm_product_check`。

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "qm_product_check",
 "source_ids": [1000456, 1000457], "merge_rules": ["0"],
 "head": {"cCheckPersonCode": "op001", "project_code": "P01"}}
```

```json 响应
{"ok": true, "type": "qm_product_check", "id": 1000123, "code": "0000000123",
 "source_type": "qm_product_inspect", "source_id": 1000321, "source_ids": [1000456, 1000457],
 "state": {"verified": false, "verifier": "", "verified_at": ""}, "lines": 2}
```

| 参数 | 说明 |
| --- | --- |
| `source_ids` | 2 到 20 个对应报检单的**表体行 id**（报检单表体行的 `AUTOID`，不是报检单 `ID`），不重复，可来自不同报检单；不带 `id`；`source_type` 省略或为对应的报检单类型 |
| `merge_rules` | 可选，只与 `source_ids` 一起给；U8 合并规则编码的数组，只能一项，整数或数字串，缺省 `["0"]`；可选编码见下表。勾选的规则要求各来源对应的项相同，否则 `409 state_mismatch` 合并检验的来源<规则名>不一致 |
| `lines` | 可省略（每条来源检验整行数量、全部合格）；给出时与 `source_ids` 一一对应，每行可带 `quantity`、`fRegQuantity`、`fConQuantiy`、`fDisQuantity`，可带等于对应来源的 `source_line_id` |

合并规则编码：

| 编码 | 来料检验单要求相同的项 | 产品检验单要求相同的项 |
| --- | --- | --- |
| `0` | 自由项（报检行 `CFREE1`–`CFREE10`） | 同左 |
| `1` | 采购部门（报检单 `CDEPCODE`） | 生产部门（报检单 `CDEPCODE`） |
| `2` | 仓库 | 仓库 |
| `4` | 合同编号 | 合同号 |
| `5` | 采购 / 委外订单号 | 生产订单号 |
| `6` | 项目大类 + 项目 | 客户（报检单 `CCUSCODE`） |
| `7` | — | 生产批号 |
| `8` | — | 项目大类 + 项目（其余取报检行） |

`3`（需求跟踪）不支持，与未知编码、多于一项一样 400。

- 来源须是已审核的对应报检单的表体行，否则 400「…报检单表体行不存在」或 409「所在的报检单未审核」。已生成过检验单（`FSUMCHECKQTY` 大于 0）409「已生成过检验单，不能合并检验」；分拣后的报检行（行 `BMERGECHECKFLAG=1`）409「不能和普通报检单合并检验」。
- 各来源的存货、辅计量单位及换算率、批号和报检单的检验类型须相同，来料另须供应商相同，产品另须检验方式相同，否则 409「合并检验的来源…不一致」。
- 检验数量可小于来源剩余数量（部分数量检验未在 U8 V18.0 上验证）；剩余数量只能再按普通检验单检验，不能再合并检验。
- 数量规则同单行：三者之和等于 `quantity`，省略 `quantity` 取整行，省略 `fRegQuantity` 取差额，不超过该行。表头的数量、件数是各行之和，结论、让步接收核准人按合计判断。
- 表头其余规则同单行检验单。响应 `lines` 是合并来源条数，`source_id` 是表头取用的那条来源的报检单 `ID`，`source_ids` 是请求的报检单表体行 id。

## 权限 {#permissions}

写入时在调用 U8 之前检查功能权限，没有 `403 no_permission`。其余通用规则见 [U8 权限](../../guide/permissions.md)。

| 操作 | 来料检验单 | 产品检验单 | 其他检验单 |
| --- | --- | --- | --- |
| 修改 | `QM02010203` | `QM02020203` | `QM02060203` |
| 审批中修改 | `QM02010211` | `QM02020211` | — |
| 参照生单 | `QM02010203` | `QM02020203` | `QM02060203` |
| 审核 | 审批流 | 审批流 | `QM02060205` |
| 弃审 | 审批流 | 审批流 | `QM02060207` |
| 删除 | `QM02010204` | `QM02020204` | `QM02060204` |

数据权限：来料、产品检验单的修改同删除；其他检验单按检验部门、存货、仓库。

<details markdown="1"><summary>U8 实现</summary>

- 质量单据读取登录子系统 `SA`，写入走 U8 质量管理组件，登录子系统 `QM`。表头、表体的字段按 U8 模板字段名大写。
- 来料、产品检验单模板为 VT 353 / 354，其他检验单 365。必输项由模板设置。
- 来料、产品检验单的修改经 `VoucherOperate(…, "update", …)`，其他检验单经 VO 的 `UpdateVoucher`，均由 U8 自行提交；`dry_run` 只做校验（模式 `validate`）。
- 修改结果确认：`ufts` 已变、请求的字段都读到、对应报检单行的累计检验数量和检验标记未变才算成功。`ufts` 未变 `409 u8_rejected`（U8 原文）；`ufts` 已变但有不符或 U8 报错 `504 outcome_unknown`（已修改，不要重投，先用 `idempotency/get` 或回读核对）。检验单的修改人由 U8 写。
- 审批中修改：通过四项检查后，桥先让 U8 载入单据并核对审批中修改权限（U8 拒绝 `409 u8_rejected`，原文），再按「重新编辑」打开单据，保存仍走 `update`。保存后在新连接上回读，审批状态或待办任务有变化按 `504 outcome_unknown` 处理。U8 本身不拦已审核的其他检验单，这些闸门由桥做。
- 其他检验单（`UFQMCo.clsOtherCheckVoucherCO`，基于 VO 的接口）审核、弃审用 `AuditVoucher` / `UnAuditVoucher`（先 `GetTheVoucher` 载入），生单用 `AddVoucher`，删除 `GetTheVoucher` 后 `DelVoucher`；均由 U8 自己提交。
- 其他检验单没有来源单据：不写 `CSOURCE`、`SOURCEID`、`SOURCEAUTOID`、`SOURCECODE`；检验类型取报检单的（`OTH`）；`ISWFCONTROLLED`、`IVERIFYSTATE`、`IVERIFYSTATENEW` 都写 0。单号按 U8 编号规则取（卡片 QM15），取号不退。保存后在新连接上按报检单行（`INSPECTAUTOID`）查找新单，核对制单人、检验项目行数等于方案行数、报检单行 `BFLAG=1`；不符 `504 outcome_unknown`。
- 来料、产品检验单生单：单号由桥分配；保存后在新连接上回读新单。新检验单未提交审批，`wf`：`controlled` 是否受审批流控制、`verify_state_new` 为 0。
- 合并检验保存：U8 组件 `clsArrCheckCO`（来料）/ `clsProCheckCO`（产品）的 `AddVoucherWithMergeDetail`（检验单 VO + 合并明细 VO），写合并明细 `QMMergeCheckDetail` 并回写来源行 `FSUMCHECKQTY` / `BFLAG`，由 U8 自行提交；`dry_run` 只做校验，`detail.input` 另带 `merge_details`。
- 合并检验结果确认：按单号回读，找不到时按本操作员本次新建、合并明细与请求一致回读；合并明细的数量或任一来源报检行的累计检验数量不符 `504 outcome_unknown`（消息写明回读到几张，已保存时需在 U8 中核对）。
- 合并检验表头：报检单、生产订单信息和自由项取 `AUTOID` 最大的来源；`CPROORDERCODE` 是各来源订单号去重后逗号连接（不超过 255 字）。合并明细不写 `CPROORDERCODE`，`ISOURCEPROORDERID` / `ISOURCEPROORDERAUTOID` 写 0；产品检验单的明细不写 `CWHCODE`，来料检验单的明细另写供应商 `CVENCODE`、到货日期 `DARRIVALDATE`、仓库 `CWHCODE`（取报检单）。有辅计量时，整行检验的行件数取报检行件数，否则按换算率折算；折算的舍入差额归入数量大于 0 的一类（依次为合格、不良、让步），各类件数不小于 0。`merge_rules` 以字段 `MERGECHECKRULE` 保存。
- 并发：合并检验锁 `new:<检验单类型>` 和 `new:<报检单类型>`，与同类检验单的生单、删除，以及对应报检单的生单、删除、弃审串行。产品是 `new:qm_product_check`、`new:qm_product_inspect`，来料是 `new:qm_incoming_check`、`new:qm_incoming_inspect`。
- 删除：检验单、其他检验单由 U8 自行提交（不在桥的事务里），桥先在单据锁下查完条件，调用后在新连接上确认表头已不在（其他检验单另核对检验项目已不在且报检单行 `BFLAG` 已回退，否则 `504 outcome_unknown`）；合并检验的检验单经 VO 接口 `DelVoucher` 带合并明细删除（`VoucherOperate` 不支持删除这类单据），桥删除后核对每条来源报检单行都回退了本单数量。
- 来料、产品检验单的审核走 `workflow/*`，取决于 U8 里配置的审批流。
- 列名对照：下游入库引用 `rdrecords01.iCheckIdBaks`、`rdrecords10.iCheckIdBaks`（弃审的下游判断含 `rdrecords08/09`）；报检单表体行主键 `QMINSPECTVOUCHERS.AUTOID`；回写的累计检验数量 `FSUMCHECKQTY`，已检验标记 `BFLAG`；合并检验标记 `BMERGECHECKFLAG`；检验员姓名写 `CCHECKPERSONNAME`，让步接收核准人姓名写 `CYIELDERNAME`。

</details>
