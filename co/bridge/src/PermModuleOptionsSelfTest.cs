using System;
using System.Collections.Generic;
using System.Text;

namespace U8Co
{
    // --selftest 的模块数据权限选项部分（res/perm-module-options.json schema 与拼写校验、合成表门控逻辑、
    // 未知/缺省模块从严回退、PermRegistry.Module、PermCache 选项键、PermSnapshot.module_options 与指纹）：
    // 纯逻辑，不连库；不钉死生产数据文件的 verified 标志，核对选项后只需改数据文件。由 PermSelfTest.Run 调用。
    internal static class PermModuleOptionsSelfTest
    {
        public static void Run()
        {
            CheckTableSchemaAndPins();
            CheckParseValidation();
            CheckSyntheticGate();
            CheckArapAgingPersonPerm();
            CheckRegistryModules();
            CheckVoucherModules();
            CheckCacheKey();
            CheckSnapshotAndFingerprint();
        }

        // 钉住内嵌数据文件的 schema、对象清单与关键 U8 拼写/标志（不钉死生产 verified 标志或已核对条数）。
        static void CheckTableSchemaAndPins()
        {
            PermModuleOptions.Init();
            PermModuleOptionsTable table = PermModuleOptionsTable.EnsureLoaded();
            Expect("table version", table.Version == PermModuleOptionsTable.SchemaVersion);
            Expect("table modules", table.Modules.Count == 12);
            Expect("table objects", table.Objects.SetEquals(PermModuleOptionsTable.AllowedObjects()));
            Expect("table non-empty", table.AllSpecs.Length > 0);
            Pin(PermModuleOptions.ST, PermObj.Department, "bDepartmentCheck", null, false);
            Pin(PermModuleOptions.ST, PermObj.Position, "bPostionCheck", null, false);
            Expect("st no person", PermModuleOptions.Find(PermModuleOptions.ST, PermObj.Person) == null);
            Pin(PermModuleOptions.SA, PermObj.Department, "bAuth_Dep", null, false);
            Pin(PermModuleOptions.SA, PermObj.SaleType, "bauth_ST", null, false);
            Pin(PermModuleOptions.SA, PermObj.User, "bMaker", null, true);
            Pin(PermModuleOptions.PU, PermObj.Department, "bCheckDepartAuth", null, false);
            Expect("pu no warehouse", PermModuleOptions.Find(PermModuleOptions.PU, PermObj.Warehouse) == null);
            Pin(PermModuleOptions.AR, PermObj.Person, "PersonAuthCtrl", null, false);
            Pin(PermModuleOptions.AP, PermObj.Person, "PersonAuthCtrl", null, false);
            Pin(PermModuleOptions.QM, PermObj.Department, "bDepAuthControl", "bAuthControl", false);
            Pin(PermModuleOptions.QM, PermObj.Inventory, "bInvAuthControl", "bAuthControl", false);
            Pin(PermModuleOptions.GL, PermObj.Account, "bQryCtlSubj", null, false);
            Expect("gl no dsign", PermModuleOptions.Find(PermModuleOptions.GL, PermObj.Sign) == null);
            CheckLoadSqlMatchesActive(table);
        }

        // LoadSql 只包含已核对（verified=true）的选项与主开关，且不含死映射 bVouchCtlPZLB。
        static void CheckLoadSqlMatchesActive(PermModuleOptionsTable table)
        {
            string sql = table.LoadSql;
            HashSet<string> activeNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < table.ActiveSpecs.Length; i++)
            {
                PermOptionSpec spec = table.ActiveSpecs[i];
                Expect("active has option", spec.Option != null);
                activeNames.Add(spec.Option);
                Expect("load sql has " + spec.Option, sql.Contains("N'" + spec.Option + "'"));
                if (spec.Master != null)
                {
                    activeNames.Add(spec.Master);
                    Expect("load sql has master " + spec.Master, sql.Contains("N'" + spec.Master + "'"));
                }
            }
            for (int i = 0; i < table.AllSpecs.Length; i++)
            {
                PermOptionSpec spec = table.AllSpecs[i];
                if (!spec.Verified && spec.Option != null && !activeNames.Contains(spec.Option))
                {
                    Expect("load sql excludes unverified " + spec.Option, !sql.Contains("N'" + spec.Option + "'"));
                }
            }
            Expect("load sql excludes dsign", !sql.Contains("N'bVouchCtlPZLB'"));
        }

