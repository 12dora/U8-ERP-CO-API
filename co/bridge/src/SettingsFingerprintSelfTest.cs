using System;
using System.Collections.Generic;
using System.Collections.Specialized;

namespace U8Co
{
    // --selftest 的 U8 设置指纹部分（AccConnStore、SettingsFingerprintParts、SettingsFingerprintRoute）。不连库、不建 COM。
    internal static class SettingsFingerprintSelfTest
    {
        public static void Run()
        {
            CheckPartsCatalog();
            CheckCodec();
            CheckFormatAndHash();
            CheckQueryParse();
            CheckBodiesAndPaging();
            CheckConnStore();
        }

        // 一个部分的定义：编号唯一、有标题、可按编号找回；结构类给排序与固定列，数据表给排序键与复制方式。
        static void CheckPartSpec(FingerprintPartSpec s, int i, HashSet<string> ids)
        {
            Expect("part id " + i, !string.IsNullOrEmpty(s.Id) && ids.Add(s.Id));
            Expect("part label " + s.Id, !string.IsNullOrEmpty(s.Label));
            Expect("part find " + s.Id, SettingsFingerprintParts.Find(s.Id) == s);
            if (s.Table.Length == 0)
            {
                Expect("schema sql " + s.Id, !string.IsNullOrEmpty(s.Sql) && s.Sql.IndexOf("ORDER BY", StringComparison.OrdinalIgnoreCase) > 0);
                Expect("schema cols " + s.Id, s.Columns != null && s.Columns.Length == 8 && !s.Copyable);
                Expect("schema quoted " + s.Id, !HasBareReserved(s.Sql));
                return;
            }
            Expect("table order " + s.Id, s.Order != null && s.Order.Length > 0);
            Expect("table copy mode " + s.Id, s.Copyable == (s.Replace.Length > 0));
            CheckTableSql(s);
        }

        static void CheckPartsCatalog()
        {
            FingerprintPartSpec[] specs = SettingsFingerprintParts.Specs();
            Expect("parts count", specs.Length == 12);
            HashSet<string> ids = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < specs.Length; i++)
            {
                CheckPartSpec(specs[i], i, ids);
            }
            Expect("part unknown", SettingsFingerprintParts.Find("no-such-part") == null);
            FingerprintPartSpec bank = SettingsFingerprintParts.Find("bank");
            Expect("part bank cols", bank.Columns.Length == 2 && !bank.Copyable && bank.Replace == "");
            Expect("part options key mode", SettingsFingerprintParts.Find("acc-options").Replace == SettingsFingerprintParts.ReplaceKey);
            Expect("part templates scope", SettingsFingerprintParts.Find("sales-voucher-templates").Scopes[0].Column == "VT_ID");
            FingerprintPartSpec defaults = SettingsFingerprintParts.Find("sales-voucher-defaults");
            Expect("part defaults scope", defaults.Copyable && defaults.Replace == SettingsFingerprintParts.ReplaceScope
                && defaults.Scopes[0].Column == "CardNumber");
            string[] actual = new string[] { "VT_ID", "cardnumber" };
            Expect("scope column resolved", SettingsFingerprintRead.CanonicalName(actual, "vt_id") == "VT_ID"
                && SettingsFingerprintRead.CanonicalName(actual, "CardNumber") == "cardnumber"
                && SettingsFingerprintRead.CanonicalName(actual, "missing") == "missing");
        }

        // 表分块生成的 SELECT 与 WHERE 必须给每个标识符加方括号；保留字列（checkpoint 等）不能裸写。
        static void CheckTableSql(FingerprintPartSpec s)
        {
            string[] cols = new string[] { "checkpoint", "key", "plain" };
            string sql = SettingsFingerprintCodec.SelectSql(s, cols, new string[] { "autoid" });
            Expect("select quoted " + s.Id, !HasBareReserved(sql)
                && sql.IndexOf("[checkpoint], [key], [plain]", StringComparison.Ordinal) > 0
                && sql.IndexOf("FROM [" + s.Table + "]", StringComparison.Ordinal) > 0
                && sql.IndexOf("ORDER BY", StringComparison.Ordinal) > 0);
            string where = SettingsFingerprintCodec.WhereOf(s);
            Expect("where quoted " + s.Id, !HasBareReserved(where) && (s.Scopes == null && s.Where == null ? where.Length == 0 : where.IndexOf('[') >= 0));
        }

