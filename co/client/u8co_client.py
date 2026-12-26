"""Linux 调用 u8co。口令只留在内存里，签名覆盖原始请求体字节。"""

from __future__ import annotations

import http.client
import json
import os
import re
import time
import urllib.parse
from dataclasses import dataclass, field
from typing import Any

# 协议原语（密钥派生、口令加密、签名）在 u8co_crypto；从这里再导出，调用方和测试仍可 from u8co_client import。
from co.client.u8co_crypto import (  # noqa: F401
    SignedRequest,
    auth_headers,
    canonical,
    derive_keys,
    encrypt_password,
    sign,
)
from co.client.u8co_errors import (
    connect_failed_message,
    U8CoAccountNotAllowed,
    U8CoAlreadySubmitted,
    U8CoBadRequest,
    U8CoBusy,
    U8CoBusyTimeout,
    U8CoComUnavailable,
    U8CoConnectFailed,
    U8CoError,
    U8CoInternal,
    U8CoLicenseFull,
    U8CoLoginFailed,
    U8CoNotCurrentApprover,
    U8CoNotFound,
    U8CoNotSubmitted,
    U8CoOutcomeUnknown,
    U8CoRejected,
    U8CoStateMismatch,
    U8CoStockShortage,
    U8CoStopping,
    U8CoTransport,
    U8CoUnauthorized,
    U8CoWorkflowDisabled,
    U8CoWorkflowEnabled,
    U8CoWorkflowUnknown,
    _RESPONSE_LIMIT,
    error_from,
    parse_payload,
)
from co.client.u8co_kinds import (
    overwrite_fields,
    CLOSABLE_KINDS,
    CREATABLE_KINDS,
    DELETABLE_KINDS,
    GENERATABLE_KINDS,
    KIND_NAMES,
    UPDATABLE_KINDS,
    VERIFIABLE_KINDS,
    WORKFLOW_KINDS,
    _ALL_KINDS,
    _CLOSABLE,
    _CREATABLE,
    _DELETABLE,
    _GENERATABLE,
    _UPDATABLE,
    _VERIFIABLE,
    _WORKFLOW,
    check_line_ids,
    check_source,
    require_verify,
)
from co.client.u8co_idem import key_fields, with_key  # 幂等键
from co.client.u8co_qm import qm_head  # 检验单表头的 items
from co.client.u8co_sale_out_joint import code_fields, joint_fields, over_fields  # 销售出库单修改的 dispatch、reverify、unverify
from co.client.u8co_gl_arc import U8CoGlArcMixin
from co.client.u8co_stock import U8CoStockMixin  # 货位流水
from co.client.u8co_arc_cus import U8CoArcCusMixin  # 客户主数据专用写入：专管业务员、字段、收货地址（改、增、删）
from co.client.u8co_arc_invoice import U8CoArcInvoiceMixin  # 客户开票单位新增、删除、设默认
from co.client.u8co_arc_person_sales import U8CoArcPersonSalesMixin  # 人员设置 / 取消业务员
from co.client.u8co_head_fix import U8CoHeadFixMixin  # 历史发货单表头修正
from co.client.u8co_doc_ops import U8CoDocOpsMixin  # 已审核单据变更、复合写入、取消货位、税额拆分修正、凭证复制、现金流量录入
from co.client.u8co_compose import ComposeStep, compose_ref  # noqa: F401
from co.client.u8co_so_defines import U8CoSoDefinesMixin  # 销售订单表头自定义项写入
from co.client.u8co_invoice import U8CoInvoiceMixin  # 多张来源单据合并成一张发票（sources）
from co.client.u8co_qm_merge import U8CoQmMergeMixin  # 检验单合并检验（source_ids）
from co.client.u8co_reports import U8CoReportsMixin  # 只读报表
from co.client.u8co_reports_uap import U8CoUapReportMixin, uap_timeout  # 通用报表（U8 报表组件，低频）
from co.client.u8co_meta import U8CoMetaMixin  # 字段元数据
from co.client.u8co_compat import U8CoCompatMixin  # U8 兼容性自检
from co.client.u8co_lock import U8CoLockMixin  # 销售订单 / 采购订单锁定、解锁
from co.client.u8co_openings import U8CoOpeningsMixin  # 期初记账
from co.client.u8co_periods import U8CoPeriodsMixin  # 月末结账
from co.client.u8co_ia import U8CoIaMixin, is_long_call  # 存货核算记账、期末处理；长时操作的读超时
from co.client.u8co_rows import _create_rows, _gen_lines, _present_lines, _present_row, _row  # 表头、表体行的校验
from co.client.u8co_assist import U8CoAssistMixin, dry_fields  # 写预演、名称解析、幂等结果查询与执行判定
from co.client.u8co_lookup import U8CoLookupMixin  # 字段标签、单据搜索、批量读取
from co.client.u8co_parity_profile import U8CoParityProfileMixin  # 账套设置指纹与单据画像
from co.client.u8co_arap_proc import U8CoArapProcMixin  # 应收应付处理：转账、并账、红票对冲、汇兑损益、取消、制单
from co.client.u8co_gl_digest import U8CoGlDigestMixin  # 总账凭证摘要（事件源）
from co.client.u8co_gl_unpost import U8CoGlUnpostMixin  # 总账取消记账（测试账套）
from co.client.u8co_gl_reverse import U8CoGlReverseMixin  # 总账红字冲销
from co.client.u8co_gl_transfer import U8CoGlTransferMixin  # 期间损益结转、自定义转账（测试账套）
from co.client.u8co_ia_voucher import U8CoIaVoucherMixin  # 存货核算制单、取消制单（测试账套）
from co.client.u8co_reports_mgmt_gl import U8CoMgmtGlMixin  # 经营管理报表（总账口径）
from co.client.u8co_reports_mgmt_sa import U8CoMgmtSaMixin  # 经营管理报表（销售分析、往来账期）
from co.client.u8co_reports_forecast import U8CoForecastMixin  # 库存展望、销售毛利分析
from co.client.u8co_notes_read import U8CoNotesReadMixin  # 票据读取
from co.client.u8co_notes_reg import U8CoNotesRegMixin  # 应收票据登记、删除
from co.client.u8co_notes_proc import U8CoNotesProcMixin  # 票据处理
from co.client.u8co_arap_proc_list import U8CoArapProcListMixin  # 应收应付处理记录（事件源）
from co.client.u8co_arap_bad import U8CoArapBadMixin  # 应收坏账发生、收回、计提

