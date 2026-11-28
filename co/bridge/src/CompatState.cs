using System;
using System.Collections.Generic;

namespace U8Co
{
    // 一轮服务器侧探测的结果：各节清单，或整体失败的原因。TimedOut 表示超过了这一轮的时限（子线程的结果不再采用）。
    // Id 是开始这一轮时取的递增编号（发布按它排序）；Names 是这一轮应有的节（失败时按它发布 unknown）；
    // SigEntries / SigError 是签名核对的结果，发布这一轮时才交给 SigCheck（CompatServer.PublishSig）。
    internal sealed class CompatRound
    {
        public long Id;
        public List<CompatScope> Sections = new List<CompatScope>();
        public List<string> Names = new List<string>();
        public string Error;
        public bool TimedOut;
        public string CheckedAt;
        public long DurationMs;
        public List<SigEntry> SigEntries;
        public Exception SigError;
    }

    // 进程内的兼容性自检状态。修改与评估（纯内存）在 Mutate 里串行；Gate 里只换入新的不可变 CompatSnapshot，
    // 健康检查、meta、compat/status 只读这个快照。文件读写与审计都不在锁里：服务里由 u8co-compat 线程经 CompatOutbox 写出，
    // 命令行（Persist 为 false，不写 latest.json）在调用线程上写出。
    internal static class CompatState
    {
        const int DriftKeys = 20;
        static readonly object Gate = new object();
        static readonly object Mutate = new object();
        static CompatSnapshot _view = CompatSnapshot.Empty();
        // 以下只在 Mutate 里读写。
        static CompatInventory _latest = new CompatInventory();
        static CompatInventory _baseline;
        static string _baselineError;
        static string _baselineWarning;
        static string _latestError;
        static DateTime _baselineMtime = DateTime.MinValue;
        static bool _serverDone;
        static string _serverError;
        static bool _persist;
        static string _lastSummary;
        static long _lastRound;

        // serverOnly：两个文件都先去掉账套库部分再校验（--check-compat 只评估服务器侧，账套库部分的问题不影响它）。
        public static void Load(bool persist, bool serverOnly)
        {
            string latestError;
            string latestWarning;
            CompatInventory latest = CompatStore.Read(CompatStore.LatestName, false, serverOnly, out latestError,
                out latestWarning);
            DateTime mtime = CompatStore.Mtime(CompatStore.BaselineName);
            string error;
            string warning;
            CompatInventory baseline = CompatStore.Read(CompatStore.BaselineName, true, serverOnly, out error, out warning);
            lock (Mutate)
            {
                _persist = persist;
                _latest = latest ?? new CompatInventory();
                _latestError = latestError;
                SetBaseline(baseline, error, warning, mtime);
                Publish();
            }
            PostStore(latestError);
            PostStore(latestWarning);
            AfterChange();
        }

        // 调用方持有 Mutate。问题文本变了才记审计（同一个问题只记一次）。
        static void SetBaseline(CompatInventory baseline, string error, string warning, DateTime mtime)
        {
            if (error != null && error != _baselineError)
            {
                PostStore(error);
            }
            if (warning != null && warning != _baselineWarning)
            {
                PostStore(warning);
            }
            _baseline = baseline;
            _baselineError = error;
            _baselineWarning = warning;
            _baselineMtime = mtime;
        }

        static void PostStore(string error)
        {
            if (error != null)
            {
                CompatOutbox.Post("compat_store_error", StoreErrorEvent(error));
            }
        }

        internal static Dictionary<string, object> StoreErrorEvent(string error)
        {
            Dictionary<string, object> evt = new Dictionary<string, object>();
            evt["error"] = error;
            return evt;
        }

        // u8co-compat 线程上调用：baseline.json 的修改时间变了才在锁外重读，只按缓存的清单重算，不重新探测。
        public static void ReloadBaselineIfChanged()
        {
            DateTime mtime = CompatStore.Mtime(CompatStore.BaselineName);
            lock (Mutate)
            {
                if (mtime == _baselineMtime)
                {
                    return;
                }
            }
            string error;
            string warning;
            CompatInventory baseline = CompatStore.Read(CompatStore.BaselineName, true, out error, out warning);
            lock (Mutate)
            {
                SetBaseline(baseline, error, warning, mtime);
                Publish();
            }
            AfterChange();
        }

