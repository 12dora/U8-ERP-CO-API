using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 组合写入的单据锁辅助：汇总入队前各步骤的并集锁键（带引用步骤用两组互异哨兵替换 $ref 后交由
    // Requests.ParseStep / DocLocks.DocKeys 推导并取交集，自动剔除任何依赖 $ref 的动态键），
    // 并在运行期登记前面步骤新建的单据锁键。
    internal static class ComposeLocks
    {
        const string SentinelPrefix = "__U8CO_REF_";

        sealed class SentinelGen
        {
            public readonly string FullPath;
            public readonly string Flag;
            public readonly int BaseInt;
            public readonly int SmallInt;
            public readonly string StrPrefix;
            public readonly string DateVal;
            int _seq;

            public SentinelGen(string fullPath, string flag, int baseInt, int smallInt, string strPrefix, string dateVal)
            {
                FullPath = fullPath;
                Flag = flag;
                BaseInt = baseInt;
                SmallInt = smallInt;
                StrPrefix = strPrefix;
                DateVal = dateVal;
            }

            public int NextInt()
            {
                _seq++;
                return BaseInt + _seq;
            }

            public string NextStr()
            {
                _seq++;
                return StrPrefix + _seq.ToString(CultureInfo.InvariantCulture);
            }
        }

        static readonly string[] IntSentinelKeys = new string[]
        {
            "id", "line_id", "source_line_id", "auto_id", "autoid", "dlid", "sbvid", "poid", "no", "iid"
        };

        static readonly string[] SmallIntSentinelKeys = new string[]
        {
            "period"
        };

        static readonly string[] UnitNumericKeys = new string[]
        {
            "amount", "quantity", "iquantity", "price", "cost", "unit_price", "rate",
            "iamt", "iamt_f", "inatmoney", "imoney", "iexchrate"
        };

        static readonly string[] DateSentinelKeys = new string[]
        {
            "date", "ddate", "bill_date", "due_date", "pz_date"
        };

        static readonly string[] CancelNoMintPaths = new string[]
        {
            Requests.WriteoffPath, ArapMergeReq.Path, Requests.TransferPath,
            ArapRedReq.Path, ArapBadReq.Path, NotesProcReq.Path
        };

        public static string[] UnionOf(ComposePlan plan)
        {
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            List<string> all = new List<string>();
            for (int i = 0; plan != null && i < plan.Steps.Count; i++)
            {
                ComposeStep step = plan.Steps[i];
                if (step.IsTestStep)
                {
                    continue;
                }
                string[] keys = step.Item != null ? DocLocks.DocKeys(step.Item) : step.StaticLocks;
                AddAll(all, seen, keys);
            }
            return all.ToArray();
        }

        // 用两组互异哨兵值分别替换 $ref，优先走单路由解析器（Requests.ParseStep）构造 WorkItem 再调 DocLocks.DocKeys，
        // 取两次锁键的交集：字面字段推导的键两次完全一致被保留，任何受 $ref 影响的键（含日期、期间、多来源 id）两次不同自动剔除。
        public static string[] StaticKeysFor(string fullPath, Dictionary<string, object> body, string date, bool dry)
        {
            return StaticKeysFor(fullPath, body, date, dry, null);
        }

        internal static string[] StaticKeysFor(
            string fullPath, Dictionary<string, object> body, string date, bool dry,
            Func<Dictionary<string, object>, WorkItem> parser)
        {
            string flag = FlagOf(body);
            string[] keysA = KeysWithSentinel(body, date, dry,
                new SentinelGen(fullPath, flag, 2147483000, 1, SentinelPrefix + "A_", "2098-01-01"), parser);
            string[] keysB = KeysWithSentinel(body, date, dry,
                new SentinelGen(fullPath, flag, 2147483500, 2, SentinelPrefix + "B_", "2099-02-02"), parser);
            HashSet<string> inB = new HashSet<string>(keysB, StringComparer.Ordinal);
            List<string> kept = new List<string>();
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < keysA.Length; i++)
            {
                if (inB.Contains(keysA[i]) && !HasSentinel(keysA[i]))
                {
                    AddOne(kept, seen, keysA[i]);
                }
            }
            return kept.ToArray();
        }

        static string[] KeysWithSentinel(
            Dictionary<string, object> body, string date, bool dry,
            SentinelGen gen, Func<Dictionary<string, object>, WorkItem> parser)
        {
            Dictionary<string, object> sentinelBody = (Dictionary<string, object>)ReplaceRefs(body, "", gen);
            WorkItem item = TryParse(parser, sentinelBody) ?? BuildProvisional(gen.FullPath, sentinelBody, date, dry);
            return DocLocks.DocKeys(item) ?? new string[0];
        }

        static WorkItem TryParse(Func<Dictionary<string, object>, WorkItem> parser, Dictionary<string, object> sentinelBody)
        {
            if (parser == null)
            {
                return null;
            }
            try
            {
                return parser(sentinelBody);
            }
            catch (Exception)
            {
                return null;
            }
        }

        static WorkItem BuildProvisional(string fullPath, Dictionary<string, object> body, string date, bool dry)
        {
            WorkItem item = new WorkItem();
            item.Path = fullPath ?? "";
            item.Route = item.Path;
            item.Date = date ?? "";
            item.DryRun = dry;
            item.Body = body ?? new Dictionary<string, object>();
            string type = Requests.Field(body, "type") as string;
            if (!string.IsNullOrEmpty(type))
            {
                item.Type = Kinds.Find(type);
            }
            string src = Requests.Field(body, "source_type") as string;
            if (!string.IsNullOrEmpty(src))
            {
                item.Source = Kinds.Find(src);
            }
            if (SaleInvSources.Asked(body, fullPath))
            {
                TryApplyGenSources(body, item);
                return item;
            }
            int id = CoRows.AsId(Requests.Field(body, "id"));
            if (id > 0)
            {
                item.HasId = true;
                item.Id = id;
            }
            return item;
        }

        static void TryApplyGenSources(Dictionary<string, object> body, WorkItem item)
        {
            try
            {
                SaleInvSources.Apply(body, item, null);
                return;
            }
            catch (Exception)
            {
            }
            if (item.Type == null || item.Type.Name != "sale_invoice")
            {
                return;
            }
            IList list = Requests.Field(body, SaleInvSources.Field) as IList;
            if (list == null)
            {
                return;
            }
            List<InvSource> parsed = new List<InvSource>();
            for (int i = 0; i < list.Count; i++)
            {
                int id = CoRows.AsId(Requests.Field(list[i] as Dictionary<string, object>, "id"));
                if (id > 0)
                {
                    InvSource one = new InvSource();
                    one.Id = id;
                    one.Lines = new object[0];
                    parsed.Add(one);
                }
            }
            if (parsed.Count > 0)
            {
                item.GenSources = parsed.ToArray();
            }
        }

        static object ReplaceRefs(object value, string key, SentinelGen gen)
        {
            string expr;
            if (ComposeRef.IsRefObject(value, out expr))
            {
                return SentinelFor(key, gen);
            }
            Dictionary<string, object> map = value as Dictionary<string, object>;
            if (map != null)
            {
                Dictionary<string, object> copy = new Dictionary<string, object>(map.Count);
                foreach (KeyValuePair<string, object> pair in map)
                {
                    copy[pair.Key] = ReplaceRefs(pair.Value, pair.Key, gen);
                }
                return copy;
            }
            IList list = value as IList;
            if (list == null)
            {
                return value;
            }
            string elemKey = string.Equals(key, "ids", StringComparison.OrdinalIgnoreCase) ? "id" : key;
            object[] arr = new object[list.Count];
            for (int i = 0; i < list.Count; i++)
            {
                arr[i] = ReplaceRefs(list[i], elemKey, gen);
            }
            return arr;
        }

        static object SentinelFor(string key, SentinelGen gen)
        {
            string low = key == null ? "" : key.ToLowerInvariant();
            if (low == "cancel_no")
            {
                return CancelNoSentinel(gen);
            }
            if (Array.IndexOf(SmallIntSentinelKeys, low) >= 0)
            {
                return gen.SmallInt;
            }
            if (Array.IndexOf(IntSentinelKeys, low) >= 0)
            {
                return gen.NextInt();
            }
            if (Array.IndexOf(UnitNumericKeys, low) >= 0)
            {
                return gen.SmallInt;
            }
            if (Array.IndexOf(DateSentinelKeys, low) >= 0)
            {
                return gen.DateVal;
            }
            return gen.NextStr();
        }

        static string CancelNoSentinel(SentinelGen gen)
        {
            string side = gen.Flag == "AP" ? "AP" : "AR";
            string num = gen.NextInt().ToString(CultureInfo.InvariantCulture);
            if (gen.FullPath == Requests.WriteoffCancelPath)
            {
                return "HX" + side + num;
            }
            if (gen.FullPath == ArapProcCancelReq.Path)
            {
                return "BZ" + side + num;
            }
            if (gen.FullPath == ArapExGainReq.CancelPath)
            {
                return "SYR" + side + num;
            }
            return gen.NextStr();
        }

        static bool HasSentinel(string key)
        {
            if (string.IsNullOrEmpty(key))
            {
                return true;
            }
            return key.IndexOf(SentinelPrefix, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        // 记录某一步在本组合事务内新建的单据锁键，后续带引用步骤访问这些未提交的新单时放行。
        // 只对新建动作和新生成处理号的路由登记，避免把回显的已有单据误标为新建。
        public static void RecordCreated(WorkItem stepItem, Dictionary<string, object> body, HashSet<string> created)
        {
            if (stepItem == null || body == null || created == null)
            {
                return;
            }
            string path = stepItem.Path ?? "";
            if (path == "/u8co/v1/vouchers/create" || path == "/u8co/v1/vouchers/generate")
            {
                RecordVoucherCreated(stepItem.Type == null ? "" : stepItem.Type.Name, body, created);
                return;
            }
            if (path == "/u8co/v1/vouchers/verify")
            {
                RecordGeneratedList(body, created);
                return;
            }
            RecordOtherCreated(stepItem, path, body, created);
        }

        static void RecordVoucherCreated(string kind, Dictionary<string, object> body, HashSet<string> created)
        {
            if (string.IsNullOrEmpty(kind))
            {
                return;
            }
            AddDocId(created, kind, Requests.Field(body, "id"));
            AddDocId(created, kind, Requests.Field(body, "psvid"));
            IList ids = Requests.Field(body, "ids") as IList;
            for (int i = 0; ids != null && i < ids.Count; i++)
            {
                AddDocId(created, kind, ids[i]);
            }
            if (kind == "sale_invoice")
            {
                AddDocId(created, "dispatch", Requests.Field(body, "dispatch_id"));
            }
        }

        static void RecordGeneratedList(Dictionary<string, object> body, HashSet<string> created)
        {
            IList list = Requests.Field(body, "generated") as IList;
            for (int i = 0; list != null && i < list.Count; i++)
            {
                Dictionary<string, object> item = list[i] as Dictionary<string, object>;
                if (item != null)
                {
                    AddDocId(created, Requests.Field(item, "type") as string, Requests.Field(item, "id"));
                }
            }
        }

        static void RecordOtherCreated(
            WorkItem stepItem, string path, Dictionary<string, object> body, HashSet<string> created)
        {
            if (path == Requests.ArcRoot + "create")
            {
                RecordArcCreated(stepItem.Body, body, created);
                return;
            }
            if (path == OpeningsArapReq.Path)
            {
                if ((Requests.Field(stepItem.Body, "action") as string) == "create")
                {
                    string side = Requests.Field(stepItem.Body, "side") as string ?? "";
                    AddDocId(created, side == "ap" ? "ap_bill" : "ar_bill", Requests.Field(body, "id"));
                }
                return;
            }
            RecordProcOrNotesCreated(stepItem, path, body, created);
        }

        static void RecordArcCreated(Dictionary<string, object> reqBody, Dictionary<string, object> resBody, HashSet<string> created)
        {
            string arc = Requests.Field(reqBody, "archive") as string ?? "";
            object rawCode = Requests.Field(resBody, "code") ?? Requests.Field(reqBody, "code");
            string code = Requests.KeyPart(rawCode).ToUpperInvariant();
            if (arc.Length > 0 && code.Length > 0)
            {
                created.Add("arc:" + arc + ":" + code);
            }
        }

        static void RecordProcOrNotesCreated(
            WorkItem stepItem, string path, Dictionary<string, object> body, HashSet<string> created)
        {
            if (Array.IndexOf(CancelNoMintPaths, path) >= 0)
            {
                string cancelNo = Requests.Field(body, "cancel_no") as string;
                if (!string.IsNullOrEmpty(cancelNo))
                {
                    created.Add("arap:proc:" + cancelNo.Trim());
                }
            }
            if (path == NotesRegReq.CreatePath)
            {
                string kind = FlagOf(stepItem.Body) == "AP" ? "ap_payment" : "ar_receipt";
                AddDocId(created, kind, Requests.Field(body, "receipt_id"));
                AddDocId(created, kind, Requests.Field(body, "id"));
            }
        }

        static void AddDocId(HashSet<string> created, string kind, object raw)
        {
            int id = CoRows.AsId(raw);
            if (!string.IsNullOrEmpty(kind) && id > 0)
            {
                created.Add(kind + ":" + id.ToString(CultureInfo.InvariantCulture));
            }
        }

        static string FlagOf(Dictionary<string, object> body)
        {
            string flag = Requests.Field(body, "flag") as string;
            return flag == null ? "" : flag.Trim().ToUpperInvariant();
        }

        static void AddAll(List<string> list, HashSet<string> seen, string[] keys)
        {
            for (int i = 0; keys != null && i < keys.Length; i++)
            {
                AddOne(list, seen, keys[i]);
            }
        }

        static void AddOne(List<string> list, HashSet<string> seen, string key)
        {
            if (!string.IsNullOrEmpty(key) && seen.Add(key))
            {
                list.Add(key);
            }
        }
    }
}
