using System;

namespace U8Co
{
    // --selftest 的事务内库存 DOM 装载（StockDomLoad）：覆盖全部 ST 单据的视图与卡片映射、SQL 拼接、扩展片段校验、
    // 以及 _extradefine 存在但缺少 voucherextendinfo 关联时的 fail-closed 409。不连库、不建 COM。
    internal static class StockDomLoadSelfTest
    {
        public static void Run()
        {
            CheckKinds();
            CheckSql();
            CheckSafe();
            CheckExtendFailClosed();
            CheckGuard();
            CheckBinnedDropMath();
        }

        static void CheckKinds()
        {
            int count = 0;
            foreach (VoucherKind k in Kinds.All())
            {
                if (k.Family != "st")
                {
                    continue;
                }
                count++;
                Expect("head view " + k.Name, StockDom.ViewName(k.StType, true) != null);
                Expect("body view " + k.Name, StockDom.ViewName(k.StType, false) != null);
                Expect("card " + k.Name, StockDomLoad.CardOf(k) != null);
            }
            Expect("st count", count >= 15);
            Expect("sale_out card", StockDomLoad.CardOf(Kinds.Find("sale_out")) == "0303");
            Expect("other_out card", StockDomLoad.CardOf(Kinds.Find("other_out")) == "0302");
            VoucherKind unknown = new VoucherKind();
            unknown.Name = "unknown_kind";
            Expect("unknown card", StockDomLoad.CardOf(unknown) == null && StockDomLoad.CardOf(null) == null);
        }

        static void CheckSql()
        {
            Expect("head plain", StockDomLoad.HeadSql("32", "kcsaleouth", "", "")
                == "SET NO_BROWSETABLE OFF; select kcsaleouth.*, N'' as editprop from kcsaleouth kcsaleouth where kcsaleouth.id=?");
            Expect("head transfer", StockDomLoad.HeadSql("12", "transm", "", "").IndexOf("as parentscrp", StringComparison.Ordinal) > 0);
            string saleBody = StockDomLoad.BodySql("32", "kcsaleoutb", "", "");
            Expect("body sale_out", saleBody.StartsWith("SET NO_BROWSETABLE OFF; select kcsaleoutb.*,", StringComparison.Ordinal)
                && saleBody.IndexOf("as avaOutQuantity", StringComparison.Ordinal) > 0
                && saleBody.IndexOf("as taskguid, '' as editprop from kcsaleoutb kcsaleoutb where kcsaleoutb.id=? order by kcsaleoutb.autoid", StringComparison.Ordinal) > 0);
            Expect("body pur_in", StockDomLoad.BodySql("01", "zpurrkdtail", "", "").IndexOf("as avaInQuantity", StringComparison.Ordinal) > 0
                && StockDomLoad.BodySql("01", "zpurrkdtail", "", "").IndexOf("as avaOutQuantity", StringComparison.Ordinal) < 0);
            Expect("body other_out", StockDomLoad.BodySql("09", "KCOtherOutB", "", "").IndexOf("as taskguid", StringComparison.Ordinal) > 0
                && StockDomLoad.BodySql("09", "KCOtherOutB", "", "").IndexOf("as avaInQuantity", StringComparison.Ordinal) < 0);
            Expect("body check", StockDomLoad.BodySql("18", "checkd", "", "").IndexOf("as cmanagername", StringComparison.Ordinal) > 0);
            Expect("body plain", StockDomLoad.BodySql("15", "assemd", "", "")
                == "SET NO_BROWSETABLE OFF; select assemd.*, '' as editprop from assemd assemd where assemd.id=? order by assemd.autoid");
            Expect("head ext", StockDomLoad.HeadSql("32", "kcsaleouth", ",chdefine1", "left join t on t.id=kcsaleouth.id")
                == "SET NO_BROWSETABLE OFF; select kcsaleouth.*, N'' as editprop ,chdefine1 from kcsaleouth kcsaleouth left join t on t.id=kcsaleouth.id where kcsaleouth.id=?");
            Expect("pos sql", StockDomLoad.PosSql(true).StartsWith("SET NO_BROWSETABLE OFF; select *, '' as editprop from InvPosition", StringComparison.Ordinal)
                && StockDomLoad.PosSql(true).EndsWith("is null) and RdId=? and cVouchType=?", StringComparison.Ordinal)
                && StockDomLoad.PosSql(false).EndsWith("from InvPosition where RdId=? and cVouchType=?", StringComparison.Ordinal));
        }