_ROUTE = re.compile(r"^/v1/[a-z0-9][a-z0-9/_-]{0,80}\Z")


@dataclass(frozen=True)
class U8Call:
    """一次业务调用。参数收在这里，避免每个方法超过 5 个参数。"""

    acc: str
    year: str
    operator: str
    password: str = field(repr=False)
    date: str
    doc_id: int | None = None
    action: str = ""


@dataclass(frozen=True)
class VoucherDraft:
    """新建单据。head 是对象，lines 是 1 到 500 行（采购手工结算 1 到 400 行）。"""

    kind: str
    head: Any
    lines: Any
    overwrite: bool | None = None


@dataclass(frozen=True)
class VoucherEdit:
    """修改单据。head 和 lines 至少有一项非空。extra：销售出库单的 dispatch、reverify、unverify（u8co_sale_out_joint）。"""

    kind: str
    head: Any
    lines: Any
    extra: Any = None
    overwrite: bool | None = None


@dataclass(frozen=True)
class VoucherGen:
    """参照生单。kind 是目标单据，来源 id 在 U8Call.doc_id。
    code_to_head：只用于销售出库单，接收最终单号的表头扩展自定义项（chdefineN）。
    split_by：只用于材料出库单参照限额领料单，除仓库外的分单字段名列表。
    allow_over_dispatch：只用于参照发货单的销售出库单，true 时数量上限按库存选项和存货的超额上限计算。"""

    kind: str
    head: Any
    lines: Any
    source_type: str = ""
    code_to_head: Any = None
    split_by: Any = None
    allow_over_dispatch: Any = None


def _base(call: U8Call) -> dict[str, Any]:
    return {
        "acc": call.acc,
        "year": call.year,
        "operator": call.operator,
        "password": call.password,
        "date": call.date,
    }


def _auth_fields(call: U8Call) -> dict[str, Any]:
    # 键顺序固定。基本正文是公共字段，然后 id，然后 action。
    fields = _base(call)
    if call.doc_id is not None:
        fields["id"] = call.doc_id
    if call.action:
        fields["action"] = call.action
    return fields


def _encode(fields: dict[str, Any], password_enc: str) -> bytes:
    payload: dict[str, Any] = {}
    for key, value in fields.items():
        if key == "password":
            payload["password_enc"] = password_enc
            continue
        payload[key] = value
    # 桥按原始字节验签名，分隔符不能带空格，也不能再排一次序。
    return json.dumps(payload, ensure_ascii=False, separators=(",", ":")).encode("utf-8")


def body_bytes(call: U8Call, password_enc: str) -> bytes:
    # 键顺序固定，桥按原始字节验签名，不能再排一次序。
    return _encode(_auth_fields(call), password_enc)


