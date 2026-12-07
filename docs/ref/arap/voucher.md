---
title: 制单
summary: 应收应付单据和处理批次生成总账凭证，以及取消制单。
---

对应 U8 应收（应付）款管理的「制单处理」。三个接口：

| 接口 | 作用 |
| --- | --- |
| [`arap/voucher`](#voucher) | 一张已审核的单据生成一张总账凭证；也可把同类型 2 到 20 张合并制单 |
| [`arap/voucher/delete`](#voucher-delete) | 按外部业务号删除凭证并清掉单据上的凭证号 |
| [`arap/process/voucher`](#process-voucher) | 为核销之外的处理（转账、并账、票据、坏账、汇兑损益等）按处理号制单 |

生成的凭证之后可在总账审核、记账；要改先取消制单再重做（总账的修改、作废、删除只收总账自己做的凭证，见 [总账凭证](../gl/vouchers.md)）。登录子系统就是 `flag`。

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
| `type` | 应收：`sale_invoice`（26 / 27）、`ar_receipt`（48）、`ar_bill`（R0）、`ar_refund`（客户退款 49）；应付：`purchase_invoice`（01 / 02）、`ap_payment`（49）、`ap_bill`（P0）、`ap_refund`（供应商退款 48）。须与 `flag` 同侧，否则 400 |
| `id` | 单据主键：发票 `SBVID` / `PBVID`，收付款单和退款单 `iID`，应收应付单 `Auto_ID`。与 `ids` 只能给一个 |
| `ids` | 可选，合并制单：`[{"type": …, "id": …}, …]`，2 到 20 项，`type` 都相同、`id` 不重复，否则 400。经 API 时顶层 `type` 可省略（取 `ids` 的）；直接调桥时顶层 `type` 必填且与各项一致 |
| `sign` | 可选，凭证类别（`dsign.csign`，不能是调整期类别）。省略时：凭证里有现金或银行科目（`code.bcash` / `bbank`）时，第一行这种科目在借方用「收」、在贷方用「付」，否则「转」；该类别不存在 409，请指定 |
| `voucher_date` | 可选，制单日期 `yyyy-MM-dd`，缺省取单据日期（合并制单取最晚的单据日期）。请求的 `date` 是登录日期，不是制单日期 |
| `digest` | 可选，摘要，最多 120 字。缺省取往来明细上的摘要（往来行优先），都没有就是「销售 / 购 / 收 / 付」加往来单位名称；给了就每行相同；合并制单缺省时各单据的分录用各自的摘要 |
| `cash_items` | 可选，指定现金流量项目：`{"<科目编码>": "<现金流量项目编码>"}`，最多 20 个科目，科目编码不超过 40 位、项目编码不超过 20 位、都不含空白，科目不分大小写不能重复，否则 400。项目须存在（`fitemss98`）且未关闭，否则 400（`field` 为 `cash_items.<科目>`）；科目在本次凭证里没有要挂项目的分录 400「科目 X 在本次凭证里没有现金流量行」（`field` 为 `cash_items`） |
| `income_accounts` | 可选，只收 `sale_invoice`：按表体行改写收入科目，见 [改写收入科目](#income-accounts) |
| `with_arap_verify` | 可选，布尔，只收发票，只能和 `dry_run: true` 一起用（否则 400）：预览未审核发票的凭证，见 [预览](#preview) |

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

**收入、采购、税金科目**（从不猜科目）

| 步骤 | 规则 |
| --- | --- |
| 1 对方科目设置 | 行上填了的键（存货、存货分类、往来单位、往来单位分类、销售 / 采购类型、地区、币种、税率）都要与单据一致，分类和地区按编码前缀。取最具体的一行：第一个填了的键越靠前越具体，同一个键比编码长度。同样具体的几行给出不同科目 409 |
| 2 基本科目设置 | 没有匹配行时用：销售收入 `xssrkm`、应交增值税 `xssjkm`、采购 `cgkm`、采购税金 `cgsjkm` |
| 3 都没有 | 409；采购发票是「采购发票制单暂不支持：账套未设置采购科目」 |

**科目与辅助项**

| 科目与辅助项 | 规则 |
| --- | --- |
| 科目 | 科目要存在、末级、未封存、不核算外币，否则 409。 |
| 档案值 | 分录上的档案值同 [总账新增](../gl/vouchers.md) 逐项再查：部门存在且末级，人员、客户、供应商、结算方式存在，现金流量项目存在且未关闭，否则 409「第 N 行分录的部门 … 不存在或不是末级部门」之类。 |
| 辅助核算 | 辅助核算只按科目要求（`bcus` / `bsup` / `bdept` / `bperson` / `bitem`）填，值取自单据：客户 / 供应商取往来单位（`AR` 只能是客户、`AP` 只能是供应商），部门、个人取明细行或表体行，个人没有部门时取人员档案的部门；项目大类是「存货核算」（`fitem.ctable = inventory`）时项目取存货编码，其余大类要单据行上带了同一大类的项目。缺值 409。 |
| 业务员姓名 | 有客户或供应商辅助项的行另写业务员姓名（单据没有业务员写 `-`）。 |

**合并、现金流量、其他**

| 项 | 说明 |
| --- | --- |
| 合并 | 应收应付选项 `bYPzKMHB`（发票、应收应付单）/ `bSPzKMHB`（收付款单）为真（缺省）时，同科目、同方向、同辅助项的行合并（科目是 `income_accounts` 改写后的）。借方在前，同方向保持上面的先后。借贷必须平、2 到 200 行，否则 409。 |
| 现金流量 | 总账开启现金流量核算、凭证里既有现金流量科目又有别的科目时，别的科目每行按「现金流量项目数据来源」挂一个项目，金额方向同该行。取法见下一行。 |
| 现金流量取法 | 按科目编码前缀匹配，取最长的前缀；借方行、贷方行分别匹配；有起止日期的按制单日期。定不下来（没有匹配的前缀，或同样长的前缀给出不同项目）409「科目 X 的现金流量项目无法按数据来源唯一确定，请用 cash_items 指定，或在 U8 客户端制单」。 |
| 范围 | 附单据数 = 单据张数。只做本币（本位币、汇率 1）、蓝字（金额不为负）单据；外币、红字 409。 |
| 退款单凭证 | U8 审核时把退款登记成负数往来明细，凭证与 U8 客户端生成的退款凭证一致：往来行在前、红字（金额为负，留在明细的那一方），结算行翻到同一方、记正数，借贷合计相等（都可以是 0） |
| 退款单借贷与类别 | 供应商退款借 应付 −金额、借 银行 +金额，凭证类别缺省「收」；客户退款贷 应收 −金额、贷 银行 +金额，缺省「付」 |
| 退款单摘要与现金流量 | 摘要缺省同收付款单，都没有时「收{供应商}退款」/「付{客户}退款」。现金流量行同分录的列和符号（往来红字行的现金流量也是负数），数据来源的方向按分录所在的列取 |
| 退款单不拼的情形 | 往来明细之外的费用行不拼：往来明细有 `iFlag` 0 / 3 / 6 以外的行或借贷不平 409，请在 U8 客户端制单 |

### 前置检查 {#gates}

在事务里带锁检查，409 `state_mismatch`，文案尽量用 U8 的。

| 情形 | 结果 |
| --- | --- |
| 单据不存在 | 404 |
| 类型不在上表 | 400 |
| 未审核（发票：未应收 / 应付审核）或没有审核登记的往来明细 | 409 |
| 已制单 | 409「凭证已生成，不能重复制单。」 |
| 现结 / 现付发票（往来明细有 `cProcStyle='XJ'` 行） | 409「现结发票请在 U8 客户端制单」 |
| 已用于坏账收回的收款单 | 409「收款单 X 已用于坏账收回（处理号 HZAR…），请对坏账收回制单」，用 [`arap/process/voucher`](#process-voucher) 对该处理号制单 |
| 总账里已有本单的凭证（来源单据类型、单号与本单一致，制单系统 `flag` 或 `GL`，不论是否记账），而它的外部业务号没有本单任何往来明细引用（上次制单 504 留下的） | 409「单据已有一张没有回写的凭证 …（外部业务号 …）…」，核对后用取消制单或在 U8 删除该凭证再制单；存货核算结转成本的凭证（制单系统 `IA`）不算 |
| 单据登记期间应收（应付）已结账；制单日期早于单据日期、不在登录年度内、总账该期间已结账、应收（应付）该月已结账；违反制单序时控制（`bMakShtSort`） | 409 |
| 科目、辅助项、现金流量、凭证类别如上 | 409 |

### 响应与预演 {#response}

| 项 | 说明 |
| --- | --- |
| `lines`、`bills` | `lines` 是提交后回读的凭证行，每行另有 `bill_code`（来源单据号）。`bills` 是本凭证覆盖的单据 `[{"type","id","code","vouch_type"}]`（按请求顺序，单张制单也有一项）；`type`、`id`、`code` 是第一张。 |
| `making_system` | `making_system` 是实际的制单系统（`AR` / `AP`，被拒时可能为 `GL`）。 |
| `income_lines` | 销售发票另有 `income_lines`，见下节。 |
| 预演 | 响应 `detail.voucher` 是计划的凭证：`flag`、`iyear`、`iperiod`、`csign`、`date`、`pz_id`（随回滚撤销，实际制单重新取号）、`lines`（每行 `entry`、`account`、`account_name`、`digest`、`debit`、`credit` 和辅助项；合并制单另有 `bill_code`）、`lines_total`、`sources`，销售发票另有 `income_lines`。预演的事务回滚，外部业务号、凭证号都不消耗。 |

### 改写收入科目 {#income-accounts}

U8 的对方科目设置只能按存货、存货分类、往来单位等取收入科目（例如不能按仓库），调用方可按表体行指定。`income_accounts` 只收 `sale_invoice`：`{"<发票表体行主键>": "<科目编码>"}`（销售发票表体行 `AutoID`），最多 200 行，键是正整数（不带前导 0），科目编码不超过 40 位且不含空白，否则 400。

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
| 规则 | 该行的收入（贷方）分录直接用给的科目；对方科目设置 / 基本科目设置只为填 `default_account` 尽量查一次，查不到或有同样具体、科目不同的几行时 `default_account` 为 `null`，不影响制单。销项税、往来分录不改，没列的行照旧。 |
| 校验 | 科目照常校验：按制单年度存在、末级、未封存、不核算外币；辅助项按该科目的要求从单据取，取法与默认科目相同。不合格 409，消息以「income_accounts 发票行 <AutoID> 指定的收入科目：」开头，`field` 为 `income_accounts.<AutoID>`。 |
| 400 | 行不属于本次制单的发票（合并制单时不属于任何一张），或该行本币无税金额为 0（不出收入分录）：400「发票行 X 不属于本次制单的发票，或该行本币无税金额为 0、没有收入分录」，`field` 为 `income_accounts.<AutoID>`。 |
| 合并 | 合并按改写后的科目分组：两行改到同一科目、辅助项相同时合成一条分录，改到不同科目时分开。 |
| `income_lines` 字段 | `income_lines` 每项：`bill_code`、`line_id`（发票表体行 `AutoID`）、`inventory`、`amount`（本币无税金额）、`default_account`（改写且取不到时为 `null`）、`account`（实际用的科目）、`overridden`（是否 `income_accounts` 给的）、`entry`（合并后所在的分录号）。金额为 0 的行不出分录、不在其中。预演同样带 `income_lines`，调用方可据此显示「默认 → 改为」。 |

### 预览未审核发票的凭证 {#preview}

制单要用应收（应付）审核时登记的往来明细，往来科目由 U8 在审核时确定，所以普通预演要求发票已审核。`with_arap_verify: true`（只和 `dry_run: true` 一起用）让预演在同一个事务里先对未审核的发票执行 `vouchers/verify` 的 `action=arap_verify`，再拼分录，最后连同审核登记、外部业务号一起回滚。预览的分录就是「先审核、再制单」实际会写的分录。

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
| 已审核发票 | 已审核的发票不再审核，照常预演；`detail.voucher.arap_verify_simulated` 列出本次模拟了审核的发票主键。 |
| 审核日期 | 审核日期是请求的登录日期 `date`，审核闸门同 `vouchers/verify`（未复核、审批流、已结账等 409）。之后真正审核时用同一个 `date`、同样的 `digest` / `voucher_date` / `income_accounts`，结果才与预览一致。 |
| 权限 | 另需「应收审核」（`AR`）或「应付审核」（`AP`）的功能权限，数据权限同审核。 |
| 编号消耗 | 不消耗外部业务号和凭证号；往来明细的自增主键（`Auto_ID`）会因回滚留下空号。 |
| 400 | 不带 `dry_run` 时 400「with_arap_verify 只能和 dry_run 一起用」；不是发票 400。 |
| 审核组件提交 | 预演里 U8 审核组件若自行提交了事务（实测销售、采购发票都没有），立刻 504 `outcome_unknown`，不再往下拼分录，请核对该发票的审核状态。 |

### 合并制单 {#merge}

用 `ids` 把同类型的 2 到 20 张单据合成一张凭证，与 U8 合并制单的凭证一致（例如多张收款单一张凭证，每行 `coutid` 是该行来源单据号）。

| 项 | 说明 |
| --- | --- |
| 检查 | 逐张带锁读单据、过上面全部前置检查；任一张不合格整笔拒绝，消息前加「ids 第 i 张（id …）」，`field` 是 `ids.<i>`。 |
| 分录与回写 | 每张单据各自拼分录、只在本单内合并，再整张排序（借方在前，同方向按单据顺序）；制单日期不早于任何一张单据日期；一个外部业务号、一张凭证，各单据逐张回写。 |
| 预演与取消 | 预演的 `detail.voucher.sources` 列出全部单据，每行分录带 `bill_code`。取消用 [`arap/voucher/delete`](#voucher-delete) 一次完成。 |
| 不做 | 不做混合类型（如发票和收款单一张凭证）、核销制单。 |

### 注意事项 {#voucher-notes}

| 项 | 说明 |
| --- | --- |
| 幂等与 504 | 建议带[幂等键](../../guide/writes.md#idempotency)，收到 504 先查 [`idempotency/get`](../system/idempotency.md)。未带键时，按单号或错误消息里的外部业务号到 [`gl/vouchers/list`](../gl/vouchers.md) 核对（504 时往来明细上的凭证标记往往还是空的，不能只看它）。若总账已有未回写的凭证，重投会 409 并点名该凭证，不会重复制单。 |
| 失败处理 | 回写失败（包括单据在两步之间被 U8 客户端制了单、外部业务号撞号）时，接口删掉刚生成的凭证并清掉回写，409 `state_mismatch`「制单回写失败（…），已删除刚生成的凭证 …」，单据仍未制单。<br>删不掉 504 `outcome_unknown`，消息带凭证号和外部业务号，请在 U8 里删除该凭证。<br>生成凭证的调用异常、返回无法解析或没有凭证号，504 `outcome_unknown`（凭证可能已保存）。提交后回读凭证行和往来明细，对不上或读不出 504。 |
| U8 拒绝 | 凭证被 U8 拒绝时 409 `u8_rejected`，带 U8 原文（外部业务号已消耗，同 U8 不回退）。 |
| 权限 | 应收 `AR0508`、应付 `AP0508`（U8 授权目录「生成凭证」）；数据权限按单据表头的往来单位（必控）、部门、业务员（同核销）。 |
| 只读账套 | 只读账套上 403 `account_read_only`，可配只读例外开放，见下文「只读例外」。 |

## 取消制单 {#voucher-delete}

按外部业务号删除应收（应付）生成的凭证，并清掉单据上的凭证号。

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
| `pz_id` | `pz_id` 是 `arap/voucher` 返回的外部业务号，或 U8 里制单的单据往来明细上记的外部业务号；`AR` / `AP` 后接 1 到 20 位数字，前缀要与 `flag` 一致，否则 400。 |
| 合并制单 | 合并制单的凭证同样一次取消：引用它的全部单据在同一个事务里清掉凭证号。 |
| 权限 | 功能权限同制单（`AR0508` / `AP0508`）；数据权限按往来明细的往来单位、部门、业务员。 |
| 处理批次的凭证 | 取消处理批次的凭证（整批引用）只清凭证号；其中坏账收回（`9H`）的凭证连同收款单审核行和表头的凭证号一起清。坏账处理、应付票据处理的凭证默认关闭，条件同 [坏账](bad-debt-fx.md#bad-debt)。 |

**拒绝条件**（带锁检查）：

| 情形 | 结果 |
| --- | --- |
| 没有这张凭证 | 404 |
| 一个外部业务号对应多张凭证 | 409 |
| 来源不是发票、收付款单、应收应付单（`coutbillsign` 不是 `26`、`27`、`01`、`02`、`48`、`49`、`R0`、`P0`） | 409 |
| 应收、应付往来明细里引用该外部业务号的行，有一行不是本方上述 8 类单据的原始行 | 409「该凭证不是发票 / 收付款单 / 应收应付单制单或处理制单（应收冲应付、应付冲应收、并账、汇兑损益、红票对冲、票据处理、坏账处理整批）生成的，请在 U8 客户端删除」。<br>核销（`9P`）、转账等处理生成的凭证也带原单的单据类型，删除时 U8 各有回写，接口不做。<br>没有往来明细引用的凭证（例如制单 504 留下的）可以取消 |
| 凭证已记账、已审核、已出纳签字、所在期间已结账 | 409，U8 原文：「此凭证已记账，不能删除」等 |
| 已做银行对账或往来两清；被红字冲销；正被别人编辑；不是本系统生成的（`coutsysname` ≠ `flag`） | 409 |
| 应收（应付）在凭证月份或单据登记期间已结账 | 409 |
| 提交前核对：凭证行、往来明细、发票线索号、表头凭证号仍引用该外部业务号 | 409 `u8_rejected`（回滚）；提交后读不出或仍有引用 504 `outcome_unknown`，已提交，先核对，不要直接重投 |

外部业务号不回退（同 U8）。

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
| `HRAR` / `HPAP` | 红票对冲 | | |
| `SYRAR` / `SYPAP` | 汇兑损益 | `SY` | 默认关闭；须 `pl_code`，只做本币批次 |
| `PJJAR` | 票据结算 | `PJ` | |
| `PJTAR` | 票据贴现 | `PJ` | 可给 `expense_code` |
| `PJBAR` | 票据背书 | `PJ` | |
| `CLAR` | 票据退回 | `PJ` | |
| `PJJAP` | 应付票据结算 | `PJ` | 默认关闭；借应付票据、贷银行，缺省类别「付」 |
| `CLAP` | 应付票据退回 | `PJ` | 默认关闭；借应付票据、贷应付账款 |
| `HZAR` | 坏账发生 / 收回 / 计提 | `JT` | 默认关闭；一次只能是同一种坏账处理，否则 409 |

默认关闭的批次（见 [写入开关](../../guide/writes.md#enable-writes)）：`PJJAP`、`CLAP`、`HZAR`、`SYRAR` / `SYPAP`，它们的取消、制单和 `arap/voucher/delete` 删其凭证同样受限。应付票据的贴现、背书批次 `PJTAP`、`PJBAP` 不收（400）。

| 项 | 说明 |
| --- | --- |
| `pl_code` | 汇兑损益科目编码（U8 在制单界面选，接口不猜），汇兑损益批次必填。 |
| `expense_code` | 贴现费用科目，不超过 40 位、不含空白，只用于 `PJTAR` 批次，省略取基本科目设置；其他批次给了 400。 |
| `sign`、`voucher_date`、`digest` | `sign` 省略为「转」；`voucher_date` 省略取各批次处理日期中最晚的；`digest` 省略取往来明细上的摘要。 |
| `cash_items` | `cash_items`（形状和规则同 [制单](#voucher)）：票据处理和坏账收回（`9H`）的凭证按「现金流量项目数据来源」给对方分录挂现金流量项目，推不出时 409「…请用 cash_items 指定，或在 U8 客户端制单」；其他处理（应收冲应付、并账、红票对冲、汇兑损益、坏账发生 / 计提）的凭证不挂项目，给了 400「科目 X 在本次凭证里没有现金流量行」。 |
| 权限 | 功能权限 `AR0508` / `AP0508`（制单）。数据权限按往来单位。 |

**坏账处理的凭证**（来源 `JT`，`coutsysname` 为 `AR`）：

| 项 | 规则 |
| --- | --- |
| 分录 | 计提：借参数里的对方科目、贷坏账准备科目。<br>发生：每行借坏账准备科目、贷该行的应收科目（带客户辅助项）。<br>收回：借收款单表头的结算科目（要求现金流量项目时同 `arap/voucher` 收款单的取法）、贷坏账准备科目；表头没有结算科目 409（收款单行的应收科目不能代替）。 |
| 科目检查 | 科目须是登录年度的末级科目，否则 409「坏账准备参数里的科目 X 不存在或不是末级」。 |
| 回写 | 往来明细（`9G` / `9H`）记上凭证信息；`9H` 另回写收款单自己的审核行和收款单表头，收款单已在别处制单则回滚 409；`9F` 回写参数行。字段见页末「U8 实现」。 |
| 外币 | 外币坏账发生不能制单（处理制单只收本币明细，409），请在 U8 客户端制单。 |

## 只读例外 {#read-only}

只读账套上制单默认 403 `account_read_only`，可配只读例外开放，见 [只读账套](../../guide/writes.md#read-only) 和 [配置](../../configuration.md)。

| 接口 | 例外 |
| --- | --- |
| `arap/voucher` | `{"type":"arap","op":"voucher","voucher":"sale_invoice"}`，`voucher` 另可为 `ar_receipt`、`purchase_invoice`、`ap_payment`；按 `operators` 或 `callers` |
| `arap/voucher/delete`、`arap/process/voucher` | 不能开放 |

| 项 | 说明 |
| --- | --- |
| 普通预演 | 路径必须恰好是 `arap/voucher`，请求体 `type` 须等于 `voucher`；合并制单 `ids` 每一项的 `type` 也须等于它（区分大小写）。预演和带键重发同样判定。核销的例外不连带开放制单。写入策略另需放行 `{"type":"arap","ops":["voucher"]}`。 |
| `with_arap_verify` | `with_arap_verify: true` 的预演：要同时命中该单据类型的 `arap/voucher` 例外，且同一个请求（账套、操作员、已验签调用系统）单独发 `vouchers/verify` `action=arap_verify` 也会被 `vouchers/arap_verify` 只读例外放行（两项一个按操作员、一个按调用系统也可以）。只读闸门还要求 `dry_run: true`，否则 403 `account_read_only`。`arap_verify` 只登记销售发票，所以采购发票带它在只读账套上仍 403。审计 `read_only_match` 记制单那项的种类。 |

<details markdown="1"><summary>U8 实现</summary>

**制单 `arap/voucher`**

- 现金流量：总账选项 `bXJLL`；现金流量科目是 `code.bCashItem`；数据来源的 `bDir` 为 1 对借方行、0 对贷方行。
- 取消制单的核对列：往来明细的 `cFlag` = `flag`、`cProcStyle = cVouchType`。
- 外部业务号核对：总账凭证按 `coutbillsign` = 单据类型、`coutid` = 单号、`coutno_id` = 外部业务号匹配；`bill_code` 是凭证行的 `coutid`；往来明细上的凭证标记是 `cPZid`（= 凭证的 `coutno_id`）。

- U8 没有可无界面调用的制单组件。接口按 U8 的制单规则拼分录，经 U8 凭证导入组件 `U8PzInsert.clsPZInsert.Transact` 保存（同总账新增，组件自行提交），再做与 U8 相同的回写。
- 三步：
  1. 事务：带锁读单据、过前置检查、拼分录，取外部业务号：`Ap_CancelNo` 里 `cType='PZ'`、`cFlag=AR|AP` 的号加一（`AR` / `AP` 加 13 位补零数字，如 `AR0000000000001`；已被占用就往后跳），提交。
  2. `Transact` 保存凭证（`renewproofno="y"`，U8 取凭证号）。报文带外部来源：`voucher_making_system` = `AR` / `AP`、`reserve1`（`coutsign`：付款单 `RP`、应付单 `AR`，其余同 `flag`；退款单两种都是 `RP`）、`reserve2` = 外部业务号、每条分录 `bill_type` / `bill_id` / `bill_date`（单据类型、单号、制单日期）。按 `AR` / `AP` 被拒且确认未写入时改用 `GL` 再导一次（响应 `making_system` 说明实际值），仍被拒 409 `u8_rejected`。然后（不在事务里）核对 U8 返回的凭证号上正是这张凭证（行数、借贷合计、未记账），否则 504，不碰它。
  3. 事务：补齐凭证的来源列（`coutsysname`、`coutsign`、`coutno_id`、`coutbillsign`、`coutid` 等）和 `GL_CashTable.csign`，做回写：往来明细 `cPZid`、`dPZDate`、`cGLSign`、`iGLno_id`、`ino_id`（该明细行所在分录的分录号）；发票表体 `cClue` = 外部业务号、`cPZNum`（如 `转-0001`）、`dSignDate`；收付款单、应收应付单表头 `cPzID`、`cPZNum`、`doutbilldate`。核对回写完整、外部业务号没有撞号（U8 客户端取号不等接口的锁：总账里只有本凭证用这个号，往来明细里用这个号的正好是本单的原始行），都对才提交。
- 第 3 步失败：撞号时只按凭证键删本凭证，不清别人的回写。
- 锁键：单据键（`sale_invoice:<id>` 等）、`new:gl:<类别>`（与总账新增共用，没给 `sign` 时收、付、转都锁）、`arap:voucher:AR|AP`，受全局写闸门约束。合并制单锁键是每张单据的单据键加凭证键。
- 凭证之后可在总账审核、记账。
- 取科目用的表：对方科目设置 `AP_OppCodeSet`（`cFlag`、会计年度）、基本科目设置 `Ap_InputCode`、现金流量项目数据来源 `GL_CashItemDataSource`。往来明细 `Ap_Detail` / `Ar_Detail`，收付款单 `Ap_CloseBill`，应收应付单 `Ap_Vouch` / `Ap_Vouchs`，发票表体改写收入科目的行主键是 `SaleBillVouchs.AutoID`。

**坏账处理的凭证**

- 坏账准备参数里，对方科目列是 `cDyCode`，坏账准备科目列是 `cHzCode`。
- `9G` / `9H` 往来明细回写 `cPZid`、`cGLSign`、`iGLno_id`、`dPZDate`；`9H` 另回写收款单自己的审核行（`cProcStyle = cVouchType = 48`，`ino_id` 取借方银行分录）和收款单表头的 `cPzID`、`cPZNum`、`doutbilldate`；`9F` 回写参数行 `cPZID`。

**取消制单 `arap/voucher/delete`**

- 接口在请求连接的一个事务里执行与 U8 相同的删除和清除。删未记账凭证（`GL_accvouch`、`GL_CashTable`、`GL_CodeRemark`）；同 U8 清除发票表体、`Ar_BadPara`、`AR_RZDetail`、`Ap_Vouch`、`Ap_CloseBill`、`Ap_Note_Sub`、`CM_Balance` 上的凭证号，往来明细的 `cPZid`、`cGLSign`、`iGLno_id`（`dPZDate`、`ino_id` 不清）。
- 锁键只有 `arap:voucher:AR|AP`，受全局写闸门约束。外部业务号序列 `Ap_CancelNo` 不回退；删除时按 `GL_mvcontrol` 检查凭证是否正被别人编辑。

**处理制单**：见上文各处理的凭证来源；凭证键同 `arap/voucher`。

</details>
