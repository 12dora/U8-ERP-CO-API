---
title: 销售发票
summary: 按发货单开具的销售发票，复核后进入应收款管理审核。
types: sale_invoice
---

销售发票（`sale_invoice`）分专用发票（`cvouchtype` 26，缺省）和普通发票（27）。蓝字发票参照[发货单](dispatch.md)生成，红字发票参照[退货单](sale-return.md)生成，也可红冲已复核的蓝字发票；账套允许时可先开票（无来源新增，蓝字、红字都收，复核时 U8 生成发货单或退货单）。

发票有两道审核：销售复核（`verify`，状态列 `cChecker`）和应收审核（`arap_verify`，进入应收款管理，不生成凭证）。应收已审核的发票须先应收弃审，方可弃复。

行主键 `line_id` 和生单时的 `source_line_id` 是 `SaleBillVouchs.AutoID`，主键是 `SaleBillVouch.SBVID`。通用规则见[单据通用规则](../../guide/vouchers.md)。

## 读取 {#load}

按主键读取销售发票的表头、表体和审核状态。

```op
POST vouchers/load
type: sale_invoice
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "sale_invoice", "id": 1000421}
```

```json 响应
{"ok": true, "type": "sale_invoice", "id": 1000421, "code": "0000000421",
 "head": {"ccuscode": "C900001", "cvouchtype": "26", "ddate": "2026-01-20"},
 "lines": [{"autoid": "1000700", "idlsid": "1000654", "cinvcode": "I0001", "iquantity": "5"}],
 "state": {"verified": true, "verifier": "op001", "verified_at": "2026-01-20",
           "arap_verified": false, "arap_verifier": "", "arap_verified_at": "", "gl_voucher": false}}
```

