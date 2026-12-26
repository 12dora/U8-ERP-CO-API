"""编码代理技能 skills/u8co-api 不与代码、文档脱节：链接与锚点、路由、错误码、字段名、请求与响应例子、安装清单。

只用标准库；按 api 的模型校验例子的那一项在装了 api 依赖时运行（CI 的 skill 任务）。
"""

from __future__ import annotations

import importlib.util
import json
import re
import sys
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
SKILL = ROOT / "skills/u8co-api"
PAGES = "https://12dora.github.io/U8-ERP-CO-API/"
GENERATED = ("catalog.json", "openapi.json", "llms.txt")
TEXTS = (*sorted(SKILL.rglob("*.md")), *sorted(SKILL.rglob("*.mdc")), ROOT / "docs/guide/agents.md")
VOCABULARY_SOURCES = ("api/u8co_api/**/*.py", "co/bridge/src/*.cs", "docs/ref/_data/meta.json", "events/u8co_events/*.py")
# 技能里出现、又不在上面来源中的名字：客户端环境变量、示例代码的名字与外部工具的词。
OWN_WORDS = re.compile(r"^(U8CO_[A-Z_]+|whsec_|webhook_\w+|dev_?\w*|verify_push|push_key|check_state|stage|sending|saved|alwaysApply|u8co_example)$")
_FENCE = re.compile(r"```([^\n]*)\n(.*?)```", re.S)
_LINK = re.compile(r"\]\(([^)\s]+)\)|<(https?://[^>\s]+)>")


def read(path: Path) -> str:
    return path.read_text(encoding="utf-8")


def anchors(path: Path) -> set[str]:
    """页面上的锚点：显式 {#id}，其余标题按 docsite 的 GitHub 写法取。"""
    found = set()
    for title in re.findall(r"^#{1,6} +(.+?) *$", _FENCE.sub("", read(path)), re.M):
        explicit = re.search(r"\{#([^}]+)\}$", title)
        slug = re.sub(r"[^\w\- ]", "", title.replace("`", "").strip().lower()).replace(" ", "-")
        found.add(explicit.group(1) if explicit else slug)
    return found


def published() -> set[str]:
    found: set[str] = set()

    def walk(node: object) -> None:
        if isinstance(node, dict):
            if "path" in node:
                found.add(node["path"])
            node = list(node.values())
        if isinstance(node, list):
            for child in node:
                walk(child)

    walk(json.loads(read(ROOT / "docs/nav.json")))
    return found


def words() -> set[str]:
    found: set[str] = set()
    for pattern in VOCABULARY_SOURCES:
        for path in ROOT.glob(pattern):
            found.update(re.findall(r"\w+", read(path)))
    return found


def api_routes() -> set[str]:
    """API 源码里写明的路由，加上按表生成的那些（取自桥的元数据快照）。"""
    sources = "".join(read(path) for path in ROOT.glob("api/u8co_api/*.py"))
    bridge = json.loads(read(ROOT / "docs/ref/_data/meta.json"))["routes"]
    found = set(re.findall(r'"/v1/co/([a-z0-9_/-]+)"', sources))
    return found | {item["path"].removeprefix("/u8co/v1/") for item in bridge}


def retryable_codes() -> set[str]:
    errors = read(ROOT / "api/u8co_api/errors.py")
    return set(re.findall(r'"(\w+)"', errors.split("RETRYABLE_CODES = frozenset(")[1].split(")\n\n")[0]))


def code_spans(path: Path) -> list[str]:
    return re.findall(r"`([^`\n]+)`", _FENCE.sub("", read(path)))


def exchanges() -> list[tuple[str, str, dict, dict | None]]:
    """文中的例子：（文件，路由，请求，紧跟着的响应）。"""
    found = []
    for path in TEXTS:
        blocks = [(info.strip(), body) for info, body in _FENCE.findall(read(path))]
        for at, (info, body) in enumerate(blocks):
            match = re.fullmatch(r"json POST /v1/co/(\S+)", info)
            if match:
                answered = at + 1 < len(blocks) and blocks[at + 1][0] == "json 响应"
                found.append((path.name, match.group(1), json.loads(body), json.loads(blocks[at + 1][1]) if answered else None))
    return found


