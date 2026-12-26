#!/usr/bin/env bash
# 构建文档站点：dist/api-site/（可用第一个参数换目录）。
#   openapi.json            离线导出（python -m u8co_api.openapi_export），不连桥、不连身份提供方
#   index.html、*.html      docs/nav.json 列出的页面（scripts/docs/build_site.py，实现在 scripts/docs/docsite/）
#   *.md                    每页的 Markdown 原文（生成器标记已展开），供 AI 代理读取
#   assets/                 docs/site/site.css、site.js（全部本地，不走 CDN）
#   images/                 docs/images/ 的图片
#   llms.txt、catalog.json、search-index.json、404.html、robots.txt，以及有站点地址时的 sitemap.xml
#
# 环境变量（都可不设，CI 在构建时给出，文件里不写固定地址）：
#   SITE_URL  站点根地址（GitHub Pages 地址）。不设时省略 canonical、og:url 和 sitemap.xml。
#   REPO_URL  仓库地址。不设时指向仓库文件的链接只保留文字。
#
# 需要：uv。只从 PyPI 取 markdown 和 cryptography（命令行页要导入客户端的参数解析器），遵守 https_proxy。
# 页面里有坏链接、坏锚点、未知路由或标记缺数据时构建失败，并逐条列出页面和行号。
set -euo pipefail

MARKDOWN_VERSION="3.7"
# 与 api/pyproject.toml 相同的版本。
CRYPTOGRAPHY_VERSION="50.0.1"

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
OUT="${1:-${ROOT}/dist/api-site}"

mkdir -p "${OUT}"
OUT="$(cd "${OUT}" && pwd)"
# 清掉上次的产物（输出目录可能是复用的）。
rm -rf "${OUT}/guide" "${OUT}/ref" "${OUT}/assets" "${OUT}/images" "${OUT}/docs"
rm -f "${OUT}"/*.html "${OUT}"/*.md "${OUT}/openapi.json" "${OUT}/scalar.standalone.js" \
  "${OUT}/robots.txt" "${OUT}/sitemap.xml" "${OUT}/llms.txt" "${OUT}/catalog.json" "${OUT}/search-index.json"

export_openapi() {
  echo "导出 openapi.json"
  # uv run --project 不改变当前目录，所以 --out 用绝对路径。
  uv run --frozen --project "${ROOT}/api" python -m u8co_api.openapi_export --out "${OUT}/openapi.json"
}

build_pages() {
  echo "生成站点"
  uv run --no-project --with "markdown==${MARKDOWN_VERSION}" --with "cryptography==${CRYPTOGRAPHY_VERSION}" \
    python "${ROOT}/scripts/docs/build_site.py" --out "${OUT}" --openapi "${OUT}/openapi.json"
}

export_openapi
build_pages

echo "完成：${OUT}"
ls -l "${OUT}"
