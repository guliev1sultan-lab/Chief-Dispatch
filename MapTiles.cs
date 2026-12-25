// Часть мода: несколько клеток карты сразу.
// 1) Новая игра: можно выбрать до MaxTiles соседних клеток — все загрузятся при старте.
// 2) В игре: окно расширения карты тоже даёт выбрать несколько клеток; кнопка в окне «Главные»
//    открывает его бесплатно (без исследования).
using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace GSSI.ChiefDispatch
{
    public static class MapTiles
    {
        public static ConfigEntry<bool> Multi;
        public static ConfigEntry<int> MaxTiles;
        static ManualLogSource Log;

        static PropertyInfo _pMulti, _pSel;
        static FieldInfo _fLast, _fTileCoords, _fFormPicker, _fFormMap;
        static object _picker;                    // последний экран выбора клеток
        static HashSet<Vector2Int> _pending;       // клетки для новой игры
        static readonly Dictionary<Vector2Int, object> _tileData = new Dictionary<Vector2Int, object>();
        public static bool Ready;

        const BindingFlags All = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        public static void Init(Harmony h, ConfigFile cfg, ManualLogSource log)
        {
            Log = log;
            Multi = cfg.Bind("Map", "MultiTiles", true, "Выбирать несколько клеток карты сразу (новая игра и расширение)");
            MaxTiles = cfg.Bind("Map", "MaxTiles", 5, "Сколько клеток можно выбрать за раз");
            try
            {
                Type picker = typeof(PJCDBILMBCH);
                _pMulti = picker.GetProperty("HBCFHMHDCJJ", All);
                _pSel = picker.GetProperty("KLALOFELIDF", All);
                _fLast = picker.GetField("FGODHAPDANE", All);
                Type tileType = picker.GetNestedType("TileData", All);
                _fTileCoords = tileType != null ? tileType.GetField("tileCoordinates", All) : null;
                _fFormPicker = typeof(MapExpansionForm).GetField("CNPNJGCDHDK", All);
                _fFormMap = typeof(MapExpansionForm).GetField("EDPNMABOGND", All);
                if (_pMulti == null || _pSel == null || _fLast == null || _fTileCoords == null || _fFormPicker == null || _fFormMap == null)
                { Log.LogWarning("Карта: не нашёл нужные поля — возможно, игра обновилась. Выбор клеток выключен."); return; }

                MethodInfo click = AccessTools.Method(picker, "POPENMPFHBK");
                MethodInfo load = AccessTools.Method(typeof(MapManager), "HMKIPPLFFON");
                MethodInfo start = AccessTools.Method(typeof(GameManager), "StartNewGame");
                h.Patch(click, new HarmonyMethod(typeof(MapTiles), "ClickPrefix"), new HarmonyMethod(typeof(MapTiles), "ClickPostfix"));
                h.Patch(start, new HarmonyMethod(typeof(MapTiles), "StartPrefix"));
                h.Patch(load, new HarmonyMethod(typeof(MapTiles), "LoadPrefix"));
                foreach (string n in new[] { "EEJIJOFHMML", "GMAPDEBPBOP" })
                {
                    MethodInfo m = AccessTools.Method(typeof(MapExpansionForm), n);
                    if (m != null) h.Patch(m, new HarmonyMethod(typeof(MapTiles), "ConfirmPrefix"));
                }
                Ready = true;
                Log.LogInfo("Карта: выбор нескольких клеток подключён");
            }
            catch (Exception ex) { Log.LogError("Карта: не удалось подключиться: " + ex); }
        }

        static HashSet<Vector2Int> Sel(object picker) { return (HashSet<Vector2Int>)_pSel.GetValue(picker, null); }

        static HashSet<Vector2Int> Unlocked()
        {
            GameManager gm = GameManager.GBCGDHAAJPB;
            if (gm == null || gm.mapManager == null || gm.mapManager.unlockdTiles == null) return new HashSet<Vector2Int>();
            return gm.mapManager.unlockdTiles;
        }

        static bool Touches(Vector2Int c, HashSet<Vector2Int> set)
        {
            return set.Contains(new Vector2Int(c.x + 1, c.y)) || set.Contains(new Vector2Int(c.x - 1, c.y))
                || set.Contains(new Vector2Int(c.x, c.y + 1)) || set.Contains(new Vector2Int(c.x, c.y - 1));
        }

        // перед кликом по клетке: включить множественный выбор и проверить правила
        public static bool ClickPrefix(object __instance, object[] __args)
        {
            if (!Multi.Value || !Ready) return true;
            try
            {
                _picker = __instance;
                _pMulti.SetValue(__instance, true, null);
                Vector2Int c = (Vector2Int)_fTileCoords.GetValue(__args[0]);
                HashSet<Vector2Int> sel = Sel(__instance);
                if (sel.Contains(c)) return true;                 // снять выбор можно всегда
                if (sel.Count >= Mathf.Max(1, MaxTiles.Value)) return false;
                HashSet<Vector2Int> un = Unlocked();
                if (sel.Count + un.Count > 0 && !Touches(c, sel) && !Touches(c, un)) return false; // только соседние
                _tileData[c] = __args[0];
            }
            catch (Exception ex) { Log.LogError("Карта (клик): " + ex); }
            return true;
        }

        // после клика: если клетку сняли — «последней» сделать одну из оставшихся
        public static void ClickPostfix(object __instance, object[] __args)
        {
            if (!Multi.Value || !Ready) return;
            try
            {
                Vector2Int c = (Vector2Int)_fTileCoords.GetValue(__args[0]);
                HashSet<Vector2Int> sel = Sel(__instance);
                if (sel.Contains(c)) return;
                foreach (Vector2Int k in sel)
                {
                    object td;
                    if (_tileData.TryGetValue(k, out td)) { _fLast.SetValue(__instance, td); break; }
                }
            }
            catch (Exception ex) { Log.LogError("Карта (после клика): " + ex); }
        }

        // старт новой игры: запомнить выбранные клетки
        public static void StartPrefix()
        {
            _pending = null;
            if (!Multi.Value || !Ready || _picker == null) return;
            try
            {
                HashSet<Vector2Int> sel = Sel(_picker);
                if (sel != null && sel.Count > 1)
                {
                    _pending = new HashSet<Vector2Int>(sel);
                    Log.LogInfo("Карта: новая игра на " + _pending.Count + " клетках");
                }
            }
            catch (Exception ex) { Log.LogError("Карта (старт): " + ex); }
            _picker = null;
        }

        // загрузка карты: подставить клетки новой игры
        public static void LoadPrefix(MapManager __instance)
        {
            if (_pending == null) return;
            __instance.unlockdTiles = new HashSet<Vector2Int>(_pending);
            _pending = null;
        }

        // подтверждение расширения карты: загрузить все выбранные клетки сразу
        public static bool ConfirmPrefix(MapExpansionForm __instance)
        {
            if (!Multi.Value || !Ready) return true;
            try
            {
                object picker = _fFormPicker.GetValue(__instance);
                MapManager mm = (MapManager)_fFormMap.GetValue(__instance);
                if (picker == null || mm == null) return true;
                HashSet<Vector2Int> sel = Sel(picker);
                List<Vector2Int> list = new List<Vector2Int>();
                foreach (Vector2Int c in sel) if (!mm.unlockdTiles.Contains(c)) list.Add(c);
                if (list.Count == 0) return true;
                Action done = __instance.onMapExpansionConfirmed;
                __instance.onMapExpansionConfirmed = null;
                __instance.Hide();
                if (done != null) done();
                mm.IncreaseMapSize(list);
                sel.Clear();
                Log.LogInfo("Карта: добавлено клеток " + list.Count);
                return false;
            }
            catch (Exception ex) { Log.LogError("Карта (расширение): " + ex); return true; }
        }

        // открыть окно расширения карты без исследования
        public static void OpenFreeExpansion()
        {
            MapExpansionForm f = (MapExpansionForm)GlobalUIController.GetForm(typeof(MapExpansionForm));
            if (f == null) return;
            f.onMapExpansionConfirmed = null;
            f.Show(null, null);
        }

        public static int TileCount() { return Unlocked().Count; }
    }
}