        // 负向校验：schema、version、未知键、非法模块、非法/未知对象、非法标识符、重复对、非布尔标志、null 选项组合均拒绝。
        static void CheckParseValidation()
        {
            string head = "{\"schema\":\"u8co.perm-module-options\",\"version\":1,\"modules\":[\"ST\"],\"objects\":[\"department\"],\"options\":[";
            ExpectBad("empty", "");
            ExpectBad("not json", "{bad");
            ExpectBad("wrong schema", "{\"schema\":\"other\",\"version\":1,\"modules\":[\"ST\"],\"objects\":[\"department\"],\"options\":[{\"module\":\"ST\",\"obj\":\"department\",\"option\":\"bDep\"}]}");
            ExpectBad("wrong version", "{\"schema\":\"u8co.perm-module-options\",\"version\":2,\"modules\":[\"ST\"],\"objects\":[\"department\"],\"options\":[{\"module\":\"ST\",\"obj\":\"department\",\"option\":\"bDep\"}]}");
            ExpectBad("extra top key", "{\"schema\":\"u8co.perm-module-options\",\"version\":1,\"extra\":1,\"modules\":[\"ST\"],\"objects\":[\"department\"],\"options\":[{\"module\":\"ST\",\"obj\":\"department\",\"option\":\"bDep\"}]}");
            ExpectBad("missing objects", "{\"schema\":\"u8co.perm-module-options\",\"version\":1,\"modules\":[\"ST\"],\"options\":[{\"module\":\"ST\",\"obj\":\"department\",\"option\":\"bDep\"}]}");
            ExpectBad("bad object in list", "{\"schema\":\"u8co.perm-module-options\",\"version\":1,\"modules\":[\"ST\"],\"objects\":[\"bogus\"],\"options\":[{\"module\":\"ST\",\"obj\":\"bogus\",\"option\":\"bDep\"}]}");
            ExpectBad("dup object", "{\"schema\":\"u8co.perm-module-options\",\"version\":1,\"modules\":[\"ST\"],\"objects\":[\"department\",\"department\"],\"options\":[{\"module\":\"ST\",\"obj\":\"department\",\"option\":\"bDep\"}]}");
            ExpectBad("bad module case", "{\"schema\":\"u8co.perm-module-options\",\"version\":1,\"modules\":[\"st\"],\"objects\":[\"department\"],\"options\":[{\"module\":\"st\",\"obj\":\"department\",\"option\":\"bDep\"}]}");
            ExpectBad("dup module", "{\"schema\":\"u8co.perm-module-options\",\"version\":1,\"modules\":[\"ST\",\"ST\"],\"objects\":[\"department\"],\"options\":[{\"module\":\"ST\",\"obj\":\"department\",\"option\":\"bDep\"}]}");
            CheckParseValidationMore(head);
        }

