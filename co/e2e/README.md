# co/e2e：测试账套端到端回归

在一个专用的测试账套上跑桥的全部路由，结束时用 SQL Server 数据库快照把测试账套的两个库还原到快照时点，并用逐表指纹证明已经还原。本文是参考手册：模块、用例清单、调试会话、安全护栏、已知的还原差异、加用例的规则、多通道分片回归。前提、配置键和日常运行见用户指南 [`docs/testing.md`](../../docs/testing.md) 第 4 节，这里不重复。

```bash
RUN="uv run --no-project --python 3.12 --with cryptography python -m"
$RUN co.e2e.run_e2e --dry-run                      # 只读预检和指纹
$RUN co.e2e.run_e2e --cases health,login           # 只跑指定用例
$RUN co.e2e.run_e2e --jobs 4                       # 并行（试验性）
$RUN co.e2e.run_e2e --serial                       # 串行（缺省）
$RUN co.e2e.run_e2e --changed-since origin/main    # 只跑与改动相关的用例（开发自测）
$RUN co.e2e.session open                           # 调试会话
$RUN co.e2e.session extend --minutes 60
$RUN co.e2e.run_e2e --in-session --cases health,login
python -m unittest discover -s co/e2e/tests -t .   # 离线单元测试
```

缺省串行（`--jobs 1`）；`--jobs N` 并行跑资源不冲突的用例，是试验性的（偶发 U8 组件互相卡住，见「运行」），只用于开发自测。`--changed-since` 只跑与改动相关的用例，是开发自测的过滤器，不能代替完整回归。`--in-session` 在已 `session open` 的会话里跑用例，不预检、不快照、不还原（还原由 `session reset` / `close` 负责），报告 `mode: in-session`、`rollback_verified: null`，只用于开发自测，`multi` 不收，见「会话内跑用例」。完整回归的结论以全量串行或多通道分片回归（`python -m co.e2e.multi`）合并结论 PASS 为准。

## 模块

| 文件 | 作用 |
| --- | --- |
| `run_e2e.py`、`flow.py`、`suite.py`、`engine.py` | 回归编排：预检、快照、看门狗、部署、跑用例、还原、报告 |
| `ic_pair.py`、`ic_pair_api.py`、`ic_pair_lane.py`、`ic_pair_flow.py` | 公司间路由的两账套实测：起本机 API、切换两条通道、跑场景并退回（见「公司间路由」） |
| `insession.py` | `run_e2e --in-session`：在打开的会话里跑用例，持通道独占锁，跳过准备、快照和还原 |
| `session.py`、`session_*.py` | 调试会话：`open`、`status`、`deploy`、`call`、`sql`、`audit`、`reset`、`extend`、`close` |
| `settings.py`、`settings_parse.py`、`e2e.example.json` | 读取并校验本机配置 `~/.config/u8co/e2e.json`（可用 `U8CO_E2E_CONFIG` 换一份；不认识的键直接报错），以及样例 |
| `lane.py`、`lanelock.py`、`lane.example.json`、`remote/grant-lane.sql.example` | 多条调试通道：通道指纹、防撞名的启发式检查、通道独占锁、通道配置样例和 SQL 授权模板 |
| `protect.py`、`release.py` | 正式桥保护与发布：用独立 `release.json` 拦住普通命令碰正式桥；`co.e2e.release` 凭多通道门禁报告部署正式桥 |
| `pool.py`、`pool.example.json` | 通道池：按类查看本机空闲状态、顺序挑选空闲通道执行 `session open` 并导出通道环境变量 |
| `multi.py`、`multi_report.py`、`multi_resume.py`、`case_deps.py`、`case_roots.py`、`case_aggregate.py`、`shard_assign.py`、`shard_recompute.py`、`shard_balance.py`、`shard_evidence.py`、`shards.example.json` | 多通道分片回归：分片表、归属线的限制与均衡、实测结果叠加、子进程编排、合并报告、续跑、按报告重算分片表 |
| `runfiles.py` | 每次调用唯一的临时文件名，同一会话里并行的 `sql`、`call`、`audit`、`status` 互不覆盖 |
| `testdata.py`、`testdata.example.json` | 测试数据文件（科目、部门、档案候选编码等）和样例 |
| `plan.py`、`fingerprint.py`、`fingerprint_bg.py`、`cases.py`、`markers.py`、`report.py`、`safety.py`、`guard.py`、`daytime.py`、`timing.py` | 纯判断：步骤、指纹比对和 U8 后台表容忍名单、会话标记、报告、安全检查、业务时间。不连服务器 |
| `sqlguard.py`、`sqlchan.py`、`sqlssh.py` | SQL 文本守卫和经 SSH 的 SQL 通道；并行跑用例时每个线程一条（`SqlPool`），共用一条 SSH 主连接 |
| `remote.py`、`mux.py`、`kitpack.py`、`bridge_job.py`、`deployskip.py`、`remote_idle.py` | SSH / scp（共用一条主连接）、建远程工作目录并锁权限、上传前的空闲检查、打包上传桥的源码、源码未变时跳过部署的判定 |
| `taskcfg.py`、`calllog_io.py`、`callshape.py`、`context.py` | `U8TaskConfig` 差异判定、读审计、调用正文、运行上下文 |
| `wpolicy.py` | 写入策略用例：替换本通道桥的 `writePolicyFile`、等桥重载、用完写回。写回重试后仍失败时把通道标记为阻塞（`lane_blocked`），本次运行之后的用例记 SKIP 并带上原因。阻塞标记只在本进程内存里，不落盘、不跨进程：`multi` 的其他通道进程、下一次 `run_e2e` 或 `session` 命令都看不到它。看到「没有还原」的报错后，先按报错手工恢复桥的 `writePolicyFile`（`/u8co/v1/health` 的 `write_policy.state` 回到 `ok`）再跑这条通道 |
| `perm_oracle.py` | 权限核对的纯计算：按账套库数据独立算出应有权限 |
| `perf_reads*.py`、`concurrency_probe.py` | 只读路由性能和并发登录探测（见「只读路由性能」） |
| `load_compare.py` | 单据读取比对：两份桥的 `vouchers/load` 响应逐字段比较（见「单据读取比对」） |
| `reconcile*.py` | 对账：报表路由与 U8 报表组件比较、内部核对、只读证明（见「对账」） |
| `settings_watch*.py`、`settings-watch.example.json`、`ops/u8co-settings-watch.*` | 每日设置监视：读生产设置指纹，变化时同步到测试通道并重跑销售用例，结果推给监控（见「每日设置监视」） |
| `seed/` | 空账套造数：`python -m co.e2e.seed plan` / `run`，含 `config.py`（可选 `seed` 配置段）和 `preflight.py`（造数前的只读预检） |
| `casespec/` | 用例登记表（`catalog.py` 汇总）、挑单 SQL、正文构造、断言、资源标签（`tags.py`）、`--changed-since` 的映射（`coverage.py`） |
| `casespec/exclusions.py`、`casespec/parity.py` | 挑单排除登记（登记与挑单模块、用例名由单测核对）；新建、生单后调桥 `vouchers/parity` 复查销售单据，见 [`docs/testing.md`](../../docs/testing.md) 4.9 |
| `casespec/sched.py`、`casespec/runner.py`、`casespec/gate.py` | 跑用例：`--serial` 一条接一条；`--jobs N`（N>1）时登录及其之前串行，其余资源标签不相交的同时跑，每条用例一份 Env，报告按登记顺序；中断后闸门关上，不再发桥调用和 SQL |
| `remote/*.ps1` | 服务器端脚本：预检、快照、还原、看门狗、服务启停、换程序、SQL 工人 |
| `tests/` | 离线单元测试 |

## 用例

用例名用于 `--cases`。全部用例名以 `casespec/catalog.py` 为准，下面按主题列出主要用例和需要说明的细节。用例从测试账套里按条件挑单据；挑不到就 SKIP（标了可选的记 N/A）。会新建或生单的用例在同一条里删掉新单据，并回读确认来源累计数回到原值。

### 基础和审核

| 名字 | 做什么 |
| --- | --- |
| `health` | 健康检查 |
| `bad-signature` | 错误签名得 401 |
| `account-foreign` | 名单外账套得 403，审计里没有操作员和年度 |
| `login` | 登录检查 |
| `refused-login-recovery` | 用不存在的年度登录得 422 `year_missing`，之后同一操作员马上能重新登录 |
| `compat` | 兼容性自检 `compat/check`：COM 签名范围不是 `drift` 才通过；其余范围与基线的差异只记在说明里；桥没有这条路由（404）记 N/A |
| `compat-drift` | 库结构变化的自检：在测试账套里改视图条件、被依赖的视图、列类型，加触发器，加一张项目大类表，`compat/check` 必须恰好报出前四处（依赖列在上层视图的 `#deps`），还原后差异与开始时相同。独占运行。通道的桥没有可比的基线，或已有差异超过 200 条时记 N/A，见「兼容性自检的手工演练」 |
| `sale-verify` / `dispatch-verify` | 未审核的销售订单、蓝字发货单审核再弃审 |
| `missing-404` | 不存在的单据 404 |
| `bad-action` | 非法 `action` 400 |
| `repeat-unverify` | 已是目标状态 409 `state_mismatch` |
| `downstream-unverify` | 有下游的发货单弃审被拒绝 |

### 审批流和单据读写

| 名字 | 做什么 |
| --- | --- |
| `wf-qm04-cycle` | 产品检验单审批闭环 |
| `wf-qm04-withdraw` | 提交后撤销 |
| `wf-qm03-cycle` / `wf-qm05-cycle` / `wf-qm06-cycle` | 来料检验单、来料 / 产品不良品处理单走一轮审批（`qm_wf_cycles`，可选）：提交 → 重复提交 409 → 退回、重新提交 → 每个环节改派给操作员并同意，直到通过、核对审核人 → 弃审 → 不同意到不通过 → 核对历史 → 弃审并撤销 → 倒序删除。同意、不同意每次都真正执行，只有一个环节的审批流也一样；环节带终审插件（待办 `InfoContainer` 的 `PluginId` 非空）时 U8 执行不了不同意，用例核对 409 且单据不变后撤销。来料检验单和 `wf-qm05-cycle` 的来源检验单由用例自建：后者改为不良 1、不合格，检验单先审批通过再生单，处理单删除后检验单弃审、撤销。`wf-qm06-cycle` 的产品检验单挑造数 `qmr_*` 的。没有发布所需的审批流（`wf-qm05-cycle` 要 QM03 和 QM05 两个）、操作员没有关联人员或缺挑单数据时 N/A（在建单之前判断） |
| `wf-qm06-state` / `wf-qm03-state` | 读取审批状态 |
| `wf-other-in-type` | 其他入库不走审批流，400 |
| `stock-09-verify` / `stock-09-reverse` | 其他出库审核与弃审、弃审与重新审核（可选） |
| `other-in-cycle` / `other-out-cycle` | 其他入库、其他出库新建、审核、弃审、删除 |
| `po-verify` / `arrival-verify` | 采购订单、到货单审核再弃审 |
| `sale-create` | 销售订单新建、审核、删除 |
| `load-<类型>` | 读取各类型最新或符合条件的一张单据；两种报检单另核 `source.type`（到货单 / 生产订单）、有明细、不带 `wf`；其他报检单（`load-qm_other_inspect`）核 `source` 为 null、有明细、不带 `wf`，其他检验单（`load-qm_other_check`）不带 `wf`，两条都可选（没有数据 N/A） |
| `opinion-too-long` | 审批意见超长 400 |
| `create-protected` | 新建时带制单人等禁写字段，400 |
| `account-foreign-load` | 名单外账套读取 403 |

### 修改、关闭和生单

| 名字 | 做什么 |
| --- | --- |
| `sale-update` | 新建销售订单，改备注和数量，加一行，再删除 |
| `sale-close` | 关闭并打开已审核订单，再关闭一行；未审核订单关闭应被拒绝 |
| `po-cycle` | 采购订单从新建、修改、审核、关闭到删除 |
| `po-close-lines` | 已审核采购订单只关闭一行再打开 |
| `dispatch-generate` | 销售订单生发货单，再整张生成销售出库，然后删掉 |
| `invoice-generate` | 生成销售发票 → 删除（累计开票数回退）→ 再生成 → 复核 → 弃复 → 删除。发货行有已复核开票数量残留时删除 409，发票留给快照还原；这是「用例删掉自己新建的单据」的唯一例外 |
| `purchase-in-generate` | 采购订单生采购入库，审核后再删除 |
| `transfer-cycle` | 调拨单新建、修改、审核（带出其他入出库）后删除 |
| `other-in-update` | 其他入库改数量并加行，核对金额 |
| `sale-invoice-unverify-reject` | 应收已审的销售发票弃复被拒绝 |
| `sale-invoice-delete-ar-reject` | 应收已审的销售发票删除被拒绝（409，不动单据） |
| `sale-invoice-withdraw` | 撤回销售发票：生成 1 个 → 复核 → 删除 409 → 应收审核 → 删除 409 → 应收弃审 → 弃复 → 删除。删除 409 时（同 `invoice-generate`）发票留给快照还原 |
| `update-verified` | 修改已审核销售订单被拒绝 |
| `close-other-in` | 其他入库不能关闭 |

### 财务、生产、列表和并发

| 名字 | 做什么 |
| --- | --- |
| `ar-receipt-cycle` / `ap-payment-cycle` / `ar-bill-cycle` / `ap-bill-cycle` | 新建 → 读取核对单号和金额 → 审核（有往来明细）→ 已审删除 409 → 弃审（明细删光）→ 删除 → 读取 404 |
| `ar-receipt-voucher-refuse` | 已制凭证的收款单弃审、删除都 409 |
| `material-out-generate` | 已审生产订单的子件生成材料出库，已领量 +1，删除后回到原值 |
| `material-out-no-rd` | 同一挑单生成材料出库但表头不带 `crdcode`：400 `bad_request`、`field` 为 `head.crdcode`，子件已领量不变。挑不到记 N/A。可选 |
| `product-in-generate` | 已审产品检验单生成产成品入库，合格入库量和检验单累计入库量增加，删除后回到原值 |
| `purchase-invoice-generate` | 已审采购入库行生成采购发票：错来源类型和缺发票号先 400；累计开票数 +1；同号再生成 409；删除后回到原值 |
| `purchase-in-from-qm` | 已审来料检验单生成采购入库，三处累计数 +1，删除后回到原值 |
| `arrival-generate` | 采购订单生成到货单：超剩余 409；到货 1 个后累计到货 +1；删除后回到原值 |
| `mo-unverify-verify` | 没有下游的已审生产订单弃审再审核 |
| `mo-verify-audited` | 已审生产订单再审核 409 |
| `list-sale-order` | 销售订单列表按客户和日期筛选，行数与 SQL 计数一致；`keys_only` 与完整列表 id 相同 |
| `list-ar-receipt` | 收款单列表筛选并翻页 |
| `list-changed-since` | 取水位，新建一张其他入库，按 `changed_since` 只返回之后改过的行，再删除 |
| `stock-current-filter` | 现存量按仓库和存货筛选，行数与 SQL 计数一致 |
| `stock-current-since` | 现存量按 `changed_since` 读取：只返回水位之后的行（带 `nonzero` 同样） |
| `stock-position-moves` | 货位流水：id 升序、水位、增量、按单据过滤；读取该单据时对应行的 `positions` 含同一货位。账套没有货位记录记 N/A |
| `bridge-concurrency` | 同时发 12 个请求（9 种读取 + 3 张其他入库新建），单号和 id 不重复，再并发删除 |
| `gl-voucher-red-cycle` / `gl-voucher-red-cash` | 红字凭证：负数金额、合计负数或 0，数量、原币、现金流量同号；新增、修改后核对 `GL_accvouch`、`GL_CashTable`，作废 → 取消作废后行不变，再作废删除。账套没有无辅助核算的数量科目、外币科目时对应分录不做 |
| `gl-cycle` | 转账凭证新建、修改、审核、已审修改 409、取消审核、无现金行签字 409、作废（制单人仍是本人、审核人为空）、取消作废、作废、删除；删除后凭证行、现金流量、凭证备注（`GL_CodeRemark`）都没有残留（`gl-bank-cashflow`、`gl-list` 同样核对） |
| `gl-bank-cashflow` | 带现金流量的付款凭证，出纳签字、取消签字后删除 |
| `gl-module-readonly` | 其他模块生成的凭证不能在总账作废 |
| `gl-list` | 列表能查到新建的凭证 |
| `archive-<档案>-cycle` | 九类档案各一条：新建、读取、修改、删除；存货另写 `Inventory_Sub` 的非缺省值 `finvoutuplimit`、`binbyprocheck`（0）、`bbondedinv`（1）、`iwarrantyperiod`（5）、`fbuyexcess`，读取核对，修改规格后这几列保持不变（U8 没写会被桥的落库核对报 502 `u8_fields_ignored`） |
| `archive-inventory-sub-ignored` | 存货新增带 `bbatchproperty1`=1（模板存货没有批次档案标志时 U8 不写）→ 502 `u8_fields_ignored`、`detail.fields.bbatchproperty1`（sent 1、stored 0）→ 删除新存货 → 读取 404；U8 真写进去则 N/A |
| `archive-customer-inventory-twin` | 客户存货对照：新增一条，用 SQL 插入同一客户、存货的第二条（客户存货编码不同）→ 删除 409 `state_mismatch`，两条都在；SQL 删掉第二条后删除成功 |
| `archive-user-define-alias-dup` | 自定义项档案：同一自定义项下建两个档案值，把第二个的 `alias` 改成第一个的 → 409 `state_mismatch`，档案值不变，两个都删除 |
| `archive-delete-used` | 已被单据引用的客户删除 409 `u8_rejected` |
| `archive-list` | 客户档案按编码前缀分页 |
| `voucher-so-defines` | 销售订单表头自定义项写入（`vouchers/so_defines`，`so_defines*`）：数据驱动挑已审核订单（`cdefine1` / `cdefine2` 为空的未关闭无发货、已关闭、已发货各一张，另一张 `cdefine1` 已有值），fields 为 `cdefine1` + `cdefine2`、`empty_values` 为「无」：预演不改库；expect 不符 409，`detail.current` 的键恰好是请求的列；第一张另走否定路径（不认识的键、`cdefine17`、值为「无」、空白、`type` 不对、超长、非文本列 400，后两者 `field=fields.cdefineN`；订单不存在 404）、别人锁定 409 `reason=locked`；真写只改请求的列和修改人类列，下游不动；幂等重放、已是目标 `changed=false`、大小写不同算真改、只写 `cdefine3` 不动另两列；再走 `cascade=true` 一轮（只来自本订单的下游全部 updated、再写 unchanged；有外来明细的 `skipped` / `mixed_sources`）。路由只写不清空，结束用 SQL 把写过的列按起始快照写回 |

### 只读报表和档案、退货、请购单、幂等键

| 名字 | 做什么 |
| --- | --- |
| `meta-fields` | 字段元数据：签名调用、不带账套和口令；含 `revision`、`features`、各单据类型和全部只读档案 |
| `report-close-status` / `report-gl-balance` / `report-gl-aux-balance` / `report-arap-balance` / `report-arap-aging` / `report-bom` | 六张报表各调一次，核对响应和行的键：科目余额表 1 月到当月、一级、非零；客户辅助核算 5 行；应收余额；应付账龄按到期日（每行账龄列数等于 `buckets`）；挑一个有效母件展开两层 |
| `report-arap-detail` / `report-gl-detail` | 明细账（`report_detail`）：用应收余额挑一个客户，从当年 1 月 1 日查到登录日期，期末等于往来余额、期初 + 借 − 贷 = 期末；用科目余额表（1 月到当月、一级、非零）挑一个有发生额的科目，期初、借贷合计、期末与余额表一致；有下一页时再读一页，核对滚动余额连续。挑不到记 N/A |
| `report-stock-summary` / `report-stock-ledger` / `report-position-stock` / `report-batch-stock` / `report-customer-credit` / `report-price-list` | 库存与销售支持报表（`report_stock`）：用现存量挑一个有数的（仓库、存货），从当年 1 月 1 日查到登录日期——收发存汇总表的期末等于现存量合计、期初 + 入 − 出 = 期末；库存台账的期初等于汇总表的期初，逐行结存连续，有下一页时第二页的 `carry` 等于第一页最后一行的结存；货位存量每行有货位、数量不为 0；批次存量与同一批号的现存量合计一致；客户信用的 `used` 等于额度检查公式里打开的各项之和；价格表三种各列一次（都没有数据记 N/A）。挑不到记 N/A |
| `archive-read-<档案>` | 只读档案各列 5 行再读取一个：`account`、`unit`、`unit_group`、`settle_style`、`voucher_sign`、`currency`、`bank`、`project`、`position`、`rd_style`、`purchase_type`、`sale_type`、`district_class`、`trade_class`、`expense_item`、`aa_bank`、`customer_address`、`user_define`、`customer_inventory`、`pay_agreement`、`customer_invoice_company`（用例名里下划线换成连字符）；币种按 SQL 挑的名称读，项目编码是 `<大类>:<编码>`，两列主键的档案读列表第一行的 `<第一段>:<第二段>`；账套里没有该档案记 N/A |
| `report-stock-forecast` / `report-sales-margin` | 库存展望与销售毛利分析（`rpt_forecast_margin`，只读）。库存展望：每行 `available = on_hand + in_total − out_total`、合计各项等于来源分项之和；`timeline` 的 `events` 按日期升序、`balance` 逐笔累加到 `available`；不按仓库分行的合计与按仓库分行的相同；截止日期越晚预计收发越多。销售毛利分析：登录年度 1 月到登录日期，`amount = costed_amount + uncosted_amount`、`complete` 与 `uncosted_lines` 一致、`gross = costed_amount − cogs`、没有成本时毛利为 null；空分组、按存货分组的合计与按客户分组的相同。没有现存量或销售发票记 N/A |
| `list-sale-return` / `list-purchase-return` / `list-purchase-requisition` / `list-dispatch` / `list-arrival` / `list-stock-opening` | 单据类型的列表：id 升序、水位是数字串（可以为空列表）；发货单、到货单只含蓝字，退货单只含红字（`red` 与类型一致） |
| `purchase-invoice-review` | 采购入库生成采购发票 → 复核（`cVerifier` 是操作员，读取 `state.reviewed`）→ 取消复核（清空）→ 删除，累计开票数回到原值 |
| `purchase-return-cycle` | 蓝字到货行退 1 个：原行 `fRetQuantity`、订单行 `fPoRetQuantity` +1，`iArrQTY` −1；审核、弃审、删除后三处回到原值 |
| `sale-return-cycle` | 蓝字发货行按未开票退 2 个：原行 `iRetQuantity`、`fretqtywkp` +2，订单行 `fretquantity` +2、`iFHQuantity` −2，新行 `iCorID` 指回原行；审核、弃审、删除后回到原值 |
| `vendor-price-adjust-cycle` | 供应商存货调价单新增、修改、审核写价格表、已有价格须确认覆盖、自动失效、变价、删除价格，含各拒绝路径。基础档案从账套挑 |
| `vendor-price-adjust-reverify` | 调价单弃审后价格保留，再审核改原价格行、不重复插入 |
| `purchase-requisition-cycle` | 请购单新建、读取、改备注、未审核关闭 409、审核、关闭、打开、弃审、删除。需要测试数据 `purchase_requisition.*` |
| `purchase-requisition-currency-link` | 请购单行按销售订单行做需求跟踪（不做订单跟踪的存货由 U8 拒绝；临时打开订单跟踪后增删改）、外币行往返、生单带表头自定义项 |
| `purchase-order-from-requisition-price` | 临时打开「订单参照请购生单重新取价」并改为价格表方式：U8 按新增的价格取价、调用方单价不改、手工录入时缺单价 400；跑完改回选项、删掉价格 |
| `qm03-template-optional` / `qm04-template-optional` | 检验员、让步接收原因、让步接收核准人只在单据模板设为必输时要求（`qm_tpl_optional`）：生检验单不送检验员 → 回读库里的行 → 改让步不带原因和核准人 → 删除 → 带让步数量、不带核准人生单后删除 → 倒序删除。模板设为必输时核对 400；U8 自己拒绝（409 `u8_rejected`、单据不变）记在说明里 |
| `product-in-from-reject` | 已审产品不良品处理单（处理流程 2、未入库）生成产成品入库：部分数量 409「须一次入库全部」，全部数量成功，入库行挂处理单行、处理单行标已入库；删除 200 或 409 都算通过（U8 可能自动关闭订单行，留给快照还原）。可选 |
| `purchase-in-nosrc-havepo` | 采购选项「普通业务必有订单」打开时无来源采购入库 409；选项关闭记 N/A，回归不改账套选项。可选 |
| `idempotency-gl-create` | 总账凭证带幂等键：借贷不平 400 不占键 → 同键合法正文新建 → 重放返回同一张、库里按摘要只有一张 → 同键换内容 409 `idempotency_mismatch` → 作废删除 |

### 生单单据的修改、按行生单、生产订单行关闭

修改类用例都是先生单 2 个、改成 1 个（数量只能减少），核对来源累计数少 1、新行金额已重算，再删除并确认来源回到原值；生单和修改后的回读先记进 bag，删除之后再判。

