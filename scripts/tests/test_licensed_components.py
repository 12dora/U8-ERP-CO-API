"""桥不得使用另行检查 OpenAPI / EAI 许可的用友组件。

这些组件在账套没有购买 EAI 许可时只有 3 个月演示期，到期后全部调用被拒绝。改用 U8 客户端自己的组件或服务，没有时用受控 SQL。
U8 打补丁或升级后用 internal/licence_scan.py 扫描安装目录，发现新的程序时补进清单。
"""

from __future__ import annotations

import re
import unittest
from pathlib import Path

SRC = Path(__file__).resolve().parents[2] / "co" / "bridge" / "src"
# ProgID 或类型名（小写）→ 所在程序。
LICENSED = {
    "u8pzinsert.clspzinsert": "EAI/U8PZInsert.dll",
    "u8distribute.idistribute": "EAI/U8Distribute.dll",
    "u8.mom.distributedn": "EAIDn/U8.MOM.DistributeDn.dll",
    "ufida.u8.u8apiframework.u8apicombroker": "UFMOM/U8APIFramework/UFIDA.U8.U8APIFramework.dll",
    "ufida.u8.u8apiframework.u8apibroker": "UFMOM/U8APIFramework/UFIDA.U8.U8APIFramework.dll",
}
_LITERAL = re.compile(r'"((?:[^"\\]|\\.)*)"')


def licensed_uses(text: str) -> list[str]:
    """源码字符串常量里出现的受限组件（注释行不算）。"""
    code = "\n".join(line for line in text.splitlines() if not line.lstrip().startswith("//"))
    found = (value.lower() for value in _LITERAL.findall(code))
    return sorted({name for value in found for name in LICENSED if name in value})


class LicensedComponentsTest(unittest.TestCase):
    def test_bridge_uses_none(self) -> None:
        bad = {}
        for path in sorted(SRC.glob("*.cs")):
            if path.name.endswith("SelfTest.cs"):
                continue
            uses = licensed_uses(path.read_text(encoding="utf-8-sig"))
            if uses:
                bad[path.name] = uses
        self.assertEqual(bad, {}, "使用了另行检查许可的用友组件，见本文件说明")

    def test_finds_literals_only(self) -> None:
        self.assertEqual(licensed_uses('var x = Create("U8Distribute.iDistribute");'), ["u8distribute.idistribute"])
        self.assertEqual(licensed_uses('// 不用 "U8Distribute.iDistribute"'), [])
        self.assertEqual(licensed_uses('Create("U8PzInsert.ICurrency");'), [])


if __name__ == "__main__":
    unittest.main()
