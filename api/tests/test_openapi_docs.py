"""OpenAPI 的文档后处理（openapi_docs、openapi_variants）与文档示例。

- 每个操作恰好一个分组，来自文档模块；有文档链接；摘要、说明长度受限。
- 文档里的请求示例按 API 请求模型、按类型请求体校验；响应示例按响应模型（错误示例按错误体）校验。
- CreateType / UpdateType / GenerateType 与可写档案的每个取值都有请求体分支。
失败信息列出「页面:行」和校验错误，便于一次改完。
"""

from __future__ import annotations

import json
import re
import sys
import typing
from pathlib import Path

import pytest
from pydantic import ValidationError
from tests.openapi_check import validate
from tests.support import make_client
from u8co_api.co_dryrun import supports as dry_run_supported
from u8co_api.co_fa_write import FA_CARD_EDITABLE
from u8co_api.co_models import CoHealthOut, ErrorBody
from u8co_api.co_models_dry import DryRunOut
from u8co_api.co_models_edit import CoGenerateIn, CoUpdateIn, GenerateType, UpdateType
from u8co_api.co_models_types import CreateType
from u8co_api.co_routes import POST_ROUTES
from u8co_api.config import parse_docs_url
from u8co_api.openapi_docs import (
    DOC_LINE,
    DOCS_FILE,
    ERROR_CODES,
    OTHER_MODULE,
    START_PAGE,
    load,
    operations,
    set_base,
)
from u8co_api.openapi_export import build_document
from u8co_api.openapi_variants import ROUTES as VARIANT_ROUTES

ROOT = Path(__file__).resolve().parents[2]
DOCS = ROOT / "docs"
SUMMARY_MAX = 24
DESCRIPTION_MAX = 400
GET_MODELS = {"health": CoHealthOut}


@pytest.fixture(scope="module")
def document() -> dict:
    return build_document()


def _examples():
    if not (DOCS / "nav.json").exists():
        pytest.skip("没有 docs/（公开导出以外的检出）")
    sys.path.insert(0, str(ROOT / "scripts" / "docs"))
    try:
        import sync_api_docs
    finally:
        sys.path.pop(0)
    return sync_api_docs.iter_examples(DOCS)


def _routes() -> dict:
    return {route.path.removeprefix("/v1/co/"): route for route in POST_ROUTES}


def test_every_operation_has_one_module_tag_and_docs_link(document):
    modules = [m["name"] for m in load(DOCS_FILE)["modules"]]
    declared = [tag["name"] for tag in document["tags"] if tag["name"] != OTHER_MODULE]
    assert declared == [name for name in modules if name in declared]
    bad = []
    for path, operation in operations(document):
        tags = operation.get("tags") or []
        url = (operation.get("externalDocs") or {}).get("url", "")
        if len(tags) != 1 or tags[0] not in modules:
            bad.append(f"{path}: 分组 {tags}")
        if not url or not operation.get("description", "").endswith(DOC_LINE + url):
            bad.append(f"{path}: 没有文档链接")
    assert not bad, "\n".join(bad)
    assert all(tag["description"] for tag in document["tags"])


def test_summary_and_description_are_short(document):
    bad = []
    for path, operation in operations(document):
        summary = operation.get("summary") or ""
        text = (operation.get("description") or "").rsplit("\n\n" + DOC_LINE, 1)[0]
        if not summary or len(summary) > SUMMARY_MAX:
            bad.append(f"{path}: 摘要 {len(summary)} 字：{summary}")
        if len(text) > DESCRIPTION_MAX:
            bad.append(f"{path}: 说明 {len(text)} 字（上限 {DESCRIPTION_MAX}，不含文档链接）")
    assert not bad, "\n".join(bad)


def test_every_operation_lists_the_shared_error_responses(document):
    for path, operation in operations(document):
        missing = [code for code in ERROR_CODES if code not in operation.get("responses", {})]
        assert not missing, f"{path}: 缺错误响应 {missing}"
    detail = document["components"]["schemas"]["ErrorDetail"]["properties"]
    assert {"code", "message", "retryable", "field", "hint", "detail"} <= set(detail)


