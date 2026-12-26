"""/v1/co 的读写分级。唯一的一张表：键是路由的审计动作（CoRoute.action），新路由必须在这里登记。

有写权限：全部 READ、WRITE 路由。只有读权限：只能调 READ 路由。没登记的动作按写处理。
读、写权限来自令牌里信任项配置的声明（缺省 u8co_read、u8co_write）或 scope，见 auth.py。
MGMT（经营管理查询，/v1/co/mgmt/*）只认经营管理权限（信任项的 mgmt_claim / mgmt_scope / mgmt_role），读、写权限都不代替它。
多账套汇总、合并报表、公司间对账（reports/aggregate、consolidation、intercompany_match）按账套返回金额，同样归 MGMT。
PERM_EVALUATE（perm/evaluate、perm/check_operations，查别的操作员的权限）只给信任项写了 perm_evaluate: true 的调用方，且令牌要有读或写权限。
STATS（调用统计，/v1/co/stats/*）只给信任项写了 stats: true 的调用方，同样要有读或写权限；由 may_read_stats 判定。
"""

from __future__ import annotations

READ = "read"
WRITE = "write"
MGMT = "mgmt"
PERM_EVALUATE = "perm_evaluate"
STATS = "stats"
ACCOUNT_OPS = "account_ops"
# 允许出现在 OpenAPI x-u8co-access 中的全部权限分级（唯一属主，测试直接引用）。
ACCESS_LEVELS = frozenset((READ, WRITE, MGMT, PERM_EVALUATE, STATS, ACCOUNT_OPS))

