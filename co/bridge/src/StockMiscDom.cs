using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 形态转换单（15）、组装单（13）、拆卸单（14）、调拨申请单（62）、盘点单（18）的字段白名单和新增模板；不合格品记录单、处理单（45 / 46）的名单在 StockScrap。
    // 空模板同调拨：表头、表体视图 where 1=2（AssemM/AssemD、transrequestm/transrequestd、checkm/checkd）。
    // 备注、批号用各表自己的列名（cavmemo / ctvmemo / ccvmemo，cavbatch / ctvbatch / ccvbatch），不做 cmemo 别名。
    internal static partial class StockDom
    {
        static readonly HashSet<string> AvHeadNames = Names("davdate", "cdepcode", "cpersoncode", "cirdcode", "cordcode", "cavmemo");
        // 组装单、拆卸单另收配套件 caccpcode（套件的存货编码，不给时取套件行的存货）。
        static readonly HashSet<string> KitHeadNames = Names("davdate", "cdepcode", "cpersoncode", "cirdcode", "cordcode", "cavmemo",
            "caccpcode");
        static readonly HashSet<string> AvBodyNames = Names("cinvcode", "cwhcode", "bavtype", "igroupno", "iavquantity",
            "cassunit", "cavbatch", "cbmemo", "cposition");
        // 组装单、拆卸单的行没有组号（U8 的视图 groupvouchd / sepvouchd 不带 igroupno，一张单据一个套件）。
        static readonly HashSet<string> KitBodyNames = Names("cinvcode", "cwhcode", "bavtype", "iavquantity",
            "cassunit", "cavbatch", "cbmemo", "cposition");
        static readonly HashSet<string> TrHeadNames = Names("dtvdate", "cowhcode", "ciwhcode", "codepcode", "cidepcode",
            "cordcode", "cirdcode", "cpersoncode", "ctvmemo");
        static readonly HashSet<string> TrBodyNames = Names("cinvcode", "itvquantity", "itvchkquantity", "cassunit",
            "ctvbatch", "cbmemo", "coposcode", "ciposcode");
        static readonly HashSet<string> CvHeadNames = Names("cwhcode", "dcvdate", "dacdate", "cdepcode", "cpersoncode",
            "cirdcode", "cordcode", "ccvmemo");
        static readonly HashSet<string> CvBodyNames = Names("cinvcode", "icvquantity", "icvcquantity", "cassunit",
            "ccvbatch", "ccvreason", "cbmemo", "cposition");

        internal const string AvBefore = "转换前";
        internal const string AvAfter = "转换后";
        internal const string AvKit = "套件";
        internal const string AvPart = "散件";

        static HashSet<string> Names(params string[] names)
        {
            return new HashSet<string>(names, StringComparer.Ordinal);
        }

        static bool MiscType(VoucherKind kind)
        {
            return StockMisc.Handles(kind);
        }

        // Allowed 的前段：调拨单、货位调整单和本文件的三类各走自己的名单；其他类型返回 null，交回 Allowed 往下判断。
        static bool? SpecialField(VoucherKind kind, bool head, string low)
        {
            // 货位调整单（StockDomAdjust.cs）。
            if (PositionAdjust.Handles(kind))
            {
                return AdjustField(head, low);
            }
            if (MiscType(kind))
            {
                return MiscField(kind, head, low);
            }
            if (kind == null || kind.StType != "12")
            {
                return null;
            }
            return head ? TransferHeadField(low) : TransferBodyField(low);
        }

        static bool MiscField(VoucherKind kind, bool head, string low)
        {
            if (MaterialApp.Handles(kind))
            {
                return MaterialApp.Allowed(head, low);
            }
            if (StockLimit.Handles(kind))
            {
                return StockLimit.Allowed(head, low);
            }
            if (MiscNamed(kind.StType, head, low))
            {
                return true;
            }
            if (head)
            {
                return Span(low, "cdefine", 1, 16);
            }
            return Span(low, "cfree", 1, 10) || Span(low, "cdefine", 22, 37);
        }

        static bool MiscNamed(string st, bool head, string low)
        {
            if (!StockScrap.Is(st))
            {
                return MiscSet(st, head).Contains(low);
            }
            return head ? Array.IndexOf(StockScrap.HeadNames, low) >= 0 : StockScrap.BodyField(st, low);
        }

        static HashSet<string> MiscSet(string st, bool head)
        {
            if (st == "15")
            {
                return head ? AvHeadNames : AvBodyNames;
            }
            if (StockMisc.Kit(st))
            {
                return head ? KitHeadNames : KitBodyNames;
            }
            if (st == "62")
            {
                return head ? TrHeadNames : TrBodyNames;
            }
            return head ? CvHeadNames : CvBodyNames;
        }

        internal static IEnumerable<string> MiscMetaNames()
        {
            List<string> all = new List<string>();
            all.AddRange(KitHeadNames);
            all.AddRange(AvBodyNames);
            all.AddRange(TrHeadNames);
            all.AddRange(TrBodyNames);
            all.AddRange(CvHeadNames);
            all.AddRange(CvBodyNames);
            all.AddRange(MaterialApp.HeadNames);
            all.AddRange(MaterialApp.BodyNames);
            all.AddRange(StockScrap.MetaNames());
            all.AddRange(StockLimit.HeadNames);
            all.AddRange(StockLimit.BodyNames);
            return all;
        }

        // 数量列：形态转换 iAVQuantity、调拨申请 iTVQuantity、货位调整 iQuantity、盘点的实盘 iCVCQuantity（账面 iCVQuantity 另填）。
        internal static string MiscQty(VoucherKind kind)
        {
            return StockLimit.Handles(kind) ? StockLimit.QtyCol : MiscCol(kind, "iAVQuantity", "iTVQuantity", "iQuantity", "iCVCQuantity");
        }

        internal static string MiscNum(VoucherKind kind)
        {
            return StockLimit.Handles(kind) ? StockLimit.NumCol : MiscCol(kind, "iAVNum", "iTVNum", "iNum", "iCVCNum");
        }

        // 列名按单据类型 15（组装 13、拆卸 14 同）、62、19、18 的顺序给；领料申请单（64）、不合格品单据与货位调整单同名（iQuantity / iNum）。
        static string MiscCol(VoucherKind kind, string shape, string request, string adjust, string check)
        {
            if (StockMisc.Assem(kind.StType))
            {
                return shape;
            }
            if (StockScrap.Is(kind.StType))
            {
                return adjust;
            }
            switch (kind.StType)
            {
                case "62":
                    return request;
                case PositionAdjust.StType:
                case MaterialApp.StType:
                    return adjust;
            }
            return check;
        }

        internal static object MiscHead(object conn, VoucherKind kind, Dictionary<string, object> fields,
            string maker, string billDate)
        {
            if (fields == null)
            {
                throw new BridgeException(400, "bad_request", "缺少表头");
            }
            object dom = MiscBlank(conn, kind, true);
            try
            {
                List<string> names = DomRows.Schema(dom);
                RequireEdit(names);
                Dictionary<string, string> row = RowMap();
                string vt = MetaFieldsVt.Stamp(conn, kind);
                FillMisc(kind, names, row, maker, vt);
                Overlay(names, row, fields, kind, "head");
                FillMisc(kind, names, row, maker, vt);
                MiscDefaults(conn, kind, names, row, billDate ?? "");
                RequireMiscHead(kind, row);
                Stamp(dom, DomRows.AddRow(dom), row);
                object keep = dom;
                dom = null;
                return keep;
            }
            finally
            {
                ComUtil.Final(dom);
            }
        }

        // vt 是卡片缺省模板（MetaFieldsVt.Stamp）。同表的单据写 cVouchType = 单据类型，不合格品记录单另写来源，盘点写 CheckVouchType=0
        // 和盘点类型 cCVType（StockMisc.PlainCheck）。
        static void FillMisc(VoucherKind kind, List<string> names, Dictionary<string, string> row, string maker,
            string vt)
        {
            Put(names, row, "editprop", "A");
            Put(names, row, "vt_id", vt);
            Put(names, row, "iverifystate", "0");
            Put(names, row, "iswfcontrolled", "0");
            Put(names, row, "cmaker", maker ?? "");
            Put(names, row, "id", "");
            Put(names, row, kind.CodeColumn, "");
            if (StockMisc.SharesTable(kind.StType))
            {
                Put(names, row, "cvouchtype", kind.StType);
                if (kind.StType == StockScrap.RecordSt)
                {
                    Put(names, row, "csource", StockScrap.ManualSource);
                }
            }
            else if (kind.StType == "18")
            {
                Put(names, row, "checkvouchtype", "0");
                Put(names, row, "ccvtype", StockMisc.PlainCheck);
            }
        }

        // 日期缺省取登录日期；收发类别缺省按名称取末级类别（形态转换：转换出库 / 转换入库；盘点：盘盈入库 / 盘亏出库），
        // 账套里没有这个名称就留空（调用方可自己给 cordcode / cirdcode）。组装、拆卸不取缺省收发类别。
        static void MiscDefaults(object conn, VoucherKind kind, List<string> names, Dictionary<string, string> row, string billDate)
        {
            if (StockMisc.Assem(kind.StType))
            {
                PutMissing(names, row, "dAVDate", billDate);
            }
            if (kind.StType == "15")
            {
                PutRd(conn, names, row, "cORdCode", "转换出库", false);
                PutRd(conn, names, row, "cIRdCode", "转换入库", true);
            }
            if (StockMisc.Assem(kind.StType))
            {
                return;
            }
            if (kind.StType == "62")
            {
                PutMissing(names, row, "dTVDate", billDate);
                return;
            }
            if (MaterialApp.Handles(kind) || StockScrap.Is(kind.StType) || StockLimit.Handles(kind))
            {
                PutMissing(names, row, MiscDate(kind.StType), billDate);
                return;
            }
            PutMissing(names, row, "dCVDate", billDate);
            PutMissing(names, row, "dACDate", CellOf(row, Canonical(names, "dCVDate")));
            PutRd(conn, names, row, "cIRdCode", "盘盈入库", true);
            PutRd(conn, names, row, "cORdCode", "盘亏出库", false);
        }

        static void PutRd(object conn, List<string> names, Dictionary<string, string> row, string key, string rdName, bool inward)
        {
            string canon = Canonical(names, key);
            if (canon == null || CellOf(row, canon).Length > 0)
            {
                return;
            }
            string code = Rows.Scalar(conn,
                "select top 1 cRdCode from Rd_Style where cRdName=? and bRdFlag=? and bRdEnd=1 order by cRdCode",
                new object[] { rdName, inward ? 1 : 0 });
            if (code != null && code.Trim().Length > 0)
            {
                row[canon] = code.Trim();
            }
        }

        static void RequireMiscHead(VoucherKind kind, Dictionary<string, string> row)
        {
            string date = MiscDate(kind.StType);
            if (CellOf(row, date).Length == 0 || (MaterialApp.Handles(kind) && !MfgReq.IsDate(CellOf(row, date))))
            {
                throw new BridgeException(400, "bad_request", "单据日期必须是 yyyy-MM-dd");
            }
            StockScrap.RequireWh(kind.StType, CellOf(row, "cOutWhCode"));
            if (StockLimit.Handles(kind))
            {
                StockLimit.RequireNew(CellOf(row, "cPSPCode"), CellOf(row, "Quantity"));
            }
            RequireMiscWh(kind, row);
        }

        // 调拨申请单的转出、转入仓库和盘点单的盘点仓库。
        static void RequireMiscWh(VoucherKind kind, Dictionary<string, string> row)
        {
            if (kind.StType == "62" && CellOf(row, "cOWhCode").Length == 0)
            {
                throw new BridgeException(400, "bad_request", "必须指定转出仓库");
            }
            if (kind.StType == "62" && CellOf(row, "cIWhCode").Length == 0)
            {
                throw new BridgeException(400, "bad_request", "必须指定转入仓库");
            }
            if (kind.StType == "18" && CellOf(row, "cWhCode").Length == 0)
            {
                throw new BridgeException(400, "bad_request", "必须指定盘点仓库");
            }
        }

        static string MiscDate(string st)
        {
            if (StockMisc.Assem(st))
            {
                return "dAVDate";
            }
            switch (st)
            {
                case "62":
                    return "dTVDate";
                case MaterialApp.StType:
                case StockScrap.RecordSt:
                case StockScrap.DisposalSt:
                    return "dDate";
                case StockLimit.St:
                    return StockLimit.DateCol;
            }
            return "dCVDate";
        }

        internal static object MiscBody(object conn, VoucherKind kind, object[] lines, string wh)
        {
            RequireLines(lines);
            object dom = MiscBlank(conn, kind, false);
            try
            {
                List<string> names = DomRows.Schema(dom);
                RequireEdit(names);
                List<Dictionary<string, string>> rows = new List<Dictionary<string, string>>();
                for (int i = 0; i < lines.Length; i++)
                {
                    rows.Add(MiscLine(conn, names, kind, lines[i], i + 1, wh));
                }
                CheckMiscRows(kind, rows);
                for (int i = 0; i < rows.Count; i++)
                {
                    Stamp(dom, DomRows.AddRow(dom), rows[i]);
                }
                object keep = dom;
                dom = null;
                return keep;
            }
            finally
            {
                ComUtil.Final(dom);
            }
        }

        // 新行：行号和各类型的固定值。
        static Dictionary<string, string> MiscRow(List<string> names, VoucherKind kind, int rowNo)
        {
            Dictionary<string, string> row = RowMap();
            Put(names, row, "editprop", "A");
            Put(names, row, "irowno", rowNo.ToString(CultureInfo.InvariantCulture));
            if (StockMisc.Assem(kind.StType))
            {
                Put(names, row, "bcosting", "1");
            }
            if (kind.StType == "15")
            {
                Put(names, row, "igroupno", "1");
            }
            return row;
        }

        static Dictionary<string, string> MiscLine(object conn, List<string> names, VoucherKind kind,
            object raw, int rowNo, string wh)
        {
            Dictionary<string, object> line = raw as Dictionary<string, object>;
            if (line == null)
            {
                throw new BridgeException(400, "bad_request", "表体行不是对象");
            }
            Dictionary<string, string> row = MiscRow(names, kind, rowNo);
            RefuseBoolQty(kind, line);
            Overlay(names, row, line, kind, "lines");
            Put(names, row, "editprop", "A");
            if (CellOf(row, "cInvCode").Length == 0)
            {
                throw new BridgeException(400, "bad_request", "表体行缺少存货");
            }
            if (kind.StType == "18")
            {
                if (CellOf(row, "iCVQuantity").Length > 0)
                {
                    MiscQtyOk(CellOf(row, "iCVQuantity"), true);
                }
                FillBook(conn, names, row, wh);
            }
            MiscLineQty(kind, CellOf(row, MiscQty(kind)));
            // 限额领料单给了计划件数就照用（同修改）；其他类型一律按换算率算。
            bool force = !StockLimit.Handles(kind) || CellOf(row, MiscNum(kind)).Length == 0;
            StockUnits.Apply(conn, names, row, MiscQty(kind), MiscNum(kind), force);
            MiscSecondQty(conn, names, row, kind);
            if (StockScrap.Is(kind.StType))
            {
                StockUnits.FixPrice(names, row);
            }
            if (LineWh(kind) && CellOf(row, "cWhCode").Length == 0)
            {
                throw new BridgeException(400, "bad_request", kind.Title + "每行都要有仓库 cwhcode");
            }
            return row;
        }

        // 第二组数量：盘点的账面 iCVQuantity 补件数；调拨申请的核准数量 iTvChkQuantity 不给时取申请数量（参照生成调拨单按核准数量算），
        // 给了就按 0 或以上核对，再补核准件数 iTVChkNum。
        static void MiscSecondQty(object conn, List<string> names, Dictionary<string, string> row, VoucherKind kind)
        {
            if (kind.StType == "18")
            {
                StockUnits.Apply(conn, names, row, "iCVQuantity", "iCVNum", true);
                ZeroAdjust(names, row);
                return;
            }
            if (kind.StType != "62")
            {
                return;
            }
            string chk = CellOf(row, "iTvChkQuantity");
            if (chk.Length == 0)
            {
                Put(names, row, "iTvChkQuantity", CellOf(row, "iTVQuantity"));
            }
            else
            {
                MiscQtyOk(chk, true);
            }
            ChkWithin(CellOf(row, "iTvChkQuantity"), CellOf(row, "iTVQuantity"));
            StockUnits.Apply(conn, names, row, "iTvChkQuantity", "iTVChkNum", true);
        }

        // 调拨申请：核准数量不能大于申请数量（新增、修改后整行复核都用）。读不出数的交给别处的数量校验。
        internal static void ChkWithin(string chkText, string qtyText)
        {
            decimal chk;
            decimal qty;
            if (StockUnits.Dec(chkText, out chk) && StockUnits.Dec(qtyText, out qty) && StockUnits.QtyOver(chk, qty))
            {
                throw new BridgeException(400, "bad_request", "核准数量不能大于申请数量");
            }
        }

        // 行上必须有仓库的类型。
        internal static bool LineWh(VoucherKind kind)
        {
            return StockMisc.Assem(kind.StType) || StockLimit.Handles(kind);
        }

        // 行数量的校验：限额领料单的计划数量可空可 0，盘点可 0，其余必须大于 0。
        internal static void MiscLineQty(VoucherKind kind, string text)
        {
            if (StockLimit.Handles(kind))
            {
                StockLimit.PlanOk(text);
                return;
            }
            MiscQtyOk(text, kind.StType == "18");
        }

        // 数量是有限数、大于 0（盘点的数量可以是 0）、不超过 1000000000000、最多 6 位小数（API 层同一规则）。
        internal static void MiscQtyOk(string text, bool zeroOk)
        {
            decimal qty;
            if (!StockUnits.Dec(text, out qty) || qty < 0m || (qty == 0m && !zeroOk) || qty > 1000000000000m)
            {
                throw new BridgeException(400, "bad_request", zeroOk ? "盘点数量必须大于或等于 0" : "数量必须大于 0");
            }
            if (decimal.Round(qty, 6) != qty)
            {
                throw new BridgeException(400, "bad_request", "数量最多 6 位小数");
            }
        }

        static void CheckMiscRows(VoucherKind kind, List<Dictionary<string, string>> rows)
        {
            List<string[]> pairs = new List<string[]>();
            for (int i = 0; i < rows.Count; i++)
            {
                if (StockMisc.Assem(kind.StType))
                {
                    pairs.Add(new string[] { CellOf(rows[i], "bAVType"), CellOf(rows[i], "iGroupNO"), CellOf(rows[i], "cInvCode") });
                }
                else if (kind.StType == "18")
                {
                    pairs.Add(new string[] { CheckKey(rows[i]) });
                }
            }
            if (StockMisc.Assem(kind.StType))
            {
                CheckAssem(kind.StType, pairs);
            }
            else if (kind.StType == "18")
            {
                CheckNoDup(pairs);
            }
        }

        // 形态转换：bavtype 只能是「转换前」「转换后」，按 igroupno 成组，每组至少一行转换前、一行转换后。修改后也按整单复核。
        internal static void CheckGroups(List<string[]> pairs)
        {
            Dictionary<string, int> seen = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < pairs.Count; i++)
            {
                string type = pairs[i][0];
                if (type != AvBefore && type != AvAfter)
                {
                    throw new BridgeException(400, "bad_request", "bavtype 只能是「转换前」或「转换后」");
                }
                string group = pairs[i][1];
                int mask;
                seen.TryGetValue(group, out mask);
                seen[group] = mask | (type == AvBefore ? 1 : 2);
            }
            foreach (KeyValuePair<string, int> kv in seen)
            {
                if (kv.Value != 3)
                {
                    throw new BridgeException(400, "bad_request", "形态转换每组（igroupno）都要有转换前和转换后的行");
                }
            }
        }

        static object MiscBlank(object conn, VoucherKind kind, bool head)
        {
            string view = ViewName(kind.StType, head);
            string alias = head ? "m" : "d";
            string sql = "select 'A' as editprop, " + alias + ".* from dbo." + view
                + " " + alias + " with(nolock) where 1=2";
            object dom = DomRows.Blank(conn, sql);
            if (dom == null)
            {
                throw new BridgeException(503, "com_unavailable", "MSXML 未注册");
            }
            return dom;
        }
    }
}
