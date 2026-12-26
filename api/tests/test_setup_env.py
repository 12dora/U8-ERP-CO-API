"""部署目录 .env 的读法和改写。"""

from __future__ import annotations

import pytest
from u8co_api import setup_dir


@pytest.mark.parametrize(
    ("line", "value"),
    [
        ('N="801,802" # active', "801,802"),
        ("N='a # b'  # c", "a # b"),
        ("N=801 # c", "801"),
        ("N=a#b", "a#b"),
        ("N= # c", ""),
        (r'N="a \" b"', 'a " b'),
        ("N=1\nN=2", "2"),
    ],
)
def test_env_lines_are_read_like_compose(line, value):
    assert setup_dir.parse_env(line + "\n") == {"N": value}


def test_merge_changes_the_effective_line():
    text = 'N=1\nN="2" # now\nM=/a b\n# M=x\n'
    assert setup_dir.merge_env(text, {"N": "3"}) == "N=1\n# now\nN=3\nM=/a b\n# M=x\n"
    # 值没变而 shell 或 systemd 会读成别的：改成加引号的写法。
    assert setup_dir.merge_env(text, {"N": "2", "M": "/a b"}) == "N=1\n# now\nN=2\nM='/a b'\n# M=x\n"
    same = "N=1\nM=\"/a b\"\nK='x'\n"
    assert setup_dir.merge_env(same, {"N": "1", "M": "/a b", "K": "x"}) == same
    with pytest.raises(setup_dir.SetupError, match="换行"):
        setup_dir.merge_env("", {"N": "1\nM=2"})
