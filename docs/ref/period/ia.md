---
title: 存货核算
summary: 存货核算的记账、期末处理、制单、取消制单和暂估成本录入。
---

存货核算月末流程为「正常单据记账 → 期末处理 → 月末结账」，取消时反向。本页的记账和期末处理做前两步，月末结账见 [月末结账](close.md#ia)。制单把已记账的出入库单据生成总账凭证，暂估成本录入在记账之前给采购入库单行录暂估价。

本页接口默认关闭，开启后只对测试账套开放，正式账套请在 U8 客户端操作，见 [写入开关](../../guide/writes.md#enable-writes)。账套不在测试账套名单时 403 `test_account_only`，消息注明对应操作（记账和期末处理、制单、取消制单、暂估成本录入）只对测试账套开放。字段校验（400）在开关检查之前。

请求里的 `fiscal_year`（4 位会计年度）与公共字段 `year`（账套库年度）无关。

## 通用规则 {#rules}

登录子系统 IA。功能权限（账套主管放行），缺少时 403 `no_permission`：

| 操作 | 功能 id |
| --- | --- |
| 正常单据记账 | `IA2004` |
| 恢复记账 | `IA2005` |
| 期末处理、取消期末处理 | `IA2006` |
| 制单 | `IASCPZ`（生成凭证） |
| 取消制单 | `IACXPZ`（凭证查询） |
| 暂估成本录入 | `IA0020` |

记账和期末处理的错误与时间：

| 情况 | 结果 |
| --- | --- |
| U8 存储过程拒绝 | 409 `u8_rejected`「U8 拒绝：<U8 原文>」 |
| 脚本超过 `iaCommandSeconds`（桥 `config.json`，缺省 900 秒；一次请求中的几段脚本共用这个期限） | 503 `ia_timeout`「存货核算处理超时，已回滚；可稍后重试，或调大 iaCommandSeconds」。事务已回滚，未写入，带 `Retry-After`（60 秒） |
| 脚本中其他 SQL 错误 | 500 `internal`（细节只进审计），事务回滚 |
| 提交后在新连接上回读该月明细账行数和结账标志，读不出或对不上 | 504 `outcome_unknown`「…请先在 U8 里核对该月的记账和期末处理」。已提交，先核对，不要直接重投 |
| 其他写请求排不上队 | 503 `busy_timeout`（未执行，可稍后重试） |

记账与期末处理执行时间随该月单据量增长，大账套可达数分钟，期间同一桥上的其他写请求排不上队。

## 支持范围 {#scope}

执行前检查五项账套选项：

| 选项 | 复现脚本口径 |
| --- | --- |
| 存货核算方式 | 按仓库核算 |
| 每个仓库的计价方式 | 全月平均法 |
| 暂估方式 | 单到回冲 |
| 销售成本核算方式 | 发出商品或销售出库单 |
| 「出库成本按绝对值算法」 | 未打开 |

- **符合上述五项的账套**：前向（`ia/post` `post`、`ia/period_end` `run`、`periods/close` `ia` `close`）与反向（`unpost`、`cancel`、`reopen`）均走实测核对的复现脚本（`sql/ia/*.sql`），单事务可回滚（预演为 `rollback` 模式）；本月有直接供应的材料出库时记账脚本 409 回滚。
- **不在上述五项内的账套**（实测开放：移动平均法、先进先出法、月初回冲、出库成本按绝对值算法 `bAbsOutCost`；核算方式须为「按仓库核算」且各仓库计价方式非空，销售成本核算方式须为「发出商品」或「销售出库单」；「按存货核算」及其他尚未实测的核算方式、暂估方式、销售成本方式或计价方式 409 拒绝「…（该方式尚未实测）」，存在未设置计价方式的仓库时调用前 409 拒绝）：
  - **前向路径放开**（`ia/post` `action=post`、`ia/period_end` `action=run`、`periods/close` `module=ia action=close`）：由桥调用 U8 自己的存货核算组件执行（`ia/post` 调 `U8IAAutoAcc.clsCostCalculate`，选单与复现脚本同源经 U8 视图 `V_IA_rdrecords*` / `justinvouchsIA870` / `SaleBillVouchsIA870` 与 `IA_*_UnAccountVouch`，实测支持暂估 `01`、`08`、`09`、`10`、`11`、`20`、`21`、`32` 及 `发出商品` 模式下的 `26`/`27`，本月含已结算 `01` 行时 409 拒绝「…（该方式尚未实测）」，含直接供应材料出库时 409 拒绝同复现脚本；`ia/period_end` 一律调 `U8IARollup.clsCostCalculate`，绝不代为记账且在调用前只读预检未审核单据；`periods/close` 调 `U8IARPASrv.clsProductFacade`），先进先出法原生写计价辅助表 `IA_ValuationAss`。组件自行提交事务，幂等台账在调用组件前先写 `claimed`、成功后记 `nonatomic`（常规五项设置仍随桥事务原子记 `executed`）；`ia/post` 与 `ia/period_end` 预演仅做只读预检并停在调用前（零写入），`periods/close` 预演为事务回滚，不调用组件，三者均返回 `mode: "validate"`（`meta.dry_run_routes_notes` 另作说明）。
  - **反向路径维持拒绝**（`unpost`、`cancel`、`reopen`）：U8 没有可无界面调用的恢复/取消组件，返回 409「…接口暂不支持；U8 没有可调用组件，请在 U8 客户端操作」。
  - `on_uncosted` 仍生效：调用 U8 组件前预检无成本来源的存货（避免 U8 静默按 `0.0000` 记账），`refuse` 拒绝 409 并带 `detail.uncosted`，`skip` 将含这些存货的单据排除出暂存表 `IA_AutoAccountVouch`。
  - **共享表与错误安全**：调用组件前校验 `IA_AutoAccountVouch` 与 `ca_tmpresult2` 为空（已有未完成记录时 409 拒绝、不删除他人行）；`U8IAAutoAcc` 开启 `bCheckMutex=true`；`ca_tmpresult2` 无主键/自增/会话列，调用后按整表清空（`DELETE FROM ca_tmpresult2`，与调用期间并发在 U8 客户端执行存货核算的用户存在残余竞态）；`ErrLevel <= 1` 映射为固定安全中文 409（原文只进桥审计日志；若正式调用期间 U8 已自行提交，409 附带 `detail.counts` 回读计数），`ErrLevel > 1` 以安全文案返回在 `warnings`。

## 记账与恢复记账 {#post}

把该月已审核、未记账的出入库单据记入存货明细账并更新汇总表，或整月恢复记账。

```op
POST ia/post
action: post, unpost
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "fiscal_year": 2026, "period": 9, "action": "post", "on_uncosted": "refuse"}
```

```json 响应
{"ok": true, "action": "post", "fiscal_year": 2026, "period": 9, "counts": {"subsidiary_month": 1280, "summary_month": 312, "summary_iPeriod1": 0}}
```

- `action` 取其他值 400（`field` 为 `action`）。记账人为登录操作员的 U8 用户名，记账日期为该月最后一天。
- `counts` 是脚本最后一步的诊断计数，只作核对参考，不要依赖固定的键集合。例如 `area`（本次记账的单据行数，含出入库调整单行）、`just_posted`（出入库调整单表体上带该记账人的行数）、`restore_rows`（本次恢复的行数）、`subsidiary_month`（该月明细账行数）、`summary_month`（该月汇总表行数）、`summary_iPeriod1`（已期末处理的汇总行数）。
- 预演：符合上述五项的常规设置走 `rollback` 模式（整段脚本在事务里执行，读出诊断计数后回滚，计数在 `detail.counts`）；其余已实测设置的前向 `ia/post` 预演停在调用 `U8IAAutoAcc` 之前，仅做只读预检（账套选项范围与仓库计价方式非空、已结算 `01` 拦截、直接供应拦截、期间状态、无成本存货预检、`IA_AutoAccountVouch` 与 `ca_tmpresult2` 为空），返回 `mode: "validate"`，零写入。前向 `ia/period_end` 预演同样仅做只读预检（含未审核单据预检）并停在 `U8IARollup` 之前（`mode: "validate"`，零写入）。两种行为已在 `meta.dry_run_routes_notes` 说明。
- 没有可记账的单据（记账）或没有已记账单据（恢复）时照常 200，`counts.area`（恢复为 `counts.restore_rows`）为 0，响应带中文 `message`。

### 记账（post） {#post-run}

记入：采购入库、其他入库、其他出库、产成品入库、材料出库、销售出库（审核日期在本月；未审核的不记），和未记账的出入库调整单（入库调整 20、出库调整 21，单据日期在本月，调整单没有审核环节）。在单据行上写记账人。销售成本按发出商品时，销售出库按发出商品记，已复核的销售发票同批记账。

有单价的入库按单据金额记；有 U8 无法确定成本的存货（U8 界面会要求手工输入单价）时按 `on_uncosted`（只和 `post` 一起用）：

| 取值 | 行为 |
| --- | --- |
| `refuse`（缺省） | 整笔不记，409 `state_mismatch`「有存货 U8 无法确定成本…」。`detail.uncosted` 列出这些存货（最多 20 项，`{wh, inv, batch}`），`detail.uncosted_total` 是总数。可在 U8 界面记账时手工输入单价，或改用 `skip` |
| `skip` | 这些存货（按仓库、存货、自由项、批号整键）不记账，同 U8 界面取消勾选；其余照常记账。未记的单据保持未记账，下次记账再处理 |

拒绝，409 `state_mismatch`：存货核算未启用；该月早于存货核算启用月份；该月存货核算已结账；本月有直接供应的材料出库（「接口暂不支持」，事务回滚）；`on_uncosted` 为 `refuse` 且有无法确定成本的存货。

### 恢复记账（unpost） {#unpost}

整月恢复，同 U8「恢复记账」：删除该月明细账中各类出入库单据（含发出商品、销售发票、出入库调整单）的记账行，回退汇总表，清除单据行上的记账人。

调整单的处理：

| 调整单 | 恢复后 |
| --- | --- |
| 记账时系统自动生成的出入库调整单（记账的同一批里生成、已带记账人） | 整张删除，下次记账会再生成 |
| 手工录入的调整单 | 保留，只清记账人，恢复后回到未记账 |
| 成本管理生成的「在产成本调整」 | 留在记账状态（只有成本管理能重新生成），不恢复 |

拒绝，409 `state_mismatch`：

| 情况 | 说明 |
| --- | --- |
| 该月已做期末处理 | 先取消期末处理 |
| 本月有已制单的记账行 | 先 [取消制单](#voucher-delete)；U8 的恢复记账清单不列已制单的行 |
| 发出商品的销售出库还有不在本次恢复范围内的销售发票（例如下月的发票） | 须先恢复这些发票的记账 |

## 期末处理 {#period-end}

按全月平均法计算各结存键的出库单价并给本月出库单据定成本，或取消期末处理。

```op
POST ia/period_end
action: run, cancel
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "fiscal_year": 2026, "period": 9, "action": "run"}
```

```json 响应
{"ok": true, "action": "run", "fiscal_year": 2026, "period": 9, "counts": {"subsidiary_month": 1280, "summary_month": 312, "summary_iPeriod1": 312}}
```

- `action`：`run` 期末处理，`cancel` 取消期末处理；其他值 400（`field` 为 `action`）。
- `run` 同 U8 存货核算「期末处理」：按 U8 的规则生成出库调整，把该月汇总表标记为已期末处理。
- `cancel` 删除期末处理生成的出库调整（明细账行、调整单行和没有行的表头），清除期末处理定下的出库成本，汇总表改回未期末处理。手工录入的、记账时生成的出库调整不动。
- 预演：符合上述五项的常规设置走 `rollback` 模式；其余已实测设置的前向 `run` 仅做只读预检（检查账套选项范围与仓库计价方式非空、无已结算 `01` 行、期间状态、无已审核未记账单据、无未审核单据、本月有数据与 `ca_tmpresult2` 为空）后停在 `U8IARollup` 之前，返回 `mode: "validate"`（零写入）。`counts` 同 [记账](#post)。

拒绝，409 `state_mismatch`：

| 操作 | 情况 |
| --- | --- |
| `run` | 该月存货核算已结账；非五项设置下本月仍有已审核未记账单据行（50043，先 [记账](#post)，绝不代为记账）；非五项设置且选项要求审核后记账时存在未审核未记账出入库单据（50044，调用 `U8IARollup` 与写幂等 `claimed` 前 409 拦截）；该月还没有记账数据（先 [记账](#post)）；五项设置下本月还有未记账的手工出入库调整单（单据日期在本月；系统生成的不算） |
| `cancel` | 该月存货核算已结账（先 [取消结账](close.md#close)） |

## 制单 {#voucher}

把已记账、未制单的出入库单据生成总账凭证，同 U8「存货核算 → 财务核算 → 生成凭证」。

```op
POST ia/voucher
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "ids": [{"type": "09", "id": 1001}], "merge": "per_bill", "voucher_date": "2026-09-30"}
```

```json 响应
{"ok": true, "acc": "801", "merge": "per_bill", "voucher_date": "2026-09-30", "sign": "转", "count": 1,
 "vouchers": [{"pz_id": "2026IA0000000000001", "making_system": "IA", "year": 2026, "period": 9, "sign": "转", "no": 31,
   "num": "转-0031", "date": "2026-09-30", "bills": [{"type": "09", "id": 1001, "code": "0000000123", "rows": 2}],
   "lines": [{"entry": 1, "account": "6601", "digest": "其他出库单", "debit": 800.0, "credit": 0.0, "dept": null, "person": null,
     "customer": null, "supplier": null, "item_class": null, "item": null, "bill_code": "0000000123"}]}],
 "skipped": [], "pending": []}
```

- 选单：`ids` 或 `month` 二选一（见下表）。凭证未审核、未记账。
- `dry_run` 是 `validate` 模式：拼好分录、取到外部业务号后停在凭证导入之前，计划在 `detail.vouchers`。
- 逐张制单时每张凭证依次保存、回写、提交。第 2 张起失败时前面的保留：失败结果明确（如 409）时返回原状态码和错误码，结果不明时 504 `outcome_unknown`。两种都在消息里列出已完成的凭证，`error.detail.done` 是已完成的凭证（`pz_id`、`year`、`period`、`sign`、`no`、`bills`），`error.detail.pending` 是还没制单的单据（`[{type, id}]`）。核对后只重发 `pending` 里的。
- 凭证已保存但回写或回读结果不明是 504：先按外部业务号在总账里核对，不要直接重试。
- U8 拒绝保存凭证 409 `u8_rejected`。

参数补充：

| 参数 | 说明 |
| --- | --- |
| `ids` | 按单据选：`[{type, id}]`，`type` 是存货核算单据类型，`id` 是来源单据表头主键（出入库单取单据表头 ID；红字回冲 24、蓝字回冲 30 取原采购入库单的表头 ID；出入库调整单 20 / 21 取调整单表头 ID）。不重复；`merge=per_bill` 最多 10 项，`all` 最多 100 项。单据部分行已制单时只制其余的行，全部已制单才 409。成对业务（见下）只给一边即可 |
| `month` | 按月份选：登录年度该月已记账、未制单的单据。`merge=per_bill` 一次只做前 10 张（成对业务的两边算一张）合格的，其余在响应的 `pending`（再调用一次即可）；`all` 超过 100 张 409 |
| `merge` | `per_bill`（缺省）一张单据一张凭证；`all` 全部单据一张凭证 |
| `sign` | 省略取账套最近一张存货核算凭证的类别，没有时「转」。类别不存在或是调整期类别 409。省略时入队前锁的是常见类别（转、记、收、付），缺省类别不在其中 409，用其他类别时请明确给 `sign` |
| `digest` | 省略按 U8：每行取单据备注，没有备注取单据类型名（如「材料出库单」；成对业务是业务单据名「调拨单」「形态转换单」「组装单」「拆卸单」），合并的行取最大的一个 |
| `voucher_date` | 省略取登录日期。须在登录年度内、总账该期间未结账、不早于所选单据的记账月份，并受制单序时控制 |

支持的单据类型（不在表里的 409「该单据类型暂不支持制单」）：

| 类型 | 单据 | 存货方 | 对方科目 |
| --- | --- | --- | --- |
| `01` | 采购入库单 | 借 | 「对方科目」的对方科目；暂估记账的取暂估科目 |
| `08` | 其他入库单 | 借 | 对方科目 |
| `09` | 其他出库单 | 贷 | 对方科目 |
| `10` | 产成品入库单 | 借 | 对方科目 |
| `11` | 材料出库单 | 贷 | 对方科目 |
| `20` | 入库调整单 | 借 | 对方科目 |
| `21` | 出库调整单 | 贷 | 对方科目 |
| `24` | 红字回冲单（来源是采购入库单的；VMI 等其他来源 409） | 借（负数） | 暂估科目 |
| `30` | 蓝字回冲单（同上） | 借 | 对方科目 |
| `32` | 销售出库单（销售成本按销售出库单核算） | 贷 | 对方科目 |
| `3201` | 销售出库单（销售成本按发出商品核算） | 贷 | 「存货科目」的发出商品科目 |

成对业务：调拨、形态转换、组装、拆卸的其他入库单 08 与其他出库单 09，按业务单号成对制单（同 U8）。

| 规则 | 说明 |
| --- | --- |
| 制单单元 | 业务单据：只选了一边时另一边一起制单、一起跳过、一起回写表头 |
| 分录 | 只有存货科目（08 借、09 贷），没有对方科目，分录都不可改科目 |
| 金额 | 两边金额不等（入库金额 − 出库金额 + 借方差异 − 贷方差异 合计不为 0，U8 另拼一行差额分录）409 |
| 合并制单 | `merge=all` 时与其他单据照常按方向、科目合并 |
| 按月份选 | 补进来的另一边记在别的月份、且该月存货核算已结账或晚于制单日期的，整个单元跳过（原因在 `skipped`）；按单据选时 409。`pending` 里成对业务只列一边，重发时另一边自动补齐 |

分录规则：

| 项 | 规则 |
| --- | --- |
| 金额 | 存货明细账的记账金额，红字是负数、方向不变；数量只写在有计量单位的科目上 |
| 存货科目 | 取「存货科目」设置（会计年度）。行上填了的键都要一致（存货相等、存货分类按编码前缀、仓库相等），优先级：按存货的行、按存货分类的行（分类长的优先）、按仓库的行、全空的行。匹配到既按存货分类又按仓库的行 409（U8 的先后未能核对） |
| 对方科目 | 取「对方科目」设置。填了的键都要一致（收发类别、存货、存货分类前缀、部门、项目大类、项目；收发类别、部门在明细行上为空时取单据表头），取 U8 的最后一行（逐键：填了的优先，分类长的优先） |
| 缺科目 | 科目没有设置 409，消息点名单据、存货和哪一方；多行同样匹配、科目不同 409，不去猜 |
| 合并与排序 | 同方向、同科目、同辅助项的行合并（同 U8 的 Group By：科目核算个人、客户或供应商时另按业务员分，存货方与对方分开）；借方在前，再按科目、部门、个人、供应商、客户、项目排，相同时按出现先后 |
| 辅助项 | 只按科目要求填（部门：核算部门或个人；个人；客户；供应商；项目，存货大类取存货编码），值取明细行，空时取单据表头，缺了 409。科目和辅助项档案另照 [新增凭证](../gl/vouchers.md#create) 的规则查一遍（不合格 409） |
| 凭证属性 | 制单系统 `IA`、外部业务类型「存货核算」、外部业务号 `pz_id`（4 位年度 + `IA` + 13 位）、附单据数为单据张数。凭证未审核、未记账 |

拒绝，409 `state_mismatch`：

- 启用与期间：存货核算未启用；单据未记账或不在登录年度；存货核算或总账已结账；出库成本还没算出（先 [期末处理](#period-end)）。
- 单据：已全部制单；成对业务两边金额不等、缺另一边或缺业务单号；回冲单的来源不是采购入库单；有计划价 / 售价差异；单据金额合计为 0；分录超过 500 行。
- 科目：科目外币核算或要求凭证自定义项；科目没有设置、辅助项缺失同样 409。
- 总账里已有本单没有回写的存货核算凭证（上次结果不明或恢复记账后留下的）：先核对，再用 [取消制单](#voucher-delete) 删。

按月份选时，不合格的单据跳过（逐张制单时缺科目、辅助项、总账里已有未回写凭证的单据也跳过），原因在 `skipped`；按单据选时任一张不合格整笔 409。

## 取消制单 {#voucher-delete}

按外部业务号删除存货核算生成的凭证，并清掉存货明细账、发出商品明细和出入库单表头上的凭证号。

```op
POST ia/voucher/delete
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "pz_id": "2026IA0000000000001"}
```

```json 响应
{"ok": true, "acc": "801", "pz_id": "2026IA0000000000001", "deleted": true, "voucher": {"year": 2026, "period": 9, "sign": "转", "no": 31}}
```

- `pz_id` 是 [制单](#voucher) 响应里的 `pz_id`，即凭证的外部业务号；4 位年度 + `IA` + 13 位，否则 400。
- 恢复记账后留下的、没有回写的存货核算凭证同样能删。
- 在一个事务里完成，提交后在新连接上回读确认。预演是 `rollback` 模式。

拒绝：

| 情况 | 结果 |
| --- | --- |
| 没有这张凭证 | 404 `not_found` |
| 已记账、已审核、已出纳签字、已做银行对账或往来两清、所在期间总账已结账、存货核算已结账（单据记账月份）、不是存货核算生成的、正被编辑、被红字冲销、一个外部业务号对应多张凭证 | 409 `state_mismatch` |
| 凭证引用了不支持制单的单据类型，或引用了采购结算、应付、发票、产成品成本分配（U8 客户端生成的） | 409 `state_mismatch`，在 U8 客户端删除 |

## 暂估成本录入 {#estimate-cost}

给未记账、未结算的普通采购入库单行录入暂估的不含税单价和金额，在正常单据记账之前做。

```op
POST ia/estimate_cost
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…",
 "lines": [{"inbound_line": 9, "unit_cost": "7.89825", "amount": 631.86}],
 "expect": [{"inbound_line": 9, "unit_cost": "7.5", "amount": "600"}]}
```

```json 响应
{"ok": true, "lines": [{"inbound_line": 9, "code": "0000000001", "unit_cost": 7.89825, "amount": 631.86, "previous": {"unit_cost": 7.5, "amount": 600.0}}]}
```

- `lines` 必填，1 到 200 行，入库单行不能重复。`inbound_line` 是采购入库单行 ID（正整数）；`unit_cost` 是不含税单价，大于等于 0 的数字或数字文本，最多 12 位整数、最多 10 位小数，原样写入（请按账套的存货单价小数位给，接口不取整、不比较）；`amount` 是不含税金额，最多 4 位小数，省略按单价 × 数量四舍五入到分，给了就原样写入，不与单价 × 数量比较。
- `expect` 可选：改前的 `{inbound_line, unit_cost?, amount?}`，只检查列出的行（必须在 `lines` 里）；`unit_cost`、`amount` 不写或写 `null` 表示当前为空。与当前值不符 409 `state_mismatch`，`error.detail.current` 给当前的 `inbound_line`、`unit_cost`、`amount`。
- 响应 `lines` 顺序同请求；`code` 是入库单号，`previous` 是改前的单价和金额（从未录入为 `null`，响应里的 `null` 保留）。
- 恢复：把 `previous` 作为 `unit_cost`、`amount` 再调一次（可带 `expect` 为刚写入的值），各列回到原样。改前没有值（`previous` 为 `null`）的行要清空只能在 U8 客户端做。
- 数据权限按入库单仓库和行存货（403）；只读账套 403 `account_read_only`，没有只读例外。预演是 `rollback` 模式：事务里真跑、回读，提交前回滚。

拒绝：

| 情况 | 结果 |
| --- | --- |
| 入库单行不存在 | 404 `not_found` |
| 已记账（行上有记账人）；已有采购结算；`expect` 不符；当前值无法保证恢复 | 409 `state_mismatch` |
| 入库单行不在支持范围：只支持采购入库单上业务类型为普通采购的主产品、非赠品行。不是采购入库单；业务类型不是普通采购；赠品、副产品行；不核算存货的仓库或行；币种没有币种档案；有备份行；数量不为正；受托代销虚拟入库 VMI 和委外加工 | 409 `state_mismatch`「该入库单不支持接口录入暂估成本」 |
| 单据日期所在的存货核算月份已结账 | 409 `period_closed` |
| 存储过程没有返回成功（`@iError` 不是 1）或写后核对不一致（已回滚） | 409 `u8_rejected` |
| 金额或单价 × 数量超出范围 | 400 |
| 提交后回读不一致 | 504 `outcome_unknown`，先按入库单行核对再决定是否重发 |

<details markdown="1"><summary>U8 实现</summary>

**记账、期末处理**

- 每一步按 U8 界面的调用顺序和参数（存货核算存储过程加界面 SQL）写成 T-SQL 脚本（`co/bridge/sql/ia/`），在请求事务里整批执行（符合五项核算设置的账套）。
- 非五项核算设置的前向路径经 `IaU8Engine` / `IaU8Stage` 调用 U8 自己的组件：
  - `ia/post`（`action=post`）：预演在做完只读预检（选项范围与仓库计价方式非空、无已结算 `01` 行、无直接供应材料出库、期间状态、无成本存货、`IA_AutoAccountVouch` 与 `ca_tmpresult2` 为空）后直接停在调用前（`validate`，零写入）；正式执行先补写幂等 `claimed` 行、刷新未记账索引（`01`/`08`/`09`/`10`/`11` 调 `IA_SP_WriteUnAccountVouchForST`，`32` 调 `IA_SP_WriteUnAccountVouchForST32`，`发出商品` 另调 `IA_SP_WriteUnAccountVouchForSA`）并仅插入本次表头 `(IDUN, cVouTypeUN, dcreatetime)`，再调 `U8IAAutoAcc.clsCostCalculate.Initialize` / `Calculate(bPerdeal=false, bOnlyCheck=false, bAutoServ=true, ref strMutexErr, "", bCheckMutex=true)`；调用后读取并整表清空 `ca_tmpresult2`（`DELETE FROM ca_tmpresult2`，因该表无主键/自增/会话列，与并发 U8 客户端用户存在残余竞态；`ErrLevel <= 1` 映射固定安全中文 409 并附带 `detail.counts`，`ErrLevel > 1` 进 `warnings`，原文与互斥原文只进审计），核对本次队列键已清空后标记幂等 `nonatomic`，`finally` 在失败时仅删除本请求插入的队列键并整表清理 `ca_tmpresult2`。
  - `ia/period_end`（`action=run`）：绝不代为记账，本月仍有已审核未记账行时直接 409（50043），开启 `bcheckedpribooking` 且库存已启用时先只读检查未审核单据（50044，调用 `U8IARollup` 与写 `claimed` 前拦截）；校验本月数据与 `ca_tmpresult2` 为空后，预演停在调用前（`validate`，零写入），正式调用先补写幂等 `claimed` 行再调 `U8IARollup.clsCostCalculate.Calculate(bPerdeal=true, bOnlyCheck=false, bAutoServ=true, ref strMutexErr)`，成功后记 `nonatomic` 并整表清理 `ca_tmpresult2`。组件自行提交，不做 ADO 事务回滚。
- 锁键 `ia:<年>-<两位期>`（如 `ia:2026-09`）和 `period:ia`（与存货核算月末结账串行），另持全局写闸门。审计动作 `ia_post`、`ia_unpost`、`ia_period_end`、`ia_period_end_cancel`。
- 写入表：存货明细账 `IA_Subsidiary`、汇总表 `IA_Summary`、先进先出计价辅助表 `IA_ValuationAss`（U8 组件原生写入）；期末处理标记 `IA_Summary.iPeriod=1`。
- 支持范围检查的选项：`AccInformation.cValueStyle`（存货核算方式）、`Warehouse.cWhValueStyle`（仓库计价方式）、`cEstimate`（暂估方式）、`bSaleType`（销售成本核算方式）、`bAbsOutCost`（出库成本按绝对值算法）。
- 恢复记账的已制单判断：`IA_Subsidiary.cPZID` 非空。

**制单**

- U8 的制单是界面（`CHHSSQL.DLL` 的制单窗体），没有无界面组件：桥照它的规则拼分录，经凭证导入 `U8PzInsert` 保存（同 `arap/voucher`），再按 U8 制单后的样子补凭证来源列、回写存货明细账。科目的取法照 U8 制单程序复现，并用 U8 生成的存货明细账回测：不一致的行是用户在 U8 界面里手工改过的分录或事后改过的科目设置。
- 选单：`type` 是 `IA_Subsidiary.cVouType`，`ids` 的 `id` 是出入库单 `RdRecordNN.ID`、调整单 `JustInVouch.id`；按月份选取 `IA_Subsidiary.iMonth`；`merge` 的 `per_bill` / `all` 对应 U8 的 OneToOne / AllToOne；摘要缺省取 `IA_Subsidiary.cMemo`；缺省类别取最近一张 `coutsysname=IA` 的凭证；成对业务按 `cBusType` 前两个字和 `cBusCode` 配对，分录 `bcodeedit=0`；暂估记账是 `bFlag=1`。
- 科目设置取自 `IA_HeadSet`（存货科目）、`IA_OppHead`（对方科目）；金额取 `iAInPrice`（入库）、`iAOutPrice`（出库）。外部业务类型 `coutsign`「存货核算」，外部业务号 `pz_id` = `coutno_id`。
- 外部业务号照 U8 从 `Ap_CancelNo` 的 PZ / IA 取号。每行 `coutbillsign` / `coutid` / `doutdate` 是合并进来的单据中最大的类型、单号（成对业务是业务单号 `cBusCode`，同 U8）、日期；`ccodecontrol`、`bvalueedit` 按科目的受控系统；存货方和发出商品方的分录 `bcodeedit=0`（不可改科目），其余 1（32 的对方科目可改）。
- 导入：制单系统按 `IA` 导入；只有 U8 的拒绝原文说的是制单系统（不认 `IA`）、且确认没写进去时才改按 `GL` 再导一次（来源列照样补成 `IA`），其余拒绝 409 `u8_rejected` 原文带回。按哪段原文判断待在测试账套核对。
- 回写（同 U8）：存货明细账 `cPZID`、`iPZDate`、`cPZtype`（凭证类别）、`cPZdigest`、`cInvHead`、`cOppHead`；销售出库（3201）的发出商品明细 `IA_EnSubsidiary`；采购入库、其他入库 / 出库（成对业务两边）、产成品入库、材料出库、销售出库（32）单表头 `cPZID`；成对业务的 `cOppHead` 留空。提交前核对回写行数、外部业务号没有撞号；回写失败删除刚生成的凭证并 409，删不掉 504。
- 一次的量（逐张 10 张、合并 100 张）按 75 秒 HTTP 等待估的，未实测耗时。
- 锁键 `period:ia`（与存货核算记账、期末处理、月末结账串行）、`ia:voucher`、新凭证编号 `new:gl:<类别>`（没给 `sign` 时常见类别都锁）。审计动作 `ia_voucher`。

**取消制单**

- 「不是存货核算生成的」按 `coutsysname` 不是 `IA` 判断。
- 按 U8 删除凭证的清除 SQL 清掉存货明细账（`cPZID`、`iPZDate`、`cPZtype`、`cPZdigest`、`cInvHead`、`cDifHead`、`cOppHead`）、发出商品明细、出入库单表头上的凭证号。
- 功能权限「凭证查询」`IACXPZ`：U8 的删除凭证在凭证查询窗体里，按它登记，待实测授权。锁键 `period:ia`、`ia:voucher`。审计动作 `ia_voucher_delete`。

**暂估成本录入**

- 对应 U8「存货核算 → 暂估成本录入」，窗体 `frmBatchInputPUCost`，授权 `IA0020`。U8 没有对应的组件，窗体自己执行一组 UPDATE 加存储过程 `Pu_WBRkdCostPrice`，桥照它的语句在请求连接的一个事务里执行（依据见 [U8 说明](../../u8-notes.md)）。
- 入库单行 ID 是 `RdRecords01.AutoID`；已有采购结算按 `iSQuantity` 不为 0 或有结算行 `PurSettleVouchs` 判断；不支持的入库单按 `vt`（单据类型 01）、业务类型、赠品、副产品标志判断，另有 `ST_RdRecords_bak` 备份行即不支持。
- 语句和顺序同 U8 窗体：入库单表头 `cMemo` 自赋值（只为推进表头 `ufts`）；行上写 `iUnitCost`、`faCost`（暂估单价）、`iPrice`（不含税金额）和 `iAPrice`（暂估金额，与 `iPrice` 一致：窗体列表里的暂估行两者恒等）；`Pu_WBRkdCostPrice` 按单价和金额重算该行的 `iTaxPrice`、`iSum`、`iOriMoney`、`iOriSum`、`iOriTaxPrice`、`iOriCost`、`iOriTaxCost`（和跟踪入库的 `mainbatch.iunitcost`）。只写这些列。
- 事务顺序：先按表头 `ID` 升序对表头 `UPDLOCK`，再按 `AutoID` 升序对行 `UPDLOCK`（同 U8 和其他路由的先表头后表体）→ 数据权限（仓库、存货，403）→ 闸门（含汇率必须为正、扣税类别不为 0 时税率不能是 100，免得存储过程除零）→ 存货核算月份 → `expect` → 证明可恢复 → 写 → 回读核对 → 提交；提交后新连接再回读。
- 写前先把当前有值的行按同一套语句写回一遍，相关列必须与原样完全相同（保证用 `previous` 能恢复），否则 409（该行的税额等列不是按 U8 同一规则算出的，请在 U8 客户端改）。
- 写入分类 `(ia, estimate_cost)`，放行 `ia` 的 `post`、`close` 等不连带放行本路由。锁键 `period:ia` 和每行 `ia:estimate:<AutoID>`，另持全局写闸门。审计动作 `ia_estimate_cost`。

</details>
