"""构建入口：读 nav.json 与页面 → 展开标记 → 渲染 → 链接改写与检查 → 写出站点。任何问题都汇总后一次报错。"""

from __future__ import annotations

import argparse
import os
import re
import shutil
import sys
from dataclasses import dataclass
from pathlib import Path

from docsite.home import INTRO, home_body, not_found_body
from docsite.layout import Frame, SiteInfo, render_frame, site_base
from docsite.links import IMAGE_DIR, SiteLinks, check_images, rewrite_html, rewrite_md
from docsite.matrix import build_matrix
from docsite.meta import Labels, Meta
from docsite.openapi import Api
from docsite.outputs import PageOut, catalog, llms, robots, search_index, sitemap
from docsite.pages import Nav, Page, load_nav, read_page
from docsite.source import Context, Prepared, prepare
from docsite.text import BuildError, Problems, describe

ROOT = Path(__file__).resolve().parents[3]
URL_RE = re.compile(r"^https?://[^\s\"'<>]+$")
ASSETS = ("site.css", "site.js")


@dataclass
class Options:
    out: Path
    openapi: Path | None
    site_url: str | None = None
    repo_url: str | None = None
    docs: Path = ROOT / "docs"
    meta: Path | None = None
    labels: Path | None = None
    renderer: object | None = None
    repo_root: Path = ROOT


def clean_url(value: str | None) -> str | None:
    value = (value or "").strip()
    if not value:
        return None
    if not URL_RE.match(value):
        print(f"忽略不合法的地址：{value!r}", file=sys.stderr)
        return None
    return value


def _renderer(opts: Options):
    if opts.renderer is not None:
        return opts.renderer
    from docsite.render import Renderer

    return Renderer()


GENERATED_SUMMARIES = {
    "matrix": "每种单据、档案支持哪些操作，以及全部报表；链接直达接口卡片。",
    "cli": "命令行客户端 u8co_client 的全部子命令与参数。",
}


def _generated(page: Page, ctx: Context, nav: Nav, cards: list, opts: Options) -> str:
    page.meta.setdefault("title", page.title)
    page.meta.setdefault("summary", GENERATED_SUMMARIES.get(page.generated or "", ""))
    if page.generated == "matrix":
        return build_matrix(ctx.meta, nav, cards)
    if page.generated == "cli":
        from docsite.cli_page import build_cli, load_parser

        return build_cli(load_parser(opts.repo_root))
    raise ValueError(f"未知的生成页类型 {page.generated}")


def _prepare_all(nav: Nav, ctx: Context, opts: Options) -> dict[str, Prepared]:
    prepared: dict[str, Prepared] = {}
    for page in nav.pages:
        if not page.generated:
            prepared[page.path] = prepare(page, ctx)
    cards = [card for prep in prepared.values() for card in prep.cards]
    for page in nav.pages:
        if page.generated:
            try:
                extra = _generated(page, ctx, nav, cards, opts)
            except (ImportError, ValueError) as exc:
                ctx.problems.add("docs/" + page.path, None, f"生成失败：{exc}")
                extra = ""
            page.body = (page.body.rstrip() + "\n\n" if page.body.strip() else "") + extra
            prepared[page.path] = prepare(page, ctx)
    return prepared


def _header(page: Page) -> str:
    """正文没有一级标题时补上标题和摘要。"""
    first = next((line for line in page.body.splitlines() if line.strip()), "")
    if first.startswith("# "):
        return ""
    text = f"# {page.title}\n\n"
    if page.summary:  # 只显示头部写的摘要；从正文取的首段本来就在正文里
        text += f"{page.summary}\n{{: .summary }}\n\n"
    return text


def _front(page: Page) -> str:
    if not page.meta:
        return f"---\ntitle: {page.title}\n---\n\n"
    return "---\n" + "".join(f"{k}: {v}\n" for k, v in page.meta.items()) + "---\n\n"


def _load_pages(nav: Nav, opts: Options, problems: Problems) -> None:
    for page in nav.pages:
        try:
            read_page(page, opts.docs)
        except (OSError, ValueError) as exc:
            problems.add("docs/" + page.path, None, str(exc))


def _site_files(out: Path, nav: Nav, outs: dict[str, PageOut], base: str | None) -> None:
    ordered = [outs[p.path] for p in nav.pages if p.path in outs]
    _write(out / "catalog.json", catalog(ordered))
    _write(out / "search-index.json", search_index(ordered))
    _write(out / "llms.txt", llms(nav, outs, base or "", INTRO))
    _write(out / "robots.txt", robots(base))
    paths = [""] + [p.html_path for p in nav.pages]
    text = sitemap(base, paths)
    if text is None:
        (out / "sitemap.xml").unlink(missing_ok=True)
    else:
        _write(out / "sitemap.xml", text)


def _write(path: Path, text: str) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(text, encoding="utf-8", newline="\n")


def _render_pages(nav: Nav, prepared: dict[str, Prepared], renderer, links: SiteLinks) -> dict:
    rendered = {}
    for page in nav.pages:
        prep = prepared[page.path]
        summary = page.summary or describe(page.body)
        result = renderer.page(_header(page) + prep.html_src, prep.stash)
        rendered[page.path] = (result, summary)
        links.ids[page.path] = result.ids
    return rendered


