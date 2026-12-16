using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 领料申请单（MaterialAppVouch / MaterialAppVouchs，视图 materialappm / materialappd，卡片 0413）。
    // 读取、新增、修改、删除、审核、弃审同调拨申请单走 StockMisc（USERPCO.VoucherCO，单据类型短码 "64"：
    // 测试账套逐个试 Load，只有 64 装出 materialappvouch；传卡片号 0413 时 Load 回 false、Insert 报「未设置对象变量」）；
    // 参照生产订单生成见 MaterialAppGen，参照本单生成材料出库单见 MaterialAppOut。
    // 表头没有仓库（仓库在行上）；审核人 cHandler / dVeriDate；表头 cCloser、表体 cBCloser 是关闭人；
    // 已出库数量在行上 fOutQuantity，材料出库单行 rdrecords11.iMaIDs 指向本单行 AutoID。
    internal static class MaterialApp
    {
        internal const string KindName = "material_app";
        internal const string StType = "64";
        internal const string Card = "0413";
        // 卡片 0413 的缺省显示模板（vouchers.DEF_ID）。
        internal const string VtId = "30718";

        internal static readonly HashSet<string> HeadNames = Names("ddate", "crdcode", "cdepcode", "cpersoncode", "cmemo");
        internal static readonly HashSet<string> BodyNames = Names("cinvcode", "iquantity", "cwhcode", "cassunit",
            "cbatch", "dduedate", "cbmemo");

        // 种类登记（Kinds.StKinds 调用）。关闭 / 打开（整单与按行）走 VoucherClose，Closable 由 VoucherCloseSpec 派生。
        internal static VoucherKind Kind()
        {
            VoucherKind kind = new VoucherKind();
            kind.Name = KindName;
            kind.Title = "领料申请单";
            kind.Family = "st";
            kind.SubId = "ST";
            kind.HeadTable = "MaterialAppVouch";
            kind.IdColumn = "ID";
            kind.CodeColumn = "cCode";
            kind.BodyTable = "MaterialAppVouchs";
            kind.BodyFk = "ID";
            kind.LineIdColumn = "AutoID";
            kind.VerifierColumn = "cHandler";
            kind.VerifyDateColumn = "dVeriDate";
            kind.StType = StType;
            kind.BizObjectId = "";
            kind.SaCard = "";
            kind.VerifySub = "";
            kind.Creatable = true;
            kind.Updatable = true;
            kind.Deletable = true;
            kind.Verifiable = true;
            kind.Closable = VoucherCloseSpec.IsClosable(KindName);
            kind.GenerateFrom = "production_order";
            kind.Sources = new string[] { "production_order" };
            return kind;
        }

        internal static bool Handles(VoucherKind kind)
        {
            return kind != null && kind.Family == "st" && kind.StType == StType;
        }

        static HashSet<string> Names(params string[] names)
        {
            return new HashSet<string>(names, StringComparer.Ordinal);
        }

        // 表头之外的可写列：表头 cdefine1–16，表体 cfree1–10、cdefine22–37。
        internal static bool Allowed(bool head, string low)
        {
            if (head)
            {
                return HeadNames.Contains(low) || Span(low, "cdefine", 1, 16);
            }
            return BodyNames.Contains(low) || Span(low, "cfree", 1, 10) || Span(low, "cdefine", 22, 37);
        }

        static bool Span(string low, string prefix, int from, int to)
        {
            if (low == null || !low.StartsWith(prefix, StringComparison.Ordinal))
            {
                return false;
            }
            int n;
            string rest = low.Substring(prefix.Length);
            if (!int.TryParse(rest, NumberStyles.None, CultureInfo.InvariantCulture, out n)
                || rest != n.ToString(CultureInfo.InvariantCulture))
            {
                return false;
            }
            return n >= from && n <= to;
        }

        // StockMisc.Head 预检附加列：关闭行数、已出库的行数、指向本单的材料出库单行数（与调拨申请单同名，RefuseEdit 共用）。
        internal static string HeadCols()
        {
            return ", cCloser"
                + ", (select count(*) from MaterialAppVouchs b where b.ID=h.ID"
                + " and nullif(ltrim(rtrim(b.cBCloser)), N'') is not null) as closed_lines"
                + ", (select count(*) from MaterialAppVouchs b where b.ID=h.ID and isnull(b.fOutQuantity, 0)<>0) as summed"
                + ", (select count(*) from rdrecords11 r inner join MaterialAppVouchs b on b.AutoID=r.iMaIDs"
                + " where b.ID=h.ID) as down"
                + ", (select count(*) from MaterialAppVouchs b where b.ID=h.ID and isnull(b.iMPoIds, 0)<>0) as mo_lines";
        }

        // 修改前：参照生产订单生成的申请单（表头来源为生产订单或有行带子件 iMPoIds）不能修改——
        // 新增行会丢掉子件关联，改数量、删行与子件的已申请数量 RequisitionQty 对不上（同参照生成的调拨单）。
        internal static void RefuseMoUpdate(VoucherKind kind, Dictionary<string, object> head)
        {
            if (!Handles(kind))
            {
                return;
            }
            bool mo = StockMsg.Col(head, "csource") == MoSource || CoRows.AsId(StockMsg.Col(head, "mo_lines")) > 0;
            if (mo)
            {
                throw new BridgeException(409, "state_mismatch", "参照生产订单生成的领料申请单不能修改，请删除后重新生成");
            }
        }

        internal const string MoSource = "生产订单";

        // 登录前校验（RequestsSpecs.CheckMo 调用）：新增、修改送了表头 ddate、行上 dduedate 时须是 yyyy-MM-dd，
        // 免得格式不对的日期直接交给 USERPCO。空值当作没传。
        internal static void CheckRequest(WorkItem item, string path)
        {
            if (item == null || !Handles(item.Type)
                || (path != "/u8co/v1/vouchers/create" && path != "/u8co/v1/vouchers/update"))
            {
                return;
            }
            CheckDate(item.Head, "ddate", "head");
            object[] lines = item.Lines ?? new object[0];
            for (int i = 0; i < lines.Length; i++)
            {
                CheckDate(lines[i] as Dictionary<string, object>, "dduedate", FieldPath.Item("lines", i));
            }
        }

        internal static void CheckDate(Dictionary<string, object> fields, string low, string at)
        {
            if (fields == null)
            {
                return;
            }
            foreach (KeyValuePair<string, object> kv in fields)
            {
                if (kv.Key == null || kv.Key.ToLowerInvariant() != low || kv.Value == null || kv.Value is DBNull)
                {
                    continue;
                }
                string text = kv.Value as string;
                if (text == null || (text.Trim().Length > 0 && !MfgReq.IsDate(text)))
                {
                    throw BridgeException.BadField(FieldPath.Join(at, kv.Key), "字段 " + kv.Key + " 必须是 yyyy-MM-dd");
                }
            }
        }

        internal static readonly string[] RequiredHead = new string[0];
        internal static readonly string[] RequiredLine = new string[] { "cinvcode", "iquantity" };
    }
}
