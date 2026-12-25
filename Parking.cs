// Часть мода: исправление закреплённых парковочных мест.
// Ошибки игры: (1) при «перестановке» машины игра ставит её на случайное место, не глядя на закреплённое;
// (2) если машина встала не туда, обратно на своё место она сама уже не переезжает;
// (3) повторный клик по своему месту молча снимает закрепление.
using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace GSSI.ChiefDispatch
{
    public static class Parking
    {
        public static ConfigEntry<bool> Enabled;
        static ManualLogSource Log;
        static MethodInfo _exitAssign;
        static readonly Dictionary<int, float> _lastMove = new Dictionary<int, float>();
        static float _next;
        public static int Fixed;

        public static void Init(Harmony h, ConfigFile cfg, ManualLogSource log)
        {
            Log = log;
            Enabled = cfg.Bind("Parking", "KeepAssigned", true, "Машины держатся своего закреплённого парковочного места");
            try
            {
                MethodInfo spawn = AccessTools.Method(typeof(Vehicle), "SpawnToEmptyParkingSpace");
                if (spawn != null) h.Patch(spawn, new HarmonyMethod(typeof(Parking), "SpawnPrefix"));
                MethodInfo assign = AccessTools.Method(typeof(GameManager), "AssignParkingSpaceToCurrentVehicle");
                _exitAssign = AccessTools.Method(typeof(GameManager), "ExitParkingSpaceAssignment");
                if (assign != null) h.Patch(assign, new HarmonyMethod(typeof(Parking), "AssignPrefix"));
            }
            catch (Exception ex) { Log.LogError("Парковка: не удалось подключиться: " + ex); }
        }

        // своё место свободно и существует?
        static ILIGCIOCJOC OwnFreeSpace(Vehicle v)
        {
            if (v == null || v.AssignedParkingSpace == null) return null;
            ILIGCIOCJOC s = v.AssignedParkingSpace.ILIGCIOCJOC;
            if (s == null || !s.ECJJDGKKKMH) return null;
            if (!s.CIBLDILDEHB(v.Id, true)) return null;          // занято/зарезервировано другим
            if (v.GetOtherVehicleParkedOn(s) != null) return null; // на нём стоит другая машина
            return s;
        }

        // (1) игра хочет поставить машину «куда-нибудь» — ставим на её закреплённое место, если оно свободно
        public static bool SpawnPrefix(Vehicle __instance, string __0)
        {
            if (Enabled == null || !Enabled.Value) return true;
            try
            {
                ILIGCIOCJOC s = OwnFreeSpace(__instance);
                if (s == null) return true;
                __instance.SpawnToParkingSpace(s, __0 ?? "GSSI");
                Fixed++;
                return false;
            }
            catch (Exception ex) { Log.LogError("Парковка (перестановка): " + ex); return true; }
        }

        // (3) повторный клик по своему месту больше не снимает закрепление — просто выходим из режима выбора
        public static bool AssignPrefix(GameManager __instance, object __0)
        {
            if (Enabled == null || !Enabled.Value) return true;
            try
            {
                Vehicle v = __instance.vehicleManager != null ? __instance.vehicleManager.GEBCMHNKMKM : null;
                if (v == null || v.AssignedParkingSpace == null || __0 == null) return true;
                if (!ReferenceEquals(v.AssignedParkingSpace.ILIGCIOCJOC, __0)) return true;
                if (_exitAssign != null) _exitAssign.Invoke(__instance, null);
                return false;
            }
            catch (Exception ex) { Log.LogError("Парковка (выбор места): " + ex); return true; }
        }

        // (2) раз в ~10 секунд: машина стоит на базе не на своём месте, а своё свободно — переезжает на него
        public static void Tick(GameManager gm)
        {
            if (Enabled == null || !Enabled.Value || gm == null || gm.vehicleManager == null) return;
            if (Time.unscaledTime < _next) return;
            _next = Time.unscaledTime + 10f;
            try
            {
                foreach (Vehicle v in gm.vehicleManager.MPODMJNHBOH)
                {
                    if (v == null || v.AssignedParkingSpace == null || !v.Supplied) continue;
                    DefaultVehicleBehaviour b = v.CurrentBehaviour as DefaultVehicleBehaviour;
                    if (b == null) continue;
                    if (v.EmployeeIdsInside.Count > 0 || v.AssignedMission != null || v.PassengersInside > 0) continue;
                    ILIGCIOCJOC s = OwnFreeSpace(v);
                    if (s == null || v.IsParkedOnParkingSpace(s)) continue;
                    float last;
                    if (_lastMove.TryGetValue(v.Id, out last) && Time.unscaledTime - last < 90f) continue;   // не дёргать по кругу
                    _lastMove[v.Id] = Time.unscaledTime;
                    b.NABLKCGOKKN();
                    Fixed++;
                    Log.LogInfo("Парковка: " + v.VehicleName + " возвращается на своё закреплённое место");
                }
            }
            catch (Exception ex) { Log.LogError("Парковка: " + ex); }
        }
    }
}