# 霰弹豁免：客户端独立发布，不能引用 API 的协议名单。
HTTP_SCHEMES = ("http", "https")


def is_http_url(parts: urllib.parse.SplitResult) -> bool:
    """检查拆分后的 URL 是否为带主机名的 http(s) 地址（co/client 唯一属主）。"""
    return parts.scheme in HTTP_SCHEMES and bool(parts.hostname)


class U8CoClient(
    U8CoGlArcMixin, U8CoReportsMixin, U8CoMetaMixin, U8CoLockMixin, U8CoOpeningsMixin, U8CoPeriodsMixin, U8CoIaMixin,
    U8CoAssistMixin, U8CoLookupMixin, U8CoArapProcMixin, U8CoGlDigestMixin, U8CoNotesReadMixin, U8CoArapProcListMixin,
    U8CoNotesRegMixin, U8CoNotesProcMixin, U8CoArapBadMixin, U8CoGlUnpostMixin, U8CoGlReverseMixin, U8CoMgmtGlMixin,
    U8CoMgmtSaMixin, U8CoForecastMixin, U8CoGlTransferMixin, U8CoArcCusMixin, U8CoArcInvoiceMixin, U8CoArcPersonSalesMixin,
    U8CoCompatMixin, U8CoUapReportMixin, U8CoHeadFixMixin, U8CoSoDefinesMixin,
    U8CoInvoiceMixin, U8CoQmMergeMixin, U8CoIaVoucherMixin, U8CoDocOpsMixin, U8CoParityProfileMixin, U8CoStockMixin,
):
    def __init__(self, base_url: str, secret_hex: str, timeout: float = 90, long_timeout: float = 1000) -> None:
        # long_timeout：存货核算记账、期末处理和经过存货核算的月末结账的超时（u8co_ia.is_long_call），不小于 timeout。
        parts = urllib.parse.urlsplit(base_url.rstrip("/"))
        if not is_http_url(parts):
            # 霰弹豁免：客户端独立发布，桥地址的拒绝原文与 API 一致各存一份。
            raise ValueError("base_url 必须以 http:// 或 https:// 开头并带主机名")
        if parts.path != "/u8co" or parts.query or parts.fragment:
            # 霰弹豁免：客户端独立发布，桥地址的拒绝原文与 API 一致各存一份。
            raise ValueError("base_url 的路径必须是 /u8co，不能带查询串")
        self._parts = parts
        self._timeout = timeout
        self._long_timeout = max(long_timeout, timeout)
        self._k_mac, self._k_enc = derive_keys(secret_hex)

    def health(self) -> dict[str, Any]:
        return self._call("GET", "/v1/health", None, signed=False)

    def login_check(self, call: U8Call) -> dict[str, Any]:
        return self.call("/v1/login-check", _auth_fields(call))

    def verify_sale_order(self, call: U8Call) -> dict[str, Any]:
        require_verify(call.doc_id, call.action)
        return self.call("/v1/sale-orders/verify", _auth_fields(call))

    def verify_dispatch(self, call: U8Call) -> dict[str, Any]:
        require_verify(call.doc_id, call.action)
        return self.call("/v1/dispatches/verify", _auth_fields(call))

    def call(self, route: str, fields: dict[str, Any]) -> dict[str, Any]:
        # 各业务方法共用。password 换成 password_enc，其余键保持调用方的顺序。
        path = _route(route)
        if not isinstance(fields, dict):
            raise ValueError("fields 必须是字典")
        if self._idem_key is not None:
            fields = key_fields(path, fields, self._idem_key)  # client.keyed(key) 得到的客户端，写调用都带幂等键
        if self._dry:
            fields = dry_fields(path, fields)  # client.dry() 得到的客户端，写调用都带 dry_run
        timeout = self._long_timeout if is_long_call(path, fields) else uap_timeout(path, self._timeout)
        body = _encode(fields, encrypt_password(self._k_enc, _take_password(fields)))
        return self._call("POST", path, body, signed=True, timeout=timeout)

    def load_voucher(self, call: U8Call, kind: str) -> dict[str, Any]:
        return self.call("/v1/vouchers/load", _typed(call, kind, _ALL_KINDS))

    def verify_voucher(self, call: U8Call, kind: str, overwrite: bool | None = None) -> dict[str, Any]:
        require_verify(call.doc_id, call.action, kind)
        fields = _typed(call, kind, _VERIFIABLE)
        fields["action"] = call.action
        fields.update(overwrite_fields(kind, overwrite))
        return self.call("/v1/vouchers/verify", fields)

    def create_voucher(self, call: U8Call, draft: VoucherDraft, idempotency_key: str | None = None) -> dict[str, Any]:
        _kind(draft.kind, _CREATABLE)
        fields = _base(call)
        fields["type"] = draft.kind
        fields["head"] = _row(draft.head)
        fields["lines"] = _create_rows(draft.kind, draft.lines)
        fields.update(overwrite_fields(draft.kind, draft.overwrite))
        return self.call("/v1/vouchers/create", with_key(fields, idempotency_key))

    def delete_voucher(self, call: U8Call, kind: str) -> dict[str, Any]:
        return self.call("/v1/vouchers/delete", _typed(call, kind, _DELETABLE))

    def update_voucher(self, call: U8Call, draft: VoucherEdit) -> dict[str, Any]:
        fields = _typed(call, draft.kind, _UPDATABLE)
        head = qm_head(draft.kind, draft.head, _present_row)  # 检验单修改的 head 可带 items
        lines = _present_lines(draft.lines, draft.kind)  # 物料清单行的 substitutes、locators，生产订单行的 allocations
        if head is None and lines is None:
            raise ValueError("没有要修改的内容")
        fields.update({key: value for key, value in (("head", head), ("lines", lines)) if value is not None})
        fields.update(joint_fields(draft.kind, draft.extra))  # 销售出库单的 dispatch、reverify、unverify
        fields.update(overwrite_fields(draft.kind, draft.overwrite))
        return self.call("/v1/vouchers/update", fields)

    def close_voucher(self, call: U8Call, kind: str, action: str, line_ids: object = None) -> dict[str, Any]:
        # 霰弹豁免：单据的关闭、打开动作，不是总账余额表的列。
        if action not in ("close", "open"):
            raise ValueError("action 必须是 close 或 open")
        fields = _typed(call, kind, _CLOSABLE)
        fields["action"] = action
        if line_ids is not None:
            fields["line_ids"] = check_line_ids(line_ids)
        return self.call("/v1/vouchers/close", fields)

    def generate_voucher(self, call: U8Call, draft: VoucherGen, idempotency_key: str | None = None) -> dict[str, Any]:
        fields = _typed(call, draft.kind, _GENERATABLE)
        if draft.source_type:
            fields["source_type"] = check_source(draft.kind, draft.source_type)
        head = qm_head(draft.kind, draft.head, _present_row)
        if head is not None:
            fields["head"] = head
        lines = _gen_lines(draft.kind, draft.lines, draft.source_type)
        if lines is not None:
            fields["lines"] = lines
        fields.update(code_fields(draft.kind, draft.code_to_head))
        fields.update(over_fields(draft.kind, draft.allow_over_dispatch))
        if draft.split_by is not None:
            fields["split_by"] = list(draft.split_by)
        return self.call("/v1/vouchers/generate", with_key(fields, idempotency_key))

    def workflow_state(self, call: U8Call, kind: str) -> dict[str, Any]:
        return self.call("/v1/workflow/state", _typed(call, kind, _WORKFLOW))

    def workflow_history(self, call: U8Call, kind: str) -> dict[str, Any]:
        return self.call("/v1/workflow/history", _typed(call, kind, _WORKFLOW))

    def workflow_tasks(self, call: U8Call, kind: str = "") -> dict[str, Any]:
        fields = _base(call)
        if kind:
            _kind(kind, _ALL_KINDS)
            fields["type"] = kind
        return self.call("/v1/workflow/tasks", fields)

    def workflow_submit(self, call: U8Call, kind: str) -> dict[str, Any]:
        return self.call("/v1/workflow/submit", _typed(call, kind, _WORKFLOW))

    def workflow_withdraw(self, call: U8Call, kind: str) -> dict[str, Any]:
        return self.call("/v1/workflow/withdraw", _typed(call, kind, _WORKFLOW))

    def workflow_approve(self, call: U8Call, kind: str, opinion: str | None = None) -> dict[str, Any]:
        return self.call("/v1/workflow/approve", _wf_fields(call, kind, opinion, False))

    def workflow_disagree(self, call: U8Call, kind: str, opinion: str) -> dict[str, Any]:
        return self.call("/v1/workflow/disagree", _wf_fields(call, kind, opinion, True))

    def workflow_return(self, call: U8Call, kind: str, opinion: str) -> dict[str, Any]:
        return self.call("/v1/workflow/return", _wf_fields(call, kind, opinion, True))

    def workflow_abandon(self, call: U8Call, kind: str, opinion: str | None = None) -> dict[str, Any]:
        return self.call("/v1/workflow/abandon", _wf_fields(call, kind, opinion, False))

    def workflow_resubmit(self, call: U8Call, kind: str) -> dict[str, Any]:
        return self.call("/v1/workflow/resubmit", _typed(call, kind, _WORKFLOW))

    def _call(
        self, method: str, suffix: str, body: bytes | None, signed: bool, timeout: float | None = None
    ) -> dict[str, Any]:
        path = "/u8co" + suffix
        headers = {"Accept": "application/json"}
        if body is not None:
            headers["Content-Type"] = "application/json; charset=utf-8"
        if signed:
            stamp = str(int(time.time()))
            nonce = os.urandom(16).hex()
            signed_req = SignedRequest(method, path, body or b"", stamp, nonce)
            headers.update(auth_headers(self._k_mac, signed_req))
        status, raw = self._exchange(method, path, body, headers, timeout or self._timeout)
        return parse_payload(status, raw)

    def _exchange(
        self, method: str, path: str, body: bytes | None, headers: dict[str, str], timeout: float
    ) -> tuple[int, bytes]:
        # 先连上再发送。连接失败可以重试；发出去之后超时则结果未知。
        conn = self._connection(timeout)
        sent = False
        try:
            self._connect(conn)
            sent = True
            conn.request(method, path, body=body, headers=headers)
            response = conn.getresponse()
            return response.status, response.read(_RESPONSE_LIMIT + 1)
        except (http.client.HTTPException, TimeoutError, OSError) as exc:
            raise self._transport(sent, exc) from exc
        finally:
            conn.close()

    def _connection(self, timeout: float) -> http.client.HTTPConnection:
        # http.client 不走 http_proxy，也不会把 X-U8co-* 的大小写改掉。
        port = self._parts.port or (443 if self._parts.scheme == "https" else 80)
        host = self._parts.hostname or ""
        if self._parts.scheme == "https":
            return http.client.HTTPSConnection(host, port, timeout=timeout)
        return http.client.HTTPConnection(host, port, timeout=timeout)

    def _connect(self, conn: http.client.HTTPConnection) -> None:
        conn.connect()

    def _transport(self, sent: bool, _exc: Exception) -> U8CoError:
        if sent:
            return U8CoOutcomeUnknown(0, "outcome_unknown", "已送出请求但未收到结果")
        return U8CoConnectFailed(0, "connect_failed", connect_failed_message("u8co"))


