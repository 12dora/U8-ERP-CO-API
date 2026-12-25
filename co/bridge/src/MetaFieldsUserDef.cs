using System.Collections.Generic;

namespace U8Co
{
    // meta/fields 的 user_defines：本账套的自定义项设置（UserDef_Base、UserDef_Lang）和档案值（UserDefine）。
    // 只照设置读出，不解释任何一项的业务含义。data_source、rel_archive、rel_field 是 U8 的取值来源设置原值；
    // values 只列自定义项档案里登记的值，取自其他档案或单据的项按来源设置另查。
    // 设置同其余字段说明，有效登录即可读；带 values 时另要自定义项档案的查询权限（同 archives/list user_define）。
    internal static class MetaFieldsUserDef
    {
        const string ValueRule = "archive:user_define";

        internal const string DefSql = "SELECT b.cID AS id, b.cClass AS class, b.cItem AS item, b.cDicDbName AS field,"
            + " l.cItemName AS title, b.cType AS type, b.iLength AS len, b.bFixLength AS fix, b.iDecimalDigits AS digits,"
            + " b.bInput AS req, b.bCheckVal AS chk, b.iDataSource AS src, b.cRelArchive AS rel, b.cRelField AS rel_field"
            + " FROM UserDef_Base b LEFT JOIN UserDef_Lang l ON l.cId=b.cID AND l.LocaleID=N'zh-CN'"
            + " WHERE (?=N'' OR b.cClass=?) ORDER BY b.cID";

        internal const string ValueSql = "SELECT v.cID AS id, v.cValue AS v, v.cAlias AS a FROM UserDefine v"
            + " JOIN UserDef_Base b ON b.cID=v.cID WHERE (?=N'' OR b.cClass=?) ORDER BY v.cID, v.cValue";

        public static Dictionary<string, object> Build(WorkContext ctx, MetaFieldsAsk ask)
        {
            if (ask.Values)
            {
                PermCheck.Require(ctx, ValueRule);
            }
            object[] args = new object[] { ask.Class ?? "", ask.Class ?? "" };
            List<Dictionary<string, object>> defs = LineCap.QueryAll(ctx.Conn, DefSql, args);
            List<Dictionary<string, object>> values = ask.Values ? LineCap.QueryAll(ctx.Conn, ValueSql, args) : null;
            Dictionary<string, object> result = new Dictionary<string, object>();
            result["ok"] = true;
            result["user_defines"] = Items(defs, values);
            return result;
        }

        // values 为 null 时各项不带 values。纯函数。
        internal static List<object> Items(List<Dictionary<string, object>> defs, List<Dictionary<string, object>> values)
        {
            Dictionary<string, List<object>> byId = values == null ? null : ById(values);
            List<object> items = new List<object>(defs.Count);
            for (int i = 0; i < defs.Count; i++)
            {
                Dictionary<string, object> item = Item(defs[i]);
                if (byId != null)
                {
                    List<object> own;
                    item["values"] = byId.TryGetValue((string)item["id"], out own) ? own : new List<object>();
                }
                items.Add(item);
            }
            return items;
        }

        static Dictionary<string, object> Item(Dictionary<string, object> row)
        {
            Dictionary<string, object> item = new Dictionary<string, object>();
            item["id"] = CoRows.Col(row, "id");
            item["class"] = CoRows.Col(row, "class");
            item["item"] = CoRows.Col(row, "item");
            item["field"] = CoRows.Col(row, "field");
            item["title"] = CoRows.Col(row, "title");
            item["type"] = CoRows.Col(row, "type");
            item["length"] = Number(row, "len");
            item["fixed_length"] = CoRows.FlagOf(row, "fix");
            item["decimals"] = Number(row, "digits");
            item["required"] = CoRows.FlagOf(row, "req");
            item["check"] = CoRows.FlagOf(row, "chk");
            item["data_source"] = Number(row, "src");
            item["rel_archive"] = CoRows.Col(row, "rel");
            item["rel_field"] = CoRows.Col(row, "rel_field");
            return item;
        }

        static object Number(Dictionary<string, object> row, string name)
        {
            return CoRows.Col(row, name).Length == 0 ? null : (object)GlSql.Int(row, name);
        }

        static Dictionary<string, List<object>> ById(List<Dictionary<string, object>> rows)
        {
            Dictionary<string, List<object>> map = new Dictionary<string, List<object>>();
            for (int i = 0; i < rows.Count; i++)
            {
                string id = CoRows.Col(rows[i], "id");
                List<object> list;
                if (!map.TryGetValue(id, out list))
                {
                    list = new List<object>();
                    map[id] = list;
                }
                Dictionary<string, object> value = new Dictionary<string, object>();
                value["value"] = CoRows.Col(rows[i], "v");
                value["alias"] = CoRows.Col(rows[i], "a");
                list.Add(value);
            }
            return map;
        }
    }
}
