"""销售出库参照发货单生成时指定单号（head.ccode）、把最终单号写进表头扩展自定义项（code_to_head）。

compose-sale-out-recode：自建订单、发货单（2 行：2、1），按行出第 1 行 1 个的出库单并审核 → 一个事务 [弃审旧单 → 删除旧单 →
  按同样的行重新生成：ccode = 旧单号、code_to_head，另改出库日期（同月的明天）、备注和几种列类型（文本、数值、日期）的表头自定义项
  cdefineN、chdefineN → 审核] → 核对新单主键不同、单号不变、逐项读回表头字段和 code_to_head 各列、表头表体条码都是该单号、审核人、
  出库行、累计出库、现存量 → [弃审 → 删除] 一个事务 → 全部回到没有出库单时。
compose-sale-out-recode-neg：同样的事务在最后的审核一步失败。货位仓库，旧单带货位；重新生成的单据不给货位，U8 审核时拒绝。
  挑不到货位仓库的存货时改用不管货位的仓库，审核之后接 compose/fail。失败后旧单与事务之前逐字段相同（主键、单号、审核人与时间、制单人、
  全部表头自定义项、各行数量、成本、条码、行版本），发货行累计出库、现存量、货位存量不变，没有多出单据。
compose-sale-out-recode-refuse：[弃审 → 删除 → 重新生成] 的 ccode 是他单单号 → 409 code_taken；流水号没有取过 → 409 code_unissued；
  两次旧单都逐字段不变。
compose-sale-out-code-to-head：只给 code_to_head 的普通生单：预演的表头里该列等于预演的单号、不落库 → 正式（带幂等键）→ 重放同一张
  → 库里该列等于单号 → 删除。
编号规则为完全自动编号的账套：recode 核对 409 code_auto_only 且旧单不变，其余各步不带 ccode。
挑不到数据记 N/A；自建单据按建的倒序清理（stock_plus._guard），清理失败记 FAIL。
"""

from __future__ import annotations

import os
import re
from dataclasses import dataclass
from typing import Any

from co.e2e.casespec.compose_chains_proof import assert_neg_fail, assert_ok, brief, compose_call, step_id, undo_steps
from co.e2e.casespec.compose_sale_out import _bin_src, _made_problem, _NO_BIN, _NO_PLAIN, _plain_src, _Src, _state, _State
from co.e2e.casespec.compose_sale_out_code_sql import BODY, EXTRA, HEAD, body_fields_sql, fields_sql, head_fields_sql
from co.e2e.casespec.dispatch_hdefine_update import _Col, _same
from co.e2e.casespec.dispatch_line_bdefine_sql import kind_of
from co.e2e.casespec.env import Env
from co.e2e.casespec.keep_code import _auto
from co.e2e.casespec.keep_code_sql import other_code_sql
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.sale_out_invoiced_defines import _pick_val
from co.e2e.casespec.sale_out_joint_update import _other_day
from co.e2e.casespec.sale_out_joint_update_sql import snap_sql
from co.e2e.casespec.sale_out_trim import _track
from co.e2e.casespec.stock_plus import _SALE_ROUTES, _SALE_TAGS, _Fail, _guard, _Run, _sale_out
from co.e2e.compose_registry import COMPOSE_ROUTE, FAIL_PATH

_GEN = "/v1/vouchers/generate"
_VERIFY = "/v1/vouchers/verify"
_KIND = "sale_out"
CODE_MAX = 30
_MEMO = "CO桥回归 重新生成"
_NO_COL = "账套的 rdrecord32_extradefine 没有放得下单号的文本列"
# 组合步骤的下标：弃审、删除、生成、审核。
_AT_GEN, _AT_VERIFY = 2, 3
_KINDS = ("text", "number", "date")


@dataclass(frozen=True)
class _Column:
    name: str
    type_name: str
    width: int
    scale: int

    @property
    def number(self) -> int:
        return int(re.sub(r"\D", "", self.name) or 0)


