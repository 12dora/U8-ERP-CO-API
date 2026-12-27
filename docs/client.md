# Python 客户端

`co/client/` 是直接调用桥的 Python 库和命令行。它自行签名、加密口令，不经过 API 服务，所以运行它的主机 IP 必须在桥的 `allowedClients` 中。适合运维、排障和集成脚本；面向业务系统时使用 API 服务。

## 安装与凭据

需要 Python 3.12（CI 所用版本）和 `cryptography`。在仓库根目录：

```bash
uv run --no-project --python 3.12 --with cryptography python -m co.client.u8co_client --help
```

或在已安装 `cryptography` 的环境中直接执行 `python3 -m co.client.u8co_client`。

- 桥地址、共享密钥（与桥的 `secret.hex` 相同）的来源和优先级见 [配置参考](configuration.md)「Python 客户端」；密钥不接受命令行参数。
- 口令只在终端提示时输入，没有 `--password`。
- 客户端经 `http.client` 调用桥，不读取 `http_proxy` 等代理变量。

## 命令

除 `health` 外，所有命令都需要 `--acc`、`--year`、`--operator`、`--date`。

| 命令 | 额外参数 |
| --- | --- |
| `health` | 无 |
| `login-check` | 无 |
| `sale-order` / `dispatch` | `--id` `--action verify\|unverify`（专用审核路由；推荐用 `verify`） |
| `load` | `--type` `--id` |
| `verify` | `--type` `--id` `--action verify\|unverify`；采购发票、销售发票另可用 `--action arap_verify\|arap_unverify`（应收审核、应付审核，见 [销售发票](ref/sales/sale-invoice.md#verify)、[采购发票](ref/purchase/purchase-invoice.md#verify)） |
| `create` | `--type`，以及 `--head-json` 和 `--lines-json`，或 `--file`。可新增的类型见 [支持总览](guide/matrix.md)。`stock_opening`（期初结存单）每行建一张单据，响应 `docs` 逐张列出，属复现写入（[写入分级](limitations.md#2-写入分级)） |
| `update` | `--type` `--id` `--file`。可修改的类型和限制见 [修改](guide/vouchers.md#update) |
| `delete` | `--type` `--id` |
| `close` | `--type` `--id` `--action close\|open`，可选 `--line-ids`（逗号分隔的行主键）。可关闭的类型见[关闭与打开](guide/vouchers.md#close)；`sale_quote`、`transfer_request` 只能整单 |
| `generate` | `--type`（目标单据）`--file`，可选 `--source-type`。单张来源给 `--id`（来源单据）；[多张来源](guide/vouchers.md#generate-sources)在文件中给 `sources`，合并检验给 `source_ids`，这两种方式均不带 `--id` |
| `lock` | `--type` `--id` `--action lock\|unlock`。类型只能是 `sale_order` |
| `voucher-head-fix` | `--type dispatch` `--id`，以及 `--addr-code` / `--person-code`（至少一个），给了哪个就要同时给对应的 `--expect-addr-code` / `--expect-person-code`（当前值，空串表示当前为空；`--addr-code ""` 清空地址）。<br>修正已审核发货单的收货地址编码和业务员，并按规则同步下游出库单、发票和应收明细的业务员；<br>回滚是字段与 expect 对调、并带上正向响应的 `undo`（见 [发货单](ref/sales/dispatch.md#head-fix)）。<br>写命令，可加 `--dry-run`、`--idempotency-key` |
| `openings-post` | `--module pu\|ia`，可选 `--unpost`。期初记账或取消（`openings/post`）；存货核算的登录日期须在其启用年度。复现写入 |
| `openings-arap` | `--side ar\|ap --action create\|delete\|verify\|unverify`。<br>`create` 加 `--partner`、`--amount`（负数为反方向余额）、`--account`，可选 `--department`、`--person`、`--digest`、`--currency`、`--exch-rate`；其余动作加 `--id`。<br>应收应付期初单据（`openings/arap`）。复现写入 |
| `periods-close` | `--fiscal-year Y --period P`，加 `--module pu\|sa\|st\|ia\|ar\|ap\|gl`（可选 `--reopen` 取消结账）或 `--through`（各已启用模块逐月结到该期）。月末结账（`periods/close`）。复现写入 |
| `ia-post` | `--fiscal-year Y --period P`，可选 `--unpost`（恢复记账）、`--on-uncosted refuse\|skip`（只用于记账）。存货核算正常单据记账。复现写入 |
| `ia-period-end` | `--fiscal-year Y --period P`，可选 `--cancel`。存货核算期末处理或取消。复现写入 |
| `wf-state` / `wf-history` / `wf-submit` / `wf-withdraw` / `wf-resubmit` | `--type` `--id`。类型为质量单据 |
| `wf-tasks` | 可选 `--type` |
| `wf-approve` / `wf-abandon` | `--type` `--id`，可选 `--opinion` |
| `wf-disagree` / `wf-return` | `--type` `--id` `--opinion` |
| `gl-load` / `gl-void` / `gl-unvoid` / `gl-verify` / `gl-unverify` / `gl-sign` / `gl-unsign` / `gl-delete` | `--period` `--sign` `--no`。`gl-sign` 为出纳签字 |
| `gl-create` | `--file`：`head`（必须有 `sign`）和 2 到 200 条 `lines` |
| `gl-update` | `--period` `--sign` `--no` `--file`，整张替换 |
| `gl-list` | `--period-from` `--period-to`，可选 `--sign` `--date-from` `--date-to` `--maker` `--state all\|unaudited\|audited\|posted\|void` `--after` `--limit`（最多 200） |
| `arc-get` / `arc-delete` | `--archive` `--code`。档案种类、可写性和复合编码的写法见下文 |
| `arc-create` / `arc-update` | `--archive` `--code` `--file`。文件为 `{"fields":{EAI 标签: 值}}`，新增可再带 `template`。<br>`user_define`、`customer_inventory`、`vendor_inventory` 的修改由桥直接改表，只收非主键列（`alias`、`barcode`；对照的客户存货名称、检验设置等），<br>`pay_agreement` 的 `fields` 键是表列名（`cName` 等）。<br>`fa_card` 的修改只收[可直改字段](ref/archives/assets.md#fa-card)（共 12 个，如 `name`、`spec`、`location`、`keeper`），文件可再带 `expect`（要改的字段修改前的值）：`{"fields":{"name":"新名称"},"expect":{"name":"旧名称"}}` |
| `arc-customer-person` | `--code` `--person`，可选 `--expect`。只改客户专管业务员；条件满足时一并改分管部门并同步 `Customer_Auth`。写命令，可加 `--dry-run`、`--idempotency-key` |
| `arc-customer-fields` | `--code` `--file`，文件 `{"fields":{"abbrname":"…","contact":"…"},"expect":{...}}`（键为 `customer_fields` 白名单，见 API 参考；`expect` 可选，建议带上）。只改请求里列出的客户列。写命令，可加 `--dry-run`、`--idempotency-key` |
| `arc-customer-address` | `--code` `--address` `--file`，文件 `{"fields":{"code","name","unit","default"},"expect":{...}}`（改 `name` / `unit` / `default` 时 `expect` 必填）。只改客户已有收货地址。写命令，可加 `--dry-run`、`--idempotency-key` |
| `arc-customer-address-add` | `--code` `--address` `--file`，文件 `{"fields":{"name","unit","default"}}`（`name` 必填）。给客户新增一个收货地址；同编码内容一致的重放不写库。写命令，可加 `--dry-run`、`--idempotency-key` |
| `arc-customer-address-delete` | `--code` `--address` `--file`，文件 `{"expect":{"name","unit","default"}}`（三项必填）。删除客户的一个收货地址（用于回滚新增）；被单据引用、或是默认地址且还有其它地址时被拒。写命令，可加 `--dry-run`、`--idempotency-key` |
| `arc-person-operator` | `--person` `--user`（被对应的操作员，不是登录用的 `--operator`）`--action link\|unlink`。建立或解除人员与操作员的对应（只写账套库的对应表；已有对应要先解除）。写命令，可加 `--dry-run`、`--idempotency-key` |
| `arc-person-salesperson` | `--code` `--salesperson true\|false`，可选 `--dept` `--valid-date` `--expect true\|false`（`--dept`、`--valid-date` 只在设为业务员时给）。<br>设置或取消人员的业务员身份（取消时 U8 删除业务员档案，已在总账辅助核算中使用的人员被拒）。<br>写命令，可加 `--dry-run`、`--idempotency-key` |
| `arc-list` | `--archive`，可选 `--code-prefix` `--name-like` `--changed-since` `--after` `--limit`（最多 500）；<br>`project` 另可 `--project-class`；<br>`exchange_rate` 另可 `--currency`（币种名称）、`--fiscal-year`（省略时取登录日期的年份）；<br>`fa_card` 另可 `--type-code` `--dept-code` `--include-disposed` |
| `list` | `--type`，可选 `--filter KEY=VALUE`（可重复；`verified`、`closed`、`red` 取 true/false；另支持 `inventory`、`source_type`、`source_id`、`source_code`，来源类型须与来源主键或单号之一同时给出）`--keys-only` `--changed-since` `--after` `--limit`（最多 500） |
| `stock` | 可选 `--wh` `--inv` `--batch` `--changed-since` `--after` `--limit`（最多 500） |
| `stock-moves` | 可选 `--wh` `--position` `--inv` `--batch` `--doc-type` `--doc-id` `--date-from` `--date-to` `--changed-since` `--after` `--limit`。`--doc-id` 须与 `--doc-type` 一起使用 |
| `meta-fields` | `--type <类型>`（可选 `--op create\|update\|generate`，`generate` 需 `--source <来源类型>`）、`--archive <档案>`、`--gl`、`--user-defines`（可选 `--class <自定义项类别>` `--values`）四选一 |
| `search` | `--type`，可选 `--code-like` `--partner` `--dept` `--person` `--warehouse` `--maker` `--inventory` <br>`--source-type`（与 `--source-id`、`--source-code` 中的一项同时使用）<br>`--date-from` `--date-to` `--verified true\|false` `--closed true\|false` `--after` `--limit`（最多 200）<br>`--define defineN=值` `--define-like defineN=值` `--define-prefix defineN=值`（表头文本自定义项，可重复，最多 4 个键） |
| `load-many` | `--type` `--ids 101,102`（1 到 20 个；经 U8 组件读取的类型最多 5 个） |
| `report-order-exec` | `--type`，可选 `--id`、`--code`、`--date-from`、`--date-to`、`--partner`、`--inv-code` 等。`--inv-code` 只返回指定存货的订单行，不能与 `--id` 同用 |
| `arc-get-many` | `--archive` `--codes C900001,C900002`（1 到 20 个） |
| `voucher-view` | `--type` `--id`。按 U8 显示模板读取单据：模板上可见的表头字段、表体列与行，标签取自账套模板（[按显示模板读取](guide/vouchers.md#view)） |
| `meta-view` | `--type`。不读取单据，列出该类型的全部显示模板及每张模板上可见的表头字段、表体列（[显示模板结构](ref/system/meta.md#view)） |
| `resolve` | `--item ARCHIVE=Q`（可重复，1 到 20 项，如 `--item customer=甲公司 --item inventory=示例存货X1`），可选 `--limit`（1 到 20）`--include-disabled` |
| `idem-get` | `--route`（任一写路由的桥路径，如 `/v1/vouchers/create`）`--key`，可选 `--caller`（缺省按 `direct` 查询） |
| `report-account-readiness` | 可选 `--as-of yyyy-MM-dd`。账套体检（[账套准备](getting-started.md#account-setup)） |
| `compat status` | 可选 `--detail`。U8 兼容性自检的最近结果，不要账套和口令、不读口令（[兼容性自检](ref/system/compat.md#status)） |
| `compat check` | 公共参数。立即自检并探测本账套库的结构，登录一次，须账套主管（[兼容性自检](ref/system/compat.md#check)） |

其余命令（只读报表、附件列表等）以 `--help` 为准。

档案（`--archive`）：

- 只读：`account`、`trade_class`、`operator`、`role`；`customer_address`、`customer_invoice_company` 经 `archives/*` 只读，写入用专用路由。
- `fa_card` 可新增、修改可直改字段、撤销本期新增；`equipment` 只能读和新增。
- 可写（`template` 不适用）：`currency`、`voucher_sign`、`exchange_rate`（`fields` 接受 `rate`、`adjust_rate`）、`reason`（编码最长 10，`fields` 接受 `name`、`Reasontype`、`ReasonMemo`）、`customer_bank`、`vendor_bank`、`customer_contact`、`vendor_contact`。
- 其余档案（客户、供应商、存货、部门、人员、仓库及分类，`position`、`unit`、`unit_group`、`settle_style`、`rd_style`、`purchase_type`、`sale_type`、`district_class`、`bank`、`aa_bank`、`expense_item`、`project`、`user_define`、`customer_inventory`、`vendor_inventory`、`pay_agreement` 等）可新增、修改、删除；`project` 被单据、凭证引用时桥拒绝删除。
- 复合编码：
  - `project` 写 `<项目大类>:<项目编码>`；
  - `customer_address`、`user_define`、`customer_inventory` 写 `<第一段>:<第二段>`，`vendor_inventory` 写 `<供应商编码>:<存货编码>:<供应类型>`；
  - `exchange_rate` 写 `<币种>:<年度>:<期间>[:<日>]`（如 `美元:2026:1`），`arc-get` 另接受 `<币种>:<yyyy-mm-dd>`，返回该日单据会使用的汇率；
  - 银行账户、联系人写 `<客户或供应商编码>:<银行账号或联系人编码>`，新增联系人写 `<客户或供应商编码>:`，由 U8 自动编号。

完整的档案清单和字段见 [档案总表](ref/archives/overview.md#kinds) 和各档案页。

`--file` 为 UTF-8 JSON：

- 新增必须同时有 `head` 和 `lines`；修改至少有其中一项，`lines` 每行带 `op`。
- 生单行通常填写 `source_line_id`、`quantity`。`head` 和 `lines` 能否省略取决于目标及来源。采购订单参照请购单须给 `head.cvencode`，采购发票须给 `head.cPBVCode`，材料出库参照生产订单须给 `head.cwhcode`、`head.crdcode`，生产订单参照销售订单须给 `head.mo_type`。见[参照生单](guide/vouchers.md#generate)。
- `--source-type`：`purchase_in` 可取 `purchase_order`（缺省）或 `qm_incoming_check` 等；`production_order` 只取 `sale_order`（ATO 模型行）。其他目标见 [参照生单](guide/vouchers.md#generate) 和各单据页。

写命令（`create`、`update`、`delete`、`verify`、`close`、`generate`、`lock`、审批动作、凭证写操作、档案写操作、`openings-*`、`periods-close`、`ia-*`）可加 `--dry-run` 做预演：

- 能回滚的操作真实执行后回滚，不写入，响应带 `mode`、`docs`、`warnings`。
- 专用审核命令 `sale-order`、`dispatch` 不支持预演，改用 `verify`。

全部写命令（含两条专用审核命令）可加 `--idempotency-key <键>`（1 到 128 个可见 ASCII 字符）：超时或断线后用同一个键重发，U8 中只执行一次。`--dry-run` 与 `--idempotency-key` 不能同时使用。

`--changed-since` 填上一轮第一页的 `watermark`，整轮读取完成后再推进水位。`list`、`stock`、`stock-moves` 的 `--after` 填上一页返回的整数 `next`；凭证和档案的游标是字符串，原样传入。`fields` 中值为 null 的标签不发给 U8。

成功时将响应 JSON 打印至标准输出；失败时在标准错误输出错误码和说明（桥返回出错字段和提示时一并输出，如「（字段 lines.0.cinvcode）」「提示：…」），并以非 0 退出。

## 库

```python
from co.client.u8co_client import U8CoClient, U8Call

client = U8CoClient("http://192.0.2.10:18089/u8co", secret_hex, timeout=90)
call = U8Call("801", "2026", "op001", password, "2026-01-15", 9000000001, "")
doc = client.load_voucher(call, "sale_order")
```

账套、年度、操作员、口令、日期和单据主键放在 `U8Call` 中（来源单据的 id 也放在 `U8Call.doc_id`）。

| 方法 | 作用 |
| --- | --- |
| `health`、`login_check` | 健康检查、登录检查 |
| `verify_sale_order`、`verify_dispatch` | 两条专用审核路由（推荐 `vouchers/verify`） |
| `load_voucher`、`verify_voucher`、`delete_voucher` | 读取、审核、删除 |
| `create_voucher(call, VoucherDraft)` | 新增。期初结存单每行建一张单据，返回的 `docs` 逐张给出 `id`、`code`、`line`、`wh`、`inv`、`qty` |
| `update_voucher(call, VoucherEdit)` | 修改 |
| `close_voucher(call, kind, action, line_ids)` | 关闭、打开 |
| `lock_voucher(call, kind, action)` | 销售订单锁定、解锁 |
| `position_clear(call, kind, line_id=None)` | 取消库存单据整张或一行已指定的货位（`call.doc_id` 是单据 id，`line_id` 是表体行主键）。命令行 `position-clear --type other_out --id N [--line-id M]` |
| `voucher_head_fix(call, HeadFix(kind, fields, expect))` | 已审核发货单表头修正（`call.doc_id` 是发货单 id；`fields` 键 `addr_code`、`person_code`，`expect` 给当前值；回滚时带正向响应的 `undo`） |
| `voucher_tax_fix(call, TaxFix(kind, lines))` | 销售发票行税额拆分修正（`call.doc_id` 是发票 id；`kind` 为 `sale_invoice`，`lines` 是 `TaxFixLine(id, imoney, expect)` 的元组：发票行主键、新无税金额、当前无税金额） |
| `voucher_so_defines(call, SoDefines(kind, fields, expect, empty_values=(), cascade=False, cascade_mode=None, cascade_snapshot=None))` | 销售订单表头自定义项写入（`call.doc_id` 是订单主键；`fields` 为 `cdefine1`–`cdefine16` 的键值，`expect` 的键须与 `fields` 完全一致，`None` 或空串表示当前为空，<br>`empty_values` 给出额外按「空」处理的标记，<br>`cascade=True` 同时写下游单据表头；<br>409 `state_mismatch` 时 `U8CoStateMismatch.current` 是当前原值；`cascade_mode`、`cascade_snapshot` 见[销售订单](ref/sales/sale-order.md)）。<br>命令行 `voucher-so-defines --type sale_order --id N --set cdefine1=文本A --expect cdefine1=`，连带另用 `--cascade`、`--cascade-mode`、`--cascade-snapshot` |
| `generate_voucher(call, VoucherGen)` | 参照生单 |
| `generate_from_sources(call, InvoiceSources(sources, head, source_type, kind))` | 多来源生单。`kind` 是目标类型，缺省 `sale_invoice`；来源主键在 `sources` 内 |
| `generate_merged_check(call, MergedCheck(source_ids, head, lines, rules, kind))` | 合并检验。`kind` 缺省 `qm_product_check`，来料检验填 `qm_incoming_check` |
| `post_openings(call, module="pu", action="post")` | 期初记账（`action="unpost"` 取消） |
| `openings_arap(call, side, action, doc_id=None, **create)` | 应收（`side="ar"`）/ 应付（`"ap"`）期初单据：`action="create"` 时以关键字提供 `partner`、`amount`、`account`（可选 `department`、`person`、`digest`、`currency`、`exch_rate`）；<br>`delete`、`verify`、`unverify` 仅需 `doc_id`。字段组合无效时本地抛出 `ValueError` |
| `close_period(call, PeriodClose(module, fiscal_year, period, action="close", through=False))` | 月末结账（`action="reopen"` 取消；`through=True` 时 `module` 写空串）。`PeriodClose` 在 `co.client.u8co_periods` |
| `ia_post(call, IaMonth(fiscal_year, period, action, on_uncosted=""))`、`ia_period_end(call, IaMonth(fiscal_year, period, action))` | 存货核算记账（`post` / `unpost`，`on_uncosted` 为 `refuse` / `skip` 或空串）、期末处理（`run` / `cancel`）。`IaMonth` 在 `co.client.u8co_ia` |
| `ia_voucher(call, IaVoucherAsk(ids=((type, id), …) 或 month=M, types=(), merge="", sign="", digest="", voucher_date=""))`、`ia_voucher_delete(call, pz_id)` | 存货核算制单（`merge` 为 `per_bill` / `all` 或空串）、取消制单。`IaVoucherAsk` 在 `co.client.u8co_ia_voucher` |
| `ia_estimate_cost(call, lines, expect=())` | 存货核算暂估成本录入（第二级写入）：`lines` 是 `IaEstimateLine(inbound_line, unit_cost, amount=None)` 的列表（`co.client.u8co_ia_estimate`），<br>`expect` 是改前的值；命令行 `ia-estimate-cost --line LINE=COST[:AMOUNT] --expect LINE=COST:AMOUNT` |
| `fa_change_create(call, FaChangeAsk(change_type, reason, card="" 或 asset_no="", value="", site_after="", handler="", currency="", exchange_rate=None, work_total=None, work_unit="", work_done=None))` | 固定资产变动单新增。<br>`value` 随 `change_type`：1 原值增加、2 原值减少、11 计提减值准备是金额；4 使用状况、7 折旧方法、10 类别是变动后的编码；5 累计折旧是变动后的累计折旧；6 使用年限是变动后的月数；8 工作总量是变动后的工作总量；9 净残值是变动后的净残值金额。<br>7 改为按工作量计提的方法时要给 `work_total`、`work_unit`（`work_done` 缺省 0）。3、12、13 桥回 409。<br>`FaChangeAsk` 在 `co.client.u8co_fa_change`；命令行 `fa-change` |
| `workflow_state`、`workflow_history`、`workflow_tasks`、`workflow_submit`、`workflow_withdraw`、`workflow_approve`、`workflow_disagree`、`workflow_return`、`workflow_abandon`、`workflow_resubmit` | 审批流 |
| `gl_load`、`gl_list(GlQuery)`、`gl_create(GlDraft)`、`gl_update(GlKey, GlDraft)`、`gl_op` | 总账凭证。`gl_op` 的动作为 `void`、`unvoid`、`verify`、`unverify`、`sign`、`unsign`、`delete` |
| `gl_digest(GlDigestQuery)` | 总账凭证摘要：按期间返回每张凭证的指纹 |
| `arc_get`、`arc_list(ArcQuery)`、`arc_create` / `arc_update(ArcRecord)`、`arc_delete` | 基础档案 |
| `list_vouchers(call, VoucherQuery(...))`、`stock_current(call, StockQuery(...))` | 列表、现存量。列表的来源条件放在 `filter`；`StockQuery.changed_since` 按现存量行版本增量读取 |
| `stock_position_moves(call, StockMovesQuery(...))` | 货位流水，支持按来源单据筛选和增量读取 |
| `report_order_execution(call, OrderExecQuery(...))` | 订单执行。`inv_code` 按存货过滤订单行，不能与 `ids` 同用 |
| `meta_fields(call, FieldsTarget(kind=… \| archive=… \| gl=True, op=…, source=…))` | 字段标签 |
| `search(call, SearchQuery(kind, …))` | 单据查询，来源条件放在顶层；`items` 另有 `partner_name`，有下一页时将 `next` 传入 `after` |
| `load_many(call, kind, ids)`、`get_many(call, archive, codes)` | 批量读取，1 到 20 个（经 U8 组件读取的单据类型最多 5 个）；失败项为 `{id 或 code, error}` |
| `resolve(call, items, limit=None, include_disabled=False)` | 名称 → 编码，`items` 为 `[{"archive": …, "q": …}]`，1 到 20 项 |
| `idempotency_get(call, route, key, caller=None)` | 按幂等键查询首次请求的结果；`route` 写 `/v1/…` 或 `/u8co/v1/…` 均可，可以是任一写路由（`WRITE_ROUTES`） |
| `keyed(key)` | 返回带幂等键的副本：其全部写调用都带 `idempotency_key`，读调用原样发出。一个键只用于一次写操作，重试时用同一个键再建一个副本 |
| `dry()` | 返回预演用的副本：其写调用都带 `dry_run: true`，读调用原样发出，原客户端不受影响。专用审核路由和带幂等键的调用在本地拒绝（`ValueError`）。例：`client.dry().create_voucher(call, draft)` |
| `call(route, fields)` | 发送任意签名 POST。`fields` 中的 `password` 换成 `password_enc`，键顺序保持调用方给出的顺序 |

- 请求正文的键顺序固定：先是公共字段 `acc`、`year`、`operator`、`password_enc`、`date`，再是 `type`、`id`（或凭证键 `period`、`sign`、`no`，或档案的 `archive`、`code`），最后是 `head`、`lines`、`action`、`line_ids`、`fields`、`template`。
- 可选字段为空时不发送。
- 成功响应最多 8 MiB，错误响应最多 64 KiB，超出时为 `bad_response`。

## 错误

所有错误均为 `U8CoError`（`co/client/u8co_errors.py`），`describe()` 将各属性拼接为可读文本：

| 属性 | 说明 |
| --- | --- |
| `status`、`code`、`message` | HTTP 状态、错误码、说明 |
| `field` | 出错字段路径 |
| `hint` | 桥给出的提示；未给出时为空串 |
| `detail` | 桥在 4xx、502 `u8_fields_ignored` 及 503 `unavailable`（仅 `reason: "no_connection"`）上给出的结构化补充（如存货核算记账拒绝时的 `uncosted`、`uncosted_total`）；没有时为 `None` |

- 常见错误码有对应子类，如 `U8CoStateMismatch`、`U8CoRejected`、`U8CoLoginFailed`、`U8CoBusy`。
- 审批流的 `not_submitted`、`already_submitted`、`not_current_approver`、`workflow_disabled` 和 `stock_shortage` 各有子类。
- 存货核算脚本超时（503 `ia_timeout`，已回滚）为 `U8CoIaTimeout`。
- 未识别的错误码仍是 `U8CoError`，保留原 code 和 message。

读取超时缺省 90 秒，比桥的 75 秒长，以便先收到桥给出的结果。存货核算记账、期末处理、期初记账（`openings/post` 的 `module=ia`）和经过存货核算的月末结账（`module=ia` 或 `through`）改用 `long_timeout`（缺省 1000 秒，不小于 `timeout`）。

客户端自身产生的错误码：

| code | 含义 | 能否重试 |
| --- | --- | --- |
| `connect_failed` | 无法连接桥，请求未送出 | 可以 |
| `outcome_unknown` | 请求已送出，但没有读到响应 | 写操作不要直接重试，先核对 |
| `bad_response` | 响应不是可解析的 JSON 或超过上限 | 视情况；写操作先核对 |

其他语言的客户端按 [架构](architecture.md) 中的桥协议实现，并用其中的测试向量对拍。