        // 发布一轮服务器侧探测（连同 SigCheck 的结果）。比已发布的那轮旧、或已过 deadline（在锁里判断）时什么都不发布，
        // 返回 false。
        public static bool RecordServer(CompatRound round, DateTime deadline)
        {
            lock (Mutate)
            {
                if (!Accepts(round.Id, _lastRound, deadline, DateTime.UtcNow))
                {
                    return false;
                }
                _lastRound = round.Id;
                CompatInventory next = _latest.Copy();
                if (round.Error == null)
                {
                    next.Sections.Clear();
                    for (int i = 0; i < round.Sections.Count; i++)
                    {
                        next.Sections[round.Sections[i].Name] = round.Sections[i];
                    }
                }
                else
                {
                    FailSections(next, round);
                }
                next.CheckedAt = round.CheckedAt;
                _latest = next;
                _serverDone = true;
                _serverError = round.Error;
                Dictionary<string, object> sig = CompatServer.PublishSig(round);
                CompatSnapshot view = Publish();
                CompatOutbox.Post("signature_check", sig);
                CompatOutbox.Post("compat_check", CompatAudit.Check(view.Eval, round));
                Save(round.Error == null);
            }
            AfterChange();
            return true;
        }

        // 一轮能不能发布：不比已发布的那轮旧（编号不小于它），且没过调用方的截止时刻。
        internal static bool Accepts(long id, long lastPublished, DateTime deadline, DateTime nowUtc)
        {
            return id >= lastPublished && nowUtc <= deadline;
        }

        // 整轮失败：这一轮应有的各节都记 unknown（这次尝试的时间与原因），保留最近一次成功的清单。
        static void FailSections(CompatInventory next, CompatRound round)
        {
            Dictionary<string, CompatScope> old = new Dictionary<string, CompatScope>(next.Sections, StringComparer.Ordinal);
            next.Sections.Clear();
            for (int i = 0; i < round.Names.Count; i++)
            {
                CompatScope failed = CompatScope.Failed(round.Names[i], round.Error);
                failed.CheckedAt = round.CheckedAt;
                CompatScope prev;
                failed.Follow(old.TryGetValue(round.Names[i], out prev) ? prev : null);
                next.Sections[failed.Name] = failed;
            }
        }

        // 账套库的结果。没有库名的（库名都没取到）和缺少账套号的账套库不进清单，只记审计。
        // 已过 deadline（在锁里判断）时什么都不发布，返回 false。
        public static bool RecordDb(List<CompatScope> scopes, long durationMs, DateTime deadline)
        {
            lock (Mutate)
            {
                if (DateTime.UtcNow > deadline)
                {
                    return false;
                }
                CompatInventory next = _latest.Copy();
                List<CompatScope> kept = new List<CompatScope>();
                for (int i = 0; i < scopes.Count; i++)
                {
                    if (Merge(next, scopes[i]))
                    {
                        kept.Add(scopes[i]);
                    }
                    else
                    {
                        CompatOutbox.Post("compat_db", Unrecorded(scopes[i], durationMs));
                    }
                }
                _latest = next;
                CompatSnapshot view = Publish();
                for (int i = 0; i < kept.Count; i++)
                {
                    CompatOutbox.Post("compat_db", CompatAudit.Db(view.Eval, kept[i].Name, durationMs));
                }
                Save(false);
            }
            AfterChange();
            return true;
        }

        // 调用方持有 Mutate。UFSystem 用规范名、不带账套；同一个库沿用已有的库名写法；失败的一份接上同一归属的
        // 最近一次成功的（账套号不同的旧范围直接被取代，不沿用它的清单）。
        internal static bool Merge(CompatInventory next, CompatScope scope)
        {
            if (scope.Name == null)
            {
                return false;
            }
            if (CompatScope.IsSystemDb(scope.Name))
            {
                scope.Name = CompatDbProbe.UfSystem;
                scope.Acc = null;
                scope.Year = 0;
            }
            else if (string.IsNullOrEmpty(scope.Acc))
            {
                return false;
            }
            CompatScope old;
            if (next.Databases.TryGetValue(scope.Name, out old))
            {
                scope.Name = CompatScope.IsSystemDb(scope.Name) ? scope.Name : old.Name;
                next.Databases.Remove(old.Name);
            }
            if (CompatScope.SameOwner(old, scope))
            {
                scope.Follow(old);
            }
            next.Databases[scope.Name] = scope;
            return true;
        }

        static Dictionary<string, object> Unrecorded(CompatScope scope, long durationMs)
        {
            Dictionary<string, object> evt = new Dictionary<string, object>();
            evt["db"] = scope.Name;
            evt["status"] = "unknown";
            evt["error"] = scope.Error ?? "缺少账套号";
            evt["duration_ms"] = durationMs;
            return evt;
        }

        // bridge 启动兼容性自检失败（线程起不来）：summary 记 unknown，审计一次。不影响桥启动。
        public static void StartFailed(string reason)
        {
            lock (Mutate)
            {
                _serverDone = true;
                _serverError = reason;
                Publish();
                Dictionary<string, object> evt = new Dictionary<string, object>();
                evt["summary"] = "unknown";
                evt["error"] = reason;
                CompatOutbox.Post("compat_check", evt);
            }
            CompatOutbox.Flush();
        }

        // latest.json 已按一轮成功的服务器侧探测写回：读取时的问题算已恢复。
        internal static void LatestSaved()
        {
            lock (Mutate)
            {
                if (_latestError != null)
                {
                    _latestError = null;
                    Publish();
                }
            }
        }

