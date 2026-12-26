---
title: 财务档案
summary: 会计科目、币种、汇率、结算方式、凭证类别、开户银行、银行档案、费用项目和收付款协议。
types:
archives: account, currency, exchange_rate, settle_style, voucher_sign, bank, aa_bank, expense_item, pay_agreement
---

本页的档案共用 [档案通用操作](overview.md) 的路由和规则。会计科目只读：科目按年度存，EAI 报文没有年度，写入落到哪一年无法确定。其余档案可新增、修改、删除，写入方式不同：

| 档案 | 新增 | 修改、删除 |
| --- | --- | --- |
| `settle_style`、`bank`、`aa_bank`、`expense_item` | U8 EAI | U8 EAI |
| `currency`、`voucher_sign` | U8 EAI（按总账 `GL` 登录） | 受控 SQL |
| `exchange_rate` | U8 EAI 分发器（按 `GL` 登录） | 受控 SQL |
| `pay_agreement` | 受控 SQL（U8 的 EAI 目录里没有这个档案） | 受控 SQL |

费用项目（`expense_item`）走 U8 EAI `expenseitem` 读写，写入权限 `AS024`；不做费用项目分类档案。

经 EAI 的写入，校验都在调用 U8 之前做：请求无效 400，库里的状态不允许 409 `state_mismatch`；U8 自身拒绝 409 `u8_rejected` 带原文。预演：EAI 停在调用之前（`validate`），受控 SQL 回滚（`rollback`）。

## 读取与列表 {#read}