@dataclass(frozen=True)
class _Old:
    """来源、没有出库单时的状态、已审核的旧出库单和它的单号。"""

    src: _Src
    empty: _State
    out: int
    code: str


def _columns(run: _Run, table: str) -> list[_Column]:
    found = []
    for row in run.cells(fields_sql(table)):
        parts = row.strip().split("|")
        if len(parts) == 4:
            width = int(parts[2]) if parts[2].lstrip("-").isdigit() else 0
            found.append(_Column(parts[0], parts[1], width, int(parts[3]) if parts[3].isdigit() else 0))
    return sorted(found, key=lambda col: col.number)


def _types(cols: list[_Column]) -> list[tuple[str, str]]:
    return [(col.name, col.type_name) for col in cols]


def _pairs(rows: list[str]) -> dict[str, str]:
    return {name: value.strip() for name, _eq, value in (row.partition("=") for row in rows)}


def _head_fields(run: _Run, out: int) -> dict[str, str]:
    sql = head_fields_sql(str(out), _types(_columns(run, HEAD)), _types(_columns(run, EXTRA)))
    fields = _pairs(run.cells(sql))
    if not fields.get("ccode"):
        raise _Fail(f"出库单 {out} 表头读不出")
    return fields


def _body_fields(run: _Run, out: int) -> dict[str, str]:
    return _pairs(run.cells(body_fields_sql(str(out), _types(_columns(run, BODY)))))


def _snapshot(run: _Run, old: _Old) -> dict[str, str]:
    """旧单的全部字段、发货行数量、行版本、现存量与货位存量。"""
    snap = {f"head.{name}": value for name, value in _head_fields(run, old.out).items()}
    snap.update({f"line.{name}": value for name, value in _body_fields(run, old.out).items()})
    snap["数量、累计出库、日期、行版本"] = run.cell(snap_sql(str(old.out), old.src.line))
    snap["出库单、累计出库、现存量、货位存量"] = str(_state(run, old.src))
    return snap


def _unchanged(run: _Run, old: _Old, before: dict[str, str], what: str) -> None:
    after = _snapshot(run, old)
    diff = [f"{name} {before.get(name)}→{after.get(name)}" for name in sorted({*before, *after}) if before.get(name) != after.get(name)]
    if diff:
        raise _Fail(f"{what}后旧出库单 {old.out} 应不变：" + "；".join(diff))


def _code_cols(run: _Run, size: int) -> list[str]:
    """放得下 size 个字符单号的文本 chdefineN，最多两列；从编号大的取，把小编号留给普通字段。"""
    fits = [col for col in _columns(run, EXTRA) if kind_of(col.type_name) == "text" and (col.width < 0 or col.width >= size)]
    return [col.name for col in fits[-2:]]


def _defines(run: _Run, taken: list[str]) -> list[_Col]:
    """表头自定义项 cdefineN、chdefineN 各取文本、数值、日期一列（账套没有的类型跳过）。"""
    found: list[_Col] = []
    for table, prefix in ((HEAD, "cdefine"), (EXTRA, "chdefine")):
        cols = [col for col in _columns(run, table) if col.name.startswith(prefix) and col.name not in taken]
        for kind in _KINDS:
            usable = [col for col in cols if kind_of(col.type_name) == kind and (kind != "text" or col.width != 0)]
            if usable:
                col = usable[0]
                value = _pick_val(col.type_name, (col.width, col.scale), run.env.today, False)
                found.append(_Col(col.name, kind, value))
    return found


def _old_out(run: _Run, src: _Src) -> _Old:
    empty = _state(run, src)
    out = _sale_out(run, src.dl, src.line, [(1, "", src.pos)])
    run.ok(_VERIFY, {"type": _KIND, "id": out, "action": "verify"}, "审核销售出库单")
    run.unverify(_KIND, out)
    return _Old(src, empty, out, _head_fields(run, out)["ccode"])


def _gen_body(old: _Old, head: dict[str, Any], names: list[str]) -> dict[str, Any]:
    """按旧单同样的行重新生成（不给货位）。"""
    body: dict[str, Any] = {"type": _KIND, "id": old.src.dl, "lines": [{"source_line_id": int(old.src.line), "quantity": 1}]}
    if head:
        body["head"] = head
    if names:
        body["code_to_head"] = names
    return body


