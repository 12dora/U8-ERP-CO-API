"""首页（index.html）与 404 页的正文。"""

from __future__ import annotations

import html

from docsite.pages import Nav

INTRO = (
    "通过 HTTP 调用用友 U8+ 的业务组件：单据、凭证、档案和报表的读取、新增、修改、审核与参照生单。"
    "权限由 U8 按调用方给出的操作员判断；写入支持幂等键和预演。"
)
ENTRIES = (
    ("guide/quickstart.md", "快速开始", "通过五个步骤完成首次调用：令牌、账套、操作员、请求和结果核对。"),
    ("guide/matrix.md", "支持总览", "列出各类单据和档案支持的操作，可直接打开对应的接口说明。"),
    (None, "接口目录", "按模块和单据组织，包含参数、字段、示例和注意事项。"),
    ("guide/manager.md", "Windows 客户端", "图形化管理服务、账套、密钥、写入规则和事件推送。"),
)


def _e(text: str) -> str:
    return html.escape(text, quote=True)


def _first_ref(nav: Nav) -> str | None:
    for page in nav.pages:
        if page.group:
            return page.html_path
    return None


MODULE_PAGES = 6


def _modules(nav: Nav) -> list[tuple[str, list]]:
    """（模块标题, 该模块的页面）。"""
    found: dict[str, list] = {}
    for page in nav.pages:
        if page.group:
            found.setdefault(page.group, []).append(page)
    return list(found.items())


def _module_card(title: str, pages: list) -> str:
    links = " · ".join(f'<a href="{_e(p.html_path)}">{_e(p.title)}</a>' for p in pages[:MODULE_PAGES])
    more = f' <span class="module-more">等 {len(pages)} 页</span>' if len(pages) > MODULE_PAGES else ""
    return (f'<div class="module"><a class="module-title" href="{_e(pages[0].html_path)}">{_e(title)}</a>'
            f'<p class="module-pages">{links}{more}</p></div>')


def home_body(nav: Nav) -> str:
    known = {page.path for page in nav.pages}
    entries = []
    for path, title, text in ENTRIES:
        href = (path[:-3] + ".html") if path in known else (_first_ref(nav) if path is None else None)
        if href:
            entries.append(f'<a class="entry" href="{_e(href)}"><strong>{_e(title)}</strong><span>{_e(text)}</span></a>')
    modules = "".join(_module_card(title, pages) for title, pages in _modules(nav))
    return (
        f'<section class="hero"><h1>{_e(nav.site)}</h1><p>{_e(INTRO)}</p></section>'
        f'<div class="entry-grid">{"".join(entries)}</div>'
        f'<h2 id="modules">接口目录</h2><div class="module-grid">{modules}</div>'
    )


def not_found_body(root: str) -> str:
    return (
        '<h1>页面不存在</h1><p>找不到请求的页面。请用左侧导航或顶部搜索，'
        f'或返回<a href="{_e(root)}index.html">首页</a>。</p>'
    )
