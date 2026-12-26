using System;
using System.Collections.Generic;

namespace U8Co
{
    internal enum CloseEngine
    {
        SaOrder,
        PuItems,
        StVouch
    }

    // 单据关闭 / 打开的逐类型规格表（vouchers/close），可关闭类型的唯一声明处。
    // 生产订单走 MoClose（Usp_MO_Close / Usp_MO_UnClose），由 IsClosable / AllClosableTypes 统一计入。
    internal sealed class VoucherCloseSpec
    {
        public string Type;
        public CloseEngine Engine;
        public bool RowClose;
        public bool RequireVerified;
        public bool VerifyDateRequired;
        // 按行关闭、打开后表头随行：全部行关闭时表头关闭，否则打开。
        public bool HeadFollowsRows;
        public bool WholeOpenRequiresHeadClosed;
        public bool WholeWritesLines;
        public bool WholeEmptyLines;
        public bool AlwaysGateWorkflow;
        public bool ClearClosedAtWhenOpen;
        public string HeadCloserCol;
        public string HeadDateCol;
        public string HeadSysCol;
        public string BodyCloserCol;
        public string LineOrder;
        public string ShapeRule;
        public int Vt;
        public bool RedInit;
        public bool UseStoredPt;
        public string WholeCloseMethod;
        public string WholeOpenMethod;
        public string ItemsCloseMethod;
        public string ItemsOpenMethod;
        public int[] ItemsRefs;
        public string DomLineAttr;
        public string StType;
        // 表头没有审批流列（限额领料单）。
        public bool NoWorkflow;

        static readonly VoucherCloseSpec[] Ordered = BuildList();
        static readonly Dictionary<string, VoucherCloseSpec> Table = Index(Ordered);

        public static VoucherCloseSpec Find(string type)
        {
            if (string.IsNullOrEmpty(type))
            {
                return null;
            }
            VoucherCloseSpec spec;
            return Table.TryGetValue(type, out spec) ? spec : null;
        }

        public static bool IsClosable(string type)
        {
            return type == "production_order" || Find(type) != null;
        }

        public static string[] ComposableTypes()
        {
            string[] names = new string[Ordered.Length];
            for (int i = 0; i < Ordered.Length; i++)
            {
                names[i] = Ordered[i].Type;
            }
            return names;
        }

        public static string[] AllClosableTypes()
        {
            string[] names = new string[Ordered.Length + 1];
            for (int i = 0; i < Ordered.Length; i++)
            {
                names[i] = Ordered[i].Type;
            }
            names[Ordered.Length] = "production_order";
            return names;
        }

        public static string PermKey(string type, string action)
        {
            return "write:" + type + ":" + action;
        }

        static VoucherCloseSpec[] BuildList()
        {
            return new VoucherCloseSpec[]
            {
                SaOrder(),
                Sa("dispatch", 9, true, true, "sa_blue"),
                Sa("sale_return", 10, true, true, "sa_red"),
                SaReturnsApply(),
                SaQuote(),
                PuOrder(),
                PuArrival("arrival", false, "pu_blue"),
                PuArrival("purchase_return", true, "pu_red"),
                PuReq(),
                St("material_app", "64", true),
                St("transfer_request", "62", false),
                StLimit()
            };
        }

        static Dictionary<string, VoucherCloseSpec> Index(VoucherCloseSpec[] list)
        {
            Dictionary<string, VoucherCloseSpec> map = new Dictionary<string, VoucherCloseSpec>(StringComparer.Ordinal);
            for (int i = 0; i < list.Length; i++)
            {
                map[list[i].Type] = list[i];
            }
            return map;
        }

        static VoucherCloseSpec SaOrder()
        {
            VoucherCloseSpec s = Sa("sale_order", 12, true, false, "");
            s.ClearClosedAtWhenOpen = false;
            s.LineOrder = "iRowNo, iSOsID";
            return s;
        }

        static VoucherCloseSpec Sa(string type, int vt, bool rowClose, bool requireVerified, string shape)
        {
            bool isOrder = type == "sale_order";
            VoucherCloseSpec s = new VoucherCloseSpec();
            s.Type = type;
            s.Engine = CloseEngine.SaOrder;
            s.RowClose = rowClose;
            s.RequireVerified = requireVerified;
            s.VerifyDateRequired = true;
            // 组件实测：OrderClose(head, false) 对表头未关闭但部分行关闭的订单报「当前单据没有关闭!」。
            s.WholeOpenRequiresHeadClosed = true;
            s.WholeWritesLines = true;
            s.ClearClosedAtWhenOpen = true;
            s.HeadCloserCol = "cCloser";
            s.HeadDateCol = isOrder ? "dclosedate" : "dhclosedate";
            s.HeadSysCol = isOrder ? "dclosesystime" : "dhclosesystime";
            s.BodyCloserCol = "cSCloser";
            s.LineOrder = "";
            s.ShapeRule = shape;
            s.Vt = vt;
            return s;
        }