ACCESS = {
    "co:health": READ,
    "co:login-check": READ,
    "co:sale-orders/verify": WRITE,
    "co:dispatches/verify": WRITE,
    "co:vouchers/load": READ,
    "co:vouchers/list": READ,
    "co:vouchers/verify": WRITE,
    "co:vouchers/create": WRITE,
    "co:vouchers/delete": WRITE,
    "co:vouchers/update": WRITE,
    "co:vouchers/change": WRITE,  # 已审核单据变更
    "co:vouchers/head_fix": WRITE,
    "co:vouchers/so_defines": WRITE,
    "co:vouchers/tax_fix": WRITE,
    "co:vouchers/position_clear": WRITE,  # 取消货位
    "co:vouchers/close": WRITE,
    "co:vouchers/generate": WRITE,
    "co:vouchers/lock": WRITE,
    # 复合写入（单事务多步原子提交）。
    "co:transactions": WRITE,
    "co:arap/writeoff": WRITE,
    "co:arap/writeoff/cancel": WRITE,
    "co:arap/writeoff/auto": WRITE,
    # 应收 / 应付制单、取消制单、应收凭证重做。
    "co:arap/voucher": WRITE,
    "co:arap/voucher/delete": WRITE,
    "co:arap/voucher/redo": WRITE,
    # 应收冲应付 / 应付冲应收、并账、红票对冲、取消处理、处理制单；汇兑损益与取消（只对桥的测试账套开放）。
    "co:arap/transfer": WRITE,
    "co:arap/merge": WRITE,
    "co:arap/red_offset": WRITE,
    "co:arap/process/cancel": WRITE,
    "co:arap/process/voucher": WRITE,
    # 应收应付处理记录与期间摘要（事件源，只读）。
    "co:arap/process/list": READ,
    "co:arap/exchange_gain": WRITE,
    "co:arap/exchange_gain/cancel": WRITE,
    # 坏账发生 / 收回 / 计提（只对桥的测试账套开放）。
    "co:arap/bad_debt": WRITE,
    # 应收票据登记、删除。
    "co:notes/create": WRITE,
    "co:notes/delete": WRITE,
    # 票据处理（结算、贴现、背书）。
    "co:notes/process": WRITE,
    # 采购期初记账、取消期初记账。
    "co:openings/post": WRITE,
    # 应收 / 应付期初单据（只对桥的测试账套开放）。
    "co:openings/arap": WRITE,
    # 月末结账、取消结账（只对桥的测试账套开放）。
    "co:periods/close": WRITE,
    # 存货核算正常单据记账 / 恢复记账、期末处理 / 取消期末处理（只对桥的测试账套开放）。
    "co:ia/post": WRITE,
    "co:ia/period_end": WRITE,
    "co:ia/voucher": WRITE,  # 存货核算制单（测试账套）
    "co:ia/voucher/delete": WRITE,  # 存货核算取消制单（测试账套）
    "co:ia/estimate_cost": WRITE,  # 存货核算暂估成本录入（测试账套）
    "co:fa/changes/create": WRITE,  # 固定资产变动单新增
    "co:stock/current": READ,
    "co:stock/position_moves": READ,
    "co:stock/serials": READ,
    "co:stock/serial_history": READ,
    "co:workflow/state": READ,
    "co:workflow/history": READ,
    "co:workflow/tasks": READ,
    "co:workflow/submit": WRITE,
    "co:workflow/withdraw": WRITE,
    "co:workflow/approve": WRITE,
    "co:workflow/disagree": WRITE,
    "co:workflow/return": WRITE,
    "co:workflow/abandon": WRITE,
    "co:workflow/resubmit": WRITE,
    "co:gl/vouchers/load": READ,
    "co:gl/vouchers/list": READ,
    "co:gl/vouchers/digest": READ,  # 凭证摘要（事件源）
    "co:gl/vouchers/create": WRITE,
    "co:gl/vouchers/update": WRITE,
    "co:gl/vouchers/void": WRITE,
    "co:gl/vouchers/unvoid": WRITE,
    "co:gl/vouchers/verify": WRITE,
    "co:gl/vouchers/unverify": WRITE,
    "co:gl/vouchers/sign": WRITE,
    "co:gl/vouchers/unsign": WRITE,
    "co:gl/vouchers/delete": WRITE,
    "co:gl/vouchers/post": WRITE,
    "co:gl/vouchers/unpost": WRITE,  # 取消记账（测试账套）
    "co:gl/vouchers/reverse": WRITE,  # 红字冲销
    "co:gl/vouchers/copy": WRITE,  # 复制凭证
    "co:gl/vouchers/cash_flow": WRITE,  # 现金流量录入
    "co:gl/transfer/pnl": WRITE,  # 期间损益结转（测试账套）
    "co:gl/transfer/custom": WRITE,  # 自定义转账（测试账套）
    "co:gl/transfer/fx": WRITE,  # 汇兑损益结转（测试账套）
    "co:gl/vouchers/compact": WRITE,  # 凭证整理（测试账套）
    "co:gl/options": WRITE,  # 总账选项修改（测试账套）
    "co:archives/get": READ,
    "co:archives/list": READ,
    "co:archives/create": WRITE,
    "co:archives/update": WRITE,
    "co:archives/delete": WRITE,
    "co:archives/customer_person": WRITE,
    "co:archives/customer_fields": WRITE,
    "co:archives/customer_address": WRITE,
    "co:archives/customer_address_add": WRITE,
    "co:archives/customer_address_delete": WRITE,
    "co:archives/customer_invoice_company_add": WRITE,
    "co:archives/customer_invoice_company_delete": WRITE,
    "co:archives/customer_invoice_company": WRITE,
    "co:archives/person_salesperson": WRITE,
    "co:archives/person_operator": WRITE,
    # 只读报表。
    "co:reports/close_status": READ,
    "co:reports/gl_balance": READ,
    "co:reports/gl_aux_balance": READ,
    "co:reports/arap_balance": READ,
    "co:reports/arap_aging": READ,
    "co:reports/bom": READ,
    "co:reports/arap_detail": READ,
    "co:reports/gl_detail": READ,
    "co:reports/order_execution": READ,
    "co:reports/doc_trace": READ,
    # 库存与销售支持报表。
    "co:reports/stock_ledger": READ,
    "co:reports/stock_summary": READ,
    "co:reports/position_stock": READ,
    "co:reports/batch_stock": READ,
    "co:reports/customer_credit": READ,
    "co:reports/price_list": READ,
    # 按角色分族的报表（质量、生产、库龄、采购、销售、收付款与现金流、账务核对，只读）。
    "co:reports/qm_indicators": READ,
    "co:reports/qm_pass_rate": READ,
    "co:reports/production_daily": READ,
    "co:reports/mo_progress": READ,
    "co:reports/mo_consumption": READ,
    "co:reports/mo_lines": READ,
    "co:reports/mo_allocations": READ,
    "co:reports/material_check": READ,
    "co:reports/stock_age": READ,
    "co:reports/stock_forecast": READ,
    "co:reports/purchase_analysis": READ,
    "co:reports/arrival_otif": READ,
    "co:reports/purchase_price_history": READ,
    "co:reports/inspection_pending": READ,
    "co:reports/unbilled_receipts": READ,
    "co:reports/purchase_receipts_daily": READ,
    "co:reports/open_orders": READ,
    "co:reports/sales_price_history": READ,
    "co:reports/customer_churn": READ,
    "co:reports/dispatch_match": READ,
    "co:reports/sales_otif": READ,
    "co:reports/sales_margin": READ,
    "co:reports/receipts_payments": READ,
    "co:reports/notes_due": READ,
    "co:reports/cash_flow": READ,
    "co:reports/cash_flow_detail": READ,
    "co:reports/cash_flow_vouchers": READ,
    "co:reports/close_check": READ,
    "co:reports/ia_anomalies": READ,
    "co:reports/ia_journal": READ,
    "co:reports/ia_ledger": READ,
    "co:reports/ia_en_summary": READ,
    "co:reports/cost_unit": READ,
    "co:reports/ca_inputs": READ,
    # 完工产品成本明细、在产品成本明细。
    "co:reports/cost_finished": READ,
    "co:reports/cost_wip": READ,
    # 银行日记账、现金日记账、资金日报。
    "co:reports/bank_diary": READ,
    "co:reports/cash_diary": READ,
    "co:reports/funds_daily": READ,
    # 期初余额、凭证附件与单据附件列表（只读）。
    "co:reports/opening_balance": READ,
    # 核销记录。
    "co:reports/arap_writeoffs": READ,
    # 待制单清单、系统选项。
    "co:reports/arap_pending_vouchers": READ,
    "co:reports/options": READ,
    # 账套体检。
    "co:reports/account_readiness": READ,
    # 固定资产变动单、折旧。
    "co:reports/fa_changes": READ,
    "co:reports/fa_depreciation": READ,
    # 通用报表（U8 报表组件）：目录、说明、运行，只读。
    "co:reports/uap/catalog": READ,
    "co:reports/uap/describe": READ,
    "co:reports/uap/run": READ,
    "co:gl/vouchers/attachments/list": READ,
    "co:vouchers/attachments/list": READ,
    # 按显示模板读取单据、显示模板结构。
    "co:vouchers/view": READ,
    "co:meta/view": READ,
    # 字段元数据。
    "co:meta": READ,
    # U8 兼容性自检：状态（不登录）、立即检查（登录一次）。
    "co:compat/status": READ,
    "co:compat/check": READ,
    # 档案名称解析、幂等结果查询。
    "co:archives/resolve": READ,
    "co:idempotency/get": READ,
    "co:idempotency/status": READ,
    # 字段标签、单据查询、批量读取单据和档案；设置指纹与单据画像。
    "co:meta/fields": READ,
    "co:meta/accounts": READ,
    "co:meta/settings_fingerprint": READ,
    "co:meta/parity_profile": READ,
    "co:vouchers/search": READ,
    "co:vouchers/load_many": READ,
    "co:vouchers/parity": READ,
    "co:archives/get_many": READ,
    # 票据读取（票据列表走 vouchers/list）。
    "co:notes/get": READ,
    # 公司间对账（多账套只读）、按卖方单据生成买方单据（写）。
    # 对账按往来单位列出数量、金额：只给有经营管理权限的令牌。
    "co:reports/intercompany_match": MGMT,
    "co:intercompany/generate_buyer": WRITE,
    # 多账套汇总、合并报表（只读，需经营管理权限）。
    "co:reports/aggregate": MGMT,
    "co:reports/consolidation": MGMT,
    # 经营管理查询（多账套只读，另需经营管理权限）。
    "co:mgmt/meta": MGMT,
    "co:mgmt/pnl": MGMT,
    "co:mgmt/sales": MGMT,
    "co:mgmt/arap": MGMT,
    "co:mgmt/cash_stock": MGMT,
    "co:mgmt/overview": MGMT,
    "co:mgmt/bs": MGMT,
    "co:mgmt/ratios": MGMT,
    "co:mgmt/ops": MGMT,
    # 当前操作员自己的有效权限（与桥过滤数据用的是同一份）；查别的操作员的权限另有一级。
    "co:perm/snapshot": READ,
    "co:perm/evaluate": PERM_EVALUATE,
    "co:perm/check_operations": PERM_EVALUATE,  # 写入操作的权限自检
    # 调用统计（本服务自己的统计库，不访问桥）。
    "co:stats/usage": STATS,
    "co:stats/candidates": STATS,
    # 测试账套维护（维护类，不归读也不归业务写）。
    "co:accounts/copy": ACCOUNT_OPS,
    "co:accounts/refresh": ACCOUNT_OPS,
    "co:accounts/delete": ACCOUNT_OPS,
    "co:accounts/cleanup": ACCOUNT_OPS,
    "co:accounts/adopt": ACCOUNT_OPS,
    "co:accounts/list": ACCOUNT_OPS,
    "co:accounts/jobs/{id}": ACCOUNT_OPS,
}
# 经营管理路由族（/v1/co/mgmt/*，co_mgmt_core）。MGMT 级别还包括多账套报表，但它们不是这个路由族。
MGMT_ACTIONS = frozenset(action for action, level in ACCESS.items() if level == MGMT and action.startswith("co:mgmt/"))