def writable(kind: str) -> dict[str, set[str]]:
    """元数据快照里新增这种单据可写的字段（不含按编号展开的自定义项）。"""
    kinds = json.loads(read(ROOT / "docs/ref/_data/meta.json"))["kinds"]
    create = next(one for one in kinds if one["name"] == kind)["writable"]["create"]
    return {part: set(create[part]["exact"]) for part in ("head", "lines")}


def cells(body: dict) -> list[tuple[str, str]]:
    """单据内容里的（head / lines，字段名），含预演的 docs 和 meta/fields 的 name。"""
    found = []
    for part in [body, *body.get("docs", [])]:
        head, lines = part.get("head") or {}, part.get("lines") or []
        listed = isinstance(head, list)  # meta/fields 的字段清单
        found += [("head", one["name"] if listed else one) for one in head]
        found += [("lines", name) for row in lines for name in ([row["name"]] if listed else row)]
    return found


class LinkTests(unittest.TestCase):
    def test_links_and_anchors_exist(self) -> None:
        pages = published()
        for source in TEXTS:
            for match in _LINK.finditer(_FENCE.sub("", read(source))):
                link = match.group(1) or match.group(2)
                with self.subTest(source=source.name, link=link):
                    self._check(source, link, pages)

    def _check(self, source: Path, link: str, pages: set[str]) -> None:
        target, _, fragment = link.partition("#")
        if target.startswith(PAGES):
            page = target[len(PAGES):]
            if page in GENERATED:
                return
            self.assertIn(page, pages, "站点上没有这一页")
            path = ROOT / "docs" / page
        elif "://" in target:
            return  # 外部站点
        else:
            path = (source.parent / target).resolve() if target else source
            self.assertTrue(path.exists(), "文件不存在")
        if fragment and path.exists():
            self.assertIn(fragment, anchors(path))


class NameTests(unittest.TestCase):
    def test_routes_exist(self) -> None:
        routes = api_routes()
        for source in TEXTS:
            for span in code_spans(source):
                match = re.fullmatch(r"(?:(?:GET|POST) )?(?:/v1/co/)?((?:[a-z_-]+/)+[a-z_]+)", span)
                if match and match.group(1).split("/")[0] in {route.split("/")[0] for route in routes}:
                    with self.subTest(source=source.name, route=match.group(1)):
                        self.assertIn(match.group(1), routes)

    def test_codes_and_fields_exist(self) -> None:
        known = words()
        for source in TEXTS:
            spans = code_spans(source)
            spans += [name for _, body in _FENCE.findall(read(source)) for name in re.findall(r'"(\w+)":', body)]
            for span in spans:
                if re.fullmatch(r"[a-z]+(?:_[a-z0-9]+)*", span) and not OWN_WORDS.match(span):
                    with self.subTest(source=source.name, name=span):
                        self.assertTrue(span in known, "代码和文档数据里没有这个名字")

    def test_voucher_fields_are_writable(self) -> None:
        checked = 0
        for source, route, *bodies in exchanges():
            for body in bodies:
                if not body or body.get("type") != "sale_order":
                    continue
                allowed = writable(body["type"])
                for part, name in cells(body):
                    checked += 1
                    with self.subTest(source=source, route=route, part=part, name=name):
                        self.assertIn(name, allowed[part])
        self.assertGreater(checked, 20)

    def test_example_code_uses_real_names(self) -> None:
        python = read(SKILL / "references/u8co_example.py")
        sharp = "".join(read(path) for path in sorted((SKILL / "references/csharp").glob("*.cs")))
        allowed = writable("sale_order")
        for part, python_name, sharp_name in (("head", "HEAD_CHECKED", "HeadFields"), ("lines", "LINE_CHECKED", "LineFields")):
            names = re.findall(r'"(\w+)"', re.search(rf"^{python_name} = \((.*)\)$", python, re.M).group(1))
            self.assertLessEqual(set(names), allowed[part])
            self.assertEqual(names, re.findall(r'"(\w+)"', re.search(rf"{sharp_name} = \{{(.*)\}}", sharp).group(1)))
        policy = re.findall(r'"(\w+)"', re.search(r"^POLICY = \{(.*)\}$", python, re.M).group(1))
        self.assertEqual(set(policy), set(re.findall(r'"(\w+)"', re.search(r"Policy = \{(.*)\}", sharp).group(1))))
        self.assertLessEqual(set(policy), retryable_codes())

    def test_listed_retryable_codes_are_retryable(self) -> None:
        retryable = retryable_codes()
        table = read(SKILL / "references/errors-and-retry.md").split("\n没有执行的：")[1]
        rows = [line for line in table.splitlines() if line.startswith("| ")]
        listed = [line.split("|")[1] for line in rows if "`retryable: true`" in line or "`write_frozen`" in line]
        self.assertEqual(len(listed), 2)
        for cell in listed:
            for code in re.findall(r"`(\w+)`", cell):
                if code != "retryable":
                    self.assertIn(code, retryable)


