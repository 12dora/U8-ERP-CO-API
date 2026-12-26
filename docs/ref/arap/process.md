---
title: 转账、并账与红票对冲
summary: 应收冲应付、并账、红票对冲，以及处理的取消与处理记录列表。
---

对应 U8 应收（应付）款管理「转账」里的三种处理，以及「其他处理 → 取消操作」。

| 接口 | 作用 | 处理方式 / 处理号 |
| --- | --- | --- |
| [`arap/transfer`](#transfer) | 应收冲应付（`AR`）、应付冲应收（`AP`） | `9I` `YCFAP…` / `9J` `FCYAR…` |
| [`arap/merge`](#merge) | 并账：将单据在一个往来单位名下的余额并入另一个 | `BZ` `BZAR…` / `BZAP…` |
| [`arap/red_offset`](#red-offset) | 红票对冲：红字单据冲抵蓝字单据 | `9N` `HRAR…` / `HPAP…` |
| [`arap/process/cancel`](#process-cancel) | 按处理号整批取消一次处理 | — |
| [`arap/process/list`](#process-list) | 列出往来明细里的处理行 | — |

三种处理都写往来明细的处理行并回写发票累计核销，在同一事务里核对余额，不符回滚 409 `u8_rejected`。

三者都返回处理号 `cancel_no`：取消用 [`arap/process/cancel`](#process-cancel)，制单用 [`arap/process/voucher`](voucher.md#process-voucher)。预演（`dry_run`）为 `rollback` 模式。

处理日期取登录日期 `date`（缺省今天），须在本系统（转账为应收、应付双方）未结账的期间内，且不早于单据日期和系统启用日期。

## 单据项 {#items}

三个处理接口的单据数组（`ar_lines`、`ap_lines`、`lines`、`red`、`blue`）都用同一种项 `{type, id, line_id?, amount}`：

| 字段 | 说明 |
| --- | --- |
| `type` | U8 单据类型代码。应收一侧 `26` / `27`（销售发票）、`R0`（应收单）；应付一侧 `01` / `02` / `03`（采购发票）、`P0`（应付单）。收付款单（`48` / `49`）不收，其核销用 [核销](writeoff.md) |
| `id` | 单据号 |
| `line_id` | 可选，发票表体行。省略时按行主键从小到大依次分摊。应收单、应付单按整单，不能带 |
| `amount` | 原币，大于 0、不超过 1000000000000、最多两位小数 |

| 项 | 说明 |
| --- | --- |
| 通用限制 | 同一单据行不能重复，同一单据不能既整单又按行。每侧 1 到 50 项。`digest` 最多 120 个字符。 |
| 红票对冲例外 | U8 的对冲组件按整张单据从第一行起分摊，`line_id` 只校验属于该发票，同一张单据的各项合并成一项，响应的 `red_rows` / `blue_rows` 列出实际落账的行。同一单据（单号不分大小写）不能同时出现在 `red` 和 `blue`，不论行。 |

**共同错误**：404 `not_found` 单据不存在；409 `workflow_enabled` 单据受审批流控制；409 `state_mismatch` 单据未审核、往来单位或币种不符、余额不足、日期早于单据日期或系统启用日期、期间已结账；U8 拒绝时 409 `u8_rejected`（带回 U8 原文）。各接口另有的情形见各节。

## 应收冲应付、应付冲应收 {#transfer}

用同一往来对象的应收余额抵应付余额。

```op
POST arap/transfer
flag: AR, AP
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "flag": "AR", "customer": "C900001", "vendor": "V900001",
 "ar_lines": [{"type": "26", "id": "0000000007", "amount": 100.00}],
 "ap_lines": [{"type": "P0", "id": "0000000008", "amount": 100.00}]}
```

```json 响应
{"ok": true, "acc": "801", "flag": "AR", "style": "9I", "cancel_no": "YCFAP0000000000001", "date": "2026-09-28",
 "customer": "C900001", "vendor": "V900001", "currency": "人民币", "amount": 100.00, "digest": "应收冲应付",
 "ar_rows": [{"type": "26", "id": "0000000007", "doc_id": 4001, "amount": 100.00, "amount_native": 100.00, "remaining": 13.00}],
 "ap_rows": [{"type": "P0", "id": "0000000008", "doc_id": 2002, "amount": 100.00, "amount_native": 100.00, "remaining": 0.00}]}
```

| 项 | 说明 |
| --- | --- |
| 参数 | `flag`：`AR` 应收冲应付（`9I`），`AP` 应付冲应收（`9J`），也是登录子系统。`customer`、`vendor`、`ar_lines`、`ap_lines` 都必填，两侧 `amount` 合计须相等。 |
| 币种与摘要 | `currency` 省略为本位币，各单据须同币种；外币两侧折合本币不等 409 `state_mismatch`。`digest` 省略用 U8 的缺省摘要。 |
| 响应 | `ar_rows` / `ap_rows` 每项：`type`、`id`、`doc_id`（整单时省略 `line_id`）、`amount`（原币）、`amount_native`（本币）、`remaining`（处理后的余额）。 |
| 权限 | 应收冲应付 `AR050502`、应付冲应收 `AP050502`；上级「转账」`AR0505` / `AP0505` 同样放行。数据权限按各单据的往来单位、部门、业务员。 |

## 并账 {#merge}

将若干单据在往来单位 `from` 名下的余额并入 `to` 名下。

```op
POST arap/merge
flag: AR, AP
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "flag": "AR", "from": "C900001", "to": "C900002",
 "lines": [{"type": "26", "id": "0000000007"}]}
```

```json 响应
{"ok": true, "acc": "801", "flag": "AR", "cancel_no": "BZAR0000000000001", "date": "2026-09-28",
 "from": "C900001", "to": "C900002", "currency": "人民币", "digest": "并账", "amount": 113.00,
 "rows": [{"type": "26", "id": "0000000007", "doc_id": 4001, "amount": 113.00, "amount_native": 113.00,
           "remaining": 113.00, "from_remaining": 0.00, "to_remaining": 113.00}]}
```

| 项 | 说明 |
| --- | --- |
| 参数 | `flag`（`AR` / `AP`）、`from`（并出）、`to`（并入，不能与 `from` 相同）、`lines` 必填；`lines` 的类型随 `flag`，`amount` 可省略，表示并入该单据或行在 `from` 名下的全部余额。`digest` 省略为「并账」。 |
| 写入 | 并账每张单据（行）写一对 ± 处理行，单据本身不改。`line_id` 照给的行落账。 |
| 响应 | `rows` 每项同转账，另有 `from_remaining`、`to_remaining`；`amount` 是合计。 |
| 错误 | 另有 409 `state_mismatch`：单据不属于 `from`；一次超过 500 行。 |
| 权限 | 并账 `AR050504` / `AP050504`；上级「转账」同样放行。数据权限按各单据的往来单位、部门、业务员，并另按 `from`、`to`。 |

## 红票对冲 {#red-offset}

用同一往来单位的红字单据冲抵蓝字单据。

```op
POST arap/red_offset
flag: AR, AP
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "flag": "AR", "partner": "C900001",
 "red": [{"type": "26", "id": "0000000009", "amount": 50.00}],
 "blue": [{"type": "26", "id": "0000000007", "amount": 50.00}]}
```

```json 响应
{"ok": true, "acc": "801", "flag": "AR", "cancel_no": "HRAR0000000000001", "amount": 50.00,
 "red_rows": [{"type": "26", "id": "0000000009", "doc_id": 4003, "amount": 50.00, "amount_native": 50.00, "remaining": 0.00}],
 "blue_rows": [{"type": "26", "id": "0000000007", "doc_id": 4001, "amount": 50.00, "amount_native": 50.00, "remaining": 63.00}]}
```

| 项 | 说明 |
| --- | --- |
| 参数 | `flag`、`partner`（客户或供应商，必填）、`red`、`blue` 必填，类型随 `flag`，两侧合计须相等，同一单据不能同时出现在两侧。`currency` 省略为本位币。`digest` 在 U8 组件不收时忽略。 |
| 响应 | `red_rows` / `blue_rows` 每项同转账。其中 `id` 是账套里存的单据号（单号不分大小写，请求传入其他大小写时此处不照搬请求）：对应请求行时请不分大小写比较单号，或用 `doc_id`。 |
| 错误 | 另有 409 `state_mismatch`：红蓝方向不正确。 |
| 权限 | 红票对冲 `AR050503` / `AP050503`；上级「转账」同样放行。数据权限按各单据的往来单位、部门、业务员。 |

## 取消处理 {#process-cancel}

按处理号整批取消一次应收应付处理。

```op
POST arap/process/cancel
flag: AR, AP
off: partial
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "flag": "AR", "cancel_no": "YCFAP0000000000001"}
```

```json 响应
{"ok": true, "acc": "801", "flag": "AR", "cancel_no": "YCFAP0000000000001", "style": "9I",
 "ar_rows": 1, "ap_rows": 1,
 "items": [{"ledger": "AR", "type": "sale_invoice", "id": 4001, "code": "0000000007", "line_id": null,
            "partner": "C900001", "debit": 0, "credit": 100.00}],
 "restored": [{"ledger": "AR", "type": "sale_invoice", "id": 4001, "code": "0000000007", "line_id": null,
               "amount": 100.00, "remaining": 113.00}]}
```

| 项 | 说明 |
| --- | --- |
| 请求 | `flag` 是登录子系统；`cancel_no` 的前缀见 [处理号一览](#process-codes)。核销（`HXAR` / `HXAP`）用 [取消核销](writeoff.md#cancel)，汇兑损益用 [`arap/exchange_gain/cancel`](bad-debt-fx.md#exchange-gain-cancel)。 |
| 响应 | `items` 是删除的处理行按（账、单据、行、往来单位）汇总的借贷原币；`restored` 是加回了余额的收付款单行、应收应付单（取消后的余额）。发票累计核销的回写不列。 |
| 票据处理 | 取消票据处理加回票据余额和分包票据的可用区间、删票据处理行。已制单须先 [`arap/voucher/delete`](voucher.md#voucher-delete)。 |
| 退回与背书 | 取消退回（`CLAR` / `CLAP`）另删它生成的应收（应付）单；该单已被核销、转账等引用时 409，先取消那些处理。取消背书（`PJBAR`）另加回被背书供应商的应付单据余额。 |
| 权限 | 「其他处理 → 取消操作」`AR0807` / `AP0807`；数据权限按往来单位、部门、业务员。 |
| 默认关闭的批次 | 默认关闭的批次（`PJJAP`、`CLAP`、`HZAR`）的取消受限，见 [写入开关](../../guide/writes.md#enable-writes)。 |

**坏账处理的取消**（`flag=AR`，`cancel_no` 为 `HZAR…`）：按处理号判断种类（往来明细里的 `9G` / `9H` 行，或参数行的处理号对应 `9F`）。处理所在会计年度、期间按处理日期在会计期间表里查。

| 种类 | 取消的动作 |
| --- | --- |
| 通用条件 | 未制单（`9F` 看参数行的 `cPZID`）；处理所在月份应收未结账；`9G` / `9H` 涉及的单据在本次之后没有审核登记以外的处理 |
| `9G` 坏账发生 | 加回单据余额和坏账准备余额 |
| `9H` 坏账收回 | 删处理行、收款单余额复原、坏账准备余额减回，撤销收款单审核（见下） |
| `9F` 计提 | 参数行 `iRemainAmount` 减去 `iJtAmount`，`iJtAmount`、`dJtDate` 清空（同 U8）；该年度有多行参数时 409。U8 一个年度只在参数行上记最后一次计提的处理号，`iJtAmount` 是累计数，所以只能取消该年度最后一次计提，且会将同一年度的全部计提一并冲销；前一次计提不能单独取消（409） |

**`9H` 撤销收款单审核**：

| 项 | 规则 |
| --- | --- |
| 收款单有审核行 | 用 U8 收款单弃审组件撤销审核（删审核行和审核人）；审核所在期间已结账 409 |
| 收款单没有审核行 | 如 U8 客户端做的坏账收回：清除收款单的审核人和审核日期 |
| 核对 | 收款单未审核、余额已复原、没有往来明细，否则回滚 409 `u8_rejected` |
| 409 | 收款单号不唯一、收款单已制单、收款单另有其他往来明细 |

坏账取消的响应另有 `amount`（本币）、`remain_before`、`remain_after`、`fiscal_year`。

## 处理号一览 {#process-codes}

处理号用于取消和制单。

| 前缀 | 处理 | 处理方式 | `flag` | 取消 | 制单 |
| --- | --- | --- | --- | --- | --- |
| `HXAR` / `HXAP` | 核销 | `9P` | AR / AP | [`arap/writeoff/cancel`](writeoff.md#cancel) | 是（`HX`，须开启 `bHXNeedZd`） |
| `YCFAP` / `FCYAR` | 应收冲应付 / 应付冲应收 | `9I` / `9J` | AR / AP | 是 | 是（来源 `ZZ`） |
| `BZAR` / `BZAP` | 并账 | `BZ` | AR / AP | 是 | 是（`BZ`） |
| `HRAR` / `HPAP` | 红票对冲 | `9N` | AR / AP | 是 | 是 |
| `SYRAR` / `SYPAP` | 汇兑损益 | `9M` | AR / AP | [`arap/exchange_gain/cancel`](bad-debt-fx.md#exchange-gain-cancel) | 是（`SY`，须 `pl_code`，默认关闭） |
| `PJJAR` | 票据结算 | `9A` | AR | 是 | 是（`PJ`） |
| `PJTAR` | 票据贴现 | `9D` | AR | 是 | 是（`PJ`，可给 `expense_code`） |
| `PJBAR` | 票据背书 | `9E` | AR | 是（另加回被背书供应商的应付单据余额） | 是（`PJ`） |
| `CLAR` | 票据退回（U8 客户端或 [`notes/process`](notes.md#process) 做的） | `9C` | AR | 是（另删它生成的应收单） | 是（`PJ`） |
| `PJJAP` | 应付票据结算（默认关闭） | `9A` | AP | 是 | 是（`PJ`，借应付票据、贷银行，缺省类别「付」） |
| `CLAP` | 应付票据退回（默认关闭） | `9C` | AP | 是（另删它生成的应付单） | 是（`PJ`，借应付票据、贷应付账款） |
| `HZAR` | 坏账发生 / 收回 / 计提（默认关闭） | `9G` / `9H` / `9F` | AR | 是（计提只取消该年度最后一次） | 是（`JT`，同一种坏账处理） |

## 处理记录列表 {#process-list}

列出一侧往来明细里的处理行，可用作事件源。

```op
POST arap/process/list
flag: AR, AP
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "flag": "AR", "changed_since": 0, "limit": 100}
```

```json 响应
{"ok": true, "flag": "AR", "next": 90001, "watermark": "90001", "ident": "90003",
 "open_periods": [{"year": 2026, "period": 9}], "last_closed": {"year": 2026, "period": 8},
 "items": [{"id": 90001, "flag": "AR", "style": "9P", "code": "HXAR0000000000001", "vouch_type": "48", "vouch_id": "0000000123",
            "co_vouch_type": "26", "co_vouch_id": "0000000007", "partner": "C900001", "line_id": null,
            "debit_f": "0.00", "credit_f": "6.00", "pz_id": null, "reg_date": "2026-09-28", "period": 9, "fiscal_year": 2026}]}
```

| 项 | 说明 |
| --- | --- |
| 范围 | 只读，只查数据库，不调用 U8 组件。登录子系统是 `flag`。列出核销、应收冲应付、应付冲应收、并账、红票对冲、汇兑损益、票据等处理行，不含单据本身的审核行和没有处理号的行。 |
| 权限 | 功能权限「取消操作」`AR0807`、「应收核销明细表」`AR060107` 或「选择收款」`AR0503`（应付 `AP0807` / `AP060107` / `AP0503`）。数据权限按往来单位、部门、业务员过滤行，过滤后仍返回 200。 |
| 事件源 | 用作事件源时，事件服务的操作员必须有全部往来数据权限：这条路由没有 403 / 404 的存在性证明，被过滤掉的批次和被取消的批次看起来一样。 |
| 公共响应 | 两种用法都返回 `open_periods`（该侧未结账的期间，年度不晚于登录年度）和 `last_closed`（最近一个已结账期间，没有为 null）。 |

**明细**（缺省）

| 参数 | 说明 |
| --- | --- |
| `changed_since` | 上一轮的 `watermark`（十进制字符串或整数），0 即全量 |
| `after` | 本轮上一页的 `next`（整数） |
| `limit` | 1 到 500，缺省 100 |
| `keys_only` | 每行只有 `id`、`flag`、`style`、`code` |
| `open_only` | 只要登记期间该侧未结账的行；`changed_since` 大于 0 时缺省 true |

| 项 | 说明 |
| --- | --- |
| 响应信封 | 按 `id` 升序：`items`、`next`、`watermark`、`ident`、`open_periods`、`last_closed` |
| 行字段：标识 | `id`（明细行主键）、`flag`、`style`（处理方式）、`code`（处理号）、`row_flag` |
| 行字段：单据 | `vouch_type`、`vouch_id`、`co_vouch_type`、`co_vouch_id`、`line_id`（发票行，0 为 null） |
| 行字段：对象与金额 | `partner`、`dept`、`person`；`debit_f`、`credit_f`（原币，字符串） |
| 行字段：期间与制单 | `reg_date`、`period`、`fiscal_year`；`pz_id`、`gl_sign`、`gl_no` |
| `fiscal_year` | `fiscal_year` 是处理所在的会计年度：`reg_date` 可能是单据日期（如红票对冲取所对冲单据的最大日期），早于处理所在期间；`period` 小于登记月份时（次年 1 月处理上年 12 月的单据）为登记年份加 1。归期间请用 `fiscal_year` 和 `period`，`open_only` 也按它判断。 |
| 增量 | 往来明细没有 rowversion，增量按 `id`。`watermark` 是查询前已提交可见的最大 `id`，`ident` 是表已分配到的最大行号（之后读取，不小于 `watermark`），均为十进制字符串。 |
| 增量回退 | 在途事务可能先获取较小编号、后提交，因此下一轮的 `changed_since` 须从 `watermark` 回退 `max(滞后量, ident − watermark)`，按批次的最小 `id` 去重。制单（`pz_id` 原地改写）和取消（删行）在明细里看不出来，用摘要比对。 |

**摘要**（`digest: true`）

| 参数 | 说明 |
| --- | --- |
| `fiscal_year` | 2000 到 2099，缺省登录年度 |
| `periods` | 1 到 12 个期间；省略时取该侧全部未结账期间（给了 `fiscal_year` 只取该年度） |
| `after` | 上一页的 `next`（字符串） |
| `limit` | 批数，1 到 500，缺省 500 |

| 项 | 说明 |
| --- | --- |
| 互斥参数 | 摘要不能带 `changed_since`、`keys_only`、`open_only`；明细也不能带 `fiscal_year`、`periods`。 |
| 批摘要 | 按（处理方式、处理号）排序，每批：`flag`、`style`、`code`、`min_id`、`max_id`、`pz`（未制单为 null）、`sum_d_f`、`sum_c_f`（原币合计，字符串）、`rows`、`fiscal_year`（批内最小的会计年度）、`partners`（往来单位编码，升序）。响应另有 `digest: true` 和 `periods`（实际汇总的期间 `[{year, period}]`）。 |
| `9F` 与 `9G` / `9H` | 坏账计提（`9F`）没有往来明细，只出现在摘要里（每个年度参数行一项，取最近一次计提），不在按 `id` 增量的明细里；坏账发生、收回（`9G` / `9H`）在明细里。 |

<details markdown="1"><summary>U8 实现</summary>

- 往来明细表的行主键是 `Auto_ID`（响应的 `id`）；`ident` 是 `IDENT_CURRENT`，`watermark` 是已提交可见的最大 `Auto_ID`。
- 应收冲应付、并账的处理行由接口按行写入，`line_id` 照给的行落账；发票累计核销经 U8 的回写组件。
- 红票对冲调用 U8 的对冲组件 `U8ApCancel.cLsCancel.AP_JZ_Red`（单号不分大小写，同一张单据的各项合并），每张单据一个 `redvouch` / `bluevouch`（金额为合并后的合计）。接口按行主键从小到大算出期望的逐行处理行，事务里与 U8 写入的 `9N` 行逐行核对。
- 并账每张单据（行）写一对 ± 处理行。
- `arap/process/list` 读线程池，只查数据库。

</details>
