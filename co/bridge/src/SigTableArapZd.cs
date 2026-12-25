namespace U8Co
{
    // 应收 / 应付无界面制单引擎（ArapZdEngine）调用的 U8 组件：U8ApVoucher、UfDbKit，以及往来公共对象上的 Pubzz。
    // 实参个数与按引用下标对照类型库（U8ApVoucher.dll、USDbKit.dll）。
    internal static class SigTableArapZd
    {
        public static SigNeed[] Rows()
        {
            string route = Requests.ArapVoucherPath;
            const string Vp = "U8ApVoucher.Voucher_Proc";
            const string Item = "U8ApVoucher.clsZD";
            const string Db = "UfDbKit.UfDatabase";
            return new SigNeed[]
            {
                SigTable.NeedRow("arap-zd", route, Vp, "init", "callref 10 ref=2,3,5,6,7,8 tail=0"),
                SigTable.NeedRow("arap-zd", route, Vp, "AP_ZD", "callref 3 ref=0,2 tail=0"),
                SigTable.NeedRow("arap-zd", route, Vp, "ProcessMessage", "get 0"),
                SigTable.NeedRow("arap-zd", route, Vp, "Pubzz", "get 0"),
                SigTable.NeedRow("arap-zd", route, "U8ApVoucher.clsZDList", "Add", "callref 1 ref=0 tail=0"),
                SigTable.NeedRow("arap-zd", route, Item, "cProcStyle", "set 1"),
                SigTable.NeedRow("arap-zd", route, Item, "cCancelNo", "set 1"),
                SigTable.NeedRow("arap-zd", route, Item, "CVouchId", "set 1"),
                SigTable.NeedRow("arap-zd", route, Item, "cProcSign", "set 1"),
                SigTable.NeedRow("arap-zd", route, Item, "cPH", "set 1"),
                SigTable.NeedRow("arap-zd", route, Item, "cPzlb", "set 1"),
                SigTable.NeedRow("arap-zd", route, Item, "dBillDate", "set 1"),
                SigTable.NeedRow("arap-zd", route, Item, "cDwCode", "set 1"),
                SigTable.NeedRow("arap-zd", route, Item, "bIncludeEP", "set 1"),
                SigTable.NeedRow("arap-zd", route, Item, "cFlag", "set 1"),
                SigTable.NeedRow("arap-zd", route, Db, "OpenDatabase", "call 4 tail=0"),
                SigTable.NeedRow("arap-zd", route, Db, "oClose", "call 0 tail=0"),
                SigTable.NeedRow("arap-zd", route, "UFAPBO.clsPub_AP", "Pubzz", "call 0 tail=0"),
            };
        }
    }
}