@pytest.mark.parametrize(
    "path, values",
    [
        ("/v1/co/vouchers/create", typing.get_args(CreateType)),
        ("/v1/co/vouchers/update", typing.get_args(UpdateType)),
        ("/v1/co/vouchers/generate", typing.get_args(GenerateType)),
    ],
)
def test_every_voucher_type_has_a_request_variant(document, path, values):
    schema = document["paths"][path]["post"]["requestBody"]["content"]["application/json"]["schema"]
    mapping = schema["discriminator"]["mapping"]
    assert schema["discriminator"]["propertyName"] == "type"
    assert set(values) <= set(mapping), sorted(set(values) - set(mapping))
    names = {ref.rsplit("/", 1)[-1] for ref in mapping.values()}
    assert names <= set(document["components"]["schemas"])
    assert any(name.endswith("_sale_order") or name.endswith("_dispatch") for name in names)


@pytest.mark.parametrize("path", ["/v1/co/archives/create", "/v1/co/archives/update"])
def test_every_archive_has_a_request_variant(document, path):
    schema = document["paths"][path]["post"]["requestBody"]["content"]["application/json"]["schema"]
    assert VARIANT_ROUTES[path][0] == schema["discriminator"]["propertyName"] == "archive"
    base = document["components"]["schemas"][_base_name(document, schema)]
    assert set(base["properties"]["archive"]["enum"]) <= set(schema["discriminator"]["mapping"])


def _base_name(document: dict, schema: dict) -> str:
    first = document["components"]["schemas"][schema["oneOf"][0]["$ref"].rsplit("/", 1)[-1]]
    return first["allOf"][0]["$ref"].rsplit("/", 1)[-1]


def test_variant_fields_carry_labels_and_reject_unknown_keys(document):
    variant = document["components"]["schemas"]["Create_sale_order"]
    head = variant["properties"]["head"]
    # 字段名运行时不区分大小写：不用区分大小写的 additionalProperties: false，名单记在 x-u8co-closed。
    assert "additionalProperties" not in head and head["x-u8co-closed"] is True
    assert "不区分大小写" in variant["description"]
    assert head["properties"]["ccuscode"]["description"]
    assert any(pattern.startswith("^cdefine") for pattern in head["patternProperties"])
    assert variant["externalDocs"]["url"].endswith("#op-vouchers-create-sale_order")
    assert validate({"type": "sale_order", "head": {"nope": 1}, "lines": [{}]}, variant,
                    document["components"]["schemas"])


FRAGMENT_MARKS = ("部分", "省略")  # 「响应（新增部分）」「响应（省略 …）」是片段，不校验


def _brief(exc: ValidationError) -> str:
    return "；".join(".".join(map(str, e["loc"])) + " " + e["msg"] for e in exc.errors()[:4])


def _parse(example) -> dict | None:
    if any(mark in example.label for mark in FRAGMENT_MARKS):
        return None
    try:
        value = json.loads(example.text)
    except ValueError:
        return None  # 示意片段（含省略号等），不校验
    return value if isinstance(value, dict) else None


def _request_problems(example, value: dict, route, document: dict) -> list[str]:
    where = f"docs/{example.page}:{example.line} {example.route}"
    try:
        route.body_model.model_validate(value)
    except ValidationError as exc:
        return [f"{where} 请求：{_brief(exc)}"]
    content = document["paths"][route.path]["post"]["requestBody"]["content"]["application/json"]
    if "oneOf" not in content["schema"]:
        return []
    found = validate(value, content["schema"], document["components"]["schemas"])
    return [f"{where} 请求（按类型请求体）：{found[:3]}"] if found else []


def _response_model(example, value: dict, route):
    """错误示例按错误体，预演示例按 DryRunOut，其余按路由的响应模型；GET 路由只校验 health。"""
    if value.get("ok") is False or "error" in value:
        return ErrorBody
    if route is None:
        return GET_MODELS.get(example.route)
    if value.get("dry_run") is True and dry_run_supported(route):
        return DryRunOut
    return route.out_model


