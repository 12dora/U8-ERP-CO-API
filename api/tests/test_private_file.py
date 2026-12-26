"""私密文件权限判定。API 与 events 两份镜像读同一份 private_file_vectors.json。"""

from __future__ import annotations

import json
import os
import subprocess
import sys
from pathlib import Path

import pytest
from u8co_api import secure_files
from u8co_api.private_file import NO_FOREIGN_WRITE, SECRET, dacl_exposed, exposed, service_sid

VECTORS = json.loads(
    (Path(__file__).resolve().parents[2] / "co/client/tests/fixtures/private_file_vectors.json").read_text(
        encoding="utf-8"
    )
)
RULES = (("secret", SECRET), ("no_foreign_write", NO_FOREIGN_WRITE))


def _exposed(path: Path, rule) -> bool:
    with open(path, "rb") as handle:
        return exposed(handle.fileno(), rule)


@pytest.mark.parametrize("case", VECTORS["windows"], ids=lambda c: c["name"])
def test_dacl_vectors(case: dict) -> None:
    aces = None if case["aces"] is None else [tuple(item) for item in case["aces"]]
    for key, rule in RULES:
        assert dacl_exposed(aces, case["owner"], case["process"], rule.windows) is case[key]


def test_the_service_account_may_read_when_checking_offline(monkeypatch) -> None:
    service, other = "S-1-5-80-1-2-3-4-5", "S-1-5-80-1-2-3-4-6"
    aces = [(0, 0x120089, "S-1-5-18"), (0, 0x120089, service)]
    monkeypatch.setenv("U8CO_SERVICE_SID", service)
    assert dacl_exposed(aces, "S-1-5-18", "S-1-5-32-544", SECRET.windows)
    assert not dacl_exposed(aces, "S-1-5-18", "S-1-5-32-544", SECRET.windows, service_sid())
    assert dacl_exposed([*aces, (0, 0x120089, other)], "S-1-5-18", "S-1-5-32-544", SECRET.windows, service_sid())
    for value in ("", "S-1-1-0", "S-1-5-80-0", "S-1-5-32-545", f"{service};{other}", service + "\n"):
        monkeypatch.setenv("U8CO_SERVICE_SID", value)
        assert service_sid() == ""


@pytest.mark.skipif(sys.platform == "win32", reason="权限位只在 POSIX 上有意义")
@pytest.mark.parametrize("case", VECTORS["posix"], ids=lambda c: c["mode"])
def test_posix_vectors(tmp_path, case: dict) -> None:
    path = tmp_path / "f"
    path.write_text("x", encoding="ascii")
    path.chmod(int(case["mode"], 8))
    for key, rule in RULES:
        assert _exposed(path, rule) is case[key]


@pytest.mark.skipif(sys.platform != "win32", reason="需要 Windows 的 DACL")
def test_windows_file_acl(tmp_path) -> None:
    path = tmp_path / "f"
    path.write_text("x", encoding="ascii")
    icacls = os.path.join(os.environ["SystemRoot"], "System32", "icacls.exe")

    def run(*args: str) -> None:
        subprocess.run([icacls, str(path), *args], check=True, capture_output=True)

    run("/inheritance:r", "/grant:r", "*S-1-5-18:(F)", "*S-1-5-32-544:(F)")
    assert _exposed(path, SECRET) is False
    # S-1-5-32-545 = Users
    run("/grant", "*S-1-5-32-545:(R)")
    assert _exposed(path, SECRET) is True
    assert _exposed(path, NO_FOREIGN_WRITE) is False
    run("/grant:r", "*S-1-5-32-545:(W)")
    assert _exposed(path, NO_FOREIGN_WRITE) is True


@pytest.mark.skipif(sys.platform != "win32", reason="需要 Windows 的 DACL")
def test_windows_new_files_inherit_unless_private(tmp_path) -> None:
    """不私密的新文件与直接在目录里新建的 ACL 一样：服务账户的读权限来自目录。"""
    icacls = os.path.join(os.environ["SystemRoot"], "System32", "icacls.exe")

    def acl(path: Path) -> list[str]:
        out = subprocess.run([icacls, str(path)], check=True, capture_output=True).stdout.decode("mbcs")
        return sorted(line.strip() for line in out.replace(str(path), "").splitlines()[:-1] if line.strip())

    # S-1-5-32-545 = Users
    subprocess.run([icacls, str(tmp_path), "/grant", "*S-1-5-32-545:(OI)(CI)(R)"], check=True, capture_output=True)
    direct = tmp_path / "direct"
    direct.write_bytes(b"x")
    secure_files.write(str(tmp_path / "shared"), b"x", secure_files.Access(private=False))
    secure_files.write(str(tmp_path / "secret"), b"x")
    assert acl(tmp_path / "shared") == acl(direct)
    assert _exposed(tmp_path / "shared", SECRET) is True
    assert _exposed(tmp_path / "secret", SECRET) is False
