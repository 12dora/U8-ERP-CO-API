---
title: 票据
summary: 应收票据、应付票据的列表、读取、登记、删除，以及结算、贴现、背书、退回。
types: ar_note, ap_note
---

对应 U8 应收（应付）款管理的「票据管理」。票据类型 `ar_note`（应收票据）、`ap_note`（应付票据）。

登记票据同时生成一张收款单（应付票据为付款单）；结算、贴现、背书、退回写票据处理行和往来明细，不制单。制单用 [`arap/process/voucher`](voucher.md#process-voucher)，取消用 [`arap/process/cancel`](process.md#process-cancel)，处理号前缀见 [处理号一览](process.md#process-codes)。

应收票据可直接使用。应付票据的登记、删除、结算、退回默认关闭，见 [写入开关](../../guide/writes.md#enable-writes)；应付票据只收结算和退回。

## 列表 {#list}

按主键列出票据表头，可筛选、增量、续读。

```op
POST vouchers/list
type: ar_note, ap_note
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "ar_note", "limit": 50}
```

```json 响应
{"ok": true, "type": "ar_note", "next": 3001, "watermark": "3001",
 "items": [{"id": 3001, "code": "0000000001", "doc_date": "2026-09-24"}]}
```

- 只读，参数与续读见 [单据通用规则](../../guide/vouchers.md#list)。票据类型只收 `vouchers/list`，读取用 `notes/get`。
- 按到期日查询用 [到期票据报表](../reports/arap.md)。

## 读取 {#get}

按主键或票据号读一张票据，含处理记录。

```op
POST notes/get
type: ar_note, ap_note
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "ar_note", "code": "PJ0001"}
```

```json 响应
{"ok": true, "type": "ar_note",
 "head": {"id": 3001, "code": "PJ0001", "flag": "AR", "doc_date": "2026-09-24", "expire_date": "2026-12-24",
          "partner_code": "C900001", "amount": "1000.00", "remainder": "1000.00", "settle_code": "301",
          "close_id": 1001, "opening": false},
 "subs": [], "subs_truncated": false}
```

- `id`（票据主键，即 `vouchers/list` 的 `id`）与 `code`（票据号，1 到 60 字）给且只给一个。
- 越权 403 `no_permission`，票据不存在 404 `not_found`（事件服务据此确认票据已删除）。权限同票据列表。
- 不含银行账号列。

**`head` 字段**

| 字段 | 说明 |
| --- | --- |
| `id`、`code`、`flag` | 主键、票据号、`AR` / `AP` |
| `doc_date`、`receipt_date`、`expire_date` | 签发日期、收票日期、到期日 |
| `partner_code`、`dw_name`、`dep_code`、`person_code`、`maker` | 往来单位、单位名称、部门、业务员、登记人 |
| `settle_code`、`currency`、`rate` | 结算方式、币种、汇率 |
| `amount`、`amount_local`、`remainder`、`remainder_local`、`interest_rate` | 票面金额、本币金额、余额、本币余额、利率 |
| `km_code`、`bank`、`digest` | 票据科目、出票银行、摘要 |
| `item_class`、`item_code`、`endorser` | 项目大类、项目、交票客户（应付为收票供应商） |
| `close_id`、`opening` | 关联的收付款单主键、是否期初 |
| `sub_package`、`sub_start`、`sub_end`、`change_type` | 分包标志、子票区间、换票类型 |
| `created_at`、`modified_at`、`ufts` | 创建、修改时间与行版本 |

**`subs` 处理记录**（按主键排序，最多 500 条，超出时 `subs_truncated` 为 true）

| 字段 | 说明 |
| --- | --- |
| `id`、`style`、`style_name` | 主键；处理方式 `9A` 结算、`9C` 退回、`9D` 贴现、`9E` 背书 |
| `date`、`amount`、`amount_local` | 处理日期、金额、本币金额 |
| `interest`、`expense`、`discount_rate` | 利息、费用、贴现率 |
| `bank`、`km_code` | 结算银行科目（背书时是被背书单位）、科目 |
| `operator`、`cancel_no` | 处理人、处理号 |
| `source_type`、`source_code`、`gl_ref` | 来源单据类型、单号、凭证号 |
| `sub_start`、`sub_end` | 子票区间 |

## 登记 {#create}

登记一张票据并生成对应的收款单（应付票据为付款单）。

```op
POST notes/create
flag: AR, AP
off: partial
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "flag": "AR", "note_no": "PJ0001",
 "settle_code": "301", "amount": 1000.00, "sign_date": "2026-09-24", "receipt_date": "2026-09-24",
 "expire_date": "2026-12-24", "customer": "C900001", "dept": "D901", "receiver": "示例公司"}
```

```json 响应
{"ok": true, "note_id": 3001, "note_no": "PJ0001", "receipt_id": 1001, "receipt_code": "0000000123",
 "amount": 1000.00, "customer": "C900001", "settle_code": "301", "sub_start": null, "sub_end": null,
 "receipt_verified": false}
```

**应收票据与应付票据的差异**

| 项 | 应收票据（`AR`） | 应付票据（`AP`，默认关闭） |
| --- | --- | --- |
| 往来单位字段 | `customer`（交票客户）；给 `vendor` 400 | `vendor`（收票供应商）；给 `customer` 400 |
| 生成的单据 | 收款单（`ar_receipt`），表体一行应收款 | 付款单（`ap_payment`），表体一行应付款 |
| `km`（表体科目） | 缺省基本科目，须是应收受控科目 | 缺省应付基本科目，须是应付受控科目 |
| `note_km`（票据科目） | 末级，缺省基本科目；与基本科目不同时不能是应收、应付受控科目，否则 400 | 省略取应付的票据科目设置，两者都没有 409「应付款管理没有设置票据科目…」 |
| 收票日期检查 | 应收启用日期、应收结账 | 应付启用日期、应付结账 |
| 响应 | `customer` | `vendor` |

**字段约束**

| 项 | 规则 |
| --- | --- |
| 必填 | `note_no`（不能已存在）、`settle_code`（结算方式即票据类型，如 301 银行承兑、302 商业承兑，末级）、`amount`（本位币票面金额）、`sign_date`、`receipt_date`（= 收款单日期）、`expire_date`、往来单位、`dept`（末级）、`receiver` |
| 可选 | `drawer`（出票人，缺省为往来单位名称）、`drawer_bank`（同时写入收款单）、`person`、`receive_bank`、`receive_account`、`km`、`digest`（缺省「票据登记」）、`note_km` |
| 分包票据 | `sub_start`、`sub_end` 成对给出（均不传为非分包票据）：1 到 15 位正整数，`sub_end` 不小于 `sub_start`，每个号 0.01 元 |
| 分包区间金额 | `(sub_end − sub_start + 1)` 须等于 `amount × 100`，否则 400 `bad_request`（`field` 为 `sub_end`），如「子票区间与金额不符：区间 N 张 = X.XX 元，票面 Y.YY（每张子票 0.01 元）」 |
| 分包写入 | 另写分包标志、子票区间和一行整段可用区间（金额 = 票面） |
| 日期 | 签发、收票日期不晚于登录日期；到期日、收票日期不早于签发日期；收票日期在会计期间内、不早于启用日期、所在期间应收（应付）未结账 |
| 权限 | 「票据录入」`AR0504`（应付 `AP0504`）；数据权限按客户（供应商）、部门、业务员 |

**错误**

| 状态 | 情形 |
| --- | --- |
| 409 `state_mismatch` | 票据号已存在；已有收款单使用该票据号（含分包后缀，补零也算）；以该票据号加子票区间为票据号的收付款单超过 200 张，无法核对是否重号；票据已有残留的可用区间行；期间已结账；没有设置票据科目 |
| 400 `bad_request` | 子票区间与金额不符；字段不合法 |

- 登记在一个事务里完成，任一步失败整笔回滚。
- 生成的收款单未审核：`receipt_verified` 恒为 false。先用 [`vouchers/verify`](receipts.md#verify) 审核，再做 [票据处理](#process)。
- 这个收款单可以弃审，条件：票据号与来源号一致、来源票据指向本单、票据不是期初、没有处理记录、余额等于票面、未换票。不满足 409 `state_mismatch`，如「票据 X 已有处理记录（结算、贴现、背书等），不能弃审其收款单」。它不能修改、删除，删除走 [`notes/delete`](#delete)。

## 删除 {#delete}

删除登记后尚未处理的票据及其收款单（应付票据为付款单）。

```op
POST notes/delete
flag: AR, AP
off: partial
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "flag": "AR", "note_no": "PJ0001"}
```

```json 响应
{"ok": true, "note_id": 3001, "note_no": "PJ0001", "receipt_id": 1001, "receipt_code": "0000000123",
 "sub_start": null, "sub_end": null, "deleted": true}
```

- `note_no` 与 `id`（`Auto_ID`）二选一。应付票据默认关闭。
- 仅删除登记后尚未处理的票据：非期初、无处理记录、未换票、余额等于票面。分包票据的可用区间仍是登记时的整段（非分包票据不能有可用区间行）；U8 客户端登记的分包票据同样可删。
- 它的收款单（付款单）须未审核、未制单、未核销、没有往来明细、不在审批流中。来自票据的收付款单不可经 `vouchers/delete` 删除，本接口为唯一入口。
- 功能权限「票据删除」`AR2403`（应付 `AP2403`）。

## 票据处理 {#process}

票据的结算、贴现、背书和退回。

```op
POST notes/process
flag: AR, AP
action: settle, discount, endorse, return
off: partial
```

<!-- params -->

| `op` | 处理 | 处理方式 | 处理号前缀 | 专用字段 |
| --- | --- | --- | --- | --- |
| `settle` | 托收 / 结算 | `9A` | `PJJAR`（应付 `PJJAP`） | `bank_code`（必填，末级银行科目）、`bank_name`（缺省科目上级名称） |
| `discount` | 贴现 | `9D` | `PJTAR` | 同上，另有 `expense`（贴现息、手续费）、`interest`（票据利息）、`rate`（贴现率 %，最多六位小数） |
| `endorse` | 背书冲应付 | `9E` | `PJBAR` | `vendor`（被背书的供应商）、`ap_lines`（1 到 50 项 `{type, id, line_id?, amount}`，`01` / `02` / `03` / `P0`，不收付款单 `49`） |
| `return` | 退回 | `9C` | `CLAR`（应付 `CLAP`） | 无 |

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "flag": "AR", "op": "settle",
 "note": "PJ0001", "bank_code": "1002", "amount": 1000.00}
```

```json 响应
{"ok": true, "cancel_no": "PJJAR0000000000001", "style": "9A", "op": "settle", "date": "2026-10-24",
 "note": {"id": 3001, "code": "PJ0001", "partner": "C900001", "partner_name": "示例客户"},
 "amount": 1000.00, "remaining": 0.00, "bank_code": "1002", "bank_name": "银行存款"}
```

**规则**

| 项 | 说明 |
| --- | --- |
| 公共字段 | `note`（票据号字符串，或 `Auto_ID` 整数）；可选 `amount`（本位币）、`sub_start` / `sub_end`、`digest` |
| `amount` 省略 | 背书取 `ap_lines` 合计，其余取票据余额，分包票据取第一段可用区间。可以部分处理，退回除外。分包票据的 `sub_start` / `sub_end` 成对给出，同时给 `amount` 时须一致 |
| 校验 | 传入非当前 `op` 使用的专用字段时返回 400。贴现净额 = 金额 + `interest` − `expense`，须大于 0；背书的 `ap_lines` 合计须等于背书金额 |
| 日期 | 处理日期即登录日期，须在应收（背书另查应付）未结账的期间内，不早于签发、收票日期；登记生成的收款单须已审核 |
| 应付票据 | `flag=AP`（默认关闭）只收 `settle`、`return`；贴现、背书 400「U8 应付票据没有贴现、背书功能，只支持结算（settle）、退回（return）」 |

**功能权限**（都另收「票据录入」`AR0504` / `AP0504`；数据权限按票据的客户、供应商、部门、业务员，背书另按每张应付单据）

| 处理 | 应收 | 应付 |
| --- | --- | --- |
| 结算 | 「票据结算」`AR240203` 或「票据收款」`AR240201` | `AP240203` 或「票据付款」`AP240201` |
| 贴现 | `AR240205` | — |
| 背书 | `AR240206` | — |
| 退回 | 「票据退票」`AR240207` 或「票据转出」`AR240202` | 「票据转出」`AP240202` |

**响应字段**

| 字段 | 说明 |
| --- | --- |
| `cancel_no`、`style`、`op`、`date` | 处理号、处理方式、操作、处理日期 |
| `note` | `id`、`code`、`partner`、`partner_name` |
| `amount`、`remaining` | 处理金额、处理后的票据余额 |
| `sub_start`、`sub_end`、`digest` | 子票区间、摘要 |
| `bank_code`、`bank_name` | 结算、贴现 |
| `net`、`expense`、`interest`、`rate` | 贴现 |
| `vendor`、`ap_rows` | 背书；`ap_rows` 每张应付单据行：`type`、`id`（单据号）、`doc_id`（单据主键）、`line_id`（发票行，整单为 `null`）、`amount`、`remaining` |
| `r0_id`、`r0_code`（应付为 `p0_id`、`p0_code`） | 退回生成的应收单（应付单） |

**退回**：将票据（分包票据须为剩余的全部可用区间）退还客户（应付票据退还供应商），并生成一张应收单（`R0`；应付为应付单 `P0`）重新挂上应收（应付）款。

| 项 | 应收票据退回 | 应付票据退回 |
| --- | --- | --- |
| 生成的单据 | 应收单（`R0`），往来单位是票据的客户，部门、业务员取票据，表头摘要「转出票据{票据号}」 | 应付单（`P0`） |
| 科目 | 登记收款单应收款行的应收控制科目（没有时取基本科目） | 登记付款单应付款行的应付控制科目（没有时取应付基本科目） |
| 往来明细 | 应收单借方一行、票据贷方一行，缺省摘要「退回{客户名称}电子承兑」 | 应付单贷方一行、票据借方一行 |
| 保存后 | 补写处理标记、余额 0、审核人（操作员）和审核日期（退回日期）；登记时的收款单不动 | 同左 |

这张应收（应付）单不能经 `vouchers/verify` 审核、弃审（409「单据由票据退回等处理生成，不能审核或弃审」），只能取消退回。

**错误**

| 状态 | 情形 |
| --- | --- |
| 404 `not_found` | 票据、科目、供应商不存在 |
| 409 `state_mismatch` | 外币票据、已换票、已退回、余额不足、子票区间不可用、收款单未审核、科目不是末级银行科目、期间已结账、票据在 U8 客户端被占用；退回日期早于票据已有的处理；分包票据没有退回全部可用区间（「分包票据退回须退回全部可用区间…」，可用区间不止一段时请在 U8 客户端退回）；取不到应收控制科目或应收单模板 |
| 409 `u8_rejected` | U8 拒绝保存应收单 |
| 504 `outcome_unknown` | 提交后回读不符 |

- 预演（`dry_run`）为 `rollback` 模式。退回时 U8 取过的应收单号、主键计数不退，正式执行时跳号。

<details markdown="1"><summary>U8 实现</summary>

- U8 的票据组件、票据处理窗体没有可调用的无界面接口。接口按 U8 的写入结果，在请求连接的一个事务里完成：登记 = 检查 → 加锁复查票据号 → 写票据（票据科目取基本科目，交票客户、出票人、票面、余额、登记人等同 U8 登记的当期票据）→ 经收款单新增的同一条路径生成收款单（48），标成票据来源（来源票据号即票据号，分包票据是「票据号-起-止」）→ 回写票据的关联收款单 → 核对 → 提交。
- 标记：生成的收款单 `cSrcFlag='C'`、`cCoVouchType='50'`。分包票据的写法见 [U8 注意事项](../../u8-notes.md)。
- 删除：在一个事务里锁住票据并确认未被修改，删收款单、可用区间、保证金、付款申请明细和票据，核对后提交。
- 处理：写票据处理行（`AP_Note_Sub`）、票据余额、往来明细、分包票据的可用区间，提交前后核对；退回另调 U8 应收单（应付单）组件。
- 锁键：登记 `note:AR` + `new:ar_receipt`（应付 `note:AP` + `new:ap_payment`），删除 `note:AR` + `arap:writeoff:AR`（应付 `arap:writeoff:AP`），处理 `arap:writeoff:AR`（背书另加 `arap:writeoff:AP`，退回另加 `new:ar_bill`；应付退回 `new:ap_bill`）。

</details>
