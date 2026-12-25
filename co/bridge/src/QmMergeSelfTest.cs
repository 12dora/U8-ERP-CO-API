using System;
using System.Collections;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest 的合并检验部分：source_ids、lines 的解析，合格数量，订单号连接，回读核对。不连库、不建 COM。
    internal static class QmMergeSelfTest
    {
        static readonly QmSpec Product = QmSpec.Find("qm_product_check");
        static readonly QmSpec Arrival = QmSpec.Find("qm_incoming_check");

        public static void Run()
        {
            CheckIds();
            CheckLines();
            CheckMoCodes();
            CheckMismatch();
            CheckLocks();
            CheckRules();
            CheckPieces();
            CheckApply();
            CheckSources();
            CheckPieceRounding();
            CheckUnwritten();
            CheckAnswer();
            CheckDistinct();
        }

        // 舍入差额归入数量大于 0 的一类：件数不为负，数量为 0 的类别件数为 0，合计等于检验件数。
        static void CheckPieceRounding()
        {
            QmMergeSource s = Split(2m, 0m, 1m, 1m, 6m);
            ExpectDec("qmm round num", 0.333333m, s.Num);
            Expect("qmm round no reg", s.RegNum == 0m && s.ConNum == 0.166667m && s.DisNum == 0.166666m);
            s = Split(1m, 0m, 1m, 0m, 6m);
            Expect("qmm round only con", s.ConNum == s.Num && s.DisNum == 0m && s.RegNum == 0m);
            decimal[][] parts = new decimal[][]
            {
                new decimal[] { 1m, 1m, 1m }, new decimal[] { 0m, 0m, 5m }, new decimal[] { 0.000001m, 1m, 1m },
                new decimal[] { 2m, 0m, 0.000001m }, new decimal[] { 0.000001m, 0.000001m, 0.000001m }
            };
            foreach (decimal rate in new decimal[] { 0.3m, 3m, 6m, 7m, 1000m })
            {
                foreach (decimal[] p in parts)
                {
                    CheckPieces(p, Split(p[0] + p[1] + p[2], p[0], p[1], p[2], rate));
                }
            }
        }

        static void CheckPieces(decimal[] p, QmMergeSource s)
        {
            Expect("qmm round sum", s.RegNum + s.ConNum + s.DisNum == s.Num);
            Expect("qmm round sign", s.RegNum >= 0m && s.ConNum >= 0m && s.DisNum >= 0m);
            Expect("qmm round zero", (p[0] > 0m || s.RegNum == 0m) && (p[1] > 0m || s.ConNum == 0m) && (p[2] > 0m || s.DisNum == 0m));
        }

        static QmMergeSource Split(decimal qty, decimal reg, decimal con, decimal dis, decimal rate)
        {
            QmMergeSource s = Source(1, "", qty);
            s.Ask.Reg = reg;
            s.Ask.Con = con;
            s.Ask.Dis = dis;
            s.Line["CUNITID"] = "U2";
            QmMergeSrc.PiecesOf(s, qty + 1m, 0m, rate);
            return s;
        }

        // 累计检验数量逐条来源核对：合计相符但分配不符也要认出来。
        static void CheckUnwritten()
        {
            QmMergeSet set = new QmMergeSet();
            set.Sources.Add(Source(11, "", 5m));
            set.Sources.Add(Source(12, "", 3m));
            decimal[] before = new decimal[] { 0m, 0m };
            Expect("qmm used ok", QmMergeSaved.Unwritten(set, before, new decimal[] { 5m, 3m }, true) == 0);
            Expect("qmm used swapped", QmMergeSaved.Unwritten(set, before, new decimal[] { 8m, 0m }, true) == 11);
            Expect("qmm used second", QmMergeSaved.Unwritten(set, before, new decimal[] { 5m, 0m }, true) == 12);
            Expect("qmm unused", QmMergeSaved.Unwritten(set, before, new decimal[] { 0m, 0m }, false) == 0);
            Expect("qmm unused moved", QmMergeSaved.Unwritten(set, before, new decimal[] { 0m, 3m }, false) == 12);
        }

        // 生成处理单的响应：读不了检验单时只有所选明细；字段权限按检验单列遮。
        static void CheckAnswer()
        {
            QmRejJob job = new QmRejJob();
            job.Spec = QmRejSpec.Find("qm_product_reject");
            job.MergeId = 32;
            PermContext perm = new PermContext();
            Expect("qmm answer own", Answer(perm, job).Count == 1 && (int)Answer(perm, job)[0]["source_line_id"] == 32);
            job.CanReadCheck = true;
            Expect("qmm answer all", Answer(perm, job).Count == 2 && Answer(perm, job)[0]["qualified"] != null);
            perm.Columns["DEMO"] = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "FREGQUANTITY" };
            Dictionary<string, object> masked = Answer(perm, job)[0];
            Expect("qmm answer masked", masked["qualified"] == null && masked["remaining"] == null && masked["unqualified"] != null);
            perm.Columns["DEMO"] = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "SOURCEAUTOID", "BPROINFLAG", "BREJFLAG" };
            masked = Answer(perm, job)[0];
            Expect("qmm answer masked link", masked["mo_detail_id"] == null && masked["done"] == null
                && masked["reject_remaining"] == null && masked["qualified"] != null);
        }

        // 直接调用桥时，合并检验的行字段同样不分大小写只能给一次。
        static void CheckDistinct()
        {
            Dictionary<string, object> row = new Dictionary<string, object>();
            row["quantity"] = 2;
            row["Quantity"] = 5;
            ExpectStatus("qmm line distinct", 400, delegate
            {
                QmMergeReq.Parse(QmSpec.Find("qm_product_check"), null, new int[] { 7, 9 },
                    new object[] { row, new Dictionary<string, object>() }, new List<QmMergeLine>());
            });
        }

        static List<Dictionary<string, object>> Answer(PermContext perm, QmRejJob job)
        {
            List<object> all = new List<object>();
            foreach (string id in new string[] { "31", "32" })
            {
                Dictionary<string, object> row = new Dictionary<string, object>();
                row["AutoId"] = id;
                row["RegQty"] = "5";
                row["DisQty"] = "1";
                all.Add(QmMergeRead.Source(row, false));
            }
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["lines"] = 1;
            QmMergeRead.Answer(perm, job, all, body);
            return ((List<object>)body[QmMergeRead.Key]).ConvertAll(delegate(object one) { return (Dictionary<string, object>)one; });
        }

        // 只有来料、产品检验单收 source_ids。
        static void CheckApply()
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["source_ids"] = new ArrayList(new object[] { 7, 9 });
            foreach (string kind in new string[] { "qm_incoming_check", "qm_product_check" })
            {
                WorkItem item = new WorkItem();
                item.Type = Kinds.Find(kind);
                item.Path = "/u8co/v1/vouchers/generate";
                QmMergeReq.Apply(body, item);
                Expect("qmm apply " + kind, QmMergeReq.Is(item) && item.LineIds.Length == 2);
            }
            WorkItem other = new WorkItem();
            other.Type = Kinds.Find("qm_product_inspect");
            ExpectStatus("qmm apply inspect", 400, delegate { QmMergeReq.Apply(body, other); });
        }

        static void CheckSources()
        {
            Dictionary<string, object> row = new Dictionary<string, object>();
            row["AutoId"] = "31";
            row["SourceCode"] = "X-1";
            row["SourceLine"] = "41";
            row["MoSeq"] = "2";
            row["RegQty"] = "5";
            row["ConQty"] = "1";
            row["SumQty"] = "2";
            row["DisQty"] = "3";
            row["Rejected"] = "0";
            Dictionary<string, object> open = QmMergeRead.Source(row, false);
            Expect("qmm source open", (decimal)open["remaining"] == 4m && (decimal)open["reject_remaining"] == 3m
                && (int)open["mo_detail_id"] == 41 && !open.ContainsKey("arrival_code"));
            row["Rejected"] = "1";
            Dictionary<string, object> done = QmMergeRead.Source(row, true);
            Expect("qmm source done", (decimal)done["unqualified"] == 3m && (decimal)done["reject_remaining"] == 0m
                && (string)done["arrival_code"] == "X-1" && (int)done["arrival_line_id"] == 41 && !done.ContainsKey("mo_code"));
        }

        static void CheckRules()
        {
            Expect("qmm rules default", QmMergeRules.Text(QmMergeRules.Parse(Product, null)) == "0");
            Expect("qmm rules one", QmMergeRules.Text(QmMergeRules.Parse(Product, new ArrayList(new object[] { 1L }))) == "1");
            ExpectStatus("qmm rules two", 400, delegate { QmMergeRules.Parse(Product, new ArrayList(new object[] { "0", 1 })); });
            ExpectStatus("qmm rules 3", 400, delegate { QmMergeRules.Parse(Product, new ArrayList(new object[] { "3" })); });
            ExpectStatus("qmm rules 9", 400, delegate { QmMergeRules.Parse(Product, new ArrayList(new object[] { 9 })); });
            ExpectStatus("qmm rules dup", 400, delegate { QmMergeRules.Parse(Product, new ArrayList(new object[] { "0", 0 })); });
            ExpectStatus("qmm rules empty", 400, delegate { QmMergeRules.Parse(Product, new ArrayList()); });
            ExpectStatus("qmm rules text", 400, delegate { QmMergeRules.Parse(Product, "0"); });
            Expect("qmm rules arr", QmMergeRules.Text(QmMergeRules.Parse(Arrival, new ArrayList(new object[] { 6 }))) == "6");
            ExpectStatus("qmm rules arr 8", 400, delegate { QmMergeRules.Parse(Arrival, new ArrayList(new object[] { 8 })); });
            Dictionary<string, object> a = Peek("x", "D1");
            Dictionary<string, object> b = Peek("x", "D2");
            List<QmMergeRule> free = QmMergeRules.Parse(Product, null);
            Expect("qmm rules free same", QmMergeRules.Mismatch(free, a, b) == "");
            Expect("qmm rules dept", QmMergeRules.Mismatch(QmMergeRules.Parse(Product, new ArrayList(new object[] { 1 })), a, b) == "生产部门");
            Expect("qmm rules free diff", QmMergeRules.Mismatch(free, a, Peek("y", "D1")) == "自由项");
            Expect("qmm rules null blank", QmMergeRules.Mismatch(free, Peek("", "D1"), new Dictionary<string, object>()) == "");
        }

        static Dictionary<string, object> Peek(string free3, string dep)
        {
            Dictionary<string, object> row = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            row["CFREE3"] = free3;
            row["RDEP"] = dep;
            return row;
        }

        static void CheckPieces()
        {
            QmMergeSource whole = Source(1, "", 15000m);
            whole.Ask.Reg = 15000m;
            whole.Line["CUNITID"] = "U2";
            QmMergeSrc.PiecesOf(whole, 15000m, 600m, 25m);
            ExpectDec("qmm pieces whole", 600m, whole.Num);
            ExpectDec("qmm pieces whole reg", 600m, whole.RegNum);
            QmMergeSource part = Source(2, "", 10m);
            part.Ask.Reg = 7.5m;
            part.Ask.Dis = 2.5m;
            part.Line["CUNITID"] = "U2";
            QmMergeSrc.PiecesOf(part, 30m, 12m, 2.5m);
            ExpectDec("qmm pieces part", 4m, part.Num);
            ExpectDec("qmm pieces part dis", 1m, part.DisNum);
            ExpectDec("qmm pieces part reg", 3m, part.RegNum);
            QmMergeSource none = Source(3, "", 10m);
            QmMergeSrc.PiecesOf(none, 10m, 4m, 2.5m);
            ExpectDec("qmm pieces no unit", 0m, none.Num);
        }

        static void CheckIds()
        {
            int[] ids = QmMergeReq.ParseIds(new ArrayList(new object[] { 7, 9L }));
            Expect("qmm ids", ids.Length == 2 && ids[0] == 7 && ids[1] == 9);
            ExpectStatus("qmm ids one", 400, delegate { QmMergeReq.ParseIds(new ArrayList(new object[] { 7 })); });
            ExpectStatus("qmm ids dup", 400, delegate { QmMergeReq.ParseIds(new ArrayList(new object[] { 7, 7 })); });
            ExpectStatus("qmm ids zero", 400, delegate { QmMergeReq.ParseIds(new ArrayList(new object[] { 7, 0 })); });
            ExpectStatus("qmm ids text", 400, delegate { QmMergeReq.ParseIds(new ArrayList(new object[] { 7, "8" })); });
            ExpectStatus("qmm ids map", 400, delegate { QmMergeReq.ParseIds(new Dictionary<string, object>()); });
            ArrayList many = new ArrayList();
            for (int i = 1; i <= QmMergeReq.Max + 1; i++)
            {
                many.Add(i);
            }
            ExpectStatus("qmm ids many", 400, delegate { QmMergeReq.ParseIds(many); });
        }

        static void CheckLines()
        {
            QmSpec spec = Product;
            Dictionary<string, object> head = new Dictionary<string, object>();
            head["cCheckPersonCode"] = "P900001";
            int[] ids = new int[] { 11, 12 };
            List<QmMergeLine> merged = new List<QmMergeLine>();
            QmMergeReq.Parse(spec, head, ids, new object[0], merged);
            Expect("qmm whole", merged.Count == 2 && merged[0].Whole && merged[1].Id == 12);
            ExpectDec("qmm whole split", 15m, QmMergeReq.Split(merged[0], 15m).Reg);
            Dictionary<string, object> a = new Dictionary<string, object>();
            a["quantity"] = 10;
            a["fDisQuantity"] = 2.5d;
            Dictionary<string, object> b = new Dictionary<string, object>();
            b["source_line_id"] = 12;
            b["fConQuantiy"] = 1;
            merged.Clear();
            QmMergeReq.Parse(spec, head, ids, new object[] { a, b }, merged);
            Expect("qmm given", !merged[0].Whole && merged[1].Whole);
            ExpectDec("qmm given reg", 7.5m, QmMergeReq.Split(merged[0], merged[0].Qty).Reg);
            ExpectDec("qmm whole con", 4m, QmMergeReq.Split(merged[1], 5m).Reg);
            ExpectStatus("qmm short", 400, delegate { QmMergeReq.Parse(spec, head, ids, new object[] { a }, new List<QmMergeLine>()); });
            b["source_line_id"] = 99;
            ExpectStatus("qmm wrong id", 400, delegate { QmMergeReq.Parse(spec, head, ids, new object[] { a, b }, new List<QmMergeLine>()); });
            b.Remove("source_line_id");
            b["cwhcode"] = "01";
            ExpectStatus("qmm bad key", 400, delegate { QmMergeReq.Parse(spec, head, ids, new object[] { a, b }, new List<QmMergeLine>()); });
            head["cCheckPersonCode"] = "";
            ExpectStatus("qmm checker", 400, delegate { QmMergeReq.Parse(spec, head, ids, new object[0], new List<QmMergeLine>()); });
        }

        static void CheckMoCodes()
        {
            QmMergeSet set = new QmMergeSet();
            set.Sources.Add(Source(1, "MO-1", 5m));
            set.Sources.Add(Source(2, "MO-2", 5m));
            set.Sources.Add(Source(3, "MO-1", 5m));
            set.Sources.Add(Source(4, "", 5m));
            Expect("qmm mocodes", QmMergeSrc.MoCodes(set) == "MO-1,MO-2");
            set.Lead = set.Sources[1];
            Expect("qmm mocodes lead", QmMergeSrc.MoCodes(set) == "MO-2,MO-1");
            QmMergeSet wide = new QmMergeSet();
            for (int i = 0; i < 30; i++)
            {
                wide.Sources.Add(Source(i + 1, "DEMO-" + i.ToString("D10", System.Globalization.CultureInfo.InvariantCulture), 1m));
            }
            string codes = QmMergeSrc.MoCodes(wide);
            Expect("qmm mocodes cap", codes.Length <= 255 && !codes.EndsWith(",", StringComparison.Ordinal));
        }

        static void CheckMismatch()
        {
            QmMergeSet set = new QmMergeSet();
            set.Sources.Add(Source(11, "", 5m));
            set.Sources.Add(Source(12, "", 2.5m));
            List<Dictionary<string, object>> rows = new List<Dictionary<string, object>>();
            rows.Add(Detail("12", "2.500000"));
            rows.Add(Detail("11", "5.000000"));
            Expect("qmm detail ok", QmMergeSaved.Mismatch(set, rows) == "");
            rows[0]["qty"] = "3";
            Expect("qmm detail qty", QmMergeSaved.Mismatch(set, rows).Length > 0);
            rows.RemoveAt(0);
            Expect("qmm detail count", QmMergeSaved.Mismatch(set, rows).Length > 0);
            rows.Add(Detail("13", "2.5"));
            Expect("qmm detail other", QmMergeSaved.Mismatch(set, rows).Length > 0);
            Expect("qmm sources other", !QmMergeSaved.SameSources(set, rows));
            rows[1]["src"] = "12";
            Expect("qmm sources same", QmMergeSaved.SameSources(set, rows));
        }

        static void CheckLocks()
        {
            string[] keys = QmMergeReq.LockKeys(Product);
            Expect("qmm locks", keys.Length == 2 && keys[0] == "new:qm_product_check" && keys[1] == "new:qm_product_inspect");
            keys = QmMergeReq.LockKeys(Arrival);
            Expect("qmm locks arr", keys[0] == "new:qm_incoming_check" && keys[1] == "new:qm_incoming_inspect");
            foreach (string kind in new string[] { QmInsUnverify.IncomingKind, QmInsUnverify.ProductKind })
            {
                WorkItem item = new WorkItem();
                item.Type = Kinds.Find(kind);
                item.Path = "/u8co/v1/vouchers/verify";
                item.Id = 7;
                item.HasId = true;
                Expect("qmm locks unverify " + kind, string.Join(",", DocLocks.DocKeys(item)) == kind + ":7,new:" + kind);
            }
        }

        static QmMergeSource Source(int id, string mo, decimal qty)
        {
            QmMergeSource src = new QmMergeSource();
            src.Ask = new QmLineAsk();
            src.Ask.SourceLineId = id;
            src.Ask.Qty = qty;
            src.Line = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            src.Line["CPROORDERCODE"] = mo;
            return src;
        }

        static Dictionary<string, object> Detail(string src, string qty)
        {
            Dictionary<string, object> row = new Dictionary<string, object>();
            row["src"] = src;
            row["qty"] = qty;
            return row;
        }

        static void ExpectStatus(string name, int status, Action act)
        {
            try
            {
                act();
            }
            catch (BridgeException ex)
            {
                if (ex.Status == status)
                {
                    return;
                }
            }
            throw new InvalidOperationException(name);
        }

        static void ExpectDec(string name, decimal want, decimal got)
        {
            if (want != got)
            {
                throw new InvalidOperationException(name);
            }
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException(name);
            }
        }
    }
}
