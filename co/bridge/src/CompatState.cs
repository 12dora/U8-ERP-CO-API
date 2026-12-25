using System;
using System.Collections.Generic;

namespace U8Co
{
    // 一轮服务器侧探测的结果：各节清单（整轮失败时各节都是失败），或整体失败的原因。TimedOut 表示超过了这一轮的时限
    // （子线程的结果不再采用）。Id 是开始这一轮时取的递增编号（发布按它排序）；SigEntries / SigError 是签名核对的结果，
    // 发布这一轮时才交给 SigCheck（CompatServer.PublishSig）。
    internal sealed class CompatRound
    {
        public long Id;
        public List<CompatScope> Sections = new List<CompatScope>();
        public string Error;
        public bool TimedOut;
        public string CheckedAt;
        public long DurationMs;
        public List<SigEntry> SigEntries;
        public Exception SigError;

        // 各节都成功。
        public bool Complete
        {
            get { return Error == null && Sections.TrueForAll(delegate(CompatScope scope) { return scope.Error == null; }); }
        }
    }

    // 进程内的兼容性自检状态：最近一次观测连同自动记录是一份不可变的 CompatInventory（state.json 的内容），基线另一份。
    // 修改与评估（纯内存）在 Mutate 里串行；Gate 里只换入新的不可变 CompatSnapshot，健康检查、meta、compat/status 只读这个快照。
    // 文件读写与审计都不在锁里：服务里由 u8co-compat 线程经 CompatOutbox 写出，命令行（Persist 为 false，不写 state.json）
    // 在调用线程上写出。
    internal static class CompatState
    {
        const int DriftKeys = 20;
        static readonly object Gate = new object();
        static readonly object Mutate = new object();
        static CompatSnapshot _view = CompatSnapshot.Empty();
        // 以下只在 Mutate 里读写。
        static CompatInventory _state = CompatInventory.NewState();
        // 文件里的，或已交给 CompatOutbox 去写的那一份；与 _state 不同就要写。
        static CompatInventory _saved = _state;
        static CompatInventory _baseline;
        static string[] _vendors = new string[0];
        // state.json 读不了的原因：没恢复之前不写它、也不自动记录。
        static string _stateError;
        static string _writeError;
        static string _baselineError;
        static string _baselineNote;
        static DateTime _baselineMtime = DateTime.MinValue;
        static bool _serverDone;
        static string _serverError;
        static bool _persist;
        static long _lastRound;

        // serverOnly：各文件都先去掉账套库部分再校验（--check-compat 只评估服务器侧，账套库部分的问题不影响它）。
        public static void Load(bool persist, bool serverOnly, string[] vendors)
        {
            lock (Mutate)
            {
                _persist = persist;
                _vendors = vendors;
            }
            ReadState(serverOnly);
            ReadBaseline(serverOnly);
            AfterChange();
        }

        // u8co-compat 线程上每分钟调用：baseline.json 换了、或两个文件上次读不了的，在锁外重读，按缓存的清单重算，不重新探测。
        public static void Refresh()
        {
            DateTime mtime = CompatStore.BaselineMtime();
            bool state;
            bool baseline;
            lock (Mutate)
            {
                state = _stateError != null;
                baseline = _baselineError != null || mtime != _baselineMtime;
            }
            if (state)
            {
                ReadState(false);
            }
            if (baseline)
            {
                ReadBaseline(false);
            }
            if (state || baseline)
            {
                AfterChange();
            }
        }

        static void ReadState(bool serverOnly)
        {
            string error;
            string note;
            CompatInventory file = CompatStore.Read(false, serverOnly, out error, out note);
            lock (Mutate)
            {
                PostStore(error, _stateError);
                PostStore(note, null);
                _stateError = error;
                if (file != null)
                {
                    _saved = file;
                    _state = Overlay(file, _state);
                }
                Publish();
            }
        }

        static void ReadBaseline(bool serverOnly)
        {
            DateTime mtime = CompatStore.BaselineMtime();
            string error;
            string note;
            CompatInventory baseline = CompatStore.Read(true, serverOnly, out error, out note);
            lock (Mutate)
            {
                PostStore(error, _baselineError);
                PostStore(note, _baselineNote);
                _baseline = baseline;
                _baselineError = error;
                _baselineNote = note;
                _baselineMtime = mtime;
                Publish();
            }
        }