| 名字 | 做什么 |
| --- | --- |
| `dispatch-update` | 发货单修改：生单带送货地址文本，数量 2 改 1（改大 400），订单行累计发货随之回退，金额重算，删除后还原 |
| `sale-return-update` | 退货单（红字发货单）修改：退货数量 2 改 1，原发货行和订单行回写随之回退，删除后还原 |
| `sale-invoice-update` | 销售发票修改：数量 2 改 1，发货行累计开票随之回退，金额重算，删除后还原 |
| `arrival-update` | 到货单修改：数量 2 改 1，订单行累计到货随之回退，金额重算，删除后还原 |
| `purchase-return-update` | 采购退货单修改：退货数量 2 改 1，到货行、订单行回写随之回退，删除后还原 |
| `purchase-invoice-multi` | 三张采购入库单：前两张用 `sources` 合并成一张发票（自定义项按请求）→ 修改时加第三张的行 → 复核、应付审核、弃审 → 自动结算 → 逐步删除，三条入库行的累计开票、已结算数量回到 0。可选 |
| `purchase-invoice-swap-line` | 两张入库单合并开票（不结算），预演加第三张的行时列出该入库单；同一次修改删一行再参照同一入库行，累计开票不变，删除后回 0。可选 |
| `purchase-invoice-from-order` | 参照采购订单：蓝字 2 个、红字 1 个，订单行累计开票 2 → 1，删除后回 0。可选 |
| `purchase-invoice-create-free` | 无来源采购发票：「普通业务必有订单」打开时蓝字 409（消息带选项名）、红字照常新建；选项临时关闭后蓝字本币、外币新建 → 复核 → 取消 → 删除，本币金额 = 原币 × 汇率，选项写回原值。账套未启用采购管理记 N/A。可选 |
| `purchase-invoice-not-started` | 账套未启用采购管理时无来源新增采购发票 409；已启用记 N/A。可选 |
| `purchase-invoice-freight` | 运费发票：自建应税劳务存货；应税内含、外加、红字、外币的金额，修改、复核、采购结算 409、删除；普通存货、参照生单、专用发票带 `iorisum` 拒绝；专用发票的费用标志按存货属性。可选 |
| `purchase-invoice-freight-ap` | 运费发票的应付审核、制单、重做、手工与自动核销、单据追溯、取消制单连带弃审、红票对冲、应收冲应付、并账，逐步撤回到原值。可选 |
| `purchase-invoice-freight-gain` | 外币运费发票的汇兑损益及取消。供应商没有外币的应付控制科目时 N/A。可选 |
| `note-endorse-freight` | 票据背书冲运费发票，核对同 `note-endorse-cycle`。可选 |
| `arrival-defines` | 参照带自定义项的采购订单生成到货单：缺省复制订单的值，请求给的优先，删除后还原。可选 |
| `purchase-invoice-update` | 采购发票修改：数量 2 改 1，入库行累计开票随之回退，金额重算，删除后还原 |
| `purchase-invoice-update-red` | 红字采购发票修改：退货 2 个 → 红字入库 2 个 → 红字发票 2 个，数量 2 改 1 并改备注，入库行累计开票移向 0（2 → 1），金额重算，删除后回 0。可选 |
| `sale-out-update` | 销售出库单修改：数量减 1，发货单累计出库随之减 1，删除后回退 |
| `purchase-in-po-update` | 参照采购订单的采购入库单修改：数量减 1，订单行累计入库随之减 1，删除后回退 |
| `purchase-in-qm-update` | 参照来料检验单的采购入库单修改：检验单、到货单、订单累计数随之减 1，删除后回退 |
| `product-in-update` | 参照产品检验单的产成品入库单修改：合格入库量、检验单累计入库随之减 1，删除后回退 |
| `material-out-update` | 材料出库单修改：数量减 1，子件已领量随之减 1，删除后回退；新增行 400 |
| `sale-out-partial` | 发货单按行部分生成销售出库：只出请求行 1 个，其余行不动，删除后回退 |
| `binned-other-in-delete` | 有货位记录的其他入库删除：先清货位再删，`InvPosition` 与货位存量回退 |
| `ar-receipt-edit` / `ap-payment-edit` / `ar-bill-edit` / `ap-bill-edit` | 新建（金额 10）→ 改金额为 7、改摘要 → 回读表头合计、未核销、表体合计与行数、摘要、修改人，往来明细仍为 0 → 删除 → 读取 404 |
| `purchase-return-po-cycle` | 采购订单生成采购退货单：订单行累计退货 +1、累计到货 −1，新行挂订单行；审核、弃审、删除后回到原值 |
| `production-order-close-cycle` | 生产订单按行关闭（关闭人有值）→ 再关 409 → 打开，行状态回读，其他行前后不变。可选 |
| `mo-create-delete` | 生产订单新增（不带单号，U8 自动编号；存货、部门、订单类别从账套挑）→ 未审核、子件已按标准 BOM 展开 → 审核 → 删除 409 → 弃审 → 删除 → 读取 404，库里不留行。可选 |
| `mo-create-bad` | 生产订单新增拒绝：存货不存在、完工日期早于开工日期，都是 400 `bad_request`，不调用 U8。可选 |
| `mo-create-nonstd` | 非标准生产订单新增（`mo_create_nonstd`）：不带订单类别和子件 → 审核 → 参照生成产品报检单（累计报检 1）→ 删报检单（归零）→ 弃审 → 删除，库里不留行。可选 |
| `mo-create-components` | 同上，另带两个子件（一个给数量，一个给用量和损耗率），数量、用量、损耗率、供应类型、自定义项、仓库、需求日期逐项回读。可选 |
| `mo-create-components-std` | 标准生产订单给一个子件：U8 不展开物料清单，子件只有 1 行；同一订单另有不带子件的标准行 400。可选 |
| `mo-update-allocates` | 未审核生产订单修改（`mo_update`）：新建 → 改备注和完工日期（子件不变）→ 数量改成 2（子件原行保留、数量按比例）→ 改开工日期 → 删除。可选 |
| `mo-update-verified-nodown` | 已审核生产订单修改（`mo_edit`）：新建 → 审核 → 数量改成 2（仍已审核，`AllocateId` 不变、数量按比例）→ 弃审 → 删除。可选 |
| `mo-update-verified-issued` | 已领料生产订单修改：新建 → 审核 → 领满一个子件 → 数量改成 2（出库行仍指原子件、已领量不变）→ 删出库单（已领量回到 0）→ 弃审 → 删除。可选，数据 `stock.material_out_rd` |
| `mo-update-issued-below-409` | 挑一张现有订单，数量减到子件需求少于已领量并同时改备注：U8 保存中途拒绝 409 `u8_rejected`，订单整体回滚（`mo_progress`）。可选 |
| `mo-update-in-progress` | 挑一张已领料、已入库的现有订单：改备注、数量加 1、低于入库量被拒、改回；子件、出库引用、替代料不变（`mo_progress`）。可选 |
| `mo-update-closed-409` | 新建 → 审核 → 按行关闭 → 修改 409 `state_mismatch`（请先打开）→ 打开 → 弃审 → 删除。可选 |
| `mo-update-substitutes` | 生产订单修改保留替代料（`mo_update_subs`）：挑标准 BOM 子件带替代料（`bom_opcomponentsub`）的自制件，新建（数量 1）→ 记下 U8 新增时按 BOM 带出的替代料行数（`mos_created`，只记录）→ 一行都没有时夹具照 BOM 给一个子件插一行替代料（`mos_seed`，只动这张新订单），保证修改路径总被走到 → 每行替代料（`mom_moallocatesub`）都是 BOM 上该子件的替代料 → 改表头备注和完工日期 → 替代料行数、内容校验和不变，全部挂在新子件上（`AllocateId` 大于修改前最大值）→ 数量改成 2（子件按基本用量重算，替代料同样不变）→ 删除。挑不到记 N/A。可选 |
| `mo-update-substitutes-replace` | 生产订单修改由调用方替换 / 清空替代料（`mo_subs_replace`）：照上一条挑单新建生产订单，另挑一个允许做 BOM 子件、未停用、不是母件和它子件的存货 → 取第一个子件和原有替代料 → 预演替换（替代料不变）→ 只换替代料：200、`changed=1`、响应 `allocations` 即给的、`AllocateId` 不变（不调用 U8），读取等于给的 → 清空，读取为空 → 反例不改单据：子件对不上 409、替代料是子件本身 / 母件 / 不允许做 BOM 子件的存货 400 → 改数量同时替换（调用 U8，`AllocateId` 换新），读取等于给的 → 换回原有的 → 删除。挑不到存货记 N/A。可选 |
| `mo-components-add-delete` | 生产订单子件增删改（`mo_comps`，走 U8 生产订单卡片同一套 BF 保存）：新建生产订单（未审核）→ 预演新增子件不改单据 → 新增一个另挑的允许做 BOM 子件的存货：原有子件 `AllocateId`、数量不变，响应 `details[].components` 带新 `allocate_id` → 删除它：子件回到新增前 → 删除订单。挑不到存货记 N/A。可选 |
| `mo-components-update-qty` | 同上（未审核）：第一个子件数量翻倍，`AllocateId` 不变、其余子件不变 → 删除订单。可选 |
| `mo-components-audited-qty` | 同上（已审核）：审核后第一个子件（未领料）数量加 1，仍已审核、`AllocateId` 不变 → 弃审、删除。可选 |
| `mo-components-delete-issued` | 同上（已审核）：领一个子件（材料出库）后删除它 409 `state_mismatch`，子件仍在 → 删出库单、弃审、删除。没有可领料的子件记 N/A。可选 |
| `mo-components-update-bad-allocate` | 同上（未审核）：不存在的 `allocate_id` 404 `not_found`、核对存货不符 409 `state_mismatch`，子件不变 → 删除订单。可选 |
| `mo-create-plan-fields` | 生产订单新增的计划字段（`mo_fields`）：一张四行的订单，计划数量 3（数量 1）、提前期 2、行供应类型 1 / 2 / 3 / 5，另一张非标准订单的子件带批号，回读照写 → 删除。可选 |
| `mo-update-head-defines` | 表头自定义项 `define1`、`4`、`5`、`7` 和行自定义项 `define26`、`34`、`36`：未审核、已审核各写入一次、清空一次，子件不变、仍已审核 → 弃审、删除。可选 |
| `mo-components-extras` | 自建固定换算组、启用自由项 1 的存货作子件：新增时给批号、自由项、辅计量 → 改件数、批号、自由项 → 改行数量（件数同比例）→ 清空 → 存货改成结构性自由项后，没有物料的组合 409 `u8_rejected`；其余子件不变 → 删除订单和自建档案。挑不到模板记 N/A。可选 |
| `mo-update-lines` | 未审核生产订单增删行：预演不改单据 → 新增一行（按物料清单展开子件）→ 一次请求里删行、改行、加行，没动的行 `MoDId`、子件 `AllocateId` 不变，删掉的行没有残留 → 删光 400、审核后增删 409 → 弃审、删除。可选 |
| `bom-lifecycle` | 物料清单新增版本（母件和三个子件从它现有的最新标准 BOM 挑，另挑一个做过子件的存货做替代料，远期生效日期；行 10 带一条替代料）→ 读取（行 10 一条替代料）、未审核 → 修改（行 10 改用量、删行 20、加第三个子件，不送替代料：回读仍是原替代料）→ 替换行 10 的替代料（子件 2，优先级 2、系数 2）→ 清空替代料（回读 0 条）→ 审核 → 删除 409 → 弃审 → 删除 → 读取 404，版本、母件、子件和选项行都不留。可选；中途失败时尽力弃审并删除 |
| `bom-create-bad` | 物料清单新增拒绝：子件不存在 400 `bad_request`、版本号重复 409 `state_mismatch`，都在调用 U8 之前。可选 |
| `archive-position-write` / `archive-unit-write` / `archive-user-define-write` / `archive-customer-inventory-write` | 档案写入（新增、删除走 EAI；自定义项档案、客户存货对照的修改和客户存货对照的删除走桥的受控 SQL，只改 `alias`、`barcode` / 客户存货名称这类非主键列）：依赖（启用货位的仓库、计量单位组、需要建档的自定义项、没有对照的客户和存货）从账套挑，新编码带时间（`ZZ` + 月日时分秒；货位用空闲的一级编码 `Z0`…）→ 新增 → 读取 → 修改 → 读取 → 删除 → 读取 404。挑不到记 N/A；中途失败时尽力删掉新建的档案 |
| `archive-rw7-delete-guard` | 有下级的货位、已被存货使用的计量单位删除都是 409 `state_mismatch`（桥在调用 U8 之前拒绝），之后仍能读取 |
| `archive-unit-group-write` / `archive-settle-style-write` / `archive-rd-style-write` / `archive-purchase-type-write` / `archive-sale-type-write` / `archive-district-class-write` / `archive-aa-bank-write` | 七类档案写入（EAI）：编码挑第一个空闲的（`ZZ` 打头；结算方式、收发类别、地区分类按编码方案建成一级，一级只有 1 位时用 `Z`、`Y`、`X`）；计量单位组建固定换算（`type=1`，无换算组 U8 只许一个），采购类型、销售类型带 SQL 挑的末级入库 / 出库类别 `rstype_code`（档案设置可能要求必输）；新增 → 读取 → 修改名称 → 读取 → 删除 → 读取 404。币种没有这条通用用例，见 `archive-currency-write` |
| `archive-rw8-delete-guard` | 有下级的收发类别、已有计量单位的计量单位组删除都是 409 `state_mismatch`（桥在调用 U8 之前拒绝），之后仍能读取 |
| `archive-pay-agreement-write` / `archive-pay-agreement-delete-guard` / `archive-pay-agreement-delete-guard-doc` | 收付款协议（受控 SQL）：编码取第一个空闲的 `ZZ00`…`ZZ09` → 新增（`cName` 和条款列 `iLZYJ`、`iPLNum`、`dblZQNum`）→ 读取 → 修改（`cName`、`dblZQNum`）→ 读取 → 删除 → 读取 404；guard 挑一个被客户档案销售协议栏（`cCusSAProtocol`）引用的协议，guard-doc 挑一个只被销售订单的 `cgatheringplan` 引用、客户和供应商档案都没用的协议，删除都是 409 `state_mismatch`，之后仍能读取。挑不到记 N/A |
| `archive-inventory-long-code` | 按模板新增 60 个字符编码的存货，核对 `Inventory`、`Inventory_Sub` 各一行 → 读取 → 改规格 → 删除 → 读取 404 |
| `archive-project-extra-columns` | 带可空（或有缺省值）额外栏目、没有子表的项目大类：新增 → 改名、停用、启用 → 写一个额外栏目并读回 → 删除，逐步核对库里的行；账套另有带子表的大类时新增 409；现金流量已引用的项目删除预演 409。挑不到记 N/A |
| `archive-project-category` | 项目分类（受控 SQL）：挑编码规则两级以上的大类，新增一级和下级（上级改为非末级）→ 删除上级 409 → 下级改名 → 删除下级（上级改回末级）→ 删除上级。挑不到记 N/A |
| `archive-batch-property-update` | 批次属性修改（U8 档案组件）：挑一个启用了文本属性的批次档案，写含 `&<'` 的值 → 清空 → 还原，每步读回并核对其他列没有变化。挑不到记 N/A |
| `archive-shipping-choice-write`、`archive-pay-condition-write` | 发运方式、付款条件（EAI）：新增 → 读取 → 修改 → 删除；付款条件改信用天数和优惠条件。挑不到空闲编码记 N/A |
| `archive-voucher-rd-style-write`、`archive-inventory-position-write` | 单据类型与收发类别对照、存货货位对照（EAI）：新增 → 读取 → 删除；货位对照另建同一存货的第二条，删第一条后它还在 |
| `meta-accounts`、`meta-fields-user-defines` | 账套清单含本账套的名称和会计期间；自定义项设置带档案值 |
| `archive-project-delete` | 项目删除（受控 SQL）：SQL 挑一个被辅助账 `GL_accass` 引用、没有额外栏目的项目大类，按列表取该大类一个项目的末级分类，新建 `<大类>:ZZ<时间>` → 读取 → 删除（`deleted`）→ 读取 404；再删被引用的项目 → 409 `state_mismatch`「项目已被使用…」，之后仍能读取。挑不到记 N/A |
| `archive-voucher-sign-write` | 凭证类别（新增走 `IDsign`，改名、删除走受控 SQL）：挑空闲类别字 `Z?`，新增（`type_name`）→ 读取 `ctext` → 改名 → 读取 → 删除 → 读取 404；再删预置的「转」→ 409 `state_mismatch`，之后仍能读取。挑不到记 N/A |
| `archive-currency-write` | 币种（新增走 `ICurrency`，修改、删除走受控 SQL）：挑空闲名称 `ZZE2E?` 和符号，新增（`code`、`caltype`、`precision`）→ 读取 `idec` → 改 `precision` → 读取 → 删除 → 读取 404；再删本位币 → 409，之后仍能读取 |
| `sale-red-invoice` | 红字销售发票（`sale_red_invoice`）：蓝字发货行按已开票退 1 个（`bneedbill=1`）→ 退货单未审核时生红票 409 → 审核 → 参照退货单生成红字发票（`bReturnFlag=1`、`iDisp=1`、数量 −1），退货行 `iSettleQuantity` −1、订单行 `iKPQuantity` 净减 1 → 删除后两处回到原值 → 再生成一张、复核、已复核删除 409、弃复后删除成功（红字弃复后可删，与蓝字不同），退货行回写归零，再弃审并删除退货单。可选 |
| `sale-red-out` | 红字销售出库（`sale_red_out`）：蓝字发货行按未开票退 1 个 → 退货单未审核时生红字出库 409 → 审核 → 整张参照退货单生成红字销售出库（来源 `发货单`、`cDLCode` 为退货单 `DLID`、数量 −1），退货行累计出库数量（绝对值）加 1 → `vouchers/load` 读得到 → 删除后回到原值 → 弃审并删除退货单。挑单避开保质期存货和没有批号的批次存货（货位仓可以，U8 自己带出货位）。可选 |
| `sale-red-out-refuse-row` | 整张退货单生成红字销售出库（`sale_red_refuse`，自建订单、发货单、出库单、退货单，自删）：两行退货单先按行出第 1 行，第 2 行标成结算完毕后整张生成预演和正式都 409「该行已结算完毕」且不写入，去掉标记后只出第 2 行 |
| `shape-change-cycle` | 形态转换单（`stock_other_docs`）：挑一个不管货位的仓库里两种有现存量的简单存货和一个末级部门，新建（转换前 / 转换后各 1，同组）→ 改表头和转换后行的备注 → 审核，响应 `generated` 为其他出库、其他入库，`cSource=形态转换` 的生成单 2 张 → 已审核删除 409 → 弃审，生成单 0 张 → 删除。审核走 12 参 `Verify`（`StockCo.MiscMake`）。可选 |
| `assembly-cycle` / `disassembly-cycle` | 组装单 / 拆卸单（`assem_reject`）：挑法同 `shape-change-cycle`，新建（一行套件、一行散件，配套件由桥补）→ 改表头和散件行的备注 → 审核，`generated` 为其他出库、其他入库，`cSource=组装` / `拆卸` 的生成单 2 张 → 已审核删除 409 → 弃审，生成单 0 张 → 删除。可选 |
| `arrival-reject-cycle` | 到货拒收单（`assem_reject`）：挑本币供应商、外购免检的简单存货、仓库、部门、采购类型（「普通业务必有订单」打开时 N/A），新建无来源蓝字到货单 3 个并审核 → 生成拒收单 2 个（原行 `fRefuseQuantity` 2，拒收单 `iBillType=2`、红字、挂原行）→ 再拒收 2 个 409 → 到货单弃审 409 → 用 `type=arrival` 读拒收单 400 → 拒收单改 1 个（累计 1）→ 审核、弃审 → 删除（累计 0）→ 到货单弃审、删除。可选 |
| `transfer-request-cycle` | 调拨申请单：两个不同的仓库和一种简单存货，新建 → 改数量并加一行（2 行、合计 3）→ 审核（不生单）→ 已审核删除 409 → 弃审 → 删除。可选 |
| `transfer-from-request` | 调拨单参照调拨申请单（`transfer_gen`）：挑单同 `transfer-request-cycle`（另要求账套没开「允许超调拨申请调拨」），新建申请单（申请 3、核准 2）→ 审核 → 生单 3 个 409 → 生单 1 个（调拨单行带 `iTRIds`，申请单累计调拨 1）→ 申请单弃审 409 → 删除调拨单（累计调拨回 0）→ 弃审、删除申请单。可选 |
| `stock-check-create-delete` | 盘点单：挑没有未审核盘点单的仓库和其中一种有现存量的简单存货，新建（只给实盘 1，账面由桥按现存量填，回读核对）→ 同一仓库再建 409 → 删除。审核见 `stock-check-verify`。可选 |
| `archive-customer-bank-write` / `archive-vendor-bank-write` | 客户、供应商银行账户（`ArcPartnerBank`，受控 SQL）：挑一个还没有账户的客户（供应商，优先档案上银行账号也为空的），账号现编（`E2E` + 时间）。第一个账户自动成为默认 → 新增非默认的第二个 → 第二个设为默认后第一个变成 0 → 删除默认账户、取消默认都是 409 `state_mismatch` → 换回默认 → 两个都删掉 → 读取 404。桥回读比较该客户全部账户的全部列。挑不到记 N/A；中途失败时先删非默认、后删默认 |
| `archive-customer-contact-write` | 客户联系人（EAI `customerlinker`，U8 自动编号）：新增 `code` 写成 `<客户编码>:`（姓名、性别、手机）→ 从响应取 U8 编的 `code` → 读取 `cContactName` → 改备注 → 读取 `cMemo`、手机不变 → 删除 → 读取 404 |
| `archive-vendor-contact-read` | 供应商联系人读取：列表 200；有数据时读一条（不写） |
| `archive-vendor-contact-write` | 供应商联系人（新增走 EAI 分发器 `vendorcontact`，U8 自动编号；修改、删除是桥的受控 SQL）：挑一个没停用的供应商，新增 `code` 写成 `<供应商编码>:`（姓名、手机、非主要联系人）→ 从响应取 U8 编的 `code` → 读取 `cContactName` → 改备注 → 读取 `cMemo`、手机不变 → 删除 → 读取 404。挑不到记 N/A |
| `archive-exchange-rate-write` | 汇率（`arc_exch`；新增走 EAI 分发器 `currencyrate`，修改、删除是桥的受控 SQL）：经 API 挑一个非本位币的币种，在登录年度里找该币种没有任何汇率的未来期间（12 期往回到登录月份之后）→ 新增记账汇率 → 再新增 409 `state_mismatch` → 读取 → 修改 → 读取 → 删除 → 读取 404。没有外币或空期间记 N/A；中途失败时删掉该期间的汇率（该期间原本为空） |
| `archive-reason-write` | 原因码（`arc_reason`；新增、修改、删除都走 EAI `reason`）：T 开头的时间戳编码（9 个字符）先读确认 404 → 新增（`Reasontype` 1）→ 读取 `name`、`Reasontype` → 改名称和说明 → 读取 → 删除 → 读取 404。中途失败时删掉本用例建的原因码 |
| `dispatch-nosrc` / `sale-invoice-advance` / `arrival-nosrc` / `material-out-nosrc` | 无来源新增（`srcless`）：挑单 SQL 同时读账套选项（`SA.bMustSO_ptxs`、`PU.bPTHavePO`、`ST.ballowAddnewVouch`）。选项禁止时断言 409 `state_mismatch`、消息带选项名；放开时自动新建 → 读取 → 删除 → 读取 404。回归不改账套选项；挑不到主数据记 N/A。可选 |
| `sale-return-create-free` | 无来源退货单（红字发货单，`vouchers/create` `type=sale_return`）：新建 → 读取 → 删除 → 读取 404，不受 `SA.bMustSO_ptxs` 限制；挑单同 `dispatch-nosrc`。可选 |
| `sale-return-from-so` | 退货单参照销售订单（`source_type=sale_order`，`sale_return_so`）：挑累计发货数量（`iFHQuantity`）>= 1 的已审核订单行退 1 个，核对新行红字、挂订单行、`iCorID=0`，订单行 `fretquantity` +1、`iFHQuantity` −1，删除后回到原值。挑不到记 N/A。可选 |
| `purchase-return-create-free` | 无来源采购退货单（红字到货单，`vouchers/create` `type=purchase_return`）：新建 → 读取 → 删除 → 读取 404，不受 `PU.bPTHavePO` 限制；挑单同 `arrival-nosrc`。可选 |
| `material-out-multi-order` | 两张生产订单各领 2 个生成一张材料出库（`sources`）：表头 `iProOrderId` 是第一行的订单、`cMPoCode` 为空；两行改成 3 个和 1 个，审核、弃审、删除，两个子件的 `IssQty` 逐步同步。可选 |
| `material-out-multi-project` | 两张生产订单生成一张材料出库，只有第二行带项目：第一行没有项目、第二行写入；项目不存在时 400，`field` 为 `sources.1.lines.0.citemcode`。没有两个可用项目记 N/A。可选 |
| `material-out-return` | 先领 2 个再参照同一子件红字退 2 个：行数量为负、`IssQty` 减回，列表 `filter.red` 只在 true 时列出；红字改成退 1 个，审核、弃审、删除后回退。可选 |
| `material-out-return-nosrc` | 无来源红字材料出库新增后删除。可选 |
| `material-out-add-line` | 参照一张生产订单领 2 个，修改时加另一张订单的子件 1 个：两个子件 `IssQty` 各自同步、表头订单号清空，审核、弃审、删除后回退。可选 |
| `material-out-supplement` | 参照生产订单补料（表头 `biscomplement`）1 个，改成 2 个：子件 `IssQty`、`ReplenishQty` 同步，审核、弃审、删除后回退。可选 |
| `material-out-supplement-apply` | 临时打开库存选项 `ST.bComplementMustApply`：补料 409 `state_mismatch`，选项原样恢复，独占。可选 |
| `material-out-substitute` | 给未领料的子件设替代料（比例 2）后出库替代料 2 个：U8 建替代料子件行并记已领，原子件需用量减 1；删除后替代料子件已领量为 0，子件行由快照还原。可选 |
| `product-in-multi-check` | 两张产品检验单各入 2 个生成一张产成品入库：检验单 `FsumQuantity`、订单行 `QualifiedInQty` 各自同步；两行改成 3 个和 1 个，审核、弃审、删除。可选 |
| `product-in-over-receipt` | 入库数量比检验单剩余多 1：`ST.bOverMPIn` 关闭时 409，打开时由 U8 判断，保存成功的审核、弃审、删除后回退（U8 关闭了订单行时先打开）。可选 |
| `product-in-return` | 先入 2 个再参照同一检验单红字退 1 个：累计数减 1，列表 `filter.red` 只在 true 时列出，审核、弃审、删除后回退。可选 |
| `product-in-nosrc` | 无来源产成品入库：蓝字 2 个改成 3 个、加一行，审核、弃审；再新增红字，全部删除。挑自制存货。可选 |
| `product-in-add-line` | 参照一张产品检验单入 2 个，修改时加另一张检验单的行 1 个：检验单、订单行累计数同步，删除后回退；挑不到检验单时现建。可选 |
| `product-in-merged-add-line` | 参照合并检验单的一个来源入 1 个，修改时加另一个来源的行（不带 `source_id` 时 400）；红字同样做一遍：来源、检验单、订单行累计数同步，删除后回退。可选 |
| `product-in-mo-add-line` | 参照一张生产订单入 1 个，修改时加另一张订单的行 1 个：`QualifiedInQty` 各自同步，删除后回退；挑不到订单行时现建。可选 |
| `product-in-from-mo` | 产成品入库参照生产订单：挑不需检验、剩余 >= 2 的已审核订单行入 1 个，`QualifiedInQty` +1，删除后回到原值。订单行几乎都要检验的账套挑不到，记 N/A。可选 |
| `product-in-mo-inspect` | 产成品入库参照需要检验（`QcFlag=1` 且 `ST.bQuality`）的生产订单行：409「需要检验」。可选 |
| `qm-incoming-reject-cycle` / `qm-product-reject-cycle` / `qm-reject-bad-request` | 不良品处理单（`qm_reject`，QM05 / QM06）：挑造数 `qmr_*` 建的已审核检验单（合格 1、不良 1，`BREJFLAG=0`）→ 预演生单不留单 → 生单 1 行（来料拒收 `Sys01`；产品降级 `Sys03`，`cdiminvcode` 取检验单存货）→ 回读单号前缀 `LLBL` / `CPBL`、`CHECKID`、`IVTID` 355 / 356，检验单 `BREJFLAG=1` → 再生单 409 → 审核、弃审（受审批流控制时直接审核 409，跳过）→ 删除，`BREJFLAG` 回到 0；降级不给 `cdiminvcode` 预演 400。没有造数检验单、没有质量管理类不良原因（`Reason` `iReasontype=1`；造数步骤 `qm_reason` 经 `archives/create` 建 01）时 N/A |
| `purchase-in-from-qm-reject` | 采购入库参照来料不良品处理单（`purchase_in_qm_reject`，可选）：挑造数 `qmr_arrival` 建的已审核来料检验单 → 生成处理流程 2 的 QM05（`cdiminvcode` 取检验单存货）→ 审核（受审批流控制记 N/A）→ 部分数量 409「须一次入库全部」、超量 409 → 整数量生成采购入库 200：入库行 1 行、数量 = 处理后数量、`cSource=来料不良品处理单`、`iRejectIds` 挂回处理单行、处理单行 `BFLAG=1` → 再生单 409「已入库完毕」→ 删除入库单后 `BFLAG` 回到 0 → 弃审删除处理单，检验单 `BREJFLAG` 回到 0。挑不到造数检验单、不良原因、流程 2 的处理方式或仓库时记 N/A；与 `qm-incoming-reject-cycle` 同挑一张检验单，互斥 |

### 期初、结账、存货核算、核销与合并制单

期初、结账、存货核算的用例只在测试账套（桥 `testAccounts`）上真做，非测试账套记 N/A；改整个账套期间状态的用例独占运行，结束时把标志原样恢复。