        static void CheckParseValidationMore(string head)
        {
            ExpectBad("extra option key", head + "{\"module\":\"ST\",\"obj\":\"department\",\"option\":\"bDep\",\"extra\":1}]}");
            ExpectBad("unknown module", head + "{\"module\":\"SA\",\"obj\":\"department\",\"option\":\"bDep\"}]}");
            ExpectBad("unknown obj", head + "{\"module\":\"ST\",\"obj\":\"customer\",\"option\":\"bDep\"}]}");
            ExpectBad("bad option sql", head + "{\"module\":\"ST\",\"obj\":\"department\",\"option\":\"bDep' OR 1=1\"}]}");
            ExpectBad("bad option digit", head + "{\"module\":\"ST\",\"obj\":\"department\",\"option\":\"1bad\"}]}");
            ExpectBad("bad option newline", head + "{\"module\":\"ST\",\"obj\":\"department\",\"option\":\"bDep\\n\"}]}");
            ExpectBad("bad master ident", head + "{\"module\":\"ST\",\"obj\":\"department\",\"option\":\"bDep\",\"master\":\"bad name\"}]}");
            ExpectBad("dup pair", head + "{\"module\":\"ST\",\"obj\":\"department\",\"option\":\"bA\"},{\"module\":\"ST\",\"obj\":\"department\",\"option\":\"bB\"}]}");
            ExpectBad("bad inverted type", head + "{\"module\":\"ST\",\"obj\":\"department\",\"option\":\"bDep\",\"inverted\":\"true\"}]}");
            ExpectBad("bad verified type", head + "{\"module\":\"ST\",\"obj\":\"department\",\"option\":\"bDep\",\"verified\":0}]}");
            ExpectBad("null option verified", head + "{\"module\":\"ST\",\"obj\":\"department\",\"option\":null}]}");
            ExpectBad("null option with master", head + "{\"module\":\"ST\",\"obj\":\"department\",\"option\":null,\"master\":\"bM\",\"verified\":false}]}");
            ExpectBad("null option inverted", head + "{\"module\":\"ST\",\"obj\":\"department\",\"option\":null,\"inverted\":true,\"verified\":false}]}");
        }

        // 用合成表验证全部门控逻辑：普通/取反/主开关做与、未核对（具名与 option:null）保持账套开关、
        // 已知无选项模块不受控、未知/缺省模块从严按账套开关过滤、主管/数据权限管理员豁免、LoadSql 与 ToJson 过滤未核对项。
        static void CheckSyntheticGate()
        {
            PermModuleOptionsTable syn = SyntheticTable();
            Expect("syn active count", syn.ActiveSpecs.Length == 4);
            Expect("syn sql verified only", syn.LoadSql.Contains("N'bDep'") && syn.LoadSql.Contains("N'bMaker'")
                && syn.LoadSql.Contains("N'bMaster'") && !syn.LoadSql.Contains("N'bUnver'"));
            CheckSyntheticEval(syn);
            CheckSyntheticControls(syn);
        }

        static PermModuleOptionsTable SyntheticTable()
        {
            string json = "{\"schema\":\"u8co.perm-module-options\",\"version\":1,"
                + "\"modules\":[\"ST\",\"SA\",\"QM\",\"FA\",\"MO\",\"CA\",\"GL\"],"
                + "\"objects\":[\"department\",\"user\",\"inventory\",\"warehouse\",\"code\"],"
                + "\"options\":["
                + "{\"module\":\"ST\",\"obj\":\"department\",\"option\":\"bDep\"},"
                + "{\"module\":\"SA\",\"obj\":\"user\",\"option\":\"bMaker\",\"inverted\":true},"
                + "{\"module\":\"QM\",\"obj\":\"department\",\"option\":\"bQmDep\",\"master\":\"bMaster\"},"
                + "{\"module\":\"GL\",\"obj\":\"code\",\"option\":\"bSubj\"},"
                + "{\"module\":\"FA\",\"obj\":\"department\",\"option\":\"bUnver\",\"verified\":false},"
                + "{\"module\":\"MO\",\"obj\":\"inventory\",\"option\":null,\"verified\":false}"
                + "]}";
            return PermModuleOptionsTable.Parse(json);
        }

