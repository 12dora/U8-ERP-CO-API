#!/usr/bin/env python3
"""生成文档站点。由 scripts/docs/build-api-site.sh 调用：

  uv run --no-project --with markdown==3.7 --with cryptography==50.0.1 python scripts/docs/build_site.py --out DIR \
      [--openapi DIR/openapi.json] [--site-url URL] [--repo-url URL]

--site-url / --repo-url 缺省取环境变量 SITE_URL / REPO_URL。cryptography 只供命令行页导入客户端的参数解析器。
实现在 scripts/docs/docsite/（只用标准库和 markdown）。
OpenAPI 用的文档数据（scripts/docs/sync_api_docs.py 生成）过期时构建失败。
"""

from __future__ import annotations

import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))

from docsite.build import main  # noqa: E402
from sync_api_docs import stale  # noqa: E402


def checked_main(argv: list[str] | None = None) -> int:
    """先确认 api/u8co_api/openapi_docs.json、openapi_fields.json 与文档一致（--docs 指向测试夹具时不比对）。"""
    argv = sys.argv[1:] if argv is None else argv
    if not any(arg == "--docs" or arg.startswith("--docs=") for arg in argv):
        old = stale()
        if old:
            for name in old:
                print(f"已过期：{name}。运行 python3 scripts/docs/sync_api_docs.py 重新生成后提交。", file=sys.stderr)
            return 1
    return main(argv)


if __name__ == "__main__":
    sys.exit(checked_main())
