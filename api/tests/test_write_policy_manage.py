"""写入策略管理命令（u8co-api policy）：与桥共用的差异、冻结向量，确认清单，写入与回退。"""

from __future__ import annotations

import hashlib
import io
import json
import os
import re
import sys
from pathlib import Path

import pytest

from u8co_api import write_class, write_operations, write_policy_cli, write_policy_manage
from u8co_api.write_policy import WritePolicy
from u8co_api.write_policy_cli import main
from u8co_api.write_policy_diff import differences
from u8co_api.write_policy_manage import Present, draft, snapshot_of
from u8co_api.write_policy_month import TYPES
from u8co_api.write_policy_parse import OP_NAMES, OPEN_DOCUMENT

ROOT = Path(__file__).resolve().parents[2]
FIXTURE = ROOT / "co/client/tests/fixtures/write_policy_diff_vectors.json"
VECTORS = json.loads(FIXTURE.read_text(encoding="utf-8"))
STRICT = '{"version": 1, "accounts": {"801": {"allow": [{"type": "sale_order", "ops": ["create"]}]}}}'
WIDE = '{"version": 1, "accounts": {"801": {"allow": [{"type": "sale_order", "ops": ["create", "verify"]}]}}}'


def _snapshot(document):
    return snapshot_of(OPEN_DOCUMENT if document is None else json.dumps(document, ensure_ascii=False))


@pytest.mark.parametrize("case", VECTORS["cases"], ids=[c["name"] for c in VECTORS["cases"]])
def test_difference_vectors(case):
    old = None if case["old"] == "unavailable" else _snapshot(case["old"])
    assert differences(old, _snapshot(case["new"])) == case["expect"]
    assert not any("," in item["id"] for item in case["expect"])


@pytest.mark.parametrize("case", VECTORS["drafts"], ids=[c["name"] for c in VECTORS["drafts"]])
def test_draft_vectors(case):
    if case["document"] is None:
        present = Present("off")
    else:
        text = json.dumps(case["document"], ensure_ascii=False)
        present = Present("on", "x", text, snapshot_of(text))
    assert json.loads(draft(present, case["freeze"], case["reason"])) == case["expect"]


def test_bridge_vector_copy():
    assert (ROOT / "co/bridge/res/write-policy-diff-vectors.json").read_bytes() == FIXTURE.read_bytes()


def test_labels_cover_types_and_ops():
    ops = write_operations.op_labels()
    types = write_operations.type_labels()
    assert set(ops) == set(OP_NAMES)
    fixed = {type_ for type_, _op in write_class.RULES.values() if type_}
    kinds = {
        re.split(r"[<+]", ident.partition(":")[2])[0]
        for ident in write_operations._rows()
        if ident.startswith(("vouchers/", "workflow/")) and ":" in ident
    }
    assert (fixed | kinds | set(TYPES)) - {"?"} <= set(types)


@pytest.fixture
def policy(tmp_path, monkeypatch, capsys):
    path = tmp_path / "write-policy.json"
    monkeypatch.setenv("U8CO_WRITE_POLICY_FILE", str(path))
    monkeypatch.setenv("U8CO_ACCOUNTS", "801,802")
    monkeypatch.setenv("U8CO_READONLY_ACCOUNTS", "802")
    monkeypatch.delenv("U8CO_READONLY_EXCEPTIONS", raising=False)
    monkeypatch.delenv("U8CO_TIMEZONE", raising=False)

    def run(*args, stdin="", code=2):
        monkeypatch.setattr(sys, "stdin", io.TextIOWrapper(io.BytesIO(stdin.encode("utf-8"))))
        exit_code = main([*args, "--json"])
        body = json.loads(capsys.readouterr().out)
        assert exit_code == (0 if body["ok"] else code)
        return body

    run.path = path
    return run


