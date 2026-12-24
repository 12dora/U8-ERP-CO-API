"""timezone 配置：解析和缺省登录日期。"""

from __future__ import annotations

import datetime as dt
import json
import unittest
from pathlib import Path
from unittest import mock

from u8co_mcp import zone
from u8co_mcp.app import App
from u8co_mcp.config import ConfigError, parse_config

from tests.support import FakeSend, config_dict

_ZONES = json.loads(
    (Path(__file__).resolve().parents[2] / "co/client/tests/fixtures/zone_vectors.json").read_text(encoding="utf-8")
)


class _Frozen(dt.datetime):
    @classmethod
    def now(cls, tz=None):
        return dt.datetime(2026, 12, 31, 20, 0, tzinfo=dt.timezone.utc).astimezone(tz)


class ZoneTests(unittest.TestCase):
    def test_vectors(self):
        for case in _ZONES["valid"]:
            with self.subTest(case=case):
                where = zone.zone_of(case["zone"])
                noon = dt.datetime.fromisoformat(case["date"] + "T12:00:00").replace(tzinfo=where)
                self.assertEqual(noon.utcoffset(), dt.timedelta(minutes=case["minutes"]))
        for raw in _ZONES["invalid"]:
            with self.subTest(raw=raw), self.assertRaises(ValueError):
                zone.zone_of(raw)

    def test_config_key(self):
        self.assertIsNone(parse_config(config_dict()).timezone)
        self.assertIsNotNone(parse_config(config_dict(timezone="America/New_York")).timezone)
        for value in ("", "Asia/Example", 8):
            with self.subTest(value=value), self.assertRaises(ConfigError) as ctx:
                parse_config(config_dict(timezone=value))
            self.assertIn("timezone", str(ctx.exception))

    def test_app_today_uses_configured_zone(self):
        with mock.patch.object(zone, "datetime", _Frozen):
            for where, expected in (("+08:00", dt.date(2027, 1, 1)), ("-05:00", dt.date(2026, 12, 31))):
                app = App(parse_config(config_dict(timezone=where)), FakeSend())
                self.assertEqual(app.today(), expected)


if __name__ == "__main__":
    unittest.main()