def _route(route: str) -> str:
    text = route.strip()
    if text.startswith("/u8co/"):
        text = text[len("/u8co") :]
    elif not text.startswith("/"):
        text = "/" + text
    if "//" in text or _ROUTE.fullmatch(text) is None:
        raise ValueError("route 必须是 /v1/ 下的路径")
    return text


def _take_password(fields: dict[str, Any]) -> str:
    password = fields.get("password")
    if type(password) is not str or password == "":
        raise ValueError("缺少操作员口令")
    if "password_enc" in fields:
        raise ValueError("不要自行传入 password_enc")
    return password


def _kind(kind: str, allowed: frozenset[str]) -> None:
    if kind in allowed:
        return
    if kind in _ALL_KINDS:
        raise ValueError("该单据类型不支持此操作")
    raise ValueError("未知的单据类型")


def _typed(call: U8Call, kind: str, allowed: frozenset[str]) -> dict[str, Any]:
    if call.doc_id is None or call.doc_id <= 0:
        raise ValueError("单据 id 必须是正整数")
    _kind(kind, allowed)
    fields = _base(call)
    fields["type"] = kind
    fields["id"] = call.doc_id
    return fields


def _opinion_text(opinion: str | None, required: bool) -> str:
    if opinion is None:
        if required:
            raise ValueError("需要填写审批意见")
        return ""
    if type(opinion) is not str:
        raise ValueError("审批意见必须是字符串")
    if len(opinion) > 500:
        raise ValueError("审批意见最长 500 字")
    if required and opinion == "":
        raise ValueError("需要填写审批意见")
    return opinion


def _wf_fields(call: U8Call, kind: str, opinion: str | None, required: bool) -> dict[str, Any]:
    fields = _typed(call, kind, _WORKFLOW)
    text = _opinion_text(opinion, required)
    if text:
        fields["opinion"] = text
    return fields


def main(argv: list[str] | None = None) -> int:
    # 命令行放在 u8co_cli.py。这里再导出，python3 -m co.client.u8co_client 保持不变。
    from co.client.u8co_cli import main as cli_main

    return cli_main(argv)


if __name__ == "__main__":
    raise SystemExit(main())
