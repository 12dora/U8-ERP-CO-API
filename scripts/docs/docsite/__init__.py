"""文档站点生成器：docs/nav.json 列出的页面 → 静态站点（HTML、Markdown 原文、llms.txt、catalog.json、搜索索引）。

只用标准库；渲染 Markdown 时才导入 markdown（uv run --with markdown==3.7）。
包名不用 site：标准库的 site 模块在解释器启动时已导入，同名包无法导入。
"""
