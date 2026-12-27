---
title: 总账凭证
summary: 总账手工凭证的读取、填制、审核、记账、红字冲销、复制、整理和现金流量。
---

总账凭证接口登录子系统 GL。会计年度取登录日期 `date` 的年份；请求的 `year` 是账套库年度，不作会计年度用。

凭证键由三项组成：`period`（1 到 12）、`sign`（1 到 2 个字的凭证类别字，必须是 U8 凭证类别里已有的）、`no`（1 到 32767）。

新增、修改、复制和各项状态操作由 U8 应用服务执行，由 U8 自行写库并提交，桥随后回读核对。取消记账和凭证整理默认关闭，见 [写入开关](../../guide/writes.md#enable-writes)。

## 通用规则 {#rules}

功能权限查 U8 操作员权限表（本人、所属角色或 `admin`），缺少时 403 `no_permission`。

| 操作 | 功能 id |
| --- | --- |
| 新增、修改、作废、取消作废、红字冲销 | `GL0201`（填制凭证） |
| 复制 | `GL0213`（凭证复制）和 `GL0201`，两者均须具备 |
| 删除、凭证整理 | `GL0202`（凭证整理） |
| 出纳签字、取消签字 | `GL0203` |
| 审核、取消审核 | `GL0204` |
| 记账、取消记账 | `GL0208` |
| 现金流量录入 | `GL0077` |

数据权限在以下条件同时成立时生效：总账选项「明细账查询权限控制到科目」打开、科目开了数据权限控制、操作员不是账套主管也不是科目的数据权限管理员。

- `load`、`list`、`digest`、`attachments/list` 按整张凭证过滤：全部分录科目都有查询权限才可见。
- `list`、`digest` 中越权的凭证不出现（`debit_total`、`watermark` 只算可见凭证）。
- `load`、`attachments/list` 返回 403 `no_permission`「没有该单据的数据权限」；凭证不存在是 404。

经 U8 应用服务的写入（新增、修改、复制、作废、取消作废、审核、取消审核、出纳签字、取消签字、删除）共用下列结果：

| 状态码 | 错误码 | 含义与处理 |
| --- | --- | --- |
| 409 | `u8_rejected` | U8 拒绝，消息是 U8 原话，未写入。 |
| 502 | `u8_service_error` | 无法连接 U8 应用服务、登录失效或服务回 404，未执行。 |
| 504 | `outcome_unknown` | 超时、断开或回读与请求不符，结果不明。先 `load` 或 `list` 核对，再决定是否重试，请勿直接重发。 |

## 读取 {#load}

按凭证键读取一张凭证的表头、分录和现金流量。

```op
POST gl/vouchers/load
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "date": "2026-09-30", "period": 9, "sign": "转", "no": 3}
```

```json 响应
{"ok": true,
 "voucher": {"period": 9, "sign": "转", "no": 3, "date": "2026-09-29", "attachments": 0, "maker": "op001", "checker": "",
   "audit_date": "", "cashier": "", "poster": "", "posted": false, "void": false, "error": false,
   "source_system": "", "source_sign": "", "source_no": "", "out_no": "", "blue_out_no": ""},
 "lines": [{"entry": 1, "account": "6601", "account_name": "销售费用", "digest": "差旅费", "debit": 100.0, "credit": 0.0,
   "debit_fc": 0.0, "credit_fc": 0.0, "qty_debit": 0.0, "qty_credit": 0.0, "currency": "", "rate": null,
   "dept": "D901", "person": "", "customer": "", "supplier": "", "item_class": "", "item": "",
   "settle": "", "doc_no": "", "doc_date": "", "cash_flow": []}]}
```

- `blue_out_no` 是红字冲销凭证指向的原凭证外部业务号，其他凭证为空串。
- 凭证不存在 404 `not_found`。数据权限见 [通用规则](#rules)。

## 列表 {#list}

按期间范围分页列出凭证。

```op
POST gl/vouchers/list
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "date": "2026-09-30", "period_from": 9, "period_to": 9, "state": "unaudited", "limit": 50}
```

```json 响应
{"ok": true, "items": [{"period": 9, "sign": "转", "no": 3, "date": "2026-09-29", "maker": "op001", "checker": "", "cashier": "",
   "posted": false, "void": false, "debit_total": 100.0, "lines": 2}], "next": null}
```

- 按（期间、类别、凭证号）排序翻页；`after` 传上一页响应的 `next`，是不透明字符串。
- 每项含 `period`、`sign`、`no`、`date`、`maker`、`checker`、`cashier`、`posted`、`void`、`debit_total`、`lines`（分录数）。

## 新增 {#create}

新增一张未审核、未签字、未记账的总账手工凭证。

```op
POST gl/vouchers/create
```

<!-- params -->

`head` 只有三项：

| 字段 | 必填 | 说明 |
| --- | --- | --- |
| `sign` | 是 | 凭证类别字。 |
| `date` | 否 | 制单日期，缺省为登录日期；年份必须等于登录年度，期间取其月份。修改时必须在原期间内。 |
| `attachments` | 否 | 附单据数，0 到 32767。 |

`lines` 为 2 到 200 行，每行：

| 字段 | 必填 | 说明 |
| --- | --- | --- |
| `account` | 是 | 科目编码，≤ 40 字，必须末级、未封存。 |
| `digest` | 是 | 摘要，≤ 120 字。 |
| `debit` / `credit` | 二选一 | 必须且只能填一个不为 0 的本币金额，负数是红字。 |
| `dept`、`person`、`customer`、`supplier`、`item_class`、`item` | 按科目 | 辅助核算，须与科目设置一致。 |
| `settle`、`doc_no`、`doc_date` | 否 | 结算方式、票号、票据日期。 |
| `currency`、`rate` | 否 | 外币名称和汇率，须同时填写或同时留空。 |
| `qty` | 否 | 数量，不为 0，与金额同号（红字分录填负数，单价仍为正）。 |
| `cash_flow` | 现金流量科目必填 | 最多 50 项 `{item, debit 或 credit}`，`item` 是现金流量项目编码，`debit` 流入、`credit` 流出，二选一、不为 0，负数是红字。 |

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "date": "2026-09-29",
 "head": {"sign": "转", "date": "2026-09-29"},
 "lines": [{"account": "6601", "digest": "差旅费", "debit": 100, "dept": "D901"},
           {"account": "1002", "digest": "差旅费", "credit": 100}]}
```

```json 响应
{"ok": true, "period": 9, "sign": "转", "no": 3}
```

- 借贷合计必须相等；红字凭证的合计可以是负数或 0。外币原币金额按金额 ÷ 汇率折算，符号随金额。
- 凭证号自动编号时由 U8 编；总账选项为手工编号时，桥取本期该类别最大号加 1。
- U8 另行拒绝的情形返回 409 `u8_rejected`，例如「日期不能滞后系统日期」（凭证日期晚于服务器当天）。
- 本请求剩余时间不足 20 秒时不发送，409 `state_mismatch`，未保存。
- 其余结果见 [通用规则](#rules)。

## 修改 {#update}

整张替换一张未审核的总账凭证。

```op
POST gl/vouchers/update
```

<!-- params -->

请求在新增的基础上加凭证键 `period`、`sign`、`no`；`head.sign` 必须等于 `sign`，`head.date` 必须在原期间内。表头和分录字段同 [新增](#create)。

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "date": "2026-09-29", "period": 9, "sign": "转", "no": 3,
 "head": {"sign": "转"},
 "lines": [{"account": "6601", "digest": "差旅费", "debit": 120, "dept": "D901"},
           {"account": "1002", "digest": "差旅费", "credit": 120}]}
```

```json 响应
{"ok": true, "period": 9, "sign": "转", "no": 3}
```

- 支持总账手工凭证和应收、应付生成的凭证（`coutsysname` 为 `AR` / `AP`）。
- 应收、应付凭证须桥配置 `glSaveViaService=true`（经本机 U8 应用服务保存）。桥保留来源列并刷新 `cpzchcode`；未改日期时不做序时检查。
- 只能修改未审核、未签字、未作废、未被红字冲销、未做银行对账或往来两清的凭证；红字冲销凭证和带自定义项的凭证不能修改。
- 调用方不能填的列由桥从原凭证带过来。
- 总账手工凭证：带这些值的分录在请求中同一分录号必须仍是同一科目，否则 409「修改不能改动分录的科目顺序」。
- 应收、应付凭证按原凭证的行级控制校验：
    - `bvalueedit=0` 锁定金额、原币、数量、往来单位和科目；`bcodeedit=0` 锁定科目；`bvouchAddordele=0` 禁止增删分录；
    - 受控分录不可删除或调序，不可新增或改用应收、应付受控科目；
    - 保存后回读核对 `Ar_Detail` / `Ap_Detail` 的 `ino_id` 指向，并按 `bFillbackDigest` 回写摘要与项目。
- 结果见 [通用规则](#rules)；修改时原凭证未动而服务回其他 HTTP 错误也是 502。

## 删除 {#delete}

删除一张已作废、未记账的总账凭证。

```op
POST gl/vouchers/delete
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "date": "2026-09-30", "period": 9, "sign": "转", "no": 3}
```

```json 响应
{"ok": true, "period": 9, "sign": "转", "no": 3, "deleted": true}
```

- 仅接受总账自身的凭证，不重排凭证号（需要连号时用 [凭证整理](#compact)）。
- 调用服务前再读一次凭证，已不是已作废、未记账时 409 `state_mismatch`。
- 状态门槛见 [状态操作的共同门槛](#state-gates)。

## 审核 {#verify}

审核一张凭证；也可审核其他系统生成的凭证。

```op
POST gl/vouchers/verify
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "date": "2026-09-30", "period": 9, "sign": "转", "no": 3}
```

```json 响应
{"ok": true, "period": 9, "sign": "转", "no": 3,
 "state": {"verified": true, "checker": "op001", "audit_date": "2026-09-30", "signed": false, "cashier": "",
           "posted": false, "void": false, "error": false}}
```

- 登录日期不能早于制单日期。总账选项「允许制单人审核」「出纳凭证必须先签字」「修改他人凭证」「制单序时」按 U8 规则执行。
- 审核时 U8 再做一遍凭证校验：借贷平衡、日期、凭证类别的限制科目。
- 响应的 `state` 是回读到的状态，所有状态操作的响应结构相同。门槛与 U8 拒绝见 [状态操作的共同门槛](#state-gates)。

## 取消审核 {#unverify}

取消一张凭证的审核。

```op
POST gl/vouchers/unverify
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "date": "2026-09-30", "period": 9, "sign": "转", "no": 3}
```

```json 响应
{"ok": true, "period": 9, "sign": "转", "no": 3,
 "state": {"verified": false, "checker": "", "audit_date": "", "signed": false, "cashier": "",
           "posted": false, "void": false, "error": false}}
```

- 取消他人审核受总账选项「允许取消他人审核」控制，U8 拒绝时回「只能由审核人本人取消审核」。
- 主管已签字的凭证不能取消审核。

## 出纳签字 {#sign}

对有现金或银行科目行的凭证做出纳签字。

```op
POST gl/vouchers/sign
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "date": "2026-09-30", "period": 9, "sign": "付", "no": 12}
```

```json 响应
{"ok": true, "period": 9, "sign": "付", "no": 12,
 "state": {"verified": false, "checker": "", "audit_date": "", "signed": true, "cashier": "op001",
           "posted": false, "void": false, "error": false}}
```

- 也处理其他系统生成的凭证。
- 有错的凭证（`state.error`）不能签字；已签字的不能再签。

## 取消签字 {#unsign}

取消出纳签字。

```op
POST gl/vouchers/unsign
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "date": "2026-09-30", "period": 9, "sign": "付", "no": 12}
```

```json 响应
{"ok": true, "period": 9, "sign": "付", "no": 12,
 "state": {"verified": false, "checker": "", "audit_date": "", "signed": false, "cashier": "",
           "posted": false, "void": false, "error": false}}
```

- 只能取消本人的签字（U8「应由本人取消签字」）。
- 主管已签字的凭证不能取消出纳签字。

## 作废 {#void}

作废一张未审核、未签字的凭证。

```op
POST gl/vouchers/void
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "date": "2026-09-30", "period": 9, "sign": "转", "no": 3}
```

```json 响应
{"ok": true, "period": 9, "sign": "转", "no": 3,
 "state": {"verified": false, "checker": "", "audit_date": "", "signed": false, "cashier": "",
           "posted": false, "void": true, "error": false}}
```

- 要求未审核、未签字、未做银行对账或往来两清；仅接受总账自身的凭证。
- 作废后才能 [删除](#delete)。

## 取消作废 {#unvoid}

恢复一张已作废的凭证。

```op
POST gl/vouchers/unvoid
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "date": "2026-09-30", "period": 9, "sign": "转", "no": 3}
```

```json 响应
{"ok": true, "period": 9, "sign": "转", "no": 3,
 "state": {"verified": false, "checker": "", "audit_date": "", "signed": false, "cashier": "",
           "posted": false, "void": false, "error": false}}
```

- 仅接受总账自身的凭证；未作废的凭证 U8 回「凭证无需恢复」。

## 状态操作的共同门槛 {#state-gates}

作废、取消作废、删除、审核、取消审核、出纳签字、取消签字适用。下列拒绝均为 409 `state_mismatch`：

| 条件 | 说明 |
| --- | --- |
| 凭证已记账 | 未记账才能操作。 |
| 期间已结账 | 该期间总账未结账才能操作。 |
| U8 界面锁着凭证 | 「凭证正被其他人编辑」。 |
| 各行状态不一致 | 凭证各行的审核、签字、记账、作废状态必须一致。 |
| 来源不是总账 | 作废、取消作废、删除仅接受总账自身的手工凭证，其他系统生成的凭证 409「凭证由 X 系统生成，请在来源模块处理」。修改另支持应收、应付来源凭证（见[修改](#update)）。审核和出纳签字不受此限。 |

U8 另有下列拒绝，409 `u8_rejected`，消息是 U8 原话：

| 操作 | U8 原话 |
| --- | --- |
| 作废、取消作废 | 「已审核的凭证不能作废」「出纳签字凭证不能作废」「主管签字凭证不能作废」「外部凭证在总账系统中不能进行作废/恢复处理」「不能作废(恢复)他人填制(作废)的凭证」「凭证无需恢复」「作废失败」「还原失败」 |
| 审核 | 「此凭证有错,不能审核」「此凭证已作废,不能审核」「审核日期必须大于等于制单日期」「制单人和审核人不能同为一人」「此凭证借贷不平衡」 |
| 取消审核 | 「此凭证没审核」「只能由审核人本人取消审核」 |
| 出纳签字 | 「此凭证有错,不能签字」「此凭证已作废，不能签字」「已签字凭证不需再次签字」 |
| 取消签字 | 「此凭证没签字」「应由本人取消签字」 |

U8 明确拒绝或没有执行时，即使回读到的已是目标状态（他人刚做过）也返回拒绝，不算成功。

## 记账 {#post}

将一批已审核的凭证记入科目总账和辅助账，一个事务，全成功或全不记。

```op
POST gl/vouchers/post
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "date": "2026-09-29", "period": 9,
 "vouchers": [{"sign": "转", "no": 3}, {"sign": "收", "no": 12}]}
```

```json 响应
{"ok": true, "period": 9, "fiscal_year": 2026,
 "posted": [{"sign": "转", "no": 3, "state": {"verified": true, "checker": "op001", "audit_date": "2026-09-29", "signed": false,
                                               "cashier": "", "posted": true, "void": false, "error": false, "poster": "op001"}},
            {"sign": "收", "no": 12, "state": {"verified": true, "checker": "op001", "audit_date": "2026-09-29", "signed": true,
                                                "cashier": "op001", "posted": true, "void": false, "error": false, "poster": "op001"}}],
 "local_txn": true}
```

- `vouchers` 是 1 到 200 个 `{sign, no}`，不能重复：`sign` 是凭证类别字（1 到 2 个字符，如「转」「收」），`no` 是凭证号（1 到 32767）。必须逐张列出，不支持整期记账。
- `period` 必须是该年度第一个未结账的总账期间；记 1 月时上年度必须已结账。
- `posted` 顺序同请求；`local_txn` 恒为 `true`，表示桥提交前核对过事务没有升级为分布式事务。
- 作废凭证也记账，只打记账标志，不计入科目总账和辅助账；带审核人的作废凭证 409。
- 年度首张凭证记账前做期初对账和期初试算，不平 409。
- 与 U8 客户端并发时的限制见页末「U8 实现」。取消记账见 [取消记账](#unpost)。

门槛，409 `state_mismatch`（凭证不存在 404）：

| 情况 | 消息或说明 |
| --- | --- |
| `period` 早于第一个未结账期间 | 该期间总账已结账 |
| `period` 晚于第一个未结账期间 | 上一会计期间未结账，不能记账 |
| 凭证各行状态不一致、已记账、是错误凭证、未审核 | 每张凭证须各行状态一致、未记账、不是错误凭证、已审核 |
| 总账选项「出纳凭证必须经出纳签字」开着，有出纳科目的凭证未签字 | 出纳科目指现金、银行标志恰有一个的科目，两个都勾的不算 |
| 总账选项「凭证须主管签字」开着，凭证无主管签字 | 须有主管签字 |
| U8 界面锁着凭证；操作员姓名含单引号 | 拒绝 |
| 年度首张凭证，期初对账不平 | 期初余额对账不平（总账与明细账、总账与辅助账、辅助账与明细账等不平）。总账选项「期初余额对账不平允许年度首张凭证记账」开着时不做 |
| 年度首张凭证，期初试算不平 | 期初试算不平衡。一般取第 1 期年初余额，年中建账的建账年度取第 1 期期末余额 |

错误（提交之前的错误都回滚、不留痕迹）：

| 情况 | 结果 |
| --- | --- |
| 死锁、锁请求超时、执行超时、事务被中止 | 503 `u8_unavailable`「已回滚，未写入，可以稍后重试」 |
| 事务升级为分布式事务 | 503 `u8_unavailable`「记账事务升级为分布式事务，已回滚」 |
| U8 组件不在或签名不符 | 503 `u8_unavailable`「U8 总账记账组件不可用」 |
| U8 组件里的其他 SQL 错误、桥的 SQL 出错、记账后核对不符 | 500 `internal`（经 API 是 502） |
| U8 组件抛的其他异常 | 409 `u8_rejected`（原文第一行） |
| 提交结果不确定；提交后回读失败或不是本操作员记账 | 504 `outcome_unknown`，消息写明已提交。先 `load` 看 `posted`、`poster` 再决定是否重试 |

## 取消记账 {#unpost}

整批恢复本年度最近一次记账，同 U8「恢复记账前状态 → 最近一次记账」。

```op
POST gl/vouchers/unpost
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "date": "2026-09-29", "fiscal_year": 2026, "period": 9,
 "vouchers": [{"sign": "转", "no": 3}, {"sign": "收", "no": 12}]}
```

```json 响应
{"ok": true, "fiscal_year": 2026, "period": 9, "count": 2, "vouchers": [{"sign": "转", "no": 3}, {"sign": "收", "no": 12}]}
```

- 不支持单张凭证取消记账。本年度最近一次记账（经接口或 U8 客户端）整批恢复。
- `period`、`vouchers` 仅用于核对：传入时须与最近一次记账的期间、凭证集合完全一致，否则 409 并写明不一致之处，不做任何修改。传入 `vouchers` 时须同时传入 `period`。
- 正式账套上记错了，用 [红字冲销](#reverse) 或在 U8 客户端处理。

门槛，409 `state_mismatch`（消息带首张命中的凭证）：

| 条件 | 说明 |
| --- | --- |
| 没有可恢复的记账 | 本年度尚未记账，或最近一次已恢复 |
| 范围不合格 | 跨期间或超过 500 张 |
| 期间已结账 | 该期间和后续期间总账有已结账的 |
| 凭证状态 | 范围里的凭证不在或未记账 |
| 已有后续业务 | 凭证做过银行对账、往来两清或往来对账，或已被红字冲销 |
| U8 界面锁着凭证 | |

## 红字冲销 {#reverse}

将一张已记账的凭证整张或按指定分录复制为红字凭证（金额取负），同 U8 凭证界面的「冲销凭证」。

支持用 `entries` 部分冲销、用 `allow_repeat: true` 多次冲销。

```op
POST gl/vouchers/reverse
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "date": "2026-02-10", "fiscal_year": 2026, "period": 1, "sign": "转", "no": 9}
```

```json 响应
{"ok": true, "period": 2, "sign": "转", "no": 21, "fiscal_year": 2026, "voucher_date": "2026-02-10", "lines": 2, "out_no": "2026GL0000000000021",
 "reversal_of": {"fiscal_year": 2026, "period": 1, "sign": "转", "no": 9, "out_no": "2026GL0000000000009", "out_no_assigned": false}}
```

- 顶层是红字凭证：期间取 `voucher_date` 的月份，类别同原凭证，号由 U8 编；`reversal_of` 是原凭证。
- 红字凭证未审核、未记账，之后可正常审核、记账，也可作废后删除，不能修改。
- `fiscal_year` 可以是上一年度（跨年冲销），不能晚于登录年度。`voucher_date` 缺省为登录日期，必须在登录年度内、不早于原凭证日期。
- 摘要为 `[冲销yyyy.MM.dd 类别-NNNN号凭证]` 加原摘要，最长 120 字，超出截断。例如 `[冲销2026.01.31 转-0009号凭证]`。
- 保存之后任何一步失败均为 504 `outcome_unknown`，消息写明红字凭证可能已保存及其期间、类别。先 `load` 或 `list` 核对，请勿直接重发。

复制与取负：

| 项 | 内容 |
| --- | --- |
| 复制 | 科目；部门、人员、客户、供应商、项目辅助核算；结算方式、票号、票据日期、币种、汇率；原始单据类型和单号、业务员；表头备注、外部业务类型；附单据数 |
| 取负 | 本币借贷、原币、数量（单价仍为正）、现金流量金额（项目不变）。原币只在汇率大于 0 时写，取原凭证原币的负数，不按汇率重算 |
| 关联 | 红字凭证的 `blue_out_no` 指向原凭证的外部业务号（`load` 的 `out_no`）。原凭证没有外部业务号时先按 U8 编号规则补一个，`out_no_assigned: true`；原凭证所在期间已结账时仍会补写 |

门槛，409 `state_mismatch`（原凭证不存在 404）：

| 条件 | 说明 |
| --- | --- |
| 原凭证状态 | 已记账、未作废、各行状态一致、为总账自身的凭证、至少 2 行 |
| 冲销历史 | 缺省不能重复冲销（409）；传入 `allow_repeat: true` 可多次冲销，响应另列已有红字凭证 `prior_reversals`。红字冲销凭证本身不能冲销 |
| 部分冲销 | 见下「部分冲销」 |
| 凭证内容 | 不带自定义项；每行数量与金额同方向；外币行汇率不为 0（有原币而汇率为 0 时请在 U8 客户端冲销） |
| 红字凭证 | 科目和辅助核算在其年度仍合格；所在期间未结账；「制单序时」打开时日期不早于本期同类别最后一张凭证 |

部分冲销：

- `entries` 可选，2 到 1000 项，每项是分录号整数或 `{entry, amount?, fc?, qty?}`，只冲销指定分录或指定金额。
- `amount` 大于 0 且不超过原分录金额。给 `fc` / `qty` 须同时给 `amount`，且不超过原分录原币 / 数量；省略时按比例缩放，现金流量也按比例缩放。
- 借贷须平衡，响应带 `partial: true`。

U8 导入拒绝时 409 `u8_rejected`，库里没有改动。预演（`validate` 模式）的 `detail.voucher` 给出红字凭证的分录和预取的外部业务号（随回滚撤销，实际冲销会重新取号）。

## 复制 {#copy}

将一张凭证的分录复制为新的总账手工凭证，可一次复制多份，同 U8 填制凭证里的「复制凭证」。

```op
POST gl/vouchers/copy
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "date": "2026-02-10", "period": 1, "sign": "转", "no": 9, "copies": 2}
```

```json 响应
{"ok": true, "period": 2, "sign": "转", "created": [{"no": 22}, {"no": 23}], "source": {"period": 1, "sign": "转", "no": 9}}
```

- `period`、`sign` 是新凭证的期间（取 `voucher_date` 的月份）和类别；`created` 按生成顺序给出新凭证号；`source` 是源凭证。`date` 是登录日期，不能代替 `voucher_date`。
- 新凭证是总账手工凭证：未审核、未出纳签字、未记账，制单人是登录操作员，号由 U8 按期间和类别编。源凭证不变。
- 源凭证可以已审核、已记账、已签字、由其他模块生成；已作废的 409 `state_mismatch`「作废凭证不能复制」。
- 来源与关联（来源系统、外部业务类型和业务号、红字冲销关联、原始单据类型和单号）、业务员、表头备注、自定义项不复制，新凭证与来源模块没有关联。
- 功能权限要同时有 `GL0213` 和 `GL0201`；放行 `create` 不连带放行复制。

规则：

| 情况 | 结果 |
| --- | --- |
| 源凭证不存在 | 404 |
| 对源凭证的任一科目没有数据权限 | 403 `no_permission` |
| 缺省日期所在月份已结账 | 400「源凭证所在月份已结账，请给出新凭证日期」，`field` 为 `voucher_date`；给了日期而该期间已结账是 409 |
| 检查同新增：期间未结账、科目末级未封存、辅助核算、现金流量平衡、「制单序时」 | 409 `state_mismatch` |
| 分录不能原样复制：科目已封存、辅助核算有变、应收应付受控科目总账不让用 | 409「源凭证的分录不能原样复制：…」 |
| 数量与金额方向不一致；有原币而汇率为 0 | 409，请在 U8 客户端复制 |
| U8 拒绝保存 | 409 `u8_rejected` |
| 无法连接 U8 应用服务、登录失效 | 502 `u8_service_error` |

`copies` 大于 1 时逐份顺序保存，每份由 U8 自行提交：

- 第一份返回 4xx 或 502 时没有保存凭证；返回 504 时凭证可能已保存，先查询再决定是否重试。
- 第 2 份起失败时返回原状态码（结果不明的是 504 `outcome_unknown`），消息写明第几份没有生成和已生成的凭证号；4xx 的 `detail` 带 `period`、`sign`、`created`（已生成的 `[{"no"}]`）。
- 请求剩余时间不足时该份不发送，409，错误里列出已生成的凭证。
- 请勿整体重发，仅补发缺失的份数。

预演是 `validate` 模式：停在保存之前，`detail.voucher` 给出新凭证的分录，`detail.copy` 给出源凭证和份数。

## 现金流量 {#cash-flow}

整张替换一张已有总账凭证的现金流量，同 U8「现金流量录入修改」。

```op
POST gl/vouchers/cash_flow
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "date": "2026-09-30", "period": 9, "sign": "付", "no": 12,
 "lines": [{"entry": 1, "cash_flow": [{"item": "07", "debit": 600}, {"item": "08", "debit": 400}]}]}
```

```json 响应
{"ok": true, "period": 9, "sign": "付", "no": 12, "entries": 1, "rows": 2}
```

- `lines` 最多 50 条分录，每条 `{entry, cash_flow}`：`entry` 是凭证行号（同 `load` 返回的 `entry`），`cash_flow` 1 到 50 项，写法同 [新增](#create)。
- 没列出的分录不再有现金流量；`lines: []` 清空整张凭证的现金流量。账套要求现金流量科目必须指定项目时，清空同样按合计被拒绝。
- 凭证可以已审核、已出纳签字、已记账、由其他模块生成，凭证本身（分录、审核、签字、记账状态）不变。
- `entries` 是带现金流量的分录数，`rows` 是现金流量行数。
- 放行 `create`、`update` 不连带放行本操作。

| 条件 | 结果 |
| --- | --- |
| 凭证不存在 | 404 |
| 已作废、各行状态不一致、正被他人编辑、凭证上没有请求的分录、现金流量项目不存在或已关闭 | 409 `state_mismatch` |
| 凭证所在月份总账已结账 | 409 `period_closed` |
| 对凭证的任一科目没有数据权限 | 403 |
| 现金流量合计与凭证上现金科目金额不符 | 409 `u8_rejected`，消息带 U8 原文，如「你能录入的现金流量合计金额:流出 1000.00；实际金额：流出 100.00」，库里没有改动 |

预演是 `rollback` 模式：保存、回读后回滚，`detail.cash_flow` 给出凭证、分录数和行数。与这张凭证的其他写操作互斥。

## 凭证整理 {#compact}

将一个期间未记账凭证的断号重新连续编号，同 U8「凭证整理」。

```op
POST gl/vouchers/compact
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "date": "2026-09-30", "period": 9, "order": "number"}
```

```json 响应
{"ok": true, "fiscal_year": 2026, "period": 9, "order": "number", "signs": [{"sign": "转", "renumbered": 2, "last_no": 7}]}
```

- `order`：`number` 按原凭证号（缺省），`date` 按制单日期，`audit` 按审核日期（未审核取制单日期）。`fiscal_year` 缺省为登录日期的年份，给了必须是它。
- 每个凭证类别从本期已记账的最大号加 1 起，将号码不小于该值的未记账凭证按 `order` 连续编号；已记账凭证和号码在已记账最大号之前的未记账凭证不动。已记账最大号到 32767 的类别跳过。
- `signs` 列出每个有未记账凭证的类别：`renumbered` 是重新编号的张数，`last_no` 是整理后的最大号。没有要改的号时不调用 U8，`renumbered` 均为 0。
- 没有反向操作。外部业务号（`out_no`）不变。
- 放行 `delete` 不连带放行整理。

门槛：

| 条件 | 结果 |
| --- | --- |
| 桥 `serializeWrites` 关着 | 409「凭证整理需要开启写入串行（serializeWrites）」 |
| 该期间总账已结账 | 409 `period_closed` |
| 已启用凭证内控 | 409 `state_mismatch`「已启用凭证内控，不能整理凭证号」 |
| 有人在 U8 里填制本期凭证 | 409 `busy`「有用户正在填制凭证，请稍后重试」（API 层是 429 `busy`，带 Retry-After） |
| 本期有重号凭证 | 409 `state_mismatch`，`detail.duplicates` 列出最多 20 个「类别-号码」 |
| 一次改号超过 2000 张 | 409，请在 U8 客户端整理 |
| 冲突的请求等不到锁 | 503 `busy_timeout`，没有执行，可重试 |

预演是 `validate` 模式：做完门槛和计划停在组件之前，`detail.compact.signs` 是每个类别的 `count`、`renumbered`、`first_no`、`last_no`、`before_max`。

## 摘要 {#digest}

按期间列出凭证指纹，供事件服务发现凭证的新增、删除、审核、签字、记账、作废和修改。

```op
POST gl/vouchers/digest
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "date": "2026-09-30", "fiscal_year": 2026, "periods": [8, 9], "limit": 200}
```

```json 响应
{"ok": true, "fiscal_year": 2026, "periods": [8, 9],
 "items": [{"period": 9, "sign": "转", "no": 3, "fingerprint": "3a7f…", "date": "2026-09-29", "maker": "op001", "checker": "",
            "cashier": "", "bookkeeper": "", "posted": false, "void": false, "debit_total": 100.0, "lines": 2}],
 "next": null, "watermark": "1042", "ident": "1050"}
```

- `periods`（1 到 12 个不重复的期间）与 `closed_periods`（0 到 12，缺省 1）不能同时给。`periods` 省略时取该年度全部未结账期间（不含期初 0 期），再加最近 `closed_periods` 个已结账期间。
- 缺省期间只在 `fiscal_year` 这一年内取；上一年度未结账的期间和跨年度的已结账期间要另发请求，显式给 `fiscal_year` 和 `periods`。
- 翻页时将响应的 `periods` 原样传入下一页的 `periods`，避免翻页途中结账改变范围；`after` 同 [列表](#list)。
- `keys_only` 为 true 时每项只有 `period`、`sign`、`no`、`fingerprint`。
- 权限同读取，含按科目整张过滤：事件服务的操作员看不到的凭证不产生事件。

- `watermark` 是所扫期间的最大凭证行标识，`ident` 是凭证表的当前自增值（删凭证不回退）；两者为十进制字符串，都在读这一页之前取。
- `fingerprint` 是凭证金额合计、行数、制单、审核、出纳、记账人和状态字段的 SHA-256（小写十六进制），任一项变化指纹即变。
- 年度没有期间记录时 `periods`、`items` 为空。

## 附件清单 {#attachments}

列出凭证登记的电子附件。

```op
POST gl/vouchers/attachments/list
```

<!-- params -->

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "date": "2026-09-30", "period": 9, "sign": "转", "no": 3}
```

```json 响应
{"ok": true, "voucher": {"period": 9, "sign": "转", "no": 3, "attachments": 1},
 "items": [{"id": 1, "name": "发票.pdf", "file_id": "F0000001", "submitted_at": "2026-09-29 10:00:00", "source": "GL"}],
 "truncated": false}
```

- 凭证的 `attachments` 只是附单据数；电子附件（U8 填制凭证界面的「附件」）在此列出。
- 按上传顺序，最多 500 个，超出时 `truncated` 为 true。只列清单，不提供下载；没有附件时 `items` 为空数组。
- 每项含 `id`、`name`（原文件名）、`file_id`（文件服务器上的标识）、`submitted_at`、`source`（来源模块）。
- 凭证不存在 404 `not_found`；权限同读取。

<details markdown="1"><summary>U8 实现</summary>

**新增、修改、复制**

- 经本机 U8 应用服务（U8FAGHttpPool 的 `voucher/SaveVoucher`，同 U8 客户端）保存：桥的检查都过了才调用，由 U8 自行写库、补现金流量的凭证类别、生成凭证线索号并提交，不在桥的事务里。之后桥在新连接上回读，每行都有凭证线索号、行数相符才算成功，响应字段不变。
- 桥仅将回读到的、能证明是本次写的凭证（行是发送之后新写的，分录、金额、摘要、制单人与请求相同；新增和复制另须带有本次的外部业务号）当作成功。外部业务号由桥在发送前按 U8 的规则取得，每张凭证不同，因此超时后不会将内容相同的其他凭证认作本次的结果。登录失效、404 不看回读，一律 502。
- 超时、断开或回应里没有凭证号时以回读为准：读到本次的凭证且完整即为成功，否则 504 `outcome_unknown`。凭证号与请求不符、凭证已被其他会话修改、回读失败或不完整，以及凭证已保存而 U8 仍返回业务错误，均为 504。
- 运维配置 `glSaveViaService=false` 时改用 U8 凭证导入组件 `U8PzInsert`，调用抛错、应答无法解析同样是 504（见 [配置](../../configuration.md)）。
- 复制的预演停在保存之前，与 `create` 互斥（`new:gl`），与源凭证的修改、删除互斥；写入策略里归 (`gl`, `copy`)。复制执行：读源凭证、检查、拼分录 → 与 `create` 相同的保存 → 新连接上回读核对；保存之后失败均为 504，消息写明凭证已保存或可能已保存。

**状态操作（作废、取消作废、审核、取消审核、出纳签字、取消签字、删除）**

- 经本机 U8 应用服务执行：桥的门槛都过了才调用，由 U8 自行写库并提交，之后桥在新连接上回读凭证表头，以回读到的状态为准。服务端点：`voucher/CancelVoucher`、`RestoreVoucher`、`VoucherAudit`、`CancelVoucherAudit`、`CashierSign`、`CancelCashierSign`、`DeleteVoucher`。
- 错误判定：无法连接服务 502 `u8_service_error`（未执行）；送出后服务回 404 或登录失效 502；其他 HTTP 错误不能说明没执行，回读仍是原状态时 502，回读失败或已是目标状态时 504 `outcome_unknown`。服务回应成功或超时、断开后，回读到目标状态才算成功；回读失败或不是目标状态 504。
- `dry_run` 是 `rollback` 模式，与 `glStateViaService` 无关：预演不调用 U8 应用服务，在事务里按 SQL 写出、回读预览（`detail.gl`）后回滚，因此 U8 应用服务另有的拒绝（见 [状态操作的共同门槛](#state-gates)）预演时查不出来。
- 运维配置 `glStateViaService=false` 时改用桥自身的 SQL 写入。
- 除删除外，成功响应带 `state`（`verified`、`checker`、`audit_date`、`signed`、`cashier`、`posted`、`void`、`error`）；删除只带 `deleted: true`，不带 `state`。

**记账**

- 桥在写线程上直接调用 U8 总账的 .NET 记账组件（与 U8 界面「记账」相同，见 [U8 说明](../../u8-notes.md)），不经 COM。全部凭证在一个事务里一次记账，任何一张不合格均不记账。
- 并发：事务第一条语句给 U8 记账范围表加表级更新锁（持有到提交），U8 客户端的汇总要等桥提交。本年度已汇总未记账的范围与 U8 自身的汇总一致被覆盖；桥记账完成后在同一事务内清除本年度的范围。
- 若 U8 用户在桥加锁之前已在「记账」向导里汇总，之后点「记账」不会记任何凭证（向导可能仍报成功），且 U8「恢复记账前状态」无法撤销桥这次的记账；让该用户重新汇总再记账。
- 过程（一个事务，ReadCommitted，超时 5 分钟）：加锁 → U8 按请求的凭证汇总记账范围 → 桥核对范围与请求完全一致（U8 会静默跳过不合格的凭证，对不上 409 并给原因）→ U8 记科目总账、辅助账并回写记账标志 → 桥修正误写的凭证 → 核对 → 清范围 → 核对事务仍是本地事务 → 提交。
- U8 已知缺陷：记账组件回写记账标志时按（期间、类别序号、凭证号）关联范围表，不带年度。多年度账套库里，别的年度键相同的凭证会被改成本操作员记账（U8 客户端记账同样如此）。桥在同一事务里调用前快照这些行的记账标志和记账人，调用后改回，再核对本次凭证每行已记账、记账人是本操作员、其余行与快照一致，不符整体回滚。
- 锁与写入策略：与红字冲销互斥（`gl:post`）；写入策略里 `post` 与 `unpost` 分开，放行 `post` 不连带放行取消记账（取消记账归 (`gl`, `other`)）。

**取消记账**

- 执行（一个事务，锁同记账）：按 U8 记账的公式将该批凭证的发生额从科目总账（本期和后续期间的余额）、辅助总账、多辅助总账里冲回 → 凭证改回未记账 → 自检（科目总账发生额与已记账凭证按科目重算一致、本期起余额首尾相接、辅助总账一致，不符 409 并回滚）→ 清除本年度的恢复范围 → 提交 → 新连接上回读，不符 504 `outcome_unknown`。
- 记账时新增的总账、辅助账行（新科目、币种或辅助组合）只改回零、不删除，余额不受影响。依赖这批凭证的期间损益结转凭证不检查。
- 功能权限按记账 `GL0208` 查（U8 的恢复记账没有单独的功能 id）。预演是 `rollback` 模式，`detail.unpost` 给出期间、凭证和张数。

**红字冲销**

- 执行：读原凭证（加锁）、检查、拼分录 → 凭证导入组件保存（由 U8 自行提交）→ 一个事务里取号、写关联、补现金流量的类别 → 新连接上逐行回读核对。保存之后任何一步失败均为 504 `outcome_unknown`；未写入关联的红字凭证桥无法识别，因此请勿直接重发。
- 红字凭证的 `cblueoutno_id` 写原凭证的外部业务号 `coutno_id`（`load` 的 `blue_out_no`、`out_no`）。
- 与原凭证的其他写操作、新凭证编号（`new:gl`，不分类别）互斥，与记账互斥（`gl:post`）；写入策略里归 (`gl`, `create`)。

**现金流量**

- 经 U8 的现金流量组件保存。U8 组件自身不校验期间，桥拒绝已结账期间。
- 每行的科目、部门、人员、客户、供应商、项目取凭证分录；原币和数量的现金流量份额记 0。原来就有的同一（分录、项目）行沿用其行标识和自定义项。
- 执行（一个事务）：读凭证、检查 → U8 组件读出原有现金流量 → 按请求替换并保存 → 同一事务里回读核对：行与请求逐条一致、凭证的审核、签字、记账、作废状态不变，否则 409 `u8_rejected`「U8 保存的现金流量与请求不一致」并回滚 → 提交。
- 锁同 `update`；功能权限 `GL0077`，数据权限同凭证查询；写入策略里归 (`gl`, `cash_flow`)。

**凭证整理**

- 调用 U8 总账 .NET 组件 `UFIDA.U8.GL.Rules.VoucherRule.FilingVoucher(年度, 期间, 排序)`，其在自身事务内改号并自行提交。现金流量、附件、批量凭证等总账数据随之改号，U8 存储过程同步应收应付、费用等模块记录的凭证号；存货核算的凭证号副本（`IA_PZNo`）不更新，与 U8 客户端相同。外部业务号 `coutno_id` 不变。
- 单张凭证的写入按凭证锁，仅写入串行（`serializeWrites`）可将其与整理互斥。
- 执行：U8 返回 false 或抛错时按同一口径重算，与调用前相同则 409 `u8_rejected`（U8 的原文，没有改动），否则 504 `outcome_unknown`。成功后在新连接上重算：每个类别从已记账最大号加 1 连续、张数不变，不符或回读失败 504，先 `list` 核对。
- 锁：同年同期互斥（`gl:compact:<年>-<期>`），与记账和取消记账、红字冲销（`gl:post`）、总账结账（`period:gl`）、同期结转（`gl:transfer:<年>-<期>`）、新凭证编号（`new:gl`，不分类别）互斥；功能权限 `GL0202`，没有数据权限；写入策略里归 (`gl`, `compact`)。

**摘要**

- 凭证表没有 rowversion，事件服务按期间逐张比对凭证指纹。走读线程池（只跑 SQL）。
- `watermark` 是所扫期间的 `MAX(i_id)`，`ident` 是 `IDENT_CURRENT('GL_accvouch')`，都在读这一页之前取。`fingerprint` 是 `SUM(md)`、`SUM(mc)`（4 位小数）、行数、`MAX(i_id)`、制单人、审核人、出纳、记账人、`ibook`、`iflag` 以 `|` 连接后的 SHA-256（小写十六进制）。

**附件清单**

- 电子附件登记在 `GL_AccAttachs`，文件在 U8 文件服务器上。

</details>