| 名字 | 做什么 |
| --- | --- |
| `openings-post-dry` / `openings-post-refuse-posted` / `openings-post-test-only` / `openings-bad-module` | 采购期初记账：预演不落库、已记账 409、非测试账套 403 `test_account_only`（桥总开关未打开时 `feature_disabled`，同样通过；测试账套 N/A）、坏 `module` 400 |
| `periods-close-dry` / `periods-close-refuse-order` / `periods-bad-module` | 月末结账：预演逐月结账不改标志、跳期 409、坏 `module` 400 |
| `openings-arap-test-only` / `openings-arap-closed` / `openings-arap-cycle` | 应收应付期初单据：非测试账套 403、启用月已结账 409、期初应收单新增到删除一整轮 |
| `openings-arap-live-cycle` / `openings-arap-live-cycle-ap` | 启用月已结账时临时打开，期初应收单 / 应付单新增、审核、弃审、删除，结账标志原样恢复 |
| `stock-opening-test-only` / `stock-opening-closed` / `stock-opening-update` / `stock-opening-update-add-400` / `stock-opening-update-ia-posted-409` / `stock-opening-update-closed-409` / `stock-opening-update-test-only` | 库存期初结存单（`stock_opening`）：非测试账套 403（审核与修改）；库存已月结时新增与修改均 409 `u8_rejected`；存货核算已期初记账时修改 409；可写期初单上预演、改数量单价、增删行、删末行 400、换仓 409，以及 `op=add` 查库校验拒绝 400 |
| `stock-opening-live-cycle` | 库存已月结时临时清标志：新增 2 行（2 张）、审核、已审核拒删、弃审、删除，标志原样恢复 |
| `openings-ia-post-live` | 存货核算期初记账：预演计数与回滚；取消必然成功的账套真记账、核对期初汇总后取消 |
| `ia-post-dry` / `ia-period-end-dry` / `ia-bad-action` | 存货核算记账、期末处理的预演（回读不变）和坏 `action` 400 |
| `ia-post-period-end-live` / `periods-unclose-reclose` | 真实写入（排在最后）：正式记账、期末处理再取消；各模块取消结账再结账，库存快照、存货结转、结账标志复原（总账另核对调整期关着时 `bflag_GLGZ` 与 `bflag` 一致） |
| `ia-voucher-post-cycle` | 存货核算制单真实写入（排在最后）：本月记账后入库单据预演、逐张制单，回读凭证和存货明细账、`gl/vouchers/load`、再制单 409，取消制单、恢复记账后回到用例之前 |
| `ar-writeoff-prepay` / `ap-writeoff-prepay` | 预收 / 预付行对发票行核销 1.00，余额各少 1、冲减行 `bPrePay=1`；取消后复原 |
| `ar-writeoff-multi` | 恰好两行有余额的本币销售发票：按行倒序两项预演（响应一项、余额不变），整张部分核销（第一行余额 + 1：第一行 0、第二行少 1，响应 `lines` 两行），按行两项全额核销（两行都为 0、没有负数行；按行核销与否结果相同），各自取消后复原；超过整张余额 0.01 时 409。挑不到时 N/A |
| `ar-writeoff-line` | 同上挑单；读应收核销方式（`iGatherVertStyle`），`reports/options` 的 `writeoff_by_line` 应一致（无权限时跳过）。按行核销的账套：只核后一行 1.00（只有后一行少 1）、两行倒序各 1.00，各自取消后复原，后一行超过该行余额 409；其他账套：只核后一行 409「该账套核销方式不支持按行核销」，前一行全额 + 后一行 1.00 合并成整张，取消后复原。挑不到时 N/A |
| `ar-red-offset-multi` | 恰好两行有余额的本币蓝字销售发票对同一客户单行红字单据：预演整张（第一行余额 + 1：第一行全额、第二行 1）、预演只给第二行（落在第一行），执行整张后核对两行、红字余额、9N 行，按处理号取消后复原。挑不到时 N/A |
| `ar-writeoff-fx` / `ap-writeoff-fx` | 外币收付款单对同币种、同汇率的应收单 / 应付单整单核销原币 1.00，本币按汇率、没有汇兑损益；取消后复原。账套没有外币往来科目时 N/A |
| `ar-voucher-merge` | 应收合并制单：两张收款单 `ids` 合成一张凭证，各行带各自单号、回写同一个外部业务号；单张再制单 409；一次取消制单两张都清干净 |
| `arap-voucher-invoice-bill` | 外币发票 + 外币应收单合并制单：克隆一张外币发票，预演组合（应收审核 → 新增应收单 → 审核 → 合并制单）取计划凭证，不留痕迹、不占应收单单号；逐步正式执行后分录与预览一致（含客户、汇率、摘要），应收单对方行只记本币，每张来源单据的 `ino_id` 指向自己的分录，往来明细与客户余额相符；只给发票类型取消制单 409；一个组合退回（取消制单、弃审并删除应收单、弃审发票）后复原；确认没有账务引用才删克隆的发票。挑不到外币发票或两行对方科目的外币应收单时 N/A |
| `ar-bill-voucher` | 应收单单独制单（`ar_bill_voucher`）：给 `ar_master` 的客户新建 100.00 的应收单并审核 → 制单预演（两行）→ 制单：分录、来源、客户辅助项、登记行回写与预演一致 → 再制单 409 → 取消制单、弃审、删除，每一步后客户往来都回到这一步之前的值 |
| `binned-sale-out-delete` / `sale-out-bin-split` / `sale-out-batch-override` | 有货位记录的销售出库删除（先清货位）；销售出库生单按货位拆行、改批号，删除后回退 |
| `product-in-merged-check` | 参照合并检验的产品检验单（`BMERGECHECKFLAG=1`）按来源生成产成品入库（`qm_merged_in`）：`vouchers/load` 带 `merge_sources` → 别的检验单的来源 400 / 409 → 只对一个来源入库 1 个，表体 `imergecheckautoid`、`iMPoIds`、`cmocode`、`iCheckIdBaks`，表头无 `cMPoCode`，来源 / 检验单 / 订单行累计数各 +1 → 审核、弃审、删除后全部回退。账套没有合并检验数据时 N/A |
| `purchase-in-merged-check` | 参照合并检验的来料检验单生成采购入库（`qm_chain`，单据全部自建）：两张采购订单各到货、报检 3 个 → 合并检验并审批 → 给检验单 ID 400、超来源剩余 409 → 部分数量一张、两个来源一张 → 已入完再入 409 → 改数量、删行、超量 409 → 审核、弃审、删除，每步核对合并来源、检验单、到货行、订单行累计数；没有发布检验单审批流或挑不到检验方案时 N/A |
| `purchase-in-check-made` | 同一套自建链条建一张普通来料检验单 → 多给一行 400 → 入库 2 个 → 改 1、改 3 → 删除，核对检验单、到货行、订单行累计数 |
| `qm04-merge-create-delete` | 产品检验单合并检验（`qm_merge`）：挑两条同存货、同辅计量单位的生产订单行，各生成一张产品报检单（1 个，未自动审核 N/A）→ 只给一条来源 400 → 两条报检行合并检验（`source_ids`）→ `BMERGECHECKFLAG=1`、合并明细 2 行指向这两条报检行、明细合计 = 表头，报检行累计检验各 1、`BFLAG=1` → `vouchers/load` 带 2 条 `merge_sources` → 再合并 409 → 删除检验单后表头、检验项目、合并明细都不在，报检行回到 0 → 删除两张报检单 |
| `qm-merged-reject-cycle` / `qm03-merge-cycle` | 合并检验的不良品处理单、来料合并检验（`qm_merge_reject`）：产品（两条生产订单行）/ 来料（同一到货行分两张报检单）各报 1 个 → 合并检验，每条不良 1 → 审批通过 → 来源行给检验单 ID 400 → 按两条合并明细各生成一张处理单，`merge_sources` 的 `reject_remaining` 随之变 0，重复 409 → 审核、弃审（受审批流控制时走审批流，没有发布时跳过）→ 删除后明细标记和报检行累计检验回到 0。没有已发布的审批流、挑不到数据时 N/A |
| `qm02-over-inspect` | 产品报检单超生产订单数量（`qm_over_inspect`）：改「产品报检控制方式」，严格控制 409（U8 原文）→ 提示不控制、不检查时可超量 → 删除后累计报检回到原值 → 还原选项。账套不按生产订单控制时 N/A |
| `qm02-hand-number` | 产品报检单允许手工改号（`qm_over_inspect`）：打开 `VoucherNumber.bAllowHandWork`（QM02），严格控制下超量 409 且 `VoucherHistory` 流水不变 → 不检查时生成，流水增加、单号按编号规则 → 删除、还原两个选项。账套不按生产订单控制时 N/A |
| `qm-other-read` | 其他报检单、其他检验单只读（`qm_other_read`）：两种各取一页列表，行不带 `wf` / `wf_state` / `current_auditor`、`check_type=OTH`，其他报检单来源三列为空、其他检验单有 `inspect_id` → `keys_only` 主键同完整列表 → 翻页 → 读取首行（其他检验单的 `INSPECTID` 能读出其他报检单）→ `vouchers/search` 按单号找回。账套没有这两类单据时 N/A |
| `qm-other-cycle` | 其他报检单新增、其他检验单生单的一整轮（`qm_other_write`）：照最近一张真实的其他检验单挑存货、检验员、检验部门、检验方案，模板（VT 361 / 365）必输的自定义项照抄最近一张同类单据 → 预演新增（最大 ID 不变）→ 新增 1 行，桥按选项补审核（没做时响应带 `auto_verify_error`）→ 其他报检单弃审、审核（没审核的直接审核）→ 预演生单 → 生单（一张检验单挂在报检单行上、行 `BFLAG=1`、`IsWfControlled=0`、未审核）→ 再生单 409（万一 200，第二张也清理）→ 已有检验单的报检单弃审 409 → 审核 → 弃审 → 删除检验单（`BFLAG` 回 NULL / 0）→ 删除报检单（先弃审，`unverified=true`）→ 按两个 ID 计数归零。失败时尽力弃审、删除新单。账套没有真实的其他检验单时 N/A |
| `qm03-update-split` / `qm04-update-split` | 检验单修改（`qm_update`）：照 `qm01-create-delete` / `qm02-create-delete` 建到检验单（全部合格），预演修改（结论、数量、`ufts` 不变）→ 改成不良 1（来料）/ 让步 1（产品，另带让步接收核准人 `cYielderCode`，挑在职人员）、带原因 → 回读结论和三个数量、修改人是本操作员、报检单行累计不变 → 倒序删除。挑不到质量管理类原因码时 N/A |
| `qm03-update-verified-409` | 来料检验单提交审批后修改 409 `workflow_enabled`、单据不变，撤回后倒序删除（补偿先撤回再删）；要求来料检验单审批流设置为审核中不允许修改，否则 N/A |
| `qm-product-check-update-in-wf` | 产品检验单提交审批后修改（流程允许审核中修改）：测试操作员不是待办人时 409 `not_current_approver`、单据不变，撤回后倒序删除；操作员是待办人时的修改成功路径不在回归内，需手工验证；没有这样的流程 N/A |
| `qm02-unverify` | 产品报检单单独弃审（`qm_update`）：照 `qm02-create-delete` 建产品报检单（1 个，U8 自动审核）→ 单独审核 400 → 弃审（`vouchers/verify action=unverify`，`state.verified=false`）→ 再弃审 409 → 删除，生产订单 `DeclaredQty` 复原。产品报检单不开放修改（U8 的 `VoucherOperate update` 不可用） |
| `qm-incoming-inspect-unverify` / `-twice-409` / `-checked-409` | 来料报检单单独弃审（`qm_update`）：照 `qm01-create-delete` 建到货单、来料报检单 → 单独审核 400 → 弃审（到货行已报检数不退回）→ 删除复原；另两条核对再次弃审 409、已生成检验单弃审 409 且单据仍已审核 |
| `stock-position-clear` / `-line` / `-negative-409` / `-closed-409` | 取消货位（`stock_pos_clear`，`vouchers/position_clear`）：带货位的其他出库整单取消（预演不落库、货位存量复原、单据仍在、再取消 409）；其他入库两行按行取消（未知行 400）；取消会让货位结存为负时 409 `u8_rejected` 且数据不变；库存已结账月份 409 `period_closed`（没有这样的单据记 N/A） |
| `stock-lines-cap-500` / `-over-400` / `-dry` / `stock-body-limit-400` | 单据行数上限与请求体上限（`stock_lines_cap`）：500 行 `other_in` 新增、全量改数量、删除并记录耗时；501 行拒绝 400 且无落库；500 行预演 `rollback` 且 `lines_total=500`；超 `512 KiB` 请求体 400 |
| `stock-pos-reassign` / `-with-add` / `-after-clear` / `-clear-empty` / `-dry` / `stock-pos-multibin-409` / `stock-pos-qty-binned-409` / `stock-pos-invalid-400` / `stock-pos-outbound` / `stock-pos-outbound-reassign` / `stock-pos-opening-reassign` | 已有行货位修改与台账回读（`stock_positions_edit`）：`other_in` 改货位、同请求改货位并向同货位 `op=add`、取消货位后重指派、`08` / `01` `cposition=""` 清空、预演回滚；多货位行 409、有货位行减数量 409、异仓 / 非末级 / 不存在货位与非货位仓 400；出库单改空货位 409 零出库；出库单（`09` / `32`）与期初结存单（`34`）成功改货位并核对台账 |
| `stock-project-cycle` / `stock-red-other-cycle` / `stock-project-sourced` | 出入库单表体项目与其他入出库红字（`stock_project`）：其他入库、其他出库行带项目新增 → 预演、换、空串清空、加行 → 审核弃审 → 删除，不成对、不存在、已关闭 400；负数量行新增、改数量、货位、审核后现存量与货位结存、删除后复原，数量 0 与件数、金额符号不符 400；采购入库（订单、到货单、无来源红字）、材料出库（无来源、生产订单）、产成品入库（产品检验单）、销售出库（发货单）的项目。没有数据的部分略过 |
| `stock-project-concurrent` / `stock-red-cost-memo` | 两张单据按相反顺序引用两个项目，新增、修改同时发出各 5 轮全部成功；红字其他入库、其他出库行单价改成负数（会话 SQL 改自建单）后只改备注，U8 组件拒绝，单价、金额不变 |
| `purchase-unit-fixed` / `purchase-unit-float` / `sale-unit-float` | 来源的辅计量单位、换算率带到下游（`unit_source`），计量单位组和存货自建自删：固定换算订单直接入库、到货入库的生单、改数量、新增来源行；浮动换算请购（件数由会话 SQL 改为 4）生订单、订单改数量、单位、件数、采购入库；浮动换算其他入库、销售订单、部分发货、销售出库 |
| `purchase-in-check-unit` / `product-in-check-unit` | 参照检验单入库带检验单的辅计量单位：来料链自建（订单用非库存默认单位）；产品检验单用现有的，挑不到记 N/A |
| `perm-write-positions` / `perm-write-project-field` / `perm-write-mixed-preview` | 写路由权限（`perm_write`，需要受限操作员和关闭权限缓存的通道，见下「字段权限用例」）：缺仓库或货位数据权限时带 `positions` 的新增、修改 403；项目字段不可见时换项目、清空项目 403；没有来源读取权限时蓝红混开发票预演只给 type / id / no_permission。独占，改动的权限行和开关结束时恢复 |
| `perm-write-cposition` / `perm-gen-source-read` | 生单上的权限（`perm_write_gen`，需要受限操作员，桥的 `writePermission` 不是 `enforce`；不要求关闭权限缓存）：按行生成销售出库带 `cposition` 时缺仓库或货位数据权限 403；生成红字销售出库时读不了来源退货单 403（按受限操作员现有功能权限走「没有退货单查询权限」或「没有该单据的数据权限」之一）。独占，改动的权限行和开关结束时恢复 |
| `perm-write-gate-granted` | 持有功能权限的普通操作员在 `enforce` 下新增、审核、弃审、删除销售订单和采购订单，发运方式新增、批次档案修改预演 200，缺发货单新增仍 403（`perm_write_granted`）。功能号由 U8 系统管理授予，用例不授权；缺任一功能号或桥不是 `enforce` 记 N/A。可选 |
| `stock-multibin-in` / `stock-multibin-out` / `stock-multibin-bad-400` / `stock-multibin-kinds` / `stock-multibin-sources` | 一行分到多个货位（`stock_multibin`、`stock_multibin_kinds`、`stock_multibin_sources`）：其他入库新增、改分配和数量、加行、预演、按行取消、改为一个货位、审核弃审、删除，货位存量与货位记录一致；其他出库一行从两个货位出，超过结存 409；合计不符、重复、不存在的货位 400；采购入库（订单、无来源红字）、材料出库（无来源、生产订单）、产成品入库（产品检验单）、销售出库（发货单）各走一遍；到货单、两张采购订单、两张生产订单、自建生产订单、退货单（红字）各走一遍，整单取消、换存货并重新指定。没有数据的部分略过 |
| `stock-check-update` / `-dry` / `-verified-409` | 盘点单修改（`stock_check_update`）：改实盘（账面、调整数量不变）、增删行、换仓库 409；预演回滚原值不变；已审核盘点单 409 |
| `stock-check-verify` / `-batch` / `-dry` | 盘点单审核（`stock_check_verify`）：一盈一亏、只盈、只亏、无差异各建一张，审核后核对生成的盘盈其他入库、盘亏其他出库（来源、业务类型、存货、批号、数量）与响应 `generated` 一致，已审核删除 409，弃审后生成单随之删除；批次存货（自建）同样；审核预演回滚不留生成单 |
| `scrap-record-create-delete` / `scrap-disposal-create-delete` | 不合格品记录单、处理单（`stock_scrap`）：新增预演、新增两行、读取、按另一种类型读取 404、列表、删除；缺仓库、负数量 400 |
| `scrap-record-update` / `scrap-disposal-update` | 改表头、改行、加行、删行，回读数量和金额；处理单另核对处理方式、处理地点 |
| `scrap-record-verify` / `-batch` / `-aux` / `-bin` / `-check-on` | 记录单审核：核对现存量、待发、不合格品数量和生成的其他出库单，生成单已审核时弃审 409，逐步弃审后数量回到原值；批次保质期存货、辅计量存货（均自建）带到生成单；货位仓库先指定货位再审核；`-check-on` 临时打开选项 `bScrapCheck` 后结果相同，选项原样恢复 |
| `scrap-disposal-verify` | 处理单审核减不合格品数量、不生成单据；超量审核、已处理的记录单弃审由 U8 拒绝；弃审加回 |
| `limit-issue-create-delete` / `-update` / `-close` / `-round-end` / `-refuse` | 限额领料单（`stock_limit`）：新增预演、新增、读取、列表、删除，缺产品、缺仓库、负数量 400；改表头和行、换存货，领料后只能改计划数量；关闭后的操作 409，打开后可以领料；结束本轮；有已审核的材料出库单时删除 409，否则一起删除 |
| `limit-issue-round` / `-split` / `-over` / `-withdraw` / `-red` / `-batch-aux` / `-project-mo` / `-bin` / `-serial` | 材料出库单参照限额领料单（`limit_issue_gen`）：两轮领料与累计数量，按仓库和字段分单，超限额选项（独占），撤回，退料和同一轮正负数，批号变化后来源行主键改变、辅计量件数，项目和生产订单子件，货位、序列号在撤回和删除时退回 |
| `limit-issue-plan-num` / `-twin-rows` / `-own-outs` / `-compose` / `-implied` | 限额领料单的行匹配和连带写入（`limit_issue_rows`）：计划件数，没有行号的明细换批号，只处理来源是限额领料单的材料出库单，组合写入里改计划后生成、撤回，连带写入按写入策略和跨月检查判定（独占，通道桥要配 `writePolicyFile`，否则 N/A） |
| `arc-cus-fields-qualification` / `-400` / `-dry` / `fa-card-edit-more` / `-400` / `arc-expense-item-cycle` / `-in-use-409` / `note-ap-discount-refused` | 档案扩展字段与应付票据拒绝（`archive_fields_more`）：客户主要供应商与 19 项资质字段读写还原、倒置日期 400 / 未知供应商 409、预演；固定资产卡片 8 项扩展字段（含小数与 `>=1e6`，可选）读写还原与 400；费用项目缺分类 409 / 预演 / 增改删与使用中删除 409；应付票据贴现 / 背书 400 统一文案 |
| `qm11-update-nodown` / `qm11-update-verified-409` | 其他报检单修改（`qm_other_update`）：弃审 → 预演 → 改 `cDefine10` → 回读、`ufts` 变 → 审核 → 删除；已审核时修改 409、单据不变。数据同 `qm-other-cycle`，没有时 N/A |
| `qm15-update-cycle` / `qm15-update-verified-409` | 其他检验单修改：生单后预演 → 改成不良 1（不带原因：原因是让步接收原因）、结论、`cDefine10`、第一个检验项目的单项判定 → 回读、`ufts` 变、修改人 → 审核、弃审 → 删除；已审核时修改 409、单据不变，弃审后删除 |
| `purchase-settle-read` | 采购结算单只读（`pu_settle_read`）：挑最新一张有发票行的结算单 → `vouchers/load` 的 `code`、`state`（未审核、行数、已记账行数）、挑中结算行的 `in_id` / `invoice_id` 与 SQL 一致 → 按结算号列表正好一行（供应商、`line_count`、`accounted_lines`）→ `keys_only` + `changed_since` 水位减一能看到、等于水位看不到（`psufts` / `psdufts`）→ `vouchers/search` 按结算号、供应商、存货找回 → `vouchers/verify` 400。没有结算单的账套 N/A |
| `purchase-settle-cycle` | 采购结算单写入（`pu_settle_write`）：挑最新一张未结算、已采购复核、未应付审核、1 到 5 行且每行参照已审核采购入库行的发票，结算日期取 `GL_mend` 第一个采购未结账期间的最后一天 → 预演生单 200、回读没有结算行 → `vouchers/generate`（`head.settle_date`）200，回读正好一张结算单、每行（`iRdsID`、`iBsID`、`iSVQuantity`）与发票行一致、发票表头表体 `dSDate` 是结算日期、应付审核人仍空 → 再生单 409 → `vouchers/delete`（`date` 同结算日期）200，回读结算单不在、发票 `dSDate` 清空。清理在生单之前登记（结束时还有结算单就删）。没有可结算发票的账套 N/A |
| `ia-adjust-read` / `list-inv-price-adjust` / `report-fa-changes` / `report-fa-depreciation` | 只读（`ia_sa_fa`）：出入库调整单列表、`keys_only`、读取（`state.posted` 与列表的 `verified` 一致）、按单号搜索；存货调价单列表（空表也要能跑通）；固定资产变动单按卡片、单号过滤；折旧行的期间都在 `posted_periods` 里，首张卡片在 `fa_card` 的 `depr_period` 上的累计折旧与 `fa_card` 一致。两张固定资产报表各跑两次：缺省（登录年度）和 `fiscal_year` = 登录年度 − 1（`fiscal_year` 是固定资产的业务年度，不是账套库年度）；变动单另核对 `change_date` 在该年度内，折旧只在 `fa_card.fiscal_year` 等于所查年度时与 `fa_card` 比对。两个年度都没有数据才记 N/A（存货调价单空表记 PASS） |
| `binned-qm-purchase-in-delete` | 参照来料检验单生成采购入库进货位仓、行带末级货位：表体 `cPosition`、检验单累计入库数 +1，保存 / 审核后的 `InvPosition` 与货位存量，弃审删除后全部回退。挑不到检验单或货位仓记 N/A |
| `position-adjust-cycle` | 货位调整单（`position_adjust`）：货位管理仓库里挑一个简单存货（结存 >= 1 的末级调出货位、同仓库另一个末级调入货位）→ 调出、调入相同 400 `lines.0.caposcode`（不保存）→ 新建调整 1 → 保存后货位结存不变、没有货位台账 → 修改（改表头备注和行备注；同一请求删旧行、加新行（新行有行号、单号等于表头单号）；调出货位结存 ≥ 2 时已有行数量改 2 再改回 1；改成调出调入相同 400 `lines.0.caposcode`）后行数、备注与请求一致、结存不变、没有台账 → 审核（响应 `ledger_rows=2`、两项 `bin_moves`，`vouchers/load` 的 `positions` 2 行）→ 台账一出一入、调出 −1、调入 +1 → 已审核的单据修改 409 `state_mismatch` → 弃审 → 台账没了、结存回到原值 → 删除。写入是第一级，403 `test_account_only` 记 FAIL；挑不到数据记 N/A |
| `purchase-in-gen-position-bad` | 采购入库生单的货位校验（参照来料检验单、采购订单）：货位仓不带货位、货位不存在、普通仓带货位 400 `lines.0.cposition`，仓库不存在 400 `head.cwhcode`，都不调用 U8；意外保存就删掉并记 FAIL |
| `purchase-in-shelf-made` | 保质期存货的无来源采购入库（`made_inv`）：按挑到的外购简单存货复制一个新存货，SQL 打开批次、保质期管理（30 天），再走 `purchase-in-shelf` 同一套入库和回读，记下 U8 补的有效期至、`cExpirationdate` → 删单 → 删掉该存货结存为 0 的现存量记录 → 删存货（删不掉只记说明，留给快照还原） |
| `shelf-out-made` | 自建保质期存货：材料出库（蓝字、退料）、其他出库、红字采购入库（含修改新增行）、调拨不给日期按结存带；修改里换入保质期存货并新增行、换批号；同批号再入另一组日期后结存只有一条，结存里没有的日期 409 → 删单复原。账套不允许无来源录入的单据记跳过 |
| `shelf-position-adjust-made` | 货位仓库的保质期存货：其他出库、货位调整单（含修改新增行）按货位结存带日期 → 审核弃审 → 删单，货位结存复原 |
| `shelf-sale-gen-made` | 参照订单生成保质期存货的发货单（只给批号）→ 生成销售出库时换批号，日期取结存 → 删单，结存数量复原 |
| `shelf-po-add-made` | 参照采购订单的采购入库修改新增保质期存货行：缺日期 400，给了照写、保质期取档案；红字入库新增退货行换批号；参照到货单、采购订单由请求给批号和日期；参照来料检验单、来料不良品处理单的入库行照抄到货行日期，请求给了用请求的 |
| `stock-serials` | 序列号（`stock_serials`）：其他入库带 `serials` 新增 → 读取核对 → 审核（`ST_SNState` 1 → 2）→ 其他出库带 `serials` 新增（3）→ 删除出库（回到 2）→ 拒绝路径（出库不在库的序列号 409 `u8_rejected`、个数与数量不符 400、非序列号存货 400）→ 弃审、删除入库（状态行清掉）。不改账套：没启用序列号管理或没有序列号管理的简单存货记 N/A；测试通道在调试会话里打开库存选项「启用序列号管理」并把一个没有现存量的简单存货设为序列号管理（会话结束随快照还原） |
| `bom-alternate` | 替代 BOM（`bom_alt`，自建母件）：没有标准 BOM 时新建 409 → 建标准 BOM 并审核 → 预演不落库 → 新建（带替代料、定位符）→ 同标识 409、改版本说明 400 → 读取，列表缺省只有标准 BOM、`filter.bom_type` 2 只有替代 BOM → 修改 → 审核后修改、删除 409 → 生产订单按 `bom_ident` 展开，`mom_orderdetail.BomId` 是它 → 弃审后被引用删除 409 → 删订单、删清单；标准 BOM 的状态、失效日期不变 |
| `bom-free-items` | 带自由项的物料清单（自建母件、子件，SQL 夹具加带自由项 1 的物料）：母件、同一存货两个自由项值的两行子件、替代料各带自由项 → 改别的字段后物料不变 → 删一行再按另一个行号加回 → 删除 |
| `bom-edit-aux-scrap` | 辅计量子件改用量，辅用量按换算率重算；另一行由 SQL 夹具加两段分段损耗，改本行和别的行后分段不变，删行后记下残留的分段数 |
| `stock-serials-gen` | 参照生单与红字单据带序列号（`stock_serials_gen`）：临时打开账套选项「启用序列号管理」和两个仓库的序列号管理，自建序列号存货，其他入库备货后逐项生单：采购入库（采购订单一张 / 两张、到货单、红字参照采购退货单）、材料出库和产成品入库（生产订单，蓝字 / 红字）、调拨单（调拨申请单）、销售出库（发货单、红字参照退货单），另测无来源红字采购入库、材料出库、其他入库；每张核对明细、读取和 `ST_SNState`，删除后状态退回，个数不符 400、入库已在库 / 出库不在库 409；跑完选项写回。另有采购入库参照来料检验单、产成品入库参照产品检验单（现建报检、检验并审批）、材料出库参照领料申请单、同一张单据里带与不带序列号的行、销售出库分两个仓库生成两张且一张两行、批次存货按批号拆行、发货单已录序列号时部分出库（`stock_serials_more`）。没有对应数据或模块的步骤略过，PASS 的说明以「略过 N 步」开头，列出步骤和原因 |
| `stock-serials-bins` | 同一行既有序列号又有货位的单据（`stock_serials_bins`，账套准备与写回同上，仓库是货位仓库）：其他入库、其他出库、材料出库、采购入库（采购订单）、产成品入库（生产订单）、销售出库（已录序列号的发货单）新增 → 审核 → 弃审 → 删除，核对表头、表体、货位记录、序列号明细都没有了，货位结存、现存量、待入待出、`ST_SNState` 和来源累计数复原；限额领料生成的材料出库单撤回、连同限额领料单删除；货位结存不够退时删除 409，整单不变 |
| `stock-serials-update` | 修改单据时的序列号（`stock_serials_update`，账套准备与写回同上）：其他入库、其他出库、材料出库、调拨单、采购入库（采购订单）、产成品入库（生产订单）、销售出库（发货单，含 `reverify`）新建后用 `vouchers/update` 补录、替换、清空、改数量、增删行、只改表头，每步核对各行明细、已录个数 `iInvSNCount`、`ST_SNState` 和原有的序列号备注；改数量没给 `serials` 400，入库已在库、出库不在库、改仓库 409，被拒后单据不变；最后审核、弃审、删除。略过的步骤写在 PASS 说明里 |
| `mo-allocate-fixed-scrap` / `mo-allocate-aux` | 生产订单子件（`mo_alloc`）：自建母件和物料清单（固定用量 + 损耗率；或辅计量子件），建订单后数量 1 → 3：静态列不变，变动用量子件的数量、件数按比例重算，固定用量不变；然后全部删除。观察型用例，PASS 时说明带实测值 |
| `mo-generate-ato` / `mo-generate-bad` | ATO 生产订单参照销售订单生成（`mo_gen_ato`、`mo_gen_bad`，用造数步骤 `ato` 的固定数据，测试数据没有 `ato.*` 时 N/A）。ato：两行（不选配 2 个、选配 1 个）预演 200 `validate`、最大 MoId 不变 → 生成：只新增一张订单，响应 `lines` 2、`details` 按请求顺序（`source_line_id`、`cust_bom` false / true）、`allocates` 等于子件行数；订单行存货是普通 ATO 件 / ATO 模型，`OrdFlag` 1、`OrderType` 1、`OrderDId` 是销售订单行、`CustBomId` 0 / `ato.cbom_id`，需求跟踪键按 `Usp_MO_GenMoFromSo`（选配行是这一行销售订单，不选配行照需求跟踪方式）；子件按 U8 的展开：不选配行按普通 ATO 件的标准物料清单（第一层和虚拟件下都只取不选配的子件、虚拟件本身不进子件表），只有必选子件；选配行是选配结果里的末级子件；两行已下达数量（`iMoQuantity`）各加 2、1 → 第 1 行再生成「剩余 + 1」个：账套不许超计划下达（`mom_parameter.RlsOverPlanFlag` = 0）时 409「超过可生单数量」，允许时（U8 和桥都放行）只发预演、应 200 `validate`，回归不改这个参数；两种都核对没有新订单行、已下达数量不变 → 删除订单，记下 U8 是否退回已下达数量（观察型）。bad：缺 `mo_type`、未知字段、来源行重复、来源行不在订单上 400，别的订单里非 ATO 模型的行、未审核订单 409，最大 MoId 不变 |
| `sale-out-trim-multi` / `sale-out-trim-compensate` / `dry-sale-out-lines` | 销售出库按行部分生单与预演（`sale_out_trim`）：multi 自建 3 行订单、两个仓库的发货单（A 2、B 1 / C 1）只出 A 1，只生成一张一行的出库单，累计出库 1 / 0 / 0，删除后回 0；compensate 在货位仓建发货单后用 SQL 给自建发货行写货位，按行出 1：出库单一行、数量 1、带发货行的货位和一条货位记录，删除后累计出库、货位存量和现存量回到生成前；dry-sale-out-lines 自建 2 行发货单（2、1）对第 1 行发 `dry_run: true` 按行出 1，断言预览含 1 张 `sale_out`（1 行数量 1）、无 `not_previewed`、库里无出库单且 `fOutQuantity` 保持 0 / 0。挑不到数据记 N/A |
| `sale-out-lines-warehouse` / `sale-out-lines-short-other` / `sale-out-lines-oracle` / `sale-out-lines-status` / `sale-out-over-dispatch` / `sale-out-lines-qa` | 销售出库按行生单（`sale_out_lines`，自建订单、发货单，自删）。warehouse（独占，临时改 `ST.bCanModifySaleoutWh`）：关闭时换仓库 409、写原仓库预演 200；打开后仓库不存在 400、换到冻结的仓库预演 409、两个仓库指定单号 409，同一发货行分到两个仓库各 1 个得到两张出库单，审核、弃审、删除每步核对两个仓库的现存量和待出库。short-other（独占，临时关闭 `ST.bSaleOutCheck`）：第 2 行的仓库没有现存量，整单 409，只出第 1 行 200。oracle：同一发货单预演整单（`MakeOutVouch`）和按行出全部（`Insert`），出库单头体除主键、单号、条码、时间、校验值（`cCheckSignFlag`）类的列外逐列相同。over-dispatch（独占，临时改 `ST.bOverDispOut` 和存货 `fOutExcess`）：2 个出 3 个，选项打开、上限 0.5 时不给 `allow_over_dispatch` 409，给 `true` 200、再出 1 个 409；给 `true` 但选项关闭或没有上限时 409。qa：用 SQL 把自建发货行标成需要发货检验 → 409，去掉标记后 200 |
| `compose-sale-out-lines` / `compose-sale-out-lines-bin` / `compose-sale-out-lines-neg` | 销售出库按行生单参与组合写入（`compose_sale_out`）：自建订单、发货单，「按行出 1 → 审核」一个事务，核对出库单行、审核人、累计出库、现存量（bin 另核对货位记录与货位存量），「弃审 → 删除」一个事务后全部回到生成前；neg 在审核后接 `compose/fail`，两轮核对触及的表无残留，且出库单、累计出库、现存量、货位存量与生成前相同（只在测试通道跑）。挑不到数据记 N/A |
| `compose-sale-out-lines-red` | 红字销售出库按行生单参与组合写入（`compose_sale_out`）：发货单 2 个全部出库并审核，退 2 个（未开票），参照退货单「按行只出 1 个 → 审核」一个事务，核对出库行 −1、退货行累计出库 −1、现存量 +1，「弃审 → 删除」一个事务后全部回到生成前 |
| `compose-sale-out-recode` / `compose-sale-out-recode-neg` / `compose-sale-out-recode-refuse` | 按旧单号重新生成销售出库单（`compose_sale_out_code`）：已审核的出库单「弃审 → 删除 → 重新生成（`ccode` 为旧单号、`code_to_head`，同时给出库日期、备注和文本 / 数值 / 日期列的 `cdefineN`、`chdefineN`）→ 审核」一个事务，核对新主键、同单号、各字段和条码读回、审核人、累计出库、现存量，再「弃审 → 删除」回退；neg 在货位仓库重新生成时不给货位，审核一步被 U8 拒绝（挑不到货位仓库的存货时在审核后接 `compose/fail`），旧单逐字段与事务前相同；refuse 指定他单单号 409 `code_taken`、没有取过的流水号 409 `code_unissued`，旧单不变。编号规则为完全自动编号时 recode 核对 409 `code_auto_only`，refuse 记 N/A。挑不到数据记 N/A |
| `compose-sale-out-code-to-head` | 销售出库生单只给 `code_to_head`（`compose_sale_out_code`）：预演表头里该列等于预演单号且不落库，正式生成（带幂等键）、重放同一张，库里该列等于单号，删除后回退。账套没有放得下单号的文本 `chdefineN` 记 N/A |
| `gl-controlled-ar-option` / `gl-controlled-ap-option` | 总账选项 `bUseYSKM` / `bUseYFKM`（`gl_controlled`）：用只受应收（应付）控制的末级科目新建转账凭证，选项关时桥 400「…受控科目，总账凭证不能使用」，开时 U8 接受 200（回读该科目行 `bvalueedit`、`coutsysname`）；恢复时作废删除新建的凭证（结果不明时按摘要 + 当天 + 该科目找回），选项按原值逐字写回（NULL 仍为 NULL）并回读核对。选项行不是一行或挑不到科目记 N/A |
| `purchase-in-red-nosrc` | 无来源红字采购入库（退库）：「普通业务必有订单」打开或关闭都新建（该选项只拦蓝字，同 U8 客户端），核对数量为负、可删除；结果里记选项状态 |

### 新单据类型与写入、总账冲销与取消记账、经营管理报表、写入策略

写入用例只在桥 `testAccounts` 里的账套真做，其他账套登录前 403、记 N/A；对应的 `*-test-only` 用例反过来核对非测试账套上的 403，账套是测试账套时记 N/A。