def _recode_steps(old: _Old, body: dict[str, Any]) -> list[dict[str, Any]]:
    return [
        *undo_steps(_KIND, old.out),
        {"path": "vouchers/generate", "as": "rd", "body": body},
        {"path": "vouchers/verify", "body": {"type": _KIND, "action": "verify", "id": {"$ref": "rd.id"}}},
    ]


def _full_head(run: _Run, old: _Old, names: list[str]) -> tuple[dict[str, Any], list[_Col]]:
    cols = _defines(run, names)
    head: dict[str, Any] = {"ddate": _other_day(run.env.today), "cmemo": _MEMO, **{col.name: col.value for col in cols}}
    if not _auto(run, _KIND):
        head["ccode"] = old.code
    return head, cols


def _adopt(run: _Run, payload: dict[str, Any]) -> int:
    """组合成功：旧单已弃审并删除，清理动作换成新单的。返回新单主键。"""
    del run.undo[-2:]
    out = step_id(payload, _AT_GEN)
    run.drop(_KIND, out)
    run.unverify(_KIND, out)
    return out


def _refused(run: _Run, old: _Old, steps: list[dict[str, Any]], want: tuple[int, str]) -> dict[str, Any]:
    """组合应在 want 的步骤（下标）被拒 409、错误码相符（空串不限）、整笔回滚，旧单逐字段不变。"""
    before = _snapshot(run, old)
    status, payload = compose_call(run.env, steps)
    if status == 200:
        _adopt(run, payload)
        raise _Fail(f"组合应在第 {want[0] + 1} 步被拒，实际成功")
    at_step = status == 409 and payload.get("step") == want[0] and payload.get("rolled_back") is True
    if not at_step or (want[1] and payload.get("code") != want[1]):
        raise _Fail(f"组合应在第 {want[0] + 1} 步 409 {want[1]} 并回滚，实际第 {payload.get('step')} 步 {brief(status, payload)}")
    _unchanged(run, old, before, "组合失败")
    return payload


# ---- 重新生成并保持单号 ----


def _wrong_fields(got: dict[str, str], day: str, cols: list[_Col], codes: list[_Col]) -> list[str]:
    want = [_Col("ddate", "date", day), _Col("cmemo", "text", _MEMO), *cols, *codes]
    return [f"{col.name} 应为 {col.value}，实际 {got.get(col.name)}" for col in want if not _same(col.kind, col.value, got.get(col.name))]


def _wrong_bars(run: _Run, out: int, head: dict[str, str], code: str) -> list[str]:
    bars = [head.get("csysbarcode", "")]
    bars += [value for name, value in _body_fields(run, out).items() if name.endswith(".cbsysbarcode")]
    return [f"系统条码 {bar} 的单号段不是 {code}" for bar in bars if bar and bar.split("|")[3:4] != [code]]


def _recode_ok(run: _Run, old: _Old, names: list[str]) -> tuple[int, str]:
    """返回（新单主键，写了哪些表头字段）。"""
    head, cols = _full_head(run, old, names)
    status, payload = compose_call(run.env, _recode_steps(old, _gen_body(old, head, names)))
    if status != 200:
        _track(run, old.src.dl, {old.out})
    assert_ok(status, payload)
    out = _adopt(run, payload)
    got = _head_fields(run, out)
    code = str(payload["steps"][_AT_GEN]["result"].get("code") or "")
    if out == old.out or got["ccode"] != old.code or code != old.code:
        raise _Fail(f"新出库单应换主键、单号仍为 {old.code}，实际主键 {old.out}→{out}、库里单号 {got['ccode']}、响应 {code}")
    codes = [_Col(name, "text", old.code) for name in names]
    problems = _wrong_fields(got, head["ddate"], cols, codes) + _wrong_bars(run, out, got, old.code)
    made = _made_problem(run, old.src, out, old.empty)
    if problems or made:
        raise _Fail("；".join([*problems, made] if made else problems))
    return out, "、".join(["ddate", "cmemo", *(col.name for col in cols)])


