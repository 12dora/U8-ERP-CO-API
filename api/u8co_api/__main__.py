"""python -m u8co_api：同命令 u8co-api。"""

from __future__ import annotations

import sys

from u8co_api.cli import main

if __name__ == "__main__":
    sys.exit(main())
