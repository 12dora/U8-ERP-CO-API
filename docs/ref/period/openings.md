---
title: 期初记账
summary: 采购管理和存货核算的期初记账与取消记账。
---

模块启用后须先做期初记账才能开展日常业务，例如采购未期初记账时 U8 拒绝保存采购发票。`openings/post` 做采购管理期初记账（`module=pu`）和存货核算期初余额记账（`module=ia`）及其取消。应收应付期初单据见 [应收应付期初](../arap/openings.md)，其他模块的期初记账暂不支持，见 [限制](../../limitations.md)。

接口默认关闭，开启后只对测试账套开放，正式账套请在 U8 客户端操作，见 [写入开关](../../guide/writes.md#enable-writes)。账套不在测试账套时 403 `test_account_only`，消息为「期初记账只对配置为测试账套的账套开放」。字段校验（400）在开关检查之前，任何账套的坏请求都是 400。

## 期初记账与取消 {#post}

对采购管理或存货核算做期初记账，或取消期初记账。

```op
POST openings/post
action: post, unpost
```

<!-- params -->

`module` 取其他值 400（`field` 为 `module`，`hint` 列出支持的模块）；`action` 取其他值 400（`field` 为 `action`）。

预演是 `rollback` 模式：检查、改标志、再读都在事务里做，然后回滚，结果在 `detail.opening`（`posted` 为操作后会是的状态；存货核算另带 `counts`），审计 action 为 `opening_post` 或 `opening_unpost`。

```json 请求
{"acc": "801", "operator": "op001", "password": "…", "module": "pu", "action": "post"}
```

```json 响应
{"ok": true, "module": "pu", "action": "post", "posted": true, "opening_year": 2026, "start_date": "2026-01-01"}
```

- `posted` 是操作后第 0 期的标志；`opening_year` 是启用年度，`start_date` 是启用日期。
- 改完在同一事务里再读第 0 期，不是目标状态则回滚，409 `u8_rejected`。
- 提交后在新连接上回读，读不出或不对是 504 `outcome_unknown`（已提交）。先用 `reports/opening_balance` 核对，不要直接重投。

### 采购管理（module=pu） {#pu}

登录子系统 PU。功能权限 `PU0206`（记账与取消记账同一个 id，账套主管放行），缺少时 403 `no_permission`。

采购期初记账只是一个标志，与 U8 界面执行的 SQL 一致：记账把启用年度中启用月份之前各期（含第 0 期）的采购结账标志置 1，取消记账改回 0。启用年度、启用月份由采购管理启用日期算出。

闸门（均为 409 `state_mismatch`）：

| 操作 | 条件 | 消息 |
| --- | --- | --- |
| 两者 | 没有启用日期 | 「采购管理未启用」 |
| 两者 | 总账期间表没有启用年度的第 0 期 | 请在 U8 客户端处理 |
| `post` | 第 0 期已是 1 | 「采购期初已记账」 |
| `post` | 启用月份起（不早于第 1 期）已有月份结账 | 「采购已有月份结账，不能期初记账」（启用月份之前各期的标志在启用模块时就会置上，不算结账） |
| `unpost` | 第 0 期是 0 | 「采购期初未记账」 |
| `unpost` | 启用月份起有已结账的月份 | 「采购已有月份结账，不能取消期初记账」 |
| `unpost` | 存货核算期初已记账 | 「存货核算已期初记账，不能取消采购期初记账」 |
| `unpost` | 已有任何采购发票（含期初发票） | 「已有采购发票，不能取消期初记账」 |

### 存货核算（module=ia） {#ia}

```json 请求（存货核算）
{"acc": "801", "operator": "op001", "password": "…", "date": "2026-01-01", "module": "ia", "action": "post"}
```

```json 响应（存货核算）
{"ok": true, "module": "ia", "action": "post", "posted": true, "opening_year": 2026, "start_date": "2026-01-01",
 "counts": {"st34_verified": 2, "subsidiary_m0_34": 2, "summary_m0": 2, "fifo_lines_qcass_skipped": 0, "gl_mend_p0": 1, "gl_mend_lt_start": 1}}
```

登录子系统 IA。**登录日期须在存货核算启用年度内**（建议用存货核算启用日期），否则 400（`field` 为 `date`，`hint` 给出启用日期）。功能权限 `ASM3102`（期初余额的记账与恢复，同一个 id），账套主管放行，缺少时 403 `no_permission`。

| 操作 | 行为 |
| --- | --- |
| `post` | 从库存期初结存单取已审核的行汇总成第 0 期期初，再置标志。启用年度已有结账月份照样可以记账；没有已审核的期初结存单也能记账（期初为 0） |
| `unpost` | 只删启用年度第 0 期的期初明细和汇总，清第 0 期标志。**不是** U8 的「取消开账」（删除整个年度数据并清启用日期），接口不做 |
| 超时 | 脚本超时 503 `ia_timeout`（已回滚）。等待时间同存货核算长任务（`iaCommandSeconds` 加 60 秒） |

409 `state_mismatch`：

| 条件 | 消息 |
| --- | --- |
| 存货核算未启用 | |
| 库存管理未启用，或库存与存货核算启用日期不同 | 「不能期初取数」 |
| 总账期间表没有启用年度第 0 期 | |
| `post` 时已记账 | 「存货核算期初已记账」 |
| `unpost` 时未记账 | 「存货核算期初未记账」 |
| `unpost` 时已有月份结账 | 「存货核算已有月份结账，不能取消期初记账」 |
| `unpost` 时本年已有日常数据（汇总或明细） | 「存货核算本年已有日常数据（汇总或明细），不能取消期初记账」 |
| 有先进先出 / 后进先出计价的期初行 | 「接口暂不支持」。请在 U8 里记账 |

脚本执行后第 0 期标志不是目标状态时回滚，409 `u8_rejected`。提交后回读第 0 期标志和期初汇总行数，与脚本计数不符或读不出是 504 `outcome_unknown`（已提交，先核对，不要直接重投）。

响应的 `counts` 是脚本的诊断计数：

| 操作 | 计数 |
| --- | --- |
| `post` | `st34_verified` 取数的期初结存单行数；`subsidiary_m0_34` 写入的第 0 期明细行数；`summary_m0` 第 0 期汇总行数；`fifo_lines_qcass_skipped` 先进先出 / 后进先出的期初行数（大于 0 时已 409）；`gl_mend_p0` 第 0 期标志；`gl_mend_lt_start` 启用月份之前已置标志的期间数 |
| `unpost` | `summary_m0_deleted`、`subsidiary_m0_deleted`、`summary_item_m0_deleted`；`summary_m0_left`（应为 0）；`gl_mend_p0`（应为 0）；`bQCInput_true` |

<details markdown="1"><summary>U8 实现</summary>

- 采购：改的是 `GL_mend` 的 `bflag_PU`（启用日期 `AccInformation.dPUStartDate`；启用月份之前各期含第 0 期；`unpost` 时查 `bflag_IA=1` 和 `PurBillVouch` 发票）；闸门在请求连接的一个事务里以 `UPDLOCK, HOLDLOCK` 读 `GL_mend` 该年度各期。锁键 `opening:pu`，受全局写闸门约束。
- 存货核算：对应 U8 存货核算「期初余额」的「记账」（从库存期初结存单取数、汇总、置标志）和「恢复」，脚本 `co/bridge/sql/ia/qc_keep.sql`、`qc_recover.sql` 在请求事务里整批执行。锁键 `opening:ia`，受全局写闸门约束。
- 存货核算：启用日期是 `dIAStartDate`。
- `post`：取已审核（`cHandler` 非空）的期初结存单行（排除应税劳务存货和直运业务），写 `IA_Subsidiary` 第 0 期（`iMonth=0`、`cVouType='34'`；金额取 `iPrice`，为空取 `round(数量 × iUnitCost, 2)`，都没有记 0），按核算方式（按仓库 / 按存货 / 按部门，含自由项、批次）汇总写 `IA_Summary` 第 0 期；然后置 `bQCInput=True` 和启用月份之前各期 `bflag_IA=1`，写年度开账标志和历史设置表。
- `unpost`：删启用年度第 0 期的期初明细和汇总，清第 0 期标志和上述收尾数据。
- 先进先出 / 后进先出：接口不写计价辅助表 `IA_ValuationAss`。

</details>