def _undo_out(run: _Run, old: _Old, out: int) -> None:
    status, payload = compose_call(run.env, undo_steps(_KIND, out))
    assert_ok(status, payload)
    del run.undo[-2:]
    after = _state(run, old.src)
    if after != old.empty:
        raise _Fail(f"组合弃审并删除后应回到 {old.empty}，实际 {after}")


def _recode(run: _Run) -> tuple[str, str]:
    src = _plain_src(run)
    if src is None:
        return "N/A", _NO_PLAIN
    old = _old_out(run, src)
    if _auto(run, _KIND):
        steps = _recode_steps(old, _gen_body(old, {"ccode": old.code}, []))
        _refused(run, old, steps, (_AT_GEN, "code_auto_only"))
        return "PASS", f"编号规则为完全自动编号：指定单号 {old.code} 409 code_auto_only，旧出库单 {old.out} 不变"
    names = _code_cols(run, len(old.code))
    if not names:
        return "N/A", _NO_COL
    out, wrote = _recode_ok(run, old, names)
    _undo_out(run, old, out)
    return "PASS", (
        f"出库单 {old.out}→{out} 单号仍为 {old.code}（弃审、删除、重新生成、审核在一个事务）；{wrote} 与请求一致，"
        f"{'、'.join(names)} 等于单号，条码、审核人、发货行数量正确；弃审并删除后全部回退"
    )


# ---- 审核一步失败，旧单不变 ----


def _recode_neg(run: _Run) -> tuple[str, str]:
    src = _bin_src(run)
    binned = src is not None
    src = src or _plain_src(run)
    if src is None:
        return "N/A", _NO_BIN + "；" + _NO_PLAIN
    old = _old_out(run, src)
    names = _code_cols(run, len(old.code))
    head, _cols = _full_head(run, old, names)
    steps = _recode_steps(old, _gen_body(old, head, names))
    if binned:
        payload = _refused(run, old, steps, (_AT_VERIFY, ""))
        why = f"审核被拒（{payload.get('code')} {payload.get('message')}）"[:120]
    else:
        before = _snapshot(run, old)
        status, payload = compose_call(run.env, [*steps, {"path": FAIL_PATH, "body": {}}])
        assert_neg_fail(status, payload)
        _unchanged(run, old, before, "组合失败")
        why = "审核后接 compose/fail（账套没有货位仓库的存货，未测审核被拒）"
    return "PASS", f"重新生成 {why}：旧出库单 {old.out}（{old.code}）逐字段、发货行累计出库、现存量与事务之前相同"


# ---- 单号不可用 ----


def _unissued(code: str) -> str:
    """同长度、末尾数字全为 9 的单号：流水号大于已取到的，或前缀没有编号历史。"""
    return re.sub(r"\d+\Z", lambda found: "9" * len(found.group()), code)


def _refuse(run: _Run) -> tuple[str, str]:
    src = _plain_src(run)
    if src is None:
        return "N/A", _NO_PLAIN
    if _auto(run, _KIND):
        return "N/A", "编号规则为完全自动编号，不能指定单号"
    old = _old_out(run, src)
    notes, tested = [], 0
    for code, want in ((run.cell(other_code_sql(_KIND, str(old.out))), "code_taken"), (_unissued(old.code), "code_unissued")):
        if not code or code == old.code:
            notes.append(f"没有可用的单号，未测 {want}")
            continue
        _refused(run, old, _recode_steps(old, _gen_body(old, {"ccode": code}, [])), (_AT_GEN, want))
        notes.append(f"{code} 409 {want}")
        tested += 1
    if not tested:
        return "N/A", "、".join(notes)
    return "PASS", f"重新生成出库单 {old.out}：" + "、".join(notes) + "，旧单逐字段不变"


# ---- 只给 code_to_head ----