        static void CheckCodec()
        {
            Expect("q plain", SettingsFingerprintCodec.Q("checkpoint") == "[checkpoint]");
            Expect("q bracket", SettingsFingerprintCodec.Q("a]b") == "[a]]b]");
            Expect("in list", SettingsFingerprintCodec.InList(new string[] { "01", "o'k" }) == "N'01',N'o''k'");
            Expect("bare reserved caught", HasBareReserved("SELECT checkpoint FROM t") && !HasBareReserved("SELECT [checkpoint] FROM t WHERE x=N'key'"));
            Expect("reason missing", SettingsFingerprintCodec.ReasonOf(208) == "表、视图或列不存在");
            Expect("reason denied", SettingsFingerprintCodec.ReasonOf(229) == "没有读取权限");
            Expect("reason timeout", SettingsFingerprintCodec.ReasonOf(-2) == "读取超时");
            Expect("reason other", SettingsFingerprintCodec.ReasonOf(102) == "读取失败");
            Expect("type copy", SettingsFingerprintCodec.CopyableType("nvarchar") && SettingsFingerprintCodec.CopyableType("bit")
                && !SettingsFingerprintCodec.CopyableType("varbinary") && !SettingsFingerprintCodec.CopyableType("xml")
                && !SettingsFingerprintCodec.CopyableType(null));
        }

        static void CheckFormatAndHash()
        {
            Expect("fmt null", SettingsFingerprintCodec.FormatCell(null) == null);
            Expect("fmt dbnull", SettingsFingerprintCodec.FormatCell(DBNull.Value) == null);
            Expect("fmt bool true", SettingsFingerprintCodec.FormatCell(true) == "1");
            Expect("fmt bool false", SettingsFingerprintCodec.FormatCell(false) == "0");
            Expect("fmt date", SettingsFingerprintCodec.FormatCell(new DateTime(2026, 3, 5)) == "2026-03-05T00:00:00");
            Expect("fmt datetime", SettingsFingerprintCodec.FormatCell(new DateTime(2026, 3, 5, 9, 8, 7)) == "2026-03-05T09:08:07");
            Expect("fmt datetime ms", SettingsFingerprintCodec.FormatCell(new DateTime(2026, 3, 5, 9, 8, 7, 120)) == "2026-03-05T09:08:07.120");
            Expect("fmt decimal keeps scale", SettingsFingerprintCodec.FormatCell(12.3400m) == "12.3400");
            Expect("fmt double round trip", SettingsFingerprintCodec.FormatCell(0.1 + 0.2) == "0.30000000000000004");
            Expect("fmt bytes", SettingsFingerprintCodec.FormatCell(new byte[] { 1, 171 }) == "0x01AB");
            Expect("fmt string", SettingsFingerprintCodec.FormatCell("abc") == "abc");

            string[] cols = new string[] { "a", "b" };
            List<string[]> rowsNull = new List<string[]> { new string[] { "1", null } };
            List<string[]> rowsEmpty = new List<string[]> { new string[] { "1", "" } };
            List<string[]> rowsSwap = new List<string[]> { new string[] { "2", "x" }, new string[] { "1", null } };
            List<string[]> rowsOrd = new List<string[]> { new string[] { "1", null }, new string[] { "2", "x" } };
            string hNull = SettingsFingerprintCodec.ComputeHash(cols, rowsNull);
            string hEmpty = SettingsFingerprintCodec.ComputeHash(cols, rowsEmpty);
            string hOrd = SettingsFingerprintCodec.ComputeHash(cols, rowsOrd);
            string hSwap = SettingsFingerprintCodec.ComputeHash(cols, rowsSwap);
            Expect("hash hex len", hNull.Length == 64);
            Expect("hash null vs empty", hNull != hEmpty);
            Expect("hash row order", hOrd != hSwap);
            Expect("hash deterministic", hNull == SettingsFingerprintCodec.ComputeHash(cols, rowsNull));
        }

