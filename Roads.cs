// Часть мода: разметка на дорогах.
// Игра умеет рисовать разметку сама (шейдер дороги), но для обычных улиц «1 полоса туда + 1 обратно»
// осевая линия выключена пометкой в данных сетки (uv2.y = 1). Мы эту пометку снимаем — улицы получают
// осевую линию, как двухсторонняя дорога. Плюс по желанию включаем краевые линии в материале дороги.
using System;
using System.Collections;
using System.Reflection;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace GSSI.ChiefDispatch
{
    public static class Roads
    {
        public static ConfigEntry<bool> CenterLines, EdgeLines;
        static ManualLogSource Log;
        static FieldInfo _uv2, _emergencyF;
        static PropertyInfo _emergencyP;
        static bool _warned;
        static int _count;
        public static string Status = "ждёт загрузки карты";

        public static void Init(Harmony h, ConfigFile cfg, ManualLogSource log)
        {
            Log = log;
            CenterLines = cfg.Bind("Roads", "CenterLines", false, "Осевая линия на обычных двухсторонних улицах (нужна перезагрузка карты)");
            EdgeLines = cfg.Bind("Roads", "EdgeLines", false, "Краевые линии по бокам дорог");
            try
            {
                Type road = AccessTools.TypeByName("PeDePe.Map.MapRoad");
                MethodInfo build = road != null ? AccessTools.Method(road, "NEBFHINAGOM") : null;
                if (build == null) { Status = "строитель дорог не найден (игра обновилась?)"; Log.LogWarning("Дороги: " + Status); return; }
                const BindingFlags all = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
                _uv2 = build.ReturnType.GetField("AAAGNGIODFC", all);
                _emergencyF = road.GetField("HHLDFPJNDGB", all);
                _emergencyP = road.GetProperty("HHLDFPJNDGB", all);
                if (_uv2 == null) { Status = "данные сетки дороги не найдены"; Log.LogWarning("Дороги: " + Status); return; }
                h.Patch(build, null, new HarmonyMethod(typeof(Roads), "BuildPostfix"));
                Status = "подключено";
            }
            catch (Exception ex) { Log.LogError("Дороги: не удалось подключиться: " + ex); }
        }

        // ВНИМАНИЕ: может выполняться в фоновых потоках — никаких вызовов Unity и журнала внутри.
        public static void BuildPostfix(object __instance, object __result)
        {
            if (__result == null || CenterLines == null || !CenterLines.Value) return;
            try
            {
                bool emergency = false;
                if (_emergencyF != null) emergency = (bool)_emergencyF.GetValue(__instance);
                else if (_emergencyP != null) emergency = (bool)_emergencyP.GetValue(__instance, null);
                if (emergency) return;   // проезды только для спецмашин не трогаем
                IList list = _uv2.GetValue(__result) as IList;
                if (list == null) return;
                for (int i = 0; i < list.Count; i++)
                {
                    Vector4 v = (Vector4)list[i];
                    if (v.y != 0f) { v.y = 0f; list[i] = v; }
                }
                _count++;
            }
            catch { _warned = true; }
        }

        // раз в несколько секунд из главного потока: краевые линии в материале дороги + статус
        public static void Tick()
        {
            try
            {
                if (_count > 0) Status = "осевая линия включена, дорог обработано " + _count + (_warned ? " (были ошибки)" : "");
                Type net = AccessTools.TypeByName("PeDePe.Map.RoadNetwork");
                if (net == null) return;
                UnityEngine.Object obj = UnityEngine.Object.FindFirstObjectByType(net);
                if (obj == null) return;
                PropertyInfo p = net.GetProperty("RoadSurfaceMaterial", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                Material m = p != null ? p.GetValue(obj, null) as Material : null;
                if (m == null || !m.HasProperty("_EdgeLines")) return;
                float want = EdgeLines.Value ? 1f : -1f;
                if (want > 0f && m.GetFloat("_EdgeLines") != 1f) m.SetFloat("_EdgeLines", 1f);
            }
            catch { }
        }
    }
}
