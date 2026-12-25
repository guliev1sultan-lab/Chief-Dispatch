// Часть мода: новый сотрудник — «Медик медпункта».
// Это настоящий сотрудник игры (наследник фельдшера): появляется среди кандидатов в обычном меню найма,
// получает зарплату, ест, спит, устаёт — всё по правилам игры. Отличия: не садится в машины скорой,
// а дежурит в «Медпункте» своей базы. Пациентов в медпункт принимают, только если есть медик на смене.
using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Logging;
using HarmonyLib;

namespace GSSI.ChiefDispatch
{
    public class InfirmaryMedic : EmergencyDispatcher
    {
        static string Title { get { return RuLang.Enabled == null || RuLang.Enabled.Value ? "Медик медпункта" : "Infirmary medic"; } }

        public override string JPBLHKIGMIC() { return Title; }
        public override string LHDIENMOKED() { return Title; }

        // где проводит время на смене: в медпункте (если он построен), иначе в комнате отдыха
        public override List<RoomType> IBIPKDEOEEN()
        {
            try
            {
                HPFDIIFDBJC bm = HPFDIIFDBJC;
                Access.Forget();
                if (bm != null)
                    foreach (string id in Props.BedIds)
                        foreach (ILIGCIOCJOC p in bm.BCJJPNMIMGL(BaseRooms.InfirmaryType, id, false))
                            if (p != null) return new List<RoomType> { BaseRooms.InfirmaryType };
            }
            catch { }
            return new List<RoomType> { RoomType.Breakroom };
        }
    }

    // Охранник изолятора: наследник полицейского, в патрульные машины не садится, дежурит в «Изоляторе».
    public class CellGuard : EmergencyDispatcher
    {
        static string Title { get { return RuLang.Enabled == null || RuLang.Enabled.Value ? "Охранник изолятора" : "Cell guard"; } }

        public override string JPBLHKIGMIC() { return Title; }
        public override string LHDIENMOKED() { return Title; }

        public override List<RoomType> IBIPKDEOEEN()
        {
            try
            {
                HPFDIIFDBJC bm = HPFDIIFDBJC;
                Access.Forget();
                if (bm != null)
                    foreach (string id in Props.BedIds)
                        foreach (ILIGCIOCJOC p in bm.BCJJPNMIMGL(BaseRooms.CellsType, id, false))
                            if (p != null) return new List<RoomType> { BaseRooms.CellsType };
            }
            catch { }
            return new List<RoomType> { RoomType.Breakroom };
        }
    }

    public static class Staff
    {
        static ManualLogSource Log;
        static MethodInfo _applicants, _create;
        static PropertyInfo _behaviour;
        const int ApplicantCount = 4;

        public static void Init(Harmony h, ManualLogSource log)
        {
            Log = log;
            try
            {
                Type em = typeof(EmployeeManager);
                _applicants = AccessTools.Method(em, "NIFFLHLICIL", new[] { typeof(Type), typeof(int) });
                _create = AccessTools.Method(em, "MAOLIIIPHOG", new[] { typeof(Type) });
                _behaviour = AccessTools.Property(typeof(Employee), "GNLJFMMNOJA");
                // загрузка сохранения: игра ищет класс сотрудника по имени — наш она сама не найдёт
                foreach (string n in new[] { "MAOLIIIPHOG", "KKKJLKLEFCA" })
                {
                    MethodInfo m = AccessTools.Method(em, n, new[] { typeof(string) });
                    if (m != null) h.Patch(m, new HarmonyMethod(typeof(Staff), "ResolvePrefix"));
                }
                // кандидаты в меню найма
                MethodInfo gen = AccessTools.Method(em, "GenerateApplicants");
                if (gen != null && _applicants != null) h.Patch(gen, null, new HarmonyMethod(typeof(Staff), "ApplicantsPostfix"));
                else Log.LogWarning("Персонал: кандидаты-медики не подключены");
                // в экипажи скорой наших медиков не брать
                MethodInfo crew = AccessTools.Method(em, "FENHEHJKJDH");
                if (crew != null) h.Patch(crew, null, new HarmonyMethod(typeof(Staff), "CrewPostfix"));
            }
            catch (Exception ex) { Log.LogError("Персонал: не удалось подключиться: " + ex); }
        }

        public static bool ResolvePrefix(EmployeeManager __instance, string __0, ref Employee __result)
        {
            if ((__0 != "InfirmaryMedic" && __0 != "CellGuard") || _create == null) return true;
            try { __result = (Employee)_create.Invoke(__instance, new object[] { __0 == "CellGuard" ? typeof(CellGuard) : typeof(InfirmaryMedic) }); return false; }
            catch (Exception ex) { Log.LogError("Персонал (загрузка): " + ex); return true; }
        }

        public static void ApplicantsPostfix(EmployeeManager __instance)
        {
            try
            {
                bool rescue = false, police = false;   // доступны, когда открыт их отдел (в кандидатах есть фельдшеры / полицейские)
                foreach (Employee e in __instance.DJKOBHLMNNC)
                {
                    if (e == null) continue;
                    if (e.GetType() == typeof(Paramedic)) rescue = true;
                    if (e.GetType() == typeof(PoliceOfficer)) police = true;
                }
                if (rescue) _applicants.Invoke(__instance, new object[] { typeof(InfirmaryMedic), ApplicantCount });
                else __instance.DJKOBHLMNNC.RemoveAll(e => e is InfirmaryMedic);
                if (police) _applicants.Invoke(__instance, new object[] { typeof(CellGuard), ApplicantCount });
                else __instance.DJKOBHLMNNC.RemoveAll(e => e is CellGuard);
            }
            catch (Exception ex) { Log.LogError("Персонал (кандидаты): " + ex); }
        }

        // настоящий диспетчер (не наш медик/охранник — они тоже наследники диспетчера, чтобы сидеть за столом)
        public static bool IsDispatcher(Employee e) { return e is EmergencyDispatcher && !(e is InfirmaryMedic) && !(e is CellGuard); }

        public static void CrewPostfix(List<Employee> __result)
        {
            if (__result != null) __result.RemoveAll(e => e is InfirmaryMedic || e is CellGuard);
        }

        // сколько медиков медпункта на базе: всего и на смене (не спят)
        public static void Medics(GameManager gm, int baseId, out int total, out int onDuty) { Count(gm, baseId, false, out total, out onDuty); }
        public static void Guards(GameManager gm, int baseId, out int total, out int onDuty) { Count(gm, baseId, true, out total, out onDuty); }

        static void Count(GameManager gm, int baseId, bool guards, out int total, out int onDuty)
        {
            total = 0; onDuty = 0;
            try
            {
                foreach (Employee e in gm.employeeManager.JDDNGECDDBE)
                {
                    if (!(guards ? e is CellGuard : e is InfirmaryMedic) || e.BMLCHKHOLLC) continue;
                    if (baseId >= 0 && e.LFEOKJBJDJN != baseId) continue;
                    total++;
                    object b = _behaviour != null ? _behaviour.GetValue(e, null) : null;
                    if (b == null || b.GetType().Name != "SleepBehaviour") onDuty++;
                }
            }
            catch { }
        }
    }
}
