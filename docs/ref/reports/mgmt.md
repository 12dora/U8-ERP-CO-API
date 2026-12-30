---
title: 经营分析
summary: 面向经营者的汇总查询：利润表、资产负债表、销售与毛利、往来账期、资金存货、财务比率和运营指标，可跨账套合并。
---

经营分析接口按账套调桥取数，再合并、算比率并缓存。一次请求可带 1 到 32 个账套。多个账套缺省合并，抵销公司间的内部交易。

调用要令牌有经营管理权限（读、写权限不能代替），再按账套白名单和令牌的账套声明逐个检查，全有或全无。OpenAPI 中这些路由的 `x-u8co-access` 为 `mgmt`。本地 MCP 服务有对应的 `u8_mgmt_*` 工具，见 [MCP 服务](../../mcp.md)。

合并需要[公司间对照](group.md#ic-map)。对账、汇总和合并试算见[多账套与公司间](group.md)。

## 通用规则 {#common}

请求：

| 项 | 规则 |
| --- | --- |
| `logins` | 1 到 32 个账套的登录，不重复。每项 `{acc, operator, password, year?, date?}` |
| 期间 | `fiscal_year` 2000 到 2099。`period_from` ≤ `period_to`，同一年度内，最多 12 个期间 |
| `consolidate` | 只有 1 个账套时不合并。2 个及以上时缺省合并，写 `false` 不合并 |
| 合并条件 | 配置了公司间对照且账套同组，否则 404 `ic_not_configured` 或 400 `ic_group_mismatch`。不合并时有对照则借用其中的公司名，没有也不报错 |

响应信封（各路由相同，`by_account` 与 `consolidated` 的内容见各卡片）：

| 字段 | 含义 |
| --- | --- |
| `report` | 路由名：`meta`、`pnl`、`sales`、`arap`、`cash_stock`、`overview`、`bs`、`ratios`、`ops` |
| `fiscal_year`、`period_from`、`period_to` | 请求的年度和期间 |
| `complete` | 全部账套都读到时为 true |
| `accounts` | `[{acc, name, close}]`：`name` 取公司间对照里的名称，没有时为账套号。`close` 是所选期间各模块的结账状态，字段同 [`mgmt/meta`](#mgmt-meta) 的 `periods`；没有读取该账套结账状态时为 null |
| `by_account` | 账套号 → 成功时 `{ok: true, …}`，失败时 `{ok: false, status, error}`。账套超时时 `status` 为 504、错误码 `timeout` |
| `consolidated` | 合并数。不合并或有账套失败时为 null |
| `eliminations` | 合并时做的抵销，每项带 `rule`，其余字段随规则而定（见各报表） |
| `warnings`、`notes` | 提醒（失败的账套、没有对照的科目等）；口径说明（如没有抵销的未实现内部利润） |
| `cache` | `{hit, age_s}`：是否命中缓存、缓存结果的秒数 |

部分失败：

- 部分账套失败时仍返回 200，`complete` 为 false，`consolidated` 为 null，`warnings` 说明。失败账套的 `error.code` 为 `no_permission` 表示功能权限不足。
- 全部账套都失败时：每个账套均为 `no_permission` 回 403 `no_permission`，其余（含与其他错误混合）回 503 `unavailable`。
- 被字段权限置空的金额保持 null，含它的合计和百分比也是 null，字段名列在 `masked_fields`（合并时在 `consolidated` 里）。见 [U8 权限](../../guide/permissions.md)。

月结状态与权限：每次请求先读各账套的 [`mgmt/meta`](#mgmt-meta)（总账数据水位、结账状态，要 `GL1512`、`GL1520`、`GL030301`、`GL0305` 之一），只对读到的账套取报表。不是所有报表都依赖它：

| 路由 | `mgmt/meta` |
| --- | --- |
| `meta`、`pnl`、`bs`、`ratios`；`cash_stock` 含 `cash`、`notes`、`inventory`、`purchases` 任一段或缺省 | 必须。读不到的账套不往下算，`by_account[acc].ok` 为 false |
| `sales`、`arap`、`overview` | 可选。因功能权限不足读不到 `mgmt/meta` 的账套仍出报表，`accounts[].close` 为 null，结果不缓存。因其他原因（不可达、超时等）失败的账套不再计算 |
| `cash_stock` 且 `sections` 只有 `production`；`ops` | 不读 |

缓存：

- 所选期间在每个账套都已总账结账时缓存 6 小时，否则 60 秒。
- 某账套的 meta 无权限指纹或无金额水位时只缓存 60 秒。结果不完整、有账套 meta 读取失败时不缓存。
- 权限指纹变化即换缓存键（指纹取自桥的权限快照，受 `permCacheSeconds` 影响）。`ops` 固定缓存 60 秒（见[运营指标](#mgmt-ops)）。

## 对比期间 {#compare}

`mgmt/pnl`、`mgmt/sales` 的 `compare` 给出对比期间。缺省 `null` 不对比。

| 取值 | 对比期间 |
| --- | --- |
| `prior_year` | 上年同期（`fiscal_year − 1` 的同一段期间） |
| `prior_period` | 紧邻的上一段等长期间。须整段落在本年度（`period_from` 大于期间数）或上一年度（`period_from` 为 1，取上一年度最后几期），否则 400，`field` 为 `compare` |

对比年度早于 2000 同样 400。

- 取数：用同一组登录，将本期成功的账套再读一次。登录的 `year` 改为对比年度，`date` 改为对比期间末期的自然月末，其余参数不变（`mgmt/sales` 对比期间不送 `ic_customers`）。
- 不读对比期间的 `mgmt/meta`，结账状态不影响对比。
- 合并：本期出了合并数时对比期间同样合并、抵销，合并数的对比是两次合并数之差。
- 响应：本期成功的每个账套和 `consolidated` 另有 `compare`：`{basis, fiscal_year, period_from, period_to, …}`，各项为 `{current, previous, delta, delta_pct}`。
  - `delta` = 本期 − 对比期。
  - `delta_pct` = `delta` ÷ |对比期| × 100，两位小数。对比期为 0 或任一侧为 null（被字段权限遮蔽）时为 null。
- `pnl` 的 `compare`：`lines`（行 id → 期间合计 `total` 的对比）、`ratios`（`gross_margin_pct`、`net_margin_pct` 的对比，`delta` 为百分点）。
- `sales` 的 `compare`：`totals`（`qty`（两侧都有时）、`revenue`、`cogs`、`gross`）和 `rows`，行带分组的编码和名称。
  - `rows` 按分组键对齐：合并行另加 `acc`，按存货合并的行用对照的存货 id。
  - 按两侧各自返回的组（`top` 之内）对齐，只在一侧出现的组另一侧记 0。
  - `qty` 只在按存货分组时比较。
- 对比期间读不到（如没有该年度的账套库）的账套 `compare` 为 null 并记入 `warnings`。合并数的对比期间没有出具时 `consolidated.compare` 为 null，`warnings` 附原因。本期结果和 `complete` 不受影响，但这样的结果不缓存。
- `compare` 是缓存键的一部分。对比期间在上一年度时最多缓存 60 秒，因为本期的水位和权限指纹反映不了上一年度库的改动。

## 销售集中度 {#concentration}

`mgmt/sales` 的 `concentration`（每个账套和合并数）：

| 字段 | 含义 |
| --- | --- |
| `top5_pct`、`top10_pct` | 收入前 5、前 10 组占合计收入的百分比 |
| `hhi` | 各组收入份额百分数的平方和，0 到 10000 |
| `groups` | 组数 |
| `exact` | 是否为精确值 |

- 只在 `group_by` 恰为一个非期间维度时给，否则为 null。合并数只在 `group_by` 为 `["customer"]` 时给（各账套排除内部客户后的组，取自按客户的补读，`top` 截断前）。其他维度的合并行含内部销售，为 null。
- 覆盖全部组：桥只返回前 `top` 组，其余并成 `others`（带组数）。`others` 里的组按均分估算，此时 `hhi` 是下限，`exact` 为 false。
- 合计收入不大于 0 或被遮蔽时三个指标为 null。份额带符号：收入为负的组（红字）按负份额计入，此时前 N 组占比可能超过 100，`hhi` 可能超过 10000。

## 存货分类与关联方合计 {#ic-totals}

`mgmt/sales` 与 `mgmt/cash_stock` 可按存货分类汇总，不依赖分类编码方案。

| 参数或维度 | 行为 |
| --- | --- |
| `class_grade`（1 到 9） | 分类维度往上取到该级次的祖先分类（同一存货最多取一行，不会让明细翻倍）。存货的分类比该级次浅时保持其自身分类。缺省取存货自身分类 |
| `group_by` 含 `inventory_class` | 行带 `inventory_class_code`、`inventory_class_name`，存货没有分类时 `inventory_class_code` 为 null（不是空串）。收入和成本用同一个分类键，只有成本的分类也列出。可与其他维度任意组合，输出顺序固定为 `period`、`customer`、`inventory`、`inventory_class`、`person`、`department` |
| `inv_class`（编码前缀，含下级） | 仅统计存货自身分类编码以它开头的行（不是往上取到 `class_grade` 之后的分类），收入行和成本行一起过滤。`class_grade` 只影响分类维度，不影响这个过滤。前缀比 `class_grade` 更深时同样有效。`mgmt/cash_stock` 的 `inv_class` 只过滤产量（排行和合计），不影响资金、存货、采购 |
| `group_by` 含 `inventory` | 每行另有 `inventory_unit`（主计量单位名）和 `inventory_class_code`（同 `class_grade` 的取法）。多个存货的计量单位不同时，按分类汇总的 `qty` 是不同单位的数量直接相加，调用方要按存货核对单位 |
| `mgmt/cash_stock` 的 `production.items` | 每项有 `unit`、`class_code`、`class_name`，仍是一个存货一行。合并时 `consolidated.production.items[].by_account[acc]` 带各账套各自的 `class_code`、`class_name` |

合并时分类编码和客户、业务员、部门编码一样不跨账套合并：

- 不按存货分组的合并行并列，带 `acc`。
- 按存货分组的合并行，`by_account[acc]` 带各账套的 `inventory_code`、`inventory_unit`、`inventory_class_code`。

关联方（`mgmt/sales`，单账套和多账套都有）：

- 关联方是公司间对照里本账套的客户编码（`as_customer`）所代表的、同一公司组内的其他账套，与本次请求所选账套无关（只查一个账套时同样标出）。每个账套各自查找所属组，`consolidate: false` 时跨组的多个账套也各自标注。没有配置对照、账套不在任何组里时下面两项均为 null。
- 按客户分组（`group_by` 含 `customer`）的每一行带 `ic_account`：该客户在本账套里代表的账套号，不是关联方则 null。
- `by_account[acc].ic_totals`：只在 `group_by` 含 `customer` 时给，其他分组为 null。
  - 内容为 `{qty, revenue, revenue_tax_incl, cost_qty, cogs}`，是所有关联方客户的合计。
  - 与 `top`、`group_by` 无关；期间、复核口径和 `inv_class` 过滤同主查询。关联方客户落在 `top` 之外或并进 `others` 时仍然准确。
- 被字段权限遮蔽的度量保持 null，不当 0。
- 关联方客户超过 200 个时只送前 200 个，`warnings` 提醒。

## 资产负债表归行 {#bs-lines}

`mgmt/bs` 与 `mgmt/ratios` 按资产负债表行定义归行。

- 科目按前缀落到一行，同一账套里一个科目只能落在一行。
- 资产类为借减贷，负债和所有者权益类为贷减借。备抵科目（坏账准备、累计折旧、减值准备、累计摊销）在所抵减的资产行里。
- 生产成本、制造费用、劳务成本、工程施工归存货，研发支出归开发支出。
- 未分配利润含本年利润、利润分配和全部损益科目，期末未结转的本年损益也在其中，结转前报表同样平衡。

行定义之外、有余额的科目按科目编码首位归入未归类行，报表仍平衡。缺省对应关系如下，可用行定义文件的 `unclassified` 改写（见[资产负债表行定义](#bs-line-defs)）：

| 首位 | 归入 |
| --- | --- |
| 1、5 | `unclassified_assets` 其他资产（未归类），非流动资产 |
| 2 | `unclassified_liabilities` 其他负债（未归类），流动负债 |
| 4 | `unclassified_equity` 其他权益（未归类） |
| 3（共同类） | 按该科目自身的期末余额方向（期末为 0 时看期初）：借方归其他资产，贷方归其他负债。期初跟期末归同一行 |

- 资产归非流动、负债归流动，偿债比率从严。未归类行只在两列有一列不为 0 时出现，排在本类最后。
- 没有配置类别的首位（缺省为上表以外的数字）归不了类，没有计入各行，试算平衡时 `difference` = −（这些科目余额之和）。
- 这些科目在 `warnings` 里列出，可在行定义文件里明确归类。

## 月结状态与数据水位 {#mgmt-meta}

按账套列出会计年度各期间的结账状态和数据水位，用来判断数据是否已定稿。

```op
POST mgmt/meta
```

<!-- params -->

**输出**（`by_account[acc]`）

| 列 | 含义 |
| --- | --- |
| `fiscal_year` | 会计年度 |
| `modules` | 各模块（`GL`、`SA`、`PU`、`ST`、`IA`、`AR`、`AP`、`FA`）的 `{enabled, start_date}`：是否启用和启用日期 |
| `periods[]` | 1 到 12 期：`period`、`closed`（`GL`、`SA`、`PU`、`ST`、`IA`、`AR`、`AP` 各模块是否已结账）、`unposted`（未记账凭证张数）、`pl_transferred`（是否已做期间损益结转） |
| `watermarks` | 数据水位：凭证行数、已记账和作废行数、校验和与分录内容校验和 `gl_content_checksum`（不给借贷合计，金额变动同样使水位变化）、最大主键和日期，发票、入库单、票据、科目和结账表的时间戳，存货核算和往来明细的行数和最大主键 |
| `perm_fingerprint` | 登录操作员的权限指纹，同 `perm/snapshot` 的 `fingerprint` |

```json 请求
{"logins": [{"acc": "801", "operator": "op001", "password": "…"}], "fiscal_year": 2026}
```

```json 响应
{"ok": true, "report": "meta", "fiscal_year": 2026, "complete": true,
 "by_account": {"801": {"ok": true, "modules": {"GL": {"enabled": true, "start_date": "2026-01-01"}},
   "periods": [{"period": 1, "closed": {"GL": true, "SA": true, "PU": true, "ST": true, "IA": true, "AR": true, "AP": true}, "unposted": 0, "pl_transferred": true}],
   "watermarks": {"gl_lines": 1200, "gl_posted": 1180}, "perm_fingerprint": "f3a9…"}},
 "warnings": []}
```

- 不缓存，不合并。各账套的结果列在 `by_account`。
- 部分账套失败仍返回 200，失败的账套在 `by_account` 里是 `{ok: false, …}`，`complete` 为 false。全部账套失败时按[通用规则](#common)返回 403 `no_permission` 或 503 `unavailable`。

**权限**：经营管理令牌；账套功能权限 `GL1512`、`GL1520`、`GL030301`、`GL0305` 之一。

## 利润表 {#mgmt-pnl}

按账套和期间汇总损益科目，出具利润表。

```op
POST mgmt/pnl
```

<!-- params -->

**输出**（`by_account[acc]`；`consolidated` 同结构）

| 列 | 含义 |
| --- | --- |
| `lines[]` | 利润表行 `{id, name, kind, sign, total, periods}`。`kind`：`line` 取数行，`derived` 派生行；`sign`：`income`、`expense`（派生行没有）；`periods`：期间 → 金额 |
| `ratios` | `gross_margin_pct`、`net_margin_pct`（百分比，两位小数，收入为 0 时 null） |
| `unmapped[]` | 行定义之外的损益科目：`code`、`name`、`net`（贷减借） |
| `by_dim` | 只在 `dims` 给了维度时：行 id → 维度编码 → 金额（没有维度的记在空串下） |
| `compare` | 见[对比期间](#compare) |

```json 请求
{"logins": [{"acc": "801", "operator": "op001", "password": "…"}, {"acc": "802", "operator": "op001", "password": "…"}],
 "fiscal_year": 2026, "period_from": 1, "period_to": 8, "consolidate": true, "compare": "prior_year"}
```

```json 响应
{"ok": true, "report": "pnl", "fiscal_year": 2026, "period_from": 1, "period_to": 8, "complete": true,
 "accounts": [{"acc": "801", "name": "示例公司甲", "close": []}, {"acc": "802", "name": "示例公司乙", "close": []}],
 "by_account": {"801": {"ok": true, "lines": [{"id": "revenue", "name": "营业收入", "kind": "line", "sign": "income", "total": 100000.0, "periods": {"1": 12000.0}}],
   "ratios": {"gross_margin_pct": 25.0, "net_margin_pct": 8.0}, "unmapped": []}},
 "consolidated": {"lines": [], "ratios": {"gross_margin_pct": 24.0, "net_margin_pct": 7.5}},
 "eliminations": [{"rule": "rev_cogs", "seller": "801", "buyer": "802", "customer": "C900002", "revenue_source": "sales_to_customer", "cost_source": "ia_to_customer", "revenue": 5000.0, "cogs": 4000.0, "periods": {"1": {"revenue": 5000.0, "cogs": 4000.0}}}],
 "warnings": [], "notes": ["未实现的内部利润（买方存货中的内部毛利）没有抵销"], "cache": {"hit": false, "age_s": 0}}
```

- 缺省只含已记账凭证；不含作废凭证和期末结转本年利润的凭证（「结转销售成本」「结转制造费用」「汇兑损益」等不排除）。`include_unposted` 时含未记账。
- 按利润表行定义将损益科目归行（前缀匹配），缺省为新会计准则一级科目，可由部署配置改（见[利润表行定义](#pnl-lines)）。收入类为贷减借，费用类为借减贷。派生行和比率按合计重算。
- 合并：各账套相加，再按对照中 `rule: rev_cogs` 的规则，从营业收入、营业成本中减去卖方卖给买方的部分（按客户逐期间读卖方的销售统计）。
  - 某期客户超过 500 个、内部客户没有列出时，按该客户单独读取（桥请求带 `ic_customers`，取 `ic_totals`）。
  - 卖方销售统计读不到，或桥不认识 `ic_customers` 而内部客户可能并在 `others` 里时，不出合并数（`consolidated: null`、`complete: false`）。
  - 没有适用规则时 `notes` 说明合并数含内部交易。
- 未实现的内部利润（买方存货中的内部毛利）不抵销，`notes` 固定说明。
- 按部门拆分且部门数据权限打开时，聚合前排除无权部门的分录。没有部门权限时部门名称为空、金额正常返回。

**权限**：经营管理令牌；账套功能权限 `GL030301`、`GL0305`、`GL030101` 之一。明细账按科目控制数据权限时按科目过滤。

## 销售与毛利 {#mgmt-sales}

按销售发票汇总所选期间的销售数量、收入和销售成本，算毛利和毛利率。

```op
POST mgmt/sales
```

<!-- params -->

**输出**（`by_account[acc]`）

| 列 | 含义 |
| --- | --- |
| `sa_enabled` | 是否启用销售管理。未启用时明细为空、为 false，`warnings` 提醒 |
| `items[]` | 按收入从高到低取前 `top` 组，分组键见下。按客户分组的行另有 `ic_account` |
| 度量（每行、`others`、`totals`） | `qty`（数量）、`revenue`（不含税收入）、`revenue_tax_incl`（含税收入）、`cost_qty`（成本数量）、`cogs`（销售成本）、`gross`（毛利）、`gross_pct`（毛利率，百分比，两位小数，收入为 0 时 null） |
| `others` | `top` 之外各组合并的一行，另有 `groups`（组数）。没有剩余时为 null |
| `totals` | 全部组的合计，另有 `groups` |
| `ic_totals`、`concentration` | 见[存货分类与关联方合计](#ic-totals)、[销售集中度](#concentration) |
| `compare` | 见[对比期间](#compare) |

`items[]` 的分组键按 `group_by` 的顺序：

| 分组维度 | 返回字段 |
| --- | --- |
| 期间 | `period` |
| 客户 | `customer_code`、`customer_name` |
| 存货 | `inventory_code`、`inventory_name`，另有 `inventory_spec`、`inventory_unit`、`inventory_class_code` |
| 存货分类 | `inventory_class_code`、`inventory_class_name` |
| 业务员 | `person_code`、`person_name` |
| 部门 | `department_code`、`department_name` |

合并数：`totals`、`rows`（各行同上）、`unmapped`、`concentration`。

```json 请求
{"logins": [{"acc": "801", "operator": "op001", "password": "…"}], "fiscal_year": 2026, "period_from": 1, "period_to": 8,
 "group_by": ["customer"], "top": 20}
```

```json 响应
{"ok": true, "report": "sales", "complete": true,
 "by_account": {"801": {"ok": true, "sa_enabled": true,
   "items": [{"customer_code": "C900001", "customer_name": "示例客户", "ic_account": null, "qty": 100.0, "revenue": 50000.0,
              "revenue_tax_incl": 56500.0, "cost_qty": 100.0, "cogs": 40000.0, "gross": 10000.0, "gross_pct": 20.0}],
   "others": null, "totals": {"groups": 1, "qty": 100.0, "revenue": 50000.0, "cogs": 40000.0, "gross": 10000.0, "gross_pct": 20.0},
   "ic_totals": {"qty": 0, "revenue": 0, "revenue_tax_incl": 0, "cost_qty": 0, "cogs": 0},
   "concentration": {"top5_pct": 100.0, "top10_pct": 100.0, "hhi": 10000.0, "groups": 1, "exact": true}}},
 "warnings": []}
```

- 收入取销售发票（非期初，发票日期在期间内）。缺省只计已复核（`include_unverified` 含未复核）。红字发票为负数直接相加。成本取存货核算明细的销售出库行。
- 收入以发票为准，与总账收入可能有期间、口径差。利润以[利润表](#mgmt-pnl)为准。
- 收入、成本按分组键全外连接，只有成本的组也列出。
- 合并：合计减去客户为本次所选其他公司的销售（`eliminations` 的 `rule: ic_sales`）。内部客户从按客户补读的结果中找（每个账套 500 组），内部客户不在列出的组里而 `others` 不为 0 时不出合并数。按存货分组只按对照的存货 id 相加，没有对照的进 `unmapped`。
- 一个账套超过 2 万组时 400。

**权限**：经营管理令牌；账套需销售统计类报表的权限，按客户、存货（业务员、部门可空）过滤。无须总账权限。

## 应收应付与账期 {#mgmt-arap}

按往来单位列出截至 `as_of` 的余额、账龄与逾期和账期指标。

```op
POST mgmt/arap
```

<!-- params -->

**输出**（`by_account[acc]`，`side` 为 `both` 时 `ar`、`ap` 各一段）

| 列 | 含义 |
| --- | --- |
| `partners[]` | 按余额绝对值取前 `top` 个单位，字段见下 |
| `aging_net`、`overdue_net` | 按单位将 `prepaid` 先进先出冲抵最老账龄段后的净额，分段同 `aging`。`aging`、`overdue` 不变 |
| `others`、`totals` | 其余单位合并的一行、全部单位合计。`others`、`totals` 的 `max_overdue_days`、`oldest_overdue_date` 取成员最大值及该成员的 `oldest_overdue_date` |
| `dso_days`、`dpo_days` | 周转天数。DSO（应收）/ DPO（应付）= 期末余额 × 天数 ÷ 近 12 个月单据金额。余额小于等于 0 时为 null |
| `as_of`、`buckets` | 实际使用的截止日期和账龄分段。`buckets` 是 `{key, from, to}` 数组：第一项 `not_due`（`from` 为 null、`to` 为 0），然后每个区间，最后一项 `to` 为 null。`aging` 与它一一对应 |
| `missing_sides` | `side` 为 `both` 且只有一边因权限读不到时：`{ar|ap: "no_permission"}` |

`partners[]` 每项：

| 字段 | 含义 |
| --- | --- |
| `code`、`name`、`balance`、`overdue` | 单位编码、名称、余额、逾期额 |
| `prepaid` | 未核销预收付 |
| `aging` | 按到期日的账龄各段 |
| `open_notes` | 未结票据 |
| `terms` | 近 12 个月信用期分布 |
| `invoice_count`、`invoice_amount`、`paid_amount`、`unpaid_amount` | 发票张数和金额 |
| `collection_days_avg`、`collection_days_median` | 回款或付款天数，金额加权的平均数与中位数 |
| `max_overdue_days`、`oldest_overdue_date` | 最长逾期天数、最早逾期日 |

```json 请求
{"logins": [{"acc": "801", "operator": "op001", "password": "…"}], "fiscal_year": 2026, "period_from": 1, "period_to": 8,
 "side": "ar", "buckets": [30, 60, 90, 180], "top": 50}
```

```json 响应
{"ok": true, "report": "arap", "complete": true,
 "by_account": {"801": {"ok": true, "ar": {"as_of": "2026-08-31", "dso_days": 45.2,
   "buckets": [{"key": "not_due", "from": null, "to": 0}, {"key": "1-30", "from": 1, "to": 30}, {"key": "31-60", "from": 31, "to": 60}, {"key": "61-90", "from": 61, "to": 90}, {"key": "91-180", "from": 91, "to": 180}, {"key": "181+", "from": 181, "to": null}],
   "partners": [{"code": "C900001", "name": "示例客户", "balance": 20000.0, "prepaid": 0.0, "overdue": 5000.0,
     "aging": [10000.0, 5000.0, 5000.0, 0.0, 0.0, 0.0], "aging_net": [10000.0, 5000.0, 5000.0, 0.0, 0.0, 0.0], "overdue_net": 5000.0,
     "max_overdue_days": 40, "oldest_overdue_date": "2026-07-22"}],
   "others": null, "totals": {"balance": 20000.0, "overdue_net": 5000.0}}}},
 "warnings": []}
```

- 账龄按到期日（单据日期 + 信用天数，没有时用 `default_credit_days`）。首次回款日期按核销（`9P`）登记日期，只看原始单据行、金额为正的单据。
- `aging`、`overdue` 是毛额：未核销的收款、付款单列在 `prepaid`。逾期以净额为准，合计的净额是各单位净额之和，不跨单位冲抵。
- 未核销金额超过账龄合计 10% 的账套见 `warnings`。
- `max_overdue_days`、`oldest_overdue_date`：最长逾期那笔的到期日（与账龄起算日相同），无逾期未核销项时为 null。只看核销后净余额大于 0 的原单，按往来单位、原单类型、原单号分开合计，不给单据号。
- 余额、预收付、逾期都为 0 且近 12 个月没有单据的单位不列。
- 未启用应收（应付）款管理的账套 `partners` 为空（见 `warnings`）。
- `as_of` 晚于今天时取今天（按 `U8CO_TIMEZONE`）。
- 合并：排除往来单位是本次所选其他公司的余额与单据金额（`rule: ic_arap`，按对照的 `as_customer` / `as_vendor`）。
  - DSO、DPO 按抵销后的余额和外部单据金额重算；合并后的回款天数不重算。
  - 内部单位可能并在 `others` 里时只提醒。
  - `side: "both"` 只有一边因权限读不到时，该账套仍给出另一边，`complete` 为 false、不合并。

**权限**：经营管理令牌；账套功能权限同账龄分析（`AR060201_01`、`AR060301` 或账龄视图，应付同理），按往来单位过滤。无须总账权限。

## 资金与存货 {#mgmt-cash-stock}

按 `period_to` 一个会计期间出具资金、票据、存货、产量和采购。

```op
POST mgmt/cash_stock
```

<!-- params -->

**输出**（`by_account[acc]`，没要的段没有对应的键）

| 列 | 含义 |
| --- | --- |
| `sections` | 请求带了 `sections` 时回显 |
| `fiscal_year`、`period`、`period_start`、`period_end`、`period_source` | 取数期间 |
| `closed` | 该期间 `GL`、`IA`、`ST`、`PU` 是否已结账。只要 `production` 时没有 |
| `cash` | 货币资金：`accounts`（所用科目前缀）、`items[]`（末级科目 `code`、`name`、`group`、`balance`，已记账）、`total` |
| `notes_receivable` | 应收票据科目的期末余额，字段同 `cash`，另有 `open`：当前未结票据 `as_of`（`current`）、`count`、`amount`、`first_due` |
| `inventory` | 存货核算汇总的期末结存：`rows`（行数）、`qty`、`amount` |
| `production` | 产成品入库按存货的数量排行：`items[]`（`code`、`name`、`unit`、`class_code`、`class_name`、`qty`、`docs`）、`others`（`count`、`qty`）、`total_qty`、`count` |
| `purchases` | 采购按供应商的金额排行：`source`（实际取数口径 `invoice` 或 `receipt`）、`items[]`（`code`、`name`、`amount`、`amount_tax_incl`、`docs`）、`others`（`count`、`amount`）、`total_amount`、`total_amount_tax_incl`、`count` |

```json 请求
{"logins": [{"acc": "801", "operator": "op001", "password": "…"}], "fiscal_year": 2026, "period_from": 8, "period_to": 8,
 "sections": ["cash", "inventory"]}
```

```json 响应
{"ok": true, "report": "cash_stock", "complete": true,
 "by_account": {"801": {"ok": true, "sections": ["cash", "inventory"], "period": 8, "closed": {"GL": true, "IA": true, "ST": true, "PU": true},
   "cash": {"total": 80000.0, "items": [{"code": "1002", "name": "银行存款", "balance": 80000.0}]},
   "inventory": {"qty": 500.0, "amount": 60000.0}}},
 "warnings": []}
```

- 只按 `period_to` 一个期间出具。`period_from` 小于它时 `notes` 说明，不参与取数。
- `sections` 只出指定的段。请求不合法（空数组、未知段名、重复）400。
- 产成品、采购缺省只计已审核。发票口径不论是否复核。`purchase_source=auto`：有采购发票用发票，否则用采购入库。
- 合并：资金、票据、存货金额相加，不抵销存货中的内部利润，存货数量直接相加（单位可能不同，仅供参考）。产量按对照的存货相加，没有对照的列在 `unmapped`。采购排除供应商为所选其他公司的部分（`rule: ic_purchase`）。
- 分类参数见[存货分类与关联方合计](#ic-totals)。

**权限**：经营管理令牌。

| `sections` | 账套功能权限 | 数据权限 |
| --- | --- | --- |
| 只有 `production` | 产成品入库单查询 `ASM0301`，无须总账权限，不读结账状态 | 与产成品入库单相同：部门、仓库必有，客户、供应商、业务员、收发类别可空，存货按表体行逐行过滤。部门受限的操作员仅能看到所属部门的入库产量 |
| 含 `cash`、`notes`、`inventory`、`purchases` 任一，或缺省 | 总账 `GL1512`、`GL1520`、`GL030301`、`GL0305` 之一 | `cash`、`notes`、`inventory`、`purchases` 分别按科目、客户、存货和仓库、供应商过滤。没有授权的段为 0，不报错 |

## 关键指标 {#mgmt-overview}

一次给出所选期间的关键指标。

```op
POST mgmt/overview
```

<!-- params -->

**输出**（`by_account[acc]` 与 `consolidated` 里是 `kpis`）

| 列 | 含义 |
| --- | --- |
| `kpis.revenue`、`cogs`、`gross_profit`、`gross_margin_pct`、`net_profit`、`net_margin_pct` | 同[利润表](#mgmt-pnl) |
| `kpis.cash`、`inventory_value`、`notes_receivable` | 期末货币资金、存货金额、应收票据，同[资金与存货](#mgmt-cash-stock)，取 `period_to` |
| `kpis.ar_balance`、`ar_overdue`、`ap_balance`、`ap_overdue` | 应收、应付余额和逾期（冲抵未核销收付款后的净额，`overdue_net`） |
| `kpis.dso_days`、`dpo_days` | 同[应收应付与账期](#mgmt-arap) |
| `missing`、`missing_reasons` | `missing`：读不到的部分名（利润表、资金与存货、应收应付；应收应付只有一边因权限读不到时是「应收」或「应付」）。`missing_reasons`：部分名 → 原因码，`no_permission` 是操作员无权限，其余是读取故障 |
| `masked_fields` | 被字段权限置空的指标名 |

```json 请求
{"logins": [{"acc": "801", "operator": "op001", "password": "…"}], "fiscal_year": 2026, "period_from": 1, "period_to": 8}
```

```json 响应
{"ok": true, "report": "overview", "complete": true,
 "by_account": {"801": {"ok": true, "kpis": {"revenue": 100000.0, "cogs": 75000.0, "gross_profit": 25000.0, "gross_margin_pct": 25.0,
   "net_profit": 8000.0, "net_margin_pct": 8.0, "cash": 80000.0, "inventory_value": 60000.0, "notes_receivable": 0.0,
   "ar_balance": 20000.0, "ar_overdue": 5000.0, "ap_balance": 16000.0, "ap_overdue": 0.0, "dso_days": 45.2, "dpo_days": 38.0}}},
 "warnings": []}
```

- 由利润表、资金存货、往来三部分组成。某一部分读取失败时该账套的指标不完整，`warnings` 说明。
- 三部分都失败才报错：有部分因故障失败时报故障，三部分均为权限不足时为 403 `no_permission`。
- 合并口径同各报表：内部收入成本、内部往来抵销，未实现内部利润不抵销。
- `as_of` 缺省为 `period_to` 的自然月末（晚于今天时取今天）。

**权限**：经营管理令牌；账套功能权限为三部分各自所需之和（见各报表）。meta 可选。

## 资产负债表 {#mgmt-bs}

按账套出具资产负债表：`opening` 为 `period_from` 期初（`period_from` 为 1 即年初数），`closing` 为 `period_to` 期末。

```op
POST mgmt/bs
```

<!-- params -->

**输出**（`by_account[acc]`；`consolidated` 同结构）

| 列 | 含义 |
| --- | --- |
| `lines[]` | `{id, name, group, opening, closing}`。`group`：`current_asset`、`noncurrent_asset`、`current_liability`、`noncurrent_liability`、`equity` |
| `totals` | `current_assets`、`noncurrent_assets`、`total_assets`、`current_liabilities`、`noncurrent_liabilities`、`total_liabilities`、`total_equity`、`total_liabilities_equity`，各为 `{opening, closing}` |
| `balanced` | 两列的资产总计与负债和所有者权益总计都相差小于 0.01 |
| `difference` | `{opening, closing}`，资产减负债和所有者权益 |
| `unmapped[]` | 行定义之外、有余额的科目：`code`、`name`、`opening`、`closing`（借正贷负）、`line`（归入的未归类行，归不了类为 null）。同时记入 `warnings` |
| `ratios` | 取期末：`current_ratio`、`quick_ratio`（（流动资产 − 存货）÷ 流动负债）、`cash_ratio`、`debt_to_asset`、`debt_to_equity`。倍数两位、`debt_to_*` 四位小数。分母小于等于 0 或取数被遮蔽时 null |
| `masked_fields` | 被字段权限遮蔽的字段名 |

```json 请求
{"logins": [{"acc": "801", "operator": "op001", "password": "…"}, {"acc": "802", "operator": "op001", "password": "…"}],
 "fiscal_year": 2026, "period_from": 1, "period_to": 8}
```

```json 响应
{"ok": true, "report": "bs", "complete": true,
 "by_account": {"801": {"ok": true, "lines": [{"id": "cash", "name": "货币资金", "group": "current_asset", "opening": 50000.0, "closing": 80000.0}],
   "totals": {"total_assets": {"opening": 200000.0, "closing": 260000.0}, "total_liabilities_equity": {"opening": 200000.0, "closing": 260000.0}},
   "balanced": true, "difference": {"opening": 0.0, "closing": 0.0}, "unmapped": [],
   "ratios": {"current_ratio": 1.8, "quick_ratio": 1.2, "cash_ratio": 0.6, "debt_to_asset": 0.45, "debt_to_equity": 0.82}}},
 "consolidated": {"balanced": true}, "eliminations": [{"rule": "ic_arap", "side": "ar", "acc": "801", "company": "802", "partner": "C900001", "balance": 1000.0, "overdue": 0.0, "overdue_net": 0.0, "invoice_amount": 1000.0, "column": "closing", "as_of": "2026-08-31", "line": "accounts_receivable"}],
 "warnings": [], "notes": ["不抵销长期股权投资与子公司所有者权益"]}
```

- 取数：每个账套读一次[科目余额表](gl.md#gl_balance)（`nonzero`，每个账套最多 2 万行）。缺省只含已记账凭证，`include_unposted: true` 时含未记账凭证。不含时截至 `period_to` 的未记账凭证张数记入 `warnings`。
- 归行：科目按前缀落到一行，缺省行定义为新会计准则一级科目，可由部署配置改（见[资产负债表行定义](#bs-line-defs)）。归行规则和未归类科目见[资产负债表归行](#bs-lines)。
- 字段权限将余额置为 null 时，期初或期末有遮蔽的那一列，全部行、合计、`difference` 和 `balanced` 都为 null，比率随之为 null，字段名列在 `masked_fields`。
- 合并：各账套各行相加，再按对照的往来单位抵销内部往来（`rule: ic_arap`，同[应收应付与账期](#mgmt-arap)）：往来单位是本次所选其他公司的余额，从合并的应收账款、应付账款中减去。
- 取数日：期初按 `period_from` 前一日，期末按 `period_to` 的自然月末（晚于今天时取今天），各读一次。
- `eliminations` 每项同[应收应付与账期](#mgmt-arap)的抵销项（`rule`、`side`、`acc`、`company`、`partner`、`balance`、`overdue`、`overdue_net`、`invoice_amount`），另有：
  - `column`（`opening` / `closing`）、`as_of`；
  - `line`（`accounts_receivable` 或 `accounts_payable`）。
- 合并时内部应收与内部应付不相等记入 `warnings`，差额留在合并数的 `difference`。
- 有账套没有读到 `mgmt/meta` 时不合并。任一账套的往来读不到时不出合并数（`consolidated: null`、`complete: false`）。
- `consolidated.unmapped` 每项带 `acc`。
- 不抵销长期股权投资与子公司所有者权益，也不抵销存货中未实现的内部利润，`notes` 固定说明。

**权限**：经营管理令牌；账套功能权限同[科目余额表](gl.md#gl_balance)（`GL030301`、`GL0305`、`GL030101` 之一）；往来抵销另读应收、应付账期。

## 财务比率 {#mgmt-ratios}

按同一期间的资产负债表和利润表计算偿债、杠杆、盈利和营运比率。

```op
POST mgmt/ratios
```

<!-- params -->

**输出**（每个账套和 `consolidated`）

| 列 | 含义 |
| --- | --- |
| `days` | `period_from` 月初到 `period_to` 月末的自然日数 |
| `ratios` | 按组分的比率，见下表 |
| `inputs` | 计算用到的原始数：<br>发生额 `revenue`、`cogs`、`gross_profit`、`net_profit`；<br>平均数 `avg_total_assets`、`avg_total_equity`、`avg_inventory`、`avg_receivables`、`avg_payables`；<br>期末 `cash`、`inventory`、`current_assets`、`current_liabilities`、`total_assets`、`total_liabilities`、`total_equity` |
| `missing` | 比率为 null 时的原因码 |
| `masked_fields` | 有遮蔽时给出，是资产负债表和利润表两部分的并集 |

| 组 | 比率 |
| --- | --- |
| `liquidity` | `current_ratio`、`quick_ratio`、`cash_ratio`（期末） |
| `leverage` | `debt_to_asset`、`debt_to_equity`、`equity_ratio`（期末） |
| `profitability` | `gross_margin_pct`、`net_margin_pct`；`roa_pct` = 净利润 × 365 ÷ `days` ÷ 平均总资产 × 100；`roe_pct`（分母为平均所有者权益） |
| `efficiency`（存货、应收、应付） | `inventory_days` = 平均存货 ÷ 营业成本 × `days`<br>`receivable_days` = 平均（应收票据 + 应收账款）÷ 营业收入 × `days`<br>`payable_days` = 平均（应付票据 + 应付账款）÷ 营业成本 × `days` |
| `efficiency`（周期、周转） | `cash_cycle_days` = 存货天数 + 应收天数 − 应付天数<br>`asset_turnover` = 营业收入 × 365 ÷ `days` ÷ 平均总资产 |

`missing` 的原因码：

| 码 | 含义 |
| --- | --- |
| `bs_unavailable`、`pnl_unavailable` | 资产负债表或利润表读不到 |
| `masked` | 取数被遮蔽 |
| `not_found` | 行定义里没有该行，如利润表没有 `net_profit` |
| `denominator_not_positive` | 分母小于等于 0 |

```json 请求
{"logins": [{"acc": "801", "operator": "op001", "password": "…"}], "fiscal_year": 2026, "period_from": 1, "period_to": 8}
```

```json 响应
{"ok": true, "report": "ratios", "complete": true,
 "by_account": {"801": {"ok": true, "days": 243,
   "ratios": {"liquidity": {"current_ratio": 1.8, "quick_ratio": 1.2, "cash_ratio": 0.6},
              "leverage": {"debt_to_asset": 0.45, "debt_to_equity": 0.82, "equity_ratio": 0.55},
              "profitability": {"gross_margin_pct": 25.0, "net_margin_pct": 8.0, "roa_pct": 6.1, "roe_pct": 11.0},
              "efficiency": {"inventory_days": 80.5, "receivable_days": 45.0, "payable_days": 40.2, "cash_cycle_days": 85.3, "asset_turnover": 0.8}},
   "inputs": {"revenue": 100000.0, "cogs": 75000.0}, "missing": {}}},
 "warnings": []}
```

- 平均数 =（期初 + 期末）÷ 2。百分比两位小数，天数一位小数，倍数两位小数，`leverage` 四位小数。
- 同一次请求里按同一期间算资产负债表（同[资产负债表](#mgmt-bs)）和利润表（同[利润表](#mgmt-pnl)）。两部分都失败才抛错，只有一部分读不到时，依赖它的比率为 null。
- 合并数用合并资产负债表和合并利润表计算，`eliminations` 每项带 `report`（`bs`、`pnl`）。
- 整份结果按本路由自身的缓存键缓存。

**权限**：经营管理令牌；账套功能权限同[资产负债表](#mgmt-bs)和[利润表](#mgmt-pnl)。

## 运营指标 {#mgmt-ops}

一次给出所选期间的库存呆滞、生产、质量、采购与销售交付、在手订单。数据来自各账套的业务报表，不是总账口径。

```op
POST mgmt/ops
```

<!-- params -->

**输出**（`by_account[acc]` 与 `consolidated`）

| 段 | 输出 |
| --- | --- |
| `window` | 期间窗口 `date_from`、`date_to`（每个账套） |
| `inventory` | 金额与件数：`total_amount`、`idle_amount`、`idle_pct`、`total_items`、`idle_items`<br>`buckets`（库龄分段）：`from_days`、`to_days`、`items`、`amount`<br>`top_idle`（呆滞存货中金额最大的 10 个）：`inv_code`、`inv_name`、`unit`、`qty`、`age_days`、`last_in`、`last_out`、`amount`<br>`as_of`、`cost_month`、`truncated`<br>无存货核算金额权限时金额为 null、`top_idle` 按库龄排序 |
| `production` | `output`：`months`（`month`、`qty`、`docs`）、`qty`、`docs`、`truncated`；`mo`：`mo_lines`、`completed_lines`（合格入库不少于订单数量的行）、`qty`、`qualified_in`、`completion_pct`、`truncated` |
| `quality` | `incoming` 来料、`product` 产品各一份：`docs`、`pass_docs`、`fail_docs`、`undecided_docs`、`concession_docs`、`qty`、`reg_qty`、`con_qty`、`dis_qty`、`pass_pct` |
| `purchase_delivery` | `lines`、`arrived_lines`、`on_time`、`late`、`open_overdue`、`not_due`、`overdue_total`、`on_time_pct`、`as_of` |
| `sales_delivery` | `lines`、`shipped_lines`、`on_time`、`late`、`in_full_on_time`、`open_overdue`、`not_due`、`overdue_total`、`on_time_pct`、`otif_pct`、`as_of`；报表给出 `no_due_date` 时一并列出 |
| `backlog` | `lines`、`customers`、`open_amount`、`top_customers`（`customer_code`、`customer_name`、`lines`、`open_qty`、`open_amount`、`overdue_lines`、`earliest_due`）、`as_of`、`truncated` |
| `masked_fields` | 被字段权限置空的金额字段名（合并时在 `consolidated`） |

各段的来源报表与口径：

| 段 | 来源 | 取数 |
| --- | --- | --- |
| `inventory` | [库龄分析](stock.md#stock_age) | `idle_days`、每个存货一行、按金额排序，取前 2000 行。库龄按登录日期算，不受窗口影响。`truncated` 为 true 时 `top_idle` 取自被截断的前 2000 行，可能不足 10 个 |
| `production` | [产成品入库日报](production.md#production_daily)（按月、按产品）、[生产订单完工状况](production.md#mo_progress)（`open_only`，取前 2000 行） | 跨存货的数量直接相加，单位可能不同，仅供参考 |
| `quality` | [检验合格率统计](production.md#qm_pass_rate)的 `totals`，来料、产品各读一次 | |
| `purchase_delivery` | [采购到货及时率](purchase.md#arrival_otif)（`group_by=none`，计划到货日在窗口内） | |
| `sales_delivery` | [销售订单准时交付](sales.md#sales_otif)（`group_by=none`、`basis=ship`，预发货日在窗口内） | |
| `backlog` | [在手订单](sales.md#open_orders)（`basis=ship`、`group_by=customer`，前 10 个客户） | 截至登录日期，不限窗口 |

```json 请求
{"logins": [{"acc": "801", "operator": "op001", "password": "…"}], "fiscal_year": 2026, "period_from": 8, "period_to": 8,
 "sections": ["quality", "backlog"], "idle_days": 180}
```

```json 响应
{"ok": true, "report": "ops", "complete": true,
 "by_account": {"801": {"ok": true, "window": {"date_from": "2026-08-01", "date_to": "2026-08-31"},
   "quality": {"incoming": {"docs": 20, "pass_docs": 19, "fail_docs": 1, "undecided_docs": 0, "pass_pct": 95.0}, "product": null},
   "backlog": {"lines": 12, "customers": 4, "open_amount": 80000.0, "top_customers": [], "as_of": "2026-09-27", "truncated": false}}},
 "warnings": ["801 quality.product: 读取失败（no_permission）"], "cache": {"hit": false, "age_s": 0}}
```

- 百分比为百分数，两位小数。分母为 0 或金额被字段权限置空时为 null。
  - `idle_pct` = 呆滞金额 ÷ 库存金额
  - `completion_pct` = 合格入库合计 ÷ 订单数量合计
  - `pass_pct` = 合格单 ÷（合格单 + 不合格单），让步按合格，未判定单不进分母
  - `on_time_pct` = 准时 ÷ 已到货（已发货）行
  - `otif_pct` = 足量且准时 ÷ 已发货行
- 期间窗口是 `period_from` 的月初到 `period_to` 的月末。每次读取都带 `year` = `fiscal_year`，登录日期（`date`）不变，库龄和逾期按它计算。`idle_days` 为 30 到 1095，缺省 180。
- 一次请求每个账套最多 8 次读取（`production`、`quality` 各两次）。账套较多或调用方超时时间较短时，可用 `sections` 指定要查询的指标，减少读取次数。
- 完整结果缓存 60 秒，不完整的不缓存。权限变更还受桥的 `permCacheSeconds` 影响：桥仍按旧权限时生成的结果可再缓存 60 秒。
- 失败：
  - 一段读取失败时该账套的这一段为 null，`warnings` 记 `<账套> <段>: 原因（错误码）`。
  - `production`、`quality` 由两次读取组成，其中一次失败只缺那一部分（`mo`、`output`、`incoming`、`product` 为 null，提醒写 `<账套> <段>.<部分>: …`）。
  - 账套至少一段成功即视为成功；所有段均失败时按失败账套处理（`complete` 为 false、不合并）。
- 合并：
  - 各段的计数、数量、金额按账套相加，百分比按相加后的分子分母重算，库龄分段按相同的 `from_days`、`to_days` 相加。
  - `top_idle`、`top_customers` 并列各账套的行（带 `acc`）后重新取前 10。
  - 不做公司间抵销，`notes` 说明。
  - 有账套缺某一段时，合并数不含该段（对应键为 null，`warnings` 说明）。
  - 入库单张数按存货分别计，仅供参考。

**权限**：经营管理令牌；每段按所读报表自身的功能权限和数据权限过滤（`stock_age` 的金额另须存货核算金额权限），无须总账权限。

## 行定义配置 {#line-definitions}

未设置环境变量时使用内置的 2007 年企业会计准则一级科目前缀。科目表与此不同的账套须在站点文件中自定义；文件上限 64 KiB，UTF-8，格式或内容无效时 API 服务启动失败，修改后须重启 API。

### 利润表行定义 {#pnl-lines}

环境变量 `U8CO_MGMT_LINES_FILE` 用于 `/v1/co/mgmt/pnl`。内置通用定义如下：

| `id` | 行 | 科目前缀 | 方向 |
| --- | --- | --- | --- |
| `revenue` | 营业收入 | 6001、6051 | 收入（贷减借） |
| `cogs` | 营业成本 | 6401、6402 | 费用（借减贷） |
| `tax` | 税金及附加 | 6403 | 费用 |
| `selling` | 销售费用 | 6601 | 费用 |
| `admin` | 管理费用 | 6602 | 费用 |
| `finance` | 财务费用 | 6603 | 费用 |
| `impairment` | 资产减值损失 | 6701、6702 | 费用 |
| `fair_value` | 公允价值变动收益 | 6101 | 收入 |
| `invest` | 投资收益 | 6111 | 收入 |
| `other_gain` | 其他收益 | 6117、6115 | 收入 |
| `nonop_in` | 营业外收入 | 6301 | 收入 |
| `nonop_out` | 营业外支出 | 6711 | 费用 |
| `income_tax` | 所得税费用 | 6801 | 费用 |

派生行按下列公式计算：

| `id` | 行 | 公式 |
| --- | --- | --- |
| `gross_profit` | 毛利 | 营业收入 − 营业成本 |
| `operating_profit` | 营业利润 | 毛利 + 公允价值变动收益 + 投资收益 + 其他收益 − 税金及附加 − 销售费用 − 管理费用 − 财务费用 − 资产减值损失 |
| `total_profit` | 利润总额 | 营业利润 + 营业外收入 − 营业外支出 |
| `net_profit` | 净利润 | 利润总额 − 所得税费用 |

自定义文件示例（如在 6602 下级自设研发费用、财务费用，或使用小企业会计准则的 5 字头科目）：

```json
{
  "version": 1,
  "lines": [
    { "id": "revenue", "name": "营业收入", "codes": { "*": ["6001", "6051"] }, "sign": "income" },
    { "id": "cogs", "name": "营业成本", "codes": { "*": ["6401", "6402"] }, "sign": "expense" },
    { "id": "rd", "name": "研发费用", "codes": { "*": ["660201"], "803": ["66029001"] }, "sign": "expense" },
    { "id": "finance", "name": "财务费用", "codes": { "*": ["660202"] }, "sign": "expense" }
  ],
  "derived": [
    { "id": "gross_profit", "name": "毛利", "plus": ["revenue"], "minus": ["cogs"] },
    { "id": "net_profit", "name": "净利润", "plus": ["gross_profit"], "minus": ["rd", "finance"] }
  ]
}
```

顶层仅接受 `version`（`1`）、`lines`、`derived`（必填）和可选的 `first_level`。`lines` 含 1 到 60 项，每项为 `{id, name, codes, sign}`：

| 字段 | 规则 |
| --- | --- |
| `id` | `[a-z][a-z0-9_]`（最多 40 个字符），不可重复；须含 `revenue` 与 `cogs` |
| `name` | 1 到 40 个字符 |
| `sign` | `income`（贷减借）或 `expense`（借减贷） |
| `codes` | 键为 `"*"`（缺省）或三位账套号，值为科目前缀（1 到 20 位数字）列表；指定账套的列表整体替换 `"*"` |

- 科目按前缀匹配（`6001` 匹配 `600101`）；同一科目命中多行时每行均计入。未命中任何行的损益科目列于 `unmapped`。
- `derived` 含 0 到 60 项 `{id, name, plus, minus}`，`plus` 非空，仅可引用前面已定义的行，按顺序计算。毛利率、净利率依赖 `gross_profit`、`net_profit`，缺少时为 null。
- `first_level` 为一级科目编码长度（1 到 10 的整数，缺省 4）。`first_level` 为 4 且所有前缀不超过 4 位时按一级科目（`prefix4`）取数，否则按末级科目（`leaf`）取数。

### 资产负债表行定义 {#bs-line-defs}

环境变量 `U8CO_MGMT_BS_LINES_FILE` 用于 `/v1/co/mgmt/bs` 与 `mgmt/ratios`。内置通用定义如下（资产类借减贷，负债与所有者权益类贷减借）：

**流动资产 `current_asset`**

| `id` | 行 | 科目前缀 |
| --- | --- | --- |
| `cash` | 货币资金 | 1001、1002、1012 |
| `trading_assets` | 交易性金融资产 | 1101 |
| `notes_receivable` | 应收票据 | 1121 |
| `accounts_receivable` | 应收账款 | 1122、1231 |
| `prepayments` | 预付款项 | 1123 |
| `other_receivables` | 其他应收款 | 1221、1131、1132 |
| `inventory` | 存货 | 1401–1408、1411、1421、1471、5001、5101、5201、5401、5402、5403 |
| `other_current_assets` | 其他流动资产 | 1901 |

**非流动资产 `noncurrent_asset`**

| `id` | 行 | 科目前缀 |
| --- | --- | --- |
| `held_to_maturity` | 持有至到期投资 | 1501、1502 |
| `available_for_sale` | 可供出售金融资产 | 1503 |
| `long_term_receivables` | 长期应收款 | 1531、1532 |
| `long_term_equity_investment` | 长期股权投资 | 1511、1512 |
| `investment_property` | 投资性房地产 | 1521 |
| `fixed_assets` | 固定资产 | 1601、1602、1603、1606 |
| `construction_in_progress` | 在建工程 | 1604、1605 |
| `biological_assets` | 生产性生物资产 | 1621、1622 |
| `intangible_assets` | 无形资产 | 1701、1702、1703 |
| `development` | 开发支出 | 5301 |
| `goodwill` | 商誉 | 1711 |
| `long_term_prepaid` | 长期待摊费用 | 1801 |
| `deferred_tax_assets` | 递延所得税资产 | 1811 |

**流动负债 `current_liability`**

| `id` | 行 | 科目前缀 |
| --- | --- | --- |
| `short_term_loans` | 短期借款 | 2001 |
| `trading_liabilities` | 交易性金融负债 | 2101 |
| `notes_payable` | 应付票据 | 2201 |
| `accounts_payable` | 应付账款 | 2202 |
| `advances_from_customers` | 预收款项 | 2203 |
| `payroll_payable` | 应付职工薪酬 | 2211 |
| `taxes_payable` | 应交税费 | 2221 |
| `other_payables` | 其他应付款 | 2241、2231、2232 |

**非流动负债 `noncurrent_liability`**

| `id` | 行 | 科目前缀 |
| --- | --- | --- |
| `long_term_loans` | 长期借款 | 2501 |
| `bonds_payable` | 应付债券 | 2502 |
| `long_term_payables` | 长期应付款 | 2701、2702、2711 |
| `provisions` | 预计负债 | 2801 |
| `deferred_income` | 递延收益 | 2401 |
| `deferred_tax_liabilities` | 递延所得税负债 | 2901 |

**所有者权益 `equity`**

| `id` | 行 | 科目前缀 |
| --- | --- | --- |
| `paid_in_capital` | 实收资本（或股本） | 4001 |
| `capital_reserve` | 资本公积 | 4002 |
| `treasury_stock` | 库存股（贷减借，通常为负数） | 4201 |
| `surplus_reserve` | 盈余公积 | 4101、4102 |
| `retained` | 未分配利润 | 4103、4104、6 |

自定义文件整体替换内置定义，须写全所有行（下例仅示意格式）：

```json
{
  "version": 1,
  "lines": [
    { "id": "cash", "name": "货币资金", "group": "current_asset", "codes": { "*": ["1001", "1002", "1012"], "801": ["100201"] }, "sign": "debit" },
    { "id": "accounts_receivable", "name": "应收账款", "group": "current_asset", "codes": { "*": ["1122", "1231"] }, "sign": "debit" },
    { "id": "accounts_payable", "name": "应付账款", "group": "current_liability", "codes": { "*": ["2202"] }, "sign": "credit" },
    { "id": "retained", "name": "未分配利润", "group": "equity", "codes": { "*": ["4103", "4104", "6"] }, "sign": "credit" }
  ]
}
```

顶层仅接受 `version`（`1`）、`lines`（必填）和可选的 `first_level`、`unclassified`。`lines` 含 1 到 80 项，每项为 `{id, name, group, codes, sign}`：

| 字段 | 规则 |
| --- | --- |
| `id` | `[a-z][a-z0-9_]`（最多 40 个字符），不可重复，不可使用合计行或未归类行的 `id` |
| `group` | 上表五类之一 |
| `sign` | 资产类为 `debit`，负债与所有者权益类为 `credit`，须与 `group` 一致 |
| `codes` | 规则同利润表行定义；同一账套（含 `"*"`）内不同行的前缀不可互为前缀 |

- 保留的合计行 `id`：`current_assets`、`noncurrent_assets`、`total_assets`、`current_liabilities`、`noncurrent_liabilities`、`total_liabilities`、`total_equity`、`total_liabilities_equity`。未归类行 `id`：`unclassified_assets`、`unclassified_liabilities`、`unclassified_equity`。
- 必须包含的行（无对应科目时前缀写 `[]`）：流动资产 `cash`、`notes_receivable`、`accounts_receivable`、`prepayments`、`other_receivables`、`inventory`；流动负债 `notes_payable`、`accounts_payable`、`advances_from_customers`；所有者权益 `retained`。
- `unclassified` 键为科目编码首位（一位数字），值为 `asset`、`liability`、`equity` 或 `common`。缺省为 `{"1": "asset", "2": "liability", "3": "common", "4": "equity", "5": "asset"}`；配置后整体替换缺省值，未列出的首位不归类。
- 合计行按 `group` 相加，不在文件中配置。某账套的前缀均不超过 `first_level` 时仅读取一级科目，否则读取末级科目。

<details markdown="1"><summary>U8 实现</summary>

桥的 `reports/mgmt/*` 是单账套聚合报表，只查数据库（读线程池），不翻页。它们不是 API 路由，没有操作卡，只供直接调用桥的客户端使用。

API 的 `/v1/co/mgmt/*` 按账套调桥，参数与下表不同（如 `mgmt/pnl` 不收 `detail`，取数粒度由利润表行定义决定）。

公共参数与登录：

- `fiscal_year` 2000 到 2099，缺省登录年度。
- 登录子系统：`pnl`、`meta`、`cash_stock` 为 `GL`（`cash_stock` 的 `sections` 只有 `production` 时为 `ST`），`sales` 为 `SA`，`arap_terms` 按 `side` 为 `AR` / `AP`。
- 科目前缀参数每项只含字母、数字、`.`、`-`，最多 10 项。

| 桥报表 | 参数 | 内容 |
| --- | --- | --- |
| `mgmt/pnl` | `period_from`、`period_to`（必填）、`include_unposted`（缺省 `false`）、`detail`（`prefix4` 按科目前 4 位，缺省；`leaf` 按末级科目）、`dims`（`dept`、`item` 的子集）、`pl_accounts`（损益科目前缀，缺省 `["6"]`）、`profit_account`（本年利润，缺省 `4103`） | 损益科目按期间（× 科目 × 部门 / 项目）的借、贷发生额，`net_income` = 贷 − 借，`normal` 是科目的余额方向，`posted` 表示该组全部已记账。另给每期的总账结账状态、未记账凭证张数、是否已做期间损益结转。超过 2 万行 400 |
| `mgmt/meta` | 只有 `fiscal_year` | 各模块（GL、SA、PU、ST、IA、AR、AP、FA）是否启用和启用日期；1 到 12 期各模块的结账状态、未记账凭证张数、是否已结转损益；数据水位 `watermarks`；登录操作员的权限指纹 `perm_fingerprint` |
| `mgmt/sales` | `period_from`、`period_to`（必填）<br>`group_by`：`period`、`customer`、`inventory`、`inventory_class`、`person`、`department` 的子集，缺省 `["customer"]`，`[]` 只出合计<br>`top`（1 到 500，缺省 200）、`include_unverified`<br>`class_grade`（1 到 9）、`inv_class`（1 到 60 个字符）<br>`ic_customers`（客户编码，最多 200 个，各 1 到 60 个字符，不含控制字符） | 收入、成本、毛利、毛利率按分组；按收入降序取前 `top` 组，其余并成 `others`，另有 `totals`。未启用销售管理时明细为空、`sa_enabled: false`。超过 2 万组 400 |
| `mgmt/arap_terms` | `side`（`ar` / `ap`）、`as_of`（缺省登录日期）、`accounts`（缺省应收 `1122`、应付 `2202`）、`buckets`（缺省 `[30,60,90,180]`）、`default_credit_days`、`top`（缺省 200） | 每个往来单位一行，按余额绝对值降序取前 `top`，其余并成 `others`：<br>余额、预收（付）、逾期、到期日账龄各段、未结票据；<br>近 12 个月单据张数和金额、已付和未付、信用期分布；<br>回款（付款）天数的金额加权平均和中位数；<br>`max_overdue_days`、`oldest_overdue_date` |
| `mgmt/cash_stock` | `period`（必填）<br>`cash_accounts`（缺省 `1001`、`1002`、`1012`）、`notes_accounts`（缺省 `1121`）<br>`top`（缺省 200）、`purchase_source`（`auto` 缺省、`invoice`、`receipt`）<br>`include_unverified`、`class_grade`、`inv_class`<br>`sections`：`cash`、`notes`、`inventory`、`production`、`purchases` 的不重复子集，1 到 5 项，缺省五段全要 | 货币资金和应收票据科目的期末余额（末级科目，已记账）；未结应收票据（查询时点）；存货结存（存货核算汇总）；产成品入库按存货排行；采购按供应商排行。<br>只算 `sections` 里的段，请求带了 `sections` 时响应回显。只要 `production` 时不出 `closed` |

口径：

- 利润表：发生额取凭证（`GL_accvouch`），排除整张期间损益结转凭证（`coutsign` 为「期间损益」，或凭证里有本年利润科目、其余分录全是 `code.cclass`「损益」类科目）。作废凭证不计。`prefix4` 假定一级科目为 4 位编码。
- 销售：
  - 收入取销售发票（非期初，发票日期在期间内），缺省只计已复核（`cChecker`；`cVerifier` 是应收审核人），本币不含税 `iNatMoney`、含税 `iNatSum`。
  - 成本取存货核算明细中 `bSale=1`、出库方向的行，金额 `iAOutPrice`（入库方向的成本调整不计入）。明细上没有业务员、部门时取销售出库单表头的。
- 期间：销售和资金存货按 U8 会计期间（`UFSYSTEM..UA_Period`）定起止日期，读不到系统库或期间不连续时按自然月。`period_source` 为 `u8` 或 `calendar`，读不到时另有提醒。
- 往来：
  - 账龄按到期日（单据日期 + 信用天数，没有时用 `default_credit_days`）。首次回款日期按核销（`9P`）登记日期，只看原始单据行、金额为正的单据。
  - 未结票据：`AP_Note` 余额 `iRAmount` 不为 0（结算、贴现、背书、退回会减到 0）、签发日期不晚于 `as_of`，按当前状态。往来单位取 `cDwCode`，为空时取 `cEndorser`。
  - `max_overdue_days` 的 `oldest_overdue_date` 与账龄起算日相同，只看核销后净余额大于 0 的原单，按往来单位、原单类型、原单号分开合计。
- 资金存货：未结票据按本币余额 `iRAmount_Local` 不为 0、查询时点的数，不是期末数。产成品、采购缺省只计已审核（发票口径不论是否复核）。
- 分类级次：取 `InventoryClass.iInvCGrade` 等于 `class_grade`、编码是存货分类编码前缀的那一行。
- 存货分类：存货到分类的对应每次只算一次，再按存货编码连到明细。
- `ic_totals`：API 将关联方客户编码（最多 200 个）放入桥请求的 `ic_customers`，桥另做一次只含这些客户、不分组的汇总（同样应用数据权限）。`ic_totals` 只在传了 `ic_customers` 时返回。
- 桥版本不支持 `ic_customers`（400「含未知字段」）或个数超过桥的上限时，API 对该账套移除该参数后重试一次，`ic_totals` 为 null，`warnings` 提示桥版本过旧。
- 桥版本不支持 `sections`（400 含未知字段）时，API 对该账套移除 `sections` 重试一次、再筛出所需段，并在 `warnings` 提示。此时桥按总账规则放行，没有总账权限的操作员仍是 403。

权限规则键（`PermRegistry`）：

- `cash_stock` 按请求体的 `sections` 选规则：`report:mgmt/cash_stock#production` 或 `report:mgmt/cash_stock`。
- 只要 `production` 时用产成品入库单的查询权限（`ASM0301`，同 `vouchers/search` 查 `product_in` 用的权限）。请求里有任何别的段一律走总账权限。`sections` 不合法回 400。
- 产量段的数据权限对象与 `voucher:product_in` 相同，存货按表体行逐行过滤（比单据级「有一行放行即保留」更严）。
- `sales`、`arap_terms` 不要求总账权限。总账权限只用于 `pnl`、`meta`、`cash_stock`（含 `cash`、`notes`、`inventory`、`purchases` 段）。

API 层：

- `mgmt/ops`：各账套并行，每个账套的各段依次读取，只查数据库。没有数据水位，缓存键为路由、调用方、各账套登录（含口令）的 HMAC 和全部参数，响应的 `cache` 给出 `hit`、`age_s`。
- 缓存：进程内，最多 256 项。
  - 键：路由、调用方（「信任项:客户端:sub」）、各账套「账套、操作员、口令、年度、日期」的 HMAC（进程内随机密钥）、全部参数和各账套 `mgmt/meta` 的数据水位。
  - meta 每次都读；水位含登录操作员的权限指纹 `perm_fingerprint`，指纹变化即换键。
- `mgmt/arap` 的 `as_of` 缺省为 `period_to` 的自然月末，晚于今天时取今天，按 `U8CO_TIMEZONE`。
  - 净额：未核销的收款（付款）按先进先出冲抵该单位最早的账龄段，得到 `aging_net`、`overdue_net`（`aging`、`overdue` 不变）。
  - DSO / DPO 的天数按往来报表的统计窗口，缺省 365，合并时取最后一个账套的窗口。

- 利润表比率：毛利率、净利率；存货周转、偿债和杠杆比率见 `mgmt/ratios`。
- 审计：每个请求一行，`mgmt` 字段记 `report`、`fiscal_year`、`periods`、`consolidate`、`cache_hit`。

</details>