def _preview(run: _Run, src: _Src, body: dict[str, Any], names: list[str]) -> None:
    payload = run.ok(_GEN, {**body, "dry_run": True}, "预演生成销售出库单")
    docs = [doc for doc in payload.get("docs") or [] if isinstance(doc, dict) and doc.get("type") == _KIND]
    head = docs[0].get("head") or {} if docs else {}
    if not docs or any(str(head.get(name) or "").strip() != str(docs[0].get("code")).strip() for name in names):
        raise _Fail(f"预演的出库单表头 {names} 应等于预演的单号：{docs[0].get('code') if docs else '没有出库单'}")
    if _state(run, src).docs:
        raise _Fail("预演后不应有出库单")


def _plain_names(run: _Run) -> tuple[str, str]:
    src = _plain_src(run)
    if src is None:
        return "N/A", _NO_PLAIN
    # 单号还不知道，按已有出库单的单号长度挑列；没有出库单时按单号列的最大长度。
    names = _code_cols(run, len(run.cell(other_code_sql(_KIND, "1"))) or CODE_MAX)
    if not names:
        return "N/A", _NO_COL
    empty = _state(run, src)
    body = {"type": _KIND, "id": src.dl, "lines": [{"source_line_id": int(src.line), "quantity": 1}], "code_to_head": names}
    _preview(run, src, body, names)
    keyed = {**body, "idempotency_key": "e2e-socode-" + os.urandom(8).hex()}
    first = run.ok(_GEN, keyed, "生成销售出库单（带幂等键）")
    out = int(first["id"])
    run.drop(_KIND, out)
    again = run.ok(_GEN, keyed, "同一幂等键重放")
    got = _head_fields(run, out)
    if (again.get("id"), again.get("code")) != (out, first.get("code")) or got["ccode"] != first.get("code"):
        raise _Fail(f"重放应返回 {out} / {first.get('code')}，实际 {again.get('id')} / {again.get('code')}，库里单号 {got['ccode']}")
    if any(got.get(name) != got["ccode"] for name in names):
        raise _Fail(f"{names} 应等于单号 {got['ccode']}，实际 {[got.get(name) for name in names]}")
    run.settle(1)
    if _state(run, src) != empty:
        raise _Fail("删除后没有回到生成前")
    return "PASS", f"出库单 {out}：{'、'.join(names)} 等于生成的单号 {got['ccode']}（预演、幂等重放、库），删除后回退"


def compose_sale_out_recode(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return _guard(env, spec, _recode)


def compose_sale_out_recode_neg(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return _guard(env, spec, _recode_neg)


def compose_sale_out_recode_refuse(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return _guard(env, spec, _refuse)


def compose_sale_out_code_to_head(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return _guard(env, spec, _plain_names)


COMPOSE_SALE_OUT_CODE_OPS = {
    "compose_sale_out_recode": compose_sale_out_recode,
    "compose_sale_out_recode_neg": compose_sale_out_recode_neg,
    "compose_sale_out_recode_refuse": compose_sale_out_recode_refuse,
    "compose_sale_out_code_to_head": compose_sale_out_code_to_head,
}


def _case(name: str, title: str) -> CaseSpec:
    step = Step("custom", sql_name=name.replace("-", "_"), id_from="none")
    return CaseSpec(name, title, (), (step,), True, tags=_SALE_TAGS, routes=(COMPOSE_ROUTE, *_SALE_ROUTES))


def compose_sale_out_code_cases() -> list[CaseSpec]:
    return [
        _case("compose-sale-out-recode", "组合写入：销售出库弃审、删除、按旧单号重新生成（同时改日期、备注、自定义项）、审核在一个事务"),
        _case("compose-sale-out-recode-neg", "组合写入：按旧单号重新生成后审核失败，整笔回滚，旧单逐字段不变"),
        _case("compose-sale-out-recode-refuse", "组合写入：重新生成指定的单号已被占用 / 流水号没有取过 409，旧单不变"),
        _case("compose-sale-out-code-to-head", "销售出库生单把最终单号写进表头扩展自定义项：预演、幂等重放、读回"),
    ]
