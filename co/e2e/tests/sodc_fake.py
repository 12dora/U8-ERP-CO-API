"""voucher-so-defines 用例连带下游一轮的单元测试替身：在 sod_fake 的假库上加销售出库单和连带下游用的订单与下游，
并按路由规格实现 cascade=true（只改请求的列、混合来源跳过）。flags 造出有毛病的路由。不连接服务器。

订单 200：发货单 7200、出库单 9200、发票 8200 都只来自它（pure）；订单 201：发货单 7201 另有订单 202 的明细、
发票 8202 有一行没有来源订单（都是混合来源），出库单 9201、发票 8201 只来自它（mixed）。
"""

from __future__ import annotations

import hashlib
import json
import re

from co.client.u8co_client import U8CoError
from co.e2e.tests.sod_fake import NIL, Ask, Client, Db, exact, same

_DOWN = {"DL": "dl", "RD": "rd", "SB": "sb"}
_TYPES = {"DL": "dispatch", "RD": "sale_out", "SB": "sale_invoice"}
_KEYS = {"DL": "DLID", "RD": "ID", "SB": "SBVID"}
_TABLE_TAG = {"DispatchList": "DL", "rdrecord32": "RD", "SaleBillVouch": "SB"}


class CascDb(Db):
    def __init__(self) -> None:
        super().__init__()
        self.rd: dict[int, dict] = {}
        self.rd_lines: list[tuple[int, int | None]] = []
        self.cascade_picks = {"pure": [200], "mixed": [201]}
        for key, define1 in ((200, "CT200"), (201, "CU201"), (202, "CT202")):
            self._order(key, define1, None)
        for vid, lines in ((7200, [2000]), (7201, [2010, 2020])):
            self.dl[vid] = self._down(f"FH{vid}")
            self.dl_lines += [(vid, iso) for iso in lines]
        for vid, lines in ((9200, [2000]), (9201, [2010])):
            self.rd[vid] = self._down(f"CK{vid}")
            self.rd_lines += [(vid, iso) for iso in lines]
        for vid, lines in ((8200, [2000]), (8201, [2010]), (8202, [2010, None])):
            self.sb[vid] = self._down(f"FP{vid}")
            self.sb_lines += [(vid, iso) for iso in lines]

    @staticmethod
    def _down(code: str) -> dict:
        return {"ccode": code, "cdefine1": "OLD-1", "cdefine2": None, "cdefine3": "D3", "cmodifier": "op1", "cmemo": "d", "ufts": "1000"}

    def cells(self) -> dict[tuple[str, int, str], object]:
        out = super().cells()
        out.update({("rd", key, col): val for key, row in self.rd.items() for col, val in row.items() if col != "ufts"})
        return out

    # ---- 关联 ----

    def _lines(self, tag: str) -> list[tuple[int, int | None]]:
        return {"DL": self.dl_lines, "RD": self.rd_lines, "SB": self.sb_lines}[tag]

    def sources(self, tag: str, vid: int) -> set[int | None]:
        return {None if iso is None else self.sd[iso]["id"] for one, iso in self._lines(tag) if one == vid}

    def downs(self, so_id: int) -> list[tuple[str, int]]:
        return sorted({(tag, vid) for tag in _DOWN for vid, _iso in self._lines(tag) if so_id in self.sources(tag, vid)})

    def row(self, tag: str, vid: int) -> dict:
        return getattr(self, _DOWN[tag])[vid]

    # ---- 查询应答 ----

    def guarded(self, env: object, query: str, label: str) -> str:
        if "CONVERT(bigint, ufts)" in query:
            self.queries.append(query)
            return self._related_so(int(re.search(r"ID <> (\d+)", query).group(1)))  # type: ignore[union-attr]
        if "TOP (1)" in query:
            return super().guarded(env, query, label)
        if "N'ROW:RD'" in query and "t.ID = " in query:
            self.queries.append(query)
            return self.cascade_snapshot(int(re.search(r"t\.ID = (\d+)", query).group(1)))  # type: ignore[union-attr]
        if "l2.DLID AS v" in query:
            self.queries.append(query)
            return self._mixed(int(re.search(r"\) <> (\d+)", query).group(1)))  # type: ignore[union-attr]
        hit = re.match(r"SET NOCOUNT ON;\nUPDATE dbo\.(DispatchList|rdrecord32|SaleBillVouch) SET ", query)
        if hit:
            self.queries.append(query)
            return self._restore_down(_TABLE_TAG[hit.group(1)], query)
        return super().guarded(env, query, label)

    def cascade_pick(self, query: str) -> str:
        kind = "pure" if "NOT EXISTS" in query else "mixed"
        if "cascade-" + kind in self.absent:
            return ""
        skip = re.search(r"p\.ID NOT IN \(([0-9, ]*)\)", query)
        gone = {int(item) for item in skip.group(1).split(",")} if skip else set()
        found = [key for key in self.cascade_picks[kind] if key not in gone]
        return f"ROW:{found[0]}\n" if found else ""

    def cascade_snapshot(self, key: int) -> str:
        lines = sorted(iso for iso, row in self.sd.items() if row["id"] == key)
        out = [f"ROW:SO\t{key}\t{col}\t{self._show(val)}" for col, val in self.so[key].items()]
        out += [f"ROW:SD\t{iso}\t{col}\t{self._show(val)}" for iso in lines for col, val in self.sd[iso].items()]
        for tag, vid in self.downs(key):
            out += [f"ROW:{tag}\t{vid}\t{col}\t{self._show(val)}" for col, val in self.row(tag, vid).items()]
        return "\n".join(out) + "\n"

    def _mixed(self, key: int) -> str:
        rows = [f"ROW:{tag}\t{vid}" for tag, vid in self.downs(key) if self.sources(tag, vid) != {key}]
        return "\n".join(rows) + "\n"

    def _related_so(self, exclude: int) -> str:
        for key in sorted(self.so):
            if key != exclude and self.so[key].get("ufts"):
                return f"ROW:{key}\t{self.so[key]['ufts']}\n"
        return ""

    def _restore_down(self, tag: str, query: str) -> str:
        vid = int(re.search(rf"WHERE {_KEYS[tag]} = (\d+)", query).group(1))  # type: ignore[union-attr]
        row = self.row(tag, vid)
        sets = query.split(" SET ", 1)[1].split("\nWHERE", 1)[0]
        for col, raw, text in re.findall(r"(\w+) = (NULL|N'((?:[^']|'')*)')", sets):
            row[col.lower()] = None if raw == "NULL" else text.replace("''", "'")
        self.bump(row)
        return "ROW:1\n"