def test_set_needs_confirm_and_keeps_previous(policy):
    policy.path.write_text(STRICT, encoding="utf-8")
    refused = policy("set", stdin=WIDE)
    assert refused["code"] == "confirm_widening"
    assert refused["unconfirmed"] == ["801.add.sale_order.verify"]
    assert policy.path.read_text(encoding="utf-8") == STRICT
    done = policy("set", "--confirm", "801.add.sale_order.verify", stdin=WIDE)
    assert done["changed"] and policy.path.read_text(encoding="utf-8") == WIDE
    previous = Path(str(policy.path) + ".prev")
    assert previous.read_text(encoding="utf-8") == STRICT
    assert policy("set", stdin=WIDE)["changed"] is False
    assert previous.read_text(encoding="utf-8") == STRICT
    # 回退到更严的一版不需要确认，再回退一次换回来就要。
    assert policy("undo")["changed"]
    assert policy.path.read_text(encoding="utf-8") == STRICT
    assert policy("undo")["code"] == "confirm_widening"


def test_set_refuses_a_file_changed_since_it_was_shown(policy):
    assert policy("show")["revision"] == "none"
    assert policy("set", "--expect", "0" * 64, stdin=STRICT, code=1)["code"] == "conflict"
    assert not policy.path.exists()
    policy.path.write_bytes(b"\xef\xbb\xbf" + STRICT.encode())
    seen = policy("show")["revision"]
    assert seen == hashlib.sha256(policy.path.read_bytes()).hexdigest()
    policy.path.write_text(STRICT, encoding="utf-8")
    refused = policy("set", "--expect", seen, stdin=STRICT, code=1)
    assert refused["message"] == "写入策略已被其他会话修改，请重新核对后再保存"
    now = policy("show")["revision"].upper()
    assert policy("set", "--expect", now, "--confirm", "801.add.sale_order.verify", stdin=WIDE)["changed"]


def test_check_show_and_invalid(policy):
    assert policy("show")["state"] == "invalid"
    assert policy("check", stdin=STRICT)["differences"][0]["id"] == "policy.unavailable"
    assert policy("check", stdin="{}")["code"] == "policy_invalid"
    policy.path.write_text(STRICT, encoding="utf-8")
    shown = policy("show")
    assert shown["state"] == "on" and shown["document"] == STRICT and shown["has_previous"] is False
    first, second = shown["accounts"]
    assert first["allow"] == [{"type": "sale_order", "label": "销售订单", "ops": [{"op": "create", "label": "新增"}]}]
    assert (second["acc"], second["listed"], second["read_only"], second["allow"]) == ("802", False, True, [])
    # 每种类型只列实际有的操作；与桥自检 WritePolicyCliSelfTest 同一份期望。
    ops = {one["type"]: " ".join(one["ops"]) for one in shown["catalog"]["types"]}
    assert ops["sale_order"] == "create update delete verify unverify close open generate lock unlock so_defines change"
    assert ops["qm_product_check"] == "update delete generate workflow"
    assert ops["production_order"] == "create update delete verify unverify close open generate"
    assert ops["periods"] == "close open"
    assert all(ops.values())
    policy.path.write_text("not json", encoding="utf-8")
    assert policy("freeze", "all")["code"] == "current_invalid"
    assert policy("undo")["code"] == "no_previous"


def test_freeze_and_unfreeze(policy):
    policy.path.write_text(STRICT, encoding="utf-8")
    assert policy("freeze", "801", "--reason", "月末结账")["changed"]
    shown = policy("show")
    assert shown["freeze"] == {"global": False, "accounts": ["801"], "reason": "月末结账"}
    assert policy("unfreeze")["changed"]
    assert policy("show")["freeze"] == {"global": False, "accounts": [], "reason": None}
    assert policy("unfreeze")["changed"] is False