def _response_problems(example, value: dict, route) -> list[str]:
    model = _response_model(example, value, route)
    if model is None:
        return []
    try:
        model.model_validate(value)
    except ValidationError as exc:
        return [f"docs/{example.page}:{example.line} {example.route} {example.label}：{_brief(exc)}"]
    return []


def test_docs_examples_match_the_api_models(document):
    routes = _routes()
    problems: list[str] = []
    for example in _examples():
        value = _parse(example)
        route = routes.get(example.route) if example.method == "POST" else None
        if value is None:
            continue
        if example.label.startswith("请求") and route is not None:
            problems += _request_problems(example, value, route, document)
        elif example.label.startswith("响应"):
            problems += _response_problems(example, value, route)
    assert not problems, f"{len(problems)} 个示例与 API 模型不符：\n" + "\n".join(problems)


def test_request_examples_are_published_by_discriminator(document):
    content = document["paths"]["/v1/co/vouchers/create"]["post"]["requestBody"]["content"]["application/json"]
    examples = content["examples"]
    assert "sale_order" in examples
    assert examples["sale_order"]["value"]["type"] == "sale_order"
    assert examples["sale_order"]["summary"]


def test_docs_url_makes_links_absolute():
    spec = make_client(docs_url="https://docs.example.com/u8co/").get("/v1/openapi.json").json()
    assert spec["externalDocs"]["url"] == "https://docs.example.com/u8co/" + START_PAGE
    operation = spec["paths"]["/v1/co/vouchers/create"]["post"]
    url = operation["externalDocs"]["url"]
    assert url.startswith("https://docs.example.com/u8co/guide/")
    assert operation["description"].endswith(DOC_LINE + url)
    variant = spec["components"]["schemas"]["Create_sale_order"]
    assert variant["externalDocs"]["url"].startswith("https://docs.example.com/u8co/ref/")


def test_offline_export_keeps_relative_links(monkeypatch):
    monkeypatch.setenv("U8CO_DOCS_URL", "https://docs.example.com/u8co")
    document = build_document()
    operation = document["paths"]["/v1/co/vouchers/create"]["post"]
    assert not operation["externalDocs"]["url"].startswith("http")
    assert document["externalDocs"]["url"] == START_PAGE


def test_docs_url_setting_is_normalized_or_refused():
    assert parse_docs_url("") == ""
    assert parse_docs_url(" https://docs.example.com/u8co ") == "https://docs.example.com/u8co/"
    for bad in ("docs.example.com", "ftp://docs.example.com", "https://docs.example.com/?a=1",
                "https://docs.example.com:99999", "https://docs.example.com:abc",
                "https://user:secret@docs.example.com/u8co", "https://docs.example.com/u8co\nfoo",
                "https://docs.example.com/u 8co"):
        with pytest.raises(SystemExit):
            parse_docs_url(bad)


def test_info_description_is_short_and_links_declared_tags(document):
    text = document["info"]["description"]
    assert len(text.strip().splitlines()) <= 5
    declared = {tag["name"] for tag in document["tags"]}
    linked = re.findall(r"\(#tag/([^)]+)\)", text)
    assert linked and set(linked) <= declared


def test_dispatch_add_line_with_source_line_id_fits_the_update_variant(document):
    # 发货单修改时 op=add 的行带 source_line_id（来源订单行），API 收、文档的按类型请求体也要收。
    body = {
        "acc": "801", "operator": "op001", "password": "x", "type": "dispatch", "id": 1000123,
        "lines": [{"op": "add", "source_line_id": 1000456, "iquantity": 2, "cwhcode": "01"}],
    }
    CoUpdateIn.model_validate(body)
    content = document["paths"]["/v1/co/vouchers/update"]["post"]["requestBody"]["content"]["application/json"]
    assert validate(body, content["schema"], document["components"]["schemas"]) == []