| `archive` | 编码 | `changed_since` | 读取权限 | 说明 |
| --- | --- | --- | --- | --- |
| `account` | 科目编码，1 到 40 个字符 | 支持 | — | 读登录日期那一年的科目，响应带 `fiscal_year`；整行另有 `leaf`（末级科目） |
| `currency` | 币种名称，1 到 8 个字符（单据、凭证引用的是名称） | 支持 | `AS028M` | 币种符号在 `fields` 的 `cexch_code` 里 |
| `settle_style` | 结算方式编码，1 到 3 个字符 | 支持 | — | |
| `voucher_sign` | 凭证类别字 | 不支持（400） | — | 没有 rowversion |
| `bank` | 开户银行编码，1 到 3 个字符 | 支持 | `AS013Q` 或 `AS013` | 返回银行账号等付款要用的列，按需授只读权限 |
| `aa_bank` | 银行编码，1 到 5 个字符 | 支持 | 账套主管 | 非账套主管 403 `no_permission` |
| `expense_item` | 费用项目编码 `cExpCode`，1 到 50 个字符 | 支持 | `AS024Q` 或 `AS024` | 列表项的 `class_code` 是费用项目分类编码 `cExpCCode`；增删改见 [费用项目](#expense-item) |
| `pay_agreement` | 协议编码，1 到 10 个字符 | 支持（列名 `ufts`） | `AS60201` 或 `AS60202` | 见 [收付款协议](#pay-agreement) |

以上档案 `get` 的 `fields` 键是表列名；只有 `expense_item` 的列表项带 `class_code`。汇率读取见 [汇率](#exchange-rate)。

```op
POST archives/get
archive: account, currency, settle_style, voucher_sign, bank, aa_bank, expense_item, pay_agreement
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "settle_style", "code": "1"}
```

```json 响应
{"ok": true, "archive": "settle_style", "code": "1", "ufts": "1234567",
 "fields": {"cSSCode": "1", "cSSName": "示例结算方式", "bSSEnd": "1"}}
```

按编码排序分页列出会计科目、币种、结算方式、凭证类别、开户银行、银行档案、费用项目或收付款协议档案，可按前缀、名称、增量过滤。

```op
POST archives/list
archive: account, currency, settle_style, voucher_sign, bank, aa_bank, expense_item, pay_agreement
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "account", "code_prefix": "1001", "limit": 2}
```

```json 响应
{"ok": true, "archive": "account", "fiscal_year": 2026,
 "items": [{"code": "1001", "name": "库存现金", "ufts": "1234567", "leaf": true}],
 "watermark": "1234567"}
```

- 列表项的键、翻页和增量见 [列表](overview.md#list)。

批量读取同一类会计科目、币种、结算方式、凭证类别、开户银行、银行档案、费用项目或收付款协议档案的 1 到 20 条。

```op
POST archives/get_many
archive: account, currency, exchange_rate, settle_style, voucher_sign, bank, aa_bank, expense_item, pay_agreement
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "settle_style", "codes": ["1", "9"]}
```

```json 响应
{"ok": true, "archive": "settle_style", "items": [{"ok": true, "archive": "settle_style", "code": "1", "fields": {"cSSName": "示例结算方式"}}, {"code": "9", "error": {"code": "not_found", "message": "档案不存在"}}]}
```

- 请求、响应和错误规则见 [批量读取](overview.md#get-many)。

## 会计科目 {#account}

会计科目 `account` 只读，只有 [读取与列表](#read) 的 `get`、`list`、`get_many`；写入路由 400「该档案只读」。科目按年度存，读登录日期那一年的科目，响应带 `fiscal_year`；`list` 的整行另有 `leaf`（末级科目）。`archives/resolve` 只取末级科目。

## 费用项目 {#expense-item}

费用项目（`expense_item`）经 U8 EAI `expenseitem` 支持 `archives/create`、`archives/update`、`archives/delete`，功能权限 `AS024`（新增、修改、删除共用），预演为 `validate` 模式。

- 新增、修改字段：`name`（名称，必填）、`cexpccode`（费用项目分类编码，必填；缺分类时 U8 拒绝 `409 u8_rejected`「费用项目分类不可为空！」）。
- 删除已被单据引用的费用项目（如代垫费用单子表、应付应收单子表等）时，由 U8 组件 `ArchIsUsed` 拒绝并返回 `409 u8_rejected`（透传 U8 原文）。
- 费用项目分类档案（`ExpItemClass`）不在接口范围内，需先在 U8 客户端建立分类。

### 新增 {#expense-item-create}

新增费用项目。

```op
POST archives/create
archive: expense_item
```

<!-- archive-fields expense_item -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "expense_item", "code": "0101",
 "fields": {"name": "示例差旅费", "cexpccode": "01"}}
```

```json 响应
{"ok": true, "archive": "expense_item", "code": "0101"}
```

### 修改 {#expense-item-update}

修改费用项目。

```op
POST archives/update
archive: expense_item
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "expense_item", "code": "0101",
 "fields": {"name": "示例差旅费（改）", "cexpccode": "01"}}
```

```json 响应
{"ok": true, "archive": "expense_item", "code": "0101"}
```

### 删除 {#expense-item-delete}

删除未被引用的费用项目。

```op
POST archives/delete
archive: expense_item
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "expense_item", "code": "0101"}
```

```json 响应
{"ok": true, "archive": "expense_item", "code": "0101", "deleted": true}
```

## 币种 {#currency}

币种的编码是币种名称（最长 8），`fields` 的 `code` 是币种符号（最长 4）。不收 `template`（400）。功能权限 `AS028M`（外币设置），缺少时 403 `no_permission`。

| 字段 | 约束 |
| --- | --- |
| `code` | 币种符号，新增必填，不能修改 |
| `caltype` | 折算方式，0 / 1，缺省 1 |
| `precision` | 小数位数，0 到 10，缺省 5 |
| `error` | 最大误差，缺省 0.00001 |
| `id`、`otherused`、`name` | 不能写 |

### 新增 {#currency-create}

新增币种。

```op
POST archives/create
archive: currency
```

<!-- archive-fields currency -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "currency", "code": "美元",
 "fields": {"code": "USD", "caltype": 1, "precision": 5}}
```

```json 响应
{"ok": true, "archive": "currency", "code": "美元"}
```

- 币种符号已被别的币种使用时 409。
- U8 组件自行提交；调用后在新连接上回读符号、折算方式、小数位数、最大误差，查不到或不一致 504 `outcome_unknown`。
- U8 组件不可用时 503 `com_unavailable`（重试无效）。

### 修改 {#currency-update}

修改币种，只改 `fields` 里列出的标签。

```op
POST archives/update
archive: currency
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "currency", "code": "美元",
 "fields": {"precision": 4}}
```

```json 响应
{"ok": true, "archive": "currency", "code": "美元"}
```

- 只改给出的列（`caltype`、`precision`、`error`），不能改名称和币种符号。
- 本位币一律 409；其他系统已使用的币种 409。
- 只在币种没有任何引用时允许。下列引用返回 409 `state_mismatch`：客户、供应商、汇率、科目、本单位开户银行、凭证、销售订单、采购订单、发货单、销售发票、采购发票、收付款单、应收应付单、往来明细、到货单、报价单、委外订单、采购入库单。
- 编码按库的排序规则比较（不分大小写、全角半角）；撞上唯一键时 409 `state_mismatch`。

### 删除 {#currency-delete}

删除币种。

```op
POST archives/delete
archive: currency
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "currency", "code": "美元"}
```

```json 响应
{"ok": true, "archive": "currency", "code": "美元", "deleted": true}
```

- 本位币、被其他档案或单据引用的 409。删除时汇率不算引用：没有其他引用的币种连同它的汇率在同一事务里一起删。

## 汇率 {#exchange-rate}

汇率分三种：记账汇率（固定汇率，按月）、调整汇率（按月，期末调汇用）、浮动汇率（按日）。桥将同一（币种、年度、期间、日）的行合并为一项。

| 编码 | 含义 |
| --- | --- |
| `<币种>:<年度>:<期间>` | 固定汇率的一个期间（期间 = 月份） |
| `<币种>:<年度>:<期间>:<日>` | 一天的浮动汇率，日写成 `yyyy-mm-dd` |
| `<币种>:<yyyy-mm-dd>` | 只用于 `get`：返回 U8 给该日期单据带出的汇率；写入 400 |

功能权限 `AS028M`，缺少时 403 `no_permission`。账套任一年度的会计期间不是自然月时，汇率写入返回 409 `state_mismatch`「账套的会计期间不是自然月，接口不支持该写入」。

### 读取 {#exchange-rate-get}

按编码读取一条汇率，也可按日期取该日单据会用的汇率。

```op
POST archives/get
archive: exchange_rate
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "exchange_rate", "code": "美元:2026-09-15"}
```

```json 响应
{"ok": true, "archive": "exchange_rate", "code": "美元:2026-09-15", "ufts": "1234567", "rate_mode": "fixed",
 "fields": {"code": "美元:2026:9", "currency": "美元", "year": 2026, "period": 9,
            "rate": 7.1, "mode": "fixed"}}
```

- `fields`：`currency`、`year`、`period`（月份）、`day`（浮动汇率的日期，固定汇率没有）、`rate`（记账汇率或当日浮动汇率）、`adjust_rate`（调整汇率，未录入时没有）、`mode`（`fixed` / `floating`）、`code`。
- 按日期读取固定汇率：取日期所在年月的记账汇率，期间按自然月换算。会计期间不是自然月的账套，月初月末可能落到相邻期间，以 U8 单据带出的汇率为准。
- 按日期读取浮动汇率：取当日汇率，当日没有返回 404「该日期没有汇率」，不向前查找。
- 按日期读取的响应另带 `rate_mode`，`fields.code` 是命中项的编码。
- 单据上的汇率可能从来源单据带出或被手工修改，以单据为准。外币付款先用本接口取汇率，再将 `rate` 作为单据的汇率。

### 列表 {#exchange-rate-list}

按币种、年度分页列出汇率。

```op
POST archives/list
archive: exchange_rate
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "exchange_rate", "currency": "美元", "fiscal_year": 2026}
```

```json 响应
{"ok": true, "archive": "exchange_rate", "fiscal_year": 2026, "rate_mode": "fixed",
 "items": [{"code": "美元:2026:9", "name": "美元", "currency": "美元", "year": 2026, "period": 9,
            "rate": 7.1, "mode": "fixed", "ufts": "1234567"}],
 "watermark": "1234567"}
```

- `currency`（币种名称，1 到 8 个字符）、`fiscal_year`（四位年度，缺省登录日期的年份）过滤；按（币种、期间、日）排序，`after` 必须是本年度列表的 `next`；`name_like` 按币种名称匹配，`code_prefix` 按整串编码。
- 响应另带 `fiscal_year` 和 `rate_mode`（账套的汇率方式：`fixed` 或 `floating`）。`changed_since` 取并入各行的最大版本号。

### 新增 {#exchange-rate-create}

新增汇率。

```op
POST archives/create
archive: exchange_rate
```

<!-- archive-fields exchange_rate -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "exchange_rate", "code": "美元:2026:9",
 "fields": {"rate": 7.1}}
```

```json 响应
{"ok": true, "archive": "exchange_rate", "code": "美元:2026:9"}
```

- 固定汇率 `fields` 收 `rate`（记账汇率）和 `adjust_rate`（调整汇率）；浮动汇率只收 `rate`（给 `adjust_rate` 400）。
- 汇率必须大于 0、不超过 1000000000（400）。不收 `template`，其他标签 400「未知字段 x」。
- 新增时 `rate`、`adjust_rate` 必须恰好给一个（400）。
- 编码的年度必须是登录日期的年份（400）；浮动汇率的日必须在编码的年度、期间（自然月）里（400）。
- 同一（币种、年度、期间、类型[、日]）已有汇率时 409 `state_mismatch`，请用修改。
- U8 自行提交。调用后在新连接上回读，恰好一行且汇率一致才成功（浮动汇率按实际日期改写响应的 `code`）；有行但不唯一或汇率不符 504 `outcome_unknown`。
- 未读到新行时按 U8 应答处理：U8 拒绝返回 409 `u8_rejected`，U8 返回成功但未写入返回 504 `outcome_unknown`。

### 修改 {#exchange-rate-update}

修改汇率，只改 `fields` 里列出的标签。

```op
POST archives/update
archive: exchange_rate
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "exchange_rate", "code": "美元:2026:9",
 "fields": {"rate": 7.2}}
```

```json 响应
{"ok": true, "archive": "exchange_rate", "code": "美元:2026:9"}
```

- 只改给出的那种汇率，该编码下没有这种汇率 404（请用新增），多于一行 409。

### 删除 {#exchange-rate-delete}

删除汇率。

```op
POST archives/delete
archive: exchange_rate
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "exchange_rate", "code": "美元:2026:9"}
```

```json 响应
{"ok": true, "archive": "exchange_rate", "code": "美元:2026:9", "deleted": true}
```

- 删除该编码下的全部汇率（固定汇率是该期间的记账和调整汇率），一行都没有 404。已有单据、凭证存的是各自的汇率，不受影响。
- 新增、修改、删除均须通过门槛：币种必须存在（400）；本位币没有汇率（409）；总账该年度该期间已结账 409 `state_mismatch`。

## 结算方式 {#settle-style}

分级档案：编码最长 3，按 U8 编码方案（例如 `122`）分级，长度不落在某一级末尾 400；第 2 级起上级必须存在（400），上级是末级且已被使用时 409。功能权限 `AS018`（新增、修改、删除）。

### 新增 {#settle-style-create}

新增结算方式。

```op
POST archives/create
archive: settle_style
```

<!-- archive-fields settle_style -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "settle_style", "code": "9",
 "fields": {"name": "示例结算方式", "flag": 0}}
```

