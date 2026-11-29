using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;

namespace U8Co
{
    // 总账选项修改 gl/options（第二级写入，只对测试账套开放）：U8 客户端「总账 → 设置 → 选项」的保存（GL010802）。
    // 名字和值先由 GlOptionsCheck 查清楚（U8 的 Dao 把值拼进 SQL、不看 bEnable），再照 U8 界面的做法调用总账 .NET 组件
    // UFIDA.U8.GL.Dal.AccInformationDao：GetVoucherControlsParameters() 取当前的整份选项字典（总账与辅助核算），改请求里的键，
    // SaveOptions(整份字典) 保存（只给部分键 U8 会出错）。它自己提交；U8 同时把库里存成 1 / 0 的布尔值规整成 True / False。
    // 预演（validate）在取到字典、算好改动后停在 SaveOptions 之前。保存后在新连接上回读请求的各项，不符 504 outcome_unknown。
    internal static class GlOptions
    {
        static readonly GlNet Net = new GlNet("U8 总账选项组件不可用：");
        const string DaoType = "UFIDA.U8.GL.Dal.AccInformationDao";

        public static ApiResult Run(WorkContext ctx)
        {
            if (ctx.Session == null)
            {
                throw new BridgeException(500, "internal", "总账选项修改需要登录对象");
            }
            TestAccountGate.Require(ctx.Item, GlOptionsReq.TestOnly);
            GlOptionsAsk ask = GlOptionsReq.Parse(ctx.Item.Body, GlState.LoginYear(ctx));
            PermCheck.RequireRule(PermCheck.Of(ctx), PermRegistry.ForKey(GlOptionsReq.Rule));
            CoRows.Note(ctx.Item, "总账选项 " + ask.Summary());
            GlOptionsCheck.Resolve(ctx.Conn, ask);
            string conn = GlPostSql.Text(AdoXml.ConnectionString(ctx.Session.Login, ctx.Config));
            GlNetLogin login = GlNetLogin.Of(ctx, conn, ask.Year);
            object dict = null;
            GlNetCtx.Run(Net, login, delegate { dict = Load(ask); });
            Preview(ctx, ask);
            Save(ctx, ask, login, dict);
            return Readback(ctx, ask);
        }

        // 取 U8 的整份选项字典，改请求里的键。字典里没有的名字（U8 选项界面不管的项）不收。
        static object Load(GlOptionsAsk ask)
        {
            Type dao = Net.TypeIn("LZW", "UFIDA.U8.GL.Dal", DaoType);
            MethodInfo get = Net.NeedMethod(dao, "GetVoucherControlsParameters", Type.EmptyTypes);
            IDictionary dict = GlNet.New(dao, get, new object[0]) as IDictionary;
            if (dict == null)
            {
                throw Net.Unavailable("GetVoucherControlsParameters 没有返回选项字典");
            }
            foreach (GlOptionItem item in ask.Items)
            {
                string key = KeyOf(dict, item.Name);
                if (key == null)
                {
                    throw GlOptionsCheck.NotAllowed(item.Name);
                }
                item.Name = key;
                item.DictBefore = dict[key];
                dict[key] = item.Value;
            }
            return dict;
        }

        // 先按原样找，再不区分大小写找。
        static string KeyOf(IDictionary dict, string name)
        {
            if (dict.Contains(name))
            {
                return name;
            }
            foreach (object key in dict.Keys)
            {
                string text = key as string;
                if (text != null && string.Equals(text, name, StringComparison.OrdinalIgnoreCase))
                {
                    return text;
                }
            }
            return null;
        }

        static void Preview(WorkContext ctx, GlOptionsAsk ask)
        {
            if (!DryRun.Active)
            {
                return;
            }
            Dictionary<string, object> items = new Dictionary<string, object>();
            foreach (GlOptionItem item in ask.Items)
            {
                Dictionary<string, object> one = new Dictionary<string, object>();
                one["type"] = item.Type;
                one["before"] = item.DictBefore == null ? "" : Convert.ToString(item.DictBefore, CultureInfo.InvariantCulture);
                one["after"] = GlOptionsCheck.Typed(item);
                items[item.Name] = one;
            }
            Dictionary<string, object> detail = new Dictionary<string, object>();
            detail["fiscal_year"] = ask.Year;
            detail["items"] = items;
            DryRun.Set("options", detail);
            DryRun.Stop(ctx, "AccInformationDao.SaveOptions");
        }