        // state.json 写出的结果（CompatOutbox）：写不进去的留在那里下次再写，原因记进状态。
        internal static void Written(string problem)
        {
            lock (Mutate)
            {
                if (problem != _writeError)
                {
                    PostStore(problem, null);
                    _writeError = problem;
                    Publish();
                }
            }
        }

        // 同一个问题只记一次审计。
        static void PostStore(string problem, string before)
        {
            if (problem != null && problem != before)
            {
                Dictionary<string, object> evt = new Dictionary<string, object>();
                evt["error"] = problem;
                CompatOutbox.Post("compat_store_error", evt);
            }
        }

        // 文件里的一份，加上读到它之前本进程已有的观测。
        internal static CompatInventory Overlay(CompatInventory file, CompatInventory mine)
        {
            CompatInventory next = file.Copy();
            next.CheckedAt = mine.CheckedAt ?? file.CheckedAt;
            foreach (CompatScope scope in mine.Sections.Values)
            {
                Put(next.Sections, scope, file.Sections);
            }
            foreach (CompatScope scope in mine.Databases.Values)
            {
                Merge(next, scope);
            }
            return mine.Sections.Count + mine.Databases.Count == 0 ? file : next;
        }

        static void Put(Dictionary<string, CompatScope> sections, CompatScope scope, Dictionary<string, CompatScope> before)
        {
            CompatScope old;
            before.TryGetValue(scope.Name, out old);
            sections[scope.Name] = scope.After(old);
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
                _state = Observed(_state, round);
                _serverDone = true;
                _serverError = round.Error;
                Dictionary<string, object> sig = CompatServer.PublishSig(round);
                CompatSnapshot view = Publish();
                CompatOutbox.Post("signature_check", sig);
                CompatOutbox.Post("compat_check", CompatAudit.Check(view.Eval, round));
            }
            AfterChange();
            return true;
        }

        // 一轮能不能发布：不比已发布的那轮旧（编号不小于它），且没过调用方的截止时刻。
        internal static bool Accepts(long id, long lastPublished, DateTime deadline, DateTime nowUtc)
        {
            return id >= lastPublished && nowUtc <= deadline;
        }

        // 换上这一轮的各节；CheckedAt 只在各节都成功时前进。
        internal static CompatInventory Observed(CompatInventory state, CompatRound round)
        {
            CompatInventory next = state.Copy();
            next.Sections.Clear();
            for (int i = 0; i < round.Sections.Count; i++)
            {
                Put(next.Sections, round.Sections[i], state.Sections);
            }
            next.CheckedAt = round.Complete ? round.CheckedAt : state.CheckedAt;
            return next;
        }

        // 账套库的结果。没有库名的（库名都没取到）和缺少账套号的账套库不进清单，只记审计。
        // 已过 deadline（在锁里判断）时什么都不发布，返回 false。调用方持有这些库的认领（CompatClaims）。
        public static bool RecordDb(List<CompatScope> scopes, long durationMs, DateTime deadline)
        {
            lock (Mutate)
            {
                if (DateTime.UtcNow > deadline)
                {
                    return false;
                }
                CompatInventory next = _state.Copy();
                List<CompatScope> kept = scopes.FindAll(delegate(CompatScope scope) { return Merge(next, scope); });
                _state = next;
                CompatSnapshot view = Publish();
                for (int i = 0; i < scopes.Count; i++)
                {
                    CompatOutbox.Post("compat_db", kept.Contains(scopes[i])
                        ? CompatAudit.Db(view.Eval, scopes[i].Name, durationMs) : Unrecorded(scopes[i], durationMs));
                }
            }
            AfterChange();
            return true;
        }

