"""供应商存货调价单：
vendor-price-adjust-cycle：新增价格、修改、审核写价格表、已存在的价格须确认覆盖、自动失效旧价格、变价与删除价格、各拒绝路径；
vendor-price-adjust-reverify：弃审后价格保留，再审核改原价格行，不重复插入。
每个用例用本次独有的数量下限避开账套里已有的价格，最后用调价单把建出的价格行删掉。
"""

from __future__ import annotations

import datetime as dt
from decimal import Decimal

from co.e2e.casespec import vendor_price_adjust_sql as q
from co.e2e.casespec.close_more import _expect
from co.e2e.casespec.close_more_sql import PU_SEED_SQL
from co.e2e.casespec.env import Env
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.stock_plus import _guard, _Run

KIND = "vendor_price_adjust"
_CREATE = "/v1/vouchers/create"
_LOAD = "/v1/vouchers/load"
_UPDATE = "/v1/vouchers/update"
_VERIFY = "/v1/vouchers/verify"
_DELETE = "/v1/vouchers/delete"
_PRICES = "/v1/reports/price_list"


def _unique() -> int:
    return 100000 + int(dt.datetime.now().strftime("%H%M%S"))


def _line(ven: str, inv: str, quantity: int, price: float, **more: object) -> dict:
    return {"cvencode": ven, "cinvcode": inv, "fminquantity": quantity, "itaxunitprice": price, "itaxrate": 13, **more}


def _ask(run: _Run, lines: list[dict]) -> dict:
    return {"type": KIND, "head": {"ddate": run.env.today, "isupplytype": 1, "btaxcost": 1}, "lines": lines}


def _made(run: _Run, lines: list[dict], what: str, **more: object) -> int:
    doc = run.made(_CREATE, {**_ask(run, lines), **more}, what)
    run.drop(KIND, doc)
    return doc


def _verify(run: _Run, doc: int, what: str, **more: object) -> dict:
    out = run.ok(_VERIFY, {"type": KIND, "id": doc, "action": "verify", **more}, what)
    if not more.get("dry_run"):
        run.unverify(KIND, doc)
    return out


def _effect(out: dict, want: list[str]) -> list[int]:
    rows = out.get("prices") or []
    _expect([row.get("effect") for row in rows] == want, f"审核对价格表的结果应为 {want}，实际 {rows}"[:220])
    return [row["price_id"] for row in rows]


def _price(run: _Run, price: int, want: tuple[str, str], when: str) -> None:
    parts = run.pick(q.price_sql(price), 3) or []
    _expect([Decimal(one) for one in parts[:2]] == [Decimal(one) for one in want], f"{when}：价格应为 {want}，实际 {parts}")


def _refuse(run: _Run, route: str, body: dict, code: str, what: str) -> dict:
    status, payload = run.send(route, body)
    if route == _CREATE and status == 200 and type(payload.get("id")) is int:
        run.drop(KIND, payload["id"])
    got = (status, payload.get("code"))
    _expect(got == (409, code), f"{what}应为 409 {code}，实际 {got} {payload.get('message')}"[:220])
    return payload


def _exists(run: _Run, route: str, body: dict, what: str) -> None:
    detail = _refuse(run, route, body, "u8_rejected", what).get("detail") or {}
    _expect(detail.get("reason") == "price_exists", f"{what}：detail.reason 应为 price_exists，实际 {detail}")


def _remove(run: _Run, prices: list[int]) -> None:
    lines = [{"operationtype": 2, "ipriceid": one} for one in prices]
    out = _verify(run, _made(run, lines, "新建删除价格的调价单"), "审核删除价格的调价单")
    _effect(out, ["deleted"] * len(prices))
    for one in prices:
        _expect(run.cell(q.price_sql(one)) == "", f"价格行 {one} 仍在价格表")