        static void CheckSyntheticEval(PermModuleOptionsTable syn)
        {
            PermModuleOptions empty = PermModuleOptions.FromRows(new List<Dictionary<string, object>>(), syn);
            Expect("syn empty off", !empty.IsOn("ST", "department") && !empty.IsOn("SA", "user"));
            List<Dictionary<string, object>> rows = new List<Dictionary<string, object>>();
            rows.Add(OptRow("SA", "bMaker", "True"));
            rows.Add(OptRow("QM", "bQmDep", "True"));
            rows.Add(OptRow("QM", "bMaster", "False"));
            rows.Add(OptRow("GL", "bSubj", "1"));
            rows.Add(OptRow("FA", "bUnver", "True"));
            PermModuleOptions a = PermModuleOptions.FromRows(rows, syn);
            Expect("syn inverted true off", !a.IsOn("SA", "user"));
            Expect("syn master off", !a.IsOn("QM", "department"));
            Expect("syn gl on", a.IsOn("GL", "code"));
            Expect("syn unverified ignored", !a.IsOn("FA", "department") && !a.IsOn("MO", "inventory"));
            Dictionary<string, object> json = a.ToJson();
            Expect("syn json active modules only", json.ContainsKey("ST") && json.ContainsKey("GL")
                && !json.ContainsKey("FA") && !json.ContainsKey("MO"));
            rows.Add(OptRow("SA", "bMaker", "False"));
            rows.Add(OptRow("QM", "bMaster", "True"));
            PermModuleOptions b = PermModuleOptions.FromRows(rows, syn);
            Expect("syn inverted false on", b.IsOn("SA", "user"));
            Expect("syn master and opt on", b.IsOn("QM", "department"));
        }

        static void CheckSyntheticControls(PermModuleOptionsTable syn)
        {
            PermContext p = BaseCtx();
            p.ModuleOptions = new PermModuleOptions(syn);
            p.On.Add(PermObj.Department);
            p.On.Add(PermObj.Inventory);
            p.On.Add(PermObj.Account);
            Expect("syn verified off", !p.Controls(PermObj.Department, "ST"));
            Expect("syn archive null keeps switch", p.Controls(PermObj.Department, null));
            Expect("syn archive blank keeps switch", p.Controls(PermObj.Department, "  "));
            Expect("syn unknown module fails closed", p.Controls(PermObj.Department, "ZZ")
                && p.Controls(PermObj.Inventory, "ZZ"));
            Expect("syn unverified named keeps switch", p.Controls(PermObj.Department, "FA"));
            Expect("syn unverified null opt keeps switch", p.Controls(PermObj.Inventory, "MO"));
            Expect("syn known no-option uncontrolled", !p.Controls(PermObj.Inventory, "CA")
                && !p.Controls(PermObj.Inventory, "ST"));
            Expect("syn gl code gated", !p.Controls(PermObj.Account, "GL"));
            p.SetOption("ST", PermObj.Department, true);
            Expect("syn verified on", p.Controls(PermObj.Department, "ST"));
            Expect("syn switch off", !p.Controls(PermObj.Warehouse, "ZZ"));
            CheckSyntheticExempt(p);
        }

        static void CheckSyntheticExempt(PermContext p)
        {
            p.DataAdmin.Add(PermObj.Department);
            Expect("syn admin exempt", !p.Controls(PermObj.Department, "ST")
                && !p.Controls(PermObj.Department, "FA") && !p.Controls(PermObj.Department, "ZZ"));
            p.DataAdmin.Remove(PermObj.Department);
            p.Supervisor = true;
            Expect("syn supervisor exempt", !p.Controls(PermObj.Department, "ST")
                && !p.Controls(PermObj.Department, "FA") && !p.Controls(PermObj.Department, "ZZ"));
        }

        // 账龄分析业务员数据权限走唯一属主表（AR / AP PersonAuthCtrl），不再单独查 AccInformation。
        static void CheckArapAgingPersonPerm()
        {
            PermContext p = BaseCtx();
            p.On.Add(PermObj.Person);
            p.Codes[PermObj.Person] = new HashSet<string>(new string[] { "P900001" }, StringComparer.OrdinalIgnoreCase);
            StringBuilder sb = new StringBuilder();
            List<object> args = new List<object>();
            ReportsArapAging.AppendPersonPerm(sb, args, p, "ar");
            Expect("aging ar person off", sb.Length == 0 && args.Count == 0);
            p.SetOption(PermModuleOptions.AR, PermObj.Person, true);
            ReportsArapAging.AppendPersonPerm(sb, args, p, "ar");
            Expect("aging ar person on", sb.ToString() == " AND (NULLIF(LTRIM(RTRIM(m.psn)), N'') IS NULL OR m.psn IN (?))"
                && args.Count == 1 && (string)args[0] == "P900001");
            sb.Length = 0;
            args.Clear();
            ReportsArapAging.AppendPersonPerm(sb, args, p, "ap");
            Expect("aging ap person still off", sb.Length == 0 && args.Count == 0);
        }

