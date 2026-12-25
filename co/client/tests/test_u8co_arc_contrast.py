"""发运方式、付款条件和对照表档案的客户端正文；账套清单 account_sets；meta/fields 的自定义项设置。只监听 127.0.0.1。"""

from __future__ import annotations

import json
import unittest

from co.client.tests.test_u8co_update_close_gen import SECRET, _argv, _Running, make_call
from co.client.tests import test_u8co_gl_arc as gl_arc
from co.client.u8co_arc_names import CONTRAST_ARCHIVES, DELETE_ARCHIVES, READ_ARCHIVES, UPDATE_ARCHIVES, WRITE_ARCHIVES
from co.client.u8co_cli import _parser
from co.client.u8co_client import U8CoClient
from co.client.u8co_gl_arc import ArcRecord
from co.client.u8co_lookup import FieldsTarget, fields_body


class ContrastArchiveTests(unittest.TestCase):
    _send = gl_arc.WireTests._send

    def test_operations_follow_what_u8_offers(self) -> None:
        offered = {
            name: tuple(name in kinds for kinds in (WRITE_ARCHIVES, UPDATE_ARCHIVES, DELETE_ARCHIVES))
            for name in CONTRAST_ARCHIVES
        }
        self.assertTrue(set(CONTRAST_ARCHIVES) <= set(READ_ARCHIVES))
        self.assertEqual(offered, {
            "shipping_choice": (True, True, True),
            "pay_condition": (True, True, True),
            "voucher_rd_style": (True, False, True),
            "inventory_position": (True, False, True),
            "warehouse_inventory": (False, False, False),
        })

    def test_pair_create_body(self) -> None:
        record = ArcRecord("inventory_position", "INV001:0101", {"iprior": 1})
        path, sent = self._send(lambda client: client.arc_create(gl_arc._call(), record))
        self.assertEqual(path, "/u8co/v1/archives/create")
        self.assertEqual((sent["archive"], sent["code"], sent["fields"]), ("inventory_position", "INV001:0101", {"iprior": 1}))

    def test_bad_codes_are_refused_locally(self) -> None:
        client = U8CoClient("http://127.0.0.1:1/u8co", SECRET, timeout=1)
        for archive, code in (("inventory_position", "INV001"), ("shipping_choice", "001"), ("pay_condition", "0001")):
            with self.subTest(archive), self.assertRaises(ValueError):
                client.arc_get(gl_arc._call(), archive, code)


class AccountSetTests(unittest.TestCase):
    def test_signed_post_with_the_account_list(self) -> None:
        with _Running() as bridge:
            U8CoClient(bridge.base_url, SECRET, timeout=5).account_sets(["801", "802"])
            self.assertEqual(bridge.capture["path"], "/u8co/v1/meta/accounts")
            self.assertEqual(json.loads(bridge.capture["body"]), {"accounts": ["801", "802"]})

    def test_account_list_is_checked(self) -> None:
        client = U8CoClient("http://127.0.0.1:1/u8co", SECRET, timeout=1)
        for bad in ([], ["80"], [801]):
            with self.subTest(bad=bad), self.assertRaises(ValueError):
                client.account_sets(bad)


class UserDefineFieldsTests(unittest.TestCase):
    def test_body_uses_the_wire_names(self) -> None:
        body = fields_body(make_call(), FieldsTarget(user_defines=True, define_class="单据头", values=True))
        self.assertEqual((body["user_defines"], body["class"], body["values"]), (True, "单据头", True))
        self.assertNotIn("define_class", body)

    def test_keys_belong_to_user_defines(self) -> None:
        bad = (
            FieldsTarget(user_defines=True, gl=True),
            FieldsTarget(gl=True, define_class="单据头"),
            FieldsTarget(gl=True, values=True),
            FieldsTarget(user_defines=True, op="create"),
        )
        for target in bad:
            with self.subTest(target=target), self.assertRaises(ValueError):
                fields_body(make_call(), target)

    def test_cli_options(self) -> None:
        parsed = _parser().parse_args(_argv("meta-fields", "--user-defines", "--class", "单据头", "--values"))
        self.assertEqual((parsed.user_defines, parsed.define_class, parsed.values), (True, "单据头", True))
