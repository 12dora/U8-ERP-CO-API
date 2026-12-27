"""错误响应体：{"error": {"code", "message", "retryable", "field"?, "hint"?, "detail"?}}。"""

from __future__ import annotations

# 可以原样稍后重试的错误码（请求没有执行，或执行前就被拒绝）。其余一律 retryable=false，
# outcome_unknown 尤其不能直接重试：写入可能已生效。
RETRYABLE_CODES = frozenset(
    {
        "busy",
        "busy_timeout",
        "stopping",
        "u8_license_full",
        "rate_limited",
        "unavailable",
        "store_unavailable",
        "ia_timeout",  # 存货核算脚本超时：提交之前回滚，没有写入
        # 写入策略：都在登录和执行之前拒绝，没有写入
        "write_policy_unavailable",
        "write_frozen",
        "write_window",
        "write_quota",
        "u8_license_hold",
        "ledger_unavailable",  # 幂等台账不可用：执行之前拒绝，或写台账失败已回滚，没有写入
        "compose_time_cap",  # 复合写入超时已回滚，没有写入
        # 账套维护等待数据库锁超时、死锁：事务已回滚，没有写入
        "lock_timeout",
        "deadlock",
    }
)

# 4xx（401 除外）以外也带结构化 detail 的码：结果未定（标量）、档案已保存但 U8 没写某些列（列出这些列）；
# 503 unavailable 另仅透传已知 reason（见 co_bridge._UNAVAILABLE_REASONS）。
_DETAIL_CODES = frozenset({"outcome_unknown", "u8_fields_ignored"})


def carries_detail(status: int, code: str) -> bool:
    """这个错误响应是否带桥给的结构化 detail。"""
    return (400 <= status < 500 and status != 401) or code in _DETAIL_CODES or (status == 503 and code == "unavailable")


_WAIT = "稍后重试（见 Retry-After）"
_NO_PERMISSION = "当前操作员（令牌）无此权限"

# 没有更具体的提示时按错误码给的默认提示。401 和 500 不给提示。
DEFAULT_HINTS = {
    "busy": _WAIT,
    "busy_timeout": _WAIT,
    "stopping": _WAIT,
    "u8_license_full": "U8 许可点数已满，60 秒后重试",
    "ia_timeout": "已回滚，没有写入：稍后重试，或让管理员调大桥的 iaCommandSeconds",
    "write_quota": "账套写入限额已满，按 Retry-After 重试",
    "u8_license_hold": "接口占用的 U8 登录已达上限，稍后重试",
    "write_policy_unavailable": "写入策略文件缺失或无效，所有写入暂停：请管理员检查策略文件",
    "write_frozen": "写入已被管理员冻结，解冻后再试",
    "write_window": "不在允许写入的时段：到允许的时段再试",
    "write_not_allowed": "写入策略没有放行这个账套的这类写入（见 detail 的 type、op），请管理员调整策略",
    "operator_not_allowed": "写入策略不允许这个操作员在此账套写入，换一个操作员或请管理员调整策略",
    "write_limit": "行数或金额超过写入策略的上限（见 detail 的 max、actual），拆成几笔再写",
    "cross_month": "单据日期与登录日期不同月（见 detail）：用单据所在月份的日期登录",
    "rate_limited": "降低调用频率，按 Retry-After 重试",
    "unavailable": "稍后重试",
    "store_unavailable": "稍后重试",
    "outcome_unknown": "写入可能已生效：先用 load/list（或 idempotency/get）核对，不要直接重试",
    "idempotency_mismatch": "同一个 Idempotency-Key 只能用于同样的请求内容",
    "key_fenced": "这个 Idempotency-Key 已核对为未执行并封存，换新键再写",
    "ledger_unavailable": "幂等台账暂不可用，请求没有执行，稍后重试",
    "login_failed": "检查账套、年度、操作员和口令",
    "account_not_allowed": "这个账套不在允许范围内，换一个账套",
    "test_account_only": "结账、核算、期初、坏账、票据、汇兑等第二级写入只对 CO 桥 testAccounts 里的测试账套开放",
    "feature_disabled": "第二级写入默认关闭：桥设 enableReplicatedWrites 并配置 testAccounts",
    "no_permission": _NO_PERMISSION,
    "forbidden": _NO_PERMISSION,
    "state_mismatch": "先 load 看单据当前状态",
    "cascade_incomplete": "已回滚，未写入：按 detail.blocked 处理被锁定或来源不一致的下游单据，或改用 best_effort",
    "cascade_mismatch": "已回滚，未写入：按 detail.mismatches 核对下游单据该列当前值后再重试",
    "cascade_changed": "已回滚，未写入：订单、关联订单或下游单据在预演后发生变化，请重新 dry_run 核对后再提交",
    "parity_violation": "已回滚，没有写入：按 detail.violations 核对来源单据与账套设置",
    # 通用报表（reports/uap/*）
    "missing_filter": "用 reports/uap/describe 查看必填过滤项",
    "bad_filter": "用 reports/uap/describe 查看过滤项和可选值",
    "cursor_mismatch": "翻页时 report、view、filters 须与第一页一致，否则从第一页重新查询",
    "report_not_found": "用 reports/uap/catalog 查找报表标识或菜单编码",
    "report_timeout": "缩小过滤范围（日期、存货、客户等）后重试",
    # 复合写入（/v1/co/transactions）
    "not_composable": "该步骤不支持复合写入，请单独调用",
    "compose_ref": "检查步骤间 $ref 引用的步骤名与路径（只能引用前面步骤的标量结果）",
    "compose_lock": "引用的单据不在预先持有的锁范围内，拆开调用或调整步骤顺序",
    "compose_time_cap": "复合写入超时已回滚，减少步骤或稍后重试",
    "compose_self_block": "该步骤触发自阻塞并已回滚，请拆成单独调用",
    # 销售发票混入退货行校验
    "return_not_billable": "未开票退货单（bneedbill=0）的数量已在原蓝字发货行扣减，不能开具或并入销售发票",
    "quantity_sign_mismatch": "蓝字发货行传正数 quantity，已开票退货行传负数 quantity",
    "red_only_not_allowed": "纯退货红字发票请使用 source_type=sale_return",
    "net_not_positive": "混开蓝字销售发票的净数量和净价税合计均须大于 0",
}