```json 响应
{"ok": true, "archive": "settle_style", "code": "9"}
```

- 必填 `name`；`flag`（票据管理）缺省 0，`issbilltype` 缺省 0；`code_rank`、`end_rank_flag` 不能写。

### 修改 {#settle-style-update}

修改结算方式，只改 `fields` 里列出的标签。

```op
POST archives/update
archive: settle_style
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "settle_style", "code": "9",
 "fields": {"name": "示例结算方式乙"}}
```

```json 响应
{"ok": true, "archive": "settle_style", "code": "9"}
```

- 至少改一个字段，不能改编码。

### 删除 {#settle-style-delete}

删除结算方式。

```op
POST archives/delete
archive: settle_style
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "settle_style", "code": "9"}
```

```json 响应
{"ok": true, "archive": "settle_style", "code": "9", "deleted": true}
```

- 有下级时不能删除（409）；被收付款单、销售订单、发货单、销售发票、往来明细引用时 409 `state_mismatch`「档案 X 已被…使用，不能删除」。

## 凭证类别 {#voucher-sign}

编码是类别字（最长 2）。不收 `template`（400）。功能权限 `AS026`，缺少时 403 `no_permission`。

### 新增 {#voucher-sign-create}

新增凭证类别。

```op
POST archives/create
archive: voucher_sign
```

