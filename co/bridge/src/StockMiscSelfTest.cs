using System;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest 的形态转换单、调拨申请单、盘点单部分：只测纯逻辑（类型登记、白名单、成组、08/09 的来源判断），不连库、不建 COM。
    internal static class StockMiscSelfTest
    {
        public static void Run()
        {
            CheckKinds();
            StockLotDatesSelfTest.Run();
            CheckFields();
            CheckGroups();
            CheckMadeBy();
            CheckVoucherType();
            CheckTransferFromRequest();
            CheckBins();
            CheckOnlyPositions();
            CheckChkWithin();
            CheckShortageMsg();
            // 组装单、拆卸单（同表 AssemVouch 的套件 / 散件）。
            StockAssemSelfTest.Run();
            // 不合格品记录单、处理单（同表 ScrapVouch）。
            StockScrapSelfTest.Run();
            // 限额领料单（MatchVouch，没有审核人列）。
            StockLimitSelfTest.Run();
            LimitIssueSelfTest.Run();
            // 货位调整单（同族的 USERPCO 库存单据）。
            PositionAdjustSelfTest.Run();
            // 领料申请单（同走 StockMisc）。
            MaterialAppSelfTest.Run();
        }

        // 调拨单参照调拨申请单：来源登记、生单字段（仓库取自申请单，不收）、申请单行可写核准数量。
        static void CheckTransferFromRequest()
        {
            VoucherKind tv = Kinds.Find("transfer");
            Expect("transfer source", tv.GenerateFrom == "transfer_request" && tv.Sources.Length == 1);
            Expect("transfer gen head", StockGen.TrHeadKey("dtvdate") && !StockGen.TrHeadKey("cowhcode"));
            Expect("transfer gen line", StockGen.TrLineKey("quantity") && !StockGen.TrLineKey("cinvcode"));
            Expect("request chk field", StockDom.MetaAllowed(Kinds.Find("transfer_request"), false, "itvchkquantity"));
        }

        // 行上的货位列与所属仓库；不涉及的类型没有货位列。
        static void CheckBins()
        {
            Expect("bins transfer", BinsOf("transfer") == "coutposcode:cOWhCode:h,cinposcode:cIWhCode:h");
            Expect("bins request", BinsOf("transfer_request") == "coposcode:cOWhCode:h,ciposcode:cIWhCode:h");
            Expect("bins assem", BinsOf("shape_change") == "cposition:cWhCode:b" && BinsOf("assembly") == BinsOf("disassembly"));
            Expect("bins check", BinsOf("stock_check") == "cposition:cWhCode:h");
            Expect("bins none", BinsOf("other_in") == "" && BinsOf("material_app") == "" && BinsOf("position_adjust") == "");
            string[] kinds = new string[] { "transfer", "transfer_request", "shape_change", "assembly", "disassembly", "stock_check" };
            foreach (string name in kinds)
            {
                VoucherKind kind = Kinds.Find(name);
                foreach (StockBins.Side side in StockBins.SidesOf(kind))
                {
                    Expect("bins field " + name, StockDom.MetaAllowed(kind, false, side.Field));
                }
            }
            Expect("transfer expiry", StockDom.MetaAllowed(Kinds.Find("transfer"), false, "ddisdate")
                && !StockDom.MetaAllowed(Kinds.Find("transfer"), false, "dvdate"));
            Expect("transfer gen bins", StockGen.TrLineKey("coutposcode") && StockGen.TrLineKey("dmadedate"));
            Dictionary<string, string> row = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            row["cInvCode"] = "I0001";
            string plain = StockDom.CheckKey(row);
            row["cPosition"] = "P01";
            Expect("check key bin", plain != StockDom.CheckKey(row));
        }

        static string BinsOf(string name)
        {
            List<string> parts = new List<string>();
            foreach (StockBins.Side side in StockBins.SidesOf(Kinds.Find(name)))
            {
                parts.Add(side.Field + ":" + side.WhColumn + ":" + (side.OnHead ? "h" : "b"));
            }
            return string.Join(",", parts.ToArray());
        }

        // 调拨生成的其他出入库单只能给已有行指定货位。
        static void CheckOnlyPositions()
        {
            Dictionary<string, object> line = new Dictionary<string, object>();
            line["op"] = "update";
            line["line_id"] = 7;
            line["cPosition"] = "P01";
            object[] lines = new object[] { line };
            Expect("only position", StockEdit.OnlyPositions(null, lines));
            Dictionary<string, object> head = new Dictionary<string, object>();
            head["cmemo"] = "x";
            Expect("position with head", !StockEdit.OnlyPositions(head, lines) && !StockEdit.OnlyPositions(null, new object[0]));
            line["iquantity"] = 1;
            Expect("position with quantity", !StockEdit.OnlyPositions(null, lines));
            line.Remove("iquantity");
            line["op"] = "add";
            Expect("position on new line", !StockEdit.OnlyPositions(null, lines));
        }

        static void CheckKinds()
        {
            VoucherKind shape = Kinds.Find("shape_change");
            VoucherKind req = Kinds.Find("transfer_request");
            VoucherKind check = Kinds.Find("stock_check");
            Expect("misc kinds", shape != null && req != null && check != null);
            Expect("misc handled", StockMisc.Handles(shape) && StockMisc.Handles(req) && StockMisc.Handles(check));
            Expect("transfer not misc", !StockMisc.Handles(Kinds.Find("transfer")));
            Expect("misc types", shape.StType == "15" && req.StType == "62" && check.StType == "18");
            CheckKindOps(shape, req, check);
            CheckListUfts();
        }

        // 调拨申请、盘点的列表增量按表头、表体较大的 rowversion 算；形态转换表体没有 rowversion。
        static void CheckListUfts()
        {
            Expect("misc list body ufts", ListKinds.Find("transfer_request").HasBodyUfts
                && ListKinds.Find("stock_check").HasBodyUfts && !ListKinds.Find("shape_change").HasBodyUfts);
        }

        static void CheckKindOps(VoucherKind shape, VoucherKind req, VoucherKind check)
        {
            Expect("misc ops", shape.Updatable && req.Updatable && check.Updatable && req.Closable);
            Expect("misc check verifier", check.VerifierColumn == "cAccounter" && shape.VerifierColumn == "cVerifyPerson");
            Expect("misc views", StockDom.HeadView(shape) == "AssemM" && StockDom.HeadView(req) == "transrequestm");
            Expect("misc check view", StockDom.HeadView(check) == "checkm");
            Expect("misc list", ListKinds.Find("shape_change") != null && ListKinds.Find("stock_check") != null);
            Expect("misc perm", PermRegistry.ForKey("voucher:transfer_request") != null);
            Expect("misc verifiable", check.Verifiable && shape.Verifiable && req.Verifiable);
        }

        static void CheckFields()
        {
            VoucherKind shape = Kinds.Find("shape_change");
            VoucherKind check = Kinds.Find("stock_check");
            Expect("shape fields", StockDom.MetaAllowed(shape, false, "bavtype") && StockDom.MetaAllowed(shape, false, "cdefine22"));
            Expect("shape refused", !StockDom.MetaAllowed(shape, true, "cwhcode") && !StockDom.MetaAllowed(shape, false, "iavnum"));
            Expect("check fields", StockDom.MetaAllowed(check, false, "icvcquantity") && StockDom.MetaAllowed(check, true, "cwhcode"));
            Expect("check refused", !StockDom.MetaAllowed(check, false, "iadinquantity"));
            Expect("transfer fields kept", StockDom.MetaAllowed(Kinds.Find("transfer"), true, "cmemo"));
        }

        static void CheckGroups()
        {
            List<string[]> ok = new List<string[]>();
            ok.Add(new string[] { StockDom.AvBefore, "1" });
            ok.Add(new string[] { StockDom.AvAfter, "1" });
            StockDom.CheckGroups(ok);
            List<string[]> half = new List<string[]>(ok);
            half.Add(new string[] { StockDom.AvBefore, "2" });
            Expect("shape group refused", Refused(half));
            List<string[]> bad = new List<string[]>();
            bad.Add(new string[] { "前", "1" });
            Expect("shape type refused", Refused(bad));
        }

        // 盘点类型：为空不能审核，普通、倒冲盘点都放行给 U8；其余类型不看这一列。
        static void CheckVoucherType()
        {
            VoucherKind check = Kinds.Find("stock_check");
            Expect("check type empty", TypeRefused(check, "") && TypeRefused(check, null) && TypeRefused(check, " "));
            Expect("check type kept", !TypeRefused(check, StockMisc.PlainCheck) && !TypeRefused(check, "倒冲仓库盘点"));
            Expect("check type other kind", !TypeRefused(Kinds.Find("shape_change"), ""));
        }

        static bool TypeRefused(VoucherKind kind, string type)
        {
            Dictionary<string, object> head = new Dictionary<string, object>();
            head["cCVType"] = type;
            try
            {
                StockMisc.RefuseNoCheckType(kind, head);
                return false;
            }
            catch (BridgeException)
            {
                return true;
            }
        }

        static void CheckMadeBy()
        {
            VoucherKind other = Kinds.Find("other_in");
            Expect("made shape", StockMisc.MadeBy(other, Head("形态转换", "转换入库")) == "形态转换单");
            Expect("made check", StockMisc.MadeBy(other, Head("盘点", "盘盈入库")) == "盘点单");
            Expect("made transfer", StockMisc.MadeBy(other, Head("调拨", "调拨入库")) == "调拨单");
            Expect("made by bus type", StockMisc.MadeBy(other, Head("", "调拨入库")) == "调拨单"
                && StockMisc.MadeBy(other, Head("", "盘亏出库")) == "盘点单");
            Expect("made filter", StockMisc.MadeFilter("18") == "(r.cSource like N'%盘点%' or r.cBusType like N'%盘盈%'"
                + " or r.cBusType like N'%盘亏%')");
            Expect("made stock", StockMisc.MadeBy(other, Head("库存", "其他入库")) == "");
            Expect("made delete refused", DeleteRefused(other, Head("", "盘亏出库")) && DeleteRefused(other, Head("盘点", "盘亏出库"))
                && !DeleteRefused(other, Head("库存", "其他入库")) && !DeleteRefused(other, Head("", "其他入库")));
            Expect("made not rd", StockMisc.MadeBy(Kinds.Find("transfer"), Head("调拨", "")) == "");
        }

        static bool DeleteRefused(VoucherKind kind, Dictionary<string, object> head)
        {
            try
            {
                StockCo.RefuseOwn(kind, head);
                return false;
            }
            catch (BridgeException ex)
            {
                return ex.Status == 409;
            }
        }

        // 库存不足 domMsg：优先按固定属性名（icurquantity / iavaquantity / iforquantity）读取，外文标题或无 zerocaption 均可读出；
        // 仅在固定属性名缺失时退回 zerocaption 标题匹配。
        static void CheckShortageMsg()
        {
            string en = "<msg><zeroout><zerocaption icurquantity=\"On-hand\" iavaquantity=\"Available\" iforquantity=\"Projected\"/>"
                + "<row cinvcode=\"I001\" cinvname=\"物料A\" icurquantity=\"10\" iavaquantity=\"5\" iforquantity=\"-2\" iquantity=\"0\"/></zeroout></msg>";
            Expect("shortage en", StockMsg.ShortageXml(en) == "存货 I001 物料A 现存 10 可用 5 预计可用 -2");
            string noCap = "<msg><zeroout><row cinvcode=\"I001\" cinvname=\"物料A\" iCurQuantity=\"10\" iAvaQuantity=\"5\" iForQuantity=\"-2\" iquantity=\"8\"/></zeroout></msg>";
            Expect("shortage no cap", StockMsg.ShortageXml(noCap) == "存货 I001 物料A 现存 10 可用 5 预计可用 -2 单据数量 8");
            string noForecast = "<msg><zeroout><zerocaption icurquantity=\"On-hand\" iavaquantity=\"Available\"/>"
                + "<row cinvcode=\"I001\" cinvname=\"物料A\" icurquantity=\"10\" iavaquantity=\"5\"/></zeroout></msg>";
            Expect("shortage no forecast", StockMsg.ShortageXml(noForecast) == "存货 I001 物料A 现存 10 可用 5");
            string fallback = "<msg><zeroout><zerocaption fcur=\"现存数量\" fava=\"可用数量\" ffor=\"预计可用数量\"/>"
                + "<row cinvcode=\"I001\" cinvname=\"物料A\" fcur=\"10\" fava=\"5\" ffor=\"-2\"/></zeroout></msg>";
            Expect("shortage caption fallback", StockMsg.ShortageXml(fallback) == "存货 I001 物料A 现存 10 可用 5 预计可用 -2");
            string dualCapFallback = "<msg><zeroout><zerocaption fcur=\"现存数量\" fava=\"可用数量\" ffor=\"预计可用数量\" iforquantity=\"Projected\"/>"
                + "<row cinvcode=\"I001\" cinvname=\"物料A\" fcur=\"10\" fava=\"5\" ffor=\"-2\"/></zeroout></msg>";
            Expect("shortage dual cap row fallback", StockMsg.ShortageXml(dualCapFallback) == "存货 I001 物料A 现存 10 可用 5 预计可用 -2");
            string dualCapFixed = "<msg><zeroout><zerocaption ffor=\"预计可用数量\" iforquantity=\"Projected\"/>"
                + "<row cinvcode=\"I001\" cinvname=\"物料A\" icurquantity=\"10\" iavaquantity=\"5\" iforquantity=\"-5\" ffor=\"-2\"/></zeroout></msg>";
            Expect("shortage dual cap fixed wins", StockMsg.ShortageXml(dualCapFixed) == "存货 I001 物料A 现存 10 可用 5 预计可用 -5");
            Expect("shortage empty", StockMsg.ShortageXml("") == "" && StockMsg.ShortageXml("<bad") == "");
        }

        // 核准数量与申请数量差 0.000001 也算超过。
        static void CheckChkWithin()
        {
            StockDom.ChkWithin("1.0", "1");
            StockDom.ChkWithin("", "1");
            try
            {
                StockDom.ChkWithin("1.000001", "1");
            }
            catch (BridgeException ex)
            {
                Expect("chk status", ex.Status == 400);
                return;
            }
            Expect("chk within", false);
        }

        static bool Refused(List<string[]> pairs)
        {
            try
            {
                StockDom.CheckGroups(pairs);
                return false;
            }
            catch (BridgeException)
            {
                return true;
            }
        }

        static Dictionary<string, object> Head(string source, string bus)
        {
            Dictionary<string, object> head = new Dictionary<string, object>();
            head["cSource"] = source;
            head["cBusType"] = bus;
            return head;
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