def test_no_draft_from_a_missing_file(policy):
    # 文件缺失时写入全部拒绝：在放行全部的底稿上冻结再解除会放开一切，所以不生成。
    previous = Path(str(policy.path) + ".prev")
    previous.write_text(STRICT, encoding="utf-8")
    for args in (("freeze", "801"), ("freeze", "all"), ("unfreeze",), ("draft", "--freeze", "all")):
        assert policy(*args)["code"] == "current_invalid"
    assert not policy.path.exists() and previous.read_text(encoding="utf-8") == STRICT
    # 换成全局冻结的文档也算重新可用，要确认。
    frozen = '{"version": 1, "unlisted": "allow", "freeze": {"global": true}}'
    assert policy("set", stdin=frozen)["unconfirmed"] == ["policy.unavailable"]
    assert policy("set", "--confirm", "policy.unavailable", stdin=frozen)["changed"]
    assert previous.read_text(encoding="utf-8") == STRICT


def test_not_configured(policy, monkeypatch):
    monkeypatch.delenv("U8CO_WRITE_POLICY_FILE")
    assert policy("show")["state"] == "off"
    assert policy("check", stdin=STRICT)["changed"] is True
    assert policy("set", stdin=STRICT)["code"] == "not_configured"
    assert policy("freeze", "all")["code"] == "not_configured"
    assert policy("unfreeze")["changed"] is False
    assert json.loads(policy("draft", "--freeze", "all")["document"])["unlisted"] == "allow"
    assert not os.path.exists(policy.path)


def test_an_unreadable_document_is_never_the_base(policy):
    policy.path.write_bytes(b"\xff\xfe{")
    previous = Path(str(policy.path) + ".prev")
    previous.write_text(STRICT, encoding="utf-8")
    assert policy("freeze", "all")["code"] == "current_invalid"
    assert policy.path.read_bytes() == b"\xff\xfe{"
    # 应用有效策略时，无效内容不顶掉上一版。
    assert policy("set", "--confirm", "policy.unavailable", stdin=WIDE)["changed"]
    assert previous.read_text(encoding="utf-8") == STRICT


def test_a_freeze_written_while_waiting_for_input_is_not_lost(policy, monkeypatch):
    policy.path.write_text(STRICT, encoding="utf-8")
    frozen = STRICT.replace('"version": 1,', '"version": 1, "freeze": {"global": true},')

    def slow() -> str:
        policy.path.write_text(frozen, encoding="utf-8")
        return STRICT

    monkeypatch.setattr(write_policy_cli, "_document", slow)
    assert policy("set")["unconfirmed"] == ["freeze.global"]
    assert policy.path.read_text(encoding="utf-8") == frozen


def test_changes_wait_for_each_other(policy, monkeypatch):
    policy.path.write_text(STRICT, encoding="utf-8")
    monkeypatch.setattr(write_policy_manage, "LOCK_WAIT", 0.1)
    with write_policy_manage.holding(str(policy.path)):
        for args in (("set",), ("freeze", "all"), ("unfreeze",), ("undo",)):
            assert policy(*args, stdin=STRICT)["code"] == "locked"


def test_freeze_keeps_the_rest_of_the_text(policy):
    document = (
        '{\n  "version": 1,\n  "comment": "保留",\n'
        '  "defaults": {"maxAmount": 999999999999.99999},\n  "unlisted": "allow"\n}'
    )
    policy.path.write_text(document, encoding="utf-8")
    done = policy("freeze", "all")
    assert [item["id"] for item in done["differences"]] == ["freeze.global"]
    written = policy.path.read_text(encoding="utf-8")
    assert written == document[:-2] + ',\n  "freeze": {"global":true}\n}'
    assert policy("unfreeze")["changed"]
    assert "999999999999.99999" in policy.path.read_text(encoding="utf-8")


def test_links_beside_the_policy_are_not_followed(policy, tmp_path):
    victim = tmp_path / "victim"
    victim.write_text("keep", encoding="utf-8")
    policy.path.write_text(WIDE, encoding="utf-8")
    Path(str(policy.path) + ".prev").symlink_to(victim)
    assert policy("freeze", "all", code=3)["code"] == "access_denied"
    assert policy("undo", code=3)["code"] == "access_denied"
    assert victim.read_text(encoding="utf-8") == "keep"
    assert policy.path.read_text(encoding="utf-8") == WIDE


