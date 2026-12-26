---
title: 制单
summary: 应收应付单据和处理批次生成总账凭证、取消制单，以及原号重做凭证。
---

对应 U8 应收（应付）款管理的「制单处理」和「凭证查询」里的修改、删除。四个接口：

| 接口 | 作用 |
| --- | --- |
| [`arap/voucher`](#voucher) | 一张已审核的单据生成一张总账凭证；也可将同侧 2 到 20 张单据（同类型或混合类型，支持 `bUnite*` 合并选项）合并制单，支持外币、红字、正负混行销售发票与现结发票（`XJ`） |
| [`arap/voucher/delete`](#voucher-delete) | 按外部业务号删除凭证并清除单据或已支持处理批次（含现结 `XJ` 与核销 `9P`）上的凭证号 |
| [`arap/voucher/redo`](#voucher-redo) | 按单据重拼应收应付生成的凭证并原号保存（支持全部 8 类 AR/AP 单据，现金、银行结算的收付款单和退款单除外；可改摘要、收入 / 对方科目、按行摘要） |
| [`arap/process/voucher`](#process-voucher) | 为处理批次（核销 `9P`、转账、并账、票据、坏账、汇兑损益）按处理号制单 |

生成的凭证之后可在总账审核、记账；未审核未记账的应收应付凭证可经 [`arap/voucher/redo`](#voucher-redo) 按原单据原号重做，也可经 [`gl/vouchers/update`](../gl/vouchers.md#update) 原地修改（保留来源列与凭证线索号），或先取消制单再重新制单。登录子系统即 `flag`。

发票的应收（应付）审核见 [销售发票](../sales/sale-invoice.md)、[采购发票](../purchase/purchase-invoice.md)；收付款单见 [收款单与付款单](receipts.md)，应收应付单见 [应收单与应付单](bills.md)。

## 制单 {#voucher}

用一张已审核的单据（`id`）生成一张总账凭证。

```op
POST arap/voucher
type: sale_invoice, purchase_invoice, ar_receipt, ap_payment, ar_bill, ap_bill, ar_refund, ap_refund
flag: AR, AP
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "flag": "AR", "type": "sale_invoice", "id": 4001,
 "sign": "转", "voucher_date": "2026-09-24", "digest": "销售"}
```

```json 响应
{"ok": true, "acc": "801", "flag": "AR", "type": "sale_invoice", "id": 4001, "code": "0000000007",
 "pz_id": "AR0000000000001", "making_system": "AR",
 "voucher": {"year": 2026, "period": 9, "sign": "转", "no": 1, "num": "转-0001", "date": "2026-09-24"},
 "lines": [{"entry": 1, "account": "1122", "digest": "销售", "debit": 113.00, "credit": 0, "customer": "C900001"},
           {"entry": 2, "account": "6001", "digest": "销售", "debit": 0, "credit": 100.00},
           {"entry": 3, "account": "2221", "digest": "销售", "debit": 0, "credit": 13.00}]}
```

**请求字段**

| 字段 | 说明 |
| --- | --- |
| `flag` | `AR` 或 `AP`，也是登录子系统 |
| `type` | 应收：`sale_invoice`（26 / 27）、`ar_receipt`（48）、`ar_bill`（R0）、`ar_refund`（客户退款 49）。应付：`purchase_invoice`（01 / 02 / 03）、`ap_payment`（49）、`ap_bill`（P0）、`ap_refund`（供应商退款 48）。须与 `flag` 同侧，否则 400 |
| `id` | 单据主键：发票 `SBVID` / `PBVID`，收付款单和退款单 `iID`，应收应付单 `Auto_ID`。与 `ids` 只能给一个 |
| `ids` | 可选，合并制单 `[{"type": …, "id": …}, …]`，2 到 20 项，见 [合并制单](#merge) |
| `sign` | 可选，凭证类别（`dsign.csign`，不能是调整期类别）。缺省见下 |
| `voucher_date` | 可选，制单日期 `yyyy-MM-dd`，缺省取单据日期（合并制单取最晚的单据日期）。请求的 `date` 是登录日期，不是制单日期 |
| `digest` | 可选，摘要，最多 120 字。缺省见下 |
| `no` | 可选，整数 1 到 32767，指定凭证号，仅手工编号账套可用。条件见下 |
| `cash_items` | 可选，指定现金流量项目 `{"<科目编码>": "<项目编码>"}`，见 [现金流量项目](#cash-items) |
| `income_accounts` | 可选，按表体行改写收入 / 采购 / 对方科目，见 [改写收入科目](#income-accounts) |
| `opposite_accounts` | 可选，让这些科目的对方分录记到借贷另一方、金额取负，见 [对方分录换方向](#opposite-accounts) |
| `line_digests` | 可选，按表体行给摘要，见 [按行摘要](#line-digests) |
| `with_arap_verify` | 可选布尔，只收发票，只能和 `dry_run: true` 一起用（否则 400），见 [预览](#preview) |
| `use_engine` | 可选布尔，只能和 `dry_run: true` 一起用：用 U8 制单引擎（`AP_ZD`）预演分录，见下 |

`sign` 缺省：

- 凭证里有现金或银行科目（`code.bcash` / `bbank`）时，按第一行这种科目的方向：借方用「收」，贷方用「付」；否则用「转」。
- 账套没有这个类别时取唯一的非调整期类别（如只用「记」的账套）；有几个时 409 并列出可用类别，请指定。

`digest` 缺省：

- 取往来明细上的摘要（往来行优先）；都没有时是「销售 / 购 / 收 / 付」加往来单位名称。合并制单时各单据的分录用各自的缺省摘要。
- 给了 `digest` 时每行相同；另给 `line_digests` 时按行，见 [按行摘要](#line-digests)。

`no` 的条件（不满足 409 `state_mismatch`）：

- 账套为手工编号，该号在本期间、本凭证类别下未被占用、未被他人编辑（`GL_mvcontrol`），不大于当前最大号 + 1。
- 开启制单序时（`bMakShtSort`）时，制单日期须夹在前后两张凭证之间，且**不早于本期同类别已制单的最新日期**。
- 建议同时传 `sign` 和 `voucher_date`，避免类别按科目推导后与预期不同。
- 省略 `no` 时由 U8 编号（手工编号账套取本期该类别最大号加 1）。

`use_engine`：

- 不能与 `with_arap_verify`、`income_accounts`、`opposite_accounts` 同给（400）。
- 不写总账凭证和单据回写，但消耗一个 `Ap_CancelNo` 外部业务号（不回退），调用期间短暂写入后清理 `LockVouch` 与 `tempdb` 暂存表。

### 现金流量项目 {#cash-items}

| 项 | 规则 |
| --- | --- |
| 形状 | 最多 20 个科目；科目编码不超过 40 位、项目编码不超过 20 位，均不含空白；科目不分大小写不能重复。否则 400 |
| 项目 | 须存在（`fitemss98`）且未关闭，否则 400，`field` 为 `cash_items.<科目>` |
| 科目 | 科目在本次凭证里没有要挂项目的分录时 400「科目 X 在本次凭证里没有现金流量行」，`field` 为 `cash_items` |

### 分录 {#entries}

科目都按 `code` 中会计年度 = 制单日期年份的科目查。

| 单据 | 借方 | 贷方 |
| --- | --- | --- |
| 销售发票 | 往来科目：往来明细（审核时登记）的 `cCode`，金额 `iDAmount` | 收入科目按表体 `iNatMoney`、销项税科目按 `iNatTax` |
| 采购发票 | 采购科目按表体 `iMoney`、进项税科目按 `iTaxPrice` | 往来科目：往来明细的 `cCode`，金额 `iCAmount` |
| 收款单 | 结算科目：往来明细的结算行（`iFlag=6`，现金、银行、票据科目），带结算方式、票据号、单据日期 | 往来科目：往来行（`iFlag=0`）；票据登记行（`iFlag=3`）不出分录 |
| 付款单 | 往来科目（往来行） | 结算科目（结算行） |
| 供应商退款 | 往来科目（往来行，**负数**），再结算科目（结算行，正数） | — |
| 客户退款 | — | 往来科目（往来行，**负数**），再结算科目（结算行，正数） |
| 应收单 | 往来科目（往来明细） | 对方科目：表体 `cCode`，不含税 `iNoTaxAmount`；税额 `iNatTax` 走销项税科目 |
| 应付单 | 对方科目 + 进项税科目 | 往来科目 |

**收入、采购、税金科目**

| 步骤 | 规则 |
| --- | --- |
| 1 对方科目设置 | 行上填了的键（存货、存货分类、往来单位、往来单位分类、销售 / 采购类型、地区、币种、税率）均须与单据一致，分类和地区按编码前缀。取最具体的一行：第一个填了的键越靠前越具体，同一个键比编码长度。同样具体的几行给出不同科目 409 |
| 2 基本科目设置 | 没有匹配行时用：销售收入 `xssrkm`、应交增值税 `xssjkm`、采购 `cgkm`、采购税金 `cgsjkm` |
| 3 都没有 | 409；采购发票是「采购发票制单暂不支持：账套未设置采购科目」 |

**科目与辅助项**

| 项 | 规则 |
| --- | --- |
| 科目 | 须存在、末级、未封存，否则 409 |
| 外币 | 外币单据按外币科目写原币金额与汇率（币种须与单据一致、汇率大于 0）；本币科目只写本币。否则 409 |
| 档案值 | 同 [总账新增](../gl/vouchers.md) 逐项检查：部门存在且末级，人员、客户、供应商、结算方式存在，现金流量项目存在且未关闭。否则 409「第 N 行分录的部门 … 不存在或不是末级部门」之类 |
| 辅助核算 | 只按科目要求（`bcus` / `bsup` / `bdept` / `bperson` / `bitem`）填，值取自单据；缺值 409 |
| 往来单位 | 客户 / 供应商取往来单位（`AR` 只能是客户、`AP` 只能是供应商） |
| 部门、个人 | 取明细行或表体行；个人没有部门时取人员档案的部门 |
| 项目 | 项目大类是「存货核算」（`fitem.ctable = inventory`）时取存货编码；其余大类要单据行上带了同一大类的项目 |
| 业务员姓名 | 有客户或供应商辅助项的行另写业务员姓名（单据没有业务员写 `-`） |

**合并、数量、现金流量**

| 项 | 规则 |
| --- | --- |
| 合并 | 一张单据内同科目（`income_accounts` 改写后）、同方向、同辅助项的行合并。借方在前，同方向保持上表的先后 |
| 合并选项 | 销售发票总是合并（往来按科目 + 客户，收入按科目 + 存货，税金按科目）。采购发票、应收单、应付单看 `bYPzKMHB`「应收单(应付单)表体科目合并」，收付款单看 `bSPzKMHB`「收付款单制单表体科目合并」：为真（缺省）合并，为假每行一条 |
| 行数 | 借贷必须平衡，分录为 2 到 1000 行，否则 409 |
| 数量 | 发票的收入分录带销售发票表体 `iQuantity`、采购分录带 `iPBVQuantity`（主计量单位），只在最终科目有计量单位（`code.cmeasure`）时写。合并时数量随金额相加 |
| 不带数量 | 税金分录、往来分录、应收单、应付单。单价写 0 |
| 现金流量 | 总账开启现金流量核算、凭证里既有现金流量科目又有别的科目时，别的科目每行按「现金流量项目数据来源」挂一个项目，金额方向同该行 |
| 现金流量取法 | 按科目编码最长前缀匹配，借方行、贷方行分别匹配，有起止日期的按制单日期。没有匹配的前缀，或同样长的前缀给出不同项目时 409「科目 X 的现金流量项目无法按数据来源唯一确定，请用 cash_items 指定，或在 U8 客户端制单」 |
| 单据范围 | 附单据数 = 单据张数。支持本币与外币单据（回读逐行核对币种、汇率与原币）、蓝字与红字单据 |
| 正负混行销售发票 | 同存货正负净额合并；不同存货各留一行，红字在贷方记负数与负数量；抵消为 0 的分录省略。全红字发票三行同方向记负数 |

**退款单**

| 项 | 规则 |
| --- | --- |
| 分录 | U8 审核时将退款登记为负数往来明细。往来行在前、红字（金额为负，留在明细的那一方）；结算行翻到同一方、记正数。借贷合计相等（可均为 0） |
| 供应商退款 | 借 应付 −金额、借 银行 +金额，凭证类别缺省「收」 |
| 客户退款 | 贷 应收 −金额、贷 银行 +金额，凭证类别缺省「付」 |
| 摘要 | 缺省同收付款单，都没有时「收{供应商}退款」/「付{客户}退款」 |
| 现金流量 | 现金流量行同分录的列和符号（往来红字行的现金流量也是负数），数据来源的方向按分录所在的列取 |
| 不拼 | 往来明细有 `iFlag` 0 / 3 / 6 以外的行或借贷不平时 409，请在 U8 客户端制单 |

### 前置检查 {#gates}

在事务里带锁检查，409 `state_mismatch`，文案尽量用 U8 的。

| 情形 | 结果 |
| --- | --- |
| 单据不存在 | 404 |
| 类型不在上表 | 400 |
| 未审核（发票：未应收 / 应付审核）或没有审核登记的往来明细 | 409 |
| 已制单 | 409「凭证已生成，不能重复制单。」 |
| 现结 / 现付发票 | 见下 |
| 单据正被其他工作站在 U8 制单（`LockVouch` `cVouchType='ZD'`） | 409「单据正在 U8 中制单，请稍后重试」（走 U8 制单引擎前预检） |
| 已用于坏账收回的收款单 | 409「收款单 X 已用于坏账收回（处理号 HZAR…），请对坏账收回制单」，用 [`arap/process/voucher`](#process-voucher) 对该处理号制单 |
| 总账里已有本单的凭证，但它的外部业务号没有本单任何往来明细引用（上次制单 504 留下的） | 409「单据已有一张未回写的凭证 …（外部业务号 …）…」。核对后用取消制单或在 U8 删除该凭证，再制单 |
| 单据登记期间应收（应付）已结账；制单日期早于单据日期、不在登录年度内、总账该期间已结账、应收（应付）该月已结账；违反制单序时控制（`bMakShtSort`） | 409 |
| 科目、辅助项、现金流量、凭证类别如上 | 409 |

「总账里已有本单的凭证」的判定：来源单据类型、单号与本单一致（单号也认 U8 客户端修改凭证后的「单号 分录号」），制单系统是 `flag` 或 `GL`，不论是否记账。存货核算结转成本的凭证（制单系统 `IA`）不算。

**现结 / 现付发票**（往来明细里有本发票的 `cProcStyle='XJ'` 行）：

| 项 | 规则 |
| --- | --- |
| 开放范围 | 仅测试账套（`enableReplicatedWrites=true` 且账套在 `testAccounts`）。其他账套 409「现结发票请在 U8 客户端制单」，待制单清单给出同一原因 |
| 执行 | 经 U8 制单引擎（`AP_ZD`）生成现结凭证 |
| 回写 | `Ar_Detail` / `Ap_Detail`、发票表体 `cClue`、关联收付款单 `Ap_CloseBill.cPzID` |
| 409 | 发票自身的原始行已制单或期间已结账；`TmpZD1` 命中 `iLink=3/6` 受控行需补记往来明细 |
| 不支持 | `income_accounts`、`with_arap_verify` |

### 响应与预演 {#response}

| 项 | 说明 |
| --- | --- |
| `lines`、`bills` | `lines` 是提交后回读的凭证行，每行另有 `bill_code`（来源单据号）。`bills` 是本凭证覆盖的单据 `[{"type","id","code","vouch_type"}]`（按请求顺序，单张制单也有一项）；`type`、`id`、`code` 是第一张。 |
| `making_system` | `making_system` 是实际的制单系统（`AR` / `AP`，被拒时可能为 `GL`）。 |
| `income_lines` | 销售发票另有 `income_lines`，见下节。 |
| `lines` 辅助项 | 按科目给 `dept`、`person`、`customer`、`supplier`、`item_class`、`item`、`settle`、`bill_code`（没有为 `null`）；外币行另有 `currency`、`rate`、`debit_fc`、`credit_fc` |

**预演**（`dry_run: true`）：响应 `detail.voucher` 是计划的凭证。单据尚未落库时见 [预览未落库单据的凭证](#preview-compose)。

| 项 | 说明 |
| --- | --- |
| 字段 | `flag`、`iyear`、`iperiod`、`csign`、`no`（仅请求指定 `no` 时）、`date`、`pz_id`、`lines`、`lines_total`、`sources`；销售发票另有 `income_lines` |
| `lines` 每行 | `entry`、`account`、`account_name`、`digest`、`debit`、`credit` 和辅助项；外币非零时含 `currency`、`rate`、`fc`（原币金额）；有数量时 `qty`；合并制单另有 `bill_code` |
| 常规路径 | 事务回滚，外部业务号、凭证号均不消耗 |
| U8 制单引擎路径 | `bUnite*` 合并、`XJ`、`use_engine`、`9P`、外币 `9G`、直接转销法 `9G` / `9H`：预演会调用 `AP_ZD(bCheck=true)`，消耗一个 `Ap_CancelNo` 外部业务号（不回退）；调用期间短暂写入后清理 `LockVouch` 与 `tempdb` 暂存表。不写总账凭证和单据回写 |

### 改写收入科目 {#income-accounts}

U8 的对方科目设置不能按所有维度取收入 / 采购 / 对方科目（例如不能按仓库），调用方可用 `income_accounts` 按表体行指定：`{"<表体行主键>": "<科目编码>"}`。

| 项 | 说明 |
| --- | --- |
| 类型 | `sale_invoice`、`purchase_invoice`、`ar_bill`、`ap_bill`。混合类型合并制单只收一张销售发票加一张应收单（见下），其他混合 400 |
| 键 | 各单据表体行 `AutoID`，正整数（不带前导 0）；行数上限随桥 `maxLines`（缺省 500） |
| 值 | 科目编码不超过 40 位、不含空白。键或值不合法 400 |

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "flag": "AR", "type": "sale_invoice", "id": 4001,
 "digest": "销售 示例客户", "voucher_date": "2026-09-24", "income_accounts": {"4101": "600104"}}
```

```json 响应（新增部分）
{"income_lines": [{"bill_code": "0000000007", "line_id": 4101, "inventory": "I0001", "amount": 100.00,
                   "default_account": "6001", "account": "600104", "overridden": true, "entry": 2},
                  {"bill_code": "0000000007", "line_id": 4102, "inventory": "I0002", "amount": 100.00,
                   "default_account": "6001", "account": "6001", "overridden": false, "entry": 3}]}
```

| 项 | 说明 |
| --- | --- |
| 规则 | 列出的行用给的科目；销项税、往来分录和未列出的行不变 |
| `default_account` | 科目设置给出的默认科目；查不到或有同样具体、科目不同的几行时为 `null`，不影响制单 |
| 校验 | 科目正常校验：按制单年度存在、末级、未封存、不核算外币；辅助项按该科目的要求从单据取，取法与默认科目相同。不合格 409，消息以「income_accounts 发票行 <AutoID> 指定的收入科目：」开头，`field` 为 `income_accounts.<AutoID>`。 |
| 400 | 行不属于本次制单的发票（合并制单时不属于任何一张），或该行本币无税金额为 0（不出收入分录）：400「发票行 X 不属于本次制单的发票，或该行本币无税金额为 0、没有收入分录」，`field` 为 `income_accounts.<AutoID>`。 |
| 发票加应收单 | `ids` 恰为一张 `sale_invoice` 加一张 `ar_bill`（顺序不限）时，键只认发票表体行（`SaleBillVouchs.AutoID`），应收单的行不改写，给应收单行主键按「行不属于本次制单的发票」400 |
| 发票加应收单的响应 | `income_lines` 含两张单据的行，应收单的行 `overridden` 为 `false` |
| 发票加应收单与合并选项 | 账套开启合并选项时，带 `income_accounts` 的请求不经 U8 制单引擎，两张单据的分录不跨单据合并 |
| 合并 | 合并按改写后的科目分组：两行改到同一科目、辅助项相同时合成一条分录，改到不同科目时分开。 |
| `income_lines` | 每项：`bill_code`、`line_id`（表体行 `AutoID`）、`inventory`、`amount`（本币无税金额）、`default_account`、`account`（实际用的科目）、`overridden`、`entry`（合并后的分录号）。金额为 0 的行不在其中。预演同样带 |

### 对方分录换方向 {#opposite-accounts}

U8 制单时发票、应收应付单的对方分录都在往来科目的另一方：应收在贷方、应付在借方，不看科目性质，费用科目也记贷方正数。需要列在另一方时（例如应收单的对方是费用科目，按借方取数的报表要看到冲减），在 `opposite_accounts` 给科目编码。

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "flag": "AR", "type": "ar_bill", "id": 6001,
 "voucher_date": "2026-09-24", "opposite_accounts": ["660104"]}
```

| 规则 | 说明 |
|---|---|
| 作用 | 该科目的对方分录换到另一方、金额取负：贷 100 记成借 -100，借 100 记成贷 -100。原币、数量同样取负；分录位置和借贷差额不变 |
| 范围 | 发票的收入、采购、税金分录和应收应付单的表体科目分录，按最终科目认（`income_accounts` 改写之后），合并制单时对全部单据生效。往来分录、收付款单和退款单的分录不变。 |
| 400 | 1 到 100 个不重复的科目编码，每个不超过 40 位、不含空白；单据里没有发票或应收应付单时 400。科目在本次凭证上没有对方分录：`field` 为 `opposite_accounts.<序号>`（从 0 起）。 |
| 引擎 | 不能和 `use_engine` 一起用；给了它的合并制单不经 U8 制单引擎；现结发票 409。 |
| 响应 | 预演、制单响应和凭证的分录相同；`income_lines` 的 `amount` 仍是单据表体金额。 |
| 重做 | `arap/voucher/redo` 同样收这个字段；省略时沿用原凭证的方向，`rebuild: true` 时不沿用。 |

### 按行摘要 {#line-digests}

收入 / 对方分录的摘要可以按表体行给：`line_digests` 为 `{"<行主键>": "<摘要>"}`，例如每条收入分录写各自的存货。

| 项 | 规则 |
| --- | --- |
| 类型 | 全部 8 类单据；混合类型合并制单不能用（400） |
| 键：发票、应收应付单 | 表体行 `AutoID`（与 `income_accounts` 同一套键） |
| 键：收付款单、退款单 | 表体行 `iCoClosesID`，没有时取往来明细 `Auto_ID`；两者同号有歧义时 400 |
| 限制 | 行数上限随桥 `maxLines`（缺省 500）；键是正整数（不带前导 0）；摘要去除首尾空格后 1 到 120 字、不含控制字符。否则 400，`field` 为 `line_digests.<行主键>` |

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "flag": "AR", "type": "sale_invoice", "id": 4001,
 "digest": "销售示例客户甲存货A/B/C",
 "line_digests": {"4101": "销售示例客户甲存货A", "4102": "销售示例客户甲存货B", "4103": "销售示例客户甲存货C"}}
```

| 项 | 说明 |
| --- | --- |
| 来自一行表体的分录 | 通常是收入分录：给了该行用它，没给用整张摘要（`digest`，省略时用缺省摘要） |
| 汇总几行表体的分录 | 往来、销项税、合并后的分录：所含行都给了且完全相同才用，否则用整张摘要。本币无税金额为 0 的行不参与判断 |
| 不拼接 | 接口不将多行摘要拼接为一条。往来按存货分在两个科目上时，每条往来分录仅参考其自身所含的行 |
| 合并 | 给了 `line_digests` 时，摘要不同的收入分录不合并（即使科目、存货相同） |
| 400 | 行不属于本次制单的发票（合并制单时不属于任何一张），或该行本币无税金额为 0（不出收入分录）：400「发票行 X 不属于本次制单的发票，或该行本币无税金额为 0、没有收入分录」，`field` 为 `line_digests.<AutoID>`。 |
| 回写 | 往来明细、发票上的回写与摘要无关，不变。响应 `lines` 和预演 `detail.voucher.lines` 的 `digest` 是每行实际的摘要。 |

### 预览未审核发票的凭证 {#preview}

制单要用应收（应付）审核时登记的往来明细，往来科目由 U8 在审核时确定，所以普通预演要求发票已审核。

`with_arap_verify: true`（只和 `dry_run: true` 一起用）让预演在同一个事务里先对未审核的发票执行 `vouchers/verify` 的 `action=arap_verify`，再拼分录，最后连同审核登记、外部业务号一起回滚。预览的分录即「先审核、再制单」实际写入的分录。

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "flag": "AR", "type": "sale_invoice", "id": 4001,
 "dry_run": true, "with_arap_verify": true, "digest": "销售 示例客户"}
```

```json 响应（省略 route、docs、warnings、message）
{"ok": true, "dry_run": true, "mode": "validate",
 "detail": {"voucher": {"flag": "AR", "iyear": 2026, "iperiod": 9, "csign": "转", "date": "2026-09-24",
   "pz_id": "AR0000000000001", "making_system": "AR",
   "lines": [{"entry": 1, "account": "1122", "account_name": "应收账款", "debit": 226.00, "credit": 0, "customer": "C900001"}],
   "lines_total": 4,
   "sources": [{"type": "sale_invoice", "id": 4001, "code": "0000000007", "vouch_type": "26", "rows": 1}],
   "arap_verify_simulated": [4001]}}}
```

| 项 | 说明 |
| --- | --- |
| 已审核发票 | 已审核的发票不再审核，正常预演；`detail.voucher.arap_verify_simulated` 列出本次模拟了审核的发票主键。 |
| 审核日期 | 请求的登录日期 `date`；审核闸门同 `vouchers/verify`（未复核、审批流、已结账等 409） |
| 与正式结果一致 | 之后审核、制单须用同一个 `date` 和同样的 `digest` / `voucher_date` / `income_accounts` / `line_digests` |
| 权限 | 另需「应收审核」（`AR`）或「应付审核」（`AP`）的功能权限，数据权限同审核。 |
| 编号消耗 | 不消耗外部业务号和凭证号；往来明细的自增主键（`Auto_ID`）会因回滚留下空号。 |
| 400 | 不带 `dry_run` 时 400「with_arap_verify 仅可与 dry_run 同时使用」；不是发票 400。 |
| 审核组件提交 | 预演里 U8 审核组件若自行提交了事务，立即 504 `outcome_unknown`，不再拼分录；请核对该发票的审核状态 |

### 合并制单 {#merge}

使用 `ids` 将同侧的 2 到 20 张单据（同类型或混合类型）合成一张凭证，与 U8 合并制单的凭证一致（例如多张收款单一张凭证，每行 `coutid` 是该行来源单据号）。

| 项 | 说明 |
| --- | --- |
| 单据 | 同侧（同为 `AR` 或同为 `AP`），`(type, id)` 不重复，否则 400。经 API 时顶层 `type` 可省略（取 `ids[0].type`）；直接调桥时必填且须在 `ids` 中 |
| 混合类型 | 允许同侧混合；混合时不能传 `line_digests`，`income_accounts` 只在一张销售发票加一张应收单时可传（否则 400） |
| 检查 | 逐张带锁读单据、过上面全部前置检查；任一张不合格整笔拒绝，消息前加「ids 第 i 张（id …）」，`field` 是 `ids.<i>` |
| 分录与回写 | 每张单据各自拼分录、只在本单内合并，再整张排序（借方在前，同方向按单据顺序）；制单日期不早于任何一张单据日期；一个外部业务号、一张凭证，各单据逐张回写。 |
| 销售发票加应收单 | 请求会走 U8 制单引擎时（任一 `bUnite*` / `iUniteDefine` 开启、测试账套含现结发票、`use_engine`）409 `state_mismatch`：引擎只按单号对回单据，两类单据可能同号。请分别制单 |
| 预演与取消 | 预演的 `detail.voucher.sources` 列出全部单据，每行分录带 `bill_code`。取消用 [`arap/voucher/delete`](#voucher-delete) 一次完成。 |
| 不支持 | 单据与核销批次合成一张凭证；核销批次用 [`arap/process/voucher`](#process-voucher) |

### 预览未落库单据的凭证 {#preview-compose}

发票尚未应收审核、应收单尚未新增时，用[组合写入](../../guide/writes.md#compose)的预演得到合并后的凭证：`transactions` 带 `dry_run: true`，按正式顺序列出各步，最后一步是 `arap/voucher`。全部步骤在同一个事务里真实执行后回滚，制单这一步只拼分录，不保存凭证。

```json
{"acc": "801", "operator": "op001", "password": "…", "dry_run": true, "steps": [
  {"path": "vouchers/verify", "body": {"type": "sale_invoice", "id": 4001, "action": "arap_verify"}},
  {"path": "vouchers/create", "as": "note", "body": {"type": "ar_bill",
    "head": {"cDwCode": "C900001", "cCode": "1122", "cexch_name": "美元", "iExchRate": 7.1, "dVouchDate": "2026-09-24"},
    "lines": [{"cCode": "6601", "iAmount_f": 1000}, {"cCode": "6602", "iAmount_f": 50}]}},
  {"path": "vouchers/verify", "body": {"type": "ar_bill", "id": {"$ref": "note.id"}, "action": "verify"}},
  {"path": "arap/voucher", "body": {"flag": "AR", "type": "sale_invoice", "voucher_date": "2026-09-24",
    "ids": [{"type": "sale_invoice", "id": 4001}, {"type": "ar_bill", "id": {"$ref": "note.id"}}]}}]}
```

- 计划凭证在 `steps[3].result.detail.voucher`，形状同单独预演。
- 制单步骤必须写顶层 `type`。不带 `dry_run` 的组合里有 `arap/voucher` 时 400 `not_composable`，正式执行按顺序逐个调用。
- 走 U8 制单引擎的凭证（任一 `bUnite*` / `iUniteDefine` 开启时的合并制单、`XJ`）不能这样预览：400 `not_composable`（销售发票加应收单为 409）。
- 退回可用一个正式组合：`arap/voucher/delete`（带 `ids`）→ `vouchers/verify` 弃审应收单 → `vouchers/delete` 删除应收单 → `vouchers/verify` `action=arap_unverify` 弃审发票。

**应收单的预览单号**

| 项 | 说明 |
| --- | --- |
| 单号 | 预演不让 U8 给应收单取号，用 `PREVIEW` 加六个字母；正式新增时才取真单号 |
| `number_may_skip` | 单号编号历史在保存前后有变化、读不到或超过 5000 行，或库里存的不是预览单号时，响应 `warnings` 带它；预演中途失败且可能已占号时，错误里同样带 `warnings` |
| U8 拒绝单号 | 预览单号未在 U8 V18.0 上验证。U8 拒绝时这一步 409 `u8_rejected`、整笔回滚；改为单独预演发票凭证（`with_arap_verify`），应收单只列各行科目和金额 |

### 注意事项 {#voucher-notes}

| 项 | 说明 |
| --- | --- |
| 幂等与 504 | 建议带[幂等键](../../guide/writes.md#idempotency)，收到 504 先查 [`idempotency/get`](../system/idempotency.md) |
| 未带幂等键 | 按单号或错误消息里的外部业务号到 [`gl/vouchers/list`](../gl/vouchers.md) 核对，不能只看往来明细的凭证标记。总账已有未回写的凭证时重投 409 并指出该凭证 |
| 回写失败 | 含单据在两步之间被 U8 客户端制单、外部业务号撞号：接口删除刚生成的凭证并清除回写，409 `state_mismatch`「制单回写失败（…），已删除刚生成的凭证 …」，单据仍未制单 |
| 删不掉 | 504 `outcome_unknown`，消息带凭证号和外部业务号，请在 U8 里删除该凭证 |
| 结果未知 | 生成凭证的调用异常、返回无法解析或没有凭证号（凭证可能已保存），或提交后回读凭证行、往来明细读不出或对不上：504 `outcome_unknown` |
| U8 拒绝 | 凭证被 U8 拒绝时 409 `u8_rejected`，带 U8 原文（外部业务号已消耗，同 U8 不回退）。 |
| 权限 | 应收 `AR0508`、应付 `AP0508`（U8 授权目录「生成凭证」）；数据权限按单据表头的往来单位（必控）、部门、业务员（同核销）。 |
| 只读账套 | 默认 403 `account_read_only`，见 [只读例外](#read-only) |

## 取消制单 {#voucher-delete}

按外部业务号删除应收（应付）生成的凭证，并清除单据上的凭证号。

```op
POST arap/voucher/delete
flag: AR, AP
off: partial
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "flag": "AR", "pz_id": "AR0000000000001"}
```

```json 响应
{"ok": true, "acc": "801", "flag": "AR", "pz_id": "AR0000000000001", "deleted": true,
 "voucher": {"year": 2026, "period": 9, "sign": "转", "no": 1}}
```

| 项 | 说明 |
| --- | --- |
| `pz_id` | `arap/voucher` 返回的外部业务号，或 U8 制单的单据在往来明细上记的外部业务号：`AR` / `AP` 后接 1 到 20 位数字，前缀与 `flag` 一致，否则 400 |
| `type` | 可选：`sale_invoice`（`flag=AR`）或 `purchase_invoice`（`flag=AP`），否则 400；给 `ids` 时是其中一张单据的类型，可省略（缺省取第一项）。只读账套走 `voucher_delete` 例外且不给 `ids` 时必填 |
| `type` 的核对 | 不给 `ids` 时，引用该凭证的往来明细须全是本方该类发票的原始行、另一侧无行，否则 409「凭证不是只由销售发票 / 采购发票生成，不能按…取消制单」 |
| `ids` | 可选：合并制单的全部单据 `[{type, id}]`，2 到 20 张，同侧、可混合类型。凭证须恰好由这些单据生成，多一张或少一张 409；`id` 指向的单据不是所写的 `type` 时 400 或 404 |
| `sources` | 给了 `type` 或 `ids` 时，响应和预演（`detail.sources` / `detail.gl.sources`）返回 `[{type, id, code}]`；给 `ids` 时按请求顺序 |
| `with_arap_unverify` | 可选布尔，须同时给 `type`，不能和 `ids` 一起用（400），见下 |
| 合并制单 | 引用凭证的全部单据在同一事务内清除凭证号。混合类型的凭证只给 `type` 时 409，改用 `ids`。建议先用 `dry_run: true` + `type` 确认 `sources` |
| 权限 | 功能权限同制单（`AR0508` / `AP0508`）；数据权限按往来明细的往来单位、部门、业务员 |
| 处理批次的凭证 | 取消处理批次的凭证（整批引用）只清凭证号；坏账收回（`9H`）连同收款单审核行和表头的凭证号一起清；核销（`9P`）先删 `iFlag=3` 派生行再清凭证号 |
| 默认关闭 | 坏账处理、应付票据处理与现结发票（`XJ`）的凭证为第二级写入，仅测试账套开放，条件同 [写入开关](../../guide/writes.md#enable-writes) |

**`with_arap_unverify: true`**：删凭证、清回写，并逐张弃审全部来源发票（同 `vouchers/verify` `action=arap_unverify`）。

| 项 | 说明 |
| --- | --- |
| 原子性 | 一个事务；任一发票被拒（已核销、期间已结账、无数据权限等）整笔回滚，凭证与审核均不变 |
| 弃审组件自行提交 | 预演与正式调用都 504 `outcome_unknown`，不继续执行 |
| 响应 | `sources` 每项另带 `arap_verified: false` |
| 权限 | 另需对应发票的应收 / 应付弃审功能权限（`AR050105` / `AP050105`）和每张来源发票的数据权限 |
| 来源 | 接口与 U8 客户端做的审核、制单均可撤销，不区分制单人 |

**拒绝条件**（带锁检查）：

| 情形 | 结果 |
| --- | --- |
| 没有这张凭证 | 404 |
| 一个外部业务号对应多张凭证 | 409 |
| 来源不在支持范围内（`coutbillsign` 不是 `26`–`29`、`01`、`02`、`03`、`48`、`49`、`R0`–`R9`、`P0`–`P9`、`50`、`9F`、`9G`、`9H`、`9P`、`XJ`） | 409 |
| 应收、应付往来明细里引用该外部业务号的行，有一行不是本方支持单据原始行（含现结 `XJ`）或已支持的处理批次（`9I`/`9J`/`BZ`/`9M`/`9N`/`9A`/`9C`/`9D`/`9F`/`9G`/`9H`/`9P`） | 409「该凭证不是发票 / 收付款单 / 应收应付单制单或处理制单…生成的，请在 U8 客户端删除」。没有往来明细引用的凭证（例如制单 504 留下的）可以取消 |
| 凭证已记账、已审核、已出纳签字、所在期间已结账 | 409，U8 原文：「此凭证已记账，不能删除」等 |
| 已做银行对账或往来两清；被红字冲销；正被其他会话编辑；不是本系统生成的（`coutsysname` ≠ `flag`） | 409 |
| 应收（应付）在凭证月份或单据登记期间已结账 | 409 |
| 提交前核对：凭证行、往来明细、发票线索号、表头凭证号仍引用该外部业务号 | 409 `u8_rejected`（回滚）；提交后读不出或仍有引用 504 `outcome_unknown`，已提交，先核对，请勿直接重试 |

外部业务号不回退（同 U8）。凭证正处于一次未完成的重做中（见下文）时 409「凭证正在重做…」，再提交一次重做补完后即可取消。

## 凭证重做 {#voucher-redo}

按原单据重新拼一张应收应付生成的凭证并原号保存，凭证号、制单日期、凭证类别和外部业务号（`coutno_id`）不变。

支持全部 8 类 AR/AP 单据，往来按科目分成几条分录的凭证同样支持。现金、银行结算的收付款单和退款单不支持，请取消制单后重新制单。单据上的凭证号无须修改；附单据数沿用原值（`rebuild` 时等于单据张数）。

```op
POST arap/voucher/redo
type: sale_invoice, purchase_invoice, ar_receipt, ap_payment, ar_bill, ap_bill, ar_refund, ap_refund
flag: AR, AP
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "flag": "AR", "type": "sale_invoice",
 "pz_id": "AR0000000000001", "digest": "销售客户甲", "income_accounts": {"1000101": "600101"},
 "line_digests": {"1000101": "销售客户甲存货甲"},
 "expect": {"rows_hash": "9f86d081884c7d659a2feaa0c55ad015a3bf4f1b2b0b822cd15d6c15b0f00a08"}}
```

```json 响应
{"ok": true, "acc": "801", "flag": "AR", "type": "sale_invoice", "pz_id": "AR0000000000001",
 "voucher": {"year": 2026, "period": 9, "sign": "转", "no": 1, "num": "转-0001", "date": "2026-09-30", "pz_id": "AR0000000000001"},
 "bills": [{"type": "sale_invoice", "id": 1000001, "code": "0000000001", "vouch_type": "26", "digest": "销售客户甲",
            "lines": [{"id": 1000101, "inv_code": "01001", "inv_name": "存货甲", "amount": 100.00}]}],
 "current_accounts": {"1000101": "600104"}, "pooled_accounts": [],
 "before": [{"inid": 1, "account": "1122", "account_name": "应收账款", "digest": "销售客户甲", "debit": 113.00, "credit": 0, "qty": 0, "customer": "C900001", "bill_code": "0000000001"}],
 "after": [{"inid": 1, "account": "1122", "account_name": "应收账款", "digest": "销售客户甲", "debit": 113.00, "credit": 0, "qty": 0, "customer": "C900001", "bill_code": "0000000001"}],
 "hand_edited": false, "rows_hash": "…", "after_hash": "…", "reset_lines": [], "reset_digest_lines": [], "repaired": false, "needs_repair": false, "income_lines": []}
```

重拼会覆盖 U8 客户端对这张凭证的手工修改。先用 `dry_run: true` 查看 `before` / `after`、`reset_lines`、`reset_digest_lines`，再带 `expect` 提交。

### 可修改项 {#redo-edits}

只改请求里给的，其余沿用凭证现有内容。凭证引用的全部单据（合并制单有几张）一起重拼。

| 字段 | 规则 |
| --- | --- |
| `digest` | 整张凭证的新摘要；省略时每张单据沿用现有整张摘要 |
| `income_accounts` | 只放要改的行，规则同 [改写收入科目](#income-accounts)；仅发票、应收应付单。没给的行沿用现有科目 |
| `line_digests` | 只放要改摘要的行，规则同 [按行摘要](#line-digests) |
| `opposite_accounts` | 规则同 [对方分录换方向](#opposite-accounts)；省略时沿用现有方向 |
| `expect` | `{"rows_hash": …}`，预演返回的值；`rebuild: true` 另带 `after_hash` |
| `repair` | 只补完上次中断的重做，见 [中断与修复](#redo-repair) |
| `rebuild` | 按当前制单规则整张重拼，见 [整张重拼](#redo-rebuild) |
| 不能改 | 往来分录、税额分录的科目和金额，数量（取单据）、日期、类别、凭证号 |

`expect` 的比较：

- `rows_hash` 与当前凭证不同：409 `state_mismatch`，`detail` 带 `reason: "stale"` 和当前的 `rows_hash`。
- `after_hash`（仅 `rebuild: true`）与本次重拼结果不同：同样 409，`detail` 另带新的 `after_hash`，请重新预演。
- 不带 `rebuild` 时省略 `expect` 即不比较。

### 沿用科目与摘要 {#redo-keep}

以下针对发票和应收应付单。接口从现有分录反推每个表体行的收入 / 对方科目和摘要，只在结果唯一时沿用。

**科目**（没给 `income_accounts` 的行）

| 情形 | 结果 |
| --- | --- |
| 认得出 | 沿用，列在 `current_accounts` |
| 金额、数量相同的几行分在几个科目上 | 无法区分各行与科目的对应关系，列在 `pooled_accounts`（`[{"lines": [行 id], "accounts": [科目，每行一个]}]`） |
| `pooled_accounts` 的行一行都没给 | 按表体顺序配对沿用，凭证分录不变 |
| 给了其中一行 | 其余各行按 U8 科目设置取，列进 `reset_lines`；要保留请在 `income_accounts` 里一并给出 |
| 认不出 | 按 U8 科目设置取，列进 `reset_lines`，应提示用户或让用户指定 |

按金额反推时，需要分配的行（同一存货，或存货对不上的行合计）超过 12 行、搜索超过 2 万步、金额不是正数、分不满分录或不同分法得出不同科目，即认不出。整组行只对应一个科目且合计一致时不受这些限制。

**摘要**（给不给 `line_digests` 都适用）

| 情形 | 结果 |
| --- | --- |
| 给了该行 | 用给的摘要 |
| 没给、认得出 | 沿用现有收入分录摘要；与该单据现有整张摘要相同时按整张摘要处理（修改 `digest` 时跟随新摘要） |
| 整张摘要无法确定 | 认出的按行摘要不全相同时全部保留 |
| 没给、认不出 | 用整张摘要；该单据现有收入分录带不同于整张摘要的摘要时，行号列进 `reset_digest_lines` |
| 往来、销项税分录 | 没给 `digest` 时保留现有摘要；给了时按 [按行摘要](#line-digests) 的规则 |

一张单据有收入分录的行超过 12 行、搜索超过 2 万步、金额不是正数或分不满分录时，整张单据的按行摘要都认不出。U8 客户端手工改过且认得出的摘要同样保留。

收付款单、退款单没有上述行级沿用：往来分录在省略 `digest` 时保留现有摘要；其他分录按本次的 `digest` / `line_digests`，都没给时用该单据现有的整张摘要。

### 整张重拼 {#redo-rebuild}

`rebuild: true` 按当前 [`arap/voucher`](#voucher) 制单规则重拼整张凭证。

| 项 | 规则 |
| --- | --- |
| 不沿用 | 原收入科目、摘要、对方分录方向和附单据数；只用请求给的 `digest`、`income_accounts`、`opposite_accounts`、`line_digests`，附单据数 = 单据张数 |
| 辅助项 | 部门、业务员、现金流量项目等不在 `before` / `after`、`rows_hash` 里的内容按当前单据与规则重置，覆盖手工修改和制单时的 `cash_items`（不带 `rebuild` 时同样） |
| 保留 | 凭证号、制单日期、凭证类别、制单人、外部业务号 |
| 往来分录 | 按来源单据核对往来合计，允许将逐行拆分的往来分录合并 |
| 正式提交 | 必须带预演返回的 `expect.rows_hash` 和 `expect.after_hash`，缺一 400 |
| 互斥 | 不能与 `repair: true` 同给（400） |
| 合并凭证 | 原分录须借方在前、贷方在后且按同一单据顺序排列，否则 409；多张单据合并凭证的重拼未在 U8 V18.0 上验证 |

### 响应 {#redo-response}

| 字段 | 说明 |
| --- | --- |
| `bills` | 凭证引用的单据：`type`、`id`、`code`、`vouch_type`、`lines`（有收入分录的行，`id` 是 `income_accounts`、`line_digests` 的键）、`digest` |
| `bills[].digest` | 该单据现有（重做前）的整张摘要；无法确定时为 `null` |
| `before` / `after` | 每行 `inid`、`account`、`account_name`、`digest`、`debit`、`credit`、`qty`、`customer`、`supplier`（有供应商辅助项时）、`item`、`bill_code`（来源单据号） |
| `current_accounts`、`pooled_accounts`、`reset_lines`、`reset_digest_lines` | 见 [沿用科目与摘要](#redo-keep) |
| `rows_hash` | 重做前分录的校验值，提交时放进 `expect` |
| `after_hash` | 重做后分录的校验值；正式重做取回读结果，下次重做可直接作 `expect.rows_hash` |
| `hand_edited` | 凭证有 U8 客户端修改的痕迹（来源单据号为空或是「单号 分录号」、来源列不是本凭证的）。改过科目、摘要但无这类痕迹的不算 |
| `repaired`、`needs_repair` | 本次先补完了中断的重做 / 预演发现中断、正式提交时会先补 |
| `rebuild` | 请求带 `rebuild: true` 时返回 `true` |
| `income_lines` | 同 [改写收入科目](#income-accounts) |

预演（`dry_run: true`）过全部检查并重拼后停下，不调用 U8 凭证导入、不写任何数据；响应同正式响应，另有 `dry_run`、`mode: validate`。

每次正式重做，U8 凭证导入另占一个总账外部业务号，留下的空号无害。

### 拒绝 {#redo-refusals}

404：没有这张凭证。409 `state_mismatch`：

| 类别 | 情形 |
| --- | --- |
| 来源 | 凭证不是只由请求 `type` 类单据的原始行生成（含混合类型、引用核销等处理行）；引用单据超过 20 张 |
| 单据 | 未审核、现结（`XJ`，不支持重做）、登记期间应收（应付）已结账 |
| 凭证状态 | 已审核、已出纳签字、已记账、已两清、被红字冲销、正被其他会话编辑（如「此凭证已审核，不能修改」） |
| 期间与权限 | 总账期间或应收应付月份已结账；凭证不在登录日期的年度；他人填制且总账选项不允许修改他人凭证 |
| 金额核对 | 往来分录（科目、金额、往来单位、行数）与原凭证不同；收入 / 对方、税额合计与单据不符；借贷合计与原凭证不同 |
| 现金、银行结算 | 收付款单、退款单的凭证含现金或银行科目：「现金或银行结算的收付款单、退款单不支持原号重做，请取消制单后重新制单」 |
| 正负混行销售发票 | 「分录按单据的往来金额切分不开」，不支持重做；在 U8 客户端修改，或取消制单后重新制单 |
| 其他无法补回来源列 | 重拼的分录导入后无法按单据补回，请在 U8 客户端修改 |
| 检查后被改动 | 导入前发现凭证号、状态或分录变了（分录变化按 `stale`） |

U8 拒绝保存为 409 `u8_rejected`（带原文，凭证未变）。

因凭证状态拒绝时（已审核、已记账、期间已结账、登录年度、他人凭证等），`detail` 另带只读内容 `voucher`、`before`、`rows_hash`、`bills`、`current_accounts`、`pooled_accounts`，可正常显示凭证；API 的 `detail` 超过 32 KiB 时不带。

**往来分录行数与原凭证不同**

不带 `rebuild` 时接口按单张单据、当前合并规则重拼，不做跨单据合并。

| 原凭证 | 处理 |
| --- | --- |
| 往来逐行拆分，与当前合并规则行数不同（如「按单据重拼的凭证往来分录 1 行，原凭证 N 行」） | `rebuild: true` 原号重建，或在 U8 客户端修改、取消制单后重新制单 |
| 开启 `bUnite*` / `iMakeShtStyle=1` / `iCtlMakeShtStyle=1` 经 U8 引擎跨单据合并 | `rebuild: true` 会按不合并的形态重建；要保留合并形态，用 `arap/voucher/delete` 取消后重新 `arap/voucher` |

### 中断与修复 {#redo-repair}

| 项 | 规则 |
| --- | --- |
| 504 | U8 凭证导入原号保存（自行提交）后，接口再补回来源列；此后的失败均为 504 `outcome_unknown`，凭证号和外部业务号不变 |
| 处理 | 先核对凭证，再提交 `repair: true`，或用新的幂等键重做一次（同一个键会原样重放 504）。建议带[幂等键](../../guide/writes.md#idempotency) |
| `repair: true` | 不能与 `digest`、`income_accounts`、`opposite_accounts`、`line_digests`、`expect`、`rebuild` 同给（400）。凭证正常时不做任何事 |
| `repair` 响应 | `after` = `before`、`after_hash` = `rows_hash`，没有 `income_lines`。预演只在回滚的事务里补，`needs_repair: true` 表示正式提交会补 |
| 补回条件 | 凭证未审核、未出纳签字、未记账、未被打开，且经核对确是那次重做的凭证；否则 409、不写任何数据，请在 U8 客户端核对 |
| 补回时不检查 | 应收月结、单据登记期间、数据权限、修改他人凭证 |
| 补回之前 | [`arap/voucher/delete`](#voucher-delete) 返回 409「凭证正在重做…」 |

**权限**：功能权限同制单 `AR0508` / `AP0508`（没有单独的授权）；数据权限按单据表头的往来单位（客户或供应商）、部门、业务员。

## 处理制单 {#process-voucher}

为一类处理的 1 到 50 个处理号合成一张总账转账凭证。

```op
POST arap/process/voucher
flag: AR, AP
off: partial
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "flag": "AR",
 "cancel_nos": ["YCFAP0000000000001"], "sign": "转", "voucher_date": "2026-09-30"}
```

```json 响应
{"ok": true, "acc": "801", "flag": "AR", "proc_style": "9I", "out_sign": "AR",
 "cancel_nos": ["YCFAP0000000000001"], "rows": 2, "pz_id": "AR0000000000002", "making_system": "AR",
 "voucher": {"year": 2026, "period": 9, "sign": "转", "no": 2, "num": "转-0002", "date": "2026-09-30"},
 "lines": [{"entry": 1, "account": "2202", "debit": 100.00, "credit": 0}, {"entry": 2, "account": "1122", "debit": 0, "credit": 100.00}]}
```

处理号前缀、处理和凭证来源：

| 前缀 | 处理 | 凭证来源 | 备注 |
| --- | --- | --- | --- |
| `YCFAP` / `FCYAR` | 应收冲应付 / 应付冲应收 | `ZZ` | |
| `BZAR` / `BZAP` | 并账 | `BZ` | |
| `HRAR` / `HPAP` | 红票对冲 | `AR` / `AP` | |
| `SYRAR` / `SYPAP` | 汇兑损益 | `SY` | 默认关闭；须 `pl_code` |
| `PJJAR` | 票据结算 | `PJ` | |
| `PJTAR` | 票据贴现 | `PJ` | 可给 `expense_code` |
| `PJBAR` | 票据背书 | `PJ` | |
| `CLAR` | 票据退回 | `PJ` | |
| `PJJAP` | 应付票据结算 | `PJ` | 默认关闭；借应付票据、贷银行 |
| `CLAP` | 应付票据退回 | `PJ` | 默认关闭；借应付票据、贷应付账款 |
| `HXAR` / `HXAP` | 核销制单（`9P`） | `HX` | 条件见下 |
| `HZAR` | 坏账发生 / 收回 / 计提 | `JT` | 默认关闭；一次只能是同一种坏账处理，否则 409 |

| 项 | 规则 |
| --- | --- |
| 默认关闭 | `PJJAP`、`CLAP`、`HZAR`、`SYRAR` / `SYPAP`（见 [写入开关](../../guide/writes.md#enable-writes)）：取消、制单和 `arap/voucher/delete` 删其凭证同样受限 |
| 不收 | 应付票据的贴现、背书批次 `PJTAP`、`PJBAP`（400） |
| 核销（`9P`） | 第一级写入；须开启应收 / 应付选项 `bHXNeedZd`（未开启 409）；`TmpZD1` 命中 `iLink=3/6` 受控行需补记往来明细时 409。取消用 [`arap/voucher/delete`](#voucher-delete) |
| 外币批次 | 只支持汇兑损益、核销（`9P`）和坏账发生（`9G`），其他处理的外币批次 409 |
| `pl_code` | 汇兑损益批次必填（U8 在制单界面选，接口不代选），须为本币末级未封存科目，否则 400 |
| `expense_code` | 贴现费用科目，不超过 40 位、不含空白，只用于 `PJTAR`，省略取基本科目设置；其他批次给了 400 |
| `sign` | 省略为「转」（票据结算、贴现为「收」，应付票据结算为「付」）；账套没有该类别时同 [`arap/voucher`](#voucher) |
| `voucher_date`、`digest` | `voucher_date` 省略取各批次处理日期中最晚的；`digest` 省略取往来明细上的摘要 |
| `cash_items` | 形状和规则同 [现金流量项目](#cash-items)。票据处理和坏账收回（`9H`）的凭证按数据来源给对方分录挂项目，推不出时 409 |
| 不挂项目 | 应收冲应付、并账、红票对冲、汇兑损益、坏账发生 / 计提的凭证，给了 `cash_items` 400 |
| 响应 `lines` | 辅助项同 [`arap/voucher`](#response) |
| 权限 | 功能权限 `AR0508` / `AP0508`；数据权限按本侧（`flag`）往来明细的往来单位、部门、业务员 |

**坏账处理的凭证**（来源 `JT`，`coutsysname` 为 `AR`）：

| 项 | 规则 |
| --- | --- |
| 计提分录 | 借坏账准备参数里的对方科目，贷坏账准备科目 |
| 发生分录 | 每行借坏账准备科目，贷该行的应收科目（带客户辅助项） |
| 收回分录 | 借收款单表头的结算科目（要求现金流量项目时取法同收款单制单），贷坏账准备科目。表头没有结算科目 409 |
| 科目检查 | 须是登录年度的末级科目，否则 409「坏账准备参数里的科目 X 不存在或不是末级」 |
| 回写 | 往来明细（`9G` / `9H`）记凭证信息；`9H` 另回写收款单的审核行和表头，收款单已在其他会话制单时返回 409；`9F` 回写参数行 |
| U8 制单引擎 | 外币坏账发生（`9G`）及直接转销法（`iJtStyle=4` / `iBadAccDeal=4`）的 `9G` / `9H` 经 `AP_ZD` 生成；直接转销法按 `Ap_InputCode`（`cNote_f='hzrzkm'`、`cArCodeName=<币种>`）取损益科目 |

## 只读例外 {#read-only}

只读账套上制单默认 403 `account_read_only`，可配只读例外开放，见 [只读账套](../../guide/writes.md#read-only) 和 [配置](../../configuration.md)。

| 接口 | 旧写法（按 `operators` 或 `callers`） | `open` |
| --- | --- | --- |
| `arap/voucher` | `{"type":"arap","op":"voucher","voucher":"sale_invoice"}`，`voucher` 另可为 `ar_receipt`、`purchase_invoice`、`ap_payment`、`ar_bill` | `arap/voucher:<类型>`（8 类单据）；混合制单另用 `:sale_invoice+mixed`、`:ar_bill+mixed` |
| `arap/voucher/redo` | `{"type":"arap","op":"voucher_redo","voucher":"sale_invoice"}`，只能是 `sale_invoice` | `arap/voucher/redo:sale_invoice`、`:purchase_invoice`；其他类型不能开放 |
| `arap/voucher/delete` | `{"type":"arap","op":"voucher_delete","voucher":"sale_invoice"}`，`voucher` 另可为 `purchase_invoice`、`ar_bill` | `arap/voucher/delete:sale_invoice`、`:purchase_invoice`、`:sale_invoice+mixed`、`:ar_bill+mixed` |
| `arap/process/voucher` | 不支持 | 按处理号开头的字母：`arap/process/voucher:BZAR`、`:CLAR`、`:HXAR`、`:HZAR`、`:PJJAP`、`:PJJAR`、`:PJTAR`、`:SYRAR`、`:YCFAP`；其余前缀不能开放 |

`open` 允许配置的编号及启动校验见 [配置](../../configuration.md)。

| 项 | 说明 |
| --- | --- |
| 写入策略 | 另需放行 `{"type":"arap","ops":["voucher"]}`；重做为 `voucher_redo`，取消制单为 `voucher_delete` |
| 互不连带 | `voucher`、`voucher_redo`、`voucher_delete` 三种例外互不连带；核销的例外不连带开放制单 |
| 请求匹配 | 路径须恰好是对应接口，请求体 `type` 须等于 `voucher`（区分大小写），`flag` 须与类型同侧。预演和带键重发同样判定 |
| 应收单（旧写法） | `ar_bill` 只放行与销售发票合并制单、合并取消；单独制单、应收单之间合并 403。单独制单用 `open` |
| 混合类型 | 只放行销售发票加应收单（两类张数比例不限，合计 2 到 20 张），其他混合 403；取消制单同样。每种类型均须有一项例外命中同一请求（账套、操作员、已验签调用系统），缺一种 403 |
| 审计 | 混合类型时 `read_only_match` 记顶层 `type` 那项的种类 |
| `with_arap_verify` | 须同时命中该单据类型的 `arap/voucher` 例外和 `vouchers/arap_verify` 例外（两项可分别按操作员、调用系统），且 `dry_run: true`，否则 403 `account_read_only`。`ids` 只能是同一类发票 |
| `with_arap_unverify` | 须同时命中该单据类型的 `arap/voucher_delete` 例外与 `vouchers/arap_unverify` 例外，写入策略须同时放行 `(arap, voucher_delete)` 与 `(<type>, unverify)` |

<details markdown="1"><summary>U8 实现</summary>

**制单 `arap/voucher`**

- 现金流量：总账选项 `bXJLL`；现金流量科目是 `code.bCashItem`；数据来源的 `bDir` 为 1 对借方行、0 对贷方行。
- 取消制单的核对列：往来明细的 `cFlag` = `flag`、`cProcStyle = cVouchType`。
- 外部业务号核对：总账凭证按 `coutbillsign` = 单据类型、`coutid` = 单号、`coutno_id` = 外部业务号匹配；`bill_code` 是凭证行的 `coutid`；往来明细上的凭证标记是 `cPZid`（= 凭证的 `coutno_id`）。
- 分录来源：常规单据制单由接口按 U8 的制单规则拼分录；合并选项开启的合并制单、现结发票（`XJ`）、核销（`9P`）、外币坏账发生（`9G`）、直接转销法坏账（`9G` / `9H`）和 `use_engine` 预演经 U8 制单引擎 `U8ApVoucher.Voucher_Proc.AP_ZD` 生成分录。
- 保存：经 U8 凭证导入组件 `U8PzInsert.clsPZInsert.Transact`（同总账新增，组件自行提交，不套在接口的事务里；调用前连接上有未结束的事务时不调用、返回 500），再做与 U8 相同的回写。
- 三步：
  1. 事务：带锁读单据、过前置检查、拼分录，取外部业务号：`Ap_CancelNo` 里 `cType='PZ'`、`cFlag=AR|AP` 的号加一（`AR` / `AP` 加 13 位补零数字，如 `AR0000000000001`；已被占用就往后跳），提交。
  2. `Transact` 保存凭证（缺省 `renewproofno="y"`、U8 取凭证号；请求指定 `no` 时桥在第 1 步已复用 `GlCheck` 校验前后凭证序时与本期最新日期，预演与正式一致，再发 `renewproofno="n"` 与 `<voucher_id>`，U8 在手工编号账套上按该号保存）。报文带外部来源：`voucher_making_system` = `AR` / `AP`、`reserve1`（`coutsign`：付款单 `RP`、应付单 `AR`，其余同 `flag`；退款单两种均为 `RP`）、`reserve2` = 外部业务号、每条分录 `bill_type` / `bill_id` / `bill_date`（单据类型、单号、制单日期）。按 `AR` / `AP` 被拒且确认未写入时（指定 `no` 且目标号已被他人凭证占用时直接 409，不重试也不误报 504）改用 `GL` 再导一次（响应 `making_system` 说明实际值），仍被拒 409 `u8_rejected`。指定 `no` 时若 U8 编到了别的号，仅当未降级为 `GL`、目标号未写且新号上分录、外部业务号 `coutno_id`、制单日期与制单人均明确匹配本次调用时才补偿删除并 409，否则绝不删除、返回 504 并带出目标号与实际返回号。然后（不在事务里）核对 U8 返回的凭证号上正是这张凭证（行数、借贷合计、未记账），否则 504，不碰它。
  3. 事务：补齐凭证的来源列（`coutsysname`、`coutsign`、`coutno_id`、`coutbillsign`、`coutid` 等）、与 U8 制单一致的列（受控科目行 `ccodecontrol` = 科目的 `cother`、`bvalueedit`、`bPCSedit`、`bCusSupInput` 为 0，其余行 `ccodecontrol='! AR AP #'`、这三列为 1；`bvouchmoneyhold=0`、`iprice=0`、`ctext1` / `ctext2` 为空、`doutdate` = 该行来源单据的单据日期；`GL_CodeRemark` 每个分录一行，U8 制的凭证通常也是这样，少数没有）和 `GL_CashTable.csign`，做回写：往来明细 `cPZid`、`dPZDate`、`cGLSign`、`iGLno_id`、`isignseq`（凭证的会计期间）、`ino_id`（该明细行所在分录的分录号）；发票表体 `cClue` = 外部业务号、`cPZNum`（如 `转-0001`）、`dSignDate`；收付款单、应收应付单表头 `cPzID`、`cPZNum`、`doutbilldate`。核对回写完整、外部业务号没有撞号（U8 客户端取号不等接口的锁：总账里只有本凭证用这个号，往来明细里用这个号的正好是本单的原始行），都对才提交。
- 第 3 步失败：撞号时仅按凭证键删除本凭证，不清除其他凭证的回写。
- 锁键：单据键（`sale_invoice:<id>` 等）、`new:gl`（与总账新增共用）、`arap:voucher:AR|AP`，受全局写闸门约束。合并制单锁键是每张单据的单据键加凭证键。
- 凭证之后可在总账审核、记账。
- 取科目用的表：对方科目设置 `AP_OppCodeSet`（`cFlag`、会计年度）、基本科目设置 `Ap_InputCode`、现金流量项目数据来源 `GL_CashItemDataSource`。往来明细 `Ap_Detail` / `Ar_Detail`，收付款单 `Ap_CloseBill`，应收应付单 `Ap_Vouch` / `Ap_Vouchs`，发票表体改写收入科目的行主键是 `SaleBillVouchs.AutoID`。

**坏账处理的凭证**

- 坏账准备参数里，对方科目列是 `cDyCode`，坏账准备科目列是 `cHzCode`。
- `9G` / `9H` 往来明细回写 `cPZid`、`cGLSign`、`iGLno_id`、`dPZDate`；`9H` 另回写收款单自身的审核行（`cProcStyle = cVouchType = 48`，`ino_id` 取借方银行分录）和收款单表头的 `cPzID`、`cPZNum`、`doutbilldate`；`9F` 回写参数行 `cPZID`。

**取消制单 `arap/voucher/delete`**

- 接口在请求连接的一个事务里执行与 U8 相同的删除和清除。删未记账凭证（`GL_accvouch`、`GL_CashTable`、`GL_CodeRemark`）；同 U8 清除发票表体、`Ar_BadPara`、`AR_RZDetail`、`Ap_Vouch`、`Ap_CloseBill`、`Ap_Note_Sub`、`CM_Balance` 上的凭证号，往来明细的 `cPZid`、`cGLSign`、`iGLno_id`、`isignseq`（`dPZDate`、`ino_id` 不清）。
- 锁键只有 `arap:voucher:AR|AP`，受全局写闸门约束。外部业务号序列 `Ap_CancelNo` 不回退；删除时按 `GL_mvcontrol` 检查凭证是否正被其他会话编辑。

**凭证重做 `arap/voucher/redo`**

- 找凭证：按外部业务号（`GL_accvouch.coutno_id`）；找不到时按往来明细（`cPZid` = 外部业务号）记的 `dPZDate`、`cGLSign`、`iGLno_id` 找同年度、同类别、同凭证号、同制单日期的凭证，若它每一行的 `coutsysname` 为空、`coutno_id` 是 `GL` 开头的，并且都带导入器保留下来的制单标记（`bvouchAddordele=1`、`ioutperiod` 有值、`doutbilldate` = 往来明细的 `dPZDate`），即上次重做在导入之后中断的凭证。这些标记只排除在总账客户端录入的凭证；经凭证导入进总账的凭证（外部导入、本桥的总账接口等）同样带着，标记分不开，认错由补回前的核对挡住：按各单据的往来金额切分（借方、贷方合计都须等于往来金额）、往来分录的科目和往来单位须是该单据往来明细上的，再过带行锁的凭证状态闸门，任何一项不符均不写入。
- 三步：
  1. 事务：带锁找凭证（中断的先在单独的事务里补回来源列）、闸门同取消制单的凭证闸门（文案「不能修改」），另要求引用它的往来明细均为本侧请求 `type` 对应单据类型（全部 8 类 AR/AP 单据：销售发票 `26`/`27`、采购发票 `01`/`02`/`03`、收付款单与退款单 `48`/`49`、应收应付单 `R0`/`P0`）的原始行（正负混行销售发票重做拒绝 409）；读前像、识别当前的收入 / 对方科目和摘要；核对 `expect`；按来源单据重拼（`ArapVoucherPlan` 同制单，没给的科目、摘要沿用当前值，给了 `line_digests` 时没给的行沿用认得出的按行摘要；凭证类别、制单日期、附单据数取原凭证；合并制单的单据按各自往来行的分录号排序，没有分录的行不参与）；核对不变量，并用第 3 步的算法在拼出的分录上试算一遍分录归属和往来明细对应，与拼出的不同就 409；提交（预演在此停止）。
  2. 导入前复核凭证号、凭证状态、分录摘要（发生变化时返回 409，未写入任何数据；复核到导入器读凭证之间仍有毫秒级窗口），再 `U8PzInsert.Transact` 原号修改（`proc="edit"`、`renewproofno="false"`、`voucher_id` = 原凭证号，`enter` = 原制单人，导入器按它写 `cbill`）。导入器修改时删旧行插新行（`i_id`、`RowGuid`、`tvouchtime`、`cpzchcode` 重写），并将来源列改为总账自身的值：`coutsysname` 空、`coutsign` 空串、`coutno_id` 替换为新的 `GL` 外部业务号、`coutbillsign` / `coutid` / `coutaccset` / `ioutyear` / `doutdate` 清空、`ccodecontrol` 空、受控行的 `bvalueedit` / `bPCSedit` / `bCusSupInput` 改 1、`bvouchmoneyhold=1`、`ctext1` / `ctext2` 空串、`iprice` = 单价，删除 `GL_CodeRemark`；`ioutperiod`、`doutbilldate`、`bvouchAddordele`、往来明细、发票表体均不变。
  3. 事务：用与制单第 3 步同一段回写补回全部来源列和 U8 制单的列。
     - 每行属于哪张单据只按持久的数据算：借方行、贷方行各按单据顺序、按每张单据的往来金额切分（单张也要正好凑满）。
     - 写之前核对每张单据的往来分录：科目、借贷方向和往来单位是该单据往来明细上的，合计等于往来金额，每条分录的金额等于归到它的明细行合计。
     - 往来明细的 `ino_id` 按制单合并的规则指向本单据里科目、借贷方向、往来单位（以及分录带的部门、个人、项目）相符的分录；几条分录分不开（没有合并）时按顺序一行一条。金额为 0 或合并后抵消为 0 的行没有分录。
     - 发票原始明细（`cProcStyle` = `cVouchType`）的 `isignseq` 写成凭证期间（同制单，核销等其他行不动）。
     - 核对后提交，再在新连接上回读：分录与重拼的一致、来源列、往来明细的指向、`GL_mvcontrol` 没有残留。
- 锁键只有 `arap:voucher:AR|AP`，与本侧制单、取消制单串行，受全局写闸门约束。
- `rows_hash` / `after_hash` 里金额按两位小数、数量按账套数量小数位（`iStrsQuanDecDgt`）四舍五入。

**处理制单**：见上文各处理的凭证来源；凭证键同 `arap/voucher`。

</details>
