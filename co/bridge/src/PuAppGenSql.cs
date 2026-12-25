using System;
using System.Collections.Generic;
using System.Text;

namespace U8Co
{
    // 采购订单参照请购单：取请购单表头、表体并核对可参照条件；保存事务里加锁重新核对，保存后核对累计订货数量。
    internal static partial class PuAppGen
    {
        // 事务里重新核对时加在请购单表头、表体上的锁：到提交为止请购单不能被关闭、弃审、修改。
        const string Locked = " with (updlock, holdlock)";
        static readonly string HeadSql = "select a.cCode, a.cVerifier, a.cCloser, a.cChanger, a.cChangVerifier, a.cBusType, a.cPTCode,"
            + " a.cDepCode, a.cPersonCode, a.cMemo" + GenDefines.HeadCols("a") + ","
            + " convert(varchar(5), isnull((select top 1 f.borderrequisitions from pubizflow f"
            + " where f.iflowid=a.iflowid and isnull(f.bFlowProcess,0)=1),1)) as FlowOk"
            + " from PU_AppVouch a{0} where a.ID=?";
        const string ReceivedSql = "select convert(varchar(40), convert(decimal(28,10), isnull(iReceivedQTY,0))) from PU_AppVouchs";

        // 请购单行带到订单行的同名列（zPurpotail 与 PU_AppVouchs 都有）：文本、整数列按文本取，浮点和日期另转。
        static readonly string[] CarryText = new string[]
        {
            "cfree1", "cfree2", "cfree3", "cfree4", "cfree5", "cfree6", "cfree7", "cfree8", "cfree9", "cfree10",
            "cdefine22", "cdefine23", "cdefine24", "cdefine25", "cdefine28", "cdefine29", "cdefine30", "cdefine31",
            "cdefine32", "cdefine33", "cdefine34", "cdefine35", "citem_class", "citemcode", "citemname", "cbmemo",
            "sodid", "csocode", "irowno", "isosid", "iorderdid", "csoordercode", "iorderseq", "planlotnumber", "cfactorycode"
        };
        static readonly string[] CarryFloat = new string[] { "cdefine26", "cdefine27" };
        static readonly string[] CarryDate = new string[] { "cdefine36", "cdefine37" };
        // 0 表示没有需求跟踪、没有上游订单，不写。
        static readonly string[] CarryKind = new string[] { "sotype", "iordertype" };
        static readonly string[] CarryNames = Names();
        static readonly string LineSql = BuildLineSql();

        static string[] Names()
        {
            List<string> names = new List<string>(CarryText);
            names.AddRange(CarryFloat);
            names.AddRange(CarryDate);
            names.AddRange(CarryKind);
            return names.ToArray();
        }

        static string BuildLineSql()
        {
            StringBuilder sql = new StringBuilder("select d.cInvCode, d.cbcloser, d.cexch_name, d.cUnitID,"
                + " convert(varchar(30), convert(money, d.dUfts), 2) as LineUfts,"
                + " convert(varchar(5), isnull(d.bTaxCost,0)) as TaxCost, convert(varchar(10), d.dRequirDate, 23) as Need,"
                + " convert(varchar(5), isnull(i.iGroupType,0)) as GroupType");
            string[] numbers = new string[]
            {
                "fQuantity", "Qty", "fNum", "Num", "fconquantity", "Contract", "iPerTaxRate", "Tax",
                "iOriCost", "OriCost", "iOriTaxCost", "OriTaxCost", "iExchRate", "Rate", "iReceivedQTY", "Received"
            };
            for (int i = 0; i < numbers.Length; i += 2)
            {
                sql.Append(Number(numbers[i], numbers[i + 1]));
            }
            foreach (string name in CarryText)
            {
                sql.Append(", convert(nvarchar(max), d.").Append(name).Append(") as ").Append(name);
            }
            foreach (string name in CarryFloat)
            {
                sql.Append(Number(name, name));
            }
            foreach (string name in CarryDate)
            {
                sql.Append(", convert(varchar(19), d.").Append(name).Append(", 120) as ").Append(name);
            }
            foreach (string name in CarryKind)
            {
                sql.Append(", convert(varchar(10), nullif(d.").Append(name).Append(",0)) as ").Append(name);
            }
            return sql.Append(" from PU_AppVouchs d{0} left join Inventory i on i.cInvCode=d.cInvCode where d.AutoID=? and d.ID=?").ToString();
        }

        static string Number(string column, string alias)
        {
            return ", convert(varchar(40), convert(decimal(28,10), d." + column + ")) as " + alias;
        }

