using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 供应商存货调价单 vendor_price_adjust（卡片 pu03，PU_PriceJustMain / PU_PriceJustDetail）的请求字段。
    // 表体一行一种调价方式 operationtype：0 新增价格、1 变价（改 ipriceid 指的价格行）、2 删除价格行。1、2 必须带 ipriceid
    // （Ven_Inv_Price.Autoid，见 reports/price_list 的 id），未给的字段取自该价格行；2 只收备注和自定义项。
    // overwrite：新增、修改、审核时 U8 客户端会问「是否覆盖」的场合，true 表示确认覆盖。
    internal static class PuPriceReq
    {
        internal const string KindName = "vendor_price_adjust";
        internal const string OverwriteKey = "overwrite";
        internal const string OpAdd = "0";
        internal const string OpChange = "1";
        internal const string OpDelete = "2";
        internal const string HeadExact = "ddate,cpersoncode,cdepcode,cmainmemo,btaxcost,isupplytype";
        internal const string LineExact = "operationtype,ipriceid,cvencode,cinvcode,dstartdate,denddate,bsales,fminquantity,"
            + "iunitprice,itaxunitprice,itaxrate,cexch_name,ctermcode,cbodymemo,bendpricelist";
        internal static readonly string[] RequiredLines = new string[] { "cvencode", "cinvcode" };
        // 数值字段不收布尔：true 会被当成 1（例如指到价格行 1）。开关字段 btaxcost、bsales、bendpricelist 收。
        const string Numbers = "operationtype,ipriceid,isupplytype,fminquantity,iunitprice,itaxunitprice,itaxrate";
        const decimal QtyMax = 1000000000000m;

        // 种类登记（Kinds.PuKinds 调用）。审核时 U8 组件写供应商存货价格表 Ven_Inv_Price。
        internal static VoucherKind Kind()
        {
            VoucherKind kind = new VoucherKind();
            kind.Name = KindName;
            kind.Title = "供应商存货调价单";
            kind.Family = "pu";
            kind.SubId = "PU";
            kind.HeadTable = "PU_PriceJustMain";
            kind.IdColumn = "id";
            kind.CodeColumn = "ccode";
            kind.BodyTable = "PU_PriceJustDetail";
            kind.BodyFk = "id";
            kind.LineIdColumn = "autoid";
            kind.VerifierColumn = "cverifier";
            kind.VerifyDateColumn = "dverifydate";
            kind.StType = "";
            kind.BizObjectId = "";
            kind.SaCard = "";
            kind.GenerateFrom = "";
            kind.Sources = new string[0];
            kind.Verifiable = true;
            kind.VerifySub = "";
            kind.Creatable = true;
            kind.Deletable = true;
            kind.Updatable = true;
            return kind;
        }

        internal static bool Is(VoucherKind kind)
        {
            return kind != null && kind.Name == KindName;
        }

        // 登录前（Requests.ApplyPayload）和运行时各取一次；别的类型带这个键 400。
        internal static bool Overwrite(Dictionary<string, object> body, VoucherKind kind)
        {
            object raw = Requests.Field(body, OverwriteKey);
            if (raw == null)
            {
                return false;
            }
            if (!Is(kind))
            {
                throw BridgeException.BadField(OverwriteKey, "只有供应商存货调价单收 " + OverwriteKey);
            }
            if (!(raw is bool))
            {
                throw BridgeException.BadField(OverwriteKey, OverwriteKey + " 必须是布尔");
            }
            return (bool)raw;
        }

        internal static bool Allowed(string key, bool head)
        {
            if (head)
            {
                return PuAppFields.Listed(key, HeadExact) || PuAppFields.Span(key, "cdefine", 1, 16);
            }
            return PuAppFields.Listed(key, LineExact) || PuAppFields.Span(key, "cfree", 1, 10)
                || PuAppFields.Span(key, "cdefine", 22, 37);
        }

        public static Dictionary<string, string> Head(Dictionary<string, object> raw)
        {
            Dictionary<string, string> head = Map(raw ?? new Dictionary<string, object>(), true, false);
            if (head.ContainsKey("ddate"))
            {
                PuAppFields.Date(head["ddate"], "单据日期不正确", "head.ddate");
            }
            Whole(head, "btaxcost", 0, 1, "head.");
            Whole(head, "isupplytype", 1, 4, "head.");
            return head;
        }

        public static List<Dictionary<string, string>> CreateLines(object[] lines)
        {
            if (lines == null || lines.Length < 1 || lines.Length > LineCap.MaxLines)
            {
                throw BridgeException.BadField("lines", LineCap.Between(1));
            }
            List<Dictionary<string, string>> list = new List<Dictionary<string, string>>();
            for (int i = 0; i < lines.Length; i++)
            {
                list.Add(At(i, lines[i], delegate(object raw)
                {
                    Dictionary<string, string> line = Map(raw, false, false);
                    CheckNew(line);
                    return line;
                }));
            }
            return list;
        }

        // 修改的行操作：add / update / delete，line_id 是 PU_PriceJustDetail.autoid。
        public static List<PuOp> Ops(object[] lines)
        {
            List<PuOp> list = new List<PuOp>();
            if (lines == null)
            {
                return list;
            }
            if (lines.Length > LineCap.MaxLines)
            {
                throw BridgeException.BadField("lines", LineCap.Between(1));
            }
            for (int i = 0; i < lines.Length; i++)
            {
                list.Add(At(i, lines[i], OneOp));
            }
            return list;
        }

        static Dictionary<string, string> Map(object raw, bool head, bool lineOp)
        {
            foreach (KeyValuePair<string, object> pair in raw as Dictionary<string, object>
                ?? new Dictionary<string, object>())
            {
                string key = (pair.Key ?? "").ToLowerInvariant();
                PuAppFields.RefuseBool(pair.Value, head, pair.Key, Numbers);
            }
            return PuAppFields.Map(raw, head, lineOp, Allowed);
        }

        static T At<T>(int index, object raw, Func<object, T> read)
        {
            try
            {
                return read(raw);
            }
            catch (BridgeException ex)
            {
                throw FieldPath.Index(ex, "lines", index);
            }
        }

        static PuOp OneOp(object raw)
        {
            Dictionary<string, object> map = raw as Dictionary<string, object>;
            if (map == null)
            {
                throw BridgeException.BadField("lines", "表体行必须是对象");
            }
            PuOp item = new PuOp();
            item.Op = Values.Text(PuAppFields.Pick(map, "op")).Trim();
            object lineId = PuAppFields.Pick(map, "line_id");
            item.Fields = Map(map, false, true);
            if (item.Op == "add")
            {
                if (lineId != null)
                {
                    throw BridgeException.BadField("lines.line_id", "新增行不能带 line_id");
                }
                CheckNew(item.Fields);
                return item;
            }
            if (item.Op != "update" && item.Op != "delete")
            {
                throw BridgeException.BadField("lines.op", "不支持的行操作");
            }
            item.Id = CoRows.AsId(lineId);
            if (item.Id <= 0)
            {
                throw BridgeException.BadField("lines.line_id", "明细行不存在");
            }
            CheckOld(item);
            return item;
        }

        static void CheckOld(PuOp item)
        {
            if (item.Op == "delete")
            {
                if (item.Fields.Count > 0)
                {
                    throw BridgeException.BadField("lines", "删除行只能有 op 和 line_id");
                }
                return;
            }
            if (item.Fields.Count == 0)
            {
                throw BridgeException.BadField("lines", "没有要修改的内容");
            }
            // 调价方式和价格行决定整行的来历，换了要按新的价格行重取，等于另一行。
            if (item.Fields.ContainsKey("operationtype") || item.Fields.ContainsKey("ipriceid"))
            {
                throw BridgeException.BadField("lines.operationtype", "已有行不能改调价方式和价格行，请删除该行后新增");
            }
            CheckValues(item.Fields);
        }

        static void CheckNew(Dictionary<string, string> line)
        {
            CheckValues(line);
            string op = OpOf(line);
            line["operationtype"] = op;
            if (op == OpAdd)
            {
                CheckAdd(line);
                return;
            }
            if (!PuAppFields.Has(line, "ipriceid"))
            {
                throw BridgeException.BadField("lines.ipriceid", "变价、删除必须给 ipriceid（供应商存货价格行的 id）");
            }
            if (op == OpDelete)
            {
                RequireNotesOnly(line);
            }
        }

        static void CheckAdd(Dictionary<string, string> line)
        {
            for (int i = 0; i < RequiredLines.Length; i++)
            {
                if (!PuAppFields.Has(line, RequiredLines[i]))
                {
                    throw BridgeException.BadField("lines." + RequiredLines[i], "必须填写" + (i == 0 ? "供应商编码" : "存货编码"));
                }
            }
            if (line.ContainsKey("ipriceid"))
            {
                throw BridgeException.BadField("lines.ipriceid", "新增价格的行不能带 ipriceid");
            }
            if (!line.ContainsKey("iunitprice") && !line.ContainsKey("itaxunitprice"))
            {
                throw BridgeException.BadField("lines.itaxunitprice", "必须填写单价或含税单价");
            }
        }

        // 删除价格行：只收备注和自定义项，其余照抄该价格行。
        internal static void RequireNotesOnly(Dictionary<string, string> line)
        {
            foreach (string key in line.Keys)
            {
                if (key != "operationtype" && key != "ipriceid" && key != "cbodymemo"
                    && !key.StartsWith("cdefine", StringComparison.Ordinal))
                {
                    throw BridgeException.BadField("lines." + key, "删除价格的行不能带 " + key);
                }
            }
        }

        static string OpOf(Dictionary<string, string> line)
        {
            return PuAppFields.Has(line, "operationtype") ? line["operationtype"] : OpAdd;
        }

        // 送来的值：日期、开关、数字；空的编码、日期（失效日期除外）、数字 400。
        static void CheckValues(Dictionary<string, string> line)
        {
            Whole(line, "operationtype", 0, 2, "lines.");
            Whole(line, "bsales", 0, 1, "lines.");
            Whole(line, "bendpricelist", 0, 1, "lines.");
            Whole(line, "ipriceid", 1, int.MaxValue, "lines.");
            string[] codes = new string[] { "cvencode", "cinvcode", "cexch_name" };
            for (int i = 0; i < codes.Length; i++)
            {
                if (line.ContainsKey(codes[i]) && !PuAppFields.Has(line, codes[i]))
                {
                    throw BridgeException.BadField("lines." + codes[i], codes[i] + " 不能为空");
                }
            }
            if (line.ContainsKey("dstartdate"))
            {
                PuAppFields.Date(line["dstartdate"], "生效日期不正确", "lines.dstartdate");
            }
            if (PuAppFields.Has(line, "denddate"))
            {
                PuAppFields.Date(line["denddate"], "失效日期不正确", "lines.denddate");
            }
            CheckNumbers(line);
        }

        static void CheckNumbers(Dictionary<string, string> line)
        {
            if (line.ContainsKey("iunitprice") && line.ContainsKey("itaxunitprice"))
            {
                throw BridgeException.BadField("lines.itaxunitprice", "单价和含税单价只能填一个");
            }
            PuAppFields.NonNeg(line, "iunitprice", "单价不正确");
            PuAppFields.NonNeg(line, "itaxunitprice", "含税单价不正确");
            PuAppFields.NonNeg(line, "itaxrate", "税率不正确");
            PuAppFields.NonNeg(line, "fminquantity", "数量下限不正确");
            if (line.ContainsKey("fminquantity") && PuCalc.Need(line["fminquantity"], "数量下限不正确") > QtyMax)
            {
                throw BridgeException.BadField("lines.fminquantity", "数量下限超出范围");
            }
            if (line.ContainsKey("itaxrate") && PuCalc.Need(line["itaxrate"], "税率不正确") >= 1000m)
            {
                throw BridgeException.BadField("lines.itaxrate", "税率不正确");
            }
        }

        // 整数取值范围；规整成不带小数的文本。
        static void Whole(Dictionary<string, string> map, string key, int from, int to, string at)
        {
            if (!map.ContainsKey(key))
            {
                return;
            }
            decimal value;
            if (!PuCalc.TryDec(map[key], out value) || value != decimal.Truncate(value) || value < from || value > to)
            {
                string range = to == int.MaxValue ? "正整数" : from.ToString(CultureInfo.InvariantCulture) + " 到 "
                    + to.ToString(CultureInfo.InvariantCulture) + " 的整数";
                throw BridgeException.BadField(at + key, key + " 必须是" + range);
            }
            map[key] = decimal.Truncate(value).ToString(CultureInfo.InvariantCulture);
        }
    }
}
