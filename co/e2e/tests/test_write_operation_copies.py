"""桥自检内嵌的操作编号向量和冻结判定表与共用夹具内容相同；权限登记的编号与写入操作目录一致。不连接服务器。"""

from __future__ import annotations

import json
import unittest
from pathlib import Path

_ROOT = Path(__file__).resolve().parents[3]
_FIXTURES = _ROOT / "co/client/tests/fixtures"
_RES = _ROOT / "co/bridge/res"
# 夹具名 → 桥内嵌资源名（build.ps1 只嵌入 co/bridge/res 下的文件）。
_COPIES = {
    "write_operation_vectors.json": "write-operation-vectors.json",
    "write_operation_decisions.json": "write-operation-decisions.json",
    "write_policy_diff_vectors.json": "write-policy-diff-vectors.json",
}


def _operations(name: str) -> dict[str, dict]:
    rows = json.loads((_RES / name).read_text(encoding="utf-8"))["operations"]
    return {row["id"]: row for row in rows}


class WriteOperationCopyTests(unittest.TestCase):
    def test_bridge_copies_equal_the_fixtures(self) -> None:
        for fixture, resource in _COPIES.items():
            with self.subTest(fixture):
                self.assertEqual((_RES / resource).read_bytes(), (_FIXTURES / fixture).read_bytes(),
                                 f"把 co/client/tests/fixtures/{fixture} 复制到 co/bridge/res/{resource}")

    def test_permissions_cover_openable_operations(self) -> None:
        operations = _operations("write-operations.json")
        permissions = _operations("write-perm-catalog.json")
        openable = {
            ident for ident, row in operations.items() if row.get("kept") or (row["by"] == "u8" and row["cases"])
        }
        self.assertEqual(sorted(openable - set(permissions)), [])
        self.assertEqual(sorted(set(permissions) - set(operations)), [])


if __name__ == "__main__":
    unittest.main()
