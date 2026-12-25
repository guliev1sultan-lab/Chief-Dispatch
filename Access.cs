// Часть мода: зоны доступа. Мебелью в «чужих» комнатах сотрудники не пользуются:
//   Медпункт — только медики (фельдшер, врач скорой);
//   Изолятор — только полиция и спецназ;
//   Офис — только офисные (диспетчер, руководитель операции).
// Как работает: когда сотрудник ищет предмет (стул, диван, стол…), игра спрашивает список у здания.
// Мы запоминаем, кто спрашивает, и убираем из списка предметы в комнатах, куда ему нельзя.
using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace GSSI.ChiefDispatch
{
    public static class Access
    {
        public static ConfigEntry<bool> Enabled;
        static ManualLogSource Log;
        static Employee _who;
        static int _whoFrame = -1;
        static bool _inside;

        public static void Init(Harmony h, ConfigFile cfg, ManualLogSource log)
        {
            Log = log;
            Enabled = cfg.Bind("Access", "Zones", true, "Зоны доступа: медпункт — медикам, изолятор — полиции, офис — офисным");
            try
            {
                MethodInfo who = AccessTools.PropertyGetter(typeof(Employee), "HPFDIIFDBJC");
                h.Patch(who, null, new HarmonyMethod(typeof(Access), "WhoPostfix"));
                Type bm = typeof(HPFDIIFDBJC);
                MethodInfo byList = AccessTools.Method(bm, "BCJJPNMIMGL", new[] { typeof(List<string>), typeof(bool) });
                MethodInfo byId = AccessTools.Method(bm, "BCJJPNMIMGL", new[] { typeof(string), typeof(bool) });
                if (byList != null) h.Patch(byList, null, new HarmonyMethod(typeof(Access), "ListPostfix"));
                if (byId != null) h.Patch(byId, null, new HarmonyMethod(typeof(Access), "IdPostfix"));
                if (byList == null && byId == null) Log.LogWarning("Доступ: не найден поиск предметов — зоны не работают");
            }
            catch (Exception ex) { Log.LogError("Доступ: не удалось подключиться: " + ex); }
        }

        public static void WhoPostfix(Employee __instance)
        {
            _who = __instance; _whoFrame = Time.frameCount;
        }

        // мод сам ищет предметы — это не сотрудник
        public static void Forget() { _who = null; }

        static bool Allowed(Employee e, JobType job, int zone)
        {
            if (e is InfirmaryMedic) return zone == 0;   // медик медпункта — только медпункт (в офис за чужой стол не идёт)
            if (e is CellGuard) return zone == 1;        // охранник — только изолятор
            switch (zone)
            {
                case 0: return job == JobType.Paramedic || job == JobType.EmergencyDoctor;                 // медпункт
                case 1: return job == JobType.PoliceOfficer || job == JobType.Swat;                        // изолятор
                default: return job == JobType.EmergencyDispatcher || job == JobType.IncidentCommander;    // офис
            }
        }

        static IEnumerable<ILIGCIOCJOC> Filter(HPFDIIFDBJC bm, IEnumerable<ILIGCIOCJOC> result, IEnumerable<string> ids)
        {
            Employee e = _who;
            bool fresh = e != null && _whoFrame == Time.frameCount;
            _who = null;
            if (!fresh || _inside || Enabled == null || !Enabled.Value || result == null || ids == null) return result;
            _inside = true;
            try
            {
                JobType job = e.LLHGHHFILDM();
                RoomType[] zones = { BaseRooms.InfirmaryType, BaseRooms.CellsType, RoomType.Office };
                HashSet<ILIGCIOCJOC> closed = null;
                for (int z = 0; z < zones.Length; z++)
                {
                    bool allowed = Allowed(e, job, z);
                    foreach (string id in ids)
                    {
                        // туалет, раковина, душ и койки в медпункте и изоляторе — для пациентов и задержанных,
                        // сотрудникам (любым) туда нельзя: камера может быть закрыта решёткой, и человек застрянет
                        bool fixture = z < 2 && (id == "toilet" || id == "sink" || id == "shower" || id == "bed" || id == "gr_medbed" || id == "gr_bunk");
                        if (allowed && !fixture) continue;
                        foreach (ILIGCIOCJOC p in bm.BCJJPNMIMGL(zones[z], id, false))
                        {
                            if (closed == null) closed = new HashSet<ILIGCIOCJOC>();
                            closed.Add(p);
                        }
                    }
                }
                RoomType own = e is InfirmaryMedic ? BaseRooms.InfirmaryType : (e is CellGuard ? BaseRooms.CellsType : RoomType.Null);
                if (own != RoomType.Null)
                {
                    HashSet<ILIGCIOCJOC> mine = new HashSet<ILIGCIOCJOC>();
                    bool desk = false;
                    foreach (string id in ids)
                    {
                        if (id != "workingtable") continue;
                        desk = true;
                        foreach (ILIGCIOCJOC p in bm.BCJJPNMIMGL(own, id, false)) mine.Add(p);
                    }
                    if (desk)
                    {
                        List<ILIGCIOCJOC> only = new List<ILIGCIOCJOC>();
                        foreach (ILIGCIOCJOC p in result) if (mine.Contains(p)) only.Add(p);
                        return only;
                    }
                }
                if (closed == null) return result;
                List<ILIGCIOCJOC> open = new List<ILIGCIOCJOC>();
                foreach (ILIGCIOCJOC p in result) if (!closed.Contains(p)) open.Add(p);
                return open;
            }
            catch (Exception ex) { Log.LogError("Доступ: " + ex); return result; }
            finally { _inside = false; }
        }

        public static void ListPostfix(HPFDIIFDBJC __instance, List<string> __0, ref IEnumerable<ILIGCIOCJOC> __result)
        {
            __result = Filter(__instance, __result, __0);
        }

        public static void IdPostfix(HPFDIIFDBJC __instance, string __0, ref IEnumerable<ILIGCIOCJOC> __result)
        {
            __result = Filter(__instance, __result, __0 != null ? new[] { __0 } : null);
        }
    }
}
