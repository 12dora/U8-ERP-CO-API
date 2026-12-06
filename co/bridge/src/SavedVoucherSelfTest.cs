using System;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest：保存之后认新单（SavedVoucher）。只跑不连库的部分。
    // 要点：按主键读回单号并带本类型条件（发货单 / 退货单同表同编号；蓝字发票不能认成红字）；兜底只在调用前最大主键之后、
    // 本类型、本制单人里恰好一张，不按保存前的建议单号找；类型不符的 504 带 detail.reason=type_mismatch。
    internal static class SavedVoucherSelfTest
    {
        public static void Run()
        {
            ReadById();
            InvoiceCond();
            FallbackShape();
            PickOne();
            MakerFromKind();
            IdSource();
            ResolveBranches();
            MismatchDetail();
        }

        static void ReadById()
        {
            string blue = "(h.cVouchType = N'05' AND " + ListKinds.BlueDispatch + ")";
            string red = "(h.cVouchType = N'05' AND " + ListKinds.RedDispatch + ")";
            Expect("saved read dispatch", SavedVoucher.ReadSql(ListKinds.Find("dispatch"))
                == "SELECT CONVERT(nvarchar(60), h.cDLCode) AS code, CASE WHEN " + blue
                + " THEN 1 ELSE 0 END AS own FROM DispatchList h WHERE h.DLID=?");
            Expect("saved read return", SavedVoucher.ReadSql(ListKinds.Find(SaleReturn.KindName)).IndexOf(red, StringComparison.Ordinal) > 0);
            // 没有任何类型条件的类型（销售订单单表单类型）：恒属于本类型。
            Expect("saved read order", SavedVoucher.ReadSql(ListKinds.Find("sale_order"))
                == "SELECT CONVERT(nvarchar(60), h.cSOCode) AS code, CASE WHEN 1=1 THEN 1 ELSE 0 END AS own"
                + " FROM SO_SOMain h WHERE h.ID=?");
            Expect("saved max", SavedVoucher.MaxSql(ListKinds.Find("dispatch"))
                == "SELECT CONVERT(varchar(20), ISNULL(MAX(h.DLID), 0)) AS n FROM DispatchList h WITH (NOLOCK)");
            // 走 SavedVoucher 的保存路径用到的类型都要有列表定义（表头表、主键、单号列），否则 Resolve 报 500。
            string[] used = new string[] { "sale_order", "dispatch", SaleReturn.KindName, "sale_invoice" };
            for (int i = 0; i < used.Length; i++)
            {
                Expect("saved kind " + used[i], ListKinds.Find(used[i]) != null);
            }
        }

        // 蓝字发票：列表定义不分红蓝（sale_invoice 列表两种都列），保存核对另加蓝字条件；不改列表的条件。
        static void InvoiceCond()
        {
            ListKind inv = ListKinds.Find("sale_invoice");
            Expect("saved invoice list cond untouched", !inv.Has(ListKind.Cond));
            Expect("saved invoice cond", SavedVoucher.TypeCond(inv) == "(" + SavedVoucher.BlueInvoice + ")");
            Expect("saved invoice blue", SavedVoucher.BlueInvoice.IndexOf("ISNULL(h.bReturnFlag, 0) = 0", StringComparison.Ordinal) >= 0
                && SavedVoucher.BlueInvoice.IndexOf("h.cVouchType IN (N'26', N'27')", StringComparison.Ordinal) >= 0);
            Expect("saved read invoice", SavedVoucher.ReadSql(inv)
                == "SELECT CONVERT(nvarchar(60), h.cSBVCode) AS code, CASE WHEN (" + SavedVoucher.BlueInvoice
                + ") THEN 1 ELSE 0 END AS own FROM SaleBillVouch h WHERE h.SBVID=?");
        }

        static void FallbackShape()
        {
            SavedAsk ask = new SavedAsk();
            ask.KindName = "dispatch";
            ask.MaxBefore = 7;
            ask.Maker = "张三";
            List<object> args = new List<object>();
            args.Add(ask.MaxBefore);
            string sql = SavedVoucher.FallbackSql(ListKinds.Find("dispatch"), ask, args);
            Expect("saved fallback dispatch", sql == "SELECT TOP 2 CONVERT(varchar(20), h.DLID) AS id FROM DispatchList h WITH (READPAST)"
                + " WHERE h.DLID>? AND (h.cVouchType = N'05' AND " + ListKinds.BlueDispatch + ") AND h.cMaker=? ORDER BY h.DLID");
            Expect("saved fallback args", args.Count == 2 && (int)args[0] == 7 && (string)args[1] == "张三");
            // 没有单号收窄：兜底从不按单号找。
            Expect("saved fallback no code", sql.IndexOf("cDLCode", StringComparison.Ordinal) < 0);
            // 读不到制单人时不收窄制单人。
            ask.Maker = "";
            args = new List<object>();
            args.Add(0);
            sql = SavedVoucher.FallbackSql(ListKinds.Find("sale_invoice"), ask, args);
            Expect("saved fallback invoice", sql == "SELECT TOP 2 CONVERT(varchar(20), h.SBVID) AS id FROM SaleBillVouch h WITH (READPAST)"
                + " WHERE h.SBVID>? AND (" + SavedVoucher.BlueInvoice + ") ORDER BY h.SBVID" && args.Count == 1);
            Expect("saved lock wait", SavedVoucher.FallbackWaitMs > 0 && SavedVoucher.FallbackWaitMs <= 10000
                && SavedVoucher.LockTimeoutSql.IndexOf("@@LOCK_TIMEOUT", StringComparison.Ordinal) > 0);
        }

        // 兜底恰好一张才认。
        static void PickOne()
        {
            List<Dictionary<string, object>> rows = new List<Dictionary<string, object>>();
            Expect("saved pick none", SavedVoucher.Pick(rows) == 0 && SavedVoucher.Pick(null) == 0);
            rows.Add(Row("1000000002"));
            Expect("saved pick one", SavedVoucher.Pick(rows) == 1000000002);
            rows.Add(Row("1000000003"));
            Expect("saved pick two", SavedVoucher.Pick(rows) == 0);
        }

        // 制单人属性名取自列表定义的制单人列（去掉 h.），不写死 cMaker。
        static void MakerFromKind()
        {
            Expect("saved maker dispatch", SavedVoucher.MakerAttr(ListKinds.Find("dispatch")) == "cMaker");
            Expect("saved maker invoice", SavedVoucher.MakerAttr(ListKinds.Find("sale_invoice")) == "cMaker");
            Expect("saved maker other col", SavedVoucher.MakerAttr(ListKinds.Find("purchase_invoice")) == "cPBVMaker");
            Expect("saved maker none", SavedVoucher.MakerAttr(null) == "" && SavedVoucher.MakerOf(ListKinds.Find("dispatch"), null) == "");
        }

        static void IdSource()
        {
            Expect("saved id slot", SavedVoucher.IdOf("1000000002", null, "DLID") == 1000000002);
            Expect("saved id int", SavedVoucher.IdOf(12, null, "") == 12);
            Expect("saved id none", SavedVoucher.IdOf("", null, "DLID") == 0 && SavedVoucher.IdOf(null, null, null) == 0);
            SavedAsk ask = SavedVoucher.Ask("dispatch", "1000000002", null, "DLID", 5);
            Expect("saved ask slot", ask.Id == 1000000002 && ask.Source == "slot" && ask.MaxBefore == 5 && ask.Maker.Length == 0);
            ask = SavedVoucher.Ask("dispatch", "", null, "DLID", -1);
            Expect("saved ask none", ask.Id == 0 && ask.Source.Length == 0 && ask.MaxBefore == -1);
            ask.SavedCode = "FH000001";
            ask.Source = "fallback";
            Expect("saved note", SavedVoucher.Note(ask, 1000000002) == "新单 dispatch 1000000002 FH000001（主键来自 fallback）");
        }

        // 不连库能走到的分支：没有列表定义 500；Save 没给主键且没取到下界时不兜底，409（不碰连接）。
        static void ResolveBranches()
        {
            SavedAsk ask = new SavedAsk();
            ask.KindName = "no_such_kind";
            Expect("saved resolve no kind", Code(ask) == "500 internal");
            ask = SavedVoucher.Ask("dispatch", "", null, "DLID", -1);
            Expect("saved resolve no id", Code(ask) == "409 u8_rejected" && ask.Source == "fallback");
        }

        static string Code(SavedAsk ask)
        {
            try
            {
                SavedVoucher.Resolve(null, ask);
                return "ok";
            }
            catch (BridgeException ex)
            {
                return ex.Status + " " + ex.Code;
            }
        }

        // EditMsg 回读类型不符：504 outcome_unknown，detail 带 reason、id（API 透传，调用方据此不重投）。
        static void MismatchDetail()
        {
            BridgeException wrong = new BridgeException(400, "bad_request", "该单据是退货单（红字发货单），请用 type=sale_return");
            BridgeException ex = EditMsg.Mismatch(wrong, 1000000002);
            Expect("saved mismatch status", ex.Status == 504 && ex.Code == "outcome_unknown");
            Expect("saved mismatch detail", ex.Detail != null && (string)ex.Detail["reason"] == VoucherScope.Reason
                && (int)ex.Detail["id"] == 1000000002 && VoucherScope.Reason == "type_mismatch");
            Expect("saved mismatch text", ex.Message.IndexOf(wrong.Message, StringComparison.Ordinal) > 0);
        }

        static Dictionary<string, object> Row(string id)
        {
            Dictionary<string, object> row = new Dictionary<string, object>();
            row["id"] = id;
            return row;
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