        // UFSystem 用规范名、不带账套；同一个库沿用已有的库名写法；失败的一份保留同一归属的最近一次成功的内容
        // （账套号不同的旧范围直接被取代，不沿用它的清单）。不收的返回 false。
        internal static bool Merge(CompatInventory next, CompatScope scope)
        {
            bool system = CompatScope.IsSystemDb(scope.Name);
            if (scope.Name == null || (!system && string.IsNullOrEmpty(scope.Acc)))
            {
                return false;
            }
            CompatScope old;
            next.Databases.TryGetValue(scope.Name, out old);
            CompatScope mine = scope.Copy();
            mine.Name = system ? CompatDbProbe.UfSystem : old == null ? scope.Name : old.Name;
            mine.Acc = system ? null : scope.Acc;
            mine.Year = system ? 0 : scope.Year;
            next.Databases[mine.Name] = mine.After(CompatScope.SameOwner(old, mine) ? old : null);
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

        // 调用方持有 Mutate：评估（纯内存），把基线之后新监控的部分记进 _state，变了就交去写，在 Gate 里换入新快照；
        // summary 变成 drift 时排一条 compat_drift。没有基线时保留已有的记录：基线可能只是一时读不到。
        static CompatSnapshot Publish()
        {
            CompatEvalInput input = new CompatEvalInput();
            input.Latest = _state;
            input.Baseline = _baseline;
            input.Recorded = _baseline == null ? null : CompatAdopt.For(_baseline, _state.Recorded);
            input.Vendors = _vendors;
            input.BaselineNote = _baselineNote;
            input.ServerDone = _serverDone;
            input.ServerError = _serverError;
            input.StoreError = _baselineError ?? _stateError ?? _writeError;
            CompatEval eval = CompatDiff.Evaluate(input);
            bool records = _persist && _stateError == null;
            CompatInventory recorded = Recorded(input, eval, records);
            if (records)
            {
                Save(recorded);
            }
            CompatSnapshot view = CompatSnapshot.Build(eval, _state, _baseline,
                _baseline == null ? 0 : CompatAdopt.Count(recorded));
            if (eval.Summary == "drift" && View.Summary != "drift")
            {
                CompatOutbox.Post("compat_drift", CompatAudit.Drift(eval, DriftKeys));
            }
            lock (Gate)
            {
                _view = view;
            }
            return view;
        }

        // 评估之后的自动记录。records 为 false（命令行，或 state.json 读不了）时不加：不会保存的不算已记录。
        // 没有基线时原样保留。
        internal static CompatInventory Recorded(CompatEvalInput input, CompatEval eval, bool records)
        {
            if (input.Recorded == null)
            {
                return input.Latest.Recorded;
            }
            return records ? CompatAdopt.Add(input.Recorded, eval) : input.Recorded;
        }

        static void Save(CompatInventory recorded)
        {
            if (recorded != _state.Recorded)
            {
                _state = _state.Copy();
                _state.Recorded = recorded;
            }
            if (_state != _saved)
            {
                _saved = _state;
                CompatOutbox.Save(_state);
            }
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

        public static string HealthFragment()
        {
            return View.Health;
        }

        public static Dictionary<string, object> MetaView()
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["summary"] = View.Summary;
            return body;
        }

        public static Dictionary<string, object> StatusBody(bool detail)
        {
            return View.Status(detail);
        }

        // 各账套库最近一次成功探测的本地日期（日常顺带探测去重用）。按别的引用清单探测的不算：桥升级换了清单，当天也重探。
        public static Dictionary<string, DateTime> DbDates()
        {
            Dictionary<string, DateTime> dates = new Dictionary<string, DateTime>(CompatNames.Comparer);
            HashSet<string> watched = CompatRefs.Watched();
            foreach (CompatScope scope in View.Latest.Databases.Values)
            {
                if (watched.SetEquals(scope.Watched))
                {
                    dates[scope.Name] = CompatTime.LocalDate(scope.CheckedAt);
                }
            }
            return dates;
        }

        // 本进程最近一轮服务器侧探测失败的原因（接受基线前检查）；成功为 null，还没跑为「还没有探测」。
        public static string ServerProblem()
        {
            lock (Mutate)
            {
                if (!_serverDone)
                {
                    return "还没有探测";
                }
                if (_serverError != null)
                {
                    return _serverError;
                }
                foreach (CompatScope scope in _state.Sections.Values)
                {
                    if (scope.Error != null)
                    {
                        return scope.Name + "：" + scope.Error;
                    }
                }
                return null;
            }
        }

        // state.json 读不了的原因；没有问题为 null。
        public static string StateError
        {
            get
            {
                lock (Mutate)
                {
                    return _stateError;
                }
            }
        }

        public static CompatAccept Accept(string note)
        {
            lock (Mutate)
            {
                return new CompatAccept(_state, _baseline, note);
            }
        }
    }
}
