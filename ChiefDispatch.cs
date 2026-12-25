// Мод «Главный по отделу» для Global Rescue (BepInEx 5).
// Главный = нанятый диспетчер, которому назначен отдел (медики / пожарные / полиция).
// Пока он сидит за рабочим столом, он сам отправляет свободные машины своего отдела:
// сначала на срочные вызовы, на несрочные — только если остаётся запас свободных машин.
using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace GSSI.ChiefDispatch
{
    [BepInPlugin("gssi.globalrescue.chiefdispatch", "Chief Dispatch", "1.29.1")]
    public class ChiefDispatchPlugin : BaseUnityPlugin
    {
        // 0 = нет, 1 = медики, 2 = пожарные, 3 = полиция
        static readonly string[] DeptNames = { "—", "Медики", "Пожарные", "Полиция", "Операции", "Спецназ" };

        ConfigEntry<string> _chiefs;     // "id:отдел;id:отдел"
        ConfigEntry<bool> _needDesk;     // главный работает только за столом
        float _nextReport;
        ConfigEntry<float> _interval;    // секунд между проверками
        ConfigEntry<bool> _enabled;
        ConfigEntry<bool> _smart;        // умный экипаж
        ConfigEntry<bool> _autoDecide;   // сам выбирает вариант решения

        readonly HashSet<int> _autoVehicles = new HashSet<int>(); // машины, отправленные главным
        readonly Dictionary<int, IngameMission> _autoMission = new Dictionary<int, IngameMission>(); // на какой вызов главный их отправил
        readonly Dictionary<int, int> _idle = new Dictionary<int, int>();
        readonly Dictionary<IngameMission, float> _waitingSince = new Dictionary<IngameMission, float>();

        readonly Dictionary<int, int> _chiefByEmployee = new Dictionary<int, int>();
        readonly List<string> _log = new List<string>();
        float _nextTick;
        bool _showWindow;
        Rect _window = new Rect(60, 90, 500, 10);
        Vector2 _scroll;

        // доступ к запутанным (obfuscated) полям через отражение
        static PropertyInfo _empId, _empName, _empBehaviour, _gmState;
        static FieldInfo _empNameF, _empBehaviourF;

        void Awake()
        {
            _chiefs = Config.Bind("General", "Chiefs", "", "Назначенные главные: id сотрудника:отдел (1 медики, 2 пожарные, 3 полиция)");
            _needDesk = Config.Bind("General", "ChiefOnlyAtDesk", false, "true = главный отправляет машины только пока сидит за столом; false = всё время, пока нанят");
            _interval = Config.Bind("General", "CheckSeconds", 2f, "Как часто главный проверяет вызовы (секунды)");
            _enabled = Config.Bind("General", "Enabled", true, "Включить мод");
            _smart = Config.Bind("General", "SmartCrews", true, "Медики и полиция, отправленные главным, сами берут задачи, везут в больницу/тюрьму и возвращаются");
            _autoDecide = Config.Bind("General", "AutoDecide", true, "Если игра ждёт выбора варианта (как поступить), экипаж через несколько секунд выбирает сам");
            LoadChiefs();

            Type et = typeof(Employee);
            const BindingFlags all = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            _empId = et.GetProperty("OBHPAKBCHKN", all);
            _empName = et.GetProperty("PHPHOKDIPEP", all);
            _empNameF = et.GetField("PHPHOKDIPEP", all);
            _empBehaviour = et.GetProperty("GNLJFMMNOJA", all);
            _empBehaviourF = et.GetField("GNLJFMMNOJA", all);
            _gmState = typeof(GameManager).GetProperty("IGAHALOELMA", all);
            if (_empId == null || (_empBehaviour == null && _empBehaviourF == null))
                Logger.LogWarning("Не нашёл поля сотрудника — возможно, игра обновилась. Мод не сможет работать.");
            RuLang.Init(Config, Logger);
            Harmony harmony = new Harmony("gssi.globalrescue.chiefdispatch");
            MapTiles.Init(harmony, Config, Logger);
            Props.Init(harmony, Logger);
            BaseRooms.Init(harmony, Logger);
            Wards.Init(harmony, Config, Logger, Note);
            Rounds.Init(harmony, Config, Logger, Note);
            Remote.Init(Logger);
            Access.Init(harmony, Config, Logger);
            Staff.Init(harmony, Logger);
            Parking.Init(harmony, Config, Logger);
            Logger.LogInfo("Chief Dispatch загружен. Окно: F8 или кнопка «Главные».");
        }

        // ---------- хранение назначений ----------
        void LoadChiefs()
        {
            _chiefByEmployee.Clear();
            foreach (string part in (_chiefs.Value ?? "").Split(';'))
            {
                string[] kv = part.Split(':');
                int id, dept;
                if (kv.Length == 2 && int.TryParse(kv[0], out id) && int.TryParse(kv[1], out dept) && dept > 0 && dept <= 5)
                    _chiefByEmployee[id] = dept;
            }
        }

        void SaveChiefs()
        {
            List<string> parts = new List<string>();
            foreach (KeyValuePair<int, int> kv in _chiefByEmployee) parts.Add(kv.Key + ":" + kv.Value);
            _chiefs.Value = string.Join(";", parts.ToArray());
            Config.Save();
        }

        // ---------- помощники ----------
        static int EmpId(Employee e) { return _empId != null ? (int)_empId.GetValue(e, null) : -1; }

        static string EmpName(Employee e)
        {
            object v = _empName != null ? _empName.GetValue(e, null) : (_empNameF != null ? _empNameF.GetValue(e) : null);
            return v != null ? v.ToString() : ("#" + EmpId(e));
        }

        static object EmpBehaviour(Employee e)
        {
            if (_empBehaviour != null) return _empBehaviour.GetValue(e, null);
            if (_empBehaviourF != null) return _empBehaviourF.GetValue(e);
            return null;
        }

        static bool OnDuty(Employee e) { return EmpBehaviour(e) is CallHandlingBehaviour; }

        static bool InShift(GameManager gm)
        {
            if (_gmState == null) return true;
            object s = _gmState.GetValue(gm, null);
            return s != null && s.ToString() == "Shift";
        }

        static int DeptOfVehicle(Vehicle v)
        {
            if (v == null || v.VehicleSo == null) return 0;
            switch (v.VehicleSo.departmentCategory)
            {
                case DepartmentCategory.Rescue: return 1;
                case DepartmentCategory.FireDepartment: return 2;
                case DepartmentCategory.Police:
                case DepartmentCategory.Swat: return 5;
            }
            if (v.VehicleSo.jobType == JobType.IncidentCommander) return 4;
            return 0;
        }

        // null = машина свободна; иначе — почему занята
        static string BusyReason(Vehicle v, EmployeeManager em)
        {
            if (v == null || v.VehicleSo == null) return "нет данных";
            if (v.AssignedMission != null) return "на вызове";
            if (v.PassengersInside > 0) return "везёт людей";
            if (v.MapDestination != null) return "едет по карте";
            if (!string.IsNullOrEmpty(v.PatrolId)) return "патруль";
            if (!string.IsNullOrEmpty(v.RoadClosureId)) return "перекрытие";
            if (v.SendToHospital) return "в больницу";
            if (v.SendToPrison) return "в тюрьму";
            if (v.NeedsBreak) return "экипажу нужен отдых";
            if (v.ShouldRefuel) return "ждёт заправку";   // иначе машины не успевают заправляться
            if (v.FuelPercent < 10f) return "нет топлива";
            if (!(v.CurrentBehaviour is DefaultVehicleBehaviour))
                return v.CurrentBehaviour != null ? v.CurrentBehaviour.GetType().Name : "нет поведения";
            if (!em.CanCrewVehicle(v)) return "нет свободного экипажа";
            return null;
        }

        static bool IsFree(Vehicle v, EmployeeManager em) { return BusyReason(v, em) == null; }

        static bool Matches(Vehicle v, List<VehicleCategory> key)
        {
            foreach (VehicleCategory c in key)
                if (v.VehicleSo.vehicleCategories.Contains(c)) return true;
            return false;
        }

        static float Urgency(IngameMission m)
        {
            float best = float.MaxValue;
            foreach (IngameMissionTask t in m.GetActiveTasks())
            {
                float r = t.RemainingTime.HasValue ? t.RemainingTime.Value : (t.MissionTask != null ? t.MissionTask.TimeLimit : 9999f);
                if (r < best) best = r;
            }
            return best;
        }

        void Note(string s)
        {
            Logger.LogInfo(s);
            _log.Insert(0, DateTime.Now.ToString("HH:mm:ss") + "  " + s);
            if (_log.Count > 30) _log.RemoveAt(_log.Count - 1);
        }

        // ---------- главный цикл ----------
        void Update()
        {
            Remote.Tick();
            RuLang.Tick();
            Props.Tick();
            BaseRooms.Tick();
            if (!_enabled.Value || Time.unscaledTime < _nextTick) return;
            _nextTick = Time.unscaledTime + Mathf.Max(0.5f, _interval.Value);
            if (Time.timeScale <= 0f) return; // пауза
            try { Tick(); }
            catch (Exception ex) { Logger.LogError("Ошибка в главном: " + ex); }
        }

        void Tick()
        {
            GameManager gm = GameManager.GBCGDHAAJPB;
            if (gm == null || gm.missionManager == null || gm.vehicleManager == null || gm.employeeManager == null) return;
            Wards.Tick(gm);
            Rounds.TickForce(gm);
            Rounds.Tick(gm);
            Parking.Tick(gm);
            if (!InShift(gm)) return;
            try { SmartCrews(gm); }
            catch (Exception ex) { Logger.LogError("Ошибка умного экипажа: " + ex); }

            // какие отделы сейчас «на связи» (главный сидит за столом)
            int[] chiefs = new int[6];   // сколько главных в отделе работает сейчас
            foreach (Employee e in gm.employeeManager.JDDNGECDDBE)
            {
                if (!Staff.IsDispatcher(e)) continue;
                int dept;
                if (_chiefByEmployee.TryGetValue(EmpId(e), out dept) && (!_needDesk.Value || OnDuty(e))) chiefs[dept]++;
            }
            bool[] active = new bool[6];
            for (int d = 1; d <= 5; d++) active[d] = chiefs[d] > 0;
            UpdateStats(gm, chiefs);

            // принятые вызовы: сначала срочные (по оставшемуся времени), потом несрочные
            List<IngameMission> urgent = new List<IngameMission>();
            List<IngameMission> minor = new List<IngameMission>();
            // главный сам принимает звонки, которые долго ждут диспетчера
            AnswerWaitingCalls(gm, active, chiefs[1] + chiefs[2] + chiefs[3] + chiefs[4] + chiefs[5]);

            // все вызовы: обычные, несрочные задания и крупные происшествия
            foreach (IngameMission m in gm.missionManager.OKKCBKJHFLP)
            {
                if (m == null || m.MissionState != MissionState.InProgress) continue;
                if (m.AdditionalTask) minor.Add(m); else urgent.Add(m);
            }
            urgent.Sort((a, b) => Urgency(a).CompareTo(Urgency(b)));
            minor.Sort((a, b) => Urgency(a).CompareTo(Urgency(b)));

            if (Time.unscaledTime >= _nextReport)
            {
                _nextReport = Time.unscaledTime + 60f;
                for (int d = 1; d <= 5; d++)
                {
                    Dictionary<string, int> why = new Dictionary<string, int>();
                    int total = 0;
                    foreach (Vehicle v in gm.vehicleManager.MPODMJNHBOH)
                    {
                        if (DeptOfVehicle(v) != d) continue;
                        total++;
                        string r = BusyReason(v, gm.employeeManager) ?? "свободна";
                        int c; why.TryGetValue(r, out c); why[r] = c + 1;
                    }
                    if (total == 0) continue;
                    List<string> parts = new List<string>();
                    foreach (KeyValuePair<string, int> kv in why) parts.Add(kv.Key + "=" + kv.Value);
                    Logger.LogInfo("[отчёт] " + DeptNames[d] + (active[d] ? " (главный работает)" : " (главного нет)") + ": машин " + total + "; " + string.Join(", ", parts.ToArray()));
                }
            }

            for (int dept = 1; dept <= 5; dept++)
            {
                if (!active[dept]) continue;
                List<Vehicle> free = new List<Vehicle>();
                foreach (Vehicle v in gm.vehicleManager.MPODMJNHBOH)
                    if (DeptOfVehicle(v) == dept && IsFree(v, gm.employeeManager)) free.Add(v);
                if (free.Count == 0) continue;
                // сначала срочные, затем все остальные

                foreach (IngameMission m in urgent) Serve(gm, m, dept, free, 0);
                foreach (IngameMission m in minor) Serve(gm, m, dept, free, 0);
            }
        }

        static int DeptOfCategory(VehicleCategory c)
        {
            switch (c.ToString())
            {
                case "Ambulance": case "EmergencyDoctorVehicle": return 1;
                case "FireEngine": case "LadderTruck": case "Firefighter_RescueTruck": return 2;
                case "PatrolCar": return 3;
                case "SwatVehicle": return 5;
            }
            return 0;
        }

        void AnswerWaitingCalls(GameManager gm, bool[] active, int budget)
        {
            float now = Time.unscaledTime;
            HashSet<IngameMission> seen = new HashSet<IngameMission>();
            int answered = 0; // каждый главный принимает по звонку за проверку
            foreach (IngameMission m in gm.missionManager.JNIKJCMMLMC)
            {
                if (m == null || m.MissionState != MissionState.NotStarted) continue;
                // только звонки, которые уже поступили (их видит диспетчер)
                bool ringing = false;
                foreach (IngameMissionTask t in m.GetActiveTasks())
                    if (t.ProcessingState == ProcessingState.WaitForDispatcher) { ringing = true; break; }
                if (!ringing) continue;
                seen.Add(m);
                float since;
                if (!_waitingSince.TryGetValue(m, out since)) { _waitingSince[m] = now; continue; }
                if (answered >= budget || now - since < 8f) continue;

                // нужен ли этот вызов отделу, у которого есть главный
                bool ours = false, anyNeed = false;
                foreach (IngameMissionTask t in m.GetActiveTasks())
                    foreach (KeyValuePair<List<VehicleCategory>, int> req in t.GetRequiredVehicles())
                        if (req.Key != null)
                            foreach (VehicleCategory c in req.Key)
                            {
                                int d = DeptOfCategory(c);
                                if (d > 0) anyNeed = true;
                                if (d > 0 && active[d]) ours = true;
                            }
                if (!ours && anyNeed) continue;
                if (!ours && !(active[1] || active[3])) continue;

                m.ShowMissionForPlayer();
                answered++;
                Note("Главный принял звонок: " + (m.LocationName ?? "вызов"));
            }
            List<IngameMission> gone = new List<IngameMission>();
            foreach (IngameMission k in _waitingSince.Keys) if (!seen.Contains(k)) gone.Add(k);
            foreach (IngameMission k in gone) _waitingSince.Remove(k);
        }

        // ---------- отправка машин на вызов ----------
        static Vector3 MissionPos(IngameMission m)
        {
            try { return m.Coordinates.ConvertCoordinateToVector(); } catch { return Vector3.zero; }
        }

        static float Dist(Vehicle v, Vector3 p)
        {
            try { return (v.Position - p).sqrMagnitude; } catch { return 0f; }
        }

        // ближайшая свободная подходящая машина
        static Vehicle Nearest(List<Vehicle> free, Predicate<Vehicle> fits, Vector3 p)
        {
            Vehicle best = null; float bd = float.MaxValue;
            foreach (Vehicle v in free)
            {
                if (!fits(v)) continue;
                float d = Dist(v, p);
                if (d < bd) { bd = d; best = v; }
            }
            return best;
        }

        static int Crew(Vehicle v)
        {
            int n = v.AssignedEmployees != null ? v.AssignedEmployees.Count : 0;
            if (n <= 0) n = v.VehicleSo.defaultCrewSize;
            return Mathf.Max(1, n);
        }

        // отправить на вызов недостающие машины своего отдела; reserve — сколько оставить в запасе.
        // Считаем по каждой задаче отдельно: если две задачи просят по 2 патрульные — поедут 4.
        void Serve(GameManager gm, IngameMission m, int dept, List<Vehicle> free, int reserve)
        {
            if (free.Count <= reserve) return;
            List<Vehicle> pool = new List<Vehicle>();   // машины этого вызова, ещё не «занятые» задачей
            foreach (Vehicle a in gm.vehicleManager.GetAssignedVehicles(m) ?? new List<Vehicle>())
                if (a != null && a.VehicleSo != null) pool.Add(a);
            Vector3 mp = MissionPos(m);

            foreach (IngameMissionTask t in m.GetActiveTasks())
            {
                int ps = (int)t.ProcessingState;
                if (ps < 0 || ps > 3) continue; // ещё не принят диспетчером или уже закрыт
                // варианты «на выбор» не суммируем — берём из копии, чтобы не послать лишнего
                List<Vehicle> src = IsUndecidedOption(t) ? new List<Vehicle>(pool) : pool;
                List<Vehicle> mine = new List<Vehicle>(); // машины этой задачи

                // 1) машины по категориям
                foreach (KeyValuePair<List<VehicleCategory>, int> req in t.GetRequiredVehicles())
                {
                    List<VehicleCategory> key = req.Key;
                    if (key == null || key.Count == 0) continue;
                    int need = req.Value;
                    while (need > 0)
                    {
                        Vehicle have = src.Find(v => Matches(v, key));
                        if (have == null) break;
                        src.Remove(have); mine.Add(have); need--;
                    }
                    while (need > 0 && free.Count > reserve)
                    {
                        Vehicle pick = Nearest(free, v => Matches(v, key), mp);
                        if (pick == null) break;
                        free.Remove(pick);
                        if (!Send(gm, pick, m, dept)) continue;
                        mine.Add(pick); need--;
                    }
                }

                // 2) люди по профессиям (считаем экипажи)
                foreach (KeyValuePair<List<JobType>, int> req in t.GetRequiredEmployees())
                {
                    List<JobType> key = req.Key;
                    if (key == null || key.Count == 0) continue;
                    int people = 0;
                    foreach (Vehicle v in mine) if (key.Contains(v.VehicleSo.jobType)) people += Crew(v);
                    while (people < req.Value)
                    {
                        Vehicle have = src.Find(v => key.Contains(v.VehicleSo.jobType));
                        if (have != null) { src.Remove(have); mine.Add(have); people += Crew(have); continue; }
                        if (free.Count <= reserve) break;
                        Vehicle pick = Nearest(free, v => key.Contains(v.VehicleSo.jobType), mp);
                        if (pick == null) break;
                        free.Remove(pick);
                        if (!Send(gm, pick, m, dept)) continue;
                        mine.Add(pick); people += Crew(pick);
                    }
                }
            }
        }

        // ---------- умный экипаж (только машины, отправленные главным) ----------
        static bool Suitable(Vehicle v, IngameMissionTask t)
        {
            foreach (KeyValuePair<List<VehicleCategory>, int> k in t.GetRequiredVehicles())
                if (k.Key != null && Matches(v, k.Key)) return true;
            foreach (KeyValuePair<List<JobType>, int> k in t.GetRequiredEmployees())
                if (k.Key != null && k.Key.Contains(v.VehicleSo.jobType)) return true;
            return false;
        }

        // 0 — задаче не хватает именно такой машины или таких людей; 1 — не хватает чего-то ещё; 2 — всё есть
        static int Need(Vehicle v, IngameMissionTask t)
        {
            bool any = false;
            foreach (KeyValuePair<List<VehicleCategory>, int> k in t.GetMissingVehicles())
            { any = true; if (k.Key != null && Matches(v, k.Key)) return 0; }
            foreach (KeyValuePair<List<JobType>, int> k in t.GetMissingEmployees())
            { any = true; if (k.Key != null && k.Key.Contains(v.VehicleSo.jobType)) return 0; }
            return any ? 1 : 2;
        }

        static bool IsUndecidedOption(IngameMissionTask t)
        {
            try { return t.MissionTask != null && t.MissionTask.IsDecisionOption; }
            catch { return false; }
        }

        static bool CrewHeld(Vehicle v)
        {
            MissionCrewVisualsManager mc = MissionCrewVisualsManager.GBCGDHAAJPB;
            try { return mc != null && mc.IsCrewHeld(v.Id); } catch { return false; }
        }

        static bool Understaffed(IngameMissionTask t)
        {
            return t.GetMissingVehicles().Count > 0 || t.GetMissingEmployees().Count > 0;
        }

        void SmartCrews(GameManager gm)
        {
            if (!_smart.Value || _autoVehicles.Count == 0) return;
            List<int> finished = new List<int>();
            foreach (Vehicle v in gm.vehicleManager.MPODMJNHBOH)
            {
                if (v == null || v.VehicleSo == null || !_autoVehicles.Contains(v.Id)) continue;
                int dept = DeptOfVehicle(v);
                if (dept == 0) { finished.Add(v.Id); continue; } // умные — все три отдела
                // игрок сам дал этой машине другое задание — больше её не трогаем
                IngameMission sentTo;
                if (v.AssignedMission != null && _autoMission.TryGetValue(v.Id, out sentTo) && sentTo != v.AssignedMission) { finished.Add(v.Id); continue; }
                if (v.AssignedMission == null && (v.MapDestination != null || !string.IsNullOrEmpty(v.PatrolId) || !string.IsNullOrEmpty(v.RoadClosureId))) { finished.Add(v.Id); continue; }

                // вернулась на базу и свободна — работа окончена
                if (v.AssignedMission == null && !v.SendToHospital && !v.SendToPrison && v.CurrentBehaviour is DefaultVehicleBehaviour)
                { finished.Add(v.Id); continue; }

                object state = v.CurrentBehaviour != null ? v.CurrentBehaviour.OKLMBGMGKGO : null;
                if (!(state is AtMissionState)) continue;       // ещё в пути или уже уехала
                if (v.AssignedMissionTask != null) { _idle.Remove(v.Id); continue; } // занята делом
                if (CrewHeld(v)) continue;                       // игрок придержал экипаж — не мешаем
                IngameMission m = v.AssignedMission;
                if (m == null) continue;

                // 1) везёт людей — сразу в больницу или в тюрьму (замену пришлёт главный)
                if (v.PassengersInside > 0)
                {
                    JobType jt = v.VehicleSo.jobType;
                    bool hospital = jt == JobType.Paramedic;
                    bool prison = jt == JobType.PoliceOfficer || jt == JobType.Swat;
                    if ((hospital || prison) && Wards.TryRouteToBase(v))
                    {
                        _idle.Remove(v.Id);
                        Note(DeptNames[dept] + ": " + v.VehicleName + (hospital ? " везёт пациента в наш медпункт" : " везёт задержанного в наш изолятор"));
                        continue;
                    }
                    if (hospital || prison)
                    {
                        v.AssignedMission = null;
                        v.AssignedMissionTask = null;
                        v.SendBackToBase = false;
                        v.MapDestination = null;
                        v.SendToPrison = prison;
                        v.SendToHospital = hospital;
                        _idle.Remove(v.Id);
                        Note(DeptNames[dept] + ": " + v.VehicleName + (hospital ? " везёт пациента в больницу" : " везёт задержанного в тюрьму"));
                        continue;
                    }
                }

                // 2) выбрать задачу: сначала ту, где не хватает именно такой машины/людей, потом самую срочную
                List<IngameMissionTask> cands = new List<IngameMissionTask>();
                List<IngameMissionTask> options = new List<IngameMissionTask>();
                foreach (IngameMissionTask t in m.GetActiveTasks())
                {
                    if (t.State != MissionState.InProgress) continue;
                    int ps = (int)t.ProcessingState;
                    if (ps < 0 || ps > 3) continue;
                    if (!Suitable(v, t)) continue;
                    if (IsUndecidedOption(t)) { options.Add(t); continue; }
                    cands.Add(t);
                }
                if (cands.Count > 0)
                {
                    cands.Sort((a, b) =>
                    {
                        int ua = Need(v, a), ub = Need(v, b);
                        if (ua != ub) return ua.CompareTo(ub);
                        float ra = a.RemainingTime.HasValue ? a.RemainingTime.Value : float.MaxValue;
                        float rb = b.RemainingTime.HasValue ? b.RemainingTime.Value : float.MaxValue;
                        return ra.CompareTo(rb);
                    });
                    v.AssignMissionTask(cands[0]);
                    _idle.Remove(v.Id);
                    Note(DeptNames[dept] + ": " + v.VehicleName + " взялся за задачу");
                    continue;
                }

                // 3) игра ждёт выбора «как поступить» — немного ждём игрока, потом решаем сами
                if (options.Count > 0)
                {
                    if (!_autoDecide.Value) { _idle.Remove(v.Id); continue; }
                    int w; _idle.TryGetValue(v.Id, out w); w++;
                    _idle[v.Id] = w;
                    if (w < 4) continue;                       // ~8 секунд на твой выбор
                    IngameMissionTask best = null; int bestCost = int.MaxValue;
                    foreach (IngameMissionTask o in options)
                    {
                        int cost = 0;                           // вариант, которому не хватает меньше всего
                        foreach (KeyValuePair<List<VehicleCategory>, int> k in o.GetMissingVehicles()) cost += k.Value * 10;
                        foreach (KeyValuePair<List<JobType>, int> k in o.GetMissingEmployees()) cost += k.Value;
                        if (cost < bestCost) { bestCost = cost; best = o; }
                    }
                    if (best != null)
                    {
                        try
                        {
                            MissionTaskGroup grp = m.Mission.GetDecisionTaskGroup(best.MissionTask.Id);
                            if (grp != null)
                                foreach (IngameMissionTask other in m.GetActiveTasks())
                                    if (other != best && other.State == MissionState.InProgress && grp.Tasks.Contains(other.MissionTask.Id))
                                        other.State = MissionState.NotChosenOption;
                        }
                        catch (Exception ex) { Logger.LogError("Выбор варианта: " + ex); }
                        v.AssignMissionTask(best);
                        if (m.onRequestUpdateUI != null) m.onRequestUpdateUI();
                        _idle.Remove(v.Id);
                        Note(DeptNames[dept] + ": " + v.VehicleName + " сам выбрал, как поступить");
                    }
                    continue;
                }

                // 4) делать нечего: пока вызов не выполнен — остаёмся на месте и ждём
                if (m.MissionState == MissionState.InProgress) { _idle.Remove(v.Id); continue; }
                int n; _idle.TryGetValue(v.Id, out n); n++;
                _idle[v.Id] = n;
                if (n >= 3)
                {
                    v.SendBackToBaseRequest();
                    _idle.Remove(v.Id);
                    Note(DeptNames[dept] + ": " + v.VehicleName + " закончил и едет на базу");
                }
            }
            foreach (int id in finished) { _autoVehicles.Remove(id); _autoMission.Remove(id); _idle.Remove(id); }
        }

        bool Send(GameManager gm, Vehicle v, IngameMission m, int dept)
        {
            bool ok = v.SendToMission(m, gm);
            if (ok) { _autoVehicles.Add(v.Id); _autoMission[v.Id] = m; }
            if (ok) Note(DeptNames[dept] + ": " + v.VehicleName + " → " + (m.LocationName ?? "вызов") + (m.AdditionalTask ? " (несрочный)" : " (срочный)"));
            return ok;
        }

        // ---------- данные для окна ----------
        readonly int[] _statChiefs = new int[6], _statFree = new int[6], _statTotal = new int[6], _statBusy = new int[6];
        int _statCalls;

        void UpdateStats(GameManager gm, int[] chiefs)
        {
            for (int d = 1; d <= 5; d++) { _statChiefs[d] = chiefs[d]; _statFree[d] = 0; _statTotal[d] = 0; _statBusy[d] = 0; }
            foreach (Vehicle v in gm.vehicleManager.MPODMJNHBOH)
            {
                int d = DeptOfVehicle(v);
                if (d == 0) continue;
                _statTotal[d]++;
                if (v.AssignedMission != null) _statBusy[d]++;
                else if (IsFree(v, gm.employeeManager)) _statFree[d]++;
            }
            int calls = 0;
            foreach (IngameMission m in gm.missionManager.OKKCBKJHFLP)
                if (m != null && m.MissionState == MissionState.InProgress) calls++;
            _statCalls = calls;
        }

        // ---------- найм главного ----------
        static Employee FindApplicant(EmployeeManager em)
        {
            foreach (Employee e in em.DJKOBHLMNNC)
                if (e != null && e.GetType() == typeof(EmergencyDispatcher)) return e;
            return null;
        }

        void HireChief(int dept)
        {
            GameManager gm = GameManager.GBCGDHAAJPB;
            if (gm == null || gm.employeeManager == null) return;
            EmployeeManager em = gm.employeeManager;
            try
            {
                Employee pick = FindApplicant(em);
                if (pick == null) { em.GenerateApplicants(); pick = FindApplicant(em); }
                if (pick == null) { Note("Сейчас нет кандидатов в диспетчеры — попробуй чуть позже"); return; }
                em.HireEmployee(pick, null);   // игра сама приводит сотрудника в здание
                _chiefByEmployee[EmpId(pick)] = dept;
                SaveChiefs();
                Note("Нанят главный (" + DeptNames[dept] + "): " + EmpName(pick) + " — идёт на работу");
            }
            catch (Exception ex) { Logger.LogError("Не удалось нанять главного: " + ex); Note("Не удалось нанять главного (подробности в журнале)"); }
        }

        int TotalChiefs()
        {
            GameManager gm = GameManager.GBCGDHAAJPB;
            if (gm == null || gm.employeeManager == null) return 0;
            int n = 0;
            foreach (Employee e in gm.employeeManager.JDDNGECDDBE)
                if (Staff.IsDispatcher(e) && _chiefByEmployee.ContainsKey(EmpId(e))) n++;
            return n;
        }

        // ---------- оформление ----------
        static readonly Color Gold = new Color(1f, 0.76f, 0.30f);
        static readonly Color Ink = new Color(0.93f, 0.93f, 0.95f);
        static readonly Color Muted = new Color(0.62f, 0.65f, 0.72f);
        static readonly Color[] DeptColor = {
            new Color(0.45f, 0.48f, 0.55f),   // нет
            new Color(0.94f, 0.33f, 0.36f),   // медики
            new Color(0.98f, 0.50f, 0.16f),   // пожарные
            new Color(0.33f, 0.55f, 0.98f),   // полиция
            new Color(0.66f, 0.45f, 0.95f),   // операции
            new Color(0.20f, 0.72f, 0.62f) }; // спецназ

        bool _stylesReady;
        GUIStyle _sWin, _sTop, _sTitle, _sText, _sSmall, _sCard, _sChipOff, _sClose, _sSection;
        GUIStyle[] _sChipOn = new GUIStyle[6], _sHire = new GUIStyle[6], _sDeptName = new GUIStyle[6];
        GUIStyle _sOn, _sOff, _sGold;
        Texture2D _tDotOn, _tDotOff, _tDotGold;
        Texture2D[] _tStripe = new Texture2D[6];

        static Color Mul(Color c, float k) { return new Color(Mathf.Clamp01(c.r * k), Mathf.Clamp01(c.g * k), Mathf.Clamp01(c.b * k), c.a); }
        static Color A(Color c, float a) { return new Color(c.r, c.g, c.b, a); }

        // картинка со скруглёнными углами и рамкой (растягивается по краям)
        static Texture2D Rounded(Color fill, Color border, int r)
        {
            int n = r * 2 + 4;
            Texture2D t = new Texture2D(n, n, TextureFormat.RGBA32, false);
            t.wrapMode = TextureWrapMode.Clamp;
            t.filterMode = FilterMode.Bilinear;
            t.hideFlags = HideFlags.HideAndDontSave;
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    float cx = Mathf.Clamp(x + 0.5f, r, n - r), cy = Mathf.Clamp(y + 0.5f, r, n - r);
                    float dist = Vector2.Distance(new Vector2(x + 0.5f, y + 0.5f), new Vector2(cx, cy));
                    float edge = r - dist;
                    Color c = (edge < 1.4f && border.a > 0f) ? border : fill;
                    c.a *= Mathf.Clamp01(edge + 0.5f);
                    t.SetPixel(x, y, c);
                }
            t.Apply();
            return t;
        }

        static Texture2D Dot(Color c) { return Rounded(c, new Color(0, 0, 0, 0), 6); }

        static GUIStyle Box(Texture2D bg, int r, Color text, int size, FontStyle fs, TextAnchor al)
        {
            GUIStyle s = new GUIStyle(GUI.skin.label);
            s.normal.background = bg; s.normal.textColor = text;
            s.border = new RectOffset(r + 2, r + 2, r + 2, r + 2);
            s.fontSize = size; s.fontStyle = fs; s.alignment = al;
            s.padding = new RectOffset(10, 10, 6, 6);
            s.wordWrap = false;
            return s;
        }

        static GUIStyle Btn(Texture2D bg, Texture2D hover, Texture2D active, int r, Color text, int size)
        {
            GUIStyle s = new GUIStyle(GUI.skin.button);
            s.normal.background = bg; s.hover.background = hover; s.active.background = active;
            s.onNormal.background = bg; s.onHover.background = hover; s.onActive.background = active;
            s.focused.background = bg;
            s.normal.textColor = text; s.hover.textColor = Color.white; s.active.textColor = Color.white;
            s.focused.textColor = text;
            s.border = new RectOffset(r + 2, r + 2, r + 2, r + 2);
            s.fontSize = size; s.fontStyle = FontStyle.Bold; s.alignment = TextAnchor.MiddleCenter;
            s.padding = new RectOffset(10, 10, 5, 5);
            s.margin = new RectOffset(3, 3, 3, 3);
            return s;
        }

        void InitStyles()
        {
            if (_stylesReady) return;
            Color bg = new Color(0.07f, 0.085f, 0.11f, 0.97f);
            Texture2D win = Rounded(bg, A(Gold, 0.55f), 12);
            _sWin = new GUIStyle(GUI.skin.window);
            _sWin.normal.background = win; _sWin.onNormal.background = win;
            _sWin.focused.background = win; _sWin.onFocused.background = win;
            _sWin.border = new RectOffset(14, 14, 14, 14);
            _sWin.padding = new RectOffset(16, 16, 12, 14);
            _sWin.normal.textColor = new Color(0, 0, 0, 0); _sWin.onNormal.textColor = new Color(0, 0, 0, 0);

            _sTop = Btn(Rounded(new Color(0.07f, 0.085f, 0.11f, 0.92f), Gold, 10),
                        Rounded(new Color(0.16f, 0.14f, 0.09f, 0.96f), Gold, 10),
                        Rounded(A(Gold, 0.9f), Gold, 10), 10, Gold, 14);
            _sTop.hover.textColor = Gold; _sTop.active.textColor = new Color(0.1f, 0.08f, 0.02f);
            _sTop.alignment = TextAnchor.MiddleLeft;
            _sTop.padding = new RectOffset(30, 12, 4, 4);

            _sTitle = Box(null, 0, Gold, 16, FontStyle.Bold, TextAnchor.MiddleLeft);
            _sTitle.padding = new RectOffset(2, 2, 2, 2);
            _sText = Box(null, 0, Ink, 13, FontStyle.Normal, TextAnchor.MiddleLeft);
            _sText.padding = new RectOffset(2, 2, 1, 1);
            _sSmall = Box(null, 0, Muted, 11, FontStyle.Normal, TextAnchor.MiddleLeft);
            _sSmall.padding = new RectOffset(2, 2, 0, 0);
            _sSection = Box(null, 0, Muted, 11, FontStyle.Bold, TextAnchor.MiddleLeft);
            _sSection.padding = new RectOffset(2, 2, 10, 2);
            _sCard = Box(Rounded(new Color(1f, 1f, 1f, 0.045f), new Color(1f, 1f, 1f, 0.08f), 8), 8, Ink, 13, FontStyle.Normal, TextAnchor.MiddleLeft);
            _sCard.padding = new RectOffset(10, 10, 8, 8);
            _sCard.margin = new RectOffset(0, 0, 3, 3);
            _sClose = Btn(Rounded(new Color(1, 1, 1, 0.06f), new Color(0, 0, 0, 0), 6),
                          Rounded(new Color(0.9f, 0.3f, 0.3f, 0.8f), new Color(0, 0, 0, 0), 6),
                          Rounded(new Color(0.9f, 0.3f, 0.3f, 1f), new Color(0, 0, 0, 0), 6), 6, Muted, 15);
            _sClose.padding = new RectOffset(0, 0, 0, 2);

            Texture2D chipOff = Rounded(new Color(1, 1, 1, 0.05f), new Color(1, 1, 1, 0.12f), 7);
            Texture2D chipOffHover = Rounded(new Color(1, 1, 1, 0.12f), new Color(1, 1, 1, 0.25f), 7);
            _sChipOff = Btn(chipOff, chipOffHover, chipOffHover, 7, Muted, 12);
            _sChipOff.fontStyle = FontStyle.Normal;
            for (int d = 0; d < 6; d++)
            {
                Color c = DeptColor[d];
                _sChipOn[d] = Btn(Rounded(Mul(c, 0.85f), Mul(c, 1.2f), 7), Rounded(c, Mul(c, 1.3f), 7), Rounded(c, Mul(c, 1.3f), 7), 7, Color.white, 12);
                _sHire[d] = Btn(Rounded(A(c, 0.16f), A(c, 0.75f), 8), Rounded(A(c, 0.35f), c, 8), Rounded(A(c, 0.6f), c, 8), 8, Mul(c, 1.25f), 12);
                _sDeptName[d] = Box(null, 0, Mul(c, 1.15f), 14, FontStyle.Bold, TextAnchor.MiddleLeft);
                _sDeptName[d].padding = new RectOffset(2, 2, 0, 0);
                _tStripe[d] = Rounded(c, new Color(0, 0, 0, 0), 2);
            }
            Color green = new Color(0.25f, 0.85f, 0.5f);
            _sOn = Btn(Rounded(A(green, 0.85f), green, 9), Rounded(green, green, 9), Rounded(green, green, 9), 9, new Color(0.02f, 0.1f, 0.05f), 11);
            _sOn.hover.textColor = new Color(0.02f, 0.1f, 0.05f);
            _sOff = Btn(Rounded(new Color(1, 1, 1, 0.07f), new Color(1, 1, 1, 0.18f), 9), Rounded(new Color(1, 1, 1, 0.14f), new Color(1, 1, 1, 0.3f), 9), Rounded(new Color(1, 1, 1, 0.2f), new Color(1, 1, 1, 0.3f), 9), 9, Muted, 11);
            _sGold = Btn(Rounded(A(Gold, 0.16f), A(Gold, 0.75f), 8), Rounded(A(Gold, 0.35f), Gold, 8), Rounded(A(Gold, 0.6f), Gold, 8), 8, Gold, 12);
            _tDotOn = Dot(green);
            _tDotOff = Dot(new Color(0.45f, 0.47f, 0.52f));
            _tDotGold = Dot(Gold);
            _stylesReady = true;
        }

        bool Switch(string label, bool value)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label(label, _sText, GUILayout.Height(24));
            GUILayout.FlexibleSpace();
            if (GUILayout.Button(value ? "ВКЛ" : "ВЫКЛ", value ? _sOn : _sOff, GUILayout.Width(62), GUILayout.Height(22))) value = !value;
            GUILayout.EndHorizontal();
            return value;
        }

        // ---------- окно ----------
        // цифры в окне обновляются всегда, даже когда мод выключен (раньше при выключенном моде везде было «0»)
        float _nextStats;
        void RefreshStats()
        {
            if (Time.unscaledTime < _nextStats) return;
            _nextStats = Time.unscaledTime + 1f;
            try
            {
                GameManager gm = GameManager.GBCGDHAAJPB;
                if (gm == null || gm.employeeManager == null || gm.vehicleManager == null || gm.missionManager == null) return;
                int[] chiefs = new int[6];
                foreach (Employee e in gm.employeeManager.JDDNGECDDBE)
                {
                    if (!Staff.IsDispatcher(e)) continue;
                    int dept;
                    if (_chiefByEmployee.TryGetValue(EmpId(e), out dept) && dept >= 1 && dept <= 5) chiefs[dept]++;
                }
                UpdateStats(gm, chiefs);
            }
            catch { }
        }

        void OnGUI()
        {
            Event ev = Event.current;
            if (ev != null && ev.type == EventType.KeyDown && ev.keyCode == KeyCode.F8) { _showWindow = !_showWindow; ev.Use(); }
            if (GameManager.GBCGDHAAJPB == null) return;
            InitStyles();
            RefreshStats();

            Rect top = new Rect(Screen.width - 196, 10, 184, 34);
            int n = TotalChiefs();
            if (GUI.Button(top, "ГЛАВНЫЕ  ·  " + n, _sTop)) _showWindow = !_showWindow;
            GUI.DrawTexture(new Rect(top.x + 12, top.y + 12, 10, 10), _enabled.Value ? _tDotGold : _tDotOff);

            if (_showWindow)
            {
                _window.width = 680;
                _window = GUILayout.Window(0x6553, _window, DrawWindow, "", _sWin, GUILayout.Width(680));
            }
        }

        void DrawWindow(int id)
        {
            GameManager gm = GameManager.GBCGDHAAJPB;

            // шапка
            GUILayout.BeginHorizontal();
            GUILayout.Label(_enabled.Value ? "ГЛАВНЫЕ ПО ОТДЕЛАМ" : "МОД ВЫКЛЮЧЕН — главные не работают", _sTitle, GUILayout.Height(26));
            GUILayout.FlexibleSpace();
            GUILayout.Label("вызовов сейчас: " + _statCalls, _sSmall, GUILayout.Height(26));
            GUILayout.Space(8);
            if (GUILayout.Button("×", _sClose, GUILayout.Width(26), GUILayout.Height(24))) _showWindow = false;
            GUILayout.EndHorizontal();

            // отделы
            GUILayout.Label("ОТДЕЛЫ", _sSection);
            for (int d = 1; d <= 5; d++)
            {
                GUILayout.BeginHorizontal(_sCard);
                GUILayout.Label(GUIContent.none, GUILayout.Width(4), GUILayout.Height(40));
                Rect stripe = GUILayoutUtility.GetLastRect();
                GUI.DrawTexture(new Rect(stripe.x, stripe.y + 2, 4, stripe.height - 4), _tStripe[d]);
                GUILayout.Space(8);
                GUILayout.BeginVertical();
                GUILayout.Label(DeptNames[d], _sDeptName[d], GUILayout.Height(20));
                GUILayout.Label("главных: " + _statChiefs[d] + "   ·   свободно машин: " + _statFree[d] + " из " + _statTotal[d] + "   ·   на вызовах: " + _statBusy[d], _sSmall, GUILayout.Height(18));
                GUILayout.EndVertical();
                GUILayout.FlexibleSpace();
                if (GUILayout.Button("+ Нанять главного", _sHire[d], GUILayout.Width(150), GUILayout.Height(30))) HireChief(d);
                GUILayout.EndHorizontal();
            }

            // диспетчеры
            GUILayout.Label("ДИСПЕТЧЕРЫ  (у отдела может быть несколько главных)", _sSection);
            _scroll = GUILayout.BeginScrollView(_scroll, GUIStyle.none, GUI.skin.verticalScrollbar, GUILayout.Height(170));
            bool any = false;
            if (gm != null && gm.employeeManager != null)
            {
                foreach (Employee e in gm.employeeManager.JDDNGECDDBE)
                {
                    if (!Staff.IsDispatcher(e)) continue;
                    any = true;
                    int eid = EmpId(e);
                    int cur; _chiefByEmployee.TryGetValue(eid, out cur);
                    bool onDuty = OnDuty(e);
                    GUILayout.BeginHorizontal(_sCard);
                    GUILayout.Label(GUIContent.none, GUILayout.Width(10), GUILayout.Height(24));
                    Rect dr = GUILayoutUtility.GetLastRect();
                    GUI.DrawTexture(new Rect(dr.x, dr.y + 7, 10, 10), onDuty ? _tDotOn : _tDotOff);
                    GUILayout.BeginVertical(GUILayout.Width(140));
                    GUILayout.Label(EmpName(e), _sText, GUILayout.Height(16));
                    GUILayout.Label(onDuty ? "за столом" : "отошёл", _sSmall, GUILayout.Height(13));
                    GUILayout.EndVertical();
                    GUILayout.FlexibleSpace();
                    int sel = cur;
                    for (int d = 0; d <= 5; d++)
                    {
                        GUIStyle st = (d == cur) ? _sChipOn[d] : _sChipOff;
                        if (GUILayout.Button(d == 0 ? "нет" : DeptNames[d], st, GUILayout.Width(d == 0 ? 40 : 76), GUILayout.Height(24))) sel = d;
                    }
                    GUILayout.EndHorizontal();
                    if (sel != cur)
                    {
                        if (sel == 0) _chiefByEmployee.Remove(eid); else _chiefByEmployee[eid] = sel;
                        SaveChiefs();
                    }
                }
            }
            if (!any) GUILayout.Label("Диспетчеров пока нет. Нажми «+ Нанять главного» у нужного отдела.", _sSmall);
            GUILayout.EndScrollView();

            // медпункт и изолятор
            GUILayout.Label("МЕДПУНКТ И ИЗОЛЯТОР НА БАЗЕ", _sSection);
            GUILayout.BeginVertical(_sCard);
            int wp, wpb, wd, wdb; string wnext;
            Wards.Stats(gm, out wp, out wpb, out wd, out wdb, out wnext);
            GUILayout.Label("Медпункт: пациентов " + wp + " из " + wpb + " коек     Изолятор: задержанных " + wd + " из " + wdb + " мест", _sText, GUILayout.Height(18));
            int mt, md;
            Staff.Medics(gm, -1, out mt, out md);
            GUILayout.Label("Медиков медпункта: " + mt + ", на смене " + md + (mt == 0 ? "  —  найми «Медика медпункта» в меню найма" : ""), _sSmall, GUILayout.Height(14));
            int gt, gd;
            Staff.Guards(gm, -1, out gt, out gd);
            GUILayout.Label("Охранников изолятора: " + gt + ", на смене " + gd + (gt == 0 ? "  —  найми «Охранника изолятора» в меню найма" : "") + ".  Без дежурного людей везут в город.", _sSmall, GUILayout.Height(14));
            GUILayout.Label(wpb + wdb == 0 ? "Построй комнату «Медпункт» или «Изолятор» и поставь в неё кровати — это и есть места." : (wnext.Length > 0 ? "ближайшая выписка / выход: " + wnext : "сейчас никого нет"), _sSmall, GUILayout.Height(14));
            if (Wards.LastReason.Length > 0) GUILayout.Label("Последний раз повезли в город: " + Wards.LastReason, _sSmall, GUILayout.Height(14));
            Wards.Enabled.Value = Switch("Пациентов и нетяжёлых задержанных везти к себе на базу", Wards.Enabled.Value);
            Rounds.Enabled.Value = Switch("Охранник изолятора заходит в камеру и бьёт задержанных", Rounds.Enabled.Value);
            if (Rounds.Enabled.Value)
            {
                GUILayout.BeginHorizontal();
                GUILayout.Label("заходов: " + Rounds.Count + (Rounds.Last.Length > 0 ? "  —  " + Rounds.Last : ""), _sSmall, GUILayout.Height(18));
                GUILayout.FlexibleSpace();
                if (GUILayout.Button("Зайти сейчас", GUILayout.Width(110), GUILayout.Height(20))) Rounds.Now();
                GUILayout.EndHorizontal();
            }
            Access.Enabled.Value = Switch("Зоны: медпункт — медикам, изолятор — полиции, офис — офисным", Access.Enabled.Value);
            GUILayout.EndVertical();

            // карта
            GUILayout.Label("КАРТА", _sSection);
            GUILayout.BeginVertical(_sCard);
            GUILayout.BeginHorizontal();
            GUILayout.BeginVertical();
            GUILayout.Label("Клеток карты сейчас: " + MapTiles.TileCount(), _sText, GUILayout.Height(18));
            GUILayout.Label(MapTiles.Ready ? ("за раз можно выбрать до " + MapTiles.MaxTiles.Value + " соседних клеток") : "выбор клеток недоступен (игра обновилась?)", _sSmall, GUILayout.Height(14));
            GUILayout.EndVertical();
            GUILayout.FlexibleSpace();
            if (GUILayout.Button("Расширить карту бесплатно", _sGold, GUILayout.Width(200), GUILayout.Height(30)))
            {
                _showWindow = false;
                try { MapTiles.OpenFreeExpansion(); } catch (Exception ex) { Logger.LogError("Не открылось расширение карты: " + ex); }
            }
            GUILayout.EndHorizontal();
            if (MapTiles.Multi != null) MapTiles.Multi.Value = Switch("Выбор нескольких клеток (новая игра и расширение)", MapTiles.Multi.Value);
            Parking.Enabled.Value = Switch("Машины держатся своего закреплённого парковочного места", Parking.Enabled.Value);
            GUILayout.EndVertical();

            // настройки
            GUILayout.Label("НАСТРОЙКИ", _sSection);
            GUILayout.BeginVertical(_sCard);
            bool on = Switch(_enabled.Value ? "Мод работает" : "Мод ВЫКЛЮЧЕН — нажми, чтобы включить", _enabled.Value);
            if (on != _enabled.Value) { _enabled.Value = on; Config.Save(); }
            _smart.Value = Switch("Умный экипаж (на месте решают сами)", _smart.Value);
            _autoDecide.Value = Switch("Экипаж сам выбирает, как поступить (ждёт тебя 8 секунд)", _autoDecide.Value);
            _needDesk.Value = Switch("Главный работает только за столом", _needDesk.Value);
            bool ru = Switch("Русский язык игры (после смены — перезапуск игры)", RuLang.Enabled.Value);
            if (ru != RuLang.Enabled.Value) { RuLang.Enabled.Value = ru; Config.Save(); }
            GUILayout.Label("Перевод: " + RuLang.Status, _sSmall, GUILayout.Height(14));
            GUILayout.EndVertical();

            // последние действия
            GUILayout.Label("ПОСЛЕДНИЕ ДЕЙСТВИЯ", _sSection);
            GUILayout.BeginVertical(_sCard);
            if (_log.Count == 0) GUILayout.Label("пока ничего", _sSmall);
            foreach (string s in _log.GetRange(0, Math.Min(5, _log.Count))) GUILayout.Label(s, _sSmall, GUILayout.Height(15));
            GUILayout.EndVertical();
            GUILayout.Label("F8 — открыть / закрыть   ·   окно можно таскать за шапку", _sSmall);

            GUI.DragWindow(new Rect(0, 0, 10000, 40));
        }
    }
}
