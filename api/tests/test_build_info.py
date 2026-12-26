"""版本号：只有发布流水线的构建不带本地标记。"""

import re

from tests.support import make_client
from u8co_api.build_info import MARK_FILE, product_version


def test_local_build_is_marked(tmp_path):
    assert not MARK_FILE.exists()
    assert re.fullmatch(r"\d+\.\d+\.\d+\+local", product_version(tmp_path / "missing"))
    assert make_client().app.version == product_version()


def test_mark_file(tmp_path):
    mark = tmp_path / "build.txt"
    for text, tail in (("release\n", ""), ("g1a2b3c4", "+g1a2b3c4"), ("a b", "+local"), ("", "+local"), ("本", "+local")):
        mark.write_text(text, encoding="utf-8")
        assert re.fullmatch(r"\d+\.\d+\.\d+" + re.escape(tail), product_version(mark)), text