        // 调用方持有 Mutate。
        static void Save(bool clears)
        {
            if (_persist)
            {
                CompatOutbox.Save(_latest, clears);
            }
        }

        static void AfterChange()
        {
            if (_persist)
            {
                CompatWorker.Wake();
            }
            else
            {
                CompatOutbox.Flush();
            }
        }

        // 调用方持有 Mutate：评估（纯内存），在 Gate 里换入新快照；summary 变成 drift 时排一条 compat_drift。
        static CompatSnapshot Publish()
        {
            CompatEvalInput input = new CompatEvalInput();
            input.Latest = _latest;
            input.Baseline = _baseline;
            input.ServerDone = _serverDone;
            input.ServerError = _serverError;
            input.BaselineError = _baselineError;
            input.LatestError = _latestError;
            CompatEval eval = CompatDiff.Evaluate(input);
            CompatSnapshot view = CompatSnapshot.Build(eval, _latest, _baseline, _serverDone, _serverError);
            lock (Gate)
            {
                _view = view;
            }
            if (eval.Summary == "drift" && _lastSummary != "drift")
            {
                CompatOutbox.Post("compat_drift", CompatAudit.Drift(eval, DriftKeys));
            }
            _lastSummary = eval.Summary;
            return view;
        }

        internal static CompatSnapshot View
        {
            get
            {
                lock (Gate)
                {
                    return _view;
                }
            }
        }

        public static string Summary()
        {
            return View.Summary;
        }

        public static string HealthFragment()
        {
            return View.Health;
        }

        public static Dictionary<string, object> MetaView()
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["summary"] = Summary();
            return body;
        }

        public static Dictionary<string, object> StatusBody(bool detail)
        {
            return View.Status(detail);
        }

        // 各账套库最近一次探测的本地日期（日常顺带探测去重用）。按别的引用清单版本探测的不算：桥升级换了清单，当天也重探。
        public static Dictionary<string, DateTime> DbDates()
        {
            Dictionary<string, DateTime> dates = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
            string refs = CompatRefs.Version();
            foreach (KeyValuePair<string, CompatScope> pair in View.Latest.Databases)
            {
                if (string.Equals(pair.Value.Refs, refs, StringComparison.Ordinal))
                {
                    dates[pair.Key] = CompatTime.LocalDate(pair.Value.CheckedAt);
                }
            }
            return dates;
        }

        // 本进程最近一轮服务器侧探测失败的原因（接受基线前检查）；成功为 null，还没跑为「还没有探测」。
        public static string ServerProblem()
        {
            CompatSnapshot view = View;
            if (!view.ServerDone)
            {
                return "还没有探测";
            }
            if (view.ServerError != null)
            {
                return view.ServerError;
            }
            foreach (CompatScope scope in view.Latest.Sections.Values)
            {
                if (scope.Error != null)
                {
                    return scope.Name + "：" + scope.Error;
                }
            }
            return null;
        }

        // 新基线：本轮服务器侧各节，加各账套库最近一次成功的清单（见 Acceptable）。
        public static CompatInventory NewBaseline(string note)
        {
            CompatSnapshot view = View;
            CompatInventory inv = new CompatInventory();
            inv.CheckedAt = view.Latest.CheckedAt;
            inv.AcceptedAt = CompatTime.Now();
            inv.Note = note ?? "";
            inv.BridgeVersion = AppInfo.Version;
            foreach (KeyValuePair<string, CompatScope> pair in view.Latest.Sections)
            {
                inv.Sections[pair.Key] = pair.Value;
            }
            foreach (KeyValuePair<string, CompatScope> pair in view.Latest.Databases)
            {
                CompatScope keep = Acceptable(pair.Value, view.Baseline);
                if (keep != null)
                {
                    inv.Databases[pair.Key] = keep;
                }
            }
            return inv;
        }

        // 接受基线时一个账套库用哪一份：这次有结果用这次的；这次失败用最近一次成功的（Previous，带上这个库的归属）；
        // 都没有时沿用旧基线里同一归属的那一份；还没有就不进基线（null）。
        internal static CompatScope Acceptable(CompatScope cur, CompatInventory baseline)
        {
            if (cur.Items != null)
            {
                return cur;
            }
            if (cur.Previous != null && cur.Previous.Items != null)
            {
                CompatScope good = new CompatScope();
                good.Name = cur.Name;
                good.Acc = cur.Acc;
                good.Year = cur.Year;
                good.CheckedAt = cur.Previous.CheckedAt;
                good.Items = cur.Previous.Items;
                return good;
            }
            CompatScope old;
            if (baseline != null && baseline.Databases.TryGetValue(cur.Name, out old) && old.Items != null
                && CompatScope.SameOwner(old, cur))
            {
                return old;
            }
            return null;
        }
    }
}