# 只给桥返回的 not_found（单据、档案不存在）；本服务自己的 404（路径不存在、接口未启用）不带提示。
BRIDGE_NOT_FOUND_HINT = "核对类型、id 或编码"


def is_retryable(code: str) -> bool:
    return code in RETRYABLE_CODES


def default_hint(status: int, code: str) -> str | None:
    if status in (401, 500):
        return None
    return DEFAULT_HINTS.get(code)


class FieldValueError(ValueError):
    """模型校验里能指出请求字段的错误：field 是点分路径（如 lines.0.cbdefine5），400 响应带上它和这条说明。
    仍是 ValueError，pydantic 照常收进校验错误（ctx.error），http._validation 从那里取出。"""

    def __init__(self, field: str, message: str) -> None:
        super().__init__(message)
        self.field = field


class ApiError(Exception):
    # retry_after：可以稍后重试的错误写进 Retry-After 响应头（秒），其余为 None。
    # field：出错的请求字段路径（点分，如 lines.0.cinvcode），只用于 400、409（和 403 operator_forbidden）。
    # hint：简短的中文修正提示，构造后按需赋值；None 时按错误码取默认提示。
    # detail：桥给的结构化补充（只用于 4xx，如存货核算拒绝时列出的存货；另有 outcome_unknown 的标量，如 reason、id），
    # 构造后按需赋值。
    def __init__(
        self, status: int, code: str, message: str, retry_after: int | None = None, *, field: str | None = None
    ) -> None:
        super().__init__(message)
        self.status = status
        self.code = code
        self.message = message
        self.retry_after = retry_after
        self.field = field
        self.hint: str | None = None
        self.detail: dict | None = None
        # 桥原始响应的 detail 是否显式包含 reason 键（未知 reason 被过滤后供内部区分旧桥与新版桥，不序列化输出）。
        self.has_reason: bool = False
        # 复合写入（/v1/co/transactions）出错的步骤下标（从 0 起）、步骤路由、是否已回滚与预演失败的提醒码；普通路由为 None。
        self.step: int | None = None
        self.path: str | None = None
        self.rolled_back: bool | None = None
        self.warnings: list[str] | None = None


def bad_request(message: str, code: str = "bad_request", field: str | None = None) -> ApiError:
    return ApiError(400, code, message, field=field)


def unauthorized(message: str = "缺少或无效的访问令牌", code: str = "unauthorized") -> ApiError:
    return ApiError(401, code, message)


def forbidden(message: str, code: str = "forbidden") -> ApiError:
    return ApiError(403, code, message)


def not_found(message: str, code: str = "not_found") -> ApiError:
    return ApiError(404, code, message)


def conflict(message: str, code: str = "conflict") -> ApiError:
    return ApiError(409, code, message)


def unprocessable(message: str, code: str = "unprocessable") -> ApiError:
    return ApiError(422, code, message)


def rate_limited(message: str = "请求过于频繁", code: str = "rate_limited") -> ApiError:
    return ApiError(429, code, message)


def bad_gateway(message: str, code: str = "bad_gateway") -> ApiError:
    return ApiError(502, code, message)


def unavailable(message: str = "服务暂时不可用", code: str = "unavailable") -> ApiError:
    return ApiError(503, code, message)


def timeout_error(message: str = "请求超时", code: str = "timeout") -> ApiError:
    return ApiError(504, code, message)