| 名字 | 做什么 |
| --- | --- |
| `ap-refund-cycle` / `ar-refund-cycle` | 供应商退款 AP48、客户退款 AR49（`arap_refund`）：给 `ap_master` / `ar_master` 新建 100.00 的退款单 → 回读模板 `VT_ID`、条码 `||ap48|` / `||ar49|` + 单号、表头表体金额为正、`iType=0`、`bPrePay=0`；`vouchers/load` 可读，同一 id 按付款单 / 收款单读 404 → 改摘要 → 审核（往来明细行金额为负）→ 已审核删除 409 → 弃审 → 删除 → 读取 404。账套没有应收 / 应付受控科目记 N/A |
| `refund-voucher-cycle` / `ar-refund-voucher-cycle` | 退款单制单（`refund_voucher`）：给 `ap_master` / `ar_master` 新建 100.00 的退款单并审核 → `arap/voucher` 制单 → 响应和总账都是 2 行一张凭证：往来科目红字 −100.00、结算科目 +100.00，供应商退款都在借方（类别「收」）、客户退款都在贷方（「付」），每行带本单来源（`AP`/`48` 或 `AR`/`49`、单号），往来行辅助项是本单往来单位；表头 `cPzID` 和原始往来明细全部回写 → 再制单 409 → `arap/voucher/delete` 后总账、往来明细、表头都不再引用外部业务号 → 弃审 → 删除。账套没有应收 / 应付受控科目记 N/A |
| `ia-estimate-cost-cycle` / `ia-estimate-cost-refused` | 存货核算暂估成本录入 `ia/estimate_cost`（`ia_estimate`，第二级写入，可选，只在测试账套通道）：挑一行未记账、未结算、已有单价和金额的普通采购入库单行 → 预演（rollback，读回不变）→ `expect` 写错 409 → 单价加 0.01 写入（响应 `previous` 等于改前、金额按单价 × 数量取整，读回单价 = 暂估单价、金额 = 暂估金额、价税合计 = 金额 + 税额）→ 按 `previous` 再调一次，读回与用例之前逐列相同；非测试账套 N/A。`-refused`：不合法的请求 400（任何通道），已记账 / 已结算 409、不存在 404（带 `dry_run`） |
| `fa-change-cycle` / `fa-change-impairment` / `fa-change-unsupported` / `fa-change-new-card-refuse` / `fa-change-refused` / `fa-change-period-closed` | 固定资产变动单新增 `fa/changes/create`（`fa_change`，可选）：原值增加再减少回到原值（预演、响应、新版本、变动单行、原值逐项核对）、计提减值准备 0.01（类型 11，没有反向，留给快照还原，只在测试账套的快照里跑）、没有开放的变动类型（3、12、13）409 `state_mismatch`、本期新增的卡片 409、不合法请求 400 与不存在的卡片 404、固定资产当前期间已结账 409 `period_closed`（没有已结账期间 N/A）。写标签 `arc:fa_card`、`fa:change` |
| `fa-change-types` / `fa-change-types-amount` | 固定资产变动单的其余开放类型（`fa_change_types`，可选）：types 跑使用状况（4）、使用年限（6）、折旧方法（7）、类别（10），amount 跑累计折旧（5）、净残值（9）。每个类型按 SQL 挑卡片（当前版本、未减少、资产编号唯一、本期之前录入、单部门，同一用例里各类型用不同的卡片）和变动后的值（使用状况只改到计提折旧的状况；折旧方法、累计折旧、净残值只挑在计提折旧且非工作量法的卡片；累计折旧现值取 `fa_DeprTransactions`，做过累计折旧调整的卡片不用于类型 5、9）：编码类先发不存在的编码 400、预演、做变动单、回读新变动单和当前版本、卡片对应列等于请求值（累计折旧不在 `fa_Cards` 上，按变动单记的变动后内容核对）、同样的值再给一次：4、6、7、10 预演 409「变动后内容与变动前相同」，5、9 真发一次应 409 `u8_rejected` 且不多变动单。部分类型挑不到卡片时说明里列出，全部挑不到 N/A；变动单没有撤销，留给快照还原。写标签同上 |
| `fa-change-work` | 固定资产变动单的工作量类型（`fa_change_work`，可选）：挑一张本期之前录入、在计提折旧、当前方法不按工作量计提的卡片（条件同上），7 改为账套里按工作量计提的方法（`work_total` 1000、`work_unit` 小时、`work_done` 10），再 8 把工作总量调整为 1001。每步先预演（版本数、变动单数不变）再做，回读新变动单（类型、期间、版本）；卡片当前版本的折旧方法、工作总量（`dblCanWork`）、单位核对；累计工作量（`fa_WorkLoad` 当前年度 `iyear` 行的 `dblWorkT<当前期间>`）在 8 前后不变，说明里记下 U8 是否保留了 `work_done`。账套没有按工作量计提的方法、挑不到卡片 N/A；变动单没有撤销，留给快照还原。写标签同上 |
| `fa-card-cycle` / `fa-card-period-refuse` / `fa-dispose-refused` / `archive-read-equipment` / `equipment-create` | 固定资产与设备台账（`fa_eq`、`fa_eq_more`，可选）。账套没启用固定资产或设备、或当前期间已结账时记 N/A。固定资产用例的登录日期取固定资产当前期间的可写日期（`AccInformation` FA `dWritableDate`）；新卡片照抄最新一张在役单部门卡片的类别、增加方式、使用状况、折旧方法、部门（都是末级），开始使用日期取上个月 1 日，币种不传（本位币）。card-cycle：预演（最大 `sCardID` 不变）→ `archives/create fa_card`（`code` 是资产编号，响应 `code` 是卡片编号）→ 读取（资产编号一致、录入日期在当前期间）→ `archives/delete`（撤销本期新增）→ 读取 404；中途失败按卡片编号撤销。period-refuse：登录日期取本年度更早的已结账期间 → 409，卡片表不变。dispose-refused：变动单、资产减少不在 API 里（在 U8 客户端做），`vouchers/create` 的 `fa_change` / `fa_dispose`（未知单据类型）、`vouchers/load fa_change`、`archives/update fa_card` 都 400（不限错误码，带 `dry_run`、不存在的卡片编号）。archive-read-equipment：列表、读取、`keys_only`、`code_prefix`，没有设备 N/A。equipment-create：预演、新增 `ZZ` 开头的设备、读取，修改 / 删除 400；新设备留给快照还原（API 没有设备删除） |
| `fa-card-edit` | 固定资产卡片修改（`archives/update fa_card`，桥的受控 SQL，`fa_card_edit`，可选）。自建一张本期新增的卡片（同 card-cycle，当前期间已计提折旧时 N/A）：预演（rollback，读回仍是原值）→ 带 `expect` 改 `name`、`spec`、`location`（响应 `fields`、`previous`）→ 读回新值 → 同一个 `expect` 再改 409 `state_mismatch`（`detail.current` 是新名称）→ 把 `previous` 原样当 `fields` 改回 → 读回与最初一致；价值字段 400、名称为空 400、不存在的卡片 404（带 `dry_run`）；全程卡片表最大 `sCardID` 和资产编号的版本数不变；结束按卡片编号撤销本期新增。全版本写入的判断（版本不一致 409、回读）由桥自检覆盖 |
| `list-ap-refund` / `list-ar-refund` | 退款单只读：列表行数与 SQL 一致，`vouch_type`、所属系统对，按单号过滤、读取；同一 id 按付款单 / 收款单读 404。没有这类单据记 N/A |
| `dispatch-update-add-line` / `dispatch-update-add-over-remain` / `dispatch-update-add-other-so` | 发货单修改新增行（`dispatch_add`）：挑不管货位的仓库里可用量 >= 4 的简单存货，自建 2 行销售订单（各 2 个）并审核，参照第 1 行生成发货单 2 个（不审核）。add-line：`op=add` 新增订单第 2 行 1 个 → 200、`lines=2`，`vouchers/load` 2 行，新行数量、仓库、金额对上，订单行累计发货第 1 行不变、第 2 行 +1 → 删除发货单后两行回到原值；over-remain：新增 3 个（只剩 2）→ 409 / 400，发货单仍 1 行、累计发货不变；other-so：另建一张同客户的订单，加它的行 → 400，发货单和两张订单的累计发货不变。自建自删，挑不到数据记 N/A |
| `dispatch-hdefine-update` | 未审核发货单修改表头扩展自定义项再审核（`dispatch_hdefine_update`）：按列目录查 `DispatchList_extradefine` 的 `chdefine1`–`4`（账套没有的列跳过并在说明里写明，四列都没有记 N/A），按列类型各编一个值（文本 `DEMO-` 加随机、截到列宽；整数列和小数位为 0 的数值列 2，其余数值列 1.5；日期今天）→ 在不管货位、可用量 ≥ 4 的仓库自建 1 行订单（审核），参照生成发货单（不审核），这些列都是空 → 拒绝：账套没有的一列 `chdefineN`（编号最大的）400「账套没有扩展自定义项」，列值仍空 → 预演：`dry_run=true`，`docs` 的发货单表头读回各列、库里仍空 → 正式（带幂等键）：同一张发货单，库里和 `vouchers/load` 的表头读回各列 → 同一键同一正文重放：同一张，修改系统时间 `dmodifysystime` 不变（账套没有该列时注明）→ 只给空串的一列（空值等于没给、没有别的修改）400，列值不变 → 审核预演：`dry_run=true`、仍未审核 → 审核：库里审核人等于响应的 `verified_by`，列值不变 → 弃审、删除发货单、弃审删除订单。清理前按订单行对账（生单、审核响应 504 或超时时，未登记的发货单补删、已审核的补弃审），清理后按对账到的每张发货单核对表头行、扩展表行都没有。发货单启用审批流（审核 409 `workflow_enabled`）时不做审核并注明。 |
| `sale-out-nosrc-update` | 来源库存的销售出库单修改（`sale_out_nosrc_update`）：账套启用了销售管理（`SA.dSaleStartDate` 非空）或 `ST.bSAcreat` 打开时记 N/A；否则在不管货位的仓库里无来源新建 1 行 2 个 → 一次修改改表头备注、数量 2 改 1、加 1 行 1 个（响应 `lines` 2，两行都不挂发货单行，来源库存、普通销售、VT 87）→ 删掉新加的行（`lines` 1）→ 换仓库 409「不能修改销售出库单的仓库」（只有一个可用仓库时略过）→ 读取 → 删除 → 读取 404。挑不到数据记 N/A |
| `sale-out-nosrc` / `dry-sale-out-nosrc` | 无来源销售出库新增（`sale_out_nosrc`，可选）：账套启用了销售管理（`SA.dSaleStartDate` 非空）或 `ST.bSAcreat` 打开时核对 409 `state_mismatch` 和表头最大主键不变；否则新建 1 行 1 个（`cSource=库存`、`cBusType=普通销售`、`VT_ID` 87、没有 `iDLsID`）→ 审核 → 弃审 → 删除 → 读取 404。预演版同一正文带 `dry_run`：允许时 200 rollback、`docs` 有新单、最大主键不变，禁止时 409。回归从不改账套选项 |
| `list-sale-return-apply` / `load-sale-return-apply` / `sale-return-apply-write-refused` | 退货申请单只读（`return_apply`，可选）：列表行带 `line_count`、数量 ≤ 0，`keys_only` 一致，按单号搜到；读取第一张，行数与 `line_count` 一致，`state.verified` / `closed` 与列表一致，单据追溯向上一跳、向下一跳（行带 `iDLsID` 时有发货单 → 退货申请单的边）；把它当生单目标在登录前 400。没有申请单记 N/A |
| `sale-return-apply-shared` | 两个申请行挂同一发货行（`return_apply_cycle`）：审核后逐行关闭、打开（全部行关闭时表头关闭）→ 一次生成一张退货单（1、0.5）→ 整单关闭后超过可申请数量 1 个的新申请 409 `state_mismatch`、恰好等于的 U8 接受 → 打开、删退货单、弃审、删申请，累计列回到原值。没有数据记 N/A |
| `sale-return-apply-cycle` | 退货申请单写入（`return_apply_cycle`）：挑可申请、可退数量都 ≥ 2 的已审核蓝字发货行 → 新建申请 2（行数量 −2，挂发货行）→ 改成 1 并参照同一发货行加一行 → 删掉加的行 → 审核 → 整单关闭（生单 409）、打开，按行关闭、打开 → 参照申请生成退货单 1（`irtnappid` / `crtnappcode` 指回申请，申请行 `fretqty` −1）→ 退货单还在时弃审申请 409 → 退货行改 0.5、改 2（409）、改回 1（`fretqty` 跟着变）→ 加一条参照发货行的行后删掉挂申请单的行（`fretqty` 回 0）→ 删退货单 → 弃审 → 删申请。发货行、订单行的累计数全部回到原值。没有数据记 N/A |
| `sale-quote-cycle` | 销售报价单写入（`sale_quote_cycle`）：用 `sale_master` 的客户、销售类型、部门、业务员、存货新建报价单 2 行（各 4）→ 读取（单号非空、2 行）→ 一次修改：第 1 行改成 3、删第 2 行、加 1 行 2 个 → 审核 → 已审核时删除、修改 409 → 参照第 1 行生成销售订单 2 个（订单行 `iQuoID` / `cQuoCode` 指回报价单行，报价单行 `fdhquantity` 2）→ 再要 2 个（只剩 1）409 → 有订单时弃审报价单 409 → 删订单（`fdhquantity` 回 0）→ 弃审 → 删报价单 → 读取 404 |
| `sale-red-from-blue` | 红冲蓝字销售发票（`sale_blue_red`）：在不管货位、可用量 ≥ 4 的仓库自建订单 3（审核）→ 发货单 3（审核）→ 蓝字发票 3。蓝票未复核时红冲 409 → 复核蓝票 → 红冲 4 个 409 → 红冲 1 个：`bReturnFlag=1`、同发票类型、合计 −1、1 行且 `iSBVID` 指回蓝字行 → 再红冲 3 个（只剩 2）409 → 红票日期早于蓝票 400 → 已被红冲的蓝票弃复、删除 409 → 红票复核、弃复、删除 → 蓝票弃复、删除，再删发货单、订单。蓝票复核又弃复后删除 409 时（同 `invoice-generate`）蓝票、发货单、订单留给快照还原，仍记 PASS 并注明。桥对发货 / 订单累计数的回写只记审计，用例不断言 |
| `sale-red-from-blue-edit` | 红冲发票的金额、扩展自定义项和修改（`sale_red_invoice_edit`）：自建订单、发货单、蓝字发票 3 个并复核 → 红冲 1 个，行 `isum`、表头 `chdefineN`、表体 `cbdefineN`（账套有列时）→ 改成 4 个 409 → 改成 2 个并改备注，`iSBVID` 不变 → 新增行 400 → 改价税合计 → 日期早于蓝字 400（当月 1 日不查）→ 删除，扩展自定义项行不留。蓝字链清理同 `sale-red-from-blue`。可选 |
| `sale-red-invoice-advance` | 红字先开票（`vouchers/create` 表头 `red`，`sale_red_invoice_edit`）：新增 2 个 → 核对红字、`iDisp=0`、没有退货单 → 改数量、单价、备注 → 复核，U8 生成退货单 → 弃复，退货单不在 → 再改数量 → 删除。可选 |
| `sale-invoice-advance-cycle` | 独占，临时改 `SA.bMustSO_ptxs`、`SA.bMustSO_thbydd`，结束按原值改回：都打开时红字先开票 409 → 关掉前者，蓝字先开票新增两张、删第一张，第二张改数量并改成第一张的单号 → 复核（U8 生成发货单）→ 弃复 → 删除。可选 |
| `voucher-tax-fix` | 销售发票行税额拆分修正（`tax_fix`）：在不管货位、可用量 ≥ 4 的仓库自建订单 2（审核）→ 两张发货单各 1（审核）→ 一张蓝字发票参照两张发货单（2 行）→ 复核 → 末行无税金额超过价税合计 400 → 预演（末行无税金额移 0.01）库里不变、`detail.lines` 给出目标值 → 正式：末行 `iMoney` 为目标值、`iTax = iSum − iMoney`、本币同原币，数量、价税合计、四个单价不变，另一行不变 → 同一请求重发 `changed=false` → `expect` 用旧值改回 409 `expect_mismatch` → 应收审核后改回 409 `state_mismatch` → 应收弃审 → 改回后与开始时完全相同 → 弃复、删除发票，弃审删除发货单、订单。发票复核又弃复后删除 409 时（同 `invoice-generate`）发票、发货单、订单留给快照还原，仍记 PASS 并注明 |
| `voucher-tax-fix-closed` | 销售发票行税额拆分修正（销售管理已结账月份拒绝）：挑现存销售管理已结账月份（`GL_mend.bflag_SA`）里未作废、未应收审核、无应收明细、未制单的蓝字销售发票，对合法可调 0.01 的一行分别发预演与正式 `tax_fix` → 均 409 `period_closed`（`field=id`），回读发票行不变；没有符合条件的发票 N/A，不开关结账 |
| `sale-invoice-multi-dispatch` | 一张销售发票参照多张发货单（`invoice_multi`，正文 `sources`）：在不管货位、可用量 ≥ 4 的仓库自建订单 4（审核）→ 参照生成发货单 A、B 各 2（审核）→ 拒绝：同一张发货单列两次 400、B 行开 3 个（只剩 2）409、A 的来源下列 B 的行 400，两行累计开票不变 → 预演 A 行 2 个 + B 行 1 个：`dry_run=true`，累计开票和指向两行的发票行数不变 → 正式同一正文：`source_id`=A、`source_ids`=[A, B]、`lines`=2，发票两行数量 2 / 1（B 部分开票）、`cbdlcode` 各是自己的发货单号；账套有 `SaleBillVouchs_extradefine.cbdefine1` 时带一个数值（2.15 / 0.95），库里和 `vouchers/load` 都读回同值（没有该列时不带并注明）→ A 行累计开票 +2、B 行 +1 → 删除发票、回读已删、累计开票回到原值 → 弃审删除发货单、订单。发票不复核。第一次失败先看审计「发票行核对」 |
| `sale-invoice-red-out-link` | 退货行销售发票关联红字销售出库（`invoice_red_out_link`，可选，须桥开启 `allowMixedReturnInvoices`，否则 N/A）：自建订单 4 → 原蓝字发货 2 + 原蓝字出库 2 + 原蓝字发票 2（原蓝字出库 `fSettleQty=2`）→ 新蓝字发货 2 + 新蓝字出库 2 → 参照原蓝字发货生已开票退货单 1（`bneedbill=1`）并审核，SQL 把退货行 `DispatchLists.isaleoutid` 写成原蓝字出库行（模拟 U8 客户端）→ 生成红字出库 −1 → (a) 蓝红混开发票：蓝字行连新蓝字出库、退货行连红字出库、红字出库 `fSettleQty=-1`、原蓝字出库仍为 2；(b) 删除后蓝红出库均回 0；(c) 独立红字发票（`source_type=sale_return`）同断言及删后恢复；(d) 删掉红字出库后混开与独立红票的退货行 `isaleoutid` / `cbsaleout` 均为空、原蓝字出库仍为 2；每张发票经 `vouchers/parity`（P02）复查，最后倒序清理 |
| `sale-invoice-sum` | 蓝字销售发票参照发货单指定价税合计（`invoice_sum`，行上 `isum`）：在不管货位、可用量 ≥ 4 的仓库自建订单 2（含税单价 1，审核）→ 参照生成发货单 2（审核）→ `isum` = round(2 × 发货行含税单价 × 1.003, 2)（与发货金额不同）→ 拒绝 `isum` 3 位小数 400，累计开票和指向该行的发票行数不变 → 预演同一正文：`dry_run=true`，两者不变 → 正式：发票一行 `iQuantity`=2、`iSum`=请求、`iTaxUnitPrice`=isum / 2（6 位或 U8 单价位数，容差 0.000001）、`iMoney` + `iTax` = `iSum`；列目录里合用的表体 `cbdefine1`–`3`（1.5 / 2 / 3，整数列只带整数）和表头文本列 `chdefine1` 一并带上并从扩展表读回（没有时不带并注明）→ 累计开票 +2 → 删除发票、回读已删、累计开票回到原值 → 弃审删除发货单、订单。发票不复核。第一次失败先看审计「价税合计」 |
| `sale-invoice-rate` | 蓝字销售发票参照外币发货单指定汇率（`invoice_rate`，表头 `iexchrate`；没有外币时 N/A）：在不管货位、可用量 ≥ 4 的仓库自建外币订单 2（币种取账套可用的外币，含税单价 100、汇率 7.1，审核）→ 参照生成发货单 2（审核，汇率 7.1）→ 汇率 0 被拒 400，累计开票和发票行数不变 → 不给汇率：发票汇率 7.1、本币 = 原币 × 7.1，删除 → 预演汇率 7.1357：两者不变 → 汇率 7.1357：表头是它，原币各列与不给时相同，本币单价、无税金额、税额、价税合计按它折算，删除 → 汇率 7.1357 加 `isum` 200.6：两个都是请求值，本币按它折算，删除 → 累计开票回到原值 → 弃审删除发货单、订单。每张发票自动复查 `vouchers/parity`。发票不复核。第一次失败先看审计「本币核对」 |
| `dispatch-gen-line-bdefine` | 发货单参照销售订单生单的表体扩展自定义项（`dispatch_line_bdefine`）：按列目录查 `DispatchLists_extradefine` 的 `cbdefine5` / `6` / `7`（账套没有的列跳过并在说明里写明，三列都没有记 N/A），按列类型给两行各编不同的值（文本截到列宽、数值 3 / 4、日期今天 / 昨天）→ 在不管货位、可用量 ≥ 4 的仓库自建 2 行订单（各 2 个，审核）→ 拒绝：账套没有的一列 `cbdefineN`（编号最大的）400「账套没有扩展自定义项」，挂两条订单行的发货单行仍为 0 → 预演：`dry_run=true`，发货单行仍为 0，`docs` 的两条发货单行（按 `iSOsID`）各读回自己的值 → 正式（带幂等键）：`lines`=2，库里（按 `iDLsID`）和 `vouchers/load` 各行读回自己的值、没有串行 → 同一键同一正文重放：同一张发货单，发货单行仍为 2 → 删除发货单、弃审删除订单。清理前按用例自己的订单行对账（响应 504、没给 id、预演误落库的发货单也删），清理后按订单行和记下的 `iDLsID` 核对发货单行、扩展表行都没有。请求明确给出各列，不依赖 U8 从订单行抄 |
| `dispatch-gen-unit` | 发货单生单、修改与变更指定销售单位（`dispatch_unit`，可选）：挑不管货位、可用量 ≥ 4 的固定换算（`iGroupType=1`）可销售存货，自建 2 行主单位订单并审核 → 拒绝他组单位 400（`lines.0.cunitid` / `sources.0.lines.0.cunitid`）→ 生单指定同组另一单位，核对发货行单位、换算率、精确 6 位件数、不变的数量与金额、`vouchers/load` 读回、订单行单位不变及 `iFHQuantity` / `iFHNum` 回写 → 未审核修改：拒绝他组单位与纯空白 `cunitid` 400，`op:update` 换回主单位 + `op:add` 第 2 行带另一单位并核对，再换回另一单位并删第 2 行 → 审核后 `vouchers/change`：无下游换单位与加删行核对发货行与 `iFHNum`；有未复核销售发票时变更单位 409 后删票；生成销售出库单核对 `rdrecords32` 的 `cAssUnit`、`iinvexchrate`、`iNum`，审核出库单后变更单位 409 → 倒序删除全部单据并核对订单行 `iFHQuantity` / `iFHNum` 归零 |
| `dispatch-multi-order` | 一张发货单参照两张自建、业务员不同的销售订单（`dispatch_multi_order`）：预演后累计发货不变，`head` 给了业务员时用给的 → 生成：`source_ids`、表头订单号和业务员是请求里的第一张，不带来源订单的变更人和系统条码，每行是自己的订单 → 同一幂等键重放是同一张 → 修改 → 审核 → 变更 → 生成销售出库，每行指向自己的订单行 → 删出库、弃审、删发货单，每步核对两张订单行的累计发货，最后归零 |
| `dispatch-multi-order-refuse` | 发货单参照多张销售订单的拒绝：第二张超过剩余 409；客户、部门、税率、现款结算标志不同 409，`detail.fields` 列出字段；来源重复、行不属于所在来源 400；核对之后、保存之前第二张订单被别的会话发完 409；都没有生成单据 |
| `dispatch-multi-order-perm` | 受限操作员没有第二张订单存货的数据权限时 403，授权后越过；他缺销售订单查询权限时只核对功能权限的 403，记 N/A |
| `purchase-in-from-arrival` | 采购入库参照到货单（`pu_arrival_in`，可选）：订单 2 → 审核 → 到货 2 → 审核 → 入库 3 个 409 → 带 `lines` 入库 1：来源 `采购到货单`、`ipurarriveid` 指回到货单、1 行、到货行 `fValidInQuan` +1 → 审核 → 弃审 → 删除（回 0）→ 整单生成（数量 2、`fValidInQuan` 2）→ 删除回 0，倒序清理。「普通业务必有订单」开关两种状态都能跑 |
| `purchase-aux-chain` | 浮动换算率存货（自由项 1 有档案值时带自由项），自建单位组、单位、存货（`pu_aux`，可选）：订单 10（件数 4）→ 到货 6 → 审核 → 入库 4 → 参照到货单退 2、改 1、删除 → 拒收 1（件数 0.5）→ 删除 → 参照订单退 3（件数 1）→ 删除；每步核对单据行的件数、换算率和来源的累计数量、件数，删后归零 |
| `purchase-aux-free` | 浮动换算率、自由项存货的无来源采购退货单；账套不要求普通业务必有订单时另做无来源到货单 |
| `purchase-aux-rounding` | 换算率 3 的固定、浮动换算存货各一种，件数除不尽：到货、退货的新增、修改、删除和拒收都能保存，累计件数只差 U8 的舍入 |
| `purchase-qty-rounding` | 到货、退货、拒收数量的小数位多于账套设置（`iStrsQuanDecDgt`）：新增、修改、删除都能保存；来源的累计数，到货、退货是舍入后的数，拒收是原数 |
| `purchase-red-multi-source` | 采购退货单参照两张到货单（修改时新增第三张的行）、两张采购订单，到货拒收单参照两张到货单：核对 `source_ids` 和各来源累计数，删后归零 |
| `purchase-in-multi-order` | 采购入库、到货单各参照两张采购订单（`pu_multi_source`，可选）：预演后累计数不变 → 生成：`source_ids`、表头订单号是第一张、每行指向自己的订单、累计数 1 / 2 → 修改新增第三张订单的行 → 审核、弃审、删除归零；另一家供应商的订单合单 409（`field` 为 `sources.1`） |
| `purchase-in-multi-arrival` | 采购入库参照两张到货单：表头到货单号、主键、订单号为空，每行指向自己的到货行 → 审核、弃审、删除 → 参照一张生成后修改新增另一张的行，表头改为空 → 删除 |
| `purchase-in-multi-return` | 红字采购入库参照两张采购退货单（`pu_receipt_edit`，可选，单据自建）：每行指向自己的退货行 → 改数量、单价、备注 → 改数量、新增行超过退货数量 409 → 删行、重新新增该行、删除；再参照一张退货单生成，修改时新增另一张的行 → 删除，每步核对退货行 `fValidInQuan` |
| `purchase-in-foreign-edit` | 参照外币采购订单生成的入库单（`pu_receipt_edit`，可选）：改数量、原币单价、本币单价、税率，核对原币与本币金额；账套没有按乘法折算的外币时 N/A |
| `purchase-in-multi-reject` | 采购入库参照两张来料不良品处理单（`pu_receipt_edit`，可选，单据自建）：改备注和自定义项，改数量、删行 400 → 删除，核对 `BFLAG` |
| `purchase-in-multi-check` | 采购入库参照两张可入库的来料检验单各 1 个：检验单累计入库各加 1 → 审核、弃审、删除后还原；挑不到 N/A |
| `arrival-close` | 到货单关闭、打开（`arrival_close`，可选）：订单 2 → 审核 → 到货 2 → 未审核关闭 409 → 审核 → 关闭预演（`mode=rollback`，状态不变）→ 整单关闭：响应 `closed`、`closed_by` 等于表头 `ccloser`，表头 `dclosedate`、各行 `cbcloser` / `dlineclosedate` 都有值 → 再关 409 → 整单打开：全部清空，倒序清理（中途失败先打开） |
| `arrival-close-lines` | 到货单按行关闭、打开（同上，可选）：两行订单 → 审核 → 参照两行生成到货单 → 审核 → 只关第一行（`line_ids`）：响应和回读都是第一行关闭、第二行和表头未关 → 该行再关 409 → 只打开该行：全部未关闭。关闭请求失败但回读已关闭（如 504）也先整单打开再清理 |
| `purchase-settle-manual-partial` / `purchase-settle-rd-offset` / `purchase-settle-inv-offset` | 采购手工结算（`pu_settle_manual`，测试账套，可选）。partial：蓝字入库 2 → 审核 → 发票 2 → 采购复核 → 预演结算 1（200，没有结算行）→ 配对结算 1：入库行、发票行各已结算 1，没有结算日期，金额是发票的一半，入库行 `iPrice` / `iUnitCost` 不变 → 结算 2 个 409 → 删除后全部回 0。rd-offset：蓝字 +1、红字 −1 入库对冲，各已结算 ±1、没有发票行。inv-offset：蓝字、红字发票对冲（红票经 `PuInvRed`），各已结算 ±1，行和表头写结算日期，入库行已结算数不变，删除后清掉日期。入库来源随「普通业务必有订单」：开时红字链路走订单 → 到货 → 蓝字入库 → 退货单 → 红字入库。挑不到数据或结算月以前有采购未结账的月份记 N/A |
| `purchase-settle-manual-foreign` / `-divide` / `-booked` / `purchase-settle-offset-foreign` | 外币手工结算（`pu_settle_foreign`，测试账套，可选）。同一组入库行、发票行先由 U8 自动结算、删除，再手工结算，结算单、结算行、入库单、发票、存货、`ST_RdRecords_bak` 逐列比对（主键、单号、时间戳除外），一次和分两次结清都比：同汇率、异汇率、普通发票、金额除不尽的尾差；`-divide` 现建币种、单据建好后改成除法折算；`-booked` 把入库行标成已记账。offset：两个汇率、两种币种的红蓝入库 / 发票对冲和跨币种配对，删除后还原 |
| `purchase-settle-manual-tier1` | 手工结算是第一级写入：非测试账套上用不存在的行预演手工结算，过了分级到行校验 400 / 409 为 PASS，403 `test_account_only`（第二级闸门）FAIL |
| `purchase-settle-manual-replay` / `arap-exchange-gain-replay` | 重做比对（`settle_replay`、`exgain_replay`，准备步骤 `replay_prep`；可选，账套须在桥的 `testAccounts` 里；不补偿，准备和重做的改动都留给快照还原）。准备只用本服务的接口：`periods/close` 按 U8 倒序取消结账（同期先取消依赖它的模块，总账最先），已记账的凭证先取消总账结账再逐次 `gl/vouchers/unpost`，`unsign`、`unverify` 后 `arap/voucher/delete`，已应付审核的采购发票 `vouchers/verify` `arap_unverify`；任一步被拒记 N/A。settle：配对、红蓝入库对冲、红蓝发票对冲、多张发票四种形态各挑一张 U8 做的结算单（未经存货核算、发票本位币且没有核销等处理、此前各月采购已结；要准备得少的优先，每种最多试 20 张：发票带的凭证在总账里读不到、对应多张或已作废的只读预查后跳过，准备或删除被拒的也换下一张，都不能用时按原因列张数），准备后快照，`vouchers/delete`，按同一结算日期和行重做，表头、结算行、入库行已结算数量与单价、发票结算日期都与原单一致；四种都挑不到记 N/A。exgain：本年度最近一次应收汇兑损益（单一外币、单据类型都是桥做的），之后还有核销等处理的客户、该币种在登记日期之后还有往来的客户（桥按当前余额算）跳过；准备（取消应收与总账结账、取消原凭证）后快照，按处理号取消，用同一币种、客户、登记日期和缺省调整汇率重做，9M 行和单据余额一致；再以同一损益科目、凭证类别、制单日期制单，分录按科目、客户合计一致。只做应收。汇兑损益取消仍只限测试账套，账套不在 `testAccounts` 里时取消 403 记 N/A |
| `gl-voucher-reverse-cycle` / `gl-voucher-reverse-bad-body` | 总账红字冲销（`gl_reverse`）：同 `gl-post` 新建、审核、记账一张转账凭证 → 预演冲销（validate）→ 冲销：响应带 `reversal_of` 和非空 `out_no`，红字凭证日期同原凭证、未审核未记账、行数和科目相同、借贷取负、摘要以 `[冲销yyyy.MM.dd 类别-NNNN号凭证]` 开头、`blue_out_no` 等于原凭证的外部号 → 再冲销原凭证 409 `state_mismatch`，冲销红字凭证 409（未记账）→ 红字凭证作废、删除、读取 404。已记账的原凭证留给快照还原。N/A 条件同 `gl-post`。bad-body：不带 `sign` / `no` 登录前 400 |
| `gl-voucher-copy` / `gl-voucher-copy-ar-origin` / `gl-voucher-copy-void` / `gl-voucher-copy-bad-body` | 总账复制凭证（`gl_copy`）。copy：总账未启用「现金流量必须录项目」或 `gl.bank_account` 不是现金流量科目记 N/A；否则新建带现金流量的银行凭证 → 预演复制（copies 2，validate）→ 复制 2 份：每份新凭证未审核、未出纳签字、未记账，制单人是本操作员，总账来源（没有来源系统、外部业务号等关联），逐行科目、摘要、借贷、辅助核算、现金流量项目与源凭证相同，`GL_CashTable` 行数与源凭证一致且已补凭证类别 → 作废并删除新凭证和源凭证。ar-origin：挑一张其它模块生成的凭证，用 `voucher_date`、`sign_to` 复制成总账凭证，新凭证没有来源与外部业务号、行数相同，删除新凭证；账套没有模块生成的凭证、或源凭证用了总账不能使用的受控科目（桥 409「不能原样复制」）记 N/A。void：作废源凭证后复制 409 `state_mismatch`。bad-body：不带 `sign`、`no` 登录前 400 |
| `gl-voucher-cash-flow` / `gl-voucher-cash-flow-void` / `gl-voucher-cash-flow-closed` / `gl-voucher-cash-flow-bad-body` | 总账现金流量录入（`gl_cash_flow`）。cash-flow、void 在总账未启用「现金流量必须录项目」或 `gl.bank_account` 不是现金流量科目时记 N/A。cash-flow：新建带现金流量的银行凭证（账套要求现金流量平衡，不能建不带现金流量的银行凭证）→ 预演（rollback）后现金流量不变 → 设置成一行 → 拆成两行 → 合计与凭证金额不符 409 `u8_rejected` 且仍是两行 → `lines: []` 清空，每步 load 回读与请求一致 → 作废并删除。void：作废后录入 409 `state_mismatch`。closed：挑总账已结账月份的一张凭证，预演清空 409 `period_closed`（只发预演）；没有这样的凭证记 N/A。bad-body：不带 `sign`、`no`、`lines` 登录前 400 |
| `gl-post-unpost-cycle` | 总账取消记账（`gl_unpost`，测试账套）：先不带核对字段试一次取消记账，403 `test_account_only` / `feature_disabled` 记 N/A、什么都不建；否则在第一个未结账期间新建转账凭证 → 审核 → 对科目余额表、辅助余额表、多辅助余额表（本期到 12 期）取校验和 → 记账 → 预演取消记账（仍是已记账）→ 取消记账（带 `period` 和 `vouchers` 核对）200 `count=1` → 凭证行 `ibook=0`、`cbook` 为空，三张余额表与记账前相同，本年度 `GL_mpostcond` 已清 → 再取消一次 409 `state_mismatch` → 弃审、作废、删除。记账后、取消前失败时凭证留给快照还原 |
| `gl-voucher-compact` / `gl-voucher-compact-closed` / `gl-voucher-compact-bad-body` | 凭证整理（`gl_net`，测试账套，U8 总账 .NET 组件 `VoucherRule.FilingVoucher`）：先预演一次，403 `test_account_only` / `feature_disabled` 或本期不能整理（409）记 N/A；否则新建三张同类别银行凭证（金额不同、都带现金流量）→ 作废并删除中间一张 → 预演整理（validate，凭证号不变）→ 整理：第三张的分录和现金流量出现在该类别的最大号上、原号读不到，本期只有这一个断号时正好接替被删的号 → 作废并删除建的凭证（本期其他未记账凭证的断号一并补齐，留给快照还原）。closed：本年度总账已结账月份预演整理 409 `period_closed`，没有已结账月份记 N/A。bad-body：不带期间、排序不合法，登录前 400 |
| `gl-options-flip` / `gl-options-refused` / `gl-options-bad-body` | 总账选项修改（`gl_net`，测试账套，U8 总账 .NET 组件 `AccInformationDao.SaveOptions`）。flip：从 `reports/options`（GL）挑一个允许修改的布尔选项，预演（validate，值不变）→ 翻转 → 回读 → 翻回原值。refused（预演）：多币种核算 `IsUseMultiCurrency` 409、布尔选项给文本 400、不允许修改（bEnable=0）的布尔选项 409。bad-body：不带 items，登录前 400 |
| `gl-transfer-fx-cycle` / `gl-transfer-fx-bad-body` | 汇兑损益结转（`gl_fx`，测试账套，U8 总账 .NET 组件计算、本机 U8 应用服务保存）：登录月份先预演，403 `test_account_only` / `feature_disabled` 记 N/A；本期没有调整汇率时取本年度更早期间的调整汇率经 `archives/create exchange_rate` 补上（留给快照还原），补不上或其他 409（已结账、余额为零、已做过）记 N/A → 预演分录非空且借贷平衡 → 预演分录外的一个外币末级科目单独预演 409「余额为零」→ 结转 → `gl/vouchers/load` 回读外部业务类型 汇兑损益、外部业务号、分录 → 再结转 409 → 作废并删除。bad-body：不带 fiscal_year、period，登录前 400 |
| `gl-transfer-pnl-complement` | 期间损益结转只缺一张时补生成（`gl_transfer`，测试账套，可选）：同 regen 挑期间并作废删除已有的期间损益凭证 → 预演须是收入、支出两张（否则 N/A）→ 经桥生成两张（标记照 U8）→ 作废删除支出一张、审核记账收入一张（被拒 N/A）→ 再生成：200、`count` 1、`pack` expense、`existing` 正好是已记账的收入凭证，本期恰有两张期间损益凭证（收入已记账、新的未记账）→ 取消记账、弃审、作废、删除（每步先登记、后进先出，有剩余 FAIL） |
| `gl-transfer-pnl-aux` | 期间损益结转本年利润带辅助核算（`gl_transfer_pnl_aux`，测试账套，可选）：临时把一个无余额权益类末级科目设为部门核算（`bdept=1`）并将部门核算支出损益定义指向它，记账一笔含两部门的测试凭证后预演与生成均带出两部门的本年利润行、保存回读标记与辅助项一致；再将无辅助核算支出损益定义也指向它，验证预演与实跑均在保存前 409（缺少必填辅助核算、无部分保存），`finally` 还原 `GL_bautotran` 与 `code.bdept` 并取消记账、弃审、作废、删除测试凭证 |
| `report-mgmt-pnl` / `report-mgmt-meta` / `report-mgmt-cash-stock` | 经营管理报表（`mgmt_gl`，只读，可选）。pnl：1 月到登录月，`prefix4` 含与不含未记账分别与对照 SQL 一致；`leaf` + `dims` [dept, item] 按科目前 4 位汇总等于 `prefix4`；`gl_closed` 与 `close_status` 一致；本年没有损益发生记 N/A。meta：两次调用的模块、期间、水位完全相同，凭证张数和最大日期与 SQL 一致，总账已启用，结账标志一致。cash-stock：最后一个总账已结账期间（或登录月）的货币资金、存货结存、产成品入库、采购（发票或入库，看 `source`）与 SQL 一致，明细 + `others` 等于合计 |
| `report-mgmt-sales` / `report-mgmt-arap-terms` | 经营管理报表（`mgmt_sa`，只读，可选）。sales：收入、成本合计与 SQL 一致，明细不超过 `top`、按收入降序，明细 + `others` 等于合计，按期间分组与不分组合计相同；未启用销售管理时空明细、合计为 0 记 PASS。arap-terms：应收、应付两侧余额和未结票据与 SQL 一致；每个往来单位余额 = 各账龄段之和 − 预收（付），逾期 = 第 1 段起之和，信用期分布的张数之和等于 `invoice_count`，明细 + `others` 等于合计；两侧都未启用记 N/A |
| `report-doc-trace-qm-other` | 单据追溯（`report_trace`，只读，可选）：挑最新一张 `INSPECTAUTOID` 指向其他报检单（QM11）的其他检验单（QM15），从检验单向上一跳找到报检单、从报检单向下一跳找到检验单，边的方向是报检 → 检验；不存在的检验单 id 404 `not_found`。没有这样的一对记 N/A |
| `wp-health` / `wp-deny-unlisted-type` / `wp-freeze-account` / `wp-window` / `wp-operator-deny` / `wp-max-lines` / `wp-invalid-keeps-last` / `wp-tier2-still-test-only` | 写入策略（`write_policy`，独占）：前提是本通道桥的 `config.json` 配了 `writePolicyFile`（见「多条调试通道」）；健康检查没有 `write_policy` 或 `state` 为 `off` 记 N/A，`state` 不是 `ok` 直接 FAIL（先修好本通道的策略文件）。每条经 `wpolicy.py` 换上自己的策略（`reloadSeconds: 1`、`unlisted: deny`，本账套放行全部再加本条的限制），只发预演或登录前就被拒的写入，账套不变，用完写回原文件。health：`state=ok`、`version=1`、有 `loaded_at`，`freeze` 有 `global`、`accounts`，`window_open` 是布尔。deny-unlisted-type：只放行 `sale_order` / `create`，总账凭证新建预演 403 `write_not_allowed`、`detail` 的类型和操作是 `gl` / `create`，销售订单预演不被策略拒绝。freeze-account：冻结本账套（原因「回归冻结」），健康检查 `freeze.accounts` 含本账套，写入预演 503 `write_frozen` 且消息带原因，`vouchers/list` 照常 200。window：`denyDates` 写今天，`window_open=false`，写入预演 503 `write_window`。operator-deny：`operators.deny` 写本通道操作员，403 `operator_not_allowed`。max-lines：`maxLines: 1`，两行的预演 400 `write_limit`、`field=lines`。invalid-keeps-last：先冻结，再写带未知键的文件，等到 `state=invalid`，`version` 仍是 1、写入预演仍 503 `write_frozen`。tier2-still-test-only：策略放行全部，`periods/close` 预演仍 403 `test_account_only`（被策略的错误码拒绝记 FAIL；本账套是测试账套时记 N/A） |
| `read-only-exception-config` / `-purchase` / `-inventory` / `-closed` / `-read` | 只读例外（`readonly_exception`）：在**另一个**配成只读、带例外的测试账套上核对，准备见「多条调试通道」的「只读例外账套」；测试数据没有 `readonly_exceptions` 记 N/A，桥没有把该账套列为只读直接 FAIL、不发写请求。该账套不建快照，所以只发预演，且只用不存在的单据 id、供应商和模板存货。purchase：采购订单新增 / 审核 / 弃审 / 删除、采购入库单参照采购订单生单 / 审核 / 弃审 / 删除；inventory：存货新增。每种写入发三次：不带 `caller_trust`、换一个调用系统时 403 `account_read_only`，带配置的调用系统时须越过只读闸门、得到 400 / 404 / 409 的业务拒绝（401、其它 403、5xx 记 FAIL）。closed：采购订单修改与关闭、采购入库单参照到货单与修改、存货修改与删除、客户新增带同一个调用系统仍 403。config：健康检查列出各项。read：`reports/close_status` 200 |
| `wp-quota-minute` | 每分钟写入限额（同上）：只在可造数通道（`account.seedable`）且有 `sale_master` 时跑，否则 N/A。`writesPerMinute: 1`：先预演（遇 429 按 `retry_after_seconds` + 1 秒等，最多 65 秒再试）→ 真建一张销售订单 → 再预演 429 `write_quota`、`detail.retry_after_seconds > 0` → 写回策略后删掉这张订单（限额满时删除也会 429） |