        // 全部来源的行（按请求顺序），表头缺省已写进 head。
        internal static List<PuAppGenLine> Load(WorkContext ctx, GenSource[] sources, Dictionary<string, string> head)
        {
            List<PuAppGenLine> lines = new List<PuAppGenLine>();
            GenSources.Each(ctx.Item, sources, delegate(GenSource one)
            {
                Dictionary<string, object> app = LoadHead(ctx.Conn, one.Id, "");
                if (lines.Count == 0)
                {
                    FillHead(head, app);
                }
                EachLine(one.Lines, delegate(int i)
                {
                    PuAppGenLine line = LineOf(one.Lines[i]);
                    line.Code = CoRows.Col(app, "cCode");
                    line.Row = LoadRow(ctx.Conn, one.Id, line.AutoId, "");
                    lines.Add(line);
                });
            });
            FillCurrency(head, lines, ctx.HomeCurrency, AccOption.Bool(ctx.Conn, "PU", CurrencyOption, false));
            bool price = AccOption.Bool(ctx.Conn, "PU", PriceOption, false);
            bool lookup = AccOption.Bool(ctx.Conn, "PU", LookupOption, false);
            int at = 0;
            GenSources.Each(ctx.Item, sources, delegate(GenSource one)
            {
                EachLine(one.Lines, delegate(int i)
                {
                    PuAppGenLine line = lines[at++];
                    line.Lookup = lookup && !HasPrice(line.Fields);
                    line.OwnTax = PuFields.Has(line.Fields, "ipertaxrate");
                    FillLine(line, head, ctx.HomeCurrency, price);
                });
            });
            return lines;
        }

        static Dictionary<string, object> LoadHead(object conn, int id, string hint)
        {
            Dictionary<string, object> row = Rows.One(conn, HeadSql.Replace("{0}", hint), new object[] { id });
            if (row == null)
            {
                throw new BridgeException(404, "not_found", "单据不存在");
            }
            string why = Refusal(row);
            if (why != null)
            {
                throw new BridgeException(409, "state_mismatch", why);
            }
            return row;
        }

        // 请购单不能参照的原因；可以参照时 null。
        internal static string Refusal(Dictionary<string, object> row)
        {
            if (CoRows.Col(row, "cVerifier").Length == 0)
            {
                return "单据未审核";
            }
            if (CoRows.Col(row, "cChanger").Length > 0 && CoRows.Col(row, "cChangVerifier").Length == 0)
            {
                return "请购单变更后未审核";
            }
            if (CoRows.Col(row, "cCloser").Length > 0)
            {
                return "单据已关闭";
            }
            string bus = CoRows.Col(row, "cBusType");
            if (bus.Length > 0 && bus != PuAppFields.Bus)
            {
                return "只支持普通采购的请购单";
            }
            return CoRows.FlagOf(row, "FlowOk") ? null : "请购单的业务流程不允许采购订单参照请购单";
        }

        static Dictionary<string, object> LoadRow(object conn, int id, int autoId, string hint)
        {
            Dictionary<string, object> row = Rows.One(conn, LineSql.Replace("{0}", hint), new object[] { autoId, id });
            if (row == null)
            {
                throw BridgeException.BadField("lines.source_line_id", "明细行不存在");
            }
            string why = LineRefusal(row);
            if (why != null)
            {
                throw new BridgeException(409, "state_mismatch", why);
            }
            return row;
        }

        // 请购单行不能参照的原因；可以参照时 null。
        internal static string LineRefusal(Dictionary<string, object> row)
        {
            if (CoRows.Col(row, "cbcloser").Length > 0)
            {
                return "请购单行已关闭";
            }
            return PuInv.Num(CoRows.Col(row, "Contract")) != 0m ? "请购单行已生成合同，不能再参照生成采购订单" : null;
        }

        // 取数之后行被改过（行版本不同）时已算好的订单行作废。
        internal static void RequireSame(PuAppGenLine line, Dictionary<string, object> now)
        {
            if (CoRows.Col(now, "LineUfts") != CoRows.Col(line.Row, "LineUfts"))
            {
                throw new BridgeException(409, "state_mismatch", "请购单行已被修改，请重新读取后再生成");
            }
        }

        // 保存事务里、调用 U8 之前：加锁重读每张来源的表头和所选行，按 Load 的同一套条件核对，并取累计订货数量作基准。
        internal static void Relock(WorkContext ctx, GenSource[] sources, List<PuAppGenLine> lines)
        {
            int at = 0;
            GenSources.Each(ctx.Item, sources, delegate(GenSource one)
            {
                LoadHead(ctx.Conn, one.Id, Locked);
                EachLine(one.Lines, delegate(int i)
                {
                    PuAppGenLine line = lines[at++];
                    Dictionary<string, object> now = LoadRow(ctx.Conn, one.Id, line.AutoId, Locked);
                    RequireSame(line, now);
                    line.Received = PuInv.Num(CoRows.Col(now, "Received"));
                });
            });
        }

        // 保存后、提交前：U8 应把本次数量加进请购单行的累计订货数量。
        internal static void RequireReceived(object conn, List<PuAppGenLine> lines)
        {
            for (int i = 0; i < lines.Count; i++)
            {
                decimal now = PuInv.Num(Rows.Scalar(conn, ReceivedSql + " where AutoID=?", new object[] { lines[i].AutoId }));
                if (!StockUnits.QtySame(now - lines[i].Received, lines[i].Qty))
                {
                    throw new BridgeException(409, "u8_rejected", "U8 没有按预期回写请购单累计订货数量");
                }
            }
        }
    }
}