        // U8 抛异常：回读请求的各项，都还是原值说明没写进去（409 u8_rejected），否则结果未知（504）。
        static void Save(WorkContext ctx, GlOptionsAsk ask, GlNetLogin login, object dict)
        {
            try
            {
                GlNetCtx.Run(Net, login, delegate { SaveAll(dict); });
            }
            catch (Exception ex)
            {
                BridgeException bridge = ex as BridgeException;
                if (bridge != null && bridge.Status == 503)
                {
                    throw;
                }
                string text = GlPostTx.FirstLine(ex.Message);
                CoRows.Note(ctx.Item, "GlOptions " + ex.GetType().Name + " " + text);
                if (!Unchanged(ctx, ask))
                {
                    throw new BridgeException(504, "outcome_unknown", "U8 保存总账选项时出错（" + text + "），但选项已有变动；请先用 reports/options 核对");
                }
                throw new BridgeException(409, "u8_rejected", "U8 拒绝保存总账选项：" + text + "，未改动");
            }
        }

        static void SaveAll(object dict)
        {
            Type dao = Net.TypeIn("LZW", "UFIDA.U8.GL.Dal", DaoType);
            Type full = typeof(Dictionary<string, object>);
            MethodInfo save = Net.NeedMethod(dao, "SaveOptions", new Type[] { full });
            object arg = full.IsInstanceOfType(dict) ? dict : Copy((IDictionary)dict);
            GlNet.New(dao, save, new object[] { arg });
        }

        static Dictionary<string, object> Copy(IDictionary dict)
        {
            Dictionary<string, object> copy = new Dictionary<string, object>();
            foreach (DictionaryEntry e in dict)
            {
                copy[Convert.ToString(e.Key, CultureInfo.InvariantCulture)] = e.Value;
            }
            return copy;
        }

        static bool Unchanged(WorkContext ctx, GlOptionsAsk ask)
        {
            object fresh = null;
            try
            {
                fresh = ctx.OpenFresh();
                foreach (GlOptionItem item in ask.Items)
                {
                    string now = GlOptionsCheck.Read(fresh, ask.Year, item);
                    if (now == null || now.Trim() != item.Before.Trim())
                    {
                        return false;
                    }
                }
                return true;
            }
            catch (Exception)
            {
                return false;
            }
            finally
            {
                AdoXml.Close(fresh);
            }
        }

        // 已提交。回读失败或值不符都是 504 outcome_unknown。
        static ApiResult Readback(WorkContext ctx, GlOptionsAsk ask)
        {
            object fresh = null;
            try
            {
                fresh = ctx.OpenFresh();
                Dictionary<string, object> items = new Dictionary<string, object>();
                foreach (GlOptionItem item in ask.Items)
                {
                    string now = GlOptionsCheck.Read(fresh, ask.Year, item);
                    if (now == null || !GlOptionsCheck.Same(item, now))
                    {
                        throw Unknown(ask, "回读 " + item.Name + " 与请求不符");
                    }
                    items[item.Name] = GlOptionsCheck.Typed(item);
                }
                Dictionary<string, object> body = new Dictionary<string, object>();
                body["ok"] = true;
                body["saved"] = ask.Items.Count;
                body["items"] = items;
                return ApiResult.Ok(body);
            }
            catch (BridgeException)
            {
                throw;
            }
            catch (Exception ex)
            {
                CoRows.Note(ctx.Item, "GlOptionsReadback " + ex.Message);
                throw Unknown(ask, "回读失败");
            }
            finally
            {
                AdoXml.Close(fresh);
            }
        }

        static BridgeException Unknown(GlOptionsAsk ask, string what)
        {
            return new BridgeException(504, "outcome_unknown", "总账选项已保存，但" + what + "（" + ask.Summary()
                + "）；请先用 reports/options 核对，不要直接重试");
        }
    }
}
