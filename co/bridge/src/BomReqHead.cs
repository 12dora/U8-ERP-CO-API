using System;
using System.Collections.Generic;

namespace U8Co
{
    // BomReq 的表头部分：清单类型和各字段的取值。
    internal static partial class BomReq
    {
        const int IdentMax = 20;
        const int IdentDescMax = 60;

        // bom_type 缺省 1。替代 BOM 必须有 ident_code，不收版本号、版本说明和生效日期；标准 BOM 不收标识。
        static void ReadType(BomAsk ask, Dictionary<string, object> head)
        {
            object type = MfgReq.Raw(head, TypeKey);
            ask.Type = type == null ? BomAsk.Standard : Int(type, TypeKey, BomAsk.Standard, BomAsk.Alternate);
            bool alternate = ask.Type == BomAsk.Alternate;
            string key = Array.Find(alternate ? StandardOnly : AlternateOnly,
                delegate(string name) { return MfgReq.Raw(head, name) != null; });
            if (key != null)
            {
                throw WrongType(key, ask.Type);
            }
            ask.Ident = Str(head, "ident_code", IdentMax, alternate);
        }

        internal static BridgeException WrongType(string key, int type)
        {
            return BridgeException.BadField(key, (type == BomAsk.Alternate ? "替代 BOM 没有 " : "标准 BOM 没有 ") + key);
        }

        static void ReadHead(BomAsk ask, Dictionary<string, object> head)
        {
            if (MfgReq.Raw(head, "ident_desc") != null)
            {
                ask.Head["ident_desc"] = Str(head, "ident_desc", IdentDescMax, false);
            }
            if (MfgReq.Raw(head, "version_desc") != null)
            {
                ask.Head["version_desc"] = Str(head, "version_desc", 255, false);
            }
            if (MfgReq.Raw(head, "eff_date") != null)
            {
                ask.Head["eff_date"] = Date(head, "eff_date");
            }
            object scrap = MfgReq.Raw(head, "parent_scrap");
            if (scrap != null)
            {
                ask.Head["parent_scrap"] = Rate(scrap, "parent_scrap");
            }
        }
    }
}