<!-- archive-fields voucher_sign -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "voucher_sign", "code": "B",
 "fields": {"type_name": "示例类别"}}
```

```json 响应
{"ok": true, "archive": "voucher_sign", "code": "B"}
```

- 必填 `type_name`（类别名称 `ctext`，最长 30，唯一）；另收 `order_code`（排序号 1 到 255，缺省最大加一，不能与其他类别重复）。`i_id`、`other_use_flag` 不能写。
- 新类别的限制类型一律「无限制」，不收限制科目。组件自行提交，回读不一致 504 `outcome_unknown`。

### 修改 {#voucher-sign-update}

修改凭证类别，只改 `fields` 里列出的标签。

```op
POST archives/update
archive: voucher_sign
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "voucher_sign", "code": "B",
 "fields": {"type_name": "示例类别乙"}}
```

```json 响应
{"ok": true, "archive": "voucher_sign", "code": "B"}
```

- 只收 `type_name`（不收 `order_code`）。编码按库的排序规则比较（`Ｚ1` 与 `Z1` 是同一个类别字）；撞上唯一键时 409 `state_mismatch`。

### 删除 {#voucher-sign-delete}

删除凭证类别。

```op
POST archives/delete
archive: voucher_sign
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "voucher_sign", "code": "B"}
```

```json 响应
{"ok": true, "archive": "voucher_sign", "code": "B", "deleted": true}
```

- 拒绝（409）：U8 预置的 `收`、`付`、`转`、`记`，账套里最后一个类别，以及被凭证（任一年度）、凭证草稿、常用凭证、自动转账定义、出纳、应收应付明细、固定资产凭证、限制科目引用的类别。

## 本单位开户银行 {#bank}

功能权限 `AS013`（新增、修改、删除），缺少时 403 `no_permission`。

### 新增 {#bank-create}

新增本单位开户银行。

```op
POST archives/create
archive: bank
```

<!-- archive-fields bank -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "bank", "code": "1",
 "fields": {"name": "示例开户银行", "account": "0000000000000001", "cbankcode": "001", "ccurrencyname": "人民币"}}
```

