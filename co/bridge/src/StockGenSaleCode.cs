using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 销售出库生单时的单号：head.ccode（参照发货单，保持给定单号）和 code_to_head（把最终单号写进表头扩展自定义项 chdefineN，蓝字、红字都收）。
    // 单号的格式、编号规则、占用、流水号、条码和回读都由 CodeKeep 负责，这里只决定什么时候收、写到哪里。
    // chdefineN 没有固定含义，写哪些列由调用方给；列目录、写入和回读走 SalePins。
    internal static partial class StockGen
    {
        internal const string CodeToHeadField = "code_to_head";
        internal const string AllowOverField = "allow_over_dispatch";
        const int CodeToHeadMax = 99;
        const string OutExtraHead = "rdrecord32_extradefine";
        const string OutCodeNowSql = "select cCode from rdrecord32 where ID=?";

        // 登录前（Requests.FillGenerate，来源类型已定）：形状和适用范围。
        internal static void ParseOutCode(Dictionary<string, object> body, WorkItem item)
        {
            bool given = body.ContainsKey(CodeToHeadField);
            if (item.Type == null || item.Type.Name != SalePins.SaleOut)
            {
                if (given || body.ContainsKey(AllowOverField))
                {
                    string name = given ? CodeToHeadField : AllowOverField;
                    throw BridgeException.BadField(name, "只有参照生成销售出库单可以给 " + name);
                }
                return;
            }
            Dictionary<string, object> rest;
            CodeKeepAsk keep = CodeKeep.Take(item.Type, 0, item.Head, out rest);
            if (keep != null && RedOut(item))
            {
                throw BridgeException.BadField(FieldPath.Join(FieldPath.Side(true), keep.Spec[1]),
                    "参照退货单生成红字销售出库单不支持指定单号");
            }
            item.CodeToHead = given ? CodeToHeadOf(body[CodeToHeadField], item.Head) : null;
        }

        // allow_over_dispatch：按行参照发货单时，可出数量是否按 U8 的超发选项和比例放宽（OutLimit）。
        internal static void ParseOutOver(Dictionary<string, object> body, WorkItem item)
        {
            object raw;
            if (!body.TryGetValue(AllowOverField, out raw))
            {
                return;
            }
            if (!(raw is bool))
            {
                throw BridgeException.BadField(AllowOverField, AllowOverField + " 必须是 true 或 false");
            }
            item.AllowOverDispatch = (bool)raw;
            bool lines = item.Lines != null && item.Lines.Length > 0;
            if (item.AllowOverDispatch && (RedOut(item) || !lines))
            {
                throw BridgeException.BadField(AllowOverField, "只有参照发货单按行（lines）生成销售出库单可以给 " + AllowOverField);
            }
        }

        // code_to_head：1 到 99 个不重复的 chdefineN（小写返回），不能同时出现在 head 里。
        internal static string[] CodeToHeadOf(object raw, Dictionary<string, object> head)
        {
            IList list = raw as IList;
            if (list == null || list.Count < 1 || list.Count > CodeToHeadMax)
            {
                throw BridgeException.BadField(CodeToHeadField, CodeToHeadField + " 必须是 1 到 99 个字段名的数组");
            }
            HashSet<string> taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (head != null)
            {
                foreach (string key in head.Keys)
                {
                    taken.Add(key.Trim());
                }
            }
            string[] names = new string[list.Count];
            for (int i = 0; i < list.Count; i++)
            {
                names[i] = CodeFieldOf(list[i] as string, FieldPath.Item(CodeToHeadField, i), names, taken);
            }
            return names;
        }

        static string CodeFieldOf(string raw, string at, string[] seen, HashSet<string> taken)
        {
            string name = raw == null ? "" : raw.Trim().ToLowerInvariant();
            if (!SalePins.HeadEditExtra(SalePins.SaleOut, name))
            {
                throw BridgeException.BadField(at, CodeToHeadField + " 只收表头扩展自定义项 chdefine1–chdefine99");
            }
            if (Array.IndexOf(seen, name) >= 0)
            {
                throw BridgeException.BadField(at, "字段重复 " + name);
            }
            if (taken.Contains(name))
            {
                throw BridgeException.BadField(at, name + " 不能同时在 head 和 " + CodeToHeadField + " 里给出");
            }
            return name;
        }

        // 调用 U8 之前：取出 ccode（head 换成去掉它的副本），查 code_to_head 各列在账套里存在、是文本列；指定了单号的同时查放得下。
        static void TakeOutCode(WorkContext ctx, VoucherKind kind, OutHeadAsk ask, ref Dictionary<string, object> head)
        {
            ask.Keep = CodeKeep.Take(kind, 0, head, out head);
            ask.CodeTo = ctx.Item.CodeToHead ?? new string[0];
            if (ask.CodeTo.Length == 0)
            {
                return;
            }
            ask.CodeCols = ExtraCatalog(ctx.Conn, OutExtraHead, "chdefine");
            CheckCodeCols(ask.CodeTo, ask.CodeCols);
            if (ask.Keep != null)
            {
                CheckCodeFits(ask.CodeTo, ask.CodeCols, ask.Keep.Code);
            }
        }

        internal static void CheckCodeCols(string[] names, Dictionary<string, SaleCol> cols)
        {
            for (int i = 0; i < names.Length; i++)
            {
                SaleCol col;
                string at = FieldPath.Item(CodeToHeadField, i);
                if (!cols.TryGetValue(names[i], out col))
                {
                    throw BridgeException.BadField(at, "账套没有扩展自定义项 " + names[i] + "（表 " + OutExtraHead + "）");
                }
                if (col.Kind != "text")
                {
                    throw BridgeException.BadField(at, "扩展自定义项 " + names[i] + " 不是文本列，不能存单号");
                }
            }
        }

        // 列宽按真实单号查：指定了单号时在调用 U8 之前，否则在生成之后（回滚）。
        internal static void CheckCodeFits(string[] names, Dictionary<string, SaleCol> cols, string code)
        {
            for (int i = 0; i < names.Length; i++)
            {
                int len = cols[names[i]].Len;
                if (len > 0 && code.Length > len)
                {
                    throw new BridgeException(409, "state_mismatch", "扩展自定义项 " + names[i] + " 最多 "
                        + len.ToString(CultureInfo.InvariantCulture) + " 个字符，放不下单号 " + code)
                        .WithField(FieldPath.Item(CodeToHeadField, i));
                }
            }
        }

        // 一个单号只能给一张单据。
        internal static void RefuseManyCodes(CodeKeepAsk keep, int count)
        {
            if (keep != null && count > 1)
            {
                throw new BridgeException(409, "state_mismatch", "发货单会生成多张销售出库单，不能指定单号")
                    .WithField(FieldPath.Join(FieldPath.Side(true), keep.Spec[1]));
            }
        }

        static string OutCodeNow(object conn, int id)
        {
            return Values.Text(Rows.Scalar(conn, OutCodeNowSql, new object[] { id })).Trim();
        }

        // 单号定下之后（改单号的 Update 已核对），把库里的单号写进 code_to_head 各列并回读。
        static void WriteCodeTo(OutPart job, int id)
        {
            string[] names = job.Head.CodeTo;
            if (names.Length == 0)
            {
                return;
            }
            object conn = job.Ctx.Conn;
            string code = OutCodeNow(conn, id);
            if (code.Length == 0)
            {
                throw new BridgeException(409, "u8_rejected", "U8 生成的销售出库单没有单号");
            }
            CheckCodeFits(names, job.Head.CodeCols, code);
            Dictionary<string, object> fields = new Dictionary<string, object>();
            for (int i = 0; i < names.Length; i++)
            {
                fields[names[i]] = code;
            }
            SalePins pins = SalePins.ForHeadEdit(conn, job.Kind.Name, id, fields, true);
            pins.MarkDom(null, null);
            SalePins.Settle(conn, job.Ctx.Item, pins, id, code);
        }
    }
}