        // 退货申请单表头只有关闭人列，没有关闭日期列；是否已审核按审核人判断（同申请单的读取、审核、生单）。
        static VoucherCloseSpec SaReturnsApply()
        {
            VoucherCloseSpec s = Sa(ReturnsApplyRead.KindName, ReturnsApplyRead.SaVt, true, true, "");
            s.HeadDateCol = "";
            s.HeadSysCol = "";
            s.VerifyDateRequired = false;
            s.HeadFollowsRows = true;
            return s;
        }

        static VoucherCloseSpec SaQuote()
        {
            VoucherCloseSpec s = Sa("sale_quote", 21, false, false, "");
            s.WholeWritesLines = false;
            s.HeadDateCol = "";
            s.HeadSysCol = "";
            s.BodyCloserCol = "";
            return s;
        }

        static VoucherCloseSpec PuOrder()
        {
            VoucherCloseSpec s = PuBase("purchase_order", 1, true, "cCloser", "dCloseDate", "cbCloser");
            s.HeadSysCol = "dCloseTime";
            s.ClearClosedAtWhenOpen = false;
            s.UseStoredPt = true;
            s.ItemsCloseMethod = "ClosePOItems";
            s.ItemsOpenMethod = "OpenPOItems";
            s.ItemsRefs = new int[] { 2, 3 };
            s.DomLineAttr = "id";
            return s;
        }

        static VoucherCloseSpec PuArrival(string type, bool redInit, string shape)
        {
            VoucherCloseSpec s = PuBase(type, 2, false, "ccloser", "dclosedate", "cbcloser");
            s.RedInit = redInit;
            s.UseStoredPt = true;
            s.ShapeRule = shape;
            s.ItemsCloseMethod = "CloseArrItems";
            s.ItemsOpenMethod = "OpenArrItems";
            s.ItemsRefs = new int[] { 2 };
            s.DomLineAttr = "autoid";
            return s;
        }

        static VoucherCloseSpec PuReq()
        {
            VoucherCloseSpec s = PuBase("purchase_requisition", 0, true, "cCloser", "dCloseDate", "cbcloser");
            s.HeadSysCol = "dCloseTime";
            s.ClearClosedAtWhenOpen = false;
            // 组件实测：CloseApp / OpenApp 只读写表头 PU_AppVouch.cCloser，不写也不清表体 cbcloser；
            // 表头未关闭时 OpenApp 拒绝「单据…已经被删除或者尚未关闭，不能打开！」。
            s.WholeOpenRequiresHeadClosed = true;
            s.WholeWritesLines = false;
            s.WholeEmptyLines = true;
            s.AlwaysGateWorkflow = true;
            s.ShapeRule = "pu_app";
            s.WholeCloseMethod = "CloseApp";
            s.WholeOpenMethod = "OpenApp";
            s.ItemsCloseMethod = "CloseAppItems";
            s.ItemsOpenMethod = "OpenAppItems";
            s.ItemsRefs = new int[] { 2 };
            s.DomLineAttr = "autoid";
            return s;
        }

        static VoucherCloseSpec PuBase(string type, int vt, bool requireVerified,
            string headCloser, string dateCol, string bodyCloser)
        {
            VoucherCloseSpec s = new VoucherCloseSpec();
            s.Type = type;
            s.Engine = CloseEngine.PuItems;
            s.RowClose = true;
            s.RequireVerified = requireVerified;
            s.WholeOpenRequiresHeadClosed = false;
            s.WholeWritesLines = true;
            s.ClearClosedAtWhenOpen = true;
            s.HeadCloserCol = headCloser;
            s.HeadDateCol = dateCol;
            s.HeadSysCol = "";
            s.BodyCloserCol = bodyCloser;
            s.LineOrder = "";
            s.ShapeRule = "";
            s.Vt = vt;
            s.WholeCloseMethod = "";
            s.WholeOpenMethod = "";
            return s;
        }

        // 限额领料单：只能整单关闭、打开，表体没有关闭人；不要求已审核（U8 没有审核状态）。
        static VoucherCloseSpec StLimit()
        {
            VoucherCloseSpec s = St(StockLimit.KindName, StockLimit.St, false);
            s.WholeOpenRequiresHeadClosed = true;
            s.WholeWritesLines = false;
            s.BodyCloserCol = "";
            s.NoWorkflow = true;
            return s;
        }

        static VoucherCloseSpec St(string type, string stType, bool rowClose)
        {
            VoucherCloseSpec s = new VoucherCloseSpec();
            s.Type = type;
            s.Engine = CloseEngine.StVouch;
            s.RowClose = rowClose;
            s.RequireVerified = false;
            s.WholeOpenRequiresHeadClosed = false;
            s.WholeWritesLines = true;
            s.ClearClosedAtWhenOpen = true;
            s.HeadCloserCol = "cCloser";
            s.HeadDateCol = "";
            s.HeadSysCol = "";
            s.BodyCloserCol = "cBCloser";
            s.LineOrder = "";
            s.ShapeRule = "";
            s.StType = stType;
            return s;
        }
    }
}
