// Часть мода: пешеходы на базе. Сотрудники на улице предпочитают тротуар, а проезд (двор) переходят по «зебре».
// Как: на сетку поиска пути для людей вешаем правило — узлы на улице/дворе, где НЕТ тротуара или зебры,
// получают штраф. Путь по тротуару и через зебру выходит «дешевле», и люди выбирают его.
// Это не запрет: если тротуара к цели нет, человек всё равно дойдёт напрямик.
using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using Pathfinding;
using Pathfinding.Graphs.Grid.Rules;
using Unity.Collections;
using UnityEngine;

namespace GSSI.ChiefDispatch
{
    public class WalkRule : GridGraphRule
    {
        public Base Owner;

        public override void Register(GridGraphRules rules)
        {
            rules.AddMainThreadPass(Pass.BeforeConnections, delegate(GridGraphRules.Context ctx)
            {
                try { Walkways.Apply(this, ctx); }
                catch (Exception ex) { Walkways.Fail(ex); }
            });
        }
    }

    public static class Walkways
    {
        public static ConfigEntry<bool> Enabled;
        static ConfigEntry<int> _penalty;
        static ManualLogSource Log;
        static bool _failedOnce;
        public static int Passes, Marked;
        static readonly HashSet<int> _done = new HashSet<int>();

        static bool Good(string id) { return id == "sidewalk" || id == "gr_road_zebra"; }

        public static void Init(Harmony h, ConfigFile cfg, ManualLogSource log)
        {
            Log = log;
            Enabled = cfg.Bind("Walkways", "PreferSidewalk", true, "Люди на базе ходят по тротуару и переходят проезд по зебре");
            _penalty = cfg.Bind("Walkways", "Penalty", 2500, "Штраф за шаг не по тротуару (больше — сильнее держатся тротуара)");
            try
            {
                MethodInfo wire = AccessTools.Method(typeof(BaseManager), "IPACIIPGKPO");
                if (wire != null) h.Patch(wire, null, new HarmonyMethod(typeof(Walkways), "BasePostfix"));
                else Log.LogWarning("Тротуары: не найдено создание базы — правило не подключено");
            }
            catch (Exception ex) { Log.LogError("Тротуары: не удалось подключиться: " + ex); }
        }

        public static void Fail(Exception ex)
        {
            if (_failedOnce) return;
            _failedOnce = true;
            Log.LogError("Тротуары: ошибка в правиле (дальше молчу): " + ex);
        }

        // база создана/загружена — вешаем правило на её сетку для людей
        public static void BasePostfix(Base __0)
        {
            try { Attach(__0); } catch (Exception ex) { Log.LogError("Тротуары: " + ex); }
        }

        static void Attach(Base b)
        {
            if (b == null || AstarPath.active == null) return;
            NavGraph[] graphs = AstarPath.active.data.graphs;
            int id = b.EmployeeGraphId;
            if (graphs == null || id < 0 || id >= graphs.Length) return;
            GridGraph g = graphs[id] as GridGraph;
            if (g == null) return;
            foreach (GridGraphRule r in g.rules.GetRules())
            {
                WalkRule old = r as WalkRule;
                if (old != null) { old.Owner = b; return; }
            }
            WalkRule rule = new WalkRule();
            rule.Owner = b;
            g.rules.AddRule(rule);
            _done.Add(b.Id);
            Log.LogInfo("Тротуары: правило подключено к базе " + b.Name);
        }

        // на случай, если база появилась раньше, чем мы подключились
        public static void Tick(GameManager gm)
        {
            try
            {
                if (gm == null || gm.baseManager == null) return;
                foreach (Base b in gm.baseManager.KHLFNIEJNPK)
                    if (b != null && !_done.Contains(b.Id)) { _done.Add(b.Id); Attach(b); }
            }
            catch { }
        }

        public static void Apply(WalkRule rule, GridGraphRules.Context ctx)
        {
            if (Enabled == null || !Enabled.Value) return;
            Base b = rule.Owner;
            if (b == null || b.BuildingManager == null || b.BuildingManager.PPFCMANFJFO.Count == 0) return;
            GridStructure gs = b.BuildingManager.PPFCMANFJFO[0];
            NativeArray<bool> walkable = ctx.data.nodes.walkable;
            NativeArray<Vector3> positions = ctx.data.nodes.positions;
            NativeArray<uint> penalties = ctx.data.nodes.penalties;
            uint add = (uint)Mathf.Clamp(_penalty.Value, 0, 20000);
            Dictionary<Vector2Int, bool> cache = new Dictionary<Vector2Int, bool>();   // клетка → штрафовать?
            int marked = 0;
            for (int i = 0; i < walkable.Length; i++)
            {
                if (!walkable[i]) continue;
                Vector2Int cp = gs.FAJLIAMLLLA(gs.OPFOFHFIIME(positions[i]));
                bool bad;
                if (!cache.TryGetValue(cp, out bad))
                {
                    bad = false;
                    if (gs.DNJPLDHPFGM(cp))
                    {
                        Cell cell = gs.DAKDAADDNKF(cp);
                        if (cell != null)
                        {
                            bool outdoor = !cell.AGHBPPDACJI();
                            if (!outdoor && cell.Room != null)
                            {
                                RoomSO so = cell.Room.AJCMHNIDCMM as RoomSO;
                                outdoor = so != null && so.roomType == RoomType.Yard;
                            }
                            if (outdoor)
                            {
                                string id = cell.KGAKKGGPEKF() && cell.Prop != null && cell.Prop.AJCMHNIDCMM != null ? cell.Prop.AJCMHNIDCMM.id : null;
                                bad = !Good(id);
                            }
                        }
                    }
                    cache[cp] = bad;
                }
                if (bad) { penalties[i] += add; marked++; }
            }
            Passes++; Marked = marked;
        }
    }
}