        // 去掉方括号标识符和字符串字面量后，是否还有裸写的保留字（只列本指纹 SQL 可能碰到的）。
        static bool HasBareReserved(string sql)
        {
            string[] reserved = new string[] { "checkpoint", "key", "user", "public", "precision", "plan", "file", "option", "schema", "index", "identity", "percent" };
            System.Text.StringBuilder bare = new System.Text.StringBuilder();
            char close = '\0';
            for (int i = 0; i < sql.Length; i++)
            {
                char c = sql[i];
                if (close != '\0')
                {
                    close = c == close ? '\0' : close;
                    continue;
                }
                if (c == '[')
                {
                    close = ']';
                }
                else if (c == '\'')
                {
                    close = '\'';
                }
                else
                {
                    bare.Append(c);
                }
            }
            string[] words = bare.ToString().Split(new char[] { ' ', ',', '(', ')', '.', '=' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < words.Length; i++)
            {
                if (Array.IndexOf(reserved, words[i].ToLowerInvariant()) >= 0)
                {
                    return true;
                }
            }
            return false;
        }

        static void CheckQueryParse()
        {
            NameValueCollection qs = new NameValueCollection();
            qs["acc"] = "801";
            FingerprintQuery q = SettingsFingerprintRoute.ParseQuery(qs);
            Expect("qs acc", q.Acc == "801" && !q.Detail && q.Part == "" && q.Offset == 0 && q.Limit == 500);

            NameValueCollection dq = new NameValueCollection();
            dq["acc"] = "802";
            dq["detail"] = "1";
            dq["part"] = "bank";
            dq["offset"] = "10";
            dq["limit"] = "25";
            FingerprintQuery d = SettingsFingerprintRoute.ParseQuery(dq);
            Expect("qs detail", d.Acc == "802" && d.Detail && d.Part == "bank" && d.Offset == 10 && d.Limit == 25);

            ExpectBadQuery(Qs("acc", "80"), "short acc");
            ExpectBadQuery(Qs("acc", "801", "detail", "1"), "missing part");
            ExpectBadQuery(Qs("acc", "801", "detail", "1", "part", "bad"), "bad part");
            ExpectBadQuery(Qs("acc", "801", "part", "bank"), "part without detail");
            ExpectBadQuery(Qs("acc", "801", "offset", "1"), "offset without detail");
            ExpectBadQuery(Qs("acc", "801", "limit", "10"), "limit without detail");
            ExpectBadQuery(Qs("acc", "801", "detail", "1", "part", "bank", "limit", "0"), "zero limit");
            ExpectBadQuery(Qs("acc", "801", "detail", "1", "part", "bank", "limit", "1001"), "huge limit");
            ExpectBadQuery(Qs("acc", "801", "extra", "1"), "unknown param");
        }

        static FingerprintPartData SampleData()
        {
            FingerprintPartData data = new FingerprintPartData();
            data.Id = "aa-agreement";
            data.Label = "收付款协议";
            data.Table = "AA_Agreement";
            data.Columns = new string[] { "cCode", "cName", "ufts_free" };
            data.Key = new string[] { "cCode" };
            data.Identity = "";
            data.Replace = SettingsFingerprintParts.ReplaceTable;
            data.Copyable = true;
            data.Rows = new List<string[]>
            {
                new string[] { "A01", "N1", "1" },
                new string[] { "A02", "N2", "0" },
                new string[] { "A03", "N3", null }
            };
            data.Hash = SettingsFingerprintCodec.ComputeHash(data.Columns, data.Rows);
            return data;
        }

        static void CheckBodiesAndPaging()
        {
            CheckSummaryBody();
            FingerprintPartData data = SampleData();
            Dictionary<string, object> page1 = SettingsFingerprintRoute.DetailBody("801", data, 0, 2);
            List<object> r1 = page1["rows"] as List<object>;
            Expect("detail page1", (bool)page1["has_more"] && (int)page1["total"] == 3 && r1.Count == 2);
            Dictionary<string, object> page2 = SettingsFingerprintRoute.DetailBody("801", data, 2, 2);
            List<object> r2 = page2["rows"] as List<object>;
            Expect("detail page2", !(bool)page2["has_more"] && r2.Count == 1);
            List<object> row2 = r2[0] as List<object>;
            Expect("detail row is array", row2 != null && (string)row2[0] == "A03" && row2[2] == null);
            CheckDetailShape(page1);
        }

        static void CheckSummaryBody()
        {
            FingerprintPartData data = SampleData();
            FingerprintPartData broken = new FingerprintPartData();
            broken.Id = "bank";
            broken.Label = "本单位开户银行";
            broken.Error = "没有读取权限";

            Dictionary<string, object> sum = SettingsFingerprintRoute.SummaryBody("801", new List<FingerprintPartData> { data, broken });
            List<object> parts = sum["parts"] as List<object>;
            Expect("summary parts", (bool)sum["ok"] && (string)sum["acc"] == "801" && parts != null && parts.Count == 2);
            Dictionary<string, object> p0 = parts[0] as Dictionary<string, object>;
            Expect("summary item", (string)p0["part"] == "aa-agreement" && (int)p0["items"] == 3 && (string)p0["hash"] == data.Hash);
            Dictionary<string, object> p1 = parts[1] as Dictionary<string, object>;
            Expect("summary error item", (string)p1["error"] == "没有读取权限" && !p1.ContainsKey("hash") && !p1.ContainsKey("items"));
        }

        // 明细响应的键集合是设置监视脚本消费的唯一契约（co/client/tests/fixtures/settings_fingerprint_detail.json 镜像同一份）。
        static void CheckDetailShape(Dictionary<string, object> body)
        {
            string[] keys = new string[]
            {
                "ok", "acc", "part", "label", "hash", "items", "table", "db", "copyable", "replace", "columns", "key",
                "identity", "scope", "rows", "offset", "limit", "total", "has_more"
            };
            Expect("detail key count", body.Count == keys.Length);
            for (int i = 0; i < keys.Length; i++)
            {
                Expect("detail key " + keys[i], body.ContainsKey(keys[i]));
            }
            Expect("detail db", (string)body["db"] == "data" && (string)body["table"] == "AA_Agreement");
            Expect("detail replace", (string)body["replace"] == "table" && (bool)body["copyable"]);
            List<string> key = body["key"] as List<string>;
            Expect("detail key list", key != null && key.Count == 1 && key[0] == "cCode");

            FingerprintPartData scoped = SampleData();
            FingerprintScopeValue sv = new FingerprintScopeValue();
            sv.Column = "cardnumber";
            sv.Values.Add("01");
            scoped.Scopes.Add(sv);
            List<object> scope = SettingsFingerprintRoute.DetailBody("801", scoped, 0, 10)["scope"] as List<object>;
            Dictionary<string, object> s0 = scope[0] as Dictionary<string, object>;
            Expect("detail scope", scope.Count == 1 && (string)s0["column"] == "cardnumber" && ((List<object>)s0["values"]).Count == 1);
        }

        static void CheckConnStore()
        {
            AccConnStore.Clear();
            try
            {
                string seed = "Provider=SQLOLEDB;Data Source=u8.example;Initial Catalog=UFDATA_801_2026;User ID=u8;Password=p";
                string swapped = AccConnStore.WithDatabase(seed, "UFDATA_802_2026");
                Expect("with db", swapped.IndexOf("UFDATA_802_2026", StringComparison.OrdinalIgnoreCase) > 0
                    && swapped.IndexOf("UFDATA_801_2026", StringComparison.OrdinalIgnoreCase) < 0);
                AccConnStore.Note("801", seed);
                Expect("cached acc", AccConnStore.Cached("801") == seed && AccConnStore.Cached("802") == null);

                BridgeConfig cfg = new BridgeConfig();
                cfg.U8Server = "u8.example";
                cfg.SqlUser = "reader";
                cfg.SqlPassword = "pw";
                string fb = AccConnStore.SqlFallbackSeed(cfg);
                Expect("fallback seed", fb != null && fb.IndexOf("Initial Catalog=UFSystem", StringComparison.OrdinalIgnoreCase) > 0);

                List<string> seeds = AccConnStore.Seeds(fb, seed, seed);
                Expect("seed order", seeds.Count == 2 && seeds[0] == fb && seeds[1] == seed);
                Expect("seed empty", AccConnStore.Seeds(null, "", null).Count == 0);
                DateTime now = new DateTime(2026, 1, 1, 12, 0, 0);
                Expect("db ttl fresh", AccConnStore.DbFresh(now.AddSeconds(-10), now, 300));
                Expect("db ttl stale", !AccConnStore.DbFresh(now.AddSeconds(-301), now, 300));
                Expect("db ttl clock back", !AccConnStore.DbFresh(now.AddSeconds(5), now, 300));
            }
            finally
            {
                AccConnStore.Clear();
            }
        }

        static NameValueCollection Qs(params string[] kv)
        {
            NameValueCollection qs = new NameValueCollection();
            for (int i = 0; i + 1 < kv.Length; i += 2)
            {
                qs[kv[i]] = kv[i + 1];
            }
            return qs;
        }

        static void ExpectBadQuery(NameValueCollection qs, string name)
        {
            try
            {
                SettingsFingerprintRoute.ParseQuery(qs);
            }
            catch (BridgeException ex)
            {
                if (ex.Status == 400)
                {
                    return;
                }
            }
            throw new InvalidOperationException("settings_fingerprint " + name);
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException("settings_fingerprint " + name);
            }
        }
    }
}