def _body_problems(document: dict, path: str, body: dict) -> list[str]:
    content = document["paths"][path]["post"]["requestBody"]["content"]["application/json"]
    return validate(body, content["schema"], document["components"]["schemas"])


_AUTH = {"acc": "801", "operator": "op001", "password": "x"}


def test_mixed_case_field_names_fit_but_unknown_fields_do_not(document):
    body = {**_AUTH, "type": "sale_order", "head": {"cCusCode": "C900001", "cDefine1": "示例"},
            "lines": [{"cInvCode": "I0001", "iQuantity": 1}]}
    assert _body_problems(document, "/v1/co/vouchers/create", body) == []
    body["head"]["cNope"] = "x"
    assert "不收 cNope" in str(_body_problems(document, "/v1/co/vouchers/create", body))


def test_merged_product_check_generate_fits_the_variant(document):
    body = {**_AUTH, "type": "qm_product_check", "source_ids": [101, 102], "head": {"ccheckpersoncode": "P01"},
            "lines": [{"fregquantity": 5}, {"fRegQuantity": 3}]}
    CoGenerateIn.model_validate(body)
    assert _body_problems(document, "/v1/co/vouchers/generate", body) == []
    single = {**_AUTH, "type": "qm_product_check", "id": 101, "head": {"ccheckpersoncode": "P01"},
              "lines": [{"source_line_id": 101, "quantity": 5}]}
    CoGenerateIn.model_validate(single)
    assert _body_problems(document, "/v1/co/vouchers/generate", single) == []


def test_default_source_may_be_omitted_but_not_null(document):
    body = {**_AUTH, "type": "dispatch", "id": 1, "lines": [{"source_line_id": 1, "quantity": 1}]}
    CoGenerateIn.model_validate(body)
    assert _body_problems(document, "/v1/co/vouchers/generate", body) == []
    with pytest.raises(ValidationError):
        CoGenerateIn.model_validate({**body, "source_type": None})
    assert _body_problems(document, "/v1/co/vouchers/generate", {**body, "source_type": None})


def test_null_head_or_lines_fit_update_and_generate_variants(document):
    update = {**_AUTH, "type": "sale_order", "id": 1, "head": None, "lines": [{"op": "delete", "line_id": 2}]}
    CoUpdateIn.model_validate(update)
    assert _body_problems(document, "/v1/co/vouchers/update", update) == []
    generate = {**_AUTH, "type": "sale_out", "id": 1, "head": None, "lines": None}
    CoGenerateIn.model_validate(generate)
    assert _body_problems(document, "/v1/co/vouchers/generate", generate) == []


def test_fa_card_update_variant_lists_only_the_editable_fields(document):
    fields = document["components"]["schemas"]["ArchiveUpdate_fa_card"]["properties"]["fields"]
    assert sorted(fields["properties"]) == sorted(FA_CARD_EDITABLE)
    body = {**_AUTH, "archive": "fa_card", "code": "00001", "fields": {"original_value": 1000}}
    assert _body_problems(document, "/v1/co/archives/update", body)
    create = document["components"]["schemas"]["ArchiveCreate_fa_card"]["properties"]["fields"]
    assert "original_value" in create["properties"]


def test_serials_are_a_string_array_in_the_create_variants(document):
    for kind in ("other_in", "other_out", "purchase_in", "sale_out", "transfer", "material_out"):
        row = document["components"]["schemas"][f"Create_{kind}"]["properties"]["lines"]["items"]
        serials = row["properties"]["serials"]
        assert serials["type"] == "array" and serials["description"] == "序列号"
        assert serials["items"] == {"type": "string", "minLength": 1, "maxLength": 60}


def test_set_base_adds_the_missing_trailing_slash():
    document = {"externalDocs": {"url": "guide/quickstart.html"}, "paths": {}}
    set_base(document, "https://docs.example.com/u8co")
    assert document["externalDocs"]["url"] == "https://docs.example.com/u8co/guide/quickstart.html"