def _emit_pages(nav: Nav, prepared: dict, rendered: dict, ctx: tuple) -> dict[str, PageOut]:
    out_dir, info, links, problems = ctx
    outs: dict[str, PageOut] = {}
    for page in nav.pages:
        prep = prepared[page.path]
        result, summary = rendered[page.path]
        source = Path(info.template_dir) / page.path
        src_text = source.read_text(encoding="utf-8") if source.exists() else page.body
        body = rewrite_html(result.html, page.path, links, problems, src_text)
        check_images(result.html, page.path, links, problems, src_text)
        frame = Frame(page.html_path, page.title, summary, body, page.path, result.h2,
                      None if page.generated else "docs/" + page.path, page.path)
        _write(out_dir / page.html_path, render_frame(frame, info.site))
        _write(out_dir / page.path, _front(page) + rewrite_md(prep.md_src, page.path, links))
        outs[page.path] = PageOut(page, result.h2, prep.section_keys, prep.cards, summary)
    return outs


@dataclass
class _Info:
    site: SiteInfo
    template_dir: Path


def build(opts: Options) -> list[str]:
    """构建站点，返回写出的页面路径。有问题时抛 BuildError。"""
    problems = Problems()
    nav = load_nav(opts.docs / "nav.json")
    _load_pages(nav, opts, problems)
    problems.raise_if_any()
    data = opts.docs / "ref" / "_data"
    meta = Meta.load(opts.meta or data / "meta.json")
    labels = Labels.load(opts.labels or data / "labels.json")
    renderer = _renderer(opts)
    ctx = Context(Api.load(opts.openapi), meta, labels, renderer, problems)
    prepared = _prepare_all(nav, ctx, opts)
    links = SiteLinks(opts.repo_root, {p.path for p in nav.pages}, opts.repo_url, docs_root=opts.docs)
    rendered = _render_pages(nav, prepared, renderer, links)
    template = (opts.docs / "site" / "layout.html").read_text(encoding="utf-8")
    info = _Info(SiteInfo(nav, opts.site_url, opts.repo_url, template), opts.docs)
    outs = _emit_pages(nav, prepared, rendered, (opts.out, info, links, problems))
    for item in problems.warnings:
        print(f"提示：{item}", file=sys.stderr)
    problems.raise_if_any()
    _finish(opts, nav, outs, info.site)
    return [p.html_path for p in nav.pages]


def _finish(opts: Options, nav: Nav, outs: dict[str, PageOut], site: SiteInfo) -> None:
    base = site_base(opts.site_url)
    for name in ASSETS:
        target = opts.out / "assets" / name
        target.parent.mkdir(parents=True, exist_ok=True)
        shutil.copyfile(opts.docs / "site" / name, target)
    if (opts.docs / IMAGE_DIR).is_dir():
        shutil.copytree(opts.docs / IMAGE_DIR, opts.out / IMAGE_DIR, dirs_exist_ok=True)
    home = Frame("index.html", nav.site, INTRO, home_body(nav))
    _write(opts.out / "index.html", render_frame(home, site))
    root = base or "./"
    missing = Frame("404.html", "页面不存在", "找不到请求的页面。", not_found_body(root), noindex=True, root=root)
    _write(opts.out / "404.html", render_frame(missing, site))
    _site_files(opts.out, nav, outs, base)


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description="生成文档站点（docs/nav.json → 静态页、Markdown 原文、llms.txt 等）")
    parser.add_argument("--out", required=True, type=Path, help="站点输出目录")
    parser.add_argument("--openapi", type=Path, help="离线导出的 openapi.json（缺省取 <out>/openapi.json）")
    parser.add_argument("--site-url", default=os.environ.get("SITE_URL"), help="站点根地址（缺省取 SITE_URL）")
    parser.add_argument("--repo-url", default=os.environ.get("REPO_URL"), help="仓库地址（缺省取 REPO_URL）")
    parser.add_argument("--docs", type=Path, default=ROOT / "docs", help="文档目录（测试用）")
    parser.add_argument("--meta", type=Path, help="meta.json（缺省 docs/ref/_data/meta.json）")
    parser.add_argument("--labels", type=Path, help="labels.json（缺省 docs/ref/_data/labels.json）")
    args = parser.parse_args(argv)
    args.out.mkdir(parents=True, exist_ok=True)
    opts = Options(args.out, args.openapi or args.out / "openapi.json", clean_url(args.site_url),
                   clean_url(args.repo_url), args.docs, args.meta, args.labels)
    try:
        pages = build(opts)
    except BuildError as exc:
        print(f"文档构建失败，{len(exc.problems)} 个问题：", file=sys.stderr)
        for item in exc.problems:
            print("  " + item, file=sys.stderr)
        return 1
    print(f"站点地址：{site_base(opts.site_url) or '未提供（省略绝对地址与 sitemap.xml）'}")
    print(f"生成 {len(pages)} 个页面")
    return 0
