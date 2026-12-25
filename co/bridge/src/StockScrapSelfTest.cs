using System;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest 的不合格品记录单、处理单部分：类型登记、字段名单、同表区分、生成单的来源判断。不连库、不建 COM。
    internal static class StockScrapSelfTest
    {
        public static void Run()
        {
            VoucherKind record = Kinds.Find(StockScrap.RecordName);
            VoucherKind disposal = Kinds.Find(StockScrap.DisposalName);
            Expect("scrap kinds", record != null && disposal != null && record.StType == "45" && disposal.StType == "46");
            CheckRegistry(record);
            CheckRegistry(disposal);
            CheckFields(record, disposal);
            CheckMade();
            CheckMadeState();
            CheckLocks();
            CheckTrace();
            CheckBoolQty();
            CheckPerm();
            CheckWh();
        }

        static void CheckRegistry(VoucherKind kind)
        {
            string name = kind.Name;
            Expect("scrap table " + name, kind.HeadTable == "ScrapVouch"
                && kind.CodeColumn == "cSpCode" && kind.LineIdColumn == "AutoId" && kind.VerifierColumn == "cVerifyPerson");
            Expect("scrap ops " + name, kind.Creatable && kind.Updatable && kind.Deletable && kind.Verifiable && !kind.Closable
                && string.IsNullOrEmpty(kind.GenerateFrom));
            CheckOwner(kind, name);
        }

        static void CheckOwner(VoucherKind kind, string name)
        {
            Expect("scrap handled " + name, StockMisc.Handles(kind) && StockMisc.SharesTable(kind.StType) && !StockMisc.Assem(kind.StType));
            Expect("scrap list " + name, ListKinds.Find(name) != null && PermRegistry.ForKey("voucher:" + name) != null);
            string[] head = StockMisc.RequiredHead(kind);
            Expect("scrap required " + name, head.Length == 1 && head[0] == "coutwhcode");
            Expect("scrap no bins " + name, StockBins.SidesOf(kind).Length == 0);
        }

        static void CheckFields(VoucherKind record, VoucherKind disposal)
        {
            foreach (VoucherKind kind in new VoucherKind[] { record, disposal })
            {
                Expect("scrap field " + kind.Name, StockDom.MetaAllowed(kind, true, "coutwhcode") && StockDom.MetaAllowed(kind, true, "cordcode")
                    && StockDom.MetaAllowed(kind, false, "iquantity") && StockDom.MetaAllowed(kind, false, "cbatch")
                    && StockDom.MetaAllowed(kind, false, "cfree1"));
                Expect("scrap locked " + kind.Name, !StockDom.MetaAllowed(kind, true, "cinwhcode") && !StockDom.MetaAllowed(kind, true, "csource")
                    && !StockDom.MetaAllowed(kind, true, "cspcode") && !StockDom.MetaAllowed(kind, false, "cposition"));
            }
            foreach (string name in StockScrap.DealNames)
            {
                Expect("scrap deal " + name, StockDom.MetaAllowed(disposal, false, name) && !StockDom.MetaAllowed(record, false, name));
            }
        }

        // 只有记录单审核生成其他出库单。
        static void CheckMade()
        {
            Expect("scrap makes", StockMisc.MakesVouch(StockScrap.RecordSt) && !StockMisc.MakesVouch(StockScrap.DisposalSt));
            Dictionary<string, object> head = new Dictionary<string, object>();
            head["cSource"] = "不合格品";
            head["cBusType"] = "不合格品";
            Expect("scrap made", StockMisc.MadeBy(Kinds.Find("other_out"), head) == StockScrap.RecordTitle);
            Expect("scrap makes no inbound", StockMisc.MadeBy(Kinds.Find("other_in"), head) == ""
                && string.Join(",", StockMisc.MadeTypes(StockScrap.RecordSt)) == "other_out"
                && StockMisc.MadeTypes("18").Length == 2 && StockMisc.MadeTypes(StockScrap.DisposalSt).Length == 0);
        }

        static void CheckMadeState()
        {
            VoucherKind made = Kinds.Find("other_out");
            List<StockMade> docs = new List<StockMade>();
            Refused("scrap nothing made", 409, delegate { StockScrap.RequireMade(docs); });
            docs.Add(new StockMade(made, 7, false));
            StockScrap.RequireMade(docs);
            List<Dictionary<string, object>> generated = StockCall.Generated(docs);
            Expect("scrap generated", generated.Count == 1 && (string)generated[0]["type"] == "other_out" && (int)generated[0]["id"] == 7);
            StockMisc.RefuseVerified(docs);
            docs.Add(new StockMade(made, 8, true));
            Refused("scrap made verified", 409, delegate { StockScrap.RequireMade(docs); });
            Refused("undo made verified", 409, delegate { StockMisc.RefuseVerified(docs); });
        }

        // 来源单据弃审与它生成的那类单据的写入有共同的键；审核、读取和不生单的类型没有。
        static void CheckLocks()
        {
            Expect("made lock scrap", Keys(StockScrap.RecordName, "verify", "unverify") == "scrap_record:7,made:other_out");
            Expect("made lock both", Keys("stock_check", "verify", "unverify") == "stock_check:7,made:other_out,made:other_in"
                && Keys("transfer", "verify", "unverify") == "transfer:7,made:other_out,made:other_in");
            Expect("made lock out", Keys("other_out", "verify", "verify") == "other_out:7,made:other_out"
                && Keys("other_in", "update", null) == "other_in:7,made:other_in");
            Expect("made lock none", Keys(StockScrap.RecordName, "verify", "verify") == "scrap_record:7"
                && Keys(StockScrap.DisposalName, "verify", "unverify") == "scrap_disposal:7"
                && Keys("other_out", "load", null) == "other_out:7");
        }

        static string Keys(string type, string op, string action)
        {
            WorkItem item = new WorkItem();
            item.Path = "/u8co/v1/vouchers/" + op;
            item.Type = Kinds.Find(type);
            item.HasId = true;
            item.Id = 7;
            item.Action = action;
            return string.Join(",", DocLocks.DocKeys(item));
        }

        static void CheckTrace()
        {
            Expect("scrap trace out", ListSourceFilter.Types(ListKinds.Find("other_out")).Contains(StockScrap.RecordName));
            Expect("scrap trace in", !ListSourceFilter.Types(ListKinds.Find("other_in")).Contains(StockScrap.RecordName));
            TraceEdge edge = Array.Find(ReportsTraceMap.All(), delegate(TraceEdge e) { return e.From == StockScrap.RecordName; });
            Expect("scrap trace type", edge.Cond == " AND u.cVouchType=N'45'");
        }

        static void CheckBoolQty()
        {
            Dictionary<string, object> line = new Dictionary<string, object>();
            line["iQuantity"] = 1;
            StockDom.RefuseBoolQty(Kinds.Find(StockScrap.RecordName), line);
            line["iQuantity"] = true;
            Refused("scrap bool qty", 400, delegate { StockDom.RefuseBoolQty(Kinds.Find(StockScrap.RecordName), line); });
        }

        // 收发类别的数据权限；字段权限按物理列登记，列表的通用键名也要遮。
        static void CheckPerm()
        {
            foreach (string name in new string[] { StockScrap.RecordName, StockScrap.DisposalName })
            {
                Expect("scrap perm " + name, Array.Exists(PermRegistry.ForKey("voucher:" + name).Objs,
                    delegate(PermObj o) { return o.Obj == PermObj.RdStyle && o.Column == "cORdCode" && o.Optional; }));
            }
            WorkItem item = new WorkItem();
            item.Path = "/u8co/v1/vouchers/list";
            item.Type = Kinds.Find(StockScrap.RecordName);
            string pairs = "";
            foreach (string[] pair in PermColumnMap.Plan(item)[0].Aliases)
            {
                pairs = pairs + pair[0] + ">" + pair[1] + ",";
            }
            foreach (string want in new string[] { "cOutWhCode>wh_code,", "cMemo>memo,", "cORdCode>out_rd_code,", "cCusCode>cus_code," })
            {
                Expect("scrap list alias " + want, pairs.IndexOf(want, StringComparison.Ordinal) >= 0);
            }
        }

        static void Refused(string name, int status, Action act)
        {
            try
            {
                act();
            }
            catch (BridgeException ex)
            {
                Expect(name, ex.Status == status);
                return;
            }
            Expect(name, false);
        }

        static void CheckWh()
        {
            StockScrap.RequireWh("18", "");
            StockScrap.RequireWh(StockScrap.DisposalSt, "W01");
            try
            {
                StockScrap.RequireWh(StockScrap.RecordSt, "");
            }
            catch (BridgeException ex)
            {
                Expect("scrap wh status", ex.Status == 400);
                return;
            }
            Expect("scrap wh required", false);
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException("StockScrapSelfTest " + name);
            }
        }
    }
}