def _first(run: _Run, ven: str, inv: str, quantity: int) -> tuple[int, int]:
    """新增两行，改一行、删一行，审核后得到价格行；返回（单据、价格行）。"""
    ask = _ask(run, [_line(ven, inv, quantity, 11.3), _line(ven, inv, quantity + 1, 9.04)])
    dry = run.ok(_CREATE, {**ask, "dry_run": True}, "新建调价单预演")
    _expect(dry.get("mode") == "rollback", f"预演模式不符：{dry.get('mode')}")
    doc = _made(run, ask["lines"], "新建调价单")
    loaded = run.ok(_LOAD, {"type": KIND, "id": doc}, "读取调价单")
    rows = [int(row["autoid"]) for row in loaded.get("lines") or []]
    _expect(len(rows) == 2 and not loaded["state"]["verified"], f"读取的调价单不符：{rows}")
    run.ok(_UPDATE, {"type": KIND, "id": doc, "head": {"cmainmemo": "u8co e2e"}, "lines": [
        {"op": "update", "line_id": rows[0], "itaxunitprice": 22.6}, {"op": "delete", "line_id": rows[1]},
    ]}, "修改调价单")
    dry = _verify(run, doc, "审核调价单预演", dry_run=True)
    _expect(dry.get("mode") == "rollback", f"审核预演模式不符：{dry.get('mode')}")
    price = _effect(_verify(run, doc, "审核调价单"), ["added"])[0]
    _price(run, price, ("22.6", "20"), "审核后")
    return doc, price


def _listed(run: _Run, ven: str, inv: str, price: int, quantity: int) -> None:
    ask = {"kind": "vendor", "vendor": ven, "inv": inv, "all_dates": True, "limit": 200}
    rows = run.ok(_PRICES, ask, "供应商存货价格表").get("items") or []
    mine = [row for row in rows if row.get("id") == price]
    _expect(len(mine) == 1 and Decimal(str(mine[0].get("min_qty"))) == quantity, f"价格表没有列出新价格 {price}：{rows}"[:220])
    same = run.ok(_PRICES, {**ask, "currency": mine[0]["currency"]}, "按币种查供应商存货价格表").get("items") or []
    _expect([row["id"] for row in same] == [row["id"] for row in rows if row["currency"] == mine[0]["currency"]],
            f"按币种过滤的价格表不符：{same}"[:220])


def _cycle_body(run: _Run) -> tuple[str, str]:
    seed = run.pick(PU_SEED_SQL, 6)
    if seed is None:
        return "N/A", "缺少采购基础档案"
    ven, inv, quantity = seed[0], seed[4], _unique()
    doc, price = _first(run, ven, inv, quantity)
    _listed(run, ven, inv, price, quantity)
    ref = {"type": KIND, "id": doc}
    _refuse(run, _UPDATE, {**ref, "head": {"cmainmemo": "x"}}, "state_mismatch", "修改已审核调价单")
    _refuse(run, _DELETE, ref, "state_mismatch", "删除已审核调价单")
    _refuse(run, _CREATE, _ask(run, [{"operationtype": 1, "ipriceid": 2147483647, "itaxunitprice": 1}]),
            "state_mismatch", "变价的价格行不存在")
    same = [_line(ven, inv, quantity, 33.9)]
    _exists(run, _CREATE, _ask(run, same), "新增已有价格")
    second = _made(run, same, "确认覆盖后新建调价单", overwrite=True)
    _exists(run, _VERIFY, {"type": KIND, "id": second, "action": "verify"}, "审核已有价格")
    out = _verify(run, second, "确认覆盖后审核", overwrite=True)
    _expect(_effect(out, ["updated"]) == [price], "确认覆盖后应更新原价格行")
    _price(run, price, ("33.9", "30"), "覆盖后")
    ended = _ended(run, ven, inv, price)
    third = _made(run, [{"operationtype": 1, "ipriceid": price, "iunitprice": 40}], "新建变价的调价单")
    _effect(_verify(run, third, "审核变价的调价单"), ["updated"])
    _price(run, price, ("45.2", "40"), "变价后")
    _remove(run, [price, ended])
    return "PASS", f"调价单 {doc}、{second}、{third} 审核后价格行 {price} 新增、覆盖、变价、删除均与价格表一致"


