using System;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest 的领料申请单部分：类型登记、视图、列表、权限、白名单、材料出库的来源、生单与新增修改的登录前校验、
    // 参照生产订单的申请单不能修改。不连库、不建 COM。
    internal static class MaterialAppSelfTest
    {
        public static void Run()
        {
            VoucherKind app = Kinds.Find(MaterialApp.KindName);
            Expect("app kind", app != null && StockMisc.Handles(app) && MaterialApp.Handles(app));
            CheckKind(app);
            CheckWiring();
            CheckPerm();
            CheckFields(app);
            Expect("app span strict", !MaterialApp.Allowed(true, "cdefine+1") && !MaterialApp.Allowed(true, "cdefine 1")
                && !MaterialApp.Allowed(false, "cfree+2") && MaterialApp.Allowed(false, "cfree10"));
            CheckGenerate();
            CheckDates(app);
            CheckMoUpdate(app);
        }

        static void CheckKind(VoucherKind app)
        {
            Expect("app type", app.StType == "64" && app.VerifierColumn == "cHandler" && app.LineIdColumn == "AutoID");
            Expect("app ops", app.Creatable && app.Updatable && app.Deletable && app.Verifiable && !app.Closable);
            Expect("app source", app.GenerateFrom == "production_order" && app.Sources.Length == 1);
            Expect("app views", StockDom.HeadView(app) == "materialappm" && StockDom.ViewName("64", false) == "materialappd");
        }

        static void CheckWiring()
        {
            ListKind list = ListKinds.Find(MaterialApp.KindName);
            Expect("app list", list != null && !list.HasBodyUfts);
            VoucherKind outKind = Kinds.Find("material_out");
            Expect("out sources", outKind.GenerateFrom == "production_order"
                && Array.IndexOf(outKind.Sources, MaterialApp.KindName) == 1);
        }

        // 行上仓库可空（BOpt），收发类别按可空列控制。
        static void CheckPerm()
        {
            PermRule rule = PermRegistry.ForKey("voucher:" + MaterialApp.KindName);
            Expect("app perm", rule != null);
            bool wh = false;
            bool rd = false;
            for (int i = 0; i < rule.Objs.Length; i++)
            {
                PermObj o = rule.Objs[i];
                wh = wh || (o.Obj == PermObj.Warehouse && o.Mode == PermObj.Body && o.Optional);
                rd = rd || (o.Obj == PermObj.RdStyle && o.Column == "cRdCode" && o.Optional);
            }
            Expect("app perm optional", wh && rd);
        }

        static void CheckFields(VoucherKind app)
        {
            Expect("app head fields", StockDom.MetaAllowed(app, true, "crdcode") && StockDom.MetaAllowed(app, true, "cdefine16"));
            Expect("app line fields", StockDom.MetaAllowed(app, false, "cwhcode") && StockDom.MetaAllowed(app, false, "cdefine37"));
            Expect("app refused", !StockDom.MetaAllowed(app, true, "cwhcode") && !StockDom.MetaAllowed(app, false, "impoids")
                && !StockDom.MetaAllowed(app, false, "foutquantity") && !StockDom.MetaAllowed(app, true, "cdefine01"));
            string[] line = StockMisc.RequiredLine(app);
            Expect("app required", StockMisc.RequiredHead(app).Length == 0 && line.Length == 2 && line[1] == "iquantity");
        }

        static void CheckGenerate()
        {
            Dictionary<string, object> head = new Dictionary<string, object>();
            head["cwhcode"] = "W01";
            MfgGen.CheckAppRequest(head, new object[] { Line("quantity", 1) });
            MfgGen.CheckAppRequest(null, new object[] { Line("quantity", 2) });
            Expect("app gen position refused", Refused(head, Line("cposition", "A1")));
            Dictionary<string, object> bad = new Dictionary<string, object>();
            bad["cinvcode"] = "I0001";
            Expect("app gen head refused", Refused(bad, Line("quantity", 1)));
            Dictionary<string, object> date = new Dictionary<string, object>();
            date["ddate"] = "bad";
            Expect("app gen date refused", Refused(date, Line("quantity", 1)));
            Expect("app gen qty refused", Refused(head, Line("quantity", 1.1234567m)));
        }

        // 新增、修改：表头 ddate、行上 dduedate 不是 yyyy-MM-dd 时登录前 400；空值放行。
        static void CheckDates(VoucherKind app)
        {
            Dictionary<string, object> head = new Dictionary<string, object>();
            head["dDate"] = "2026-01-15";
            Dictionary<string, object> line = new Dictionary<string, object>();
            line["dduedate"] = "";
            Expect("app dates ok", !DateRefused(app, head, line));
            head["dDate"] = "bad-date";
            Expect("app ddate refused", DateRefused(app, head, line));
            head["dDate"] = null;
            line["dDueDate"] = "2026-13-01";
            Expect("app dduedate refused", DateRefused(app, head, line));
        }

        static bool DateRefused(VoucherKind app, Dictionary<string, object> head, Dictionary<string, object> line)
        {
            WorkItem item = new WorkItem();
            item.Type = app;
            item.Head = head;
            item.Lines = new object[] { line };
            try
            {
                MaterialApp.CheckRequest(item, "/u8co/v1/vouchers/update");
                return false;
            }
            catch (BridgeException ex)
            {
                return ex.Status == 400;
            }
        }

        static void CheckMoUpdate(VoucherKind app)
        {
            Dictionary<string, object> head = new Dictionary<string, object>();
            head["csource"] = "";
            head["mo_lines"] = "0";
            MaterialApp.RefuseMoUpdate(app, head);
            head["mo_lines"] = "1";
            Expect("app mo lines refused", MoRefused(app, head));
            head["mo_lines"] = "0";
            head["csource"] = MaterialApp.MoSource;
            Expect("app mo source refused", MoRefused(app, head));
            MaterialApp.RefuseMoUpdate(Kinds.Find("transfer_request"), head);
        }

        static bool MoRefused(VoucherKind app, Dictionary<string, object> head)
        {
            try
            {
                MaterialApp.RefuseMoUpdate(app, head);
                return false;
            }
            catch (BridgeException ex)
            {
                return ex.Status == 409;
            }
        }

        static Dictionary<string, object> Line(string key, object value)
        {
            Dictionary<string, object> line = new Dictionary<string, object>();
            line["source_line_id"] = 1;
            line["quantity"] = 1;
            line[key] = value;
            return line;
        }

        static bool Refused(Dictionary<string, object> head, Dictionary<string, object> line)
        {
            try
            {
                MfgGen.CheckAppRequest(head, new object[] { line });
                return false;
            }
            catch (BridgeException)
            {
                return true;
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
