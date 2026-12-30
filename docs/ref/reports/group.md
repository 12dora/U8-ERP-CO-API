---
title: 多账套与公司间
summary: 同一公司组内多个账套之间的对账、汇总、合并试算和买方生单。
---

这组接口面向同组公司之间买卖的多个账套。账套之间的对应关系来自公司间对照，须先配置（见[公司间对照](#ic-map)）。

三条报表（对账、汇总、合并试算）按账套返回金额，要令牌有经营管理权限。买方生单是写接口。

这组接口只在 API 提供，不在 MCP 的通用工具目录里（`u8_read`、`u8_write` 调不到）。

## 通用规则 {#common}

| 项 | 规则 |
| --- | --- |
| 对照 | 未配置对照时 404 `ic_not_configured`；请求里的账套不在同一组时 400 `ic_group_mismatch` |
| 登录 | `logins` 里每个账套一份登录 `{acc, operator, password, year?, date?}`，账套不能重复。登录字段含义同[公共参数](../../guide/conventions.md#common-params) |
| 账套授权 | 每个账套都须通过 `U8CO_ACCOUNTS` 和令牌的账套声明。有一个不通过即整个 403 `account_not_allowed`，不访问任何桥（全有或全无） |
| 令牌权限 | 三条报表按账套返回金额，要令牌有经营管理权限，否则 403 `mgmt_forbidden`（见[认证](../../guide/auth.md)） |
| 并行 | 每个账套一路调桥，一个请求最多 3 路并行。额外的并行占用全局和本调用方的在途名额，占不到就少开，不报 429 |
| 行数上限 | 某账套的数据超过翻页上限时 422 `ic_too_many_rows`，缩小日期或条件再试 |
| 审计 | 每个请求一行：`accs` 列出全部账套，`action` 末尾带各账套的结果（`acc=ok` 或错误码） |

## 公司间对账 {#intercompany_match}

将卖方账套的销售单据与买方账套的采购单据逐笔配对，找出单边存在的记录。

```op
POST reports/intercompany_match
```

<!-- params -->

**输出**

| 列 | 含义 |
| --- | --- |
| `group` | 公司组 id |
| `mode` | `line` 逐行配对，`month` 按月比较金额 |
| `seller`、`buyer` | `acc`、`type`、`partner`（卖方侧为买方公司在卖方账套里的客户编码，买方侧为卖方公司在买方账套里的供应商编码） |
| `clip_date` | 仅比对至该日（双方最后一笔日期中较早的）。有一方无数据时为 null |
| `window_days` | 第二轮配对的日期差 |
| `matched`（逐行） | 配上的：`seller`、`buyer`（`acc`、`type`、`id`、`code`、`date`、`line_id`、`inv_code`、`qty`、`amount`，数量和金额为字符串）、`inv_id`、`qty`（字符串）、`pass`（`exact` 或 `window`）、`days`（买方日期减卖方日期） |
| `matched`（按月） | `month`、`seller_amount`、`buyer_amount`、`diff`、`seller_docs`、`buyer_docs` |
| `unmatched_seller`、`unmatched_buyer` | 没配上的明细（逐行，另有 `inv_id`、`reason`）或月份（按月，`reason` 为 `amount_differs`） |
| `rates` | `seller`、`buyer`：配上的条数除以该方 `clip_date` 前的条数，没有数据为 null，四位小数 |
| `clipped` | `seller`、`buyer`：晚于 `clip_date`、没参与比对的条数 |
| `warnings` | 提醒：`no_inventory_map:<账套>`、`mapped_inventory_only:<账套>`、`load_failed:<账套>:<id>` 等 |

```json 请求
{"logins": [{"acc": "801", "operator": "op001", "password": "…"}, {"acc": "802", "operator": "op001", "password": "…"}],
 "seller": {"acc": "801", "type": "sale_out"}, "buyer": {"acc": "802", "type": "purchase_in"},
 "date_from": "2026-08-01", "date_to": "2026-08-31", "window_days": 1}
```

```json 响应
{"ok": true, "group": "g1", "mode": "line", "seller": {"acc": "801", "type": "sale_out", "partner": "C900001"},
 "buyer": {"acc": "802", "type": "purchase_in", "partner": "V900001"}, "clip_date": "2026-08-30", "window_days": 1,
 "matched": [{"seller": {"acc": "801", "type": "sale_out", "id": 1000123, "code": "0000000123", "date": "2026-08-10", "line_id": 1, "inv_code": "I0001", "qty": "10", "amount": "1000"},
   "buyer": {"acc": "802", "type": "purchase_in", "id": 2000045, "code": "0000000045", "date": "2026-08-11", "line_id": 1, "inv_code": "I0001", "qty": "10", "amount": "1000"},
   "inv_id": "I0001", "qty": "10", "pass": "window", "days": 1}],
 "unmatched_seller": [], "unmatched_buyer": [], "rates": {"seller": 1.0, "buyer": 1.0}, "clipped": {"seller": 0, "buyer": 2}, "warnings": []}
```

- 卖方取客户为买方公司（对照的 `as_customer`）的单据，买方取供应商为卖方公司（`as_vendor`）的单据。对照缺这两个编码时 409 `ic_party_unmapped`。
- 逐行：存货按对照的 `inventory` 转换为同一 id。先按（存货、日期、数量）完全相同一对一配对，再对 `match: code` 的存货在 `window_days` 天内找日期最近的。`qty_date` 的存货只认同一天。
- 没有对照的存货不配对，列为未配对（`reason: unmapped`）。有对照但未配上的是 `no_counterpart`。
- 按月：双方每月价税合计相差不超过 0.05 算配上，否则 `amount_differs`。发票只能与发票配对。`invoice_mode` 仅在双方均为发票时可传。
- 截断：`clip_date` 之后的行不参与（计入 `clipped`），避免一边未录完时误报。任一方读取失败即整个请求失败，用该账套的状态码和错误码报告（消息带账套号）。

**权限**：经营管理令牌；账套授权见[通用规则](#common)。

## 多账套汇总 {#aggregate}

同一张只读报表在 1 到 32 个账套上各取一遍，再按对照合计。

```op
POST reports/aggregate
```

<!-- params -->

**输出**

| 列 | 含义 |
| --- | --- |
| `report`、`group` | 内层报表、公司组 id |
| `by_account` | 账套号 → 成功时 `{ok: true, items}`（全部页的 `items`，字段同内层报表），失败时 `{ok: false, status, error}`。账套在等待时间内没有返回时 `status` 为 504、错误码 `timeout` |
| `totals` | 按对照的合计，见下表 |
| `unmapped` | 每个账套没进合计的部分：`acc`、`kind`（`inventory`、`partner`、`subject`）、`count`、`codes`（每类最多 50 个），往来另有 `balance` |
| `warnings` | 提醒，如失败的账套、不能按公司合计的分组 |

`totals` 每项的字段：

| `report` | 合计依据 | 字段 |
| --- | --- | --- |
| `stock_current` | 对照的 `inventory` id | `inventory`、`codes`、`qty`、`qty_available`、`by_account` |
| `arap_balance`、`arap_aging` | 往来单位代表的公司（`as_customer` / `as_vendor`，由 `params.side` 决定） | `company`、`name`、`side`、`debit`、`credit`、`balance`（账龄另有 `aging`、`prepaid`、`overdue`）、`by_account`（`partner` 和该账套的金额） |
| `gl_balance` | 对照的逻辑科目，精确匹配 | `logical`、`codes`、`open_*`、`period_*`、`ytd_*`、`close_*`（方向和借贷列），`by_account`。期初、期末按借减贷的净额合计后再拆方向 |

```json 请求
{"report": "arap_balance", "params": {"side": "ar", "as_of": "2026-08-31"},
 "logins": [{"acc": "801", "operator": "op001", "password": "…"}, {"acc": "802", "operator": "op001", "password": "…"}]}
```

```json 响应
{"ok": true, "report": "arap_balance", "group": "g1",
 "by_account": {"801": {"ok": true, "items": [{"partner": "C900001", "name": "示例客户", "debit": 1000.0, "credit": 0.0, "balance": 1000.0}]},
                "802": {"ok": false, "status": 504, "error": {"code": "timeout"}}},
 "totals": [{"company": "802", "name": "示例公司", "side": "ar", "debit": 1000.0, "credit": 0.0, "balance": 1000.0, "by_account": {"801": {"partner": "C900001", "balance": 1000.0}}}],
 "unmapped": [], "warnings": ["账套 802 读取失败，不计入合计"]}
```

- `report` 限 `stock_current`、`arap_balance`、`arap_aging`、`gl_balance`，`params` 的规则同该报表（见[科目余额表](gl.md#gl_balance)、[往来余额](arap.md#arap_balance)、[账龄分析](arap.md#arap_aging)）。
- `params` 不能含 `acc`、`operator`、`password`、`year`、`date`、`after`、`limit`、`changed_since`。
- 接口自动读完全部页，每个账套最多 2 万行，超出 422 `ic_too_many_rows`。
- 合计只按对照。对照之外的存货、往来单位和末级科目不相加，计数列在 `unmapped`。
- 部分账套失败时仍返回 200。失败的账套不计入合计，`warnings` 说明。
- 全部账套失败时 503 `unavailable`。全部账套均为功能权限不足时 403 `no_permission`。

**权限**：经营管理令牌；各账套按内层报表的功能权限和数据权限。

## 合并试算 {#consolidation}

各账套取科目余额表，按对照的逻辑科目归并，再抵销内部往来。

```op
POST reports/consolidation
```

<!-- params -->

**输出**

| 列 | 含义 |
| --- | --- |
| `group`、`fiscal_year`、`period_from`、`period_to` | 公司组和所选期间 |
| `complete` | 全部账套都读到时为 true |
| `by_account` | 账套号 → 成功时 `{ok: true}`，失败时 `{ok: false, status, error}` |
| `trial` | 每个账套的试算：`acc`、`name`、`balanced`（末级科目期末借贷是否相等）、`close_debit`、`close_credit`（末级合计）、`items`（对照里的逻辑科目：`logical`、`code`、`name`、`period_debit`、`period_credit`、`close_net` 借减贷） |
| `eliminations` | 抵销：`rule`、`ar`（`acc`、`logical`、`code`、`partner`、`balance` 借减贷）、`ap`（同，`balance` 贷减借）、`amount`、`difference`（应收减应付）、`entries`（`logical`、`debit`、`credit`）。不能抵销时另有 `skipped` |
| `consolidated` | 按逻辑科目：`logical`、`codes`、`by_account`（账套 → 期末净额）、`period_debit`、`period_credit`、`close_net`（各账套之和）、`elim_debit`、`elim_credit`、`after_net`、`close_dir`、`close_debit`、`close_credit`（抵销后）。有账套失败时为 null |
| `unmapped` | 没进对照的末级科目：`acc`、`kind`、`count`、`codes` |
| `warnings`、`notes` | 提醒（如失败的账套、方向相反没有抵销的往来）；口径说明（没有做的抵销） |

```json 请求
{"logins": [{"acc": "801", "operator": "op001", "password": "…"}, {"acc": "802", "operator": "op001", "password": "…"}],
 "fiscal_year": 2026, "period_from": 1, "period_to": 8}
```

```json 响应
{"ok": true, "group": "g1", "fiscal_year": 2026, "period_from": 1, "period_to": 8, "complete": true,
 "by_account": {"801": {"ok": true}, "802": {"ok": true}},
 "trial": [{"acc": "801", "name": "示例公司甲", "balanced": true, "close_debit": 5000.0, "close_credit": 5000.0, "items": []}],
 "eliminations": [{"rule": "ar_ap", "ar": {"acc": "801", "logical": "ar", "code": "1122", "partner": "C900001", "balance": 1000.0},
   "ap": {"acc": "802", "logical": "ap", "code": "2202", "partner": "V900001", "balance": 1000.0}, "amount": 1000.0, "difference": 0.0,
   "entries": [{"logical": "ap", "debit": 1000.0, "credit": 0.0}, {"logical": "ar", "debit": 0.0, "credit": 1000.0}]}],
 "consolidated": [], "unmapped": [], "warnings": [], "notes": ["未实现内部利润、内部收入成本没有抵销"]}
```

- 抵销对按对照中 `rule: ar_ap` 的配置。应收方按客户、应付方按供应商取辅助核算余额表。科目取逻辑科目在该账套的编码。
- 同号时抵销绝对值较小的一方（借应付、贷应收），`difference` 为应收减应付。方向相反的不抵销（`skipped: "opposite_sign"`），并提醒。
- 科目余额表只取已记账凭证、非零行。只做往来抵销，不抵销内部收入成本和未实现利润（经营管理利润表的合并见[经营分析](mgmt.md#mgmt-pnl)）。
- 有账套失败时 `complete` 为 false、`consolidated` 为 null，涉及失败账套的抵销对跳过。全部失败 503；全部账套均为功能权限不足时 403 `no_permission`。

**权限**：经营管理令牌；各账套需科目余额表的功能权限（见[科目余额表](gl.md#gl_balance)）。

## 买方生单 {#intercompany-generate-buyer}

按卖方的出货，在买方账套参照一张公司间采购订单生成采购入库单或到货单。

```op
POST intercompany/generate_buyer
type: purchase_in, arrival
```

<!-- params -->

**输出**

| 列 | 含义 |
| --- | --- |
| `ok`、`type` | 是否已生成、买方单据类型 |
| `id`、`code`、`state`、`lines` | 买方单据主键、编号、审核状态 `{verified, verifier, verified_at}`、保存后的明细行数（正式生成时） |
| `plan` | 生成计划：`buyer_acc`、`seller_acc`、`vendor`（供应商编码）、`po_id`、`po_code`、`lines`（`buyer_inv_code`、`seller_inv_codes`、`quantity`（字符串）、`source_line_id`） |

`lines` 每项为 `{inv_code, quantity, seller_id?}`：`inv_code` 是卖方账套的存货编码，`quantity` 大于 0，`seller_id` 是卖方单据 id（只用于计划和审计）。1 到 200 行。

预演响应是[预演响应](../../guide/writes.md#dry-run)另加 `plan`。

```json 请求
{"login": {"acc": "802", "operator": "op001", "password": "…"}, "seller_acc": "801", "type": "purchase_in",
 "lines": [{"inv_code": "I0001", "quantity": 10}], "date": "2026-08-12", "dry_run": false}
```

```json 响应
{"ok": true, "type": "purchase_in", "id": 2000046, "code": "0000000046", "state": {"verified": false, "verifier": "", "verified_at": ""}, "lines": 1,
 "plan": {"buyer_acc": "802", "seller_acc": "801", "vendor": "V900001", "po_id": 3000001, "po_code": "0000000007",
   "lines": [{"buyer_inv_code": "I0002", "seller_inv_codes": ["I0001"], "quantity": "10", "source_line_id": 1}]}}
```

- `dry_run` 缺省为 `true`，与其他写接口不同：只出计划和预演。见[预演](../../guide/writes.md#dry-run)。
- 正式生成须写 `false`，并必须带 `Idempotency-Key`，否则 400 `idempotency_required`（见[幂等键](../../guide/writes.md#idempotency)）。

- 供应商取对照的 `as_vendor[买方][卖方]`，缺失时 409 `ic_party_unmapped`。卖方存货转换为买方编码，缺对照时 409 `ic_inventory_unmapped`（`detail.codes`）。`other_in` 返回 400：公司间采购须参照订单。
- 选订单：买方账套中该供应商、未关闭、剩余数量足够的公司间采购订单（入库看已入库，到货看已到货）。给了 `po_id` 只看这一张，否则取能覆盖全部存货和数量的 id 最小的一张，数量按订单行顺序分配。选不到时 409 `ic_no_open_po`。
- 预演和正式生成各自选订单：不给 `po_id` 时两次之间订单余量变化可能选到不同订单。要锁定，将预演响应的 `plan.po_id` 作为正式请求的 `po_id`。
- 同一个键重发时先查买方桥上 `vouchers/generate` 的幂等记录：已成功的原样重放（响应没有 `plan`）。单据类型、来源或给定的 `po_id` 与第一次不一致 409 `idempotency_mismatch`，第一次结果未知 504 `outcome_unknown`。

**权限**：写令牌；写入策略按买方账套的 `vouchers/generate` 判定（预演也判定），类型为 `type`、操作为 `generate`，见[写入开关](../../guide/writes.md#enable-writes)。

## 公司间对照 {#ic-map}

API 环境变量 `U8CO_IC_MAP_FILE` 指向一份 UTF-8 JSON 文件（上限 256 KiB），说明公司分组、各公司在对方账套中的往来单位编码、存货与科目对照以及合并抵销规则。未配置时返回 404 `ic_not_configured`；文件无效时 API 服务启动失败；修改后须重启 API。

文件含站点的往来单位编码与科目，应置于仓库之外，切勿提交。示例（账套与编码均为占位）：

```json
{
  "groups": [
    {
      "id": "grp1",
      "accounts": ["801", "802", "803"],
      "names": { "801": "甲公司", "802": "乙公司", "803": "丙公司" },
      "as_customer": { "801": { "802": "C900001", "803": "C900002" }, "802": { "801": "C900003" } },
      "as_vendor": { "802": { "801": "S900001" }, "803": { "801": "S900002" } },
      "inventory": [
        { "id": "inv1", "codes": { "801": "A901", "802": "A901" } },
        { "id": "inv2", "codes": { "801": "INV0021", "803": "INV0031" }, "match": "qty_date" }
      ],
      "gl": [
        { "logical": "ic_ar", "codes": { "801": "112201" } },
        { "logical": "ic_ap", "codes": { "802": "220201" } }
      ],
      "elim": [
        { "rule": "ar_ap", "pairs": [ { "ar": ["801", "ic_ar", "C900001"], "ap": ["802", "ic_ap", "S900001"] } ] },
        { "rule": "rev_cogs", "seller": "801", "buyer": "802", "revenue_source": "sales_to_customer", "cost_source": "ia_to_customer" }
      ]
    }
  ]
}
```

| 键 | 说明 |
| --- | --- |
| `groups` | 顶层唯一键，非空数组。组 `id` 不可重复，一个账套仅可属于一个组。请求中的账套不在同一组时返回 400 `ic_group_mismatch` |
| `id` | 组名，`[A-Za-z0-9_-]`，1 到 40 个字符 |
| `accounts` | 本组账套，至少 2 个三位数字，不可重复 |
| `names` | 可选，`{账套: 公司名}`（1 到 60 个字符），用于 `accounts[].name` 与 `totals[].name`；省略时使用账套号 |
| `as_customer` / `as_vendor` | 可选，`{所在账套 x: {公司账套 y: 编码}}`：账套 x 中代表公司 y 的客户（供应商）编码。x、y 须同组且不同，同一 x 下编码不可重复 |
| `inventory` | 可选，`[{id, codes, match}]`。`codes` 为各账套对应编码；`match` 取 `code`（缺省，同存货同数量按日期窗口配对）或 `qty_date`（仅按数量与同一日期）。`id` 不可重复，同一账套同一编码仅可出现一次 |
| `gl` | 可选，`[{logical, codes}]`：逻辑科目（`[a-z0-9_]`，1 到 40 个字符）在各账套的科目编码（1 到 20 位数字），精确匹配 |
| `elim` | 可选，合并抵销规则，见下文 |

抵销规则（`elim`）：

- `{"rule": "ar_ap", "pairs": [{ar, ap}]}`：用于 `reports/consolidation` 往来抵销。`ar`、`ap` 各为 `[账套, 逻辑科目, 往来单位编码]`；逻辑科目须在 `gl` 中存在该账套编码，往来单位编码须与 `as_customer` / `as_vendor` 一致。
- `{"rule": "rev_cogs", seller, buyer, revenue_source, cost_source}`（全部必填）：经营管理利润表合并时抵销 seller 售予 buyer 的收入与成本。同一对 `seller` → `buyer` 仅可配置一条。

| 字段 | 取值 |
| --- | --- |
| `revenue_source` | `sales_to_customer`（按 buyer 客户的销售统计）或 `gl_revenue_all`（seller 全部营业收入） |
| `cost_source` | `ia_to_customer`（按客户的销售成本）或 `gl_cogs_all`（全部营业成本） |

按客户取数时须配置 `as_customer[seller][buyer]`。对照文件不与 `U8CO_ACCOUNTS` 交叉校验，亦不放宽账套授权：请求中任一账套未通过白名单或令牌账套声明时整体返回 403。

<details markdown="1"><summary>U8 实现</summary>

- 对账数据来源：单据头用 `vouchers/search`，出入库明细用 `reports/stock_ledger`（只查对照里的存货），其余用 `vouchers/load_many`（最多 300 张）。
- 买方生单经买方账套的 `vouchers/generate`，`source_type=purchase_order`。
- `idempotency/get` 查这条路由时，按买方桥上的 `vouchers/generate` 记录查。

</details>
