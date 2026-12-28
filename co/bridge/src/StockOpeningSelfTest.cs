using System;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest 的库存期初结存部分（stock_opening）：请求行规整、kcinit 行值构造、字段名单、货位回读核对、
    // 登录前闸门（测试账套 403）、回滚预演模式与签名表。只跑纯函数，不连库、不建 COM。
    internal static class StockOpeningSelfTest
    {
        const string Day = "2023-12-31";

        public static void Run()
        {
            CheckEntries();
            CheckShelfAndDigits();
            CheckRowValues();
            CheckRowOptions();
            CheckBad();
            CheckFields();
            CheckDetailMatch();
            CheckPosAndErrors();
            CheckGate();
            CheckSigTable();
            TestAccountGateSelfTest.Check("stock opening", StockOpening.TestOnlyText);
        }

        // 两行：第 1 行只给单价（补金额），第 2 行只给金额（补单价）、行上仓库覆盖表头；表头 ddate 不用。
        static void CheckEntries()
        {
            List<OpeningEntry> entries = StockOpeningEntries.Entries(Head(), TwoLines(), Day);
            Expect("opening count", entries.Count == 2);
            Eq("opening wh0", entries[0].Wh, "W01");
            Eq("opening inv0", entries[0].Inv, "I0001");
            Expect("opening qty0", entries[0].Qty == 10m);
            Eq("opening price0", entries[0].Fields["iprice"], "25");
            Eq("opening date0", entries[0].Fields["ddate"], Day);
            Eq("opening rd0", entries[0].Fields["crdcode"], "101");
            Expect("opening line1", entries[1].Line == 1 && entries[1].Qty == 3m);
            Eq("opening wh1", entries[1].Wh, "W02");
            Eq("opening cost1", entries[1].Fields["iunitcost"], "2.5");
            Eq("opening rate1", entries[1].Fields["iinvexchrate"], "2");
            Eq("opening mass1", entries[1].Fields["imassdate"], "12");
        }

        static void CheckShelfAndDigits()
        {
            List<OpeningEntry> entries = StockOpeningEntries.Entries(Head(), TwoLines(), Day);
            StockPurIn.InvInfo shelf = new StockPurIn.InvInfo();
            shelf.MassDate = "30";
            shelf.MassUnit = "3";
            StockOpeningEntries.ShelfDefaults(entries[0], shelf);
            Expect("opening not shelf", !entries[0].Fields.ContainsKey("imassdate"));
            shelf.Quality = true;
            StockOpeningEntries.ShelfDefaults(entries[0], shelf);
            StockOpeningEntries.ShelfDefaults(entries[1], shelf);
            Eq("opening shelf mass", entries[0].Fields["imassdate"], "30");
            Eq("opening shelf unit", entries[0].Fields["cmassunit"], "3");
            Eq("opening shelf keep", entries[1].Fields["imassdate"], "12");
            entries[0].Qty = 1.234m;
            Expect("opening digits 2", Status(delegate { StockOpeningCheck.CheckDigits(entries[0], 2, "lines.0"); }) == 400);
            Expect("opening digits 3", Status(delegate { StockOpeningCheck.CheckDigits(entries[0], 3, "lines.0"); }) == 0);
        }

        static void CheckRowValues()
        {
            List<OpeningEntry> entries = StockOpeningEntries.Entries(Head(), TwoLines(), Day);
            Dictionary<string, string> row = StockOpeningEntries.RowValues(entries[1], SampleSchema(), "op001", "8006", true);
            Eq("row editprop", row["editprop"], "A");
            Eq("row id_1", row["id_1"], "0");
            Eq("row vouchtype", row["cVouchType"], "34");
            Eq("row source", row["cSource"], "库存");
            Eq("row rdflag", row["bRdFlag"], "1");
            Eq("row stqc", row["bIsSTQc"], "1");
            Eq("row pufirst", row["bPUFirst"], "0");
            Eq("row iafirst", row["bIAFirst"], "0");
            Eq("row vt", row["VT_ID"], "8006");
            Eq("row maker", row["cMaker"], "op001");
            Eq("row rowno", row["iRowNo"], "1");
            Eq("row costing", row["bCosting"], "0");
            CheckRowBusinessFields(row);
        }

        static void CheckRowBusinessFields(Dictionary<string, string> row)
        {
            Eq("row wh", row["cWhCode"], "W02");
            Eq("row date", row["dDate"], Day);
            Eq("row inv", row["cInvCode"], "I0002");
            Eq("row qty", row["iQuantity"], "3");
            Eq("row cost", row["iUnitCost"], "2.5");
            Eq("row price", row["iPrice"], "7.5");
            Eq("row rate", row["iInvExchRate"], "2");
            Eq("row free1", row["cFree1"], "文本A");
            Eq("row def22", row["cDefine22"], "DEMO-001");
            Eq("row mass", row["iMassDate"], "12");
            Eq("row memo", row["cMemo"], "期初录入");
            Expect("row project skipped", !row.ContainsKey("cItemCode"));
        }

        static void CheckRowOptions()
        {
            List<OpeningEntry> entries = StockOpeningEntries.Entries(Head(), TwoLines(), Day);
            List<string> schema = SampleSchema();
            Dictionary<string, string> withProj = StockOpeningEntries.RowValues(entries[1], schema, "op001", "", false);
            Eq("row project class", withProj["cItem_Class"], "01");
            Eq("row project code", withProj["cItemCode"], "P01");
            Expect("row no vt", !withProj.ContainsKey("VT_ID"));
            List<string> noId1 = new List<string>(schema);
            noId1.Remove("id_1");
            Expect("opening schema needs id_1", Status(delegate { StockOpeningEntries.RowValues(entries[0], noId1, "op001", "8006", false); }) == 500);
        }

        static List<string> SampleSchema()
        {
            return new List<string>
            {
                "editprop", "id_1", "ID", "AutoID", "cCode", "cVouchType", "cSource", "bRdFlag", "bIsSTQc",
                "bPUFirst", "bIAFirst", "VT_ID", "cMaker", "dDate", "cWhCode", "cRdCode", "cMemo", "cInvCode",
                "iQuantity", "iUnitCost", "iPrice", "iInvExchRate", "cFree1", "cDefine22", "iMassDate", "cMassUnit",
                "cItem_Class", "cItemCode", "iRowNo", "bCosting"
            };
        }

        static Dictionary<string, object> Head()
        {
            Dictionary<string, object> head = new Dictionary<string, object>();
            head["cWhCode"] = "W01";
            head["cRdCode"] = "101";
            head["ddate"] = "2024-05-01";
            head["cMemo"] = "期初录入";
            return head;
        }

        static object[] TwoLines()
        {
            Dictionary<string, object> a = new Dictionary<string, object>();
            a["cInvCode"] = "I0001";
            a["iQuantity"] = 10;
            a["iUnitCost"] = 2.5m;
            Dictionary<string, object> b = new Dictionary<string, object>();
            b["cinvcode"] = "I0002";
            b["iquantity"] = 3m;
            b["iprice"] = 7.5m;
            b["cwhcode"] = "W02";
            b["iinvexchrate"] = 2;
            b["cfree1"] = "文本A";
            b["cdefine22"] = "DEMO-001";
            b["imassdate"] = 12;
            b["citem_class"] = "01";
            b["citemcode"] = "P01";
            return new object[] { a, b };
        }

        static void CheckBad()
        {
            Bad("opening head ccuscode", "head", "ccuscode", "C900001", "head.ccuscode");
            Bad("opening line cbmemo", "line", "cbmemo", "x", "lines.0.cbmemo");
            Bad("opening line ddate", "line", "ddate", Day, "lines.0.ddate");
            Bad("opening cdefine01", "line", "cdefine01", "x", "lines.0.cdefine01");
            Bad("opening qty zero", "line", "iquantity", 0, "lines.0.iquantity");
            Bad("opening qty text", "line", "iquantity", "abc", "lines.0.iquantity");
            Bad("opening no wh", "head", "cwhcode", "  ", "lines.0.cwhcode");
            Bad("opening no inv", "line", "cinvcode", " ", "lines.0.cinvcode");
            Bad("opening nested", "line", "cbatch", new object[0], "lines.0.cbatch");
            Bad("opening qty bool", "line", "iquantity", true, "lines.0.iquantity");
            Bad("opening inum text", "line", "inum", "2件", "lines.0.inum");
            Bad("opening rate bool", "line", "iinvexchrate", false, "lines.0.iinvexchrate");
            Bad("opening made date", "line", "dmadedate", "2024/01/02", "lines.0.dmadedate");
            Bad("opening head item", "head", "citemcode", "P01", "head.citemcode");
        }

        static void Bad(string name, string side, string key, object value, string field)
        {
            Dictionary<string, object> head = new Dictionary<string, object>();
            head["cwhcode"] = "W01";
            Dictionary<string, object> line = new Dictionary<string, object>();
            line["cinvcode"] = "I0001";
            line["iquantity"] = 1;
            (side == "head" ? head : line)[key] = value;
            try
            {
                StockOpeningEntries.Entries(head, new object[] { line }, Day);
            }
            catch (BridgeException ex)
            {
                Expect(name, ex.Status == 400 && ex.Field == field);
                return;
            }
            Expect(name, false);
        }

        static void CheckFields()
        {
            VoucherKind kind = Kinds.Find(StockOpening.KindName);
            Expect("opening head def16", StockDom.MetaAllowed(kind, true, "cdefine16"));
            Expect("opening head ddate", StockDom.MetaAllowed(kind, true, "ddate"));
            Expect("opening head crdcode", StockDom.MetaAllowed(kind, true, "crdcode"));
            Expect("opening head no cus", !StockDom.MetaAllowed(kind, true, "ccuscode"));
            Expect("opening head no def22", !StockDom.MetaAllowed(kind, true, "cdefine22"));
            CheckLineFields(kind);
        }

        static void CheckLineFields(VoucherKind kind)
        {
            Expect("opening line rate", StockDom.MetaAllowed(kind, false, "iinvexchrate"));
            Expect("opening line free10", StockDom.MetaAllowed(kind, false, "cfree10"));
            Expect("opening line wh", StockDom.MetaAllowed(kind, false, "cwhcode"));
            Expect("opening line item", StockDom.MetaAllowed(kind, false, "citemcode") && StockDom.MetaAllowed(kind, false, "citem_class"));
            Expect("opening line no memo", !StockDom.MetaAllowed(kind, false, "cbmemo") && !StockDom.MetaAllowed(kind, false, "cdefine1"));
            Expect("opening kind", kind.Creatable && kind.Deletable && kind.Verifiable && kind.Updatable);
            Eq("opening costing 34", StockOpening.CostingFlag(kind), "0");
            Eq("opening costing 08", StockOpening.CostingFlag(Kinds.Find("other_in")), "1");
            Eq("opening costing st34", StockOpening.CostingFlag("34"), "0");
            Eq("opening costing st08", StockOpening.CostingFlag("08"), "1");
        }

        static void CheckDetailMatch()
        {
            List<OpeningEntry> entries = StockOpeningEntries.Entries(Head(), TwoLines(), Day);
            entries[0].Fields["cbatch"] = "B01";
            OpeningCreated stored;
            List<Dictionary<string, object>> ok = new List<Dictionary<string, object>> { BaseDetail() };
            Expect("opening detail ok", StockOpeningAdd.DetailMatches(ok, entries[0], 1001, out stored));
            Expect("opening detail id", stored != null && stored.Id == 1001 && stored.AutoId == 2001);
            Eq("opening detail code", stored.Code, "-1001");
            Eq("opening detail wh", stored.Wh, "W01");
            Eq("opening detail inv", stored.Inv, "I0001");
            Expect("opening detail qty", stored.Qty == 10m);
            Dictionary<string, object> doc = StockOpeningAdd.Doc(stored);
            Expect("opening doc id", (int)doc["id"] == 1001);
            Eq("opening doc code", (string)doc["code"], "-1001");
            Eq("opening doc wh", (string)doc["wh"], "W01");
            Eq("opening doc inv", (string)doc["inv"], "I0001");
            Expect("opening doc qty", (decimal)doc["qty"] == 10m);
            CheckDetailRejects(entries[0]);
        }

        static void CheckDetailRejects(OpeningEntry e)
        {
            OpeningCreated s;
            Expect("opening detail empty", !StockOpeningAdd.DetailMatches(new List<Dictionary<string, object>>(), e, 1001, out s));
            List<Dictionary<string, object>> two = new List<Dictionary<string, object>> { BaseDetail(), DetailWith("autoid", "2002") };
            Expect("opening detail two", !StockOpeningAdd.DetailMatches(two, e, 1001, out s));
            Expect("opening detail qty", !StockOpeningAdd.DetailMatches(OneDetail("qty", "9"), e, 1001, out s));
            Expect("opening detail qty fraction", !StockOpeningAdd.DetailMatches(OneDetail("qty", "10.4"), e, 1001, out s));
            Expect("opening detail wh", !StockOpeningAdd.DetailMatches(OneDetail("wh", "W02"), e, 1001, out s));
            Expect("opening detail inv", !StockOpeningAdd.DetailMatches(OneDetail("inv", "I0009"), e, 1001, out s));
            Expect("opening detail cost", !StockOpeningAdd.DetailMatches(OneDetail("cost", "3.0"), e, 1001, out s));
            Expect("opening detail batch", !StockOpeningAdd.DetailMatches(OneDetail("batch", "B02"), e, 1001, out s));
            Expect("opening detail id", !StockOpeningAdd.DetailMatches(OneDetail("id", "1002"), e, 1001, out s));
        }

        static List<Dictionary<string, object>> OneDetail(string key, string value)
        {
            return new List<Dictionary<string, object>> { DetailWith(key, value) };
        }

        static Dictionary<string, object> DetailWith(string key, string value)
        {
            Dictionary<string, object> row = BaseDetail();
            row[key] = value;
            return row;
        }

        static Dictionary<string, object> BaseDetail()
        {
            Dictionary<string, object> row = new Dictionary<string, object>();
            row["id"] = "1001";
            row["autoid"] = "2001";
            row["code"] = "-1001";
            row["wh"] = "W01";
            row["inv"] = "I0001";
            row["qty"] = "10.000000";
            row["cost"] = "2.500000";
            row["price"] = "25.00";
            row["batch"] = "B01";
            return row;
        }

        static void CheckPosAndErrors()
        {
            List<Dictionary<string, object>> ok = new List<Dictionary<string, object>>
            {
                PosRow("2001", "W01", "I0001", "P01", "10.000000", "1")
            };
            Expect("opening pos ok", StockOpeningAdd.InvPosMatches(ok, 2001, "w01", "i0001", "p01", 10m));
            Expect("opening pos wrong rds", !StockOpeningAdd.InvPosMatches(ok, 2002, "W01", "I0001", "P01", 10m));
            Expect("opening pos wrong flag", !StockOpeningAdd.InvPosMatches(new List<Dictionary<string, object>> { PosRow("2001", "W01", "I0001", "P01", "10", "0") }, 2001, "W01", "I0001", "P01", 10m));
            Expect("opening pos wrong qty", !StockOpeningAdd.InvPosMatches(ok, 2001, "W01", "I0001", "P01", 9m));
            Expect("opening pos wrong bin", !StockOpeningAdd.InvPosMatches(ok, 2001, "W01", "I0001", "P02", 10m));
            Expect("opening pos empty", !StockOpeningAdd.InvPosMatches(new List<Dictionary<string, object>>(), 2001, "W01", "I0001", "P01", 10m));
            Eq("opening err multi", StockOpeningAdd.FormatLineError(1, "原因", true), "第 2 行：原因");
            Eq("opening err single", StockOpeningAdd.FormatLineError(0, "原因", false), "原因");
        }

        static Dictionary<string, object> PosRow(string rds, string wh, string inv, string pos, string qty, string flag)
        {
            Dictionary<string, object> row = new Dictionary<string, object>();
            row["rds"] = rds;
            row["wh"] = wh;
            row["inv"] = inv;
            row["pos"] = pos;
            row["qty"] = qty;
            row["flag"] = flag;
            return row;
        }

        static void CheckGate()
        {
            VoucherKind kind = Kinds.Find(StockOpening.KindName);
            WorkItem item = new WorkItem();
            item.Config = new BridgeConfig();
            item.Acc = "998";
            item.Type = kind;
            Expect("opening update test", Status(item, "/u8co/v1/vouchers/update") == 403);
            Expect("opening create test", Status(item, "/u8co/v1/vouchers/create") == 403);
            Expect("opening verify test", Status(item, "/u8co/v1/vouchers/verify") == 403);
            Expect("opening load open", Status(item, "/u8co/v1/vouchers/load") == 0);
            item.Config.TestAccounts = new string[] { "998" };
            Expect("opening delete flag off", Status(item, "/u8co/v1/vouchers/delete") == 403);
            item.Config.EnableReplicatedWrites = true;
            Expect("opening delete listed", Status(item, "/u8co/v1/vouchers/delete") == 0);
            item.Type = Kinds.Find("other_in");
            Expect("opening other kind", Status(item, "/u8co/v1/vouchers/update") == 0);
            CheckStampAndDry(kind, item.Type);
        }

        static void CheckStampAndDry(VoucherKind kind, VoucherKind other)
        {
            Expect("opening stamp", StockOpening.VerifyCheck(kind, 1, false) != null && StockOpening.VerifyCheck(kind, 1, true) == null);
            Expect("opening other stamp", StockOpening.VerifyCheck(other, 1, false) == null);
            Eq("opening dry create", DryRunModes.Lookup("/u8co/v1/vouchers/create", kind.Name, "create", ""), DryRunModes.Rollback);
            Eq("opening dry verify", DryRunModes.Lookup("/u8co/v1/vouchers/verify", kind.Name, "verify", ""), DryRunModes.Rollback);
            Eq("opening dry update", DryRunModes.Lookup("/u8co/v1/vouchers/update", kind.Name, "update", ""), DryRunModes.Rollback);
            Eq("opening dry delete", DryRunModes.Lookup("/u8co/v1/vouchers/delete", kind.Name, "delete", ""), DryRunModes.Rollback);
        }

        static void CheckSigTable()
        {
            foreach (SigNeed need in SigTable.Build())
            {
                Expect("no eai stock-opening sig", need.Feature != "stock-opening");
            }
        }

        static int Status(WorkItem item, string path)
        {
            return Status(delegate { StockOpening.PreLogin(item, path); });
        }

        static int Status(Action run)
        {
            try
            {
                run();
                return 0;
            }
            catch (BridgeException ex)
            {
                return ex.Status;
            }
        }

        static void Eq(string name, string got, string want)
        {
            Expect(name, got == want);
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