```json 响应
{"ok": true, "archive": "bank", "code": "1"}
```

- 必须有 `name`、`account`（银行账号）、`cbankcode`（所属银行，须在银行档案里）、`ccurrencyname`（币种名称，须存在）；`flag`（暂封）缺省 0。
- 缺项或不存在返回 400；检查对象是合并后的整条记录（模板、当前值、`fields`、缺省值）。
- 所属银行设了企业账号定长时，账号长度必须等于设定值，否则 400「银行账号要求定长（N位）」。
- 可选 `template`（已有开户银行编码），不复制账号、账户名称、客户编号、开户日期、签约标志。

### 修改 {#bank-update}

修改本单位开户银行，只改 `fields` 里列出的标签。

```op
POST archives/update
archive: bank
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "bank", "code": "1",
 "fields": {"caccname": "示例账户名称"}}
```

```json 响应
{"ok": true, "archive": "bank", "code": "1"}
```

- 修改时币种仅在修改 `ccurrencyname` 时检查，所属银行和账号定长仅在修改 `account` 或 `cbankcode` 时检查。

### 删除 {#bank-delete}

删除本单位开户银行。

```op
POST archives/delete
archive: bank
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "bank", "code": "1"}
```

```json 响应
{"ok": true, "archive": "bank", "code": "1", "deleted": true}
```

