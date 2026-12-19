using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // --selftest 的关联销售订单版本守卫部分（VoucherSoDefinesRelated）：related_versions 请求解析与边界拒绝
    // （仅 all_or_nothing、1..50 项、规范正 32 位十进制 ID 且不含目标 ID、1..20 位无符号十进制 ufts、错误不泄露原值）、
    // 升序加锁顺序（含目标）、逐张 Permit（先于版本核对）、缺失与不符均 409 cascade_changed（预演与正式一致且早于目标快照）。
    // 不连库。由 VoucherSoDefinesCascadeSelfTest.Run 调用。
    internal static class VoucherSoDefinesRelatedSelfTest
    {
        const string HexA = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

        public static void Run()
        {
            CheckParseOk();
            CheckBounds();
            CheckParseRejectsModeAndShape();
            CheckParseRejectsKeys();
            CheckParseRejectsValues();
            CheckLockOrderAndOk();
            CheckVerifyErrors();
            CheckDryRunAndSnapshotOrder();
        }

        static void CheckParseOk()
        {
            Dictionary<string, object> omitted = RelBody(true, "all_or_nothing", null);
            omitted.Remove(VoucherSoDefines.RelatedVersionsKey);
            Expect("omit null", VoucherSoDefines.Parse(omitted).RelatedVersions == null);
            Dictionary<string, object> rel = Map("2147483647", "18446744073709551615", "1", "0", "8", "100");
            Dictionary<string, object> body = RelBody(true, "all_or_nothing", rel);
            body[VoucherSoDefines.CascadeSnapshotKey] = HexA;
            SoDefinesAsk ask = VoucherSoDefines.Parse(body);
            Expect("parse ok count", ask.RelatedVersions != null && ask.RelatedVersions.Count == 3);
            Eq("parse ok 1", ask.RelatedVersions[1], "0");
            Eq("parse ok 8", ask.RelatedVersions[8], "100");
            Eq("parse ok max", ask.RelatedVersions[2147483647], "18446744073709551615");
            Eq("parse with snapshot", ask.CascadeSnapshot, HexA);
            Dictionary<string, object> max50 = Many(VoucherSoDefinesRelated.MaxCount);
            Eq("parse max 50", VoucherSoDefines.Parse(RelBody(true, "all_or_nothing", max50)).RelatedVersions.Count, 50);
        }

        static void CheckBounds()
        {
            int id;
            Expect("id min", VoucherSoDefinesRelated.TryParseCanonicalId("1", out id) && id == 1);
            Expect("id max", VoucherSoDefinesRelated.TryParseCanonicalId("2147483647", out id) && id == int.MaxValue);
            Expect("id overflow", !VoucherSoDefinesRelated.TryParseCanonicalId("2147483648", out id));
            Expect("id zero", !VoucherSoDefinesRelated.TryParseCanonicalId("0", out id));
            Expect("ufts min", VoucherSoDefinesRelated.IsValidUfts("0"));
            Expect("ufts max", VoucherSoDefinesRelated.IsValidUfts("12345678901234567890"));
            Expect("ufts empty", !VoucherSoDefinesRelated.IsValidUfts(""));
            Expect("ufts over", !VoucherSoDefinesRelated.IsValidUfts("123456789012345678901"));
        }

        static void CheckParseRejectsModeAndShape()
        {
            Dictionary<string, object> valid = Map("8", "100");
            Dictionary<string, object> noCascade = RelBody(false, null, valid);
            noCascade.Remove(VoucherSoDefines.CascadeModeKey);
            Bad("cascade false", noCascade, VoucherSoDefines.RelatedVersionsKey, null);
            Dictionary<string, object> omitCascade = RelBody(false, null, valid);
            omitCascade.Remove(VoucherSoDefines.CascadeKey);
            omitCascade.Remove(VoucherSoDefines.CascadeModeKey);
            Bad("cascade omit", omitCascade, VoucherSoDefines.RelatedVersionsKey, null);
            Dictionary<string, object> defaultBest = RelBody(true, null, valid);
            defaultBest.Remove(VoucherSoDefines.CascadeModeKey);
            Bad("mode omit", defaultBest, VoucherSoDefines.RelatedVersionsKey, null);
            Bad("mode best", RelBody(true, "best_effort", valid), VoucherSoDefines.RelatedVersionsKey, null);
            Bad("rel null", RelBody(true, "all_or_nothing", null), VoucherSoDefines.RelatedVersionsKey, null);
            Bad("rel empty", RelBody(true, "all_or_nothing", new Dictionary<string, object>()), VoucherSoDefines.RelatedVersionsKey, null);
            Bad("rel list", RelBody(true, "all_or_nothing", new ArrayList()), VoucherSoDefines.RelatedVersionsKey, null);
            Bad("rel string", RelBody(true, "all_or_nothing", "8"), VoucherSoDefines.RelatedVersionsKey, null);
            Bad("rel int", RelBody(true, "all_or_nothing", 8), VoucherSoDefines.RelatedVersionsKey, null);
            Bad("rel bool", RelBody(true, "all_or_nothing", true), VoucherSoDefines.RelatedVersionsKey, null);
            Bad("rel over 50", RelBody(true, "all_or_nothing", Many(VoucherSoDefinesRelated.MaxCount + 1)),
                VoucherSoDefines.RelatedVersionsKey, null);
        }

        static void CheckParseRejectsKeys()
        {
            string[] badKeys = new string[]
            {
                "", "0", "01", "007", "-1", "+1", " 8", "8 ", "8\n", "secret_key_xyz", "2147483648", "99999999999", "\uff18"
            };
            for (int i = 0; i < badKeys.Length; i++)
            {
                string leak = badKeys[i] == "secret_key_xyz" ? badKeys[i] : null;
                Bad("bad key " + i.ToString(CultureInfo.InvariantCulture),
                    RelBody(true, "all_or_nothing", Map(badKeys[i], "100")), VoucherSoDefines.RelatedVersionsKey, leak);
            }
            Bad("target id int", RelBody(true, "all_or_nothing", Map("7", "100")), "related_versions.7", "100");
            Dictionary<string, object> longTarget = RelBody(true, "all_or_nothing", Map("7", "999999"));
            longTarget["id"] = 7L;
            Bad("target id long", longTarget, "related_versions.7", "999999");
        }

        static void CheckParseRejectsValues()
        {
            object[] badValues = new object[]
            {
                null, 100, 100L, true, "", " ", " 100", "100 ", "100\n", "-1", "+1", "12a", "12.3",
                "secret_ufts_val", "123456789012345678901", "\uff11", new Dictionary<string, object>(), new ArrayList()
            };
            for (int i = 0; i < badValues.Length; i++)
            {
                string leak = (badValues[i] as string) == "secret_ufts_val" ? "secret_ufts_val" : null;
                Bad("bad val " + i.ToString(CultureInfo.InvariantCulture),
                    RelBody(true, "all_or_nothing", Map("8", badValues[i])), "related_versions.8", leak);
            }
        }

        static void CheckLockOrderAndOk()
        {
            SoDefinesAsk ask = RelAsk(10, Map("15", "200", "3", "100", "7", "300"));
            List<int> order = VoucherSoDefinesRelated.LockOrder(ask.Id, ask.RelatedVersions);
            Eq("lock order", JoinInts(order), "3,7,10,15");
            List<int> readOrder = new List<int>();
            List<string> permitted = new List<string>();
            Dictionary<int, Dictionary<string, object>> db = FakeDb();
            Dictionary<string, object> target = VoucherSoDefinesRelated.LockAndVerify(
                ask,
                delegate(int id)
                {
                    readOrder.Add(id);
                    Dictionary<string, object> row;
                    return db.TryGetValue(id, out row) ? row : null;
                },
                delegate(Dictionary<string, object> row) { permitted.Add(GlSql.Col(row, "code")); });
            Eq("read order ascending", JoinInts(readOrder), "3,7,10,15");
            Eq("permit all rows", string.Join(",", permitted.ToArray()), "SO-10,SO-3,SO-7,SO-15");
            Eq("returned target", GlSql.Col(target, "code"), "SO-10");
            Eq("related unmodified", GlSql.Col(db[3], "cdefine1") + "|" + GlSql.Col(db[15], "cdefine1"), "旧3|旧15");
            string headSql = VoucherSoDefinesSql.HeadSql(ask.Keys, null);
            Expect("head sql locks and perm cols", headSql.Contains("WITH (UPDLOCK, ROWLOCK) WHERE ID=?")
                && headSql.Contains("CONVERT(varchar(20), CONVERT(bigint, ufts)) AS ts")
                && headSql.Contains("cCusCode") && headSql.Contains("cSTCode"));
        }

        static void CheckVerifyErrors()
        {
            CheckTargetMissingAndPermit();
            CheckRelatedPermitBeforeVersion();
            CheckMissingAndMismatched();
        }

        static void CheckTargetMissingAndPermit()
        {
            SoDefinesAsk ask = RelAsk(10, Map("3", "100"));
            Dictionary<int, Dictionary<string, object>> db = FakeDb();
            db.Remove(10);
            ExpectErr("target missing", 404, "not_found", delegate
            {
                VoucherSoDefinesRelated.LockAndVerify(ask, ReadOf(db), delegate(Dictionary<string, object> r) { });
            });
            db = FakeDb();
            ExpectErr("target permit denied", 403, "no_permission", delegate
            {
                VoucherSoDefinesRelated.LockAndVerify(ask, ReadOf(db), delegate(Dictionary<string, object> r)
                {
                    if (GlSql.Col(r, "code") == "SO-10")
                    {
                        throw new BridgeException(403, "no_permission", PermCheck.DeniedRow);
                    }
                });
            });
        }

        // 关联订单权限检查早于缺失 / 版本不符，避免无权限用户探测其它订单的 ufts 或存在性。
        static void CheckRelatedPermitBeforeVersion()
        {
            SoDefinesAsk ask = RelAsk(10, Map("3", "999", "15", "200"));
            Dictionary<int, Dictionary<string, object>> db = FakeDb();
            db.Remove(3);
            ExpectErr("related permit before missing", 403, "no_permission", delegate
            {
                VoucherSoDefinesRelated.LockAndVerify(ask, ReadOf(db), delegate(Dictionary<string, object> r)
                {
                    if (GlSql.Col(r, "code") == "SO-15")
                    {
                        throw new BridgeException(403, "no_permission", PermCheck.DeniedRow);
                    }
                });
            });
            db = FakeDb();
            ExpectErr("related permit before mismatch", 403, "no_permission", delegate
            {
                VoucherSoDefinesRelated.LockAndVerify(ask, ReadOf(db), delegate(Dictionary<string, object> r)
                {
                    if (GlSql.Col(r, "code") == "SO-3")
                    {
                        throw new BridgeException(403, "no_permission", PermCheck.DeniedRow);
                    }
                });
            });
        }

        static void CheckMissingAndMismatched()
        {
            SoDefinesAsk missingAsk = RelAsk(10, Map("3", "100", "99", "500"));
            ExpectRelatedChanged("missing related", missingAsk, FakeDb(), new string[] { "99", "500", "SO-3" });
            SoDefinesAsk mismatchAsk = RelAsk(10, Map("3", "101", "15", "200"));
            ExpectRelatedChanged("mismatched ufts", mismatchAsk, FakeDb(), new string[] { "100", "101", "SO-3", "旧3" });
            SoDefinesAsk leadingZeroAsk = RelAsk(10, Map("3", "0100"));
            ExpectRelatedChanged("leading zero ufts mismatch", leadingZeroAsk, FakeDb(), new string[] { "0100", "100" });
            Dictionary<int, Dictionary<string, object>> emptyTs = FakeDb();
            emptyTs[3]["ts"] = "";
            ExpectRelatedChanged("empty db ts", RelAsk(10, Map("3", "100")), emptyTs, new string[] { "100", "SO-3" });
        }

        // dry_run 与正式同返 409 cascade_changed，且关联版本核对早于目标 cascade_snapshot 检查。
        static void CheckDryRunAndSnapshotOrder()
        {
            SoDefinesAsk ask = RelAsk(10, Map("3", "999"));
            ask.CascadeSnapshot = HexA;
            Dictionary<int, Dictionary<string, object>> db = FakeDb();
            bool snapshotReached = false;
            DryRun.Begin(null);
            try
            {
                ExpectRelatedChanged("dry_run related changed", ask, db, new string[] { "999", "100" });
            }
            finally
            {
                DryRun.End();
            }
            try
            {
                Dictionary<string, object> head = VoucherSoDefinesRelated.LockAndVerify(ask, ReadOf(db),
                    delegate(Dictionary<string, object> r) { });
                snapshotReached = true;
                VoucherSoDefinesSnapshot.VerifyAllOrNothing(ask, VoucherSoDefinesSql.Snap(head, ask.Keys), new List<SoDownDoc>());
            }
            catch (BridgeException ex)
            {
                Expect("before target snapshot", !snapshotReached && ex.Status == 409
                    && ex.Code == VoucherSoDefinesSnapshot.ChangedCode && ex.Detail == null);
                return;
            }
            throw new InvalidOperationException("so_defines related snapshot order not refused");
        }

        static Dictionary<int, Dictionary<string, object>> FakeDb()
        {
            Dictionary<int, Dictionary<string, object>> db = new Dictionary<int, Dictionary<string, object>>();
            db[3] = Row("SO-3", "100", "旧3");
            db[7] = Row("SO-7", "300", "旧7");
            db[10] = Row("SO-10", "400", "");
            db[15] = Row("SO-15", "200", "旧15");
            return db;
        }

        static Dictionary<string, object> Row(string code, string ts, string cdef1)
        {
            Dictionary<string, object> row = new Dictionary<string, object>();
            row["code"] = code;
            row["ts"] = ts;
            row["cdefine1"] = cdef1;
            row["locker"] = "";
            row["cCusCode"] = "C900001";
            row["cDepCode"] = "D901";
            row["cPersonCode"] = "P900001";
            row["cSTCode"] = "01";
            return row;
        }

        static Func<int, Dictionary<string, object>> ReadOf(Dictionary<int, Dictionary<string, object>> db)
        {
            return delegate(int id)
            {
                Dictionary<string, object> row;
                return db.TryGetValue(id, out row) ? row : null;
            };
        }

        static void ExpectRelatedChanged(string name, SoDefinesAsk ask, Dictionary<int, Dictionary<string, object>> db,
            string[] forbidden)
        {
            try
            {
                VoucherSoDefinesRelated.LockAndVerify(ask, ReadOf(db), delegate(Dictionary<string, object> r) { });
            }
            catch (BridgeException ex)
            {
                Expect(name + " status/code", ex.Status == 409 && ex.Code == VoucherSoDefinesSnapshot.ChangedCode
                    && ex.Detail == null);
                for (int i = 0; i < forbidden.Length; i++)
                {
                    Expect(name + " no leak " + forbidden[i], ex.Message.IndexOf(forbidden[i], StringComparison.Ordinal) < 0);
                }
                return;
            }
            throw new InvalidOperationException("so_defines related " + name + " not refused");
        }

        static void ExpectErr(string name, int status, string code, Action act)
        {
            try
            {
                act();
            }
            catch (BridgeException ex)
            {
                Expect(name, ex.Status == status && ex.Code == code);
                return;
            }
            throw new InvalidOperationException("so_defines related " + name + " not refused");
        }

        static SoDefinesAsk RelAsk(int targetId, Dictionary<string, object> rel)
        {
            Dictionary<string, object> body = RelBody(true, "all_or_nothing", rel);
            body["id"] = targetId;
            SoDefinesAsk ask = VoucherSoDefines.Parse(body, targetId);
            ask.Id = targetId;
            return ask;
        }

        static Dictionary<string, object> RelBody(bool cascade, object mode, object related)
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["type"] = "sale_order";
            body["id"] = 7;
            body[VoucherSoDefines.FieldsKey] = Map("cdefine1", "文本A");
            body[VoucherSoDefines.ExpectKey] = Map("cdefine1", "");
            body[VoucherSoDefines.CascadeKey] = cascade;
            body[VoucherSoDefines.CascadeModeKey] = mode;
            body[VoucherSoDefines.RelatedVersionsKey] = related;
            return body;
        }

        static Dictionary<string, object> Many(int count)
        {
            Dictionary<string, object> map = new Dictionary<string, object>();
            for (int i = 0; i < count; i++)
            {
                map[(100 + i).ToString(CultureInfo.InvariantCulture)] = (1000 + i).ToString(CultureInfo.InvariantCulture);
            }
            return map;
        }

        static Dictionary<string, object> Map(params object[] pairs)
        {
            return VoucherHeadFixSelfTest.Map(pairs);
        }

        static string JoinInts(List<int> list)
        {
            string[] parts = new string[list.Count];
            for (int i = 0; i < list.Count; i++)
            {
                parts[i] = list[i].ToString(CultureInfo.InvariantCulture);
            }
            return string.Join(",", parts);
        }

        static void Bad(string name, Dictionary<string, object> body, string field, string noLeak)
        {
            try
            {
                VoucherSoDefines.Parse(body);
            }
            catch (BridgeException ex)
            {
                bool leakFree = noLeak == null || ex.Message.IndexOf(noLeak, StringComparison.Ordinal) < 0;
                Expect(name + " (" + ex.Field + ")", ex.Status == 400 && ex.Code == "bad_request"
                    && ex.Field == field && leakFree);
                return;
            }
            throw new InvalidOperationException("so_defines related " + name + " not refused");
        }

        static void Eq(string name, object got, object want)
        {
            Expect(name + " (" + got + " != " + want + ")", object.Equals(got, want));
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException("so_defines related " + name);
            }
        }
    }
}