class CascClient(Client):
    """在 sod_fake.Client 上按路由规格加 cascade。flags：cascade_mixed 混合来源也改、cascade_stamp 下游也盖修改人、
    no_cascade 报 updated 却不写下游、cascade_all 下游连没请求的 cdefine3 也写。"""

    db: CascDb

    def plan_down(self, so_id: int, ask: Ask) -> list[dict]:
        plan = [self._decide(so_id, tag, vid, ask) for tag, vid in self.db.downs(so_id)]
        if ask.cascade_mode == "all_or_nothing":
            self._check_snapshot(so_id, plan, ask)
            self._check_related(so_id, ask)
            self._check_all_or_nothing(so_id, plan, ask)
        return plan

    def snapshot_of(self, so_id: int, ask: Ask, plan: list[dict] | None) -> str:
        so = self.db.so[so_id]
        keys = sorted(ask.values)
        so_ufts = (so.get("ufts") or "").strip()
        so_entry: dict = {"id": so_id, "code": so.get("csocode") or "", "ufts": so_ufts}
        if not so_ufts:
            so_entry["values"] = {key: so.get(key) for key in keys}
        docs = [self._doc_snap(item, keys) for item in (plan or [])]
        docs.sort(key=lambda item: (item["type"], item["id"], item["code"], item["ufts"]))
        raw = json.dumps({"v": 1, "so": so_entry, "docs": docs}, ensure_ascii=False, separators=(",", ":"))
        return hashlib.sha256(raw.encode("utf-8")).hexdigest()

    def _doc_snap(self, item: dict, keys: list[str]) -> dict:
        row = self.db.row(item["_tag"], item["id"])
        ufts = (row.get("ufts") or "").strip()
        entry: dict = {"type": item["type"], "id": item["id"], "code": item["code"], "ufts": ufts}
        if not ufts:
            entry["values"] = {key: row.get(key) for key in keys}
        return entry

    def _check_snapshot(self, so_id: int, plan: list[dict], ask: Ask) -> None:
        if ask.cascade_snapshot is None or self.flags.get("ignore_snapshot"):
            return
        actual = self.snapshot_of(so_id, ask, plan)
        if ask.cascade_snapshot != actual:
            err = U8CoError(409, "cascade_changed", "订单或下游单据集合在预演后已变化")
            err.detail = {"expected": ask.cascade_snapshot, "current": actual}
            raise err

    def _check_related(self, so_id: int, ask: Ask) -> None:
        if ask.related_versions is None or self.flags.get("ignore_related"):
            return
        for rel_id, expected in sorted(ask.related_versions.items()):
            row = self.db.so.get(rel_id)
            actual = None if row is None else (row.get("ufts") or "").strip()
            if row is None or actual != expected:
                if self.flags.get("write_on_related"):
                    self.db.so[so_id]["cdefine1"] = ask.values["cdefine1"]
                    self.db.bump(self.db.so[so_id])
                err = U8CoError(409, "cascade_changed", "关联订单已变化或不存在")
                err.detail = {"id": rel_id, "expected": expected, "current": actual}
                raise err

    def _check_all_or_nothing(self, so_id: int, plan: list[dict], ask: Ask) -> None:
        blocked = [
            {"type": item["type"], "id": item["id"], "code": item["code"], "reason": item["reason"]}
            for item in plan
            if item["result"] == "skipped"
        ]
        if blocked and not self.flags.get("ignore_incomplete"):
            err = U8CoError(409, "cascade_incomplete", "全量连带失败")
            err.detail = {"blocked": blocked}
            raise err
        mismatches = self._mismatches(plan, ask)
        if mismatches and not self.flags.get("ignore_mismatch"):
            if self.flags.get("write_on_mismatch"):
                self.db.so[so_id]["cdefine1"] = ask.values["cdefine1"]
                self.db.bump(self.db.so[so_id])
            err = U8CoError(409, "cascade_mismatch", "全量连带失败")
            err.detail = {"mismatches": mismatches}
            raise err

    def _mismatches(self, plan: list[dict], ask: Ask) -> list[dict]:
        found: list[dict] = []
        for item in plan:
            if item["result"] != "updated":
                continue
            row = self.db.row(item["_tag"], item["id"])
            for col, target in ask.values.items():
                cur = row.get(col)
                exp = "" if ask.expect[col] is None else ask.expect[col]
                if not exact(cur, target) and not same(exp, cur, ask.empty):
                    found.append(
                        {"type": item["type"], "id": item["id"], "code": item["code"], "column": col, "current": cur, "expected": exp}
                    )
        return found

    def _agrees(self, src: int | None, so_id: int, ask: Ask) -> bool:
        if src == so_id:
            return True
        return src is not None and all(exact(self.db.so[src].get(key), value) for key, value in ask.values.items())

    def _decide(self, so_id: int, tag: str, vid: int, ask: Ask) -> dict:
        row = self.db.row(tag, vid)
        before = {key: row.get(key) for key in ask.values}
        item = {"type": _TYPES[tag], "id": vid, "code": row["ccode"], "before": before, "_tag": tag}
        if all(exact(row.get(key), value) for key, value in ask.values.items()):
            return {**item, "result": "unchanged"}
        agree = all(self._agrees(src, so_id, ask) for src in self.db.sources(tag, vid))
        if not agree and not self.flags.get("cascade_mixed"):
            return {**item, "result": "skipped", "reason": "mixed_sources"}
        return {**item, "result": "updated"}

    def write_down(self, item: dict, ask: Ask) -> None:
        if item["result"] != "updated" or self.flags.get("no_cascade"):
            return
        row = self.db.row(item["_tag"], item["id"])
        row.update(ask.values)
        if self.flags.get("cascade_all"):
            row["cdefine3"] = "ALL"
        if self.flags.get("cascade_stamp"):
            row["cmodifier"] = "svc"
        self.db.bump(row)


__all__ = ["NIL", "CascClient", "CascDb"]
