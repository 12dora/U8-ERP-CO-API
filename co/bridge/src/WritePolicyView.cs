using System;
using System.Collections.Generic;
using System.IO;

namespace U8Co
{
    // 写入策略按账套整理成显示用的结构（--write-policy show），字段与 API write_policy_view 相同。
    internal static class WritePolicyView
    {
        const string ClosedDocument = "{\"version\": 1}";

        // cfg 给账套名单和日限额计数的目录；quotas 为 null 表示没有计数。
        public static Dictionary<string, object> Body(PolicyPresent present, BridgeConfig cfg, QuotaBook quotas, DateTime now)
        {
            // 现有策略无效时按什么都不放行显示。
            WritePolicySnapshot snap = present.Snapshot ?? WritePolicyDoc.SnapshotOf(
                present.State == PolicyPresent.Off ? WritePolicyDiff.OpenDocument : ClosedDocument);
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["ok"] = true;
            body["state"] = present.State;
            body["error"] = present.Error;
            body["file"] = present.Path;
            body["document"] = present.Document;
            body["has_previous"] = present.Path != null && File.Exists(present.Path + AdminFile.Previous);
            body["reload_seconds"] = snap.ReloadSeconds;
            body["freeze"] = Map("global", snap.FreezeGlobal, "accounts", snap.FreezeAccounts, "reason", snap.FreezeReason);
            body["windows"] = Windows(snap);
            body["window_open"] = snap.WindowOpen(now);
            body["deny_dates"] = WritePolicyDiff.Sorted(snap.DenyDates);
            body["license"] = Map("max_concurrent_logins", snap.License.MaxConcurrentLogins,
                "hold_writes_when", snap.License.HoldWritesWhen);
            body["quotas"] = PolicyQuotaField.Body(snap.Defaults);
            body["unlisted"] = snap.UnlistedAllow ? "allow" : "deny";
            body["same_month"] = SameMonth(snap);
            body["accounts"] = Accounts(snap, cfg, quotas, now);
            body["catalog"] = Map("types", Types(), "ops", Ops());
            return body;
        }

        static Dictionary<string, object> Map(params object[] pairs)
        {
            Dictionary<string, object> map = new Dictionary<string, object>();
            for (int i = 0; i + 1 < pairs.Length; i += 2)
            {
                map[(string)pairs[i]] = pairs[i + 1];
            }
            return map;
        }

        static List<object> Ops()
        {
            List<object> found = new List<object>();
            foreach (KeyValuePair<string, string> pair in WriteOperations.OpLabels())
            {
                found.Add(Map("op", pair.Key, "label", pair.Value));
            }
            return found;
        }

        // ops 是这种类型实际有的操作。
        static List<object> Types()
        {
            HashSet<string> atoms = TypeOps();
            List<object> found = new List<object>();
            foreach (KeyValuePair<string, string> type in WriteOperations.TypeLabels())
            {
                List<string> ops = new List<string>();
                foreach (KeyValuePair<string, string> op in WriteOperations.OpLabels())
                {
                    if (atoms.Contains(type.Key + "\n" + op.Key))
                    {
                        ops.Add(op.Key);
                    }
                }
                found.Add(Map("type", type.Key, "label", type.Value, "ops", ops));
            }
            return found;
        }

        // 操作目录里的编号逐个按写入分类归类，得到「类型\n操作」。
        static HashSet<string> TypeOps()
        {
            HashSet<string> found = new HashSet<string>(StringComparer.Ordinal);
            foreach (string[] shape in WriteOperations.Shapes())
            {
                Dictionary<string, object> body = new Dictionary<string, object>();
                body["action"] = shape[1];
                body["type"] = shape[2];
                body["archive"] = shape[2];
                WriteRequestInfo info = WriteClass.Of("/u8co/v1/" + shape[0], body);
                found.Add(info.Type + "\n" + info.Op);
            }
            return found;
        }

        static List<object> Windows(WritePolicySnapshot snap)
        {
            if (snap.Windows == null)
            {
                return null;
            }
            List<object> found = new List<object>();
            foreach (PolicyWindow w in snap.Windows)
            {
                found.Add(Map("days", WritePolicyDiff.DaysText(w), "start", WritePolicyDiff.ClockText(w.Start),
                    "end", WritePolicyDiff.ClockText(w.End)));
            }
            return found;
        }

        static List<object> SameMonth(WritePolicySnapshot snap)
        {
            List<object> found = new List<object>();
            if (snap.SameMonth == null)
            {
                return found;
            }
            foreach (SameMonthRule rule in snap.SameMonth.Rules)
            {
                Dictionary<string, object> row = rule.Body();
                row["type_label"] = WriteOperations.TypeLabel(rule.Type);
                row["op_label"] = WriteOperations.OpLabel(rule.Op);
                found.Add(row);
            }
            return found;
        }

        static List<object> Accounts(WritePolicySnapshot snap, BridgeConfig cfg, QuotaBook quotas, DateTime now)
        {
            List<string> codes = new List<string>(snap.AccountCodes);
            codes.AddRange(cfg.AllowedAccounts);
            codes.AddRange(cfg.ReadOnlyAccounts);
            List<object> found = new List<object>();
            foreach (string acc in WritePolicyDiff.Sorted(codes))
            {
                Dictionary<string, object> row = Account(snap, acc);
                row["read_only"] = BridgeConfig.IsReadOnlyAccount(cfg, acc);
                row["read_only_exceptions"] = Array.Exists(cfg.ReadOnlyExceptions,
                    delegate(ReadOnlyExceptionRule rule) { return Array.IndexOf(rule.Accounts, acc) >= 0; });
                row["used_today"] = quotas == null ? (object)null : quotas.DayOf(acc, now);
                found.Add(row);
            }
            return found;
        }

        static Dictionary<string, object> Account(WritePolicySnapshot snap, string acc)
        {
            PolicyEffective effective = PolicyEffective.Of(snap, acc);
            return Map("acc", acc, "listed", snap.Account(acc) != null, "frozen", snap.IsFrozen(acc),
                "allow", Allow(effective.Atoms), "quotas", PolicyQuotaField.Body(effective.Quota),
                "operators", Map("allow", PolicyEffective.Lower(effective.Operators.Allow),
                    "deny", PolicyEffective.Lower(effective.Operators.Deny)));
        }

        // 按类型归组；操作按目录里的顺序，通配在前。
        static List<object> Allow(List<string> atoms)
        {
            List<string> order = new List<string>(new string[] { "*" });
            foreach (KeyValuePair<string, string> pair in WriteOperations.OpLabels())
            {
                order.Add(pair.Key);
            }
            List<string> types = new List<string>();
            foreach (string atom in atoms)
            {
                types.Add(atom.Split('\n')[0]);
            }
            List<object> found = new List<object>();
            foreach (string type in WritePolicyDiff.Sorted(types))
            {
                List<object> ops = new List<object>();
                foreach (string op in order)
                {
                    if (atoms.Contains(type + "\n" + op))
                    {
                        ops.Add(Map("op", op, "label", WriteOperations.OpLabel(op)));
                    }
                }
                found.Add(Map("type", type, "label", WriteOperations.TypeLabel(type), "ops", ops));
            }
            return found;
        }
    }
}
