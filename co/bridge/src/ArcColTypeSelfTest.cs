using System;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest：按列类型校验值（项目额外栏目、批次属性），不连库。
    internal static class ArcColTypeSelfTest
    {
        public static void Run()
        {
            Texts();
            Numbers();
            Others();
        }

        static void Texts()
        {
            ArcColDef text = Of("nvarchar", 8, 0, 0, true);
            Expect("text length", text.Col.Max == 4 && ArcColType.Parse(text, " 文本A ") == "文本A");
            Expect("text null", ArcColType.Parse(text, "") == null);
            Refused("text long", text, "12345");
            Expect("text required", ArcColType.Parse(Of("nvarchar", 8, 0, 0, false), "") == "");
            Expect("varchar", Of("varchar", 8, 0, 0, true).Col.Max == 8);
            Expect("unsupported", Of("uniqueidentifier", 16, 0, 0, true) == null);
        }

        static void Numbers()
        {
            ArcColDef money = Of("decimal", 9, 5, 2, false);
            Expect("decimal", ArcColType.Parse(money, "999.50") == "999.5");
            Refused("decimal scale", money, "1.005");
            Refused("decimal range", money, "1000");
            Refused("number required", money, "");
            Refused("not a number", money, "x");
            Refused("tinyint", Of("tinyint", 1, 3, 0, true), "256");
            Refused("int fraction", Of("int", 4, 10, 0, true), "1.5");
            Expect("float", ArcColType.Parse(Of("float", 8, 53, 0, true), "2.50") == "2.5");
            Refused("decimal low", money, "-1000");
            ArcColDef cash = Of("money", 8, 19, 4, true);
            Expect("money", ArcColType.Parse(cash, "1.2300") == "1.23");
            Refused("money scale", cash, "1.23456");
            Refused("smallmoney range", Of("smallmoney", 4, 10, 4, true), "214748.3648");
            ArcColDef big = Of("bigint", 8, 19, 0, true);
            Expect("bigint", ArcColType.Parse(big, "2147483648") == "2147483648");
            Refused("bigint range", big, "9223372036854775808");
            Expect("fine scale", ArcColType.Parse(Of("decimal", 9, 12, 10, true), "0.0000000001") == "0.0000000001");
            Expect("canonical", ArcColType.Parse(money, "+007.50") == "7.5" && ArcColType.Parse(money, "-0.00") == "0"
                && ArcColType.Parse(money, ".5") == "0.5" && ArcColType.Parse(money, "5.") == "5");
            Refused("lone point", money, ".");
            Refused("exponent", money, "1e2");
            ArcColDef deep = Of("decimal", 17, 38, 30, true);
            Expect("28 places", ArcColType.Parse(deep, "0.0000000000000000000000000001") == "0.0000000000000000000000000001");
            Refused("30 places", deep, "0.000000000000000000000000000001");
            Refused("too many digits", deep, "12345678.1234567890123456789012345");
            Refused("beyond decimal", Of("decimal", 17, 38, 0, true), "100000000000000000000000000000");
            ArcColDef wide = Of("decimal", 17, 38, 0, true);
            Expect("29 digits", ArcColType.Parse(wide, "12345678901234567890123456789") == "12345678901234567890123456789");
            Refused("29 digits over", wide, "79228162514264337593543950336");
            Expect("same decimal", ArcColType.Same(money, "999.50", "999.5") && !ArcColType.Same(money, "999.51", "999.5"));
            Expect("same float", ArcColType.Same(Of("float", 8, 53, 0, true), "1E-05", "0.00001"));
            Expect("same real", ArcColType.Same(Of("real", 4, 24, 0, true), "1.234568", "1.2345678"));
            Expect("same nchar", ArcColType.Same(Of("nchar", 20, 0, 0, true), "A         ", "A")
                && !ArcColType.Same(Of("nvarchar", 20, 0, 0, true), "A ", "A"));
        }

        static void Others()
        {
            ArcColDef day = Of("datetime", 8, 23, 3, true);
            Expect("date", ArcColType.Parse(day, "2000-01-31") == "2000-01-31");
            Expect("date mark", ArcColType.Placeholder(day) == "CONVERT(datetime, ?, 120)");
            Refused("date form", day, "2000/01/31");
            Refused("smalldatetime range", Of("smalldatetime", 4, 16, 0, true), "2079-06-07");
            ArcColDef flag = Of("bit", 1, 1, 0, true);
            Expect("bit", ArcColType.Parse(flag, "1") == "1" && ArcColType.Placeholder(flag) == "?");
            Refused("bit form", flag, "2");
            Expect("quote", ArcColType.Quote("a]b") == "[a]]b]");
        }

        static ArcColDef Of(string type, int bytes, int precision, int scale, bool nullable)
        {
            Dictionary<string, object> row = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            row["col"] = "c1";
            row["type"] = type;
            row["bytes"] = bytes.ToString();
            row["prec"] = precision.ToString();
            row["scale"] = scale.ToString();
            row["nul"] = nullable ? "1" : "0";
            return ArcColType.Of(row, "c1");
        }

        static void Refused(string name, ArcColDef def, string value)
        {
            try
            {
                ArcColType.Parse(def, value);
            }
            catch (BridgeException ex)
            {
                Expect(name, ex.Status == 400);
                return;
            }
            Expect(name, false);
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException("col type " + name);
            }
        }
    }
}
