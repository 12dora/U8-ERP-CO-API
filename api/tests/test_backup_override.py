"""备份与还原中的 compose.override.yml 和链接文件：确认放宽、旧备份、空文件、符号链接。"""

from __future__ import annotations

import os
import stat
from pathlib import Path

import pytest
from tests import test_backup as shared
from tests.test_backup import PASSWORD, _read, _run, _setup
from u8co_api import backup_file as bf

pytestmark = pytest.mark.skipif(os.name == "nt", reason="用例按 POSIX 权限位断言")
bridge, as_root, password_file = shared.bridge, shared.as_root, shared.password_file


def test_compose_override_is_backed_up_and_restored(tmp_path, bridge, password_file, capsys):
    root = tmp_path / "site"
    _setup(root, bridge.url)
    override = "services:\n  u8co-api:\n    mem_limit: 512m\n"
    (root / "compose.override.yml").write_text(override, encoding="utf-8")
    out = str(tmp_path / "with-override.u8co-backup")
    assert _run("backup", root, password_file, "--out", out) == 0
    paths = {entry.path for entry in bf.unpack(Path(out).read_bytes(), PASSWORD).part(bf.API).files}
    assert "compose.override.yml" in paths

    empty = tmp_path / "empty"
    empty.mkdir()
    assert _run("restore", empty, password_file, "--in", out) == 0
    assert _read(empty, "compose.override.yml") == override
    assert stat.S_IMODE(os.stat(empty / "compose.override.yml").st_mode) == 0o600

    # 相同内容还原不需要 --confirm-widening；内容不同或新增时需要。
    assert _run("restore", root, password_file, "--in", out) == 0
    (root / "compose.override.yml").write_text("services:\n  u8co-api:\n    mem_limit: 256m\n", encoding="utf-8")
    capsys.readouterr()
    assert _run("restore", root, password_file, "--in", out) == 1
    printed = capsys.readouterr()
    assert "[放宽] compose.override.yml 与当前配置不同" in printed.out and "--confirm-widening" in printed.err
    assert _run("restore", root, password_file, "--in", out, "--confirm-widening") == 0
    assert _read(root, "compose.override.yml") == override


def test_empty_compose_override_in_backup_needs_confirm_widening(tmp_path, bridge, password_file, capsys):
    root = tmp_path / "site"
    _setup(root, bridge.url)
    (root / "compose.override.yml").write_text("", encoding="utf-8")
    out = str(tmp_path / "empty-override.u8co-backup")
    assert _run("backup", root, password_file, "--out", out) == 0
    (root / "compose.override.yml").write_text("services:\n  u8co-api:\n    mem_limit: 256m\n", encoding="utf-8")
    capsys.readouterr()
    assert _run("restore", root, password_file, "--in", out) == 1
    printed = capsys.readouterr()
    assert "[放宽] compose.override.yml 与当前配置不同" in printed.out and "--confirm-widening" in printed.err
    assert _run("restore", root, password_file, "--in", out, "--confirm-widening") == 0
    assert _read(root, "compose.override.yml") == ""


def test_old_backup_without_compose_override_keeps_existing_file(tmp_path, bridge, password_file, capsys):
    root = tmp_path / "site"
    _setup(root, bridge.url)
    out = str(tmp_path / "old.u8co-backup")
    assert _run("backup", root, password_file, "--out", out) == 0
    local = "services:\n  u8co-api:\n    mem_limit: 512m\n"
    (root / "compose.override.yml").write_text(local, encoding="utf-8")
    capsys.readouterr()
    assert _run("restore", root, password_file, "--in", out) == 0
    out_text = capsys.readouterr().out
    assert "备份中不含 compose.override.yml，保留当前文件" in out_text
    assert "删除：compose.override.yml" not in out_text
    assert _read(root, "compose.override.yml") == local


def test_a_linked_compose_override_is_skipped_on_backup_and_refused_on_restore(tmp_path, bridge, password_file, capsys):
    root = tmp_path / "site"
    _setup(root, bridge.url)
    target = tmp_path / "real-override.yml"
    target.write_text("services: {}\n", encoding="utf-8")
    (root / "compose.override.yml").symlink_to(target)
    out = str(tmp_path / "b.u8co-backup")
    capsys.readouterr()
    assert _run("backup", root, password_file, "--out", out) == 0
    assert "compose.override.yml 是链接，没有备份" in capsys.readouterr().out
    paths = {entry.path for entry in bf.unpack(Path(out).read_bytes(), PASSWORD).part(bf.API).files}
    assert "compose.override.yml" not in paths
    assert _run("restore", root, password_file, "--in", out) == 1
    assert "符号链接" in capsys.readouterr().err


def test_a_linked_compose_file_fails_the_backup(tmp_path, bridge, password_file, capsys):
    root = tmp_path / "site"
    _setup(root, bridge.url)
    (root / "compose.yml").rename(tmp_path / "real.yml")
    (root / "compose.yml").symlink_to(tmp_path / "real.yml")
    capsys.readouterr()
    assert _run("backup", root, password_file, "--out", str(tmp_path / "b")) == 1
    assert "compose.yml" in capsys.readouterr().err and not (tmp_path / "b").exists()
