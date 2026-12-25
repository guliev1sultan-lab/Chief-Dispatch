// Часть мода: русский язык.
// В игре есть спрятанный и недопереведённый русский. Мод его открывает, включает
// и дописывает недостающие строки из файла ru.tsv (рядом с модом, папка GSSI_ru).
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using UnityEngine.Localization;
using UnityEngine.Localization.Settings;
using UnityEngine.Localization.Tables;
using UnityEngine.ResourceManagement.AsyncOperations;

namespace GSSI.ChiefDispatch
{
    public static class RuLang
    {
        public static ConfigEntry<bool> Enabled;
        static ManualLogSource Log;
        static int _step;
        static Locale _ru, _en;
        static AsyncOperationHandle<IList<StringTable>> _hRu, _hEn;
        public static string Status = "ждёт загрузки игры";
        static string Dir { get { return Path.Combine(Paths.PluginPath, "GSSI_ru"); } }

        public static void Init(ConfigFile cfg, ManualLogSource log)
        {
            Log = log;
            Enabled = cfg.Bind("Language", "Russian", true, "Русский язык игры (перевод из GSSI_ru\\ru.tsv)");
        }

        // ---- список «планы разработчиков» приходит из интернета по-английски: подменяем по словарю features.tsv ----
        static Dictionary<string, string> _feat;
        static readonly HashSet<string> _featSeen = new HashSet<string>();

        public static void InitFeatures(HarmonyLib.Harmony h)
        {
            try
            {
                Type api = HarmonyLib.AccessTools.TypeByName("ApiClientGr");
                System.Reflection.MethodInfo m = api != null ? HarmonyLib.AccessTools.Method(api, "GetFeatureRequests") : null;
                if (m == null) { Log.LogWarning("Язык: не нашёл список планов разработчиков"); return; }
                h.Patch(m, null, new HarmonyLib.HarmonyMethod(typeof(RuLang), "FeaturesPostfix"));
            }
            catch (Exception ex) { Log.LogError("Язык (планы): " + ex); }
        }

        static void LoadFeat()
        {
            _feat = new Dictionary<string, string>();
            string f = Path.Combine(Dir, "features.tsv");
            if (!File.Exists(f)) return;
            foreach (string line in File.ReadAllLines(f, Encoding.UTF8))
            {
                string[] p = line.Split('\t');
                if (p.Length >= 2 && p[1].Length > 0) _feat[Unesc(p[0]).Trim()] = Unesc(p[1]);
            }
        }

        static string FeatText(string en, StringBuilder unknown)
        {
            if (string.IsNullOrEmpty(en)) return en;
            string ru;
            if (_feat.TryGetValue(en.Trim(), out ru)) return ru;
            if (_featSeen.Add(en)) unknown.Append(Esc(en.Trim())).Append('\n');
            return en;
        }

        public static void FeaturesPostfix(object __result)
        {
            if (Enabled == null || !Enabled.Value) return;
            try
            {
                System.Collections.IEnumerable list = __result as System.Collections.IEnumerable;
                if (list == null) return;
                lock (_featSeen)
                {
                    if (_feat == null) LoadFeat();
                    StringBuilder unknown = new StringBuilder();
                    foreach (object o in list)
                    {
                        if (o == null) continue;
                        System.Reflection.FieldInfo ft = o.GetType().GetField("title"), fd = o.GetType().GetField("description");
                        if (ft != null) ft.SetValue(o, FeatText(ft.GetValue(o) as string, unknown));
                        if (fd != null) fd.SetValue(o, FeatText(fd.GetValue(o) as string, unknown));
                    }
                    if (unknown.Length > 0)
                    {
                        Directory.CreateDirectory(Dir);
                        File.AppendAllText(Path.Combine(Dir, "features_dump.tsv"), unknown.ToString(), new UTF8Encoding(false));
                    }
                }
            }
            catch (Exception ex) { Log.LogError("Язык (планы): " + ex); }
        }

        static string Esc(string s)
        {
            if (s == null) return "";
            return s.Replace("\\", "\\\\").Replace("\t", "\\t").Replace("\r", "").Replace("\n", "\\n");
        }

