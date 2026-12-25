---
title: 报检单
summary: 来料、产品和其他报检单：质量检验的起点，来料、产品报检单只能参照到货单或生产订单生成。
types: qm_incoming_inspect, qm_product_inspect, qm_other_inspect
---

质量单据按「报检单 → 检验单 → 不良品处理单」衔接。本页是报检单；下游见 [检验单](check.md)、[不良品处理单](reject.md)。

三种报检单：

| 类型 | 单据 | 来源 | 审核 |
| --- | --- | --- | --- |
| `qm_incoming_inspect` | 来料报检单（QM01） | 蓝字到货单，只能[参照生单](#generate) | 保存时按质量选项自动审核；不能单独审核，可单独弃审 |
| `qm_product_inspect` | 产品报检单（QM02） | 生产订单，只能[参照生单](#generate) | 同来料报检单 |
| `qm_other_inspect` | 其他报检单（QM11） | 无来源，用[新增](#create) | 新增后按选项补审核；可审核、弃审 |

三种报检单都没有审批流（`workflow/*` 不收），不能关闭。来料、产品报检单不能修改；其他报检单可改表头。下游检验单参照已审核的报检单生成，选项关闭的账套里生成的来料、产品报检单是未审核的，不能用来生成检验单。

## 读取 {#load}

读取一张报检单。通用规则见 [读取](../../guide/vouchers.md#load)。

```op
POST vouchers/load
type: qm_incoming_inspect, qm_product_inspect, qm_other_inspect
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "qm_incoming_inspect", "id": 1000123}
```

```json 响应
{"ok": true, "type": "qm_incoming_inspect", "id": 1000123, "code": "0000000123",
 "head": {"CINSPECTCODE": "0000000123", "DDATE": "2026-01-15", "CMAKER": "op001", "CINSPECTDEPCODE": "D901"},
 "lines": [{"AUTOID": "1000456", "SOURCEAUTOID": "1000789", "CINVCODE": "I0001", "FQUANTITY": "100", "FSUMCHECKQTY": "0"}],
 "state": {"verified": true, "verifier": "op001", "verified_at": "2026-01-15"},
 "source": {"type": "arrival", "id": 1000321, "code": "0000000045"}}
```

报检单只取固定的一组列（列名同 U8 单据模板），另并入扩展自定义项：

| 位置 | 列 |
| --- | --- |
| 表头 | 单号 `CINSPECTCODE`、报检日期 `DDATE`、报检人 `CMAKER`、报检部门 `CINSPECTDEPCODE`（名称 `CINSPECTDEPNAME`）、业务部门 `CDEPCODE`、供应商或客户（带名称）、来源 `CSOURCE` / `CSOURCECODE` / `CSOURCEID`、到货日期、检验类型、审核人和审核日期、自定义项 `CDEFINE1`–`CDEFINE16` |
| 表体 | `AUTOID`、来源行 `SOURCEAUTOID`（到货单行 `Autoid` 或生产订单行 `MoDId`）、存货（带名称、规格、主计量单位）、仓库、批号、报检数量 `FQUANTITY` / 件数 `FNUM`、累计检验数量 `FSUMCHECKQTY` / 件数 `FSUMCHECKNUM`、生产订单号和行、自由项 `CFREE1`–`CFREE10`、自定义项 `CDEFINE22`–`CDEFINE37`、副产品标志 `CBYPRODUCT`、货位 `CPOSITION`、保质期 `IMASSDATE` / `CMASSUNIT`、失效日期 `dExpirationdate` / 有效期至 `cExpirationdate`、代管商 `CVMIVENCODE`、项目名称 `CITEMCNAME` / `CITEMNAME`、批次属性 `cBatchProperty1`–`cBatchProperty10` |
| 扩展自定义项 | 表头 `chdefineN`、表体 `cbdefineN`（`<表>_extradefine`，键名小写；账套没有扩展表或没有行时不带） |

响应另有：

| 字段 | 说明 |
| --- | --- |
| `source` | 来源单据 `{"type","id","code"}`。来料报检单的来源是到货单（`id` 是到货单主键），产品报检单是生产订单（`id` 是 `MoId`）；表头没有来源主键时为 null；其他报检单恒为 null |

- 下游检验单表头的 `INSPECTID` / `INSPECTAUTOID` 指回报检单的 `ID` / `AUTOID`。
- 其他报检单的来源各列为空，一般只有一行。U8 不回写它的 `FSUMCHECKQTY`：是否已检验看表体 `BFLAG`，`1` 为已检验，NULL 或 `0` 都是未检验（不要只判 `= 0`）。

## 列表 {#list}

按条件列出报检单。通用规则见 [列表](../../guide/vouchers.md#list)。

```op
POST vouchers/list
type: qm_incoming_inspect, qm_product_inspect, qm_other_inspect
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "qm_product_inspect", "limit": 20}
```

```json 响应
{"ok": true, "items": [{"id": 1000123, "code": "0000000123", "ufts": "10597059"}], "next": null, "watermark": "10597060"}
```

## 新增 {#create}

无来源新增一张其他报检单。来料、产品报检单不能新增，只能[参照生单](#generate)。

```op
POST vouchers/create
type: qm_other_inspect
```

<!-- fields create qm_other_inspect -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "qm_other_inspect",
 "head": {"dDate": "2026-01-15", "cInspectDepCode": "D901", "cDefine10": "LOT-001"},
 "lines": [{"cInvCode": "I0001", "quantity": 100}]}
```

```json 响应
{"ok": true, "type": "qm_other_inspect", "id": 1000123, "code": "0000000123", "state": {"verified": true, "verifier": "op001", "verified_at": "2026-01-15"}}
```

字段名不分大小写。表体行数上限随桥 `maxLines`（缺省 500），`cInvCode`、`quantity` 必填。

| 表头字段 | 规则 |
| --- | --- |
| `cDefine1`–`cDefine16`、`chDefine11`–`chDefine16` | 表头自定义项、扩展自定义项 |
| `dDate` | 缺省登录日期 |
| `cInspectDepCode` | 省略时取本操作员最近一张其他报检单的报检部门 |
| `iTestStyle` | 0 到 3 的整数；省略取存货档案的检验方式，档案为空取 3 |

- 不收来源字段（`source_line_id`、`CSOURCE*` 都是 400）。存货、仓库、部门不存在 400。
- 存货有换算（`iGroupType` 不为 0）时，接口按存货的库存计量单位带辅计量和件数：`FNUM` = 数量 / 换算率，按账套件数小数位四舍五入。
- U8 单据模板的必输项没填：400「缺少必输字段 …（U8 单据模板设置为必输）」；模板可能把表头自定义项、扩展自定义项设为必输。
- 质量选项 `bOtherInspectAutoVerify` 为真且操作员有审核权限时，保存后接着自动审核，响应 `state.verified` 取回读。补审核没做或没成功时仍返回 200 和新单的 `id`、`code`，另带 `auto_verify_error`，单据是未审核的：用[审核](#verify)补审，不要重发新增。
- 预演（`dry_run`）在必输项核对之后、取号之前停止。见 [预演](../../guide/writes.md#dry-run)。

## 修改 {#update}

修改未审核的其他报检单的表头。来料、产品报检单不能修改，`400 bad_request` 该单据类型不支持修改。

```op
POST vouchers/update
type: qm_other_inspect
```

<!-- fields update qm_other_inspect -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "qm_other_inspect", "id": 1000123,
 "head": {"cInspectDepCode": "D901", "cDefine10": "LOT-002"}}
```

```json 响应
{"ok": true, "type": "qm_other_inspect", "id": 1000123, "code": "0000000123", "state": {"verified": false, "verifier": "", "verified_at": ""}, "lines": 1}
```

- 只收 `head`；非空 `lines` 是 400「质量单据修改只收表头 head（检验项目放在 head.items），不收 lines」；字段名不分大小写，名单外 400「不能设置字段 x」。
- 表体数量、仓库不开放修改。`cinspectdepcode` 不能是空串，报检部门不存在 400。
- 已审核 409 `state_mismatch`：先用[弃审](#verify)，接口不自动弃审。已有其他检验单 409。
- 响应的 `lines` 是修改后的表体行数。修改不写修改人。通用规则见 [修改](../../guide/vouchers.md#update)。

## 删除 {#delete}

删除一张报检单。已审核的报检单先弃审再删。通用规则见 [删除](../../guide/vouchers.md#delete)。

```op
POST vouchers/delete
type: qm_incoming_inspect, qm_product_inspect, qm_other_inspect
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "qm_incoming_inspect", "id": 1000123}
```

```json 响应
{"ok": true, "type": "qm_incoming_inspect", "id": 1000123, "deleted": true, "code": "0000000123", "unverified": true}
```

| 类型 | 拒绝条件 | 错误 |
| --- | --- | --- |
| 来料、产品报检单 | 任一行已检验（`FSUMCHECKQTY > 0`）或有检验单引用 | `409 state_mismatch` 已有检验单，不能删除 |
| 其他报检单 | 已有其他检验单（`INSPECTID` 指向本单或行 `BFLAG=1`） | `409 state_mismatch` 已有其他检验单，不能删除 |
| 已审核的报检单 | 没有弃审权限 | `409 state_mismatch` 单据已审核，没有弃审权限，不能删除 |

- 已审核的报检单由接口先弃审，响应带 `unverified: true`。
- 弃审后删除未成功（U8 拒绝、回读不符、任何异常）一律返回 `504 outcome_unknown`：单据已变为未审核。消息末尾注明「报检单已弃审且未删除；接口无法重新审核，请在 U8 客户端处理或再次调用删除」。其他报检单可用[审核](#verify)重新审核。
- 删除回退来源累计报检数：到货行 `fInspectQuantity` 回 0、`bInspect` 回 0；生产订单行 `DeclaredQty` 减本次数量。
- 删除由 U8 自行提交。调用异常且回读不清时 `504 outcome_unknown`：先[读取](#load)核对再决定是否重发。响应另带 `code`（被删单号）。

## 审核与弃审 {#verify}

来料、产品报检单只能弃审；其他报检单可审核和弃审。

```op
POST vouchers/verify
type: qm_incoming_inspect, qm_product_inspect, qm_other_inspect
action: verify, unverify
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "qm_other_inspect", "id": 1000123, "action": "verify"}
```

```json 响应
{"ok": true, "type": "qm_other_inspect", "id": 1000123, "action": "verify", "verified_by": "op001", "verified_at": "2026-01-15"}
```

| 类型 | `verify` | `unverify` |
| --- | --- | --- |
| `qm_incoming_inspect` | `400 bad_request` 来料报检单不支持单独审核、弃审（保存时由 U8 自动审核；删除时接口会先弃审） | 要求已审核且还没有检验单 |
| `qm_product_inspect` | `400 bad_request` 产品报检单只支持弃审（`action=unverify`）：审核由 U8 在保存时按选项自动完成 | 同上 |
| `qm_other_inspect` | 用于补审新增后没有自动审核的单据（`auto_verify_error`） | 要求还没有其他检验单 |

- 来料、产品报检单只在保存时按质量选项自动审核（来料 `bArrInspectAutoVerify`、产品 `bProInspectAutoVerify`），接口不能补审。选项关闭的账套里，经本服务生成的报检单是未审核的，不能用来生成检验单。
- 来料、产品报检单弃审的拒绝：未审核 `409 state_mismatch`（来料「来料报检单未审核」、产品「单据未审核」）；已生成检验单（行累计检验数量大于 0 或有检验单关联）`409 state_mismatch`（来料「已生成检验单，不能弃审」、产品「已有检验单，不能弃审」）。
- 来料报检单弃审不退回到货行的已报检数量（`fInspectQuantity`），删除报检单时才退回。弃审后接口不能再审核，也不能修改，只能删除或在 U8 客户端处理。
- 其他报检单弃审时若已有其他检验单：`409 state_mismatch` 已有其他检验单，不能弃审。
- 其他报检单的响应另有顶层 `verified_by`、`verified_at`（弃审后为空串）。U8 拒绝 `409 u8_rejected`（`ErrBag` 原文）；单据不存在或没有数据权限 `404`。通用规则见 [审核](../../guide/vouchers.md#verify)。

## 参照生单 {#generate}

参照已审核、未关闭的到货单或生产订单生成报检单，可分次报检。

```op
POST vouchers/generate
type: qm_incoming_inspect, qm_product_inspect
```

<!-- params -->

<!-- fields generate arrival qm_incoming_inspect -->

<!-- fields generate production_order qm_product_inspect -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "qm_incoming_inspect", "id": 1000321,
 "head": {"dDate": "2026-01-15", "cInspectDepCode": "D901"},
 "lines": [{"source_line_id": 1000789, "quantity": 100, "cWhCode": "W01"}]}
```

```json 响应
{"ok": true, "type": "qm_incoming_inspect", "id": 1000123, "code": "0000000123",
 "source_type": "arrival", "source_id": 1000321, "state": {"verified": true, "verifier": "op001", "verified_at": "2026-01-15"}, "lines": 1}
```

| 项 | `qm_incoming_inspect` | `qm_product_inspect` |
| --- | --- | --- |
| 来源（`id`） | 蓝字到货单（`ID`），见 [到货单](../purchase/arrival.md)；采购退货单 400 | 生产订单（`MoId`），见 [生产订单](../production/production-order.md) |
| `source_line_id` | 到货行 `Autoid`；行须要检验（`bGsp=1`）、未关闭、未报检（`bInspect=0`） | `MoDId`；行须已审核（`Status=3`）、未关闭、要质检（`QcFlag=1`，否则 409） |
| 报检数量 | 不超过 `iQuantity - isnull(fInspectQuantity,0)`，否则 409「超过可生单数量」（U8 也不接受累计报检超过到货）；已全部报检的行 409 | 由 U8 按质量管理选项「产品报检控制方式」判断：严格控制时超过可报检数量 `409 u8_rejected`（U8 原文）；提示不控制、不检查时可超过 |
| 表头 | `dDate`（缺省登录日期）、`cDepCode`（缺省到货单部门）、`cInspectDepCode`（报检部门，缺省同 `cDepCode`）、`cDefine1`–`cDefine16` | 同来料；`cDepCode` 缺省订单行生产部门 |
| 表体 | `cWhCode` | `cWhCode` |

- 请求规则：`lines` 行数上限随桥 `maxLines`（缺省 500），每行 `source_line_id` 和大于 0 的 `quantity`；来源行重复 400「来源明细重复」。报检人 `CMAKER` 是登录操作员姓名；单号按账套单据编号设置取。
- U8 在保存中回写来源累计报检数（到货行 `fInspectQuantity`，满额时 `bInspect=1`；生产订单行 `DeclaredQty`），并按质量选项自动审核，响应 `state` 是回读结果。
- 产品报检的可报检数量由 U8 组件计算，含存货的允许超额比例；依据是选项「按生产订单控制」「按最终工序控制」「按领料套数控制」。
- 模板必输项未填：`400 bad_request` 缺少必输字段 x（U8 单据模板设置为必输）；U8 拒绝 `409 u8_rejected`，`message` 是 U8 原文。
- 产品报检单新增、删除与产品检验单生单、删除互相串行。通用规则见 [参照生单](../../guide/vouchers.md#generate)。

## 权限 {#permissions}

写入时在调用 U8 之前检查功能权限，没有 403 `no_permission`。数据权限按每行存货、仓库和表头部门，来料另按供应商。其余通用规则见 [U8 权限](../../guide/permissions.md)。

| 操作 | 来料报检单 | 产品报检单 | 其他报检单 |
| --- | --- | --- | --- |
| 参照生单 | `QM02010103` | `QM02020103` | — |
| 弃审 | `QM02010107` | `QM02020107` | `QM02060107` |
| 新增 | — | — | `QM02060103` |
| 修改 | — | — | `QM02060103`（与新增同一 id） |
| 删除 | `QM02010104`（已审核另需 `QM02010107`） | `QM02020104`（已审核另需 `QM02020107`） | `QM02060104`（已审核另需 `QM02060107`） |
| 审核 | — | — | `QM02060105`（保存后补审核同） |

<details markdown="1"><summary>U8 实现</summary>

- 读取用 SQL，登录子系统 `SA`；写入走 U8 质量管理组件，登录子系统 `QM`。
- 其他报检单（QM11，VT 361）新增走 `UFQMCo.clsOtherInspectVoucherCO`（基于 VO 的接口，同不良品处理单）；检验类型写 `OTH`，制单人（报检人）是操作员姓名，单号按 U8 编号规则取（卡片 QM11），取了不退。保存由 U8 自己提交，不在桥的事务里。
- VO 接口的 `AddVoucher` 不按质量选项 `bOtherInspectAutoVerify` 审核。选项为真时桥在保存后接着 `GetTheVoucher` + `AuditVoucher`（同 U8 客户端保存即审核），只在操作员有 `QM02060105` 时做。
- 其他报检单保存后在新连接上，从调用前最大主键之后、本操作员建的单据里找表体（存货、数量）与请求相同的唯一一张，不按单号认定（U8 可能换号）；没有、有多张或读不到 `504 outcome_unknown`。
- 其他报检单的审核、弃审用同一组件的 `AuditVoucher` / `UnAuditVoucher`（先 `GetTheVoucher` 载入），由 U8 自己提交。调用后在新连接上回读审核人 `CVERIFIER`，回读失败或调用异常且状态未到 `504 outcome_unknown`。
- 受审批流控制（`IsWfControlled=1`）或已提交审批 409 `workflow_enabled`。U8 本身不拦已审核的其他报检单的修改，该闸门由桥做。
- 其他报检单修改经 VO 的 `UpdateVoucher`，U8 自行提交，`dry_run` 只做校验（模式 `validate`）。调用后在新连接上回读：`ufts` 已变、请求的每个字段都读到才算成功；`ufts` 未变 `409 u8_rejected`（U8 原文）；`ufts` 已变但有不符，或 U8 报错，`504 outcome_unknown`（已修改，不要重投，先用 `idempotency/get` 或回读核对）。
- 来料、产品报检单不能修改：U8 组件对这两类的修改不能写入。
- 来料、产品报检单弃审走 `VoucherOperate(…, "unconfirm", …)`（同删除前的弃审，U8 自己提交，预演只做校验）；U8 不拒绝重复弃审，由桥在调用前核对。回读同删除。
- 来料、产品报检单的删除走 `VoucherOperate` 的 `delete`，传入从视图读出的整张单据（空白 DOM 会被 U8 拒绝）；其他报检单 `GetTheVoucher` 载入后 `DelVoucher`，已审核的先 `UnAuditVoucher`。桥先在单据锁下查完条件，调用后在新连接上确认表头已不在。
- 报检单生单在桥的事务里：U8 先回写来源累计数再校验，校验失败时已加上的来源累计数随事务回滚。
- 并发锁：来料、产品报检单的生单、删除、弃审都锁 `new:<类型>`（`new:qm_incoming_inspect` / `new:qm_product_inspect`），与合并检验串行。
- 来料、产品报检单的表头、表体按固定列取，列名同 U8 单据模板。
- 列名对照：来料报检单的来源 `id` 是 `PU_ArrivalVouch.ID`；换算后的件数写 `FNUM`。

</details>