def test_the_file_option_is_for_the_first_activation(policy, monkeypatch, tmp_path):
    monkeypatch.delenv("U8CO_WRITE_POLICY_FILE")
    done = policy("set", "--file", str(policy.path), stdin=STRICT)
    assert done["changed"] and done["activated"] and done["restart_required"]
    assert policy.path.read_text(encoding="utf-8") == STRICT
    monkeypatch.setenv("U8CO_WRITE_POLICY_FILE", str(policy.path))
    assert policy("set", "--file", str(tmp_path / "other"), stdin=STRICT)["code"] == "bad_request"
    again = policy("set", stdin=STRICT)
    assert (again["changed"], again["activated"], again["restart_required"]) == (False, False, False)


def test_failures_have_the_same_shape_and_exit_codes(policy, monkeypatch, capsys):
    assert policy("set", "--nothing", code=1)["code"] == "usage"
    assert main(["set", "--nothing"]) == 1
    assert "命令行写法错误" in capsys.readouterr().err

    def denied(*_args, **_kwargs):
        raise PermissionError(13, "Permission denied")

    monkeypatch.setattr(write_policy_manage.secure_files, "read", denied)
    assert policy("show", code=3)["code"] == "access_denied"


@pytest.mark.parametrize("case", VECTORS["operators"], ids=[c["name"] for c in VECTORS["operators"]])
def test_operator_vectors(case):
    document = {"version": 1, "accounts": {"801": {"operators": {"deny": case["deny"]}}}}
    assert _snapshot(document).account("801").operators.permits(case["operator"]) is case["permits"]


def test_the_file_option_compares_with_a_file_in_use(policy, monkeypatch):
    """管理员的 shell 里没有服务的环境变量：不能把在用的策略当成没有启用。"""
    policy.path.write_text(STRICT, encoding="utf-8")
    monkeypatch.delenv("U8CO_WRITE_POLICY_FILE")
    named = ("--file", str(policy.path))
    assert [one["id"] for one in policy("check", *named, stdin=WIDE)["differences"]] == ["801.add.sale_order.verify"]
    assert policy("set", *named, stdin=WIDE)["code"] == "confirm_widening"
    assert policy.path.read_text(encoding="utf-8") == STRICT
    done = policy("set", *named, "--confirm", "801.add.sale_order.verify", stdin=WIDE)
    assert (done["changed"], done["activated"], done["restart_required"]) == (True, False, False)


def test_the_size_limit_counts_raw_bytes(policy):
    limit = write_policy_manage.SIZE_LIMIT
    body = b"\xef\xbb\xbf" + STRICT.encode()
    policy.path.write_bytes(body.ljust(limit))
    assert policy("show")["state"] == "on"
    for size in (limit + 1, limit + 100):
        policy.path.write_bytes(body.ljust(size))
        assert "1 MiB" in policy("show")["error"]
        Path(str(policy.path) + ".prev").write_bytes(body.ljust(size))
        assert policy("undo")["code"] == "policy_invalid"


def test_show_keeps_every_digit(policy, monkeypatch, capsys):
    amount = "999999999999.99999"
    policy.path.write_text('{"version": 1, "defaults": {"maxAmount": %s, "maxLines": 5}}' % amount, encoding="utf-8")
    assert main(["show", "--json"]) == 0
    assert f'"maxAmount":{amount}' in capsys.readouterr().out
    assert policy("show")["quotas"]["maxLines"] == 5


def test_a_number_out_of_range_is_an_invalid_policy(policy):
    text = '{"version": 1, "defaults": {"maxAmount": 1e99999999999999999999}}'
    assert policy("check", stdin=text)["code"] == "policy_invalid"
    policy.path.write_text(text, encoding="utf-8")
    assert policy("show")["state"] == "invalid"
    assert WritePolicy(str(policy.path)).state == "invalid"