        static void CheckSafe()
        {
            Expect("safe empty", AdoXml.SafeExtend(null) == "" && AdoXml.SafeExtend("  ") == "");
            Expect("safe ok", AdoXml.SafeExtend(" ,chdefine1 ") == ",chdefine1");
            Reject("safe semi", 500, "internal", delegate { AdoXml.SafeExtend(",a; drop table x"); });
            Reject("safe dash", 500, "internal", delegate { AdoXml.SafeExtend(",a -- comment"); });
            Reject("safe block", 500, "internal", delegate { AdoXml.SafeExtend(",a /* c */"); });
        }

        static void CheckExtendFailClosed()
        {
            StockDomLoad.CheckExtend("rdrecord32_extradefine", false, "0303", "", "");
            StockDomLoad.CheckExtend("rdrecord32_extradefine", true, "0303", ",chdefine1", "left join rdrecord32_extradefine on 1=1");
            Reject("missing extend row", 409, "state_mismatch", delegate { StockDomLoad.CheckExtend("rdrecord32_extradefine", true, "0303", "", ""); });
            Reject("missing card", 409, "state_mismatch", delegate { StockDomLoad.CheckExtend("rdrecord32_extradefine", true, null, ",chdefine1", "left join t on 1=1"); });
            Reject("missing join", 409, "state_mismatch", delegate { StockDomLoad.CheckExtend("rdrecord32_extradefine", true, "0303", ",chdefine1", ""); });
            Reject("missing fields", 409, "state_mismatch", delegate { StockDomLoad.CheckExtend("rdrecord32_extradefine", false, "0303", "", "left join t on 1=1"); });
        }

        static void CheckGuard()
        {
            Reject("null kind", 500, "internal", delegate { StockDomLoad.Load(null, null, 1, new StockLoaded()); });
            string[] denied = new string[] { "99", "13", "14", "15", "18", "34", "64" };
            for (int i = 0; i < denied.Length; i++)
            {
                string st = denied[i];
                Expect("denied " + st, !StockDomLoad.Proven(st));
                VoucherKind k = new VoucherKind();
                k.StType = st;
                Reject("unproven " + st, 409, "state_mismatch", delegate { StockDomLoad.Load(null, k, 1, new StockLoaded()); });
            }
            string[] allowed = new string[] { "01", "08", "09", "10", "11", "12", "19", "32", "62" };
            for (int i = 0; i < allowed.Length; i++)
            {
                Expect("proven " + allowed[i], StockDomLoad.Proven(allowed[i]));
            }
        }

        static void CheckBinnedDropMath()
        {
            Expect("drop pos blue ok", StockGen.DropPosOk(100m, 2m, 102m));
            Expect("drop pos red ok", StockGen.DropPosOk(100m, -1m, 99m));
            Expect("drop pos drift", !StockGen.DropPosOk(100m, 2m, 100m));
            Expect("drop stock ok", StockGen.DropStockOk(new decimal[] { 10m, 2m, 0m }, new decimal[] { 10m, 2m, 0m }));
            Expect("drop stock qty drift", !StockGen.DropStockOk(new decimal[] { 10m, 2m, 0m }, new decimal[] { 8m, 2m, 0m }));
            Expect("drop stock out drift", !StockGen.DropStockOk(new decimal[] { 10m, 2m, 0m }, new decimal[] { 10m, 0m, 0m }));
            Expect("drop stock in drift", !StockGen.DropStockOk(new decimal[] { 10m, 2m, 1m }, new decimal[] { 10m, 2m, 0m }));
        }

        static void Reject(string name, int status, string code, Action act)
        {
            try
            {
                act();
            }
            catch (BridgeException ex)
            {
                if (ex.Status == status && ex.Code == code)
                {
                    return;
                }
                throw new InvalidOperationException("stock_dom_load " + name + " status=" + ex.Status + " code=" + ex.Code);
            }
            throw new InvalidOperationException("stock_dom_load " + name);
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException("stock_dom_load " + name);
            }
        }
    }
}