class ExampleTests(unittest.TestCase):
    def test_json_blocks_parse(self) -> None:
        for source in TEXTS:
            for info, body in _FENCE.findall(read(source)):
                if info.startswith("json"):
                    with self.subTest(source=source.name, info=info):
                        json.loads(body)

    @unittest.skipUnless(importlib.util.find_spec("fastapi"), "没有装 api 的依赖")
    def test_examples_pass_api_models(self) -> None:
        sys.path.insert(0, str(ROOT / "api"))
        from u8co_api.co_models_dry import DryRunOut
        from u8co_api.co_routes import POST_ROUTES

        routes = {route.path: route for route in POST_ROUTES}
        found = exchanges()
        self.assertGreater(len(found), 8)
        self.assertGreater(sum(answer is not None for *_, answer in found), 6)
        for source, name, request, answer in found:
            with self.subTest(source=source, route=name):
                route = routes["/v1/co/" + name]
                route.body_model.model_validate(request)
                if answer is None:
                    continue
                model = DryRunOut if request.get("dry_run") else route.out_model
                model.model_validate(answer)
                self.assertLessEqual(set(answer), set(model.model_fields) | set(request), "响应模型里没有的字段")


class PackageTests(unittest.TestCase):
    def test_skill_header_and_length(self) -> None:
        text = read(SKILL / "SKILL.md")
        header = dict(line.split(": ", 1) for line in text.split("---\n")[1].splitlines())
        self.assertEqual(header["name"], SKILL.name)
        self.assertLessEqual(len(header["description"]), 1024)
        self.assertLess(len(text.splitlines()), 200)

    def test_marketplace_points_at_the_skill(self) -> None:
        market = json.loads(read(ROOT / ".claude-plugin/marketplace.json"))
        for plugin in market["plugins"]:
            skill = ROOT / plugin["source"] / "SKILL.md"
            self.assertTrue(skill.is_file())
            self.assertIn(f"\nname: {plugin['name']}\n", read(skill))
            self.assertIn(f"/plugin install {plugin['name']}@{market['name']}", read(ROOT / "docs/guide/agents.md"))

    @unittest.skipUnless((ROOT / "internal/export/manifest.json").is_file(), "公开仓库没有导出清单")
    def test_folders_are_exported(self) -> None:
        include = json.loads(read(ROOT / "internal/export/manifest.json"))["include"]
        self.assertLessEqual({"skills/**", ".claude-plugin/**"}, set(include))


if __name__ == "__main__":
    unittest.main()
