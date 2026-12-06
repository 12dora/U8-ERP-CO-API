using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // --selftest 的 vouchers/view 部分：标识符校验与加括号、cDefWhere 安全检查、回执号列、表头版面排序（COY 分行）、
    // 表体列序、值格式化、枚举显示名、模板候选、表体关联列、卡片登记、路由登记。不连库、不建 COM。
    internal static class VoucherViewSelfTest
    {
        public static void Run()
        {
            CheckIdent();
            CheckSql();
            CheckWhere();
            CheckOrder();
            CheckValues();
            CheckBlank();
            CheckEnums();
            CheckCandidates();
            CheckBodyKey();
            CheckRoute();
            VoucherViewSelfTestMore.Run();
            // 自定义项默认标题按账套设置改名（ViewUserDefSelfTest）。
            ViewUserDefSelfTest.Run();
            // 显示模板结构 meta/view（MetaViewSelfTest）。
            MetaViewSelfTest.Run();
        }

        static void CheckIdent()
        {
            Expect("view ident plain", VoucherViewShape.Ident("QM_QProCheckB"));
            Expect("view ident short", VoucherViewShape.Ident("id"));
            string[] bad = new string[] { "", null, "a b", "a]", "dbo.x", "x;--", "名称", new string('a', 129) };
            for (int i = 0; i < bad.Length; i++)
            {
                Expect("view ident bad " + i, !VoucherViewShape.Ident(bad[i]));
            }
            Expect("view quote", VoucherViewShape.Quote("CINVNAME") == "[CINVNAME]");
            bool threw = false;
            try
            {
                VoucherViewShape.Quote("a]b");
            }
            catch (BridgeException ex)
            {
                threw = ex.Status == 500;
            }
            Expect("view quote bad", threw);
            Expect("view code field split", VoucherViewShape.CodeField("cdlcode{##}irowno") == "cdlcode");
            Expect("view code field trim", VoucherViewShape.CodeField(" ccheckcode ") == "ccheckcode");
            Expect("view code field empty", VoucherViewShape.CodeField("") == null);
            Expect("view code field bad", VoucherViewShape.CodeField("a b{##}c") == null);
        }

        static void CheckSql()
        {
            List<string> cols = new List<string> { "ID", "CINVNAME" };
            Expect("view columns", VoucherViewShape.Columns(cols) == "[ID], [CINVNAME]");
            string sql = VoucherViewSql.Select("TOP 1 ", cols, "QM_QProCheckB", "ID", " AND (cvouchtype='QM04')");
            Expect("view select", sql == "SELECT TOP 1 [ID], [CINVNAME] FROM [QM_QProCheckB] WHERE [ID]=? AND (cvouchtype='QM04')");
            string body = VoucherViewSql.Select("TOP (?) ", cols, "QM_QProCheckT", "ID", " ORDER BY [AUTOID]");
            Expect("view select body", body == "SELECT TOP (?) [ID], [CINVNAME] FROM [QM_QProCheckT] WHERE [ID]=? ORDER BY [AUTOID]");
        }

        static void CheckWhere()
        {
            Dictionary<string, ViewCol> cols = Cols("CVOUCHTYPE", "breturnflag", "cflag");
            Expect("view where qm", VoucherViewShape.SafeWhere(" cvouchtype='QM04' ", cols) == "cvouchtype='QM04'");
            string[] good = new string[]
            {
                "cVouchType='05' and breturnflag=0", "cflag=N'AR'", "cflag in ('AR','AP') and cvouchtype is not null",
                "cflag='a''b'", "breturnflag<>1", "(cflag='AR' or cflag='AP') and breturnflag=0", "cflag in('AR')",
                "cflag='(x' or cflag=')'", "not (breturnflag=1)"
            };
            for (int i = 0; i < good.Length; i++)
            {
                Expect("view where good " + i, VoucherViewShape.SafeWhere(good[i], cols) == good[i]);
            }
            string[] bad = new string[]
            {
                null, "  ", "cPBVBillType='01'", "h.cflag='AR'", "cflag='AR'; delete x", "cflag='AR' -- x",
                "cflag='AR' /* x */", "[cflag]='AR'", "cflag=@p", "cflag='AR", "cflag=\"AR\"",
                "cflag='AR' or 1=1 union select 1", "exec('x')", "cflag=1union select 1",
                "1=1) OR (1=1", "cvouchtype='QM04') OR (1=1", "(cflag='AR'", "cflag='AR')", ")cflag='AR'(",
                "cflag(1)='AR'", "cflag ('AR')=1", "((cflag='AR')"
            };
            for (int i = 0; i < bad.Length; i++)
            {
                Expect("view where bad " + i, VoucherViewShape.SafeWhere(bad[i], cols) == null);
            }
            ViewCard card = new ViewCard();
            card.HeadCols = cols;
            card.DefWhere = "cvouchtype='QM04'";
            Expect("view where tail", VoucherView.Where(card) == " AND (cvouchtype='QM04')");
            card.DefWhere = "cvouchtype='QM04'; drop table x";
            Expect("view where tail dropped", VoucherView.Where(card) == "");
            card.DefWhere = "cvouchtype='QM04') OR (1=1";
            Expect("view where tail unbalanced", VoucherView.Where(card) == "");
        }

        // 坐标取自产品检验单默认显示模板的一部分（表头 COY 5782 / 5865 是同一行；TabIndex 不是版面顺序）。
        static void CheckOrder()
        {
            List<ViewItem> head = new List<ViewItem>
            {
                Item("FDISBREAKQUANTITY", 33, 3750, 5865), Item("FDISUBREAKQUANTITY", 32, 45, 5782),
                Item("FREGUBREAKQUANTITY", 34, 7629, 5782), Item("CCHKCONCLUSION", 0, 7560, 2640),
                Item("CCHECKTYPENAME", 1, 120, 780), Item("CCHECKCODE", 2, 3920, 780), Item("CDEFINE14", 101, 3720, 2640),
                Item("chdefine12", 145, 270, 2610), Item("FREGBREAKQUANTITY", 35, 45, 6092)
            };
            Expect("view head order", Names(VoucherViewShape.OrderHead(head)) == "CCHECKTYPENAME,CCHECKCODE,chdefine12,CDEFINE14,"
                + "CCHKCONCLUSION,FDISUBREAKQUANTITY,FDISBREAKQUANTITY,FREGUBREAKQUANTITY,FREGBREAKQUANTITY");
            List<ViewItem> body = new List<ViewItem>
            {
                Item("IDTMETHODB", 14, 3920, 72), Item("CCHKGUIDENAME", 44, 5, 2), Item("CTARGETQJUG", 97, 0, 18),
                Item("FTARGETQTY", 97, 0, 14), Item("CCHKITEMNAME", 43, 3, 1), Item("CSTANDARD", 47, 9, 9)
            };
            Expect("view body order", Names(VoucherViewShape.OrderBody(body))
                == "CCHKITEMNAME,CCHKGUIDENAME,CSTANDARD,FTARGETQTY,CTARGETQJUG,IDTMETHODB");
            List<ViewItem> ties = new List<ViewItem> { Item("b", 1, 0, 0), Item("A", 1, 0, 0), Item("c", 0, 0, 0) };
            Expect("view ties body", Names(VoucherViewShape.OrderBody(ties)) == "c,A,b");
            Expect("view ties head", Names(VoucherViewShape.OrderHead(ties)) == "c,A,b");
        }

        static void CheckValues()
        {
            // { 原文, 列类型, 期望的 JSON 文本（Text 的写法）, 期望的 .NET 类型名 }
            string[][] cases = new string[][]
            {
                new string[] { "21000.000000", "decimal", "21000", "Decimal" },
                new string[] { "0.500", "numeric", "0.5", "Decimal" },
                new string[] { "12.3400", "money", "12.34", "Decimal" },
                new string[] { "1.5E-05", "float", "0.000015", "Decimal" },
                new string[] { "0", "int", "0", "Int64" },
                new string[] { "7538", "bigint", "7538", "Int64" },
                new string[] { "1", "bit", "True", "Boolean" },
                new string[] { "0", "bit", "False", "Boolean" },
                new string[] { "2026-11-30", "datetime", "2026-11-30", "String" },
                new string[] { "2026-11-30 08:15:00", "datetime", "2026-11-30 08:15:00", "String" },
                new string[] { "文本A", "nvarchar", "文本A", "String" },
                new string[] { "AB  ", "nchar", "AB", "String" },
                new string[] { " x ", "nvarchar", " x ", "String" },
                new string[] { "n/a", "int", "n/a", "String" },
                new string[] { "NaN", "float", "NaN", "String" },
                new string[] { "Infinity", "real", "Infinity", "String" }
            };
            for (int i = 0; i < cases.Length; i++)
            {
                object value = VoucherViewShape.Value(cases[i][0], cases[i][1]);
                Expect("view value " + i, value != null && Text(value) == cases[i][2]);
                Expect("view value type " + i, value.GetType().Name == cases[i][3]);
            }
            Expect("view trim", Text(VoucherViewShape.Trim(1.2300m)) == "1.23");
            Expect("view trim zero", Text(VoucherViewShape.Trim(0m)) == "0");
        }

        static void CheckBlank()
        {
            string[][] blank = new string[][]
            {
                new string[] { null, "decimal" }, new string[] { "", "nvarchar" }, new string[] { "   ", "nchar" },
                new string[] { null, "bit" }, new string[] { " ", "bit" }
            };
            for (int i = 0; i < blank.Length; i++)
            {
                Expect("view blank " + i, VoucherViewShape.Value(blank[i][0], blank[i][1]) == null);
            }
        }

        static void CheckEnums()
        {
            Dictionary<string, List<object>> raw = new Dictionary<string, List<object>>();
            raw["QM.IBATCHCHKRESULT"] = new List<object> { EnumItem("0", "文本A"), EnumItem("1", "文本B"), EnumItem("1", "文本C") };
            raw["QM.BOOLEAN"] = new List<object> { EnumItem("True", "示例真"), EnumItem("False", "示例假") };
            Dictionary<string, Dictionary<string, string>> map = VoucherViewShape.EnumNames(raw);
            Dictionary<string, string> result = map["qm.ibatchchkresult"];
            Expect("view enum names", result.Count == 2);
            Expect("view enum first wins", result["1"] == "文本B");
            Expect("view enum display", VoucherViewShape.Display("0", 0L, result) == "文本A");
            Expect("view enum numeric text", VoucherViewShape.Display("1.000000", 1m, result) == "文本B");
            Expect("view enum case", VoucherViewShape.Display("true", true, map["QM.BOOLEAN"]) == "示例真");
            // bit 列：Rows 读出 "1" / "0"，Value 给 bool；编码只有 True / False 时按 bool 的文本找。
            Expect("view enum bit 1", VoucherViewShape.Display("1", true, map["QM.BOOLEAN"]) == "示例真");
            Expect("view enum bit 0", VoucherViewShape.Display("0", false, map["QM.BOOLEAN"]) == "示例假");
            object bit = VoucherViewShape.Value("1", "bit");
            Expect("view enum bit value", VoucherViewShape.Display("1", bit, map["QM.BOOLEAN"]) == "示例真");
            Expect("view enum missing", VoucherViewShape.Display("9", 9L, result) == null);
            Expect("view enum null value", VoucherViewShape.Display(null, null, result) == null);
            Expect("view enum no names", VoucherViewShape.Display("0", 0L, null) == null);
            Expect("view enum empty", VoucherViewShape.EnumNames(null).Count == 0);
        }

        static void CheckCandidates()
        {
            ViewCard card = new ViewCard();
            card.Card = "QM04";
            card.DefVt = 354;
            Dictionary<int, string[]> names = new Dictionary<int, string[]>();
            names[354] = new string[] { "QM04", "示例模板A" };
            names[9001] = new string[] { "qm04", "示例模板B" };
            names[9002] = new string[] { "QM03", "示例模板C" };
            Expect("view vt own", Join(VoucherView.Candidates(card, 9001, names)) == "9001,354");
            Expect("view vt other card", Join(VoucherView.Candidates(card, 9002, names)) == "354");
            Expect("view vt unknown", Join(VoucherView.Candidates(card, 9003, names)) == "354");
            Expect("view vt same", Join(VoucherView.Candidates(card, 354, names)) == "354");
            Expect("view vt none", Join(VoucherView.Candidates(card, 0, names)) == "354");
            card.DefVt = 0;
            Expect("view vt no default", VoucherView.Candidates(card, 0, names).Count == 0);
        }

        static void CheckBodyKey()
        {
            ViewCard card = new ViewCard();
            card.BodyCols = Cols("ID", "AUTOID");
            card.Pk = "id";
            card.BodyFk = "";
            Expect("view body key pk", VoucherViewOut.BodyKey(card) == "ID");
            card.BodyFk = "autoid";
            Expect("view body key fk", VoucherViewOut.BodyKey(card) == "AUTOID");
            card.BodyCols = Cols("CINVNAME");
            Expect("view body key none", VoucherViewOut.BodyKey(card) == null);
        }

        static void CheckRoute()
        {
            string[] qm = new string[] { "qm_incoming_check", "qm_product_check", "qm_incoming_reject", "qm_product_reject" };
            string[] cards = new string[] { "QM03", "QM04", "QM05", "QM06" };
            for (int i = 0; i < qm.Length; i++)
            {
                Expect("view card " + qm[i], VoucherView.Card(Kinds.Find(qm[i])) == cards[i]);
            }
            VoucherKind none = new VoucherKind();
            none.Name = "no_such_kind";
            Expect("view card none", VoucherView.Card(none) == null);
            Expect("view card null", VoucherView.Card(null) == null);
            bool refused = false;
            try
            {
                VoucherView.GuardKind(none);
            }
            catch (BridgeException ex)
            {
                refused = ex.Status == 400 && ex.Message == VoucherView.NoTemplate;
            }
            Expect("view guard", refused);
            Expect("view perm read", PermRegistry.IsRead(VoucherView.Path));
            WorkItem item = new WorkItem();
            item.Path = VoucherView.Path;
            item.Type = Kinds.Find("qm_product_check");
            Expect("view sql read", RouteClass.IsSqlRead(item));
            Expect("view rule", PermRegistry.Find(item) != null);
        }

        static ViewItem Item(string name, int tab, int x, int y)
        {
            ViewItem item = new ViewItem();
            item.Name = name;
            item.Tab = tab;
            item.X = x;
            item.Y = y;
            return item;
        }

        static Dictionary<string, object> EnumItem(string code, string name)
        {
            Dictionary<string, object> d = new Dictionary<string, object>();
            d["code"] = code;
            d["name"] = name;
            return d;
        }

        static Dictionary<string, ViewCol> Cols(params string[] names)
        {
            Dictionary<string, ViewCol> cols = ViewCard.Cols();
            for (int i = 0; i < names.Length; i++)
            {
                ViewCol col = new ViewCol();
                col.Name = names[i];
                col.Type = "nvarchar";
                cols[names[i]] = col;
            }
            return cols;
        }

        static string Names(List<ViewItem> items)
        {
            List<string> names = new List<string>();
            for (int i = 0; i < items.Count; i++)
            {
                names.Add(items[i].Name);
            }
            return string.Join(",", names.ToArray());
        }

        static string Join(List<int> values)
        {
            List<string> parts = new List<string>();
            for (int i = 0; i < values.Count; i++)
            {
                parts.Add(values[i].ToString(CultureInfo.InvariantCulture));
            }
            return string.Join(",", parts.ToArray());
        }

        static string Text(object value)
        {
            return Convert.ToString(value, CultureInfo.InvariantCulture);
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