        // 登记表完整性：除 archive:* / write:archive:* 外，凡带记录级 PermObj 的规则必须声明已知 Module 且绑定到每个 PermObj。
        static void CheckRegistryModules()
        {
            List<string> bad = new List<string>();
            foreach (string key in PermRegistry.Keys())
            {
                PermRule rule = PermRegistry.ForKey(key);
                bool archive = key.StartsWith("archive:", StringComparison.Ordinal)
                    || key.StartsWith("write:archive:", StringComparison.Ordinal);
                if (archive)
                {
                    if (rule.Module != null)
                    {
                        bad.Add("archive has module: " + key);
                    }
                    continue;
                }
                if (rule.Objs.Length > 0 && (!PermModuleOptions.IsKnownModule(rule.Module) || !AllBound(rule)))
                {
                    bad.Add(key);
                }
            }
            Expect("registry modules: " + string.Join(", ", bad.ToArray()), bad.Count == 0);
        }

        // 单据规则的所属模块钉住到卡片首个 cSub_Id。
        static void CheckVoucherModules()
        {
            CheckModGroup(PermModuleOptions.ST, "purchase_in", "other_in", "other_out", "product_in", "material_out",
                "sale_out", "stock_opening", "transfer", "shape_change", "assembly", "disassembly",
                "transfer_request", "stock_check", "position_adjust", "material_app", "scrap_record", "scrap_disposal");
            CheckModGroup(PermModuleOptions.SA, "sale_order", "dispatch", "sale_invoice", "sale_return",
                "sale_return_apply", "sale_quote", "inventory_price_adjust");
            CheckModGroup(PermModuleOptions.PU, "purchase_order", "arrival", "purchase_invoice", "purchase_return",
                "arrival_reject", "purchase_requisition", "purchase_settle", "vendor_price_adjust");
            CheckModGroup(PermModuleOptions.AR, "ar_receipt", "ar_bill", "ar_refund", "ar_note");
            CheckModGroup(PermModuleOptions.AP, "ap_payment", "ap_bill", "ap_refund", "ap_note");
            CheckModGroup(PermModuleOptions.IA, "ia_adjust");
            CheckModGroup(PermModuleOptions.MO, "production_order");
            CheckModGroup(PermModuleOptions.BO, "bom");
            CheckModGroup(PermModuleOptions.QM, "qm_incoming_inspect", "qm_product_inspect", "qm_incoming_check",
                "qm_product_check", "qm_incoming_reject", "qm_product_reject", "qm_other_inspect", "qm_other_check");
        }

        // 选项变化导致缓存键变化并触发重新加载；Forget 仍按账套 + 操作员清掉带选项段的条目。
        static void CheckCacheKey()
        {
            PermModuleOptions a = new PermModuleOptions();
            PermModuleOptions b = new PermModuleOptions();
            b.Set(PermModuleOptions.ST, PermObj.Department, true);
            string sa = a.Signature();
            string sb = b.Signature();
            Expect("sig differs", sa != sb);
            Expect("key differs", PermCache.KeyOf("998", 2026, 2026, "op001", sa)
                != PermCache.KeyOf("998", 2026, 2026, "op001", sb));
            int was = PermCache.Seconds;
            try
            {
                PermCache.Configure(60);
                PermCache.Clear();
                int loads = 0;
                Func<PermContext> make = delegate { loads++; PermContext x = BaseCtx(); x.LoadedTicks = DateTime.UtcNow.Ticks; return x; };
                PermCache.Get("998", 2026, 2026, "op001", sa, make);
                PermCache.Get("998", 2026, 2026, "op001", sa, make);
                PermCache.Get("998", 2026, 2026, "op001", sb, make);
                Expect("cache reloads on option change", loads == 2 && PermCache.Count == 2);
                PermCache.Forget("998", "OP001");
                Expect("cache forget clears option keys", PermCache.Count == 0);
            }
            finally
            {
                PermCache.Configure(was);
                PermCache.Clear();
            }
        }

