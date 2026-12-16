using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace U8Co
{
    // --selftest 的采购改价字段族部分（PuPriceOverride）：直接读取与 API 共用的内嵌夹具 res/pu-price-keys.json，
    // 核对 IsKey 三个档位（基础价格税率键、本币无税单价键、无税金额键）及互斥校验。不连库、不建 COM。
    internal static class PuPriceOverrideSelfTest
    {
        const string Resource = "res/pu-price-keys.json";

        public static void Run()
        {
            Dictionary<string, object> spec = LoadFixture();
            string[] baseKeys = TextArray(spec, "base_keys");
            string unitCost = TextValue(spec, "unit_cost_key");
            string money = TextValue(spec, "money_key");
            Expect("pu price base count", baseKeys.Length == 3);
            for (int i = 0; i < baseKeys.Length; i++)
            {
                string k = baseKeys[i];
                Expect("pu price base " + k, PuPriceOverride.IsKey(k, false, false)
                    && PuPriceOverride.IsKey(k, true, false) && PuPriceOverride.IsKey(k, true, true));
            }
            Expect("pu price unitcost", !PuPriceOverride.IsKey(unitCost, false, false)
                && PuPriceOverride.IsKey(unitCost, true, false) && PuPriceOverride.IsKey(unitCost, true, true));
            Expect("pu price money", !PuPriceOverride.IsKey(money, false, false)
                && !PuPriceOverride.IsKey(money, true, false) && PuPriceOverride.IsKey(money, true, true));
            Expect("pu price unknown", !PuPriceOverride.IsKey("iquantity", true, true)
                && !PuPriceOverride.IsKey("itaxunitprice", true, true));
            CheckMutex();
        }

        static void CheckMutex()
        {
            Dictionary<string, object> both = new Dictionary<string, object>();
            both["ioricost"] = 10;
            both["ioritaxcost"] = 11.3;
            bool threw = false;
            try
            {
                PuPriceOverride.Check(both, false);
            }
            catch (BridgeException ex)
            {
                threw = ex.Status == 400;
            }
            Expect("pu price mutex", threw);
        }

        static Dictionary<string, object> LoadFixture()
        {
            using (Stream stream = typeof(PuPriceOverrideSelfTest).Assembly.GetManifestResourceStream(Resource))
            {
                if (stream == null)
                {
                    throw new InvalidOperationException("缺少内嵌资源 " + Resource);
                }
                using (StreamReader reader = new StreamReader(stream, Encoding.UTF8))
                {
                    JavaScriptSerializer json = new JavaScriptSerializer();
                    Dictionary<string, object> map = json.DeserializeObject(reader.ReadToEnd()) as Dictionary<string, object>;
                    if (map == null)
                    {
                        throw new InvalidOperationException(Resource + " 不是对象");
                    }
                    return map;
                }
            }
        }

        static string[] TextArray(Dictionary<string, object> map, string key)
        {
            object raw;
            IList list = map.TryGetValue(key, out raw) ? raw as IList : null;
            if (list == null)
            {
                throw new InvalidOperationException(Resource + " 缺少数组 " + key);
            }
            string[] items = new string[list.Count];
            for (int i = 0; i < list.Count; i++)
            {
                items[i] = (list[i] as string ?? "").Trim().ToLowerInvariant();
            }
            return items;
        }

        static string TextValue(Dictionary<string, object> map, string key)
        {
            object raw;
            string text = map.TryGetValue(key, out raw) ? raw as string : null;
            if (string.IsNullOrEmpty(text))
            {
                throw new InvalidOperationException(Resource + " 缺少字符串 " + key);
            }
            return text.Trim().ToLowerInvariant();
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException("PuPriceOverrideSelfTest 失败: " + name);
            }
        }
    }
}
