using System;

namespace U8Co
{
    // --selftest 的视图读取部分：哪些类型走视图（ViewRead）、各走哪个线程池和张数上限、查询语句。不连库、不建 COM。
    internal static class ViewReadSelfTest
    {
        static readonly string[] Views = new string[]
        {
            "purchase_order", "arrival", "purchase_return", "arrival_reject", "purchase_requisition",
            "purchase_in", "other_in", "other_out", "stock_opening", "product_in", "material_out", "sale_out",
            "transfer", "shape_change", "assembly", "disassembly", "transfer_request", "stock_check", "material_app",
            "scrap_record", "scrap_disposal"
        };
        static readonly string[] Others = new string[]
        {
            "sale_order", "dispatch", "sale_return", "sale_invoice", "purchase_invoice", "position_adjust", "bom", "nothing"
        };

        public static void Run()
        {
            for (int i = 0; i < Views.Length; i++)
            {
                VoucherKind kind = Kinds.Find(Views[i]);
                Expect("view load " + Views[i], ViewRead.Has(Views[i]) && RouteClass.IsSqlLoad(kind));
            }
            for (int i = 0; i < Others.Length; i++)
            {
                Expect("no view " + Others[i], !ViewRead.Has(Others[i]));
            }
            CheckSql();
        }

        static void CheckSql()
        {
            const string Head = "set no_browsetable off; select *, '' as editprop from ";
            Expect("po head", ViewRead.HeadSql("purchase_order") == Head + "zpurpoheader where poid=?");
            Expect("po body", ViewRead.BodySql("purchase_order") == Head + "zpurpotail where poid=? order by id");
            Expect("return body", ViewRead.BodySql("purchase_return") == Head + "pu_arrbody where id=? order by autoid");
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException("view read selftest: " + name);
            }
        }
    }
}
