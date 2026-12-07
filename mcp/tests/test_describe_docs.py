"""u8_describe 的路由说明：文档地址（externalDocs）与按类型拆开的请求体。"""

from __future__ import annotations

import unittest

from u8co_mcp import describe as desc

_P = "#/components/schemas/"

OPENAPI = {
    "paths": {
        "/v1/co/vouchers/create": {
            "post": {
                "description": "新增一张单据。\n\n文档：https://docs.example.com/guide/vouchers.html#op-vouchers-create",
                "externalDocs": {"url": "https://docs.example.com/guide/vouchers.html#op-vouchers-create"},
                "requestBody": {"content": {"application/json": {"schema": {
                    "oneOf": [{"$ref": _P + "Create_sale_order"}, {"$ref": _P + "Create_other"}],
                    "discriminator": {"propertyName": "type", "mapping": {
                        "sale_order": _P + "Create_sale_order", "dispatch": _P + "Create_other"}},
                }}}},
            }
        }
    },
    "components": {"schemas": {
        "CoCreateIn": {"type": "object", "properties": {
            "acc": {"type": "string"}, "password": {"type": "string"},
            "type": {"type": "string", "enum": ["sale_order", "dispatch"]}, "head": {"type": "object"}},
            "required": ["acc", "type", "head"]},
        "Create_sale_order": {"allOf": [{"$ref": _P + "CoCreateIn"}],
                              "properties": {"type": {"const": "sale_order"}, "head": {"properties": {"x": {}}}}},
        "Create_other": {"allOf": [{"$ref": _P + "CoCreateIn"}], "properties": {"type": {"enum": ["dispatch"]}}},
    }},
}
ENTRY = {"route": "vouchers/create", "access": "write", "summary": "新增单据"}


class DescribeDocsTest(unittest.TestCase):
    def test_docs_url_comes_from_external_docs(self) -> None:
        out = desc.describe_route(OPENAPI, ENTRY, True)
        self.assertEqual(out["docs_url"], "https://docs.example.com/guide/vouchers.html#op-vouchers-create")

    def test_variants_collapse_to_the_base_body_and_list_values(self) -> None:
        out = desc.describe_route(OPENAPI, ENTRY, True)
        self.assertEqual(out["variants"], {"property": "type", "values": ["dispatch", "sale_order"]})
        schema = out["request_schema"]
        self.assertEqual(sorted(schema["properties"]), ["head", "type"])
        self.assertNotIn("oneOf", schema)

    def test_plain_body_has_no_variants(self) -> None:
        plain = {"paths": {"/v1/co/health": {"get": {"description": "x"}}}}
        out = desc.describe_route(plain, {"route": "health", "access": "read", "summary": "s"}, False)
        self.assertNotIn("variants", out)
        self.assertNotIn("docs_url", out)


if __name__ == "__main__":
    unittest.main()
