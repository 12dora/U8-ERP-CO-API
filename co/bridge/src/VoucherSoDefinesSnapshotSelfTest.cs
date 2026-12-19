using System;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest 的 all_or_nothing 乐观并发守卫部分（VoucherSoDefinesSnapshot）：cascade_snapshot 请求解析与拒绝、
    // 规范序列化与 SHA-256 摘要（确定性、与下游输入顺序无关、有 ufts 时与请求列无关、缺 ufts 时含原值且区分 null 与空串、
    // 特殊字符转义、空下游集合）、VerifyAllOrNothing 与 409 cascade_changed 优先于后续检查、best_effort 不附带摘要。不连库。
    // 由 VoucherSoDefinesCascadeSelfTest.Run 调用。
    internal static class VoucherSoDefinesSnapshotSelfTest
    {
        const string HexA = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
        const string HexB = "fedcba9876543210fedcba9876543210fedcba9876543210fedcba9876543210";

        public static void Run()
        {
            CheckParse();
            CheckParseRejects();
            CheckDigestDeterminism();
            CheckDigestKeyIndependence();
            CheckDigestAbsentUfts();
            CheckDigestChanges();
            CheckVerifyAndAttach();
        }

        static void CheckParse()
        {
            SoDefinesAsk ok = VoucherSoDefines.Parse(SnapBody(true, "all_or_nothing", HexA));
            Expect("snap parse ok", ok.AllOrNothing && ok.CascadeSnapshot == HexA);
            Dictionary<string, object> omit = SnapBody(true, "all_or_nothing", HexA);
            omit.Remove(VoucherSoDefines.CascadeSnapshotKey);
            Expect("snap parse omit", VoucherSoDefines.Parse(omit).CascadeSnapshot == null);
            Expect("hex valid", VoucherSoDefinesSnapshot.IsValidHex(HexA) && VoucherSoDefinesSnapshot.IsValidHex(HexB));
            Expect("hex invalid", !VoucherSoDefinesSnapshot.IsValidHex(null)
                && !VoucherSoDefinesSnapshot.IsValidHex(HexA.ToUpperInvariant())
                && !VoucherSoDefinesSnapshot.IsValidHex(HexA.Substring(0, 63))
                && !VoucherSoDefinesSnapshot.IsValidHex(HexA + "0")
                && !VoucherSoDefinesSnapshot.IsValidHex(HexA + "\n"));
        }

        static void CheckParseRejects()
        {
            Dictionary<string, object> noCascade = SnapBody(false, null, HexA);
            noCascade.Remove(VoucherSoDefines.CascadeModeKey);
            BadSnap("snap cascade false", noCascade);
            Dictionary<string, object> omitCascade = SnapBody(false, null, HexA);
            omitCascade.Remove(VoucherSoDefines.CascadeKey);
            omitCascade.Remove(VoucherSoDefines.CascadeModeKey);
            BadSnap("snap omit cascade", omitCascade);
            Dictionary<string, object> defaultBest = SnapBody(true, null, HexA);
            defaultBest.Remove(VoucherSoDefines.CascadeModeKey);
            BadSnap("snap default best", defaultBest);
            BadSnap("snap explicit best", SnapBody(true, "best_effort", HexA));
            BadSnap("snap null", SnapBody(true, "all_or_nothing", null));
            BadSnap("snap empty", SnapBody(true, "all_or_nothing", ""));
            BadSnap("snap short", SnapBody(true, "all_or_nothing", HexA.Substring(0, 63)));
            BadSnap("snap long", SnapBody(true, "all_or_nothing", HexA + "a"));
            BadSnap("snap upper", SnapBody(true, "all_or_nothing", HexA.ToUpperInvariant()));
            BadSnap("snap non-hex", SnapBody(true, "all_or_nothing", "g" + HexA.Substring(1)));
            BadSnap("snap newline", SnapBody(true, "all_or_nothing", HexA + "\n"));
            BadSnap("snap space", SnapBody(true, "all_or_nothing", " " + HexA));
            BadSnap("snap int", SnapBody(true, "all_or_nothing", 123));
            BadSnap("snap bool", SnapBody(true, "all_or_nothing", true));
        }

        // 确定性、64 位小写十六进制、不依赖下游输入顺序且不修改调用方列表。
        static void CheckDigestDeterminism()
        {
            SoDefinesAsk ask = AllAsk2("文本A", "DEMO-001");
            SoDefinesSnap snap = VoucherSoDefinesSelfTest.Snap(null, "文本B");
            SoDownDoc dl = Doc(0, 11, "FH0001", "200", null, "文本B");
            SoDownDoc rd = Doc(1, 31, "CK0001", "300", null, "文本B");
            SoDownDoc sb = Doc(2, 21, "FP0001", "400", null, "文本B");
            List<SoDownDoc> order1 = new List<SoDownDoc>(new SoDownDoc[] { dl, rd, sb });
            List<SoDownDoc> order2 = new List<SoDownDoc>(new SoDownDoc[] { sb, dl, rd });
            string d1 = VoucherSoDefinesSnapshot.Compute(ask, snap, order1);
            string d2 = VoucherSoDefinesSnapshot.Compute(ask, snap, order2);
            Expect("digest hex", VoucherSoDefinesSnapshot.IsValidHex(d1));
            Expect("digest order independent", d1 == d2);
            Expect("input order preserved", order2[0].Id == 21 && order2[1].Id == 11 && order2[2].Id == 31);
            string emptyDigest = VoucherSoDefinesSnapshot.Compute(ask, snap, new List<SoDownDoc>());
            Expect("empty docs hex", VoucherSoDefinesSnapshot.IsValidHex(emptyDigest) && emptyDigest != d1);
        }

        // 订单与下游均有 ufts 时，摘要不依赖本次请求的列、目标值或 expect。
        static void CheckDigestKeyIndependence()
        {
            SoDefinesSnap snap = VoucherSoDefinesSelfTest.Snap("旧1", "旧2");
            List<SoDownDoc> docs = new List<SoDownDoc>(new SoDownDoc[] { Doc(0, 11, "FH0001", "200", "旧1", "旧2") });
            SoDefinesAsk k1 = AllAsk1("cdefine1", "文本A");
            SoDefinesAsk k2 = AllAsk1("cdefine2", "DEMO-001");
            SoDefinesAsk k12 = AllAsk2("文本A", "DEMO-001");
            string h1 = VoucherSoDefinesSnapshot.Compute(k1, snap, docs);
            string h2 = VoucherSoDefinesSnapshot.Compute(k2, snap, docs);
            string h12 = VoucherSoDefinesSnapshot.Compute(k12, snap, docs);
            Expect("independent of keys with ufts", h1 == h2 && h2 == h12);
            string canon = VoucherSoDefinesSnapshot.Canonical(k12, snap, docs);
            Expect("canon omits values when ufts exists", !canon.Contains("\"cdefine1\""));
        }

        // 缺 ufts 时补入请求各列的原值（区分 null、空串、首尾空白），且转义引号 / 反斜杠 / 控制字符。
        static void CheckDigestAbsentUfts()
        {
            SoDefinesAsk ask = AllAsk2("文本A", "DEMO-001");
            SoDefinesSnap so = VoucherSoDefinesSelfTest.Snap("旧1", "旧2");
            SoDownDoc dNull = Doc(0, 11, "FH0001", "", null, "文本B");
            SoDownDoc dEmpty = Doc(0, 11, "FH0001", "", "", "文本B");
            SoDownDoc dSpace = Doc(0, 11, "FH0001", "", " ", "文本B");
            SoDownDoc dQuote = Doc(0, 11, "FH0001", "", "a\"b\\c\nd", "文本B");
            string hNull = VoucherSoDefinesSnapshot.Compute(ask, so, One(dNull));
            string hEmpty = VoucherSoDefinesSnapshot.Compute(ask, so, One(dEmpty));
            string hSpace = VoucherSoDefinesSnapshot.Compute(ask, so, One(dSpace));
            string hQuote = VoucherSoDefinesSnapshot.Compute(ask, so, One(dQuote));
            Expect("absent ufts distinguishes raw", hNull != hEmpty && hEmpty != hSpace && hNull != hQuote);
            string canonQuote = VoucherSoDefinesSnapshot.Canonical(ask, so, One(dQuote));
            Expect("absent ufts escapes json", canonQuote.Contains(new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(dQuote.Values["cdefine1"])));
            CheckSoAbsentUfts(ask);
        }

        static void CheckSoAbsentUfts(SoDefinesAsk ask)
        {
            SoDefinesSnap soNull = VoucherSoDefinesSelfTest.Snap(null, "文本B");
            soNull.Ts = "";
            SoDefinesSnap soEmpty = VoucherSoDefinesSelfTest.Snap("", "文本B");
            soEmpty.Ts = null;
            List<SoDownDoc> docs = One(Doc(0, 11, "FH0001", "200", null, "文本B"));
            string hNull = VoucherSoDefinesSnapshot.Compute(ask, soNull, docs);
            string hEmpty = VoucherSoDefinesSnapshot.Compute(ask, soEmpty, docs);
            Expect("so absent ufts distinguishes raw", hNull != hEmpty);
        }

        // SO 的 id/code/ufts 或任一下游的 type/id/code/ufts/数量变化都会改变摘要。
        static void CheckDigestChanges()
        {
            SoDefinesAsk ask = AllAsk2("文本A", "DEMO-001");
            SoDefinesSnap so = VoucherSoDefinesSelfTest.Snap(null, null);
            SoDownDoc dl = Doc(0, 11, "FH0001", "200", null, null);
            string baseHash = VoucherSoDefinesSnapshot.Compute(ask, so, One(dl));
            SoDefinesSnap soCode = VoucherSoDefinesSelfTest.Snap(null, null);
            soCode.Code = "SO2";
            SoDefinesSnap soTs = VoucherSoDefinesSelfTest.Snap(null, null);
            soTs.Ts = "101";
            SoDefinesAsk otherId = AllAsk2("文本A", "DEMO-001");
            otherId.Id = 8;
            Expect("so changes", VoucherSoDefinesSnapshot.Compute(ask, soCode, One(dl)) != baseHash
                && VoucherSoDefinesSnapshot.Compute(ask, soTs, One(dl)) != baseHash
                && VoucherSoDefinesSnapshot.Compute(otherId, so, One(dl)) != baseHash);
            CheckDownChanges(ask, so, dl, baseHash);
        }

        static void CheckDownChanges(SoDefinesAsk ask, SoDefinesSnap so, SoDownDoc dl, string baseHash)
        {
            SoDownDoc added = Doc(2, 22, "FP0002", "201", null, null);
            SoDownDoc diffTs = Doc(0, 11, "FH0001", "201", null, null);
            SoDownDoc diffCode = Doc(0, 11, "FH0002", "200", null, null);
            SoDownDoc diffType = Doc(1, 11, "FH0001", "200", null, null);
            Expect("down added", VoucherSoDefinesSnapshot.Compute(ask, so, new List<SoDownDoc>(new SoDownDoc[] { dl, added })) != baseHash);
            Expect("down ts", VoucherSoDefinesSnapshot.Compute(ask, so, One(diffTs)) != baseHash);
            Expect("down code", VoucherSoDefinesSnapshot.Compute(ask, so, One(diffCode)) != baseHash);
            Expect("down type", VoucherSoDefinesSnapshot.Compute(ask, so, One(diffType)) != baseHash);
        }

        // VerifyAllOrNothing 与 Attach：best_effort 返回 null 不附带；all_or_nothing 匹配放行、不符 409 cascade_changed。
        static void CheckVerifyAndAttach()
        {
            SoDefinesSnap so = VoucherSoDefinesSelfTest.Snap(null, null);
            SoDefinesAsk best = VoucherSoDefinesSelfTest.Ask2("文本A", "DEMO-001", "", "");
            best.Cascade = true;
            SoDownDoc dl = Planned(best, Doc(0, 11, "FH0001", "200", null, null));
            Expect("best returns null", VoucherSoDefinesSnapshot.VerifyAllOrNothing(best, so, One(dl)) == null);
            Dictionary<string, object> bestDry = VoucherSoDefinesSnapshot.Attach(new Dictionary<string, object>(), null);
            Expect("best no key", !bestDry.ContainsKey(VoucherSoDefinesSnapshot.Key));
            SoDefinesAsk aon = AllAsk2("文本A", "DEMO-001");
            string snap = VoucherSoDefinesSnapshot.VerifyAllOrNothing(aon, so, One(Planned(aon, dl)));
            Expect("aon returns hex", VoucherSoDefinesSnapshot.IsValidHex(snap));
            Dictionary<string, object> aonDry = VoucherSoDefinesSnapshot.Attach(new Dictionary<string, object>(), snap);
            Expect("aon dry has key", (string)aonDry[VoucherSoDefinesSnapshot.Key] == snap);
            aon.CascadeSnapshot = snap;
            Expect("aon match ok", VoucherSoDefinesSnapshot.VerifyAllOrNothing(aon, so, One(dl)) == snap);
            CheckChangedRefusal(aon, so, dl, snap);
        }

        static void CheckChangedRefusal(SoDefinesAsk aon, SoDefinesSnap so, SoDownDoc dl, string oldSnap)
        {
            SoDownDoc added = Doc(2, 22, "FP0002", "201", null, null);
            added.Result = VoucherSoDefinesCascade.Skipped;
            added.Reason = VoucherSoDefinesCascade.MixedSources;
            List<SoDownDoc> nowDocs = new List<SoDownDoc>(new SoDownDoc[] { dl, added });
            string wantCurrent = VoucherSoDefinesSnapshot.Compute(aon, so, nowDocs);
            try
            {
                VoucherSoDefinesSnapshot.VerifyAllOrNothing(aon, so, nowDocs);
            }
            catch (BridgeException ex)
            {
                Expect("cascade_changed 409", ex.Status == 409 && ex.Code == VoucherSoDefinesSnapshot.ChangedCode
                    && ex.Detail != null && (string)ex.Detail["expected"] == oldSnap
                    && (string)ex.Detail["current"] == wantCurrent);
                return;
            }
            throw new InvalidOperationException("so_defines snapshot mismatch not refused");
        }

        static SoDefinesAsk AllAsk1(string key, string value)
        {
            SoDefinesAsk ask = VoucherSoDefinesSelfTest.Ask1(key, value);
            ask.Cascade = true;
            ask.CascadeMode = VoucherSoDefines.CascadeAllOrNothing;
            return ask;
        }

        static SoDefinesAsk AllAsk2(string v1, string v2)
        {
            SoDefinesAsk ask = VoucherSoDefinesSelfTest.Ask2(v1, v2, "", "");
            ask.Cascade = true;
            ask.CascadeMode = VoucherSoDefines.CascadeAllOrNothing;
            return ask;
        }

        static SoDownDoc Doc(int kindIdx, int id, string code, string ts, string v1, string v2)
        {
            SoDownDoc doc = new SoDownDoc();
            doc.Kind = VoucherSoDefinesDown.Kinds[kindIdx];
            doc.Id = id;
            doc.Code = code;
            doc.Ts = ts;
            doc.Values["cdefine1"] = v1;
            doc.Values["cdefine2"] = v2;
            doc.Locker = "";
            SoDownSource src = new SoDownSource();
            src.Id = 7;
            doc.Sources.Add(src);
            return doc;
        }

        static SoDownDoc Planned(SoDefinesAsk ask, SoDownDoc doc)
        {
            VoucherSoDefinesCascade.DecideDown(ask, doc, "张三");
            return doc;
        }

        static List<SoDownDoc> One(SoDownDoc doc)
        {
            return new List<SoDownDoc>(new SoDownDoc[] { doc });
        }

        static Dictionary<string, object> SnapBody(bool cascade, object mode, object snapshot)
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["type"] = "sale_order";
            body["id"] = 7;
            body[VoucherSoDefines.FieldsKey] = VoucherHeadFixSelfTest.Map("cdefine1", "文本A");
            body[VoucherSoDefines.ExpectKey] = VoucherHeadFixSelfTest.Map("cdefine1", "");
            body[VoucherSoDefines.CascadeKey] = cascade;
            body[VoucherSoDefines.CascadeModeKey] = mode;
            body[VoucherSoDefines.CascadeSnapshotKey] = snapshot;
            return body;
        }

        static void BadSnap(string name, Dictionary<string, object> body)
        {
            try
            {
                VoucherSoDefines.Parse(body);
            }
            catch (BridgeException ex)
            {
                Expect(name, ex.Status == 400 && ex.Code == "bad_request" && ex.Field == VoucherSoDefines.CascadeSnapshotKey);
                return;
            }
            throw new InvalidOperationException("so_defines snapshot " + name + " not refused");
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException("so_defines snapshot " + name);
            }
        }
    }
}