_NOTE = {
    READ: "**令牌权限：只读**（读或写权限均可，缺省声明 u8co_read / u8co_write）。",
    WRITE: "**令牌权限：写**（缺省声明 u8co_write）；只有读权限返回 403。",
    MGMT: "**令牌权限：经营管理**（信任项的 mgmt_claim / mgmt_scope / mgmt_role，读、写权限不能代替）；没有时 403 mgmt_forbidden。",
    PERM_EVALUATE: "**令牌权限：权限评估**（信任项写了 perm_evaluate: true，且有读或写权限）；否则 403 forbidden。",
    STATS: "**令牌权限：调用统计**（信任项写了 stats: true，且有读或写权限）；否则 403 forbidden。",
    ACCOUNT_OPS: "**令牌权限：账套维护**（信任项写了 account_ops: true，且有读或写权限）；否则 403 forbidden。",
}


def is_read(action: str) -> bool:
    return ACCESS.get(action) == READ


def is_mgmt(action: str) -> bool:
    return ACCESS.get(action) == MGMT


def is_perm_evaluate(action: str) -> bool:
    return ACCESS.get(action) == PERM_EVALUATE


def is_stats(action: str) -> bool:
    return ACCESS.get(action) == STATS


def is_account_ops(action: str) -> bool:
    return ACCESS.get(action) == ACCOUNT_OPS


def may_call(write: bool, read: bool, action: str, mgmt: bool = False, perm_evaluate: bool = False) -> bool:
    if is_mgmt(action):
        return mgmt
    if is_perm_evaluate(action):
        return perm_evaluate and (write or read)
    if is_stats(action) or is_account_ops(action):
        return False  # 分别只认 may_read_stats / may_manage_accounts
    if write:
        return True
    return read and is_read(action)


def may_read_stats(write: bool, read: bool, stats: bool) -> bool:
    return stats and (write or read)


def may_manage_accounts(write: bool, read: bool, account_ops: bool) -> bool:
    return account_ops and (write or read)


def access_of(action: str) -> str:
    """READ、WRITE、MGMT、PERM_EVALUATE、STATS 或 ACCOUNT_OPS（没登记的按写）。写进 OpenAPI 的 x-u8co-access。"""
    if is_mgmt(action):
        return MGMT
    if is_perm_evaluate(action):
        return PERM_EVALUATE
    if is_stats(action):
        return STATS
    if is_account_ops(action):
        return ACCOUNT_OPS
    return READ if is_read(action) else WRITE


def access_note(action: str) -> str:
    return _NOTE[access_of(action)]