- 已被单据使用的由 U8 拒绝，409 `u8_rejected`。

## 银行档案（所属银行） {#aa-bank}

编码最长 5。功能权限不查，由 U8 判断。读取只有账套主管能读。

### 新增 {#aa-bank-create}

新增银行档案。

```op
POST archives/create
archive: aa_bank
```

<!-- archive-fields aa_bank -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "aa_bank", "code": "001",
 "fields": {"name": "示例银行"}}
```

```json 响应
{"ok": true, "archive": "aa_bank", "code": "001"}
```

- 必填 `name`；可写账号定长类标签（`bindfixlen`、`iindaccnolen`、`bcomdfixlen`、`icomaccnolen` 等）；`i_id` 不能写。

### 修改 {#aa-bank-update}

修改银行档案，只改 `fields` 里列出的标签。

```op
POST archives/update
archive: aa_bank
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "aa_bank", "code": "001",
 "fields": {"name": "示例银行乙"}}
```

```json 响应
{"ok": true, "archive": "aa_bank", "code": "001"}
```

- 至少改一个字段，不能改编码。

### 删除 {#aa-bank-delete}

删除银行档案。

```op
POST archives/delete
archive: aa_bank
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "aa_bank", "code": "001"}
```

```json 响应
{"ok": true, "archive": "aa_bank", "code": "001", "deleted": true}
```

- 被本单位开户银行、客户和供应商档案、客户和供应商银行账户、人员档案引用时 409 `state_mismatch`「档案 X 已被…使用，不能删除」。U8 自身亦可能拒绝更多引用（409 `u8_rejected`）。

## 收付款协议 {#pay-agreement}

收付款协议 `pay_agreement`（表 `AA_Agreement`）没有子表，`get` 的 `fields` 即表列（立账依据、结算方式、账期、月结日、信用期等），`name` 是协议名称 `cName`。

- 同一份协议既用于客户（应收）也用于供应商（应付），没有销售 / 采购标志。
- `dEDate`（停用日期）不空且不晚于登录日期表示已停用，`archives/resolve` 缺省不返回已停用的协议。
- 写入走受控 SQL，不收 `template`。功能权限 `AS60202`，缺少时 403 `no_permission`；不按记录过滤。预演 `rollback`。

### 新增 {#pay-agreement-create}

新增收付款协议。

```op
POST archives/create
archive: pay_agreement
```

<!-- archive-fields pay_agreement -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "pay_agreement", "code": "Z01",
 "fields": {"cName": "协议A", "iLZYJ": 0, "iPLNum": 3, "dblZQNum": 30}}
```

```json 响应
{"ok": true, "archive": "pay_agreement", "code": "Z01"}
```

- `fields` 的键即表列名（不分大小写），可写列见上方字段表。

| 列 | 规则 |
| --- | --- |
| `cName` | 新增必填，1 到 60 个字符，不能全是空白 |
| `cMemo` | 最长 255；未传或清空均为空串 |
| `dEDate` | `yyyy-mm-dd`，空串清除 |
| `iLZYJ` 等条款列 | 32 位整数；新增时没给写 0，不能清为 NULL |
| `dblZQNum` | 整数，最多 18 位 |

- 条款列的含义以 U8 收付款协议档案界面为准；接口只校验类型，不校验条款之间的组合。
- 其他键 400。制单日期 `dtDate`、制单人 `cMaker` 按登录日期和操作员写入，`ufts` 由库维护，均不可写。
- 编码最长 10；已存在 409「档案编码已存在」（按库的排序规则，不分大小写）。撤销新增用 `archives/delete`。

### 修改 {#pay-agreement-update}

修改收付款协议，只改 `fields` 里列出的标签。

```op
POST archives/update
archive: pay_agreement
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "pay_agreement", "code": "Z01",
 "fields": {"dEDate": "2026-12-31"}}
```