def _ended(run: _Run, ven: str, inv: str, price: int) -> int:
    """明天生效的新价格带自动失效：原价格的失效日期变成明天。预演核对，不真的结束账套里其他价格。"""
    day = (dt.date.fromisoformat(run.env.today) + dt.timedelta(days=1)).isoformat()
    doc = _made(run, [_line(ven, inv, _unique() + 200000, 50, dstartdate=day, bendpricelist=1)], "新建自动失效的调价单")
    dry = _verify(run, doc, "审核自动失效的调价单预演", dry_run=True)
    _expect(price in ((dry.get("detail") or {}).get("ended_price_ids") or []), f"预演应列出被失效的价格行 {price}：{dry}"[:220])
    lines = run.ok(_LOAD, {"type": KIND, "id": doc}, "读取调价单")["lines"]
    run.ok(_UPDATE, {"type": KIND, "id": doc, "lines": [
        {"op": "update", "line_id": int(lines[0]["autoid"]), "bendpricelist": 0},
    ]}, "取消自动失效")
    out = _verify(run, doc, "审核明天生效的调价单")
    _expect(out.get("ended_price_ids") == [], f"取消自动失效后不应失效任何价格：{out.get('ended_price_ids')}")
    return _effect(out, ["added"])[0]


def _again_body(run: _Run) -> tuple[str, str]:
    seed = run.pick(PU_SEED_SQL, 6)
    if seed is None:
        return "N/A", "缺少采购基础档案"
    doc = _made(run, [_line(seed[0], seed[4], _unique() + 400000, 11.3)], "新建调价单")
    price = _effect(_verify(run, doc, "审核调价单"), ["added"])[0]
    run.undo.pop()
    out = run.ok(_VERIFY, {"type": KIND, "id": doc, "action": "unverify"}, "弃审调价单")
    _expect(out.get("prices_kept") is True, "弃审响应应有 prices_kept=true")
    _price(run, price, ("11.3", "10"), "弃审后价格应保留")
    _exists(run, _VERIFY, {"type": KIND, "id": doc, "action": "verify"}, "弃审后不确认覆盖再审核")
    out = _verify(run, doc, "弃审后确认覆盖再审核", overwrite=True)
    _expect(_effect(out, ["updated"]) == [price], "再审核应更新原价格行")
    _expect(run.cell(q.same_count_sql(price)) == "1", "再审核后价格行重复")
    _remove(run, [price])
    return "PASS", f"调价单 {doc} 弃审后价格保留，再审核仍是价格行 {price}"


def vendor_price_cycle(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return _guard(env, spec, _cycle_body)


def vendor_price_reverify(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return _guard(env, spec, _again_body)


VENDOR_PRICE_OPS = {"vendor_price_cycle": vendor_price_cycle, "vendor_price_reverify": vendor_price_reverify}


def vendor_price_adjust_cases() -> list[CaseSpec]:
    tags = frozenset(("w:" + KIND, "new:" + KIND))
    return [
        CaseSpec("vendor-price-adjust-cycle", "供应商存货调价单：新增、修改、审核写价格表、确认覆盖、自动失效、变价、删除价格", (),
                 (Step("custom", sql_name="vendor_price_cycle", id_from="none"),), True, optional=True,
                 tags=tags, routes=(_CREATE, _LOAD, _UPDATE, _VERIFY, _DELETE, _PRICES)),
        CaseSpec("vendor-price-adjust-reverify", "供应商存货调价单弃审后价格保留，再审核不重复插入", (),
                 (Step("custom", sql_name="vendor_price_reverify", id_from="none"),), True, optional=True,
                 tags=tags, routes=(_CREATE, _VERIFY, _DELETE)),
    ]
