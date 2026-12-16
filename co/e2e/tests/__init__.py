"""端到端测试包。"""

from __future__ import annotations

import os

from co.e2e.protect import DISABLED_SENTINEL, ENV_RELEASE_CONFIG

# 单元测试默认通过显式空串哨兵禁用正式桥保护，避免读取开发机 ~/.config/u8co/release.json。
os.environ.setdefault(ENV_RELEASE_CONFIG, DISABLED_SENTINEL)