```json 响应
{"ok": true, "archive": "pay_agreement", "code": "Z01"}
```

- 协议不存在 404；`dEDate` 空串清除停用日期。

### 删除 {#pay-agreement-delete}

删除收付款协议。

```op
POST archives/delete
archive: pay_agreement
```

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "archive": "pay_agreement", "code": "Z01"}
```

```json 响应
{"ok": true, "archive": "pay_agreement", "code": "Z01", "deleted": true}
```

- 协议不存在 404。被客户、供应商档案或单据的协议栏引用时 409 `state_mismatch`「收付款协议已被使用（表名），不能删除」。
- 删除需逐表检查引用，比其他档案写入慢。要检查的协议栏多于 500 个时不删，返回 500。
- 撤销删除：按原值重新新增（制单日期、制单人按当前登录写入）。

<details markdown="1"><summary>U8 实现</summary>

- 读取表：`code`（科目）、`foreigncurrency`、`exch`、`SettleStyle`、`dsign`、`Bank`、`AA_Bank`、`AA_Agreement`。科目按年度存，`exchange_rate` 的 `get`（按日期）和固定汇率口径同 U8 单据取汇率的逻辑。
- EAI 对照文件与根标签：币种 `CurrencyXmlRs.xml`（EAI 报文发成 `<name>`），凭证类别 `DsignXmlRs.xml`（`<type>`），开户银行 `BankXmlRs.xml`（`bank`），结算方式 `BalanceTypeXmlRs.xml`（`balancetype`），银行档案 `AA_BankXmlRs.xml`（`aa_bank`）；汇率经 U8 EAI 分发器 `U8Distribute.iDistribute.ProcessEx`（根标签 `currencyrate`）。
- 币种、凭证类别新增走各自的 EAI 导入组件（总账登录），修改、删除走受控 SQL（EAI 组件只提供新增，按 `AS` 登录）：一个事务里锁住要改的行、重查门槛、写，提交后在新连接上回读，不一致 504 `outcome_unknown`。
- 凭证类别新增时排序号在桥里串行计算，新增后核对排序号不重复（重复只记审计）。EAI 组件不可用时新增也可走受控 SQL。
- 汇率修改、删除走受控 SQL：一个事务里锁住该编码下的汇率行、过门槛、逐行写、事务内复查，提交后在新连接上回读。预演新增停在调用之前（`validate`）。
- 汇率行 `exch`：`itype` 2 是记账汇率，3 是调整汇率，1 是浮动汇率，浮动汇率的日期在 `cdate`。
- 读取表的主键列：科目 `ccode`、币种 `cexch_name`、结算方式 `cSSCode`、凭证类别 `csign`、开户银行 `cBCode`、银行档案 `cBankCode`、收付款协议 `cCode`。
- 开户银行修改发整条记录（`proc=diffedit`）。
- 收付款协议写入：一个事务里 `UPDLOCK, HOLDLOCK` 锁住编码，写完在事务内读回核对，提交后在新连接上再读回核对，不符 504 `outcome_unknown`（先 `get` 核对，请勿直接重发）。
- 收付款协议删除先查引用：账套库里带协议栏的 `dbo` 表从数据库目录现取（目录查询在事务之前，逐表探一行在事务里）。协议栏名：
  - 客户：`cCusSAProtocol`、`cCusExProtocol`、`cCusOtherProtocol`、`cCusCMProtocol`、`cCusImAgentProtocol`。
  - 供应商：`cVenPUOMProtocol`、`cVenIMProtocol`、`cVenCMProtocol`、`cVenOtherProtocol`。
  - 单据和往来明细：`cGatheringPlan`，执行单 `cGatheringPlanCode`。
- 不查变更日志（`*_Log`）、导入暂存（`*_import`）、备份表（名字含 `bak`）和 U8 临时表。自定义项等列里存的协议编码不查；查完引用到提交之间其他连接新写入的引用查不到。
- 收付款协议读取功能权限接受 `AS60201` 或 `AS60202`。

</details>