### 整条业务链

同一批自建单据从头走到尾，再逐步退回（骨架在 `chain_base`，回读 SQL 在 `chain_sql`，应收应付共用的各步在 `chain_arap`）。每一步之后核对落库的行（数量、审核、价税合计）和被观察的列：订单、到货、发货行的累计数，出入库行的已开票、已结算数，现存量，往来单位的登记行、余额、凭证行，单据和收付款单的未核销余额；该动的正好动给定的数，其余不变。退回时每撤一步都要回到这一步之前的值，最后核对单据、凭证没有残留。币种、税率、科目、银行、结算方式都从账套取。

账套条件（本月未结账、受控科目、收入 / 采购 / 税金科目、银行科目、没有未审核的收款单、核销规则只含部门和业务员）在第一次写入之前判断，不满足记 N/A 并写明原因。蓝字销售发票复核又弃复后 U8 不让删时，发票和它上游的单据留给快照还原，说明里写明。

| 名字 | 做什么 |
| --- | --- |
| `chain-sale-domestic` | 销售订单 → 发货单 → 销售出库单 → 销售发票 → 应收审核 → 制单 → 收款单 → 核销（本位币） |
| `chain-sale-foreign` / `chain-sale-foreign-taxed` | 同上，外币，税率 0 / 账套缺省税率：发票价税合计低于订单，差额（运保费）另立应收单，两张合并制一张凭证，收款单收全额、一次核销两张。客户、币种、汇率、对方科目照账套里已制单的外币发票和同币种手工应收单取 |
| `chain-buy-sell` | 同一存货先买后卖：采购订单 → 采购入库单 → 销售订单 → 发货单 → 销售出库单 → 销售发票，再开采购发票 → 应付审核 → 制单 |
| `chain-purchase-pay` | 采购订单 → 到货单（账套用到货单时）→ 采购入库单 → 采购发票 → 结算 → 应付审核 → 制单 → 付款单 → 付款单制单（正式写入）→ 核销。以前月份采购未结账时 N/A |
| `chain-sale-return` | 订单到应收审核后退 1 个：退货单（已开票）→ 红字销售出库 → 红字发票 → 应收审核 → 与蓝字发票红票对冲 |
| `chain-purchase-return` | 订单到应付审核后退 1 个：采购退货单 → 红字采购入库 → 红字采购发票 → 应付审核 → 与蓝字发票红票对冲 |

### 公司间路由（ic_pair，不在自动回归里）

`intercompany/generate_buyer` 和 `reports/intercompany_match` 只在 API 上，由 API 按公司间对照分别调用两个账套的桥，回归的一条通道跑不了，另用命令 `co.e2e.ic_pair` 在两条测试通道上实测。改了公司间路由，或改了它们用到的桥路由（`reports/order_execution`、`vouchers/generate`、`vouchers/search`、`reports/stock_ledger`、`idempotency/get`）时跑一次。

```bash
U8CO_E2E_CONFIG=~/.config/u8co/lanes/801.json $E2E open      # 两条通道各开一个会话；桥源码有改动时各再 deploy
U8CO_E2E_CONFIG=~/.config/u8co/lanes/802.json $E2E open
uv run --no-project --python 3.12 --with cryptography python -m co.e2e.ic_pair \
  --seller ~/.config/u8co/lanes/801.json --buyer ~/.config/u8co/lanes/802.json
U8CO_E2E_CONFIG=~/.config/u8co/lanes/801.json $E2E close
U8CO_E2E_CONFIG=~/.config/u8co/lanes/802.json $E2E close
```

命令不打开、不部署、不关闭、不还原会话。开始前核对：有正式桥保护配置（`U8CO_RELEASE_CONFIG` 或 `~/.config/u8co/release.json`；缺少或设为空串时拒绝运行）、两个账套不同、通道指纹不相撞、桥地址都不是正式桥、会话打开后桥密钥文件没有换、两个会话都可用（同 `--in-session`，看门狗至少还剩 `--estimate-min`（缺省 20）加 5 分钟）、业务时间护栏。运行期间持两条通道的独占锁。

API 从当前检出起一个子进程，只监听 `127.0.0.1` 的空闲端口（监听套接字由本命令持有、子进程继承），两个账套按 `U8CO_BRIDGE_ROUTES_FILE` 各走自己的桥。对照（客户、供应商、存货）按挑到的数据为本次运行编造，两边的存货编码可以不同。令牌用本次生成的密钥签发，只含这两个账套。配置放在 0700 的临时目录，结束时停掉子进程并删除目录。

步骤（数量都是 2，每步核对累计数）：

1. 挑单：卖方取客户和可销售存货，买方取供应商和外购存货；两边本月都未结账。缺数据时写明缺什么，FAIL。
2. 对账确认当天没有这组往来；有以前留下的单据时先 `session reset`。
3. 卖方：销售订单 → 发货单 → 销售出库单，都审核。买方：采购订单并审核。
4. `generate_buyer` 预演（不写 `dry_run`）：计划指向该订单，没有新单据。
5. 带 `po_id`、`dry_run: false` 和 `Idempotency-Key` 正式生成 `purchase_in`，订单累计入库为 2；同一个键重发返回同一 `id`；换新键 409 `ic_no_open_po`。
6. 审核入库单，`intercompany_match`（`sale_out` 对 `purchase_in`，当天）的 `matched` 里只有这一对，两个 `unmatched` 为空。
7. 买方账套用到货单时，另建一张采购订单生成 `type: arrival`，累计到货为 2，再退回；不用到货单时记 N/A 并写明。
8. 倒序退回买方、卖方的单据，每撤一步都回到原值；再对账时这一对消失。

中途失败或中断时先停 API，再倒序撤回两边已建的单据；撤不掉的列在报告的 `left` 里，由快照还原清掉。报告 `report.json`、子进程日志 `api.log` 和每条 SQL 在卖方通道的 `<report.dir>/<时间>-ic-pair-<序号>-<随机>/`，口令、密钥和令牌都已擦掉。退出码 0 通过，1 失败或缺少前提。报告不作为发布门禁的依据。

### 权限核对

`perm-oracle-all-ops`、`perm-supervisor-all`、`perm-empty-ops`、`perm-wh-control`、`perm-snapshot-self`、`perm-eval-denied`、`perm-read-subset`：桥 `perm/evaluate`、`perm/snapshot` 的权限与账套库 SQL 独立算出的数据权限一致（`perm_oracle.py`、`casespec/perm_check*.py`），全部只读。需要评估操作员的用例在没配 `account.perm_evaluator_file` 的通道记 N/A。口径、配置和局限见「多条调试通道」的「权限核对」。

### 写预演、名称解析、幂等结果查询、结构化错误

预演用例（`casespec/dry_*.py`，步骤 `dry_op` 在 `dry_ops.py`）每步都核对 200、`dry_run`、`mode`（rollback / validate / plan）、`warnings`、`docs` 里的单据映像，再核对「什么都没变」：预演前后读取同一张单据完全相同，rollback 给出的新单据读取 404，新建 / 生单时该类型表头的行数和最大主键不变。为了预演修改、审核、关闭、删除，用例先像原用例那样真建一张，最后真删掉并回读来源累计数；中途失败时 `DRY_SUITE_CLEANUP`（`dry_cleanup.py`）先由 `dry_leaks.py` 撤回预演万一真写了漏出去的东西（预演给出的新单据、预演前最大主键之后多出来的同类单据、锁定、核销号），再尽力弃审、删除、取消核销、取消制单。预演前读不到要比较的单据时直接失败，不当成「前后相同」。

| 名字 | 做什么 |
| --- | --- |
| `dry-sale-order` / `dry-po-cycle` / `dry-purchase-requisition` | 新建、修改、审核、（销售订单）锁定与解锁、关闭、弃审、删除逐一预演，中间夹着真建、真锁定 / 解锁、真审核、真弃审、真删除；销售订单另预演带 `cshipaddress` 新建，400「不能设置字段 cshipaddress」 |
| `dry-dispatch-generate` / `dry-sale-invoice` / `dry-sale-return` | 销售订单生发货单、发货单审核与生销售出库、生销售发票（复核、删除）、生退货单的预演，来源累计数不变 |
| `dry-arrival` / `dry-purchase-return` / `dry-purchase-in` / `dry-purchase-invoice` | 采购链路生单及审核、弃审、复核、删除的预演 |
| `dry-other-in` / `dry-other-out` / `dry-transfer` / `dry-shape-change` / `dry-transfer-request` / `dry-stock-check` | 库存单据新建、修改、审核、弃审、删除的预演（后三条可选） |
| `dry-material-out` / `dry-product-in` / `dry-mo-close` / `dry-qm-product` | 材料出库、产成品入库生单，生产订单按行关闭（可选），产品报检单生单（rollback）与检验单生单、报检单删除（validate，可选） |
| `dry-ar-receipt` / `dry-ap-payment` | 收款单新建、修改、审核、弃审、删除，应收单、付款单、应付单新建的预演 |
| `dry-mo-open` / `dry-qm-incoming` | 生产订单行关闭、打开预演（中间真关闭、真打开，可选）；到货单生来料报检单预演（rollback）、报检单单独弃审预演只校验（validate）、删除已审核报检单只校验（validate，可选） |
| `dry-sale-out-cycle` / `dry-material-out-cycle` / `dry-product-in-cycle` | 真生单后审核、删除预演，再真删除并回读来源累计数（不真审核） |
| `dry-other-out-cycle` / `dry-sale-return-cycle` / `dry-purchase-return-cycle` | 真建 / 真生单后审核、弃审、删除预演，中间真审核、真弃审，最后真删除并回读回写 |
| `dry-gl-create` / `dry-gl-ops` | 总账凭证新建只校验（按摘要查不到凭证）；作废、审核、取消作废、删除预演，凭证前后读取相同 |
| `dry-archive-create` / `dry-wf-submit` / `dry-mo-create` / `dry-bom-create` | 存货档案新建、提交审批、生产订单新建、物料清单新建只校验（validate，`validate_only`），什么都不建 |
| `dry-ar-writeoff` / `dry-ar-writeoff-auto` / `dry-ar-voucher` | 核销、取消核销预演（余额和核销行不变，中间真核销、真取消）；自动核销 `dry_run` 的 `mode` 是 `plan`；应收单修改、审核、制单（validate，`detail.voucher`，只算计划）、弃审、删除预演，之后照常弃审、删除 |
| `dry-refuse` | 旧路由 `sale-orders/verify`、`dispatches/verify` 带 `dry_run` 400，预演带幂等键 400，读路由带 `dry_run` 400（`field=dry_run`） |
| `errors-structured` | 新建单据带未知字段、缺 `lines` 的 400 带 `field` |
| `resolve-archives` | 名称解析：编码 exact、查不到 none（同一请求两项按顺序）、名称和包含、歧义（测试数据 `resolve.ambiguous_q`，没配时从客户列表里找共有片段）、停用客户（`include_disabled`）、不支持的档案 400 `field=items.0.archive` |
| `idempotency-get` | 总账凭证带幂等键新建后按键查到同一张（`state=ok`），未用过的键 `found=false`，不支持幂等的路由 400 `field=route`；再作废删除 |
| `meta-fields-voucher` / `meta-fields-archive` / `meta-fields-gl` | 字段标签：销售订单新建的字段名是 meta 可写字段的子集（本账套模板没有、桥也不补写的不列），且不含 `cshipaddress`；客户档案、总账凭证的字段名与 meta 可写字段一致（不多不少）；每行结构、必填、枚举对，至少有标签（总账凭证全部有）；只核对结构，不写死标签文字；未知类型、档案和不支持的 `op` 400 带 `field` |
| `vouchers-search` | 单据搜索（销售订单）：客户、日期、审核条件与 `vouchers/list` 同条件第一页相同，单号包含、存货（对照 SQL）各自收窄正确，`limit 1` + `after` 翻页，没有该列的条件 400 `field=partner` / `warehouse` |
| `batch-load-sql` / `batch-load-com` / `archive-get-many` | 批量读取：逐项与单张读取相同，不存在的 id / 编码单项 `error.code=not_found`，超过上限 400（SQL 类型 21 张、COM 类型 6 张、档案 21 个） |
| `idempotency-sale-order` / `idempotency-gl-void` / `idempotency-wf-submit` / `idempotency-auto-plan` | 全部写路由的幂等键：销售订单修改、审核、删除，总账凭证作废，产品检验单提交审批（可选；账套没有这类单据或没启用审批流记 N/A）带键重放拿到第一次的结果，换内容 409 `idempotency_mismatch`，不带键重复 409；按审核、作废的键 `idempotency/get` 查到；删除重放仍 200；自动核销试算带键 400 `field=idempotency_key` |
| `idempotency-status-executed` / `idempotency-status-fenced` / `idempotency-status-dry` | 幂等台账（`idempotency/status` 的 `route` 必填，都按新建查）：带键新建销售订单后答 `executed`（`source=ledger`、原子、单据主键、单据还在、带回当时的成功响应）再删除；新键答 `not_executed` 并封存，之后带这个键新建 409 `key_fenced`、不建单；预演带键 400 后答 `not_executed` |
| `ap-writeoff-auto` / `ap-voucher` | 应付一侧：应付自动核销（试算、上限 1.00 执行、取消复原，可选）；应付单修改、审核、制单、取消制单、删除的预演，夹着真制单、重复制单 409、真取消制单、弃审、删除 |

加用例的规则见「加用例」。

## 回归手册

### 一次回归做什么

编排器 `co/e2e/run_e2e.py` 对已经安装的桥服务跑全部用例（或 `--cases` 选的），顺序是：

1. **只读预检。** SSH 可达；桥服务已注册且在运行，配置和密钥在，端口在监听，读得到当天审计；测试账套的两个库（`UFDATA_<账套>_<年度>` 和 `UFMeta_<账套>`）在线且是 MULTI_USER；没有残留的快照或会话标记；测试用的 Windows 账户是这两个库的所有者、有 CREATE ANY DATABASE、不是 sysadmin、对其他 U8 库没有访问权；快照所在盘至少还有 2 GiB；桥的 `allowedAccounts` 正好只有测试账套；本机的密钥文件存在且权限是 `0600`。另外报告测试账户能不能执行 `master.dbo.u8co_release_db`（见「SQL Server」），不能时只在报告里警告，不拦。
2. **S4U 检查。** 用 S4U 计划任务（不保存密码）以测试账户对测试库执行 `SELECT 1`。失败则到此为止，不写库。
3. **快照。** 为两个库的每个数据文件建稀疏快照，只给 SQL Server 服务账号快照目录的修改权限。
4. **看门狗。** 登记一次性计划任务，到点若还没有「已还原」标记，就停桥、从快照还原、再启动桥。分钟数限制在 10 到 120，缺省 25。
5. **快照时点指纹。** 每个用户表的行数和 `CHECKSUM_AGG(BINARY_CHECKSUM(*))`，读刚建的数据库快照，作为还原是否一致的基准。空表先用 `EXISTS` 判出来，不扫表算校验，记 0 行、校验为空。快照不再变化，所以它和下面的挑单、部署同时做，跑用例之前等它取完；取不到就停服务、还原，本轮判失败且还原记为未核实（`rollback_verified` 为 false）。在线库不在快照之前另取指纹（`--dry-run` 除外，它只做预检和在线库指纹）。
6. **部署被测的桥。** 把 `co/bridge/src/*.cs`、`build.ps1`、`u8co-bridge.exe.config` 和 `co/SafePath.ps1` 打成 zip 上传，在服务器上编译、`--selftest`、`--check-config`（读已安装的配置），然后停服务，等旧进程退出（服务报 Stopped 之后进程仍可能卡在 COM 里：`service-stop.ps1` 再等 15 秒，`service-redeploy.ps1` 再兜底 60 秒，不退就只结束本通道的桥进程——路径正好是 `<bridge.root>\bin\u8co-bridge.exe`，或读不到路径时停之前记下的服务进程号且创建时间更早——并确认已退出；结束不掉就失败，不换 exe、不启动服务，不会出现新旧两个桥进程同时在跑），把当前的 exe 和 exe.config 备份为 `.prev`，换上新文件，启动并做健康检查；失败就换回 `.prev`。不改 `config.json`、密钥和防火墙。健康检查通过后在 exe 旁边写 `<bridge.root>\bin\src.sha256`：本机算的源码哈希（上面这批文件按包内路径排序，对原样字节算 SHA-256，换行不同也算改动），以及当时 exe 和 exe.config 的 SHA-256。
   **跳过规则：** 上传之前先核对服务器（`remote/bridge-hash.ps1`，不停服务、不写文件）；`src.sha256` 里的源码哈希与本机一致、exe 和 exe.config 仍是写哈希时那一份、服务 binPath 核对通过、已安装的 exe 对已安装的配置执行 `--check-config --root <bridge.root>` 通过、健康检查应答，才跳过上传、解压、编译、自检和换程序，报告步骤里记「桥未改动，跳过编译部署」；之后照样载入服务密钥并做健康检查。哈希文件不在、读不了、格式不对或任何一项没通过都照常编译部署；换程序之前先删旧的哈希文件，部署中途失败不会留下过期的哈希。`--force-deploy`（`run_e2e` 和 `session deploy` 都有）不核对、总是编译部署。跳过时不重启桥，进程是上一次启动的那个（通常是上一次还原之后）；要重新编译并重启桥就加 `--force-deploy`。核对时的健康检查会让桥在审计日志里追加一行。
7. **跑用例。** 从本机对桥做健康检查（还要求 COM 签名自检 `signatures` 为 `ok`：桥刚启动、自检还在跑（`pending`）时每 3 秒再查，最多等 90 秒；`mismatch:<n>` 或缺这个字段都判 FAIL，细节看 `meta` 的 `features.signatures`）、错误签名得 401、名单外账套得 403（审计里没有操作员和年度）、登录，然后按用例登记表逐条执行。挑单和回读的 SQL 只打到测试库。
8. **还原。** 无论成功、失败还是中断：先等看门狗（如果它正在跑），然后停服务，对两个库 `SINGLE_USER`、`RESTORE DATABASE … FROM DATABASE_SNAPSHOT`（这一步会回到多用户，所以立刻再 `SINGLE_USER`），在同一会话里导出 `U8TaskConfig` 并取指纹，`MULTI_USER`，删除快照，写「已还原」标记并取消看门狗，确认远端没有还原还在进行，再启动服务。
9. **比对。** 还原会话里的指纹必须与快照时点的指纹一致。再取一份放开多用户之后的指纹，只作参考。

退出码 0 只在两种情况出现：试运行的预检和指纹都成功；或者完整测试的每一项都是 PASS（或 N/A），并且还原后的指纹与快照一致。缺少单据而跳过（SKIP）的用例不算通过。

报告目录里有 `report.md`、`report.json` 和每一步的日志。口令和共享密钥不写进这些文件。

**耗时。** `report.json` 的每条用例带 `duration_ms`（毫秒，并行时含在桥上排队的时间）和 `case`（用例名），`phases` 记各编排阶段的起止时刻（UTC）和毫秒数：`prep`（建目录、预检、S4U、快照、看门狗；试运行还有指纹）、`deploy`（挑单、编译部署或跳过、等快照指纹取完）、`cases`（跑用例和取审计）、`revert`（停服务、还原、比对、放开多用户之后的指纹）；`steps` 每一步带结束时刻 `at`。`report.md` 的测试表多一列「耗时」，另有「耗时」一节：各阶段相加的总计、各阶段、用例合计、最慢的 15 条，以及按用例族（用例名第一个 `-` 之前，如 `sale`、`po`、`ar`、`gl`、`report`、`dry`、`archive`）的条数和耗时合计。

### 测试环境要求

本机的设置都在 `~/.config/u8co/e2e.json` 和测试数据文件里（键见 [`docs/testing.md`](../../docs/testing.md) 4.2）；环境变量 `U8CO_E2E_CONFIG` 可以换成另一份配置，多条调试通道就靠它。配置里写了不认识的键（包括拼错的键）直接报错，不会悄悄用缺省值；`bridge.url` 必须形如 `http://主机:<bridge.port>/u8co`，与桥的 `listenPrefix` 规则一致。本仓库不带服务器准备脚本，下面列出要求，并给出最小的示例；执行前按你的环境替换尖括号里的占位值，并由服务器管理员审核。清单式的前提见 `docs/testing.md` 4.1，这里补充细节。

#### 测试账套

- 一个专用的测试账套：用 U8 系统管理把一份账套的备份引入为新的账套号，只用于测试。**不要在正式账套上跑回归。**
- 桥的 `allowedAccounts` 只放这个测试账套（预检会检查；另列的账套必须都在 `readOnlyAccounts` 里）。API 的账套白名单同理。
- 一个测试操作员，在测试账套里有各被测模块的功能权限（销售、采购、库存、应收应付、总账、基础档案、质量管理、生产订单），关联一个人员（审批测试要用）。凭据放在本机一个权限为 `0600` 的 JSON 文件里（`acc`、`year`、`operator`、`password`）。
- 账套里要有各种状态的单据供用例挑选：未审核的销售订单和发货单、已审核的订单、库存单据、采购订单和入库单、检验单、生产订单、应收应付单据等。用例按条件用 SQL 动态挑单，不写死单据号；挑不到就记 SKIP。空账套用 `seed` 造数（见「空账套造数」）。
- 总账用例需要当前期间未结账、有凭证类别；部分用例需要的科目、部门等固定数据放在测试数据文件里（`co/e2e/testdata.example.json`），缺了就 SKIP。材料出库、产成品入库生单的用例要 `stock.material_out_rd`、`stock.product_in_rd`（桥对这两类单据没有缺省收发类别）。
- 总账凭证用例的凭证类别字取测试数据的可选键 `gl.sign_transfer`（转账类凭证，缺省「转」）和 `gl.sign_bank`（带现金流量的银行 / 现金凭证，缺省「付」）。只设一种类别的账套（如只有「记」）两个键都写这个字；值只收 1～2 个汉字，写了不合法的值时相关用例 SKIP。凭证类别删除闸门只对 收 / 付 / 转 / 记 试，`gl.sign_transfer` 是别的字时跳过这一步。
- 退货、退货申请、不良品处理等用例另要：已出库的蓝字发货行（销售退货）、有合格数量的蓝字到货行（采购退货）、已审产品不良品处理单（可选）、有效的物料清单；请购单用例的部门和存货放在测试数据 `purchase_requisition.*`。「普通业务必有订单」用例只在该采购选项打开时跑，关闭记 N/A；回归不改账套选项。

#### SQL Server

- 支持数据库快照的版本：Enterprise、Developer，或 2016 SP1 以上的 Standard。
- 快照放在服务器本机盘上，所在盘至少 2 GiB 空闲（稀疏文件，实际占用随写入增长）。
- 服务器上装 `sqlcmd`（ODBC 驱动自带的那份）。
- 测试账户（`server.windows_principal`，Windows 身份）：
  - 是两个测试库的所有者，
  - 有 `CREATE ANY DATABASE`（建快照要用），
  - **不是** sysadmin，
  - 对其他 U8 库（`UFDATA_*`、`UFMeta_*`、`UFSystem`、`UFModel`）没有访问权。预检会逐个检查 `HAS_DBACCESS`。
- 推荐：每台 SQL 实例由 sysadmin 跑一次 `scripts/lane/install-release-proc.sql`（`LaneLogins` 写全部通道的测试账户，逗号分隔；加了通道就写全再跑一次）。它在 `master` 里装签名过程 `dbo.u8co_release_db`：测试账户可以用它结束占住**自己拥有的** `UFDATA_` / `UFMeta_` 库的会话，此外什么权限都没有。原因见「已知的还原差异」的「单用户被别人占住」；做法和撤销见 [`scripts/lane/README.md`](../../scripts/lane/README.md)。没装也能跑，只是还原时可能要等。

示例（sqlcmd，以 sysadmin 身份执行一次）：

```sql
:setvar PRINCIPAL "<服务器名>\u8co-ops"
:setvar DATA_DB   "UFDATA_<账套>_<年度>"
:setvar META_DB   "UFMeta_<账套>"

USE [master];
IF SUSER_ID(N'$(PRINCIPAL)') IS NULL
    CREATE LOGIN [$(PRINCIPAL)] FROM WINDOWS;
GRANT CREATE ANY DATABASE TO [$(PRINCIPAL)];
ALTER AUTHORIZATION ON DATABASE::[$(DATA_DB)] TO [$(PRINCIPAL)];
ALTER AUTHORIZATION ON DATABASE::[$(META_DB)] TO [$(PRINCIPAL)];
```

改库的所有者之前，先记下原来的所有者，测试结束后如需恢复再改回去。不要把这个登录加进任何服务器角色，也不要在其他 U8 库里为它建用户。

#### Windows