        // perm/snapshot 与指纹按当前数据文件的已核对选项输出；任一已核对选项变化时指纹随之变化。
        static void CheckSnapshotAndFingerprint()
        {
            PermModuleOptionsTable table = PermModuleOptionsTable.EnsureLoaded();
            PermContext a = BaseCtx();
            Dictionary<string, object> bodyA = PermSnapshot.ToJson(a);
            Dictionary<string, object> modsA = bodyA["module_options"] as Dictionary<string, object>;
            Expect("snap module_options count", modsA != null && modsA.Count == table.ActiveModules.Length);
            for (int i = 0; i < table.ActiveModules.Length; i++)
            {
                Expect("snap has active module", modsA.ContainsKey(table.ActiveModules[i]));
            }
            string fpA = (string)bodyA["fingerprint"];
            Expect("snap fp of matches", fpA == PermSnapshot.FingerprintOf(a));
            a.SetOption(PermModuleOptions.ST, PermObj.Department, true);
            Dictionary<string, object> bodyB = PermSnapshot.ToJson(a);
            Dictionary<string, object> stB = ((Dictionary<string, object>)bodyB["module_options"])[PermModuleOptions.ST] as Dictionary<string, object>;
            Expect("snap st dep true", stB != null && (bool)stB[PermObj.Department]);
            Expect("snap fp changes on option", fpA != (string)bodyB["fingerprint"]
                && (string)bodyB["fingerprint"] == PermSnapshot.FingerprintOf(a));
        }

        static void CheckModGroup(string module, params string[] kinds)
        {
            for (int i = 0; i < kinds.Length; i++)
            {
                PermRule rule = PermRegistry.ForKey("voucher:" + kinds[i]);
                Expect("voucher module " + kinds[i], rule != null && rule.Module == module);
            }
        }

        static bool AllBound(PermRule rule)
        {
            for (int i = 0; i < rule.Objs.Length; i++)
            {
                // 采购读报表的入库行沿用采购入库单的仓库权限（库存管理），见 PuListRules。
                bool receiptWarehouse = rule.Module == PermModuleOptions.PU && rule.Objs[i].Obj == PermObj.Warehouse
                    && rule.Objs[i].Module == PermModuleOptions.ST;
                if (rule.Objs[i].Module != rule.Module && !receiptWarehouse)
                {
                    return false;
                }
            }
            return true;
        }

        static void Pin(string module, string obj, string opt, string master, bool inverted)
        {
            PermOptionSpec spec = PermModuleOptions.Find(module, obj);
            Expect("pin " + module + ":" + obj, spec != null && spec.Option == opt
                && spec.Master == master && spec.Inverted == inverted);
        }

        static void ExpectBad(string name, string json)
        {
            try
            {
                PermModuleOptionsTable.Parse(json);
            }
            catch (InvalidOperationException)
            {
                return;
            }
            throw new InvalidOperationException("perm module options parse should fail: " + name);
        }

        static Dictionary<string, object> OptRow(string module, string name, string value)
        {
            Dictionary<string, object> row = new Dictionary<string, object>();
            row["m"] = module;
            row["n"] = name;
            row["v"] = value;
            return row;
        }

        static PermContext BaseCtx()
        {
            PermContext p = new PermContext();
            p.Acc = "998";
            p.Operator = "op001";
            p.Year = 2026;
            p.DateYear = 2026;
            p.AcctYear = 2026;
            return p;
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException("perm module options " + name);
            }
        }
    }
}