        static string Unesc(string s)
        {
            StringBuilder b = new StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c == '\\' && i + 1 < s.Length)
                {
                    char n = s[++i];
                    if (n == 'n') b.Append('\n'); else if (n == 't') b.Append('\t'); else b.Append(n);
                }
                else b.Append(c);
            }
            return b.ToString();
        }

        // вызывается каждый кадр, пока не закончит
        public static void Tick()
        {
            if (_step >= 3) return;
            try
            {
                if (_step == 0)
                {
                    AsyncOperationHandle<LocalizationSettings> init = LocalizationSettings.InitializationOperation;
                    if (!init.IsDone) return;
                    foreach (Locale l in LocalizationSettings.AvailableLocales.Locales)
                    {
                        string code = l.Identifier.Code ?? "";
                        if (code.StartsWith("ru")) _ru = l;
                        if (code == "en" || (code.StartsWith("en") && _en == null)) _en = l;
                    }
                    if (_ru == null || _en == null) { Status = "русский язык в игре не найден"; Log.LogWarning("Язык: " + Status); _step = 3; return; }
                    _ru.LocaleName = "Русский";   // убрать пометку «invisible» — язык виден в настройках
                    if (Enabled.Value) LocalizationSettings.SelectedLocale = _ru;
                    _hRu = LocalizationSettings.StringDatabase.GetAllTables(_ru);
                    _hEn = LocalizationSettings.StringDatabase.GetAllTables(_en);
                    _step = 1;
                    return;
                }
                if (_step == 1)
                {
                    if (!_hRu.IsDone || !_hEn.IsDone) return;
                    _step = 2;
                    Apply(_hEn.Result, _hRu.Result);
                    _step = 3;
                }
            }
            catch (Exception ex) { Log.LogError("Язык: " + ex); Status = "ошибка (см. журнал)"; _step = 3; }
        }

        static void Apply(IList<StringTable> en, IList<StringTable> ru)
        {
            Dictionary<string, StringTable> ruBy = new Dictionary<string, StringTable>();
            foreach (StringTable t in ru) if (t != null) ruBy[t.TableCollectionName] = t;

            Directory.CreateDirectory(Dir);
            // 1) выгрузка всех строк (английский + что уже есть по-русски)
            int total = 0, have = 0;
            StringBuilder dump = new StringBuilder();
            foreach (StringTable t in en)
            {
                if (t == null) continue;
                StringTable r; ruBy.TryGetValue(t.TableCollectionName, out r);
                foreach (StringTableEntry e in t.Values)
                {
                    if (e == null || string.IsNullOrEmpty(e.Key)) continue;
                    string rv = null;
                    if (r != null) { StringTableEntry re = r.GetEntry(e.Key); if (re != null) rv = re.Value; }
                    total++;
                    if (!string.IsNullOrEmpty(rv)) have++;
                    dump.Append(Esc(t.TableCollectionName)).Append('\t').Append(Esc(e.Key)).Append('\t')
                        .Append(Esc(e.Value)).Append('\t').Append(Esc(rv)).Append('\n');
                }
            }
            File.WriteAllText(Path.Combine(Dir, "strings_dump.tsv"), dump.ToString(), new UTF8Encoding(false));

            // 2) дописать недостающее из ru.tsv: таблица \t ключ \t перевод
            int added = 0;
            string file = Path.Combine(Dir, "ru.tsv");
            if (File.Exists(file))
            {
                foreach (string line in File.ReadAllLines(file, Encoding.UTF8))
                {
                    if (line.Length == 0 || line[0] == '#') continue;
                    string[] p = line.Split('\t');
                    if (p.Length < 3 || p[2].Length == 0) continue;
                    StringTable r;
                    if (!ruBy.TryGetValue(Unesc(p[0]), out r) || r == null) continue;
                    string key = Unesc(p[1]), val = Unesc(p[2]);
                    StringTableEntry re = r.GetEntry(key);
                    if (re == null) { r.AddEntry(key, val); added++; }
                    else if (string.IsNullOrEmpty(re.Value)) { re.Value = val; added++; }
                }
            }
            Status = "строк в игре " + total + ", было по-русски " + have + ", дописано " + added;
            Log.LogInfo("Язык: " + Status);
            if (Enabled.Value) LocalizationSettings.SelectedLocale = _ru;
        }
    }
}