- OpenSSH Server，测试账户（`server.ssh_user`）只允许密钥登录。本机的私钥和 `known_hosts` 放在 `ssh.key`、`ssh.known_hosts` 指定的位置。
- PowerShell 7（`server.pwsh`）。
- 测试账户要能停启桥服务、登记最高权限的计划任务，并有「作为批处理作业登录」的权限（S4U 任务要用）。
- 桥已经安装、在运行，版本不限（回归会换上当前源码编译的版本）。回归只替换 `<bridge.root>\bin\` 下的四个文件（exe、exe.config 和它们的 `.prev`），拒绝重解析点。
- 远程工作目录（`server.remote_root`）由回归自己建并锁权限：断开继承，只给 SYSTEM、Administrators（完全控制）和计划任务账户（`server.windows_principal`，没写时是 SSH 账户；修改），所有者设为 Administrators。计划任务账户能改这里的脚本，而 SSH 账户会以管理员身份运行它们，所以它必须是你信任的账户。
  - 它的每一级已有上级目录都不能是联接点，所有者须是 SYSTEM、Administrators、TrustedInstaller 或 SSH 账户，也不能给别的账户删除、改名、改权限或取得所有权的权限（在盘符根目录下或 `C:\ProgramData` 下新建目录即可）。缺的上级目录由回归新建并只给 SYSTEM 和 Administrators。
  - 已有的远程工作目录所有者须是 SYSTEM、Administrators 或 SSH 账户；锁之前和锁好后都逐项检查里面没有联接点、没有别人的文件（`snap\` 里的快照文件除外），不满足就停下，请人工检查后删掉该目录再跑。锁的时候删掉名单外账户的显式授权（例如改过 `server.windows_principal` 后旧账户的修改权），锁完再核对只剩 SYSTEM、Administrators 和计划任务账户。
  - 服务器脚本读 `e2e.json` 之前先确认目录的所有者是 SYSTEM 或 Administrators、已断开继承，读完再确认除这两者外只授权给了计划任务账户，否则拒绝。
  - 服务器上留下的 `e2e.json` 缺少 `ProbeTask` 或 `SnapSuffix` 时，上传前的检查会停下并提示人工检查：确认没有会话、看门狗和快照后，删掉远程工作目录里的 `e2e.json` 再跑。
- 远程脚本经 SSH 以 `pwsh -EncodedCommand` 启动。长脚本（例如建目录、锁权限那段）的正文从 stdin 送过去，命令行只有固定的一小段引导，不超过 `cmd.exe` 的 8191 字符上限，所以 OpenSSH 的 `DefaultShell` 保持缺省（`cmd.exe`）或改成 pwsh 都可以。

OpenSSH 示例（管理员 PowerShell 7；只允许一个用户、只允许密钥、只允许回归主机的地址）：

```powershell
Add-WindowsCapability -Online -Name OpenSSH.Server~~~~0.0.1.0
Set-Service sshd -StartupType Automatic
# 把回归主机的公钥写进 C:\Users\<ssh 用户>\.ssh\authorized_keys；
# 该用户是管理员时写 C:\ProgramData\ssh\administrators_authorized_keys，并只给 SYSTEM 和 Administrators 权限。
# 在 C:\ProgramData\ssh\sshd_config 里设置：
#   PasswordAuthentication no
#   PubkeyAuthentication yes
#   AllowUsers <ssh 用户>
Restart-Service sshd
New-NetFirewallRule -Name u8co-e2e-ssh -DisplayName u8co-e2e-ssh -Direction Inbound `
  -Action Allow -Protocol TCP -LocalPort 22 -RemoteAddress <回归主机 IP>
```

改 `sshd_config` 之前先备份，改完在另一个会话里确认还能用密钥登录，再关掉当前会话。

### 运行

基本命令和推荐顺序（`--dry-run` → `--cases health,login` → 完整回归）见 [`docs/testing.md`](../../docs/testing.md) 4.3。补充：

- `--dry-run` 只做只读预检和指纹，不建快照、不登录 U8、不写测试账套的业务数据；它会在服务器上建远程工作目录并上传脚本。
- `--cases` 是逗号分隔的用例名，缺省全部；名字不在登记表里就直接退出，不建快照。
- `--watchdog-min N` 改看门狗时长（10 到 120，缺省取配置 `watchdog.run_minutes`，样例 25）。

#### 并行和串行

快照、部署和还原按顺序做（只有快照时点指纹和挑单、部署同时做），用例不止一条同时跑的是这一段：

- 第 0 波串行：`health`、`bad-signature`、`account-foreign`、`login`（登记表里登录及其之前的用例）。登录写进的结果后面都要用，也让桥的授权缓存先热起来，只读路由才走读池。
- 其余用例按登记顺序贪心开跑：最多 `--jobs` 条同时跑，资源标签（`co/e2e/casespec/tags.py`，单据、编号、库存、审批流等）与正在跑的用例相交就先等；独占用例（如 `bridge-concurrency`）跑的时候别的都不跑。还没有标签规则时一律当冲突，等于串行。
- 每条用例用自己的一份挑单结果和中间状态，SQL 各走各的通道（同一条 SSH 主连接上的独立 SQL 工人），报告按登记顺序写，与串行跑时同序。
- 报告目录里的 SQL 文件名是「本次运行序号-用例名-本用例第几条-随机数」（例如 `0007-sale-verify-q2-1a2b3c4d.sql`，挑单时用例名是 `pick`），按名字排序就是执行顺序；串行也用这个名字。SQL 工人退出、退回 `session-sql.ps1` 时，服务器 out 下的同名文件用完即删，每条查询多一次 SSH 往返。
- 某条用例 FAIL 不影响别的；某条用例抛异常（代码出错）时不再开新用例，等其余正在跑的跑完再中止，每条异常各记一条失败。
- Ctrl-C 或 SIGTERM 后置位中断标志：不再开新用例，正在跑的用例在下一步之前停（这条记 SKIP「收到中断」），桥客户端和 SQL 不再发新请求；最多等 4 分钟让已发出的那一次调用结束（桥上已开始的调用取消不了），再按一次中断把等待缩到 30 秒，不会丢下线程不管。之后照常停服务、还原。清理开始前这个标志一定置位，所以即使有线程没在时限内退出，它也发不出桥调用，不会在还原之后写进测试账套；没退出的用例名记在失败原因里。

`--jobs N` 缺省 1（串行），范围 1 到 8，建议不超过桥的写工人数（`staWorkers` 缺省 4）。**并行是试验性的**：全量并行时偶发几个写工人同时卡在 U8 组件调用里（产成品入库审核、采购入库与到货单生单、人员档案等互相占着数据库锁，SQL 报「查询超时已过期」），桥的看门狗停掉服务后其余用例全部失败；还原仍然正确。并发的 EAI 档案写入已由桥对全部档案写入加全局串行键解决，单据与档案组件之间的情形原因待查。完整回归不用 `--jobs`；并行只用于开发时快速试跑，出现 503 stopping / 「请求已在执行」时改用串行复跑。桥 `/health` 报的 `workers` 更小时自动降到它。桥配置改大了 `staWorkers` 才值得调高，超过写工人数的请求只会在桥上排队、等到 75 秒超时。并行时同一时刻最多有 `--jobs` 个 U8 登录，许可点数也按这个数占用，业务时间护栏照旧。桥缺省开启全局写闸门（`serializeWrites`，见 [architecture.md](../../docs/architecture.md)「写闸门」）：所有写入在桥上一次一笔，`--jobs` 只让读取、列表、报表和用例里的 SQL 核对重叠，写入多的用例并行也快不了多少；`DEFAULT_JOBS` 仍为 1。

`--serial`（或 `--jobs 1`）一条接一条跑，共用一份挑单结果和一条 SQL 通道。怀疑用例互相干扰、要二分定位时用它；并行跑出的偶发失败先用 `--serial` 复跑同一批 `--cases` 确认。

`--changed-since REF` 只跑与改动相关的用例，见下文「按改动挑用例」。它只是开发自测的过滤器，**不能代替完整回归**。

`--in-session` 在本通道已用 `session open` 打开的会话里跑用例，省掉准备和还原，见「会话内跑用例」。只用于开发自测。

#### 业务时间护栏

回归要反复登录 U8，许可按工作站和模块计点，白天跑会和同事争用许可点数（点数满了，同事登录时会看到「加密点数已饱和」）。`business_hours` 的写法和放行规则见 [`docs/testing.md`](../../docs/testing.md) 4.7：回归（全量或 `--cases` 部分）和 `session open` 在这段时间内、或看门狗时长会进入这段时间时拒绝启动（可以缩短 `--watchdog-min`），确实要白天跑就加 `--allow-daytime`。不认识的键、格式不对都算配置错误；`e2e.example.json` 里是星期一到星期五 08:00–17:30。

#### 按改动挑用例

`--changed-since REF` 按 `git diff --name-only REF...HEAD` 的改动文件挑用例，映射表在 `co/e2e/casespec/coverage.py` 的 `PATH_RULES`（按顺序匹配，第一条命中的算数；目标是用例名前缀）：

- 总是跑 `health`、`login`。
- 桥源码按文件名前缀对到用例族：`Sale*`/`So*` → 销售，`Pu*`/`Purchase*` → 采购，`Stock*` → 库存，`Arap*` → 应收应付，`Gl*` → 总账，`Arc*` → 档案，`Mo*`/`Mfg*`/`Bom*` → 生产，`Qm*`、`Wf*` → 质检和审批流，`Reports*`、`List*`、`Meta*`、`Idem*` 各对自己的用例。
- 共享基础设施（`Dispatch.cs`、`HttpServer.cs`、`Sta*.cs`、`CoTrans.cs`、`DomRows*.cs`、`Kinds.cs`、`Config*.cs`、`Auth*.cs`、`Perm*.cs`、`VoucherRead.cs` 等）改了就全跑。
- 失败即全跑：`co/bridge/`、`co/client/`、`api/u8co_api/`、`co/e2e/`（回归框架本身）、`co/SafePath.ps1` 下表里没有具体规则的文件，一律全跑，漏登记只会多跑、不会漏跑。
- 只改了文档、`README*`、`CHANGELOG`、`events/`、`scripts/docs/`、单元测试，只跑 `health`、`login`。
- 同时给 `--cases` 时取交集，`health`、`login` 照跑。

新加用例后 `co/e2e/tests/test_coverage.py` 会检查它能被某条具体规则选中，新加桥源码文件要在 `coverage.py` 里登记到对应的族。

### 调试会话

会话做和回归一样的预检、S4U、快照、看门狗和快照时点指纹，然后停在那里，方便手工调用、试 SQL 或跑探针。打开时缺省看门狗 120 分钟（10 到 120），之后可用 `extend` 延长，会话从打开起最长 240 分钟。

```bash
E2E="uv run --no-project --python 3.12 --with cryptography python -m co.e2e.session"
$E2E open
$E2E status
$E2E extend --minutes 60
$E2E deploy
$E2E call health
$E2E call v1/login-check
$E2E call v1/vouchers/load --json '{"type":"sale_order","id":1000000003}'
$E2E sql --query "SELECT TOP 1 ID FROM SO_SOMain"
$E2E audit
$E2E reset
$E2E close
```

- `open` 在本机和服务器各写一个会话标记，所有者为 `session`；回归在建快照前写同样的标记，所有者为 `run`。任一标记还在，或还有快照、看门狗，`open` 和回归都会拒绝。`open` 在建快照前被拒绝（如已有标记、通道锁被占、业务时间护栏、远端不空闲或预检不通过）时退出码为 `2`，进入建快照阶段后失败或收到中断为 `1`。标记里没有口令。
- `deploy` 按回归第 7 步换上当前源码编译的桥；服务器上的桥已是这份源码时同样跳过（打印「deploy ok（桥未改动，跳过编译部署）」），这时不重新编译、也不重启桥；要强制重新编译、换程序并重启桥用 `deploy --force-deploy`。换之前确认服务 binPath 的程序正是 `<bridge.root>\bin\u8co-bridge.exe`、并带 `--root "<bridge.root>"`（旧版本登记的服务没有，换上新版会找不到配置），否则拒绝，先按 [`docs/getting-started.md`](../../docs/getting-started.md) 第 2 节重跑 `install.ps1`。预检、停服务、启动服务（包括看门狗）都做同样的核对：服务名配错时不会去停、启别的通道或正式环境的桥。换完的健康检查还要看到本通道运行目录的审计日志多出一行，否则说明端口上应答的是别的桥。
- `call` 用测试凭据补上缺的 `acc`、`year`、`operator`、`date`（今天）。口令只进 `password_enc`。请求和响应擦掉密钥后写进会话目录。
- `sql` 只能打到测试账套的两个库。快照窗口里允许写，用来造测试数据。
- `sql`、`call`、`deploy` 执行前都在服务器上确认：两个快照都在、没有「已还原」标记、看门狗至少还有 5 分钟。看门狗已经触发就拒绝，避免把还原之后的写入留在测试账套里。
- 同一个会话里可以并行跑多条 `call`、`sql`、`audit`、`status`（例如按功能拆开的几个测试脚本同时跑）：每条命令用自己的 SSH 主连接，本机和服务器上的查询、结果、状态和审计副本都带本次调用的标记（进程号加随机数），互不覆盖，服务器上的副本用完即删。`open`、`deploy`、`close`、`reset`、`extend`、`comprobe build` 要独占：本机在 `<report.dir>/session.lock` 上加锁，它们和 `call`、`sql`、`audit`、`comprobe run` 互斥，谁后到谁直接报错退出（`status` 不加锁）。这把锁只管同一台机器上的命令。
- `comprobe run` 的脚本含写步骤时，按看门狗剩余时间算一个写入预算（到点前 3 分钟为止，最多 900 秒），`comprobe.exe` 在每个写步骤前核对，超出就停下不再写。改过探针源码或升级后先 `comprobe build`。探针的用法见 [`co/probe/README.md`](../probe/README.md)。
- 升级本机代码之前，最好先 close 所有打开的会话：服务器脚本只在 open 和回归开始时上传。仍用旧脚本打开的会话，`status`、`call`、`audit`、`close` 会退回不带标记的旧文件名继续工作并打印警告，这时并行命令可能互相覆盖文件；close 之后再 open 就换成新脚本。
- `extend [--minutes N]` 把看门狗的到点时刻往后推 N 分钟（缺省 60，每次 10 到 120），会话不关，一段连续的调试不必 close 再 open。只处理所有者为 `session`、两个快照都在、没有「已还原」标记、看门狗在且没触发、至少还剩 1 分钟的会话，否则拒绝，退出码 1。新的到点时刻封顶在打开后 240 分钟，封顶后能延长的不足 5 分钟就拒绝（「会话已到 240 分钟上限，请 session close」）。服务器上的 `watchdog-extend.ps1` 原地改看门狗任务的触发时刻（不删不重建，任何时刻都有看门狗），任务不在、正在还原、已触发或有 `done` 时拒绝，并按服务器会话标记里的打开时间再核对一次 240 分钟上限。成功打印 `extend ok, 看门狗到点 HH:mm（会话已开 X 分钟，最多 240）`；两边会话标记记下新的到点时刻（`deadline`）和延长次数，`status`、`sql`、`call`、`deploy` 的窗口检查读的就是看门狗任务的时间，随之生效。每次的步骤记在会话目录的 `extend-<n>/`。看门狗仍是兜底：没人延长，到点照样还原。升级前打开的会话服务器上没有这个脚本，先 close 再 open。
- `run_e2e --in-session` 在会话里跑用例，见「会话内跑用例」。它和 `close`、`reset`、`deploy` 一样独占通道锁。
- `close` 只处理所有者为 `session` 的会话：停服务、从快照还原、同会话取指纹、放开多用户、比对，然后删快照、解除看门狗、启动服务。两边都没有标记、快照和看门狗时打印 `already-closed`，退出码 0。
- `reset` 把测试账套的两个库还原到本次会话的快照，会话保持打开，约 1 分钟（close 再 open 要 4 到 7 分钟）。两轮探针之间要回到干净基线时用它；调试结束用 `close`。前提：所有者为 `session`，两个快照都在、没有 `done`，看门狗至少还有 15 分钟（不足时直接 close）；和 `close` 一样独占通道锁。它停服务、`snapshot-revert.ps1 -KeepSnapshot` 还原（不删快照）、用还原会话内的指纹与 `fingerprint-snapshot.json` 比对、启动服务，打印 `reset ok <秒数>`；有差异或任何一步失败退出码 1，会话仍然打开；服务没停下就不还原；还原期间看门狗到点（快照不在或有 `done`）时提示改用 `close`。看门狗不取消，到点时间不变；不读审计、登录数和 MsgCenter。步骤日志在会话目录的 `reset-<n>/`，每次结果追加到 `resets.json`，close 的报告会提到。`close` 照常做完整的还原、删快照和核对。服务器脚本是旧版（不认 `-KeepSnapshot`）时拒绝，先 close 再 open。

#### 会话内跑用例

开发时反复跑同一批用例，不必每次都快照、还原：先 `session open`，再在会话里跑。

```bash
RUN="uv run --no-project --python 3.12 --with cryptography python -m co.e2e.run_e2e"
$E2E open --watchdog-min 120
$RUN --in-session --cases health,login,sale-create
$RUN --in-session --changed-since origin/main --estimate-min 15
$E2E reset    # 需要干净基准时
$E2E close    # 收工
```

- 不做准备（建目录、上传脚本）、预检、指纹、MsgCenter 核对、快照、看门狗和还原：会话已经持有两个快照和看门狗，还原由 `session close`（或 `reset`）负责。服务器脚本也不重新上传，用的是 open 时那一份。
- 桥源码有改动时照常编译部署，判定与回归第 7 步相同（`--force-deploy` 照样可用）；然后挑单、跑用例，读审计和登录数。`--cases`、`--changed-since`、`--jobs`、`--serial` 与普通回归相同。
- 开跑前核对，不过就退出码 2、不写报告：本机和服务器都有所有者为 `session` 的会话标记（回归自己的 `run` 标记不行），会话不在 `close --keep` 中途，两个快照都在、没有 `done`，看门狗在且剩余时间至少是「预计用时 + 5 分钟」，服务器端 `session-gate.ps1` 通过。预计用时用 `--estimate-min N` 给（缺省取 `watchdog.run_minutes`）；不够时先延长看门狗，或缩小用例范围、调小预计用时。业务时间护栏按预计用时算。
- 不能和 `--dry-run`、`--watchdog-min` 同用；`--estimate-min` 只配 `--in-session`。
- **通道锁：** 整个运行持 `<report.dir>/session.lock` 的独占锁。`close`、`reset` 也要独占，运行期间它们直接报错退出，不会在用例写到一半时还原；`deploy`、`call`、`sql`、`audit`、`comprobe` 同样拿不到锁，免得中途换桥、或别的写入混进用例的数据。反过来，这些命令在跑时 `--in-session` 也直接拒绝（退出码 2）。和别的 session 命令一样，只管同一台机器。
- 跑完再读一次会话状态：运行期间看门狗已还原（有 `done`）或快照不在，判 FAIL，用例结果不可信。部署中途失败时服务若停着、库空闲就拉起来；不做任何还原。Ctrl-C 停在下一步之前，照样写报告，会话保持打开。
- 报告在 `<report.dir>/<时间>-insession-<序号>-<随机>/`，格式与回归相同，另有：`mode` 为 `in-session`，`rollback_verified` 为 `null`，`rollback_note` 为「会话内运行，还原由 session close 负责」，`gate_evidence` 为 `false`，`session_report_dir` 指向会话目录。用例全过时结论可以是 PASS，但不证明已还原。
- 结束时打印「会话内运行结束；需要干净基准时用 session reset，收工用 session close」。
- **不能作为完整回归的结论。** `multi` 不接受 `--in-session`，子进程也不会带它；合并报告遇到 `mode` 为 `in-session` 的通道报告判 FAIL。会话内连续跑几轮，后一轮看到的是前一轮留下的数据，用例结果可能依赖顺序；要和回归一致的起点，先 `session reset`。

#### 忘了 close

看门狗到点会自己停服务、还原、再启动服务。之后：

- 标记是 `session`：执行 `session close`。快照已经不在时，它只核对指纹并清标记。
- 标记是 `run`：不要用 `session close`。等回归进程自己收尾；进程已经没了，就按报告里的人工步骤处理，确认快照和看门狗任务都没有之后，再删本机和服务器上的会话标记。

在这之前不要手工删快照。

#### 空账套造数

造数之前账套本身要先准备好（补丁、年度、日历、配置、系统启用、审批流），步骤和脚本见 [`docs/getting-started.md`](../../docs/getting-started.md)「账套准备」和 [`scripts/account/README.md`](../../scripts/account/README.md)，每一步用账套体检 `reports/account_readiness` 核对。

新建的空测试账套（只有账套参数、科目、人员类别等系统管理里复制过来的设置）可以用 `python -m co.e2e.seed` 经 API 补上回归要用的基础档案，并写出这条通道的测试数据文件：

```bash
SEED="uv run --no-project --python 3.12 --with cryptography python -m co.e2e.seed"
$E2E open
$SEED plan                  # 只读：每一步已存在、待建的对象
$SEED run                   # 按顺序执行；已存在的跳过，可以重跑
$SEED run --only customers,vendors
$SEED run --skip qc_approve,qc_in   # 跳过某几步（在 --only 之后再去掉）
$E2E close --keep           # 核对无误后把结果留作这条通道的基线
```

- 前提：这条通道的配置打开了 `account.seedable`（要求写了顶层 `lane`），并且有一个所有者为 `session` 的打开会话。否则拒绝，不连服务器。是否造数只看 `account.seedable`，不按账套号判断。和 `call`、`sql` 一样共享通道锁、执行前核对快照和看门狗。
- **可选的 `seed` 配置段。** 缺省编码是中性的测试值，不一定符合账套的编码方案和科目表。需要时在 e2e 配置顶层写 `seed` 对象逐项覆盖（`co/e2e/seed/config.py`；不认识的键拒绝，不写则全用缺省）：`seed.date`（造数日期，`YYYY-MM-DD`，须落在账套已建的年度内）、`seed.codes`（部门、客户 / 供应商 / 存货分类、收发类别、结算方式、地区分类、货位的编码）、`seed.cycle_codes`（「新增-修改-删除」用例使用的客户、供应商、部门、仓库、分类、人员、存货编码，账套里必须不存在）、`seed.gl`（`expense_account`、`payable_account`、`bank_account`、`cash_flow_item`）。样例键见 `docs/testing.md` 4.6。
- **会计年度和期间。** 记账汇率、科目年度和逐月结账的终点按账套的会计期间定（`reports/close_check` 缺省返回登录日期所在的年度和期间），不按自然月。
- **预检。** 写入之前，`seed` 先只读核对（`co/e2e/seed/preflight.py`）：每个编码的位数是否符合账套的编码方案（`GradeDef_Base`）、`seed.gl` 的科目在造数年度的科目表里存在且是末级、现金流量项目存在且未关闭。有不合的一次列出全部，并写明该改 `seed` 的哪个键；不通过时不写入任何数据。
- 建什么（编码和名称都在 `co/e2e/seed/data.py`，全是中性的测试值）：计量单位组和单位、收发类别（一级再末级）、结算方式、采购和销售类型、地区分类、银行档案和本单位开户银行、外币美元、不良原因（原因码 `01`，所属类型 1，步骤 `qm_reason`）、客户 / 供应商 / 存货分类、部门、两个普通仓和一个货位仓（`bWhPos` 用 SQL 打开）及其货位、业务人员、客户（含一个带税号的、一个留着不用的）、供应商、存货。
- 审批人：在服务器上用 XQuery 把启用的审批流（`Table_WorkFlowRelease.Status=0`）的 XML 拆成每个审批人一行，取出其中的人员编码（`$<StartUser>` 这类占位忽略），缺的建成人员；e2e 操作员在 `UserHrPersonContro` 里对到专用人员（编码见 `seed/data.py` 的 `OPERATOR_PERSON`，不是任何审批流的审批人，回归 `wf-qm04-cycle` 要先看到提交后操作员不是当前审批人；已对到别的人员时用 SQL 改过来）。造数自己走审批时逐节点把待办改派给这个人员再同意。
- 存货：新增必须带模板，空账套的第一条模板存货用 `co/e2e/seed/sql/inventory_template.sql` 插入（列按现场账套调整），其余按模板复制，再用 SQL 按用途改标志（BOM 母件、免检 BOM 母件、子件、来料检验、批次、普通件）。
- 档案之后写 `testdata.file`：造数的键合并进已有文件，别的键保留；总账的银行科目 `gl.bank_account` 在造数时按 SQL 取本通道账套科目表里的末级银行科目（先本位币户，同为本位币时 `1002` 下的优先），取不到时保留文件里已有的值，再没有才用中性占位值（配了 `seed.gl.bank_account` 就固定用配置的）；已有文件先留一份 `.bak`，重跑不覆盖。缺省路径 `~/.config/u8co/testdata.json`（不带 `lane` 的配置共用的文件）和路径里没有通道名或账套号的文件拒绝写。新增-修改-删除用例的编码写之前逐类核对账套里还没有。跑完会提醒：不带 `--keep` 就 close 时，要把 `.bak` 恢复回去（原来没有文件就删掉）。
- 每一步的请求、响应、SQL 和输出写进会话目录的 `seed-calls/`，进度在 `seed-state.json`。失败时停在那一步，打印桥的错误码、原文、字段、提示和调用记录的路径。
- 单据（`co/e2e/seed/steps_docs_*.py`，排在测试数据文件之后）：两个母件（一个打开质检、一个免检）的标准 BOM（子件行带固定的普通仓，新增并审核）；其他入库（每个存货至少 10 个，批次件带批号）、其他出库、仓库间调拨；固定测试客户的两张销售订单（一张不审核，一张审核后参照发 2 个，再生成销售出库和 1 个的专用发票）；采购单据之前先做采购期初记账（`pu_opening`：按 SQL 看采购管理启用年度 `GL_mend` 第 0 期的 `bflag_PU`，未记账时经 API 调 `openings/post` `{"module":"pu","action":"post"}`，已记账或桥回 409「采购期初已记账」都算已存在，记完再回读；采购管理没启用时这一步失败），否则 U8 拒绝保存采购发票；固定测试供应商的三张采购订单（一张不审核；`po_arr` 审核后只到货 3 个；`po_in` 审核后只直接入库 2 个，再开 1 个的采购发票，不复核。U8 不许同一张订单既到货又直接入库，回归的入库挑单排除有到货的订单，到货挑单排除有直接入库的订单）；来料检验件的订单 → 到货 → 报检 → 检验 → QM03 审批（逐节点把待办改派给操作员对应的人员再同意）→ 参照检验单入库；BOM 母件的生产订单（审核），参照它领料 2 个生成材料出库（材料出库收发类别），两张不提交的产品检验单（QM04，留给 `wf-qm04-*`），再做第三张产品报检单和检验单、走完 QM04 审批后参照它入库 2 个（产成品入库收发类别）——检验单、订单、子件都留有余量给 `mo_alloc`、`qm_pin`、`qmp` 等挑单；免检母件另有一张审核后不动的生产订单（`QcFlag=0`），给 `mo_free` 和 `product-in-from-mo` 挑；客户收款单（审核并制单）和供应商付款单（审核）；另有两张给不良品处理单用例（`qm-*-reject-*`）的检验单（`qmr_*`：来料、产品各一条订单 → 报检 → 检验合格 1、不良 1 → 走完 QM03 / QM04 审批，不入库，用例按 `seed:qmr_arrival`、`seed:qmr_mo` 找回，跳过时用 `--skip` 那 9 步）。自己新建的单据在表头备注或摘要里写 `seed:<步骤名>`，生单按来源找，重跑时已有的跳过、已审核的不再审核；各源单都留有余量给回归挑单。来料检验链和 QM04 依赖账套里的检验方案、生产订单类别、报检自动审核选项，不满足时用 `--skip` 跳过那几步（产品质检链是 `mo_inspect,qm04,mo_inspect3,qm04_pass,qm04_approve,mo_pin`）。收发类别里另建了末级的材料出库、产成品入库两类（编码见 `co/e2e/seed/data.py`），写进测试数据 `stock.material_out_rd`、`stock.product_in_rd`。
- ATO 固定数据（步骤 `ato`，`co/e2e/seed/steps_docs_ato.py`，排在全部单据之后、`close_prior_months` 之前；已有的跳过，可单独 `--only ato`）：存货两个选项子件、选项类（`bCheckItem`，不自制、不采购、不委外）、ATO 模型（`bATOModel`、`bInvModel`、自制、可销售、`bProductBill`）、必选子件和普通 ATO 件（`bATOModel`、不是模型），按模板复制再用 SQL 改标志；物料清单经 API 新建并审核（选项类下两个选项 `optional`、`mutex_rule` 1；模型下必选子件和虚拟的选项类；普通 ATO 件下只有必选子件），选项类审核前核对选配标志（没有就停下、不审核，重跑时删掉重建）；固定测试客户的销售订单（表头备注 `seed:ato`）第 1 行普通 ATO 件 5 个、第 2 行 ATO 模型 3 个，先只保存；第 2 行的选配结果（选项 A）用会话 SQL 写 U8 生成生产订单时读的最少几行（`bom_cbom`、`bom_cbomcomponent`、行上 `iCusBomID`），主键经 `comprobe` 探针登录 U8、在 U8 自己的连接上执行 `sp_GetID`（表名 `bom_cbom`、`bom_cbomcomponent`，计数在 `UFSystem..UA_Identity`，会话 SQL 碰不到）取号，再用会话 SQL 写行；写之前清掉上次半途留下的选配指向（见 `steps_docs_ato_sql.py`）。要先 `python -m co.probe.comprobe build`；有了选配再审核订单——U8 不许审核没有选配的 ATO 模型件行（「ATO+模型件…未选配,不能审核」），普通 ATO 件不用选配；订单已保存未选配、已选配未审核、已审核都能重跑接上；最后把 `ato.*`（`so_id`、`line_plain`、`line_cbom`、`cbom_id`、`model`、`std`、`option`、`base`、`mo_type`、`dept`）合并进通道的测试数据文件。
- 最后一步 `close_prior_months`（`co/e2e/seed/steps_period_close.py`，排在全部单据之后）：按 SQL 看总账（`GL_mend.bflag`）到造数日期所在期间的上一期为止还有没有未结账的期间，有就经 API 调 `periods/close` `{"action":"close","through":true,"fiscal_year":…,"period":<上月>}` 把各已启用模块逐月结到上月，再回读；造的单据都在本月，本月保持未结账，回归的总账记账用例才能记本月的凭证。通道账套不在桥的 `testAccounts` 里（403 `test_account_only`）、桥没开第二级写入总开关（403 `feature_disabled`），或桥拒绝结账（任何 409，例如重用的通道里之前造的单据、未记账凭证落在了已过去的月份）时打印原因、跳过，不算失败；也可 `--skip close_prior_months`。
- 不做：结算方式科目（`Ap_SStyleCode`：`close --keep` 之后跑 `scripts/account/copy-settle-accounts.sql`，`Force=1`，见 `scripts/account/README.md`）、汇率、期初余额（采购期初记账只打记账标志，见上）。
- 不 `close --keep` 就 `close`，造的数据随快照还原一起消失。

### 安全护栏

回归和会话会改测试账套，所以护栏比较多。改动编排器时不要削弱它们。