- `state.verified` 是销售复核；另带应收审核状态 `arap_verified`、`arap_verifier`、`arap_verified_at` 和 `gl_voucher`（任一明细行已有凭证号）。
- 表头、表体另带扩展自定义项列（小写，表头 `chdefineN`、表体 `cbdefineN`）。返回结构见[读取](../../guide/vouchers.md#load)。

## 列表 {#list}

按条件分页列出销售发票表头。

```op
POST vouchers/list
type: sale_invoice
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "sale_invoice",
 "filter": {"cus_code": "C900001", "verified": true}, "limit": 100}
```

```json 响应
{"ok": true, "type": "sale_invoice",
 "items": [{"id": 1000421, "code": "0000000421", "doc_date": "2026-01-20", "cus_code": "C900001",
            "verified": true, "tax_invoice_no": null, "amount": 565, "open_amount": 565, "settled": false}],
 "next": null, "watermark": "1234567"}
```

- 附加列 `tax_invoice_no`（账套配置的数电 / 金税发票号列，未配置或空为 null；操作员无权看该列时为 null）、`amount`（本币价税合计 `iNatSum` 之和）、`open_amount`（本币未核销金额）、`settled`（可见行未核销金额为 0 时 true）。
- `amount`、`open_amount`、`settled` 只含操作员有存货、仓库记录权限的明细行；无权看任何明细行，或无权看金额字段（`iNatSum` 与 `iMoneySum`）时三项为 null。
- [查询](../../guide/vouchers.md#search)支持按 `settled` 筛选，`code_like` 同时匹配发票号列。过滤、增量和续读见[列表](../../guide/vouchers.md#list)。

## 新增 {#create}

先开票：无来源新增一张未复核的销售发票；复核时 U8 按发票生成已审核的发货单（红字发票生成退货单），弃复时删除。参照发货单开票见[参照生单](#generate)。

```op
POST vouchers/create
type: sale_invoice
```

<!-- fields create -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "sale_invoice",
 "head": {"ccuscode": "C900001", "cstcode": "01", "cdepcode": "D901", "cvouchtype": "26"},
 "lines": [{"cwhcode": "W01", "cinvcode": "I0001", "iquantity": 5, "itaxunitprice": 113}]}
```

```json 响应
{"ok": true, "type": "sale_invoice", "id": 1000421, "code": "0000000421",
 "state": {"verified": false, "verifier": "", "verified_at": ""}, "lines": 1}
```

- 表头 `red` 为 `true` 时新增红字发票：`iquantity`、单价仍传正数，由接口将数量写为负数；保存后核对行数和数量，不符回滚并 409 `u8_rejected`。
- 账套选项「普通销售必有订单」（`SA.bMustSO_ptxs`）为真时蓝字 409 `state_mismatch`，消息为「…不能无来源录入销售发票」；红字只在同时打开「退货必有订单」（`SA.bMustSO_thbydd`）时由 U8 拒绝，409 `u8_rejected`。
- 保存后已有 U8 生成的发货单时，响应另给它的主键 `dispatch_id`；通常复核后才有，响应里没有这一项。删除发票时接口在同一事务里核对没有留下这样的发货单，还在就回滚 409「先开票生成的发货单未随发票删除，请到 U8 客户端处理」。
- 币种、部门、字段规则和 400 提示同[发货单新增](dispatch.md#create)；表头 `cvouchtype` 收 26、27。

## 修改 {#update}

修改未复核、应收未审核的销售发票（蓝字；参照退货单、红冲蓝字、先开票的红字）：改表头、改开票数量或单价/价税合计/税率/折扣、删行，或新增参照同一来源单据的行。

```op
POST vouchers/update
type: sale_invoice
```

<!-- fields update -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "sale_invoice", "id": 1000421,
 "head": {"cmemo": "示例备注"},
 "lines": [{"op": "update", "line_id": 1000700, "iquantity": 4}]}
```

```json 响应
{"ok": true, "type": "sale_invoice", "id": 1000421, "code": "0000000421",
 "state": {"verified": false, "verifier": "", "verified_at": ""}, "lines": 1}
```

- 开票数量可在来源剩余可开票数量内增减，超过 409；已关联销售出库行时同样受出库行数量限制。红字发票及混开发票的退货行 `iquantity` 填正数，接口按行方向写负数。
- 表头 `ddate`：蓝字和参照退货单的红字发票都重算立账字段。表头 `itaxrate`：级联至全部未删行；行上单独传 `itaxrate` 须与最终表头税率一致，否则 400。
- 表体定价字段：每行最多一个驱动键 `itaxunitprice` / `iunitprice` / `isum` / `kl` / `kl2` / `idiscount`，另可配 `iquotedprice`、`itaxrate`，由接口调用 U8 重算。
- 表头发票类型 `cvouchtype`（`26`/`27`）不能修改（400）。通用规则见[生单来的单据](../../guide/vouchers.md#update-sourced)。
- 回写核对：发货行 / 退货行 `iSettleQuantity`、订单行 `iKPQuantity` 与 `iKPMoney`、关联出库行 `fSettleQty`（未关联的蓝字出库行须不变），以及改价或新增行的原币 / 本币金额与定价键。
- 修改后的表体行数超过 2000 行且多于原行数时返回 400（`field` 为 `lines`）。
- 新增行（`op: add`）只能参照本发票已有的来源发货单（蓝字）或已开票退货单（红字，`bneedbill=1`），客户、业务类型、币种、汇率、税率与重复立账校验同生单。
  - 必填 `source_line_id`（`iDLsID`，不能重复本单已有行）和 `iquantity`（正数）；可选 `cmemo`、定价、税率、折扣字段和 `cdefine22`–`cdefine37`。
  - 出库关联规则同生单：蓝字挂蓝字出库，红字挂红字出库，没有匹配的出库时清空该行的出库关联。
- 只支持未复核、应收未审核的发票：蓝字、参照退货单生成的红字、红冲蓝字发票生成的红字、先开票（蓝字和红字）。其他红票 400「红字销售发票只支持参照退货单、红冲蓝字发票和先开票的」。
  - 红冲生成的红字发票：增加数量不超过所冲蓝字行的剩余（409「超过可生单数量」），`ddate` 不早于蓝字发票日期（400）；行与蓝字行的关联不变。
  - 先开票和红冲的发票不能新增行（400），先开票的发票已生成发货单时不能改单号（409）。
  - 复核后又弃复、已复核开票数量没有退回时 409（同删除）。
- `iDisp=1` 的发票有行没有发货单 / 退货单来源（`iDLsID` 为空）时 409「发票行没有发货单来源，不能修改」。蓝字发票已被红冲 409「蓝字发票已被红冲，请先删除红字发票」。
- 已复核的发票须先弃复方可修改；只需修正行的税额拆分用[税额拆分修正](#tax-fix)。
- 表头可带 `csbvcode` 改单号，见[改单号](#update-code)。

### 改单号 {#update-code}

表头可带 `csbvcode`，将未复核、应收未审核的蓝字销售发票的单号改为给定的值。用于删除旧发票、重新生成之后沿用旧单号。

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "sale_invoice", "id": 1000422,
 "head": {"csbvcode": "0000000421"}}
```

- 值是字符串，去首尾空白后 1 到 30 个字符，不含空白和「|」，否则 400（`field` 为 `head.csbvcode`）。可以只改单号，也可以与其他表头字段、行一起改。
- 等于当前单号时不改。只给了这个、没有别的修改时不调用 U8，直接返回单据（已复核的发票也是 200）。
- 编号规则按发票类型取：专用发票卡片 `07`，普通发票卡片 `13`。完全自动编号 409 `code_auto_only`；完全手工编号和「手工改动，重号时自动重取」可以改。
- 单号已被同一发票类型的其他销售发票使用，或在应收往来明细里已是同类型发票的单号：409 `code_taken`。专用发票与普通发票可以同号。保存前在事务里加锁再查一次。
- 流水号检查同[发货单](dispatch.md#update-code)：409 `code_unissued`。合同号式的单号（总长与定长编号规则不同）不受影响。完全手工编号也检查：单号改成 U8 下一个建议号会导致之后不传单号的生单持续被拒绝，见 [U8 行为说明](../../u8-notes.md)「改单号」。
- 总账里已有引用原单号或新单号、往来明细却没有回写的应收凭证时 409 `state_mismatch`，先处理那张凭证（同[制单](../arap/voucher.md#voucher)的检查）。
- 调用 U8 之前在事务里锁住发票再核对一次：刚被其他会话改号、复核或应收审核的 409 `state_mismatch`，重新读取后再改。
- 不支持：红字发票 400「红字销售发票不能改单号」；先开票已生成发货单的、无发货单来源、已被红冲的蓝字发票按上面的规则 409；现结的发票 409「现结的销售发票不能改单号」；应收往来明细里已有本发票的行 409；已复核、应收已审核 409 `state_mismatch`。
- 只改 U8 单号。数电 / 金税发票号存在另外的列（桥配置 `taxInvoiceNoFields`），不随单号改；该列是表头自定义项 `cDefine1`–`cDefine16` 之一时，可以在同一请求里另给它（修改接口不收 `cTaxBillCode`）。
- 发货单、销售出库单按行主键与发票关联，不记发票号，改单号不影响它们。
- 保存后在同一事务里回读，不符回滚 409 `u8_rejected`，核对项同[发货单](dispatch.md#update-code)，只改条码的行另核对本币金额和关联的出库行。预演是 `rollback` 模式。生单、新增不收 `csbvcode`。
- 专用发票改单号未在 U8 V18.0 上验证。

## 删除 {#delete}

删除一张未复核的销售发票。

```op
POST vouchers/delete
type: sale_invoice
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "sale_invoice", "id": 1000421}
```

```json 响应
{"ok": true, "type": "sale_invoice", "id": 1000421, "deleted": true}
```

- 只删未复核且应收未审核的发票。复核后又弃复、发货行或退货行已复核开票数量没有退回时拒绝，请到 U8 客户端处理（见[已知限制](../../limitations.md)）。
- 含红字退货行的蓝字发票删除时，接口在同一事务里核对各退货行的累计开票数量与累计开票金额（归零或按行回退）、以及挂订单的订单行累计开票数量均回到开票前的值，不符回滚并 409 `u8_rejected`（U8 已自行提交时 504 `outcome_unknown`）。
- 红字发票：参照退货单生成的、红冲蓝字的、先开票的均可删除（判断同[审核](#verify)，其余红票 400）。参照退货单生成的，复核后又弃复、退货行已复核开票数量没有退回时 409；删除时接口在同一事务里核对退货行的已开票数量与订单行的开票数量各加回发票数量，不符回滚并 409 `u8_rejected`。
- 蓝字发票已被红冲 409「蓝字发票已被红冲，请先删除红字发票」。先开票发票的删除见[新增](#create)。
- 同一删除事务内一并删除其扩展自定义项行，见[删除](../../guide/vouchers.md#delete)。
- 只读账套：只读例外 `{"type": "vouchers", "op": "delete", "voucher": "sale_invoice"}`（`operators` 或 `callers`）开放删除和预演，上面的检查同样执行。
  - 不连带开放复核 / 弃复（另配 `"op": "verify"`）和应收审核、弃审（另配 `"op": "arap_verify"`、`"op": "arap_unverify"`，见[附加规则](#verify-rules)）。
  - 撤回一张发票：应收已审核的先 `action=arap_unverify`，再 `action=unverify`，最后删除，每一步均须有对应的例外。见[只读账套](../../guide/writes.md#read-only)。

## 复核与应收审核 {#verify}

复核、弃复，以及应收款管理的审核、弃审。

```op
POST vouchers/verify
type: sale_invoice
action: verify, unverify, arap_verify, arap_unverify
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "sale_invoice", "id": 1000421, "action": "arap_verify"}
```

```json 响应
{"ok": true, "type": "sale_invoice", "id": 1000421, "action": "arap_verify",
 "verified_by": "op001", "verified_at": "2026-01-20",
 "state": {"arap_verified": true, "arap_verifier": "op001", "arap_verified_at": "2026-01-20", "gl_voucher": false}}
```

| `action` | 含义 | 要求 |
| --- | --- | --- |
| `verify`、`unverify` | 销售复核、弃复，状态列 `cChecker`、`dverifydate` | 应收已审核的发票弃复由 U8 拒绝，409 `u8_rejected`（U8 原文）：先 `arap_unverify` |
| `arap_verify` | 应收审核（登录子系统 `AR`） | 已复核，否则 409「发票未复核，请先复核」；未审核；不受审批流控制（否则 409 `workflow_enabled`）；表体没有 `cClue`；登录日期所在年月应收未结账（否则 409「应收已结账」） |
| `arap_unverify` | 应收弃审 | 已审核；明细没有凭证号（409「已生成凭证，请先删除凭证」）；没有核销或其他处理（409「已核销或有其他处理，请先取消」）；审核登记行所在期间未结账。审核人是否本人由 U8 判断 |

- 红字销售发票接受三类：参照退货单生成的、红冲蓝字发票生成的、先开票的（`iDisp=0`）；其他（例如蓝字发货单上的 0 数量红票）400「红字销售发票只支持参照退货单、红冲蓝字发票和先开票的」。
- 先开票的发票和红冲蓝字生成的红字发票：复核时 U8 生成已审核的发货单（红字为退货单，`DispatchList.SBVID` 指回发票）并写行上的 `iDLsID`，弃复时删除并清空。预演的 `docs` 列出这张发货单或退货单（弃复时 `state` 为 `deleted`）。复核、弃复另锁 `new:dispatch`（生成的单据与发货单、退货单共用编号）。

### 附加规则 {#verify-rules}

- 应收审核只收专用、普通发票（26、27），其他发票类型 400「只支持专用发票和普通发票」（先于状态检查）。除上面的 400 和 `workflow_enabled` 外，拒绝均为 409 `state_mismatch`；U8 判定不能审核或审核返回 false 时 409 `u8_rejected`（U8 原文）。
- 应收审核写入发票的应收审核人、日期，并在应收明细里登记原始行，不生成凭证。
- 登记行的往来科目由接口调用 U8 按往来单位、币种、销售类型、存货取得；按存货取不到时（如外币发票）不带存货再取一次。
- 仍取不到时整笔回滚，409 `state_mismatch`「取不到往来单位 … 的往来控制科目，请先在 U8 应收应付的科目设置里设好」。
- 账套任一年度的会计期间不是自然月时，`arap_verify`、`arap_unverify` 返回 409 `state_mismatch`「账套的会计期间不是自然月，接口不支持该写入」。
- 响应的 `verified_by`、`verified_at` 是应收审核人和日期；`state` 带 `arap_verified`、`arap_verifier`、`arap_verified_at`、`gl_voucher`。提交前核对审核人与登记行，提交后在新连接上回读，不符或回读失败 504 `outcome_unknown`（已提交，先核对，请勿直接重试）。
- 功能权限：应收审核 `AR050104`，应收弃审 `AR050105`；数据权限按表头客户和部门。
- 只读账套的例外按操作分别配置，均可按 `operators` 或 `callers` 开放，互不连带（见[只读账套](../../guide/writes.md#read-only)）：
  - 复核、弃复：`{"type":"vouchers","op":"verify","voucher":"sale_invoice"}`。
  - 应收审核：`{"type":"vouchers","op":"arap_verify","voucher":"sale_invoice"}`。
  - 应收弃审：`{"type":"vouchers","op":"arap_unverify","voucher":"sale_invoice"}`。
  - 删除另配 `"op": "delete"`。
- 采购发票的应付审核规则对应，见[采购发票](../purchase/purchase-invoice.md)。成功判定和回读见[审核](../../guide/vouchers.md#verify)。

## 参照生单 {#generate}

参照发货单生成蓝字发票，参照退货单生成红字发票，或红冲已复核的蓝字发票。

```op
POST vouchers/generate
type: sale_invoice
```

<!-- fields generate dispatch -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "sale_invoice", "id": 1000321,
 "head": {"cvouchtype": "26", "ddate": "2026-01-20"},
 "lines": [{"source_line_id": 1000654, "quantity": 5, "isum": 565}]}
```

```json 响应
{"ok": true, "type": "sale_invoice", "id": 1000421, "code": "0000000421", "source_type": "dispatch", "source_id": 1000321,
 "state": {"verified": false, "verifier": "", "verified_at": ""}, "lines": 1}
```

| `source_type` | 来源 | `lines` | 剩余数量 |
| --- | --- | --- | --- |
| `dispatch`（缺省） | 蓝字发货单（可并入已开票退货单 `bReturnFlag=1` 且 `bneedbill=1`），一张用 `id` + `lines`，多张用 `sources` | 行数上限随桥 `maxLines`（缺省 500），`source_line_id` 是 `iDLsID`；蓝字行 `quantity` 为正，退货行 `quantity` 为负 | 蓝字行 `iQuantity − iSettleQuantity − fretqtywkp`；退货行 `iQuantity − iSettleQuantity`（负数），均要求 `\|qty\| ≤ \|剩余\|` |
| `sale_return` | 退货单（红字发货单，`bneedbill=1`），单张用 `id`（+ 可选 `lines`），多张用 `sources`；生成红字发票 | 单张时可省略（全部有剩余的退货行按剩余数量）；带了或多张 `sources` 时合计行数上限随桥 `maxLines`（缺省 500），`source_line_id` 是退货行 `iDLsID`，`quantity` 填正数（由桥取负） | 退货数量 − 已开红字发票的数量（均取绝对值） |
| `sale_invoice` | 已复核的蓝字销售发票（`id` 是 `SBVID`），红冲 | 可省略（全部有剩余的蓝字行按剩余数量）；带了时行数上限随桥 `maxLines`（缺省 500），`source_line_id` 是蓝字发票行 `AutoID`，`quantity` 填正数 | 蓝字行数量 − 已红冲数量（指向该行的红字行合计） |

表头 `cvouchtype`：

- 参照发货单：`26`（专用，缺省）或 `27`（普通），其他值 400「该发票类型不支持」。
- 参照退货单：省略时取原蓝字发票（第一张退货单的退货行 `iCorID` 上的发票）的类型，没有则 26。
- 红冲：只能同蓝字。

可写字段：

| 发票 | 表头 | 表体 |
| --- | --- | --- |
| 蓝字 | `cvouchtype`、`ddate`、`cmemo`、`cdefine1`–`16`、`chdefine1`–`99`、`iexchrate` | `cmemo`、`cdefine22`–`37`、`cbdefine1`–`99`、`isum` |
| 参照退货单的红字 | 同蓝字，不收 `iexchrate` | 同蓝字，不收 `isum` |
| 红冲 | 同蓝字，不收 `iexchrate` | 同蓝字，`isum` 小于 0 |

参照生单不收送货地址文本 `cshipaddress`（先开票的无来源新增收）。

### 参照发货单（蓝字，可并入已开票退货行） {#generate-blue}

- 同一张发票的行须来自同一客户；来源单据须是销售发货单或退货单（`cVouchType=05`）、非期初、已审核、未关闭，行未关闭。
- 并入退货单行须同时开启桥 `config.json` 的 `allowMixedReturnInvoices` 与 API 环境变量 `U8CO_ALLOW_MIXED_RETURN_INVOICES`（均缺省关闭），`meta` 的 `features.sale_invoice_mixed_return` 报告桥开关值。
  - 关闭时退货单返回 400 `bad_request`「仅支持蓝字发货单」，负数量返回 400 `bad_request`。
  - 开启后只收已开票退货单（`bReturnFlag=1` 且 `bneedbill=1`）；未开票退货单（数量已在蓝字行经 `fretqtywkp` 扣减）返回 400 `return_not_billable`。
- 数量方向须与来源一致：蓝字发货行传正数 `quantity`，红字退货行传负数 `quantity`，不符返回 400 `quantity_sign_mismatch`。每行 `|quantity|` 不超过该行带符号剩余可开票数量（409 `state_mismatch`「超过可生单数量」，可以只开一部分）。
- 含退货行的发票表头仍是蓝字（`bReturnFlag=0`），表头字段与收付款协议、立账只取自蓝字来源（与 `sources` 顺序无关）。
  - 须至少含一行蓝字行，否则 400 `red_only_not_allowed`（改用 `source_type=sale_return`）。
  - 净数量、净价税合计须大于 0，否则 400 `net_not_positive`。
- 参照多张来源单用 `sources`，规则如下表。U8 界面的其他分组条件见[已知限制](../../limitations.md)。

| 项 | 规则 |
| --- | --- |
| 格式与上限 | `[{"id": 发货单或退货单 DLID, "lines": [...]}, ...]`，行形状同 `lines`；1 到 200 张，各张 `lines` 合计行数上限随桥 `maxLines`（缺省 500）；行须属于所在的那张来源单 |
| 互斥与重复 | 不能与 `id`、`lines` 同时给（400）；`id` 不重复（400「来源单据重复」） |
| 一致性 | 第 2 张起须与第 1 张同客户、同业务类型、同币种、同汇率、同表头税率，否则 400「参照的发货单必须是同一…」（`field` 为 `sources.<i>.id`） |
| 响应 | 另有 `source_ids`：全部来源单据 `DLID`，按请求顺序 |

- 行 `isum`（价税合计，原币含税）：JSON 数值，蓝字行大于 0、红字退货行小于 0，绝对值不超过 1e12、最多 2 位小数，否则 400（`field` 为 `lines.<i>.isum` 或 `sources.<s>.lines.<i>.isum`）。红冲（`sale_invoice`）的 `quantity` 传正数、`isum` 传小于 0 的数；参照退货单的红字发票（`sale_return`）不收 `isum`。
- 发票数量仍是该行的 `quantity`；U8 按 `isum` 反算含税单价、无税单价、无税金额、税额和本币各列（与在发票卡片上改价税合计相同）。
- U8 拒绝时 409 `u8_rejected`（U8 原文）。改写后该行价税合计（2 位小数）须等于请求、数量未变；保存后各行价税合计与请求相差超过 0.005 回滚并 409 `u8_rejected`。
- 表头 `iexchrate`（汇率，可选）：缺省取来源发货单的汇率。外币发票可以另给（例如开票月份的记账汇率），大于 0 的数值或数值字符串；本位币只能填 1；不符 400，`field` 为 `head.iexchrate`。
  - 币种取来源发货单，不能另给。
  - 按除法折算的币种（`foreigncurrency.bcal = 0`）给了 `iexchrate` 时 409 `state_mismatch`「币种 X 按除法折算，接口不支持」。
- 给了 `iexchrate` 时原币单价、金额不变，U8 按新汇率计算各行本币金额；可与行 `isum` 同时给，本币按请求的价税合计折算。保存后核对表头汇率和每行本币列，不符回滚并 409 `u8_rejected`。预演执行同样的计算和核对。
- 多张来源之间仍须同汇率，给了 `iexchrate` 也一样。
- 表头扩展自定义项 `chdefine1`–`99`、表体扩展自定义项 `cbdefine1`–`99` 用于蓝字发票、参照退货单生成的红字发票和红冲，规则见[扩展自定义项与落库核对](../../guide/vouchers.md#extra-defines)（字符串或数字，空串等于没给，`null` 不接受；账套没有该列 400「账套没有扩展自定义项 …」）。
- 保存后在同一事务里核对：发票行数等于请求行数，每个请求行恰有一条发票行（按 `iDLsID`）且数量相同，否则回滚并 409 `u8_rejected`。
  - 含红字退货行时，保存前加锁复核退货单仍已审核、未关闭及各行余量；保存后核对退货行和订单行的累计开票数量与金额。

### 参照退货单（红字） {#generate-red}

- 退货单须是红字发货单（否则 400「该单据不是退货单（红字发货单）」）、非期初（400「不支持期初退货单」）、已审核、未关闭，行未关闭。
- 退货单须是已开票退货，否则 400 `return_not_billable`「退货单是未开票退货（bneedbill=0），不开红字发票」（与发货单路径错误码一致）：未开票退货冲减的是原发货行的未开票数量，不需要红票。没有可开票数量 409「退货单没有可开票数量」。
- 支持单张退货单（`id` + 可选 `lines`）和多张退货单合开（`sources`）。
  - 合开须同时开启桥 `allowMixedReturnInvoices` 与 API `U8CO_ALLOW_MIXED_RETURN_INVOICES`，未开启 400 `bad_request`；`meta` 的 `features.sale_invoice_red_sources` 报告桥开关值。
  - 合开各张须同客户、业务类型、币种、汇率、表头税率（同上表），响应另带 `source_ids`。
- `quantity` 传正数，由接口写为负数。表头可收 `chdefine1`–`99`，表体可收 `cbdefine1`–`99`（传入时保存后回读核对），不收 `isum`。
- 生成的红字发票行指向退货行，数量写负数。保存后核对：新发票行数、全为负数量且合计等于请求，退货行的已开票数量、挂订单的订单行的开票数量都按本次数量扣减；不符回滚并 409 `u8_rejected`。
- 参照退货单生成的红字发票未复核、应收未审核时可[修改](#update)，也可复核、弃复、删除。

### 红冲蓝字发票 {#generate-flush}

- 来源是已复核的蓝字发票（专票 26 或普票 27）。蓝字发票须存在、不是红字、非期初（400）；未作废、已复核、不是现结（409「现结发票不能红冲，请在 U8 客户端处理」）；客户存在且未停用、销售管理该月未结账（409）；未全部红冲、各行不超过剩余（409「蓝字发票已全部红冲」「超过可生单数量」）。
- 红蓝关联由接口维护：剩余数量 = 蓝字行数量 − 指向它的红字行数量合计。保存后关联或行、数量不符时回滚并 409。
- `ddate` 缺省登录日期，不早于蓝字发票日期。不核对发货行、订单行的累计开票数。
- 生成的红票未复核，用[复核](#verify)复核、弃复；可[修改](#update)、删除（未复核、未应收审核）。预演是 `rollback` 模式。蓝字发票被红冲后，弃复、删除、修改都 409「蓝字发票已被红冲，请先删除红字发票」。

新单主键和单号的取法、类型不符的处理见[参照生单](../../guide/vouchers.md#generate)。

## 税额拆分修正 {#tax-fix}

按调用方给的无税金额改发票行的无税金额，税额 = 价税合计 − 无税金额，数量、价税合计、各单价不变。

```op
POST vouchers/tax_fix
type: sale_invoice
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "type": "sale_invoice", "id": 1000421,
 "lines": [{"id": 1000700, "imoney": 1000.01, "expect": {"imoney": 1000.00}}]}
```

```json 响应
{"ok": true, "type": "sale_invoice", "id": 1000421, "code": "0000000421", "changed": true,
 "lines": [{"id": 1000700, "changed": true,
            "before": {"imoney": 1000.00, "itax": 130.00, "inatmoney": 1000.00, "inattax": 130.00},
            "after": {"imoney": 1000.01, "itax": 129.99, "inatmoney": 1000.01, "inattax": 129.99}}]}
```

用于修正税额拆分：在发票卡片上改无税金额会连带改变单价，且复核后的发票不能[修改](#update)。本路由的金额由调用方决定，接口核对状态、`expect` 与取值范围后写入。

| 参数 | 说明 |
| --- | --- |
| `type` | 只收 `sale_invoice`，其他值 400 |
| `id` | 销售发票主键 `SaleBillVouch.SBVID` |
| `lines` | 1 到 200 行（固定上限，不随 `maxLines`），在一个事务里逐行更新。每行 `{id, imoney, expect: {imoney}}`，行里、`expect` 里多出的键 400 |
| `lines[].id` | 发票行主键 `SaleBillVouchs.AutoID`，不能重复，必须属于这张发票（否则 400，`field` 为 `lines.N.id`） |
| `lines[].imoney`、`expect.imoney` | 新的无税金额、调用方读到的当前无税金额。有限数，绝对值不超过 1000000000000，最多两位小数 |
| `dry_run` | `true` 为 `validate` 模式：在事务里跑完全部检查，响应另带 `dry_run: true`、`mode: "validate"`，`detail.lines` 给出逐行计划（`before`、`after`），不写库；不能同时带 `Idempotency-Key` |

- 状态（不符 409 `state_mismatch`，消息写明当前状态）：只修蓝字发票；未作废；未应收审核；这张发票没有任何应收明细（未应收审核、未制单）；表体各行没有凭证线索号、凭证号；表头汇率大于 0。复核与否均可。发票不存在 404 `not_found`。
- 期间（409 `period_closed`，`field` 为 `id`，`dry_run` 相同）：发票日期（`dDate`）所在会计期间的销售管理须未结账（`GL_mend.bflag_SA`）；日期不在任何会计期间里或该期间没有 `GL_mend` 行时按已结账拒绝。
- 逐行：价税合计为正时 0 ≤ `imoney` ≤ 价税合计，为负时对称，为 0 时只能是 0；按汇率算出的本币无税金额也须在 0 与本币价税合计之间（外币取整后可能越界）；否则 400，`field` 为 `lines.N.imoney`。
- 四个金额列都已是目标值的行不写。只要有一行要写，请求里每一行（含已是目标值的行）的 `expect.imoney` 都必须等于当前无税金额（两位小数），否则 409 `expect_mismatch`，消息列出各行的期望值与实际值，整笔不写。
- 全部行都已是目标值时不核对 `expect`，成功返回 `changed: false`，所以同一请求重发（包括首次 504 之后的重试）不会再写。
- 响应 `changed` 表示写了（预演时表示会写）；`lines` 按请求顺序逐行给出 `id`、`changed`、`before`、`after`（不写的行 `after` 等于 `before`）。写后回读与计划不符（含价税合计变了）回滚，504 `outcome_unknown`，先[读取](#load)核对再决定是否重试。
- 建议在应收审核之前修正：应收审核按发票行登记往来明细，制单按发票行的本币无税金额、本币税额取收入和税额。已应收审核的发票先 `arap_unverify`（见[应收审核](#verify)），已制单的先取消制单。
### 权限与策略 {#tax-fix-policy}

- 功能权限：专用发票「修改」`SA03030202`、普通发票「修改」`SA03030302`；数据权限按表头客户、部门、业务员、销售类型。写入策略的操作名 `tax_fix`（规则键 `write:voucher:sale_invoice:tax_fix:26`、`…:27`），放行 `update` 不连带放行，要单独加 `{"type":"sale_invoice","ops":["tax_fix"]}`。
- 只读账套须配只读例外 `{"type":"vouchers","op":"tax_fix"}`（或 `open` 写 `vouchers/tax_fix:sale_invoice`），不放行其他单据写入，见[只读账套](../../guide/writes.md#read-only)。建议带 `Idempotency-Key`。
- 命令行 `voucher-tax-fix --type sale_invoice --id N --file lines.json`（文件是 `lines` 数组）；Python 客户端 `voucher_tax_fix(call, TaxFix(kind, lines), idempotency_key=None)`，`lines` 是 `TaxFixLine(id, imoney, expect)` 的元组。

<details markdown="1"><summary>U8 实现</summary>

**新增**

专票（26）VT 0、卡片 07，普票（27）VT 2、卡片 13；表头 `idisp=0`，表体不写 `idlsid`；U8 生成的发货单经 `DispatchList.SBVID` 指回发票。

**修改**

表头 `iDisp` 为 0 的发票 U8 视为先开票，原样修改会被拒（「先开票不可以参照发货单」），因此其余 `iDisp` 为 0 的发票修改时接口写 `iDisp=1` 并补表体 `cbdlcode`（生单时已写这两项，见 [U8 行为说明](../../u8-notes.md)）。

**复核与应收审核**

应收审核调用 UFAPBO 的 `clsPub_AP`：先 `SAVouchCanSign`，再 `Sign_SaleBill`（弃审 `CancelSign_SaleBill`），都在接口的事务里；写入 `cVerifier`、`dArverifydate`，在 `Ar_Detail` 登记原始行。往来科目 `cCode` 由 `clsPub_AP.CusVenToCtrlKMForSAPU` 补上。审核要求的未结账查 `GL_mend.bflag_AR`。

**参照生单与修改的内部字段**

- 剩余数量：蓝字发货单行 `iQuantity - isnull(iSettleQuantity,0) - isnull(fretqtywkp,0)`（`fretqtywkp` 是未开票退货数量）；退货单行 `abs(iQuantity) - abs(isnull(iSettleQuantity,0))`。
- 修改的回写核对：发货行 / 退货行 `iSettleQuantity`，订单行 `iKPQuantity` 与 `iKPMoney`（金额容差 0.02），不符回滚并 409 `u8_rejected`。
- 已开票退货即表头 `bneedbill=1`。删除红字发票时核对的退货行已复核开票数量是 `fVeriBillQty`（负数，按绝对值比）；红字发票的识别：表头 `iDisp=1`、发货单的 `SBVID` 不指回本发票。
- 税额拆分修正的状态条件：`bReturnFlag` 为 0；`cInvalider` 为空；`cVerifier` 为空；表体各行没有 `cClue`、`cPZNum`；`cChecker` 不限。
- 红字发票：表头 `bReturnFlag=1`、`iDisp=1`；保存后核对退货行 `iSettleQuantity` 减了本次数量（更负）、挂订单的订单行 `iKPQuantity` 净减本次数量。
- 红冲的红蓝关联：接口在每条红字行的 `SaleBillVouchs.iSBVID` 写对应蓝字行的 `AutoID`；剩余数量中的红字行指 `bReturnFlag=1` 的行。

**红冲蓝字发票**

- 红字发票：销售组件用红字 VT 1（26）/ 3（27），卡片同蓝字（07 / 13）。先试 `GetNegaVouchData`，U8 生成的表体不含全部请求行时改按参照视图 `Sales_FHD_T`、`Sales_FHD_W` 组装；表头 `bReturnFlag=1`、`iDisp=1`、`sbvid=""`，行 `iDLsID` 是退货行、`cbdlcode` 是退货单号，数量写负的本次数量，金额按比例后由 U8 按数量重算。可开票数量在事务里加 `UPDLOCK`、`HOLDLOCK` 重读。
- 红冲：销售 CO 按蓝字发票主键生成红字发票，再按请求保留行、取号保存（同一事务内）。
- 蓝字发票：接口按发货行抄好行、按比例缩放金额后先以数量调 U8 的 `BodyCheck`（键 `iquantity`），给了 `isum` 时再将该行价税合计写为请求值、以键 `isum` 调 `BodyCheck`，由 U8 反算各列，接口不自行写入。请求的 `iexchrate` 在建表体之前写入表头，`BodyCheck` 按它算本币列。表头扩展自定义项写入 `SaleBillVouch_extradefine`（按 `SBVID`），表体写入 `SaleBillVouchs_extradefine`（按发票行 `AutoID`），有行改、没有行插入，并回读。
- 多张发货单：蓝红混开时表头照第 1 张蓝字发货单的参照视图抄（`cdlcode`、`csocode` 与立账排除退货来源），表体每行照其对应的发货行抄，`cdlcode`、`cbdlcode` 写该行所属发货单的单号；每张来源都加单据锁（发货单路径上的退货来源同时锁 `dispatch:<DLID>` 与 `sale_return:<DLID>`）。

**税额拆分修正**

受控 SQL，不走单据修改。

- 同一事务内对表头 `SaleBillVouch` 行和请求的行加 `UPDLOCK, ROWLOCK`；状态与期间检查在任何写入之前。
- 每行写 `iMoney` = `imoney`，`iTax` = `iSum` − `imoney`，`iNatMoney` = round(`imoney` × 表头汇率 `iExchRate`, 2)，`iNatTax` = `iNatSum` − `iNatMoney`。
- 不动 `iQuantity`、`iSum`、`iNatSum`、`iUnitPrice`、`iTaxUnitPrice`、`iNatUnitPrice`、`iQuotedPrice`、折扣（`iDisCount`、`iNatDisCount`）、扣率（`KL`、`KL2`）、累计收款（`iExchSum`、`iMoneySum`）和表头各列（含修改人、复核人、审核人）。
- 表头仅将备注 `cMemo` 自赋值一次以推进行版本 `ufts`（条件为读到的 `ufts`，未命中 409 `state_mismatch`），使 U8 客户端里已打开的旧界面保存时报单据已被修改，不会用旧值覆盖。
- 单据锁与修改销售发票相同（`sale_invoice:<id>`）。见 [U8 行为说明](../../u8-notes.md)「销售发票行税额拆分修正」。

**参照生单（补充）**

剩余可开票数量的口径同 U8 视图 `sale_DispToSaleVouchJS_B`。表头、表体扩展自定义项分别读写 `SaleBillVouch_extradefine`、`SaleBillVouchs_extradefine`。

</details>