- **只碰测试账套。** 允许的数据库只有测试账套的两个库和本次的两个快照；`ALTER`、`RESTORE`、`DROP` 之前核对库名。`account.denied` 必须显式写出，测试账套出现在里面算配置错误。
- **配置一致。** 本机配置上传成服务器上的 `e2e.json`，服务器脚本核对它的远程目录就是自己所在的目录；会话标记还在，或者服务器上已有的 `e2e.json` 记下的看门狗、S4U 探测任务或快照还在时，不允许上传新的脚本和配置（改了任务名前缀或账套也拦得住）。例外是本通道自己的 S4U 探测任务（`<前缀>-s4u-probe`，只在 s4u-arm 运行期间存在）：上次运行被中断留下、且不在运行或排队时，自动注销并在日志里记「清掉上次中断留下的探测任务 …（状态 …，上次运行 …）」，再继续；服务器上记下的账套、库名、快照后缀或任务名与本机配置不同时，`status`、`close`、`sql`、`call`、`deploy` 都拒绝。
- **SQL 文本守卫。** 本机先检查每条 SQL（`co/e2e/sqlguard.py`）：拒绝别的库名、三段或四段名称、`EXEC`、`sp_executesql`、`OPENROWSET` / `OPENQUERY` / `OPENDATASOURCE`、`BACKUP`、`RESTORE`、`USE`、`ALTER` / `DROP` / `CREATE DATABASE`、`DBCC`、`xp_`、`SHUTDOWN`、`KILL`、`GRANT` / `REVOKE` / `DENY`、登录和用户的增删改、`sqlcmd` 的 `:` 和 `!!` 命令等。这是防手误的文本检查，不是 SQL 沙箱。
- **时间窗检查。** 每条写 SQL 执行前，服务器上的 SQL 工人确认快照都在、没有「已还原」标记、看门狗至少还有 5 分钟（最多沿用 30 秒内的检查结果）。
- **路径。** 远程脚本只在解析后的路径位于远程工作目录之下时才删除或覆盖文件，不用通配符，不递归删除。换程序时只写桥 `bin\` 里的 exe、exe.config 和它们的 `.prev`。不写 U8 安装目录；唯一的例外是只读地对消息中心的本地库取哈希，开始和结束各一次，变了就在报告里警告。
- **不动桥的配置。** 回归和会话不覆盖桥的 `config.json`、`secret.hex`，也不删审计日志。
- **所有者标记。** 回归不会还原所有者为 `session` 的会话，`session close` 也不会还原回归的快照。
- **结束会话只限自己的库。** `master.dbo.u8co_release_db` 只接受调用者自己拥有的 `UFDATA_` / `UFMeta_` 库；带 `@restore_snapshot` 时快照必须是该库自己的（`source_database_id`）。证书只补 `KILL` 和看会话的权限，`ALTER DATABASE`、`RESTORE` 仍用通道登录作为库所有者的权限。
- **还原失败时保留现场。** 还原失败会留下快照和看门狗，只有确认远端不忙才尝试启动服务，报告写明人工步骤。

### 已知的还原差异

- 指纹是逐表扫描，不是单一时间点。对不上时 `rollback_verified` 为 false，按报告的人工步骤处理，不要先删快照。
- `RESTORE` 回到多用户的那一瞬间，U8 的任务服务可能改写 `U8TaskConfig` 里调度任务的上次/下次执行时间等几列。只有行集合和其余列不变、新时间不倒退且晚于还原开始时，报告才把这几列单独说明；其他变化仍算还原失败。
- **U8 后台表（已容忍）。** 还原会话内的指纹在 `SINGLE_USER` 里取，但 `RESTORE` 到重新占回唯一连接之间，U8 应用服务器（任务服务、报表服务、登录记账，可能是另一台主机上的池连接）可能抢先写入（实测过的有：`U8LoginProcess`、`U8TaskLog`、`tc_ufrefresh`、`MetricProcessEvent`、`MetricValues`、`UAP_Report_StaticReport`、`UA_ToNextYear_base`、`UFTmpTable_<n>_<n>`，元数据库的 `UAP_ReportStaticRpt`）。名单固定在 `co/e2e/fingerprint_bg.py`，只在差异能归到还原之后的 U8 活动时容忍：同一张表在放开多用户之后的指纹里仍在变，或者是还原之后才出现的 `UFTmpTable_<n>_<n>`（`session reset` 不取放开多用户之后的指纹，只容忍后者）。`U8TaskConfig` 仍按上一条判别。业务表（`SO_`、`PO_`、`Rd`、`AP_`、`GL_` 等）不在名单里，差异一律失败；只要有一行不能容忍，整份差异原样列在「指纹差异」里。容忍的行带上依据，列在 `report.md` 的「U8 后台表（已容忍）」一节（`report.json` 的 `background_tolerated`），不隐藏；`session reset` 每次容忍的行和调度记账记进 `resets.json`，close 报告的 reset 说明里汇总行数；多通道合并报告按通道列出「已容忍 U8 后台表 N 行」。
- `SO_SOMain` / `SO_SODetails` 行数不变、校验变了：没有找到会改销售订单的 U8 后台任务，按还原失败处理，不容忍。出现时按报告的人工步骤保留快照排查。
- `UFSystem` 不在快照内：登录记录、锁行、主键计数和凭证导入改动的开放接口令牌行不会被还原，只留下主键断号。报告里的登录次数来自桥的审计。
- 某张表指纹报错（如 `BINARY_CHECKSUM(*)` 不支持某种列）就是没有核对到它，任一侧出错即算还原未证实，前后错误相同也一样。只有 `co/e2e/fingerprint.py` 的允许名单例外：账套库的 `UFTmpTable_<n>_<n>`（U8 会话的临时表，列出表清单之后、计算之前可能已被删除）。
- 停服务要等在途的请求结束（最多约 150 秒），否则 `SINGLE_USER` 可能等不到。桥这一侧有上限：`OnStop` 起 90 秒内进程一定结束（[architecture.md](../../docs/architecture.md)「超时和看门狗」）。`service-stop.ps1` 在服务报 Stopped 之后还确认本通道的桥进程已退出（15 秒不退按路径和进程号结束），残留的桥进程不会带着 U8 连接进入还原；服务本来就是 Stopped 时也会清掉上一次留下的残留进程（先给 5 秒自行退出）。
- **单用户被别人占住。** U8 应用服务器可能以自己的登录连着测试账套库（.Net SqlClient 连接池，可能在另一台主机上）。`SET SINGLE_USER` 之后，池里的连接可能抢先连上，占住唯一的连接：`RESTORE` 失败，`SET MULTI_USER` 报 5064 或 1205，库停在 `SINGLE_USER`。e2e 登录是库的所有者但不是 sysadmin，自己不能 `KILL`。装了 `master.dbo.u8co_release_db`（见「SQL Server」）时，`snapshot-revert.ps1`（看门狗也用它）在每个 `SET SINGLE_USER`、`RESTORE` 之前，以及库还不是 MULTI_USER 时的 `SET MULTI_USER` 之前，在同一批、同一连接里调用它结束占用该库的会话（库已是 MULTI_USER 时不调用，免得杀掉 U8 和桥刚连上的池连接）；过程有 `@restore_snapshot` 参数时改用服务器端的紧凑重试。过程的结束范围、重试参数和日志格式见 [`scripts/lane/README.md`](../../scripts/lane/README.md)。过程不在、没权限或库不归本登录所有时跳过，照旧靠客户端重试：`RESTORE` 之后同一个 TRY 里紧接着再 `SET SINGLE_USER`；`USE` 进不去（924，别人抢先占了唯一的连接、可能已经写入）就报「未能进入 <库>（最后错误 924）」，连 `RESTORE` 一起整批重来。遇到 924、1205、3101、3102、5061、5064、5070 时整批重来（`SINGLE_USER` + `RESTORE` + 同会话指纹），每 2–5 秒一次，最多约 3 分钟；放开多用户也同样重试。仍然失败时报「被另一个连接以单用户模式占住」并附上最近结束过的占用会话，快照完好：请 DBA `KILL` 占用该库的会话，再 `ALTER DATABASE … SET MULTI_USER`，然后重新还原。

### 加用例

用例登记在 `co/e2e/casespec/`，`catalog.py` 汇总全部用例名。一条用例是一个 `CaseSpec`：

| 字段 | 说明 |
| --- | --- |
| `name` | 用例名，`--cases` 用它 |
| `title` | 报告里的说明 |
| `needs` | 依赖的挑单结果（挑单 SQL 的名字） |
| `steps` | 步骤：`call`（调桥并断言状态、错误码和字段）、`read` / `sql`（回读或执行登记过的 SQL）、`apply`（按构造器生成正文再调用） |
| `requires_login` | 需要登录 U8 |
| `optional` | 账套里可能根本没有这类单据；缺单据记 N/A，不算失败。非可选用例缺单据记 SKIP，只有通道打开 `account.sparse_samples` 时记 N/A（见「多条调试通道」） |

规则：

1. 挑单用 SQL 按条件动态选（放在 `casespec/sql_*.py` 或各用例自己的 `*_sql.py`），不写死单据号、编码或金额。账套特有的固定数据放测试数据文件，缺了就 SKIP。
2. 用例在自己的步骤里删掉新建或生成的单据，并回读确认来源的累计数（已领量、入库量、开票数、到货数等）回到原值。快照还原是兜底，不是清理手段。例外写在用例说明里：`invoice-generate`、`ar-invoice-audit`、`sale-invoice-withdraw`（蓝字销售发票复核再弃复后可能删不掉，留给快照还原；红字发票弃复后能删）、`gl-post`（不做取消记账，新建的凭证已记账、科目总账和辅助账的发生额留给快照还原）、`gl-voucher-reverse-cycle`（已记账的原凭证留给快照还原，红字凭证自己删）、`sale-red-from-blue`（蓝字发票复核又弃复后删不掉时同 `invoice-generate`）、`chain-sale-*` 和 `chain-buy-sell`（同上）、`voucher-tax-fix`（同上）、`gl-post-unpost-cycle`（只在记账之后、取消记账之前失败时把凭证留给快照还原）。
3. 新的写路由至少要有一条正向用例和一条拒绝用例（门槛、已是目标状态、下游引用）；能预演的（`meta` 的 `kinds[].dry_run`、`dry_run_routes`）再加一条预演用例，断言预演前后单据和来源累计数都没有变化。
4. 先在调试会话里用探针或 `session call` 把调用跑通，再写成用例。
5. 改完跑 `co/e2e/tests` 的离线测试，确认登记表能列出新名字，再在会话里单跑这条用例。

### 多条调试通道

一条通道 = 一个测试账套 + 一个开发用桥服务 + 一份本机配置。几条通道可以在同一台 U8 服务器上同时开会话、跑回归，互不干扰。每条命令用哪条通道，由环境变量 `U8CO_E2E_CONFIG` 指定配置文件；`run_e2e`、`session`、`comprobe` 都只经 `co/e2e/settings.py` 的 `conf()` 读这一份（`comprobe` 查会话状态时起的子进程继承这个环境变量）。通道名由你起（2–12 位小写字母或数字），下文用 `main`、`lane2`、`lane3`。

#### 准备（每条通道一次）

1. **复制账套。** 由 U8 管理员在系统管理里把一份账套的备份引入为新的账套号（例如 `802`），得到新的 `UFDATA_<账套>_<年度>` 和 `UFMeta_<账套>`。不要在正式账套上开通道。
2. **Windows 登录。** 每条通道一个本机管理员账户（`server.ssh_user`，例如 `u8co-ops-802`），按「Windows」配好密钥登录，并加进 `sshd_config` 的 `AllowUsers`。不能几条通道共用一个登录：预检要求运行 e2e 的登录只能访问自己的两个库，看得到别的通道的库就拒绝。`server.windows_principal` 写了的话，也要每条通道各用一个。注意：这些账户都是本机管理员，公钥都写在共用的 `administrators_authorized_keys` 里，任何一条通道的密钥都能登录成别的通道的账户。所以通道之间的隔离是防配错、防误操作，不是安全边界。
3. **SQL 授权。** 按 `co/e2e/remote/grant-lane.sql.example` 替换占位值后，由 sysadmin 执行一次：建 Windows 登录、`CREATE ANY DATABASE`、把本通道两个库的所有者改成这个登录，最后列出它能访问的 U8 库，核对只有这两个。这一步用 `EXECUTE AS LOGIN` 模拟，看不到经 Windows 组成员身份得到的访问权；以预检（用 SSH 登录的真实令牌逐个查 `HAS_DBACCESS`）为准。
   然后由 sysadmin 重跑 `scripts/lane/install-release-proc.sql`，`LaneLogins` 写上这台实例全部通道的登录（含新通道），还原时才能结束占住本通道库的 U8 连接（见「已知的还原差异」）。预检报告里的 `u8co_release_db` 警告消失即可。
4. **开发用桥。** 每条通道装一个自己的桥服务，与正式桥和别的通道的桥分开：

   ```powershell
   .\install.ps1 -Root C:\ProgramData\U8Co\u8co-802 -ServiceName u8co-802 -Port 18090 `
     -U8Server <U8 应用服务器> -AllowedClients <回归主机 IP> -AllowedAccounts 802
   ```

   `-Root`、`-ServiceName`、`-Port` 各通道互不相同；`-AllowedAccounts` 只放本通道的账套（预检会检查）。防火墙规则与服务同名（分组 `U8Co`），只放行 `-AllowedClients` 到本通道的端口。把这个桥的 `secret.hex` 复制到本机的 `bridge.secret_file`（`0600`）。详见 [`docs/getting-started.md`](../../docs/getting-started.md) 第 2 节。
5. **U8 登录许可。** 每个在跑的桥登录 U8 都占并发站点许可；几条通道同时跑时许可数要够，其他用户也在用同一批许可。
6. **写入策略文件。** 写入策略用例（`wp-*`）要本通道桥的 `config.json` 配 `writePolicyFile`（路径在桥的运行目录之下，例如 `"writePolicyFile": "write-policy.json"`，改了重启桥），测试通道的内容用放行全部的 `{"version": 1, "unlisted": "allow"}`（格式见 [`docs/configuration.md`](../../docs/configuration.md) 第 3 节「写入策略」）。没配时 `wp-*` 记 N/A，其余用例不受影响；配了而文件不在时写回会写上这份放行的内容。`co/e2e/wpolicy.py` 经 SSH 把用例的策略写到临时文件再原子替换，等健康检查的 `write_policy.loaded_at` 变化（最多 10 秒；`loaded_at` 只精确到秒，用例的策略都写 `reloadSeconds: 1`），用完写回原文件（最多试 4 次、每次等 30 秒；文件已是原内容且桥仍是 `ok` 时不再写——内容不变桥不会重载）。写回仍失败时用例 FAIL，并把本通道标记为阻塞：本进程之后的用例全部记 SKIP 并带原因。阻塞标记只在本进程内存里，`multi` 的其他通道、之后的 `run_e2e` 和 `session` 看不到；要手工把策略文件改回去，直到健康检查的 `write_policy.state` 是 `ok`，再跑。
7. **写入前的功能权限检查（可选）。** `perm-write-gate` 要本通道桥的 `config.json` 写 `"writePermission": "enforce"`（`install.ps1` 新装的桥就是这样），没有时记 N/A。这时 `perm-write-positions`、`perm-write-project-field`、`perm-write-mixed-preview` 记 N/A：受限操作员缺功能权限，走不到数据、字段权限核对。回归通道缺省不写这个键（或写 `off`），改了重启桥。
8. **只读例外账套（可选）。** `read-only-exception-*` 用例要另一个测试账套，不能是本通道账套，也不能列在 `account.denied` 里（它不建快照，用例只发预演）：
   - 本通道桥的 `config.json` 把它同时写进 `allowedAccounts` 和 `readOnlyAccounts`，`readOnlyExceptions` 写 [`docs/configuration.md`](../../docs/configuration.md)「只读例外」里采购订单、采购入库单、采购发票和存货新增的那组例子（`accounts` 换成该账套，`callers` 换成要核对的信任项 `name`，不能是 `e2e-other`）；先跑 `--check-config`，再重启桥。只写这一组：另开了相邻操作时 `-closed` 会 FAIL。
   - 本通道的测试操作员用同一编码和口令能登录该账套，并有采购订单、采购入库单、采购发票、存货档案（「存货档案编辑」`AS009`）的权限。
   - 测试数据文件写 `readonly_exceptions` 的 `account`、`year`、`caller`（样例见 `testdata.example.json`；照抄样例而没有这样的账套时删掉这一段）。

#### 本机配置

以 `co/e2e/lane.example.json` 为样本写一份，例如 `~/.config/u8co/lanes/802.json`。下面这些值每条通道都必须不同：

| 项 | 为什么 |
| --- | --- |
| `account.code`（及 `data_db`、`meta_db`） | 各自的库和快照 |
| `server.ssh_user` | 见上面第 2 步 |
| `server.remote_root` | 脚本、`e2e.json`、会话标记、快照文件、桥源码套件都在这里 |
| `snapshot.suffix` | 快照库名 |
| `snapshot.task_prefix` | 看门狗和 S4U 探测计划任务的名字 |
| `bridge.root`、`bridge.service_name`、`bridge.port`（及 `bridge.url`） | 部署、启停、审计日志都只认本通道的桥 |
| `report.dir` | 本机会话标记 `session.json` 放在这里 |

账套较小、部分单据类型根本没有的通道，可在 `account` 里写 `"sparse_samples": true`（要求写了顶层 `lane`）：非可选用例因必需挑单没挑到单据而跳过时记 N/A（「本通道账套没有这类单据（sparse_samples）」），这条通道的全量回归才可能判 PASS。只放过「挑单查询正常但没有结果」；挑单 SQL 出错（报告原因「pick SQL 失败」）、缺测试数据键、登录失败、前序依赖失败照旧 SKIP / FAIL。多通道编排时各通道按自己的配置判定。

另外建议：`account.denied` 列上别的通道的账套号（SQL 守卫会拒绝点名它们的语句）；`account.operator_file`、`bridge.secret_file`、`testdata.file` 用本通道自己的文件（测试数据的编码随账套不同）。

**加载时的检查（启发式）。** 加载配置时看不到别的通道，所以只查一条规则：写了顶层 `"lane"`（2–12 位小写字母或数字）时按通道检查——`server.remote_root` 和 `bridge.root` 的最后一段、`snapshot.suffix`、`snapshot.task_prefix`、`bridge.service_name` 不能是缺省值，且要含账套号或通道名；`bridge.port` 不能是 18089；`report.dir` 不能是缺省目录，最后一段要含账套号或通道名；`server.ssh_user` 不能是缺省的 `u8co-ops`。不满足就报错并逐项列出。没写 `lane` 的配置就是缺省的那一条通道，不查。检查拦得住「复制了样例只改了账套号」，拦不住两份自定义配置恰好撞名，另外预检会核对桥 `config.json` 的 `listenPrefix` 端口就是 `bridge.port`，服务 binPath 正是 `bridge.root` 下的桥。开会话前仍用 `status` 对一遍：

```bash
U8CO_E2E_CONFIG=~/.config/u8co/lanes/802.json python -m co.e2e.session status
```

`status` 先打印本通道的指纹（`lane_tag`、`lane_account`、`lane_ssh_user`、`lane_remote_root`、`lane_snapshot_suffix`、`lane_task_prefix`、`lane_bridge_root`、`lane_service_name`、`lane_bridge_port`、`lane_report_dir`），再打印服务器状态。同一台服务器上的各条通道，这些值必须两两不同。

#### 权限核对

`perm-*` 七条用例（`co/e2e/casespec/perm_check*.py`，纯计算在 `co/e2e/perm_oracle.py`）核对桥 `perm/evaluate`、`perm/snapshot` 给出的权限，与账套库 SQL 独立算出的「应有权限」一致。全部只读。

| 用例 | 做什么 |
| --- | --- |
| `perm-oracle-all-ops` | 按操作员档案（`archives/list operator`，本账套有授权、年度窗口同桥）枚举全部启用操作员，评估操作员逐个 `evaluate`：各数据权限对象「全部 / 编码」、`objects_on`、`data_admin` 与账套库一致 |
| `perm-supervisor-all` | `evaluate` 为账套主管的操作员各对象都是全部、`functions` 非空；测试操作员能否读操作员档案（只有主管能读）与它的 `supervisor` 一致。没有主管记 N/A |
| `perm-empty-ops` | 账套库里出现过（数据权限行、人员对照）而没有本账套授权的操作员：`evaluate` 得 404，或 `supervisor` false、`functions` 为空、受控对象按账套库（没有编码就是一个都看不到）；不存在的操作员 404 |
| `perm-wh-control` | 仓库数据权限打开的账套逐个操作员核对仓库编码；开关关着记 N/A |
| `perm-snapshot-self` | 测试操作员（和评估操作员）自己的 `snapshot` 与账套库一致，并与评估操作员对它的 `evaluate` 完全相同（含 `fingerprint`） |
| `perm-eval-denied` | 不在 `permEvaluateOperators` 里的测试操作员（即使是账套主管）调 `evaluate` 得 403。评估操作员就是测试操作员时记 N/A |
| `perm-read-subset` | 测试操作员（和评估操作员）每个受控对象的档案列表翻页读完，每一行都在自己 `snapshot` 的编码里；列表 403 也算不越权 |

**配置。** 在通道配置的 `account` 里写 `"perm_evaluator_file": "~/.config/u8co/lanes/802/perm-evaluator.json"`（格式和 `0600` 权限同 `operator_file`），并把这个操作员写进本通道桥 `config.json` 的 `permEvaluateOperators`。没写这个键时，需要评估操作员的用例记 N/A（`perm-snapshot-self`、`perm-read-subset` 仍只用测试操作员跑）。评估操作员最好不是测试操作员，`perm-eval-denied` 才有名单外的调用方。正式桥的 `permEvaluateOperators` 留空。

**口径与局限。** 数据权限按 U8 的规则独立再算：`AA_BusObject_base` 打开（`bAuthControl=1`、`iAuthType=0`）、读取会用到、不是账套主管、不是该对象的数据权限管理员（`AA_holdBusobject iAdmin=1`）的对象受控，科目另要总账 `bQryCtlSubj` 打开；编码取 `AA_HoldAuth` 里 `cFuncId` 含 R 的本人和所属角色的行，人员没有行时取 `hr_hi_person`，项目按「大类 + 编码」；存货、客户、供应商在 `AA_AuthClassSet` 里登记按分类授权时，授权码是分类编码，按档案表上的分类列（`AA_AuthClassDic_Base.cBusObCCode`）精确匹配展开成档案编码，同一对象登记多个维度或查不到分类列时按没有授权算。所属角色取响应的 `roles`，没有时取操作员档案的角色（只含本账套有授权的角色），两者都有时核对档案里的角色都在响应里。功能权限（`UA_HoldAuth`）和账套主管在 `UFSystem`，回归账户按设计读不到（SQL 守卫拒绝、预检要求没有访问权），所以只核不变式：有授权的操作员 `functions` 非空、主管各对象全部、`snapshot` 与 `evaluate` 相同。

**不落编码。** 对照 SQL 不输出编码：受控对象只输出「去空格、转大写、去重」后的个数和每个编码 SHA-256 前 7 字节之和，Python 端对响应按同一规则算，两边比个数和摘要和。报告里只有操作员编码、对象名和个数，SQL 输出文件里也没有编码清单。

**字段权限用例（`col-auth-*`）。** 改权限表后不等桥的权限缓存过期，只在桥权限缓存关闭的通道上跑：该通道桥的 `config.json` 须写 `permCacheSeconds: 0`（健康检查 `perm_cache_s` 为 0；见 [`docs/configuration.md`](../../docs/configuration.md)），仅限测试桥，不要写进正式桥。用例先读 `perm_cache_s`（第 0 波健康检查已读到的复用，否则现取一次），缺字段或不是 0 记 N/A「桥权限缓存未关闭（permCacheSeconds≠0）」，不写任何东西。

#### 并行跑

每个终端（或每个测试脚本）固定一条通道：

```bash
E2E="uv run --no-project --python 3.12 --with cryptography python -m co.e2e.session"
# 终端 1：缺省配置 ~/.config/u8co/e2e.json
$E2E open
# 终端 2：通道 lane2
export U8CO_E2E_CONFIG=~/.config/u8co/lanes/802.json
$E2E open
$E2E call v1/login-check
uv run --no-project --python 3.12 --with cryptography python -m co.probe.comprobe run --script probe.json
```

两条通道之间分开的东西：测试库和快照（库名、快照后缀）；服务器上的远程工作目录（脚本、`e2e.json`、会话标记、`done` 标记、快照文件、桥源码套件、`out\` 里的文件、`comprobe` 目录）；看门狗和 S4U 计划任务；桥服务（服务名、运行目录、端口、防火墙规则、urlacl、审计日志；换程序前只等本服务的进程退出，不理会别的通道的同名 exe）；SQL 工人（每个工人自己的查询文件）；本机的会话标记、报告目录和命令锁；SSH 主连接（每个进程、每个 SSH 用户和主机一条）。

分不开的东西（U8 和服务器本身共用）：

- `UFSystem`：登录记录、锁行、主键计数由所有账套共用，也不在快照里。
- U8 并发登录许可（见上面第 5 步）。
- U8 安装目录里的消息中心本地库 `MsgCenter.db`：别的通道在跑时它可能变化，会话结束时的「MsgCenter.db 发生变化」警告可能来自别的通道。
- SQL Server 实例和快照所在的盘：每条通道的快照都占同一块盘，预检各自只查 2 GiB 空闲，几条通道同时大量写入时要留足余量。
- 同一台服务器的 CPU、内存和 SQL 锁：大批量写会拖慢别的通道。

#### 多通道分片回归

把全量用例按分片表分到几条通道同时跑，缩短整轮回归：

```bash
$RUN co.e2e.multi --lane main=~/.config/u8co/e2e.json
$RUN co.e2e.multi --lane main=~/.config/u8co/e2e.json --lane lane2=~/.config/u8co/lanes/802.json
```

- `--lane 通道名=配置文件`：通道名由你起，必须出现在分片表里；配置文件就是该通道的 `U8CO_E2E_CONFIG`。`--assign` 换分片表；`--allow-daytime`、`--watchdog-min`、`--force-deploy`、`--dry-run` 原样传给每条通道。
- 没有 `co/e2e/shards.json` 时用 `co/e2e/shards.example.json`：只有一条通道 `main`，也是缺省通道，所有用例都分给它，所以单通道可以直接 `--lane main=…`。要用别的通道名或几条通道，需要自己的分片表，先让每条通道各自跑一轮完整回归，再用各自的报告生成（见下面「维护分片表」）。
- 第 0 波（`health`、`bad-signature`、`account-foreign`、`login`）每条通道都跑；其余用例每条有一条归属通道，分片表没列的落到 `default_lane`。
- **分片表（`shards.json` 第 2 版）。** 在第 1 版（`wave0`、`lanes`、`default_lane`）之外可写 `lane_classes`：把账套选项不同的一组通道归成一类，例如 `{"full": {"lanes": ["lane3"], "everywhere": [用例名…]}}`。类里的通道是可选的：命令行没给时，归属它们的用例回到 `default_lane`；给了时，`everywhere` 里的用例除在归属通道跑一次外，在这一类到场的每条通道各再跑一次。`everywhere` 只放在这一类账套上结果会不同的用例（核对过账套选项、单据模板或数据形态的差异，例如凭证合并、核销方式、来料控制流程、出库自动带价）；选项相同、只是数据多少不同的用例只要一条归属通道。一条用例需要两套账套时，归属通道放在一套上、`everywhere` 放另一套，不要让它在第三条通道再跑一遍（归属通道缺席时回到缺省通道，仍至少跑一次）。缺省通道不能列进类里；一条通道只能属于一个类；`everywhere` 不能含第 0 波。顶层还可写 `everywhere`（用例名列表）：登录之后每条通道都要跑的用例（如 `compat`），除归属通道外在到场的每条通道再跑一遍，规则同类里的 `everywhere`，另外不能含 `tail` 里的独占用例。第 1 版文件写 `lane_classes`、顶层 `everywhere` 拒绝。起子进程之前先查：各通道配置能加载、同一台服务器上的通道指纹两两不同（主机名按解析出的地址比，别名和 IP 视为同一台；解析不了时，账套号加快照后缀、或服务名加端口相同也拒绝）、每条通道都分到用例、不在业务时间内（或带了 `--allow-daytime`）；不过就退出码 2。
- **归属的限制（`limits`、`reserve`，第 2 版，可选）。** `"limits": [{"lanes": ["lane1", "lane2"], "cases": [用例名…]}]`：这些用例重算时只能归到所列通道（账套选项决定它只在这些账套上能得出结论，或通道配置只在这些通道有），一条用例只能出现一次。`"reserve": ["lane3"]`：这些通道只接别处跑不了的归属用例，用于 `everywhere` 副本本来就集中在它上面的通道。两项只影响重算，不影响分线；写了分片表里没有的通道、或第 1 版文件里写，加载即拒绝。
- **固定用例（`pinned`、`tail`，第 2 版）。** `"pinned": {"lane2": [用例名…]}` 列固定在某条通道的用例：依赖本通道造数、要临时改账套选项或只认测试账套（`testAccounts`）的放在可造数通道，依赖某条通道的历史数据的放在那条通道；反过来核对「非测试账套登录前 403 `test_account_only`（或总开关未打开时 `feature_disabled`）」的 `*-test-only` 用例和写入策略用例（`wp-*`）放在对应的通道。`"tail": {"lane2": ["ia-post-period-end-live", "periods-unclose-reclose", "ia-voucher-post-cycle"]}` 是本通道最后跑的独占用例（存货记账月结、反结账再结账、存货核算制单），须是该通道 `lanes` 名单的最后几条、顺序一致，在登记表里也要注册在最后（实际按登记表顺序跑，不是最后几条时分线打印警告）。两者都只能写必到的通道（不能写类里的通道），用例须已列在该通道的 `lanes` 里，同一用例不能固定两处，`tail` 里的不必再列进 `pinned`；固定的通道与本用例的 `limits` 矛盾也拒绝；违反任一条加载即拒绝。重算分片表不动固定用例，只重分其余的。新用例要固定时把名字同时加进 `lanes` 和 `pinned`，并在用例的单元测试里断言它在 `pinned` 里（参照 `test_casespec_flip.py`）。
- **已知必然 N/A（`known_na`）。** `{"lane2": {"openings-arap-cycle": "原因…"}}` 登记已知在归属通道上必然 N/A 的用例，这些不再触发合并报告的提醒；按通道列用例名和原因，原因必填；重算不会再把用例归到登记了它的通道（数据或选项变了、能跑了就删掉条目）；第 1 版文件写 `known_na`、或写了分片表里没有的通道都拒绝加载；重算分片表时原样保留（登记表已没有、或现属第 0 波的用例去掉）。
- 每条通道一个 `run_e2e` 子进程（工作目录是仓库根，配置里的相对路径按仓库根解析），各自预检、快照、部署、还原。子进程的输出直接写进各通道报告目录的 `multi-<时间>-<序号>-<随机>.log`，不经编排进程，编排进程断开（终端掉线）也不影响它们跑完、还原；子进程的 pid 和日志位置在合并报告目录的 `children.json`。终端只打印启动、结束和每分钟一行进度。某条通道提前中止（许可已满、桥 stopping），另一条照常跑到自己的还原。Ctrl-C 只转发一次给各子进程，还没启动的通道不再启动；`run_e2e` 进入还原阶段后屏蔽中断，直到报告写完，所以不会打断还原。不要强行结束。
- 合并报告写在第一条 `--lane` 的报告目录下 `multi-<时间>-<序号>-<随机>/report.json` 和 `report.md`（与日志同名）：各通道一行汇总（账套、PASS/SKIP/N/A/FAIL、rollback_verified、用时），警告和失败原因，再列全部用例并注明通道，完整性在开头。各通道的报告按子进程最后打印的报告目录找；没打印时只在开跑之后该通道报告目录里恰好新出现一份报告时采用，多于一份就判这条通道没有报告。任一子进程退出码非 0 或判定不是 PASS、有 SKIP 或失败的用例、任一 `rollback_verified` 不是 true、各通道结果的并集缺登记表里的用例、某条通道缺分给它的用例的结果，结论就是 FAIL（退出码 1）。同一条用例在几条通道跑（第 0 波、`everywhere`），每条通道的结果都参与判定，任一通道失败即 FAIL；完整性要求登记表每条用例有结果，且分给各通道的每个（用例，通道）都有结果。第 0 波以外在几条通道跑过的用例另列「多通道用例」表（JSON 的 `spread`），各通道结果并排。非缺省通道上归属这条通道的用例出现 N/A 只记警告（JSON 的 `warnings`）：那条用例当初是在这条通道 PASS 才分过去的，N/A 说明数据变了，考虑重算分片表；另外，一条用例在跑过它的所有通道上都是 N/A、且其中有通道的 `known_na` 没登记时也记警告（本轮它什么都没证明）；`everywhere` 和第 0 波在别的通道多跑的那几遍出现 N/A 不提醒（`sparse_samples` 通道本来就可能没有这类单据）。
- **多通道的同机注意事项。** 同一台服务器上同时跑几条通道时，两个桥的 `cleanOrphanTasks` 都必须保持缺省的 `false`：它们是同一个工作站名，打开后会互删对方的 QM 孤儿任务行。快照所在的盘要按每条通道各 2 GiB 以上留余量（预检各自只查 2 GiB）。一条通道的还原和另一条的用例可能重叠，SQL 负载会叠加；U8 并发登录许可要够用。
- `multi` 不接受 `--in-session`（退出码 2），合并报告也不收 `mode` 为 `in-session` 的通道报告：会话内运行不能作为完整回归的结论。每份通道报告都记录 `git_sha` 与 `bridge_source_hash`，各通道一致时写入合并报告顶层，不一致时合并报告判 `FAIL`（`各通道的构建不一致`）。
- **续跑（`--resume <合并报告目录>`）。** 门禁只有少数用例失败时，改用同一组 `--lane` 加 `--resume`：只跑还缺凭据的用例，与旧报告里仍有效的结果合成一份新的合并报告，可直接交给 `co.e2e.release`。
  - 拒绝（退出码 2，什么都不启动）：桥源码哈希与旧报告不同；旧报告的 `git_sha` 为空或不是 `HEAD` 的祖先；桥套件、`co/e2e`、`co/client` 有未提交改动；旧报告不是当天的（按通道时区）或超过 12 小时（续跑过的报告按其中最早一批结果算，见 `evidence_since`）；旧报告是试运行或组合模式；同时给了 `--dry-run`、`--compose*`、`--force-deploy`。
  - 按（用例，通道）沿用：结果是 PASS 或 N/A、当前分片表仍把它分在这条通道、账套不变、通道 `rollback_verified` 为 true，且旧提交到 `HEAD` 的改动不影响它。通道有用例以外的失败原因、没正常跑完或读不到它自己的报告时，整条通道重跑。换了通道的用例在新通道上重跑。
  - 改动影响：`co/e2e/casespec/` 下的模块按代码里的依赖推导（`case_deps.py`、`case_roots.py`）——用例的构建模块、步骤处理函数、正文构造器、回读与挑单 SQL、失败补偿所在的模块，以及它们的 import 闭包，不维护对照表；汇总模块（`catalog`、`wiring`、`samples`）、步骤引擎等执行层、挑选规则（`coverage*`、`select`）、已删除或没有用例引用的模块，以及任何解析不了的情况都影响全部用例。其余文件按 `casespec/coverage.py` 的规则表算；`co/` 下没有对到具体用例的（回归框架、`remote/*.ps1` 等）影响全部用例，`shards.json`、单元测试和文档不影响。依赖只看代码，不看用例在账套里留下的单据对后面用例的影响，发版前如有疑问仍跑整轮。
  - 没有用例要跑的通道不启动；要跑的通道另带第 0 波和分片表 `tail` 里的末尾用例（记账、结账会处理前面用例留下的单据），照常各自快照、还原、核对指纹。合并时的完整性检查与整轮回归相同（当前分片表的每个（用例，通道）都有结果）。报告写明 `resumed_from`，沿用的用例行带 `reused: true`，沿用的通道单列一行（`reused_from`，判定 `REUSED`，计数只含沿用的用例）。上次失败、重跑后变成 N/A 时结论为 FAIL，须整轮回归。
- **维护分片表。** 加了用例不必改分片表（自动落到 `default_lane`）；要重新按实测结果分配时，给每条通道最近一次全量（或分片回归）的报告，并带上它的报告目录作历史依据：`python -m co.e2e.shard_assign recompute --report main=<report.json> --history main=<报告目录> --report lane2=<report.json> --history lane2=<报告目录> […] --write`。不加 `--write` 只打印差异。`--history` 读该目录下各轮次的 `report.json`（按目录名即时间叠加，合并报告和试运行不算），每条用例在每条通道取最近一次结果，`--report` 盖在最上面；例外是整轮记 N/A 之后会话内（`--in-session`）的 PASS 不算数，因为会话里可以临时改账套选项或先造数。第一份 `--report` 的通道在没有原表时成为缺省通道；必到的通道都要给报告；类里的通道没给报告就不分给它归属用例。
  - 归属只在最近结果 PASS 的通道里挑，且过 `limits`、`known_na`、`reserve`。原归属通道仍可用就不动，其余按耗时从长到短放到预计总时长（含准备、部署、还原和本通道的副本用例）最短的通道，再把较长通道上的用例往较短的通道挪，直到没有能缩短较长那条的挪法。
  - 一条通道都不能归的：原归属通道登记了 `known_na` 或在 `limits` 内就不动，否则归登记了 `known_na` 的通道、`limits` 的第一条或 `default_lane`；写了 `limits` 的用例只在所列通道里挑。
  - 类里的 `everywhere` 用例的归属只在本类之外挑，类外没有可归属的通道时归 `default_lane`（类线可能不在场）；顶层 `everywhere` 用例的归属在报告 PASS 的通道里挑（缺省通道优先），都没 PASS 归 `default_lane`。
  - `lane_classes`、`known_na`、`limits`、`reserve` 原样保留；`pinned`、`tail` 里的用例留在原通道（`tail` 写在名单最后），打印每条通道固定了几条、其中本通道结果不是 PASS 的，登记表已没有或现属第 0 波的固定用例从名单里去掉并提示。
  - 先看打印的差异、各通道预计时长和「everywhere 用例在某通道不是 PASS」的提示，再加 `--write` 写回。原分片表无效时 `--write` 拒绝覆盖。不带 `--history` 时每份报告都必须覆盖登记表（缺用例时拒绝，确要按部分结果重算加 `--allow-partial`）。
  - 在某条通道 PASS 的用例可能依赖前面用例留下的数据或那时的通道配置，分到别的通道后不一定还能过，重分之后先跑一轮分片回归确认，再信这份分片表。分片表里有登记表已没有的用例名（改名、删除）或第 0 波与登记表不一致时只打印警告，照常分配。分片表里只有用例名和抽象通道名，不写账套号和路径。

#### 登录复用对比

桥的 `loginReuse`（[configuration.md](../../docs/configuration.md)）先在一条测试通道上做 A/B，再考虑在正式环境打开。报告里的 `u8_logins` 按请求计数，打开复用后不会变少，不能用来对比；看桥健康检查里的 `logins_opened`（真正登录的次数）、`logins_reused`（复用的次数）和 `logins_closed`（关掉的登录数），都是进程启动后的累计值，也包括同一个桥上别的调用方的请求。

回归报告 `report.json` 的 `bridge_logins`（`report.md` 的「U8 登录」行）是用例阶段前后两次读数之差，同一个桥在这段时间里所有调用方的登录都算在内，对比期间这个桥上不要有别的调用方；前后 `login_reuse` 不一致或计数变小时判为中途重启，差值记为空并标 `restarted: true`。

1. 本通道桥的 `config.json` 保持 `serializeWrites: true`，A 轮写 `"loginReuse": false`，重启桥服务；`$E2E call health` 确认 `login_reuse` 为 `false`，记下三个计数。
2. 串行（`--jobs 1`）跑一轮全量回归，跑完再读一次健康检查：A 轮 `logins_reused` 应为 0，`logins_opened` 的增量就是这一轮的登录次数，`logins_opened` 与 `logins_closed` 相等。
3. B 轮改成 `"loginReuse": true`，重启桥，同一份造数基线、同样的参数再跑一轮；`logins_opened` 的增量应明显变少，`logins_reused` 增加。两轮的用例结果必须一致。跑完闲置 1 分钟以上再读健康检查，`logins_opened` 与 `logins_closed` 应相等（空闲的登录已按时关掉）。
4. B 轮在同一个桥进程里再跑一遍，核对复用的登录在多轮之间不串状态。
5. 任一轮出现 503 `stopping`、`u8_license_full` 或看门狗重启就中止，关掉 `loginReuse` 并保留报告和审计日志。跑的过程中健康检查 `license_packs` 各产品包的 `used` 每个工作站仍只占 1 点。每轮结束、停桥之后，以及任何一次看门狗或强制结束之后，查 `UFSYSTEM..UA_TaskLog` 里本机的登记行：应当没有；有残留时在系统管理里清除，并记进报告。

#### 保留造数结果

新建的空测试账套要先造一批基础数据。做法是正常 `open` 一个会话，用 `sql`、`call` 造完数，然后 `close --keep`：不还原，把造数后的状态留作本通道的新基线。

```bash
$E2E close --keep
```

- **只在可造数通道上用。** 本通道配置要写 `"account": {"seedable": true}`（要求写了顶层 `lane`）。没写 `lane` 的配置加载就报错；上传到服务器的 `e2e.json` 带 `Seedable`，`snapshot-drop.ps1` 不是 `true` 就拒绝。
- **任何远端改动之前的核对。** 本机：开了 `seedable`；会话所有者是 `session`（回归的快照永远还原）；服务器状态和 `sql`、`call` 同一条窗口规则——两个快照都在、没有 `done`、看门狗在、没触发、至少还剩 5 分钟。停服务之后、取消看门狗之前，服务器上再跑 `session-gate.ps1` 和 `snapshot-drop.ps1 -Mode check`：快照名字和源库对、没有 `out\fp-inrevert-*.json`、两个库都是 `MULTI_USER`（否则看门狗可能已经还原过一部分）。任何一项不过都拒绝，退出码 1，快照和看门狗原样保留。旧脚本打开的会话没有 `snapshot-drop.ps1`，也在这一步失败：先不带 `--keep` close，再重新 open。不加 `--keep` 的 `close` 照旧还原；回归（`run_e2e`）总是还原。
- **顺序。** 核对通过后在本机会话标记里记下 keep，取消看门狗，再删掉两个快照（`snapshot-drop.ps1` 再核对一遍，并要求 `done` 已写、看门狗任务已不在），启动服务，最后对两个库取一份新指纹（会话目录里的 `fingerprint-keep.json`），清掉两边的会话标记。不和快照指纹比对。报告结论写「已保留（未还原）」并列出新指纹，`rollback_verified` 为 `false`。
- **取消看门狗之后失败。** 普通的 `close` 不能再还原（`done` 已写），`close --keep` 也不能重试删快照；按报告里的人工步骤处理。只差新指纹时（快照已删、看门狗已取消、本机标记记着 keep），再执行一次 `close --keep`，它只补指纹并清标记。
- **忘了 close 仍会还原。** 看门狗不变：会话没有 close 就到点，造的数照样被还原，要重新造。
- **保留之后请 DBA 做一次 `COPY_ONLY` 完整备份。** 快照已经删了，这份新基线没有别的副本。

#### 正式桥保护与发布

- **保护规则（`co/e2e/protect.py`）。** 从 `U8CO_RELEASE_CONFIG`（缺省 `~/.config/u8co/release.json`，与普通通道配置同格式）读出正式服务器和桥信息。未设置环境变量且缺省路径不存在时不生效；显式设为空串 `""` 表示禁用保护（供离线测试隔离）；显式设为非空路径但文件不存在，或配置文件加载失败直接报错（fail closed）。满足以下任一条件一律受保护：`service_name` 与规范化 `bridge.root` 同时相同（无论主机名如何）；或同服务器（共用 `lane.same_server`：两边 `{server.host, bridge.url 主机}` 有交集，或 `getaddrinfo` 解析地址重叠，解析失败退回字符串比对）且 `service_name`、规范化 `bridge.root`（去末尾 `\`、不区分大小写）、`bridge.port`、规范化 `server.remote_root`、`snapshot.task_prefix` 任一相同。`engine.run`、`flow.prepare_tree`、`bridge_job.deploy_service`、`flow.stop_service`、`flow.start_service`、`session_ops.deploy_session`、`insession.check_session` / `run_in_session`、`guard.start_if_idle`、`session_extend.extend_session`、`wpolicy.write_policy` 与 `comprobe.build` 均在发 SSH 或执行远端改动前直接拒绝，也不会上传远端看门狗。
- **发布命令（`co/e2e/release.py`）。** 唯一允许在 `release_scope()` 内操作正式桥的入口：

```bash
$RUN co.e2e.release --gate <合并 report.json> [--config <release.json>] [--dry-run]
```

校验要求：门禁报告是 `co.e2e.multi` 合并报告（`kind: "multi"`）、`overall == "PASS"`、每条通道 `rollback_verified` 为 `true`、`bridge_source_hash`（由部署阶段写入，试运行或部署前失败为空）非空且等于当前本机 `local_hash()`；门禁 `git_sha` 与当前 `HEAD` 不同且桥套件路径（`kitpack.KIT_ROOTS`）有未提交改动时拒绝（源码哈希一致且套件干净时允许并提示）；部署脚本目录 `co/e2e/remote` 不在源码哈希里，要求它没有未提交改动且与门禁提交相同。`--dry-run` 只做校验并打印目标，不接触远端。正式执行时先持正式桥配置的独占通道锁，检查远端空闲（`assert_idle`，存在会话标记、看门狗或快照时拒绝），再建目录、上传脚本并在屏蔽 `SIGINT`/`SIGTERM` 下调用 `deploy_service(ctx, expect_hash=...)`（上传前与换程序前再次核对工作区源码哈希与门禁一致，不一致立即拒绝；正式桥已是该构建时跳过编译部署）与健康检查，不建快照、不还原、不停其它服务；本命令刻意忽略 `business_hours`。失败时擦除密钥、打印日志目录并提示立即检查正式桥服务状态。成功退出 0，拒绝或失败退出 1。

#### 通道池

`co/e2e/pool.py` 读 `U8CO_E2E_POOL`（缺省 `~/.config/u8co/pool.json`，格式见 `co/e2e/pool.example.json`：`{"classes": {"<类>": ["<配置路径>", ...]}}`），支持按类挑一条空闲通道打开调试会话：

```bash
$RUN co.e2e.pool list                                          # 列出各类各通道的账套与本机状态（idle / session / busy），不连 SSH
eval "$($RUN co.e2e.pool open --class main [--minutes 120])"    # 顺序挑第一条空闲通道执行 session open
```

- `list` 与打开前探测使用 `LOCK_SH|LOCK_NB`，不干扰同通道并行的 `call`/`sql`/`audit`。`open` 对每条通道尝试在通道 `report.dir` 下加非阻塞独占锁 `pool.lock`（持锁至本命令退出；遇 `OSError` 记为 `unusable` 并跳过），跳过已占锁、已有 `session.json` 或 `session.lock` 被独占占用的通道，随后以仓库根为工作目录运行 `python -m co.e2e.session open`（输出流到 stderr）。成功后 stdout 只输出一行 `export U8CO_E2E_CONFIG=<绝对路径>` 并退出 0；仅当子进程在建快照前被拒绝（退出码 2，例如远端不空闲或业务时间护栏）时顺延试下一条，若已进入建快照阶段或出现其他失败则立即以退出码 `1` 停止并提示对该通道执行 `session status`；全部不可用时退出码 `3` 并报告各通道状态，不排队等待。
- 后续 `session call / sql / deploy / reset / close` 照旧使用该环境变量，收工用 `python -m co.e2e.session close` 还原并释放通道。

### 只读路由性能

`python -m co.e2e.perf_reads` 按 `run_e2e` 的方式用环境变量选通道，顺序调用这条通道的桥：列表（首页 500 条、`keys_only` 整轮、`changed_since`）、档案、单据查询、应收应付账龄（常见的逾期提醒查询：按到期日、往来单位 + 业务员分组、只要逾期）、总账摘要、应收应付处理、模拟一轮事件轮询（每类单据和档案各一次 `changed_since`，加处理增量和摘要）、模拟一轮删除扫描。只读，不需要打开会话；每次调用记录耗时、条数、字节，前后各读一次桥健康检查的登录计数。结果写在通道 `report.dir/perf-<时间>/`（`perf.json`、`perf.md`），`--out` 可改。

```bash
U8CO_E2E_CONFIG=~/.config/u8co/lanes/802.json python -m co.e2e.perf_reads --repeat 3
U8CO_E2E_CONFIG=… python -m co.e2e.perf_reads --only health,search,aging   # 冒烟
```

### 兼容性自检的手工演练

改了 `Compat*.cs` 或引用清单时，除 `--selftest` 和用例 `compat-drift` 外，按下面做一遍。前提：打开的调试会话；通道的桥先 `compat/check` 一次、再 `--compat-accept`（接受的账套库部分取自 `state.json`），等一分钟让服务读到新基线。改库结构之后用 `session reset` 还原。换过监控清单的，演练结束要在原清单的桥上重新 `compat/check`、`--compat-accept`。

| 演练 | 期望 |
| --- | --- |
| 在源码副本里给 `res/compat-refs.txt` 加对象、名字模式（`abc%`），给 `SigTable.cs` 加一行正确的签名，部署副本 | `ok`，`recorded` 增加；加的签名行与类型库不符时为 `drift` |
| 上一步之后新建匹配模式的表，给 `*_extradefine` 表加列，改写直接读取匹配表的视图 | `ok` |
| 带模式接受基线，再部署去掉模式的副本；之后改原来 `not compared` 的视图 | 先 `ok`、`recorded` 增加；改后 `<视图>#body` `changed` |
| 只被模式匹配的表：接受基线后删掉，再把它按名字写进清单；之后重建 | 先 `ok`；重建后 `added` |
| 删掉被依赖的视图 | 每个上层视图的 `#deps` `changed` |
| 旧格式的 `baseline.json` | `no_baseline`，各范围的 `error` 写明原因 |
| 占住 `state.json`，或拒绝服务账户读 `compat` 目录，重启服务 | 没有已知差异时 `unknown` 并写明原因，已有的 `drift` 保留；文件不变；恢复后一分钟内正常 |
| 拒绝服务账户写 `compat` 目录 | `unknown` 或原有的 `drift`，写明原因；恢复后一分钟内写入 |
| 写坏 `state.json`，重启后 `--compat-accept` | 接受前 `unknown`；接受后原文件改名 `state-*.bad`，沿用的账套库列在 `kept` |
| 另建运行目录和 `EAI\XML\RsXml` 的副本，用 `--root`、`--u8-home` 指向它们：只改文件时间；占住文件时接受；改内容 | `ok`；文件列在 `kept`；`drift` |

### 对账

`python -m co.e2e.reconcile` 用 U8 自己的报表组件核对报表路由：对每个配对，用等价的过滤条件分别调用我们的路由（按 `next` 翻完）和桥的通用报表 `reports/uap/run`（翻完，第一页带 `verify_readonly`），比较行数、列出的合计和行键集合，并记录组件运行前后账套库的 `@@DBTS`、索引更新计数和新建表数（只读证明）。开发时对正在做的报表跑；U8 升级或打补丁后、`--compat-accept` 之前对全部配对跑（[configuration.md](../../docs/configuration.md)「兼容性自检」）。不在回归门禁里，`run_e2e`、`multi` 不调用它。

```bash
python -m co.e2e.reconcile --list
python -m co.e2e.reconcile --lane l802=~/.config/u8co/lanes/802.json --all
python -m co.e2e.reconcile --lane l802=… --pair dispatch_match cost_finished --period 2026-08
```

- **通道**：`--lane 通道名=配置文件` 可重复，逐条运行。只用通道配置里的测试账套和测试操作员（`account.operator_file`）；桥把该账套列为只读账套时拒绝运行。不开会话、不建快照，但持本通道 `session.lock` 的独占锁，通道上有会话或回归的标记（`session.json`）时拒绝运行。
- **期间**：`--period YYYY-MM`；缺省取总账最近已结账的月份。待制单清单的核对在缺省时用下一个月（未结账，才能预演制单）。
- **样本**：明细账类配对需要一个存货、银行科目或现金科目，缺省从本期数据里取（存货流水账的第一个存货、资金日报里余额不为零的末级科目），`--set inv=… --set bank_code=… --set cash_code=…` 可指定。样本不写进报告。
- **配对表**在 `reconcile_pairs.py`（明细账、勾对、成本明细、出纳类路由）和 `reconcile_pairs_more.py`（已有路由、内部核对、没有对应报表的路由），是可以直接改的数据：U8 报表标识和视图、过滤项（名称同 U8 过滤定义）、合计映射（我们的字段 → U8 结果列名候选）、行键映射、行数口径（`equal` 必须相等；`info` 粒度不同，行数和行键差异只记录）、只读证明的组件类名。列名候选找不到时记 `unmapped`，首次实跑后按 `reconcile.json` 里的结果列补全。
- **内部核对**（没有 U8 报表组件）：`cash_flow_identity`（现金流量明细按项目、期间求和等于 `cash_flow`）；`arap_pending_vouchers`（每个可制单项在预演中被 `arap/voucher` 或 `arap/process/voucher` 接受，每个方向至多 `--dry-cap` 项，缺省 50；`counts.bill` 等于 `close_check` 的 `unvouchered_ar` / `unvouchered_ap`；汇兑损益批次要调用方给损益科目，不预演，单独计数）。
- **没有 U8 对应报表**的路由（不参加对账）：`mo_consumption`、`ca_inputs`、`stock_ledger`、`ia_anomalies`、`production_daily`、`close_status`、`close_check`、`gl_balance`、`bom`、`doc_trace`、`opening_balance`、`fa_*`、`account_readiness`、`arap_writeoffs`、`mgmt/*`、`cash_flow_vouchers`、`options`；`--list` 列出全部及原因。
- **结论**：每个配对 `pass`（全部可比项相等且只读证明通过）、`fail`、`unmapped`（没有不相等的项，但有合计或行键找不到 U8 列）、`error`（取数出错、超过 5 万行）或 `skipped`（账套没有可用的样本，例如没有现金科目；不算失败）。只读证明按组件类名汇总，同一组件的配对全部通过才算通过。
- **输出**：运行目录（缺省通道 `report.dir/reconcile-<时间>/`，`--out` 可改；多条通道时 `--out` 下每条通道一个子目录）里的 `reconcile.json` 和 `reconcile.md`：每个配对的结论、行数、合计、两边计时（含组件的登录等待、GetSql、读取）和只读证明。报告只有期间、日期、计数和合计；行键差异（前 20 个）只在 `reconcile.json`，留在运行目录，不进 git。退出码：0 没有 `fail`、`error`；1 有；2 参数、配置或通道状态不允许运行。

`python -m co.e2e.concurrency_probe --n 6 --rounds 3 [--mode burst|hold]` 验证同一操作员并发登录：只在 `session open` 之后跑（与 `session call` 同一把共享锁、同一条签名调用），只调 `login-check`、小的 `reports/mgmt/cash_stock`、小页 `archives/list`；`burst` 每轮并发 N 个，`hold` 在整份 `cash_stock` 运行期间顺序 3 次 `login-check`。打印表格和 JSON 汇总（另存会话目录 `calls/`），出现 422「登录状态不是 0」退出 1，其他非 200 且非 503 `busy`/`busy_timeout` 退出 2（含 429 `busy`，即队列已满；缺省 `--n` 不会出现）。

### 单据读取比对

改 `vouchers/load` 的读取实现时，证明响应与改动前逐字节相同（键的顺序、取值格式、错误）。在一个调试会话里做，只调 `vouchers/list` 和 `vouchers/load`：

```bash
$E2E open
$E2E deploy                                              # 在改动前的源码目录里执行
python -m co.e2e.load_compare dump --out <目录>/old       # 缺省每个类型按编号均匀取 200 张
$E2E deploy                                              # 在改动后的源码目录里执行
python -m co.e2e.load_compare dump --ids <目录>/old --out <目录>/new
python -m co.e2e.load_compare diff <目录>/old <目录>/new
$E2E close
```

`--operator-file` 换权限受限的操作员（列表权限不足时配合 `--ids`）。导出目录是账套里的单据内容，不提交。

### 每日设置监视

`python -m co.e2e.settings_watch` 每天读一次正式账套的 U8 设置指纹（桥的只读 GET 路由 `meta/settings_fingerprint`，用桥服务密钥签名，不需要操作员口令），与上次比较。没变化：向 Uptime Kuma 推送 up「设置无变化」。变了：把生产的设置复制到测试通道，重跑配置里的销售用例，把结果随推送发出。写入不被拦：设置变化只通知和验证，不影响生产写入。同步只为这一次验证：通道在运行结束时用 `session close` 还原到快照，不留任何改动。

```bash
RUN="uv run --no-project --python 3.12 --with cryptography python -m"
$RUN co.e2e.settings_watch status                  # 状态文件、各通道配置是否合格，不连生产
$RUN co.e2e.settings_watch run --dry-run           # 只读生产：列出变化的部分，哪些能复制、哪些需人工同步
$RUN co.e2e.settings_watch run                     # 正式一轮（夜间；业务时间内拒绝，--allow-daytime 放行）
$RUN co.e2e.settings_watch ack [--acc 001]         # 人工同步完结构类变化后确认，清掉「需人工同步」待办
```

**一轮做什么**（每个被监视的账套，通道一条一条来）：

1. 读生产指纹。第一次运行没有基线：只记录并推 up「已记录设置基线」。
2. 与状态文件比较，得到变化的部分（哈希变了、新出现、消失）。读不到生产指纹：推 down，状态不动。
3. 对变化的部分取明细（`detail=1`，分页），分成两类：数据行（元数据表 `sa_voucherfieldconfig`、`SA_ReferFillConfig`、`SA_VoucherCellCheck`、`SA_FieldExch`、销售单据模板 `voucheritems_base` / `voucheritems_lang` 和默认模板指向 `vouchers`、`AccInformation` 的选项、`AA_Agreement`）能复制；结构（参照视图的列、自定义项列）、开户银行（只外传编码和停用标志，不是整行）和消失的部分不能复制，报「需人工同步」。没有任何可复制的变化时不开通道。有可复制的变化时，**所有**可复制部分（含这次没变化的）都取当前全量行一并同步：通道每次 `close` 都还原到快照，前几次的变化不会留在通道里，只同步这次变化的部分会让通道的设置与生产当前不一致。没变化的部分如果本该能复制却解析不了（例如表多了不支持的列类型），这一轮推 down 并写出部分名、状态不动，次日重试，不会在设置与生产不一致的情况下报「已验证」。每个部分的各页明细必须是同一份数据（哈希相同）：读取期间生产有改动时重读一次，仍不一致同样推 down、次日重试。
4. 对每条映射的通道：`session open`（快照）→ 把可复制的行经通道自己的 `session sql` 写进通道账套（先按 `scope` 范围、`key` 键或整表删，再插入，每批一个事务；有标识列的表另按要插入的标识值删一遍，避免范围外的行占着同一个标识值而撞主键；范围列、键列与列清单不区分大小写对齐；生产只经读路由读，从不写）→ `run_e2e --in-session --cases <配置里的用例>` → `session close`（还原）。close 总会执行（同步或回归抛异常、`open` 超时都会补做；systemd 停止时的 SIGTERM 也先 close 再退出）；close 失败时推 down「测试通道没有还原」，要人工处理。通道锁、业务时间、看门狗都由这些命令自己负责。
5. 推送：有用例失败、步骤出错或有需人工同步的部分推 down，消息写变化的部分（中文名）和失败用例；全部通过推 up「设置变化已验证：…」。
6. 状态文件只在这一轮跑完后更新：验证通过、用例失败、只有需人工同步的部分都更新（同一个变化不会每天重跑）；步骤出错不更新，第二天重试。「需人工同步」的部分记在状态文件的 `manual` 里，之后每次运行（含无变化的）都推 down，直到有人手工同步后执行 `settings_watch ack`；不会因为推过一次就自动变回 up。

**操作员权限自检。** 配置了 `perm_check` 时，每轮结束前调 `perm/check_operations`（只读，不登录 U8）：缺省范围（只读例外已开放的写入操作）调一次，`perm_check.operators` 清单的每一项另调一次。按 `callers` 开放而信任项没有写 `operators.allow` 的操作，缺省范围查不到操作员，要写进清单才会检查。有操作员不存在、已停用或缺功能权限，清单里的操作编号没有登记依据（多半是写错了），所有调用合起来一个操作员都没有检查到，或任一次调用失败，都推 down，消息写账套、操作员和问题，同一处缺失只报一次；处理后下一轮恢复。全部通过时消息写检查的人数。桥须开启 `permCheckOperations`。缺省范围里没有登记依据的操作不推，用 `perm-check` 命令查看。因业务时间被拒绝的一轮和 `--dry-run` 不检查。

**配置**（`~/.config/u8co/settings-watch.json`，或 `U8CO_SETTINGS_WATCH_CONFIG`、`--config`；样例 `settings-watch.example.json`，真实值只放这份本机文件，不进仓库）：

| 键 | 含义 |
| --- | --- |
| `accounts.<账套号>.bridge_url`、`secret_file` | 正式桥地址和服务密钥文件（0600）。读设置指纹是桥的只读 GET 路由（签名覆盖含查询串的完整路径），不需要操作员口令，主机上不放生产操作员凭据；读取用桥自己的数据库登录，只涉及设置类配置表，不含业务单据 |
| `accounts.<账套号>.lanes` | 用这个账套的副本做验证的测试通道配置文件（与 `U8CO_E2E_CONFIG` 同一种）。多条时一条接一条 |
| `state_file` | 状态文件（记每个账套上次的各部分哈希、检查时间、结果、待人工同步的部分），原子写、0600 |
| `cases` | 变化后要重跑的销售用例名（必须在登记表里；显式选用例时与 `run_e2e` 一样，登录类用例需要时自己加上） |
| `kuma_push_url` | 可选。Uptime Kuma「推送」类监控的地址，运行结束推一次 `status=up|down&msg=…` |
| `perm_check` | 可选，`{api_url, token_file, operators}`：u8co-api 地址和访问令牌文件（0600，信任项须有 `perm_evaluate: true`；令牌由部署方更新）。配置后每轮另检查一次操作员权限，见下 |
| `perm_check.operators` | 可选，非空列表，每项 `{accounts, operator, operations}`：在这些账套（3 位账套号，须在该令牌可用范围内）上检查该操作员能否做这些操作（操作编号，写法见 `docs/ref/system/perm.md`，不要求已开放）。同一账套的同一操作员（不分大小写）只能写一项 |
| `watchdog_min`、`estimate_min` | 可选。会话看门狗分钟数（10–120）和 `run_e2e --in-session` 的预计用时；缺省取通道配置 |

**怎么确定哪条通道是哪个正式账套的副本。** 通道是测试账套（见「多条调试通道」），它的设置是否与某个正式账套一致，取决于它是怎么建的：由正式账套的备份引入，或用 `scripts/account/` 的脚本从某个源账套复制了配置（脚本里的 `RefDb`）。源账套就是它在监视配置里对应的账套。通道配置本身不记这层关系，所以由人在 `accounts.<账套号>.lanes` 里写。加载时核对两点：通道的测试账套不能就是被监视的账套；被监视的账套必须写在通道配置的 `account.denied` 里（测试工具从不碰它）。两个通道副本来自不同源账套时，分别写在各自的账套下。

**部署**（由管理员做一次）：

1. 写好监视配置、桥服务密钥文件（0600），在 Uptime Kuma 建一个「推送」监控（建议心跳间隔 36 小时，到点没收到就告警），地址写进 `kuma_push_url`。
2. 把 `ops/u8co-settings-watch.service` 和 `.timer` 复制到 `~/.config/systemd/user/`，把 service 里的 `WorkingDirectory` 改成本仓库检出目录，执行 `systemctl --user daemon-reload && systemctl --user enable --now u8co-settings-watch.timer`；用户单元要在退出登录后运行，需要 `loginctl enable-linger <用户>`。每日 02:30 运行，`Persistent` 关闭（开机补跑会落在业务时间）。service 里 `Environment=PATH` 把 `~/.local/bin` 放进 `PATH`（用户管理器的 `PATH` 不含它，`uv` 通常装在这里；`uv` 在别处时同步改这一行）。停止（`systemctl --user stop`）用 `KillMode=control-group`：SIGTERM 发给整个控制组，不依赖 `uv` 转发；Python 收到后对当前通道 `session close` 还原再退出，`TimeoutStopSec=1h` 给 close（最多 30 分钟）留足时间。
3. 先 `settings_watch status`、`run --dry-run` 看一遍，再手动 `run` 一次建立基线。

**与桥的接口。** 指纹和明细都经 `settings_watch_ops.py` 用 `U8CoClient.settings_fingerprint` 读正式桥（GET `meta/settings_fingerprint?acc=…`；明细加 `detail=1&part=&offset=&limit=`，按 `has_more` 翻页）。明细页的形状只有一份定义：桥 `SettingsFingerprintRoute.DetailBody`，镜像在 `co/client/tests/fixtures/settings_fingerprint_detail.json`（`columns` 全部可读列、`key` 主键、`scope` 复制范围、`replace` 复制方式、`identity`、`rows` 行数组），桥源码、API 模型和这里的解析都对着这份样例测。`copyable` 不是 true、表不在白名单、行数与总数不符的部分一律归入「需人工同步」，不会写错数据。白名单之外的表要复制，先在 `settings_watch_sync.COPYABLE` 登记。某个分块在桥上读取失败（响应里该项带 `error`、没有 `hash`）时这一轮推 down、状态不动，次日重试。

## 探针

COM 探针（`co/probe/`）的用法、步骤表和安全约束见 [`co/probe/README.md`](../probe/README.md)。它和回归共用 `~/.config/u8co/e2e.json` 与调试会话；会改 U8 的步骤只在调试会话开着、两个快照都在、看门狗至少还有 5 分钟时才执行（见「调试会话」）。
