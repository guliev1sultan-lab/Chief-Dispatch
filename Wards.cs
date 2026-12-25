// Часть мода: медпункт и изолятор на своей базе.
// Лёгких пострадавших лечим у себя, мелких нарушителей держим у себя (суд автоматический),
// тяжёлые случаи — как раньше, в городскую больницу / тюрьму.
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace GSSI.ChiefDispatch
{
    public static class Wards
    {
        class Inmate
        {
            public int Kind;            // 1 пациент, 2 задержанный
            public string Title;        // с какого вызова
            public DateTime Release;
            public string PropKey;      // койка / нары
            public int BaseId;
            public int Days;
            public GameObject Go;
        }

        class Cargo { public string Title; public int Severity; } // 0 лёгкий/мелкий, 1 средний, 2 тяжёлый

        public static ConfigEntry<bool> Enabled;
        static ConfigEntry<int> _payPatient, _payDetaineeDay;
        public static ConfigEntry<int> PatientYaw, PatientHeight;
        static ManualLogSource Log;
        static Action<string> _note;
        static readonly List<Inmate> _list = new List<Inmate>();
        static readonly Dictionary<int, Cargo> _cargo = new Dictionary<int, Cargo>();
        static readonly HashSet<int> _toBase = new HashSet<int>();
        static string _save = "current";
        static bool _needSpawn;
        static int _spawnTries;
        static int _slow;
        const int FakeHolder = 4000001;

        static string Dir { get { return Path.Combine(Paths.PluginPath, "GSSI_wards"); } }

        public static void Init(Harmony h, ConfigFile cfg, ManualLogSource log, Action<string> note)
        {
            Log = log; _note = note;
            Enabled = cfg.Bind("Wards", "Enabled", true, "Медпункт и изолятор на базе: лёгкие случаи везти к себе");
            _payPatient = cfg.Bind("Wards", "PayPerPatientDay", 300, "Доход за день лечения пациента");
            _payDetaineeDay = cfg.Bind("Wards", "PayPerDetaineeDay", 60, "Доход за день содержания задержанного");
            PatientYaw = cfg.Bind("Wards", "PatientYaw", -90, "Поворот пациента на койке, градусы");
            PatientHeight = cfg.Bind("Wards", "PatientHeightCm", 60, "Высота пациента над полом, см");
            try
            {
                MethodInfo complete = AccessTools.Method(typeof(IngameMissionTask), "Complete");
                h.Patch(complete, new HarmonyMethod(typeof(Wards), "CompletePrefix"), new HarmonyMethod(typeof(Wards), "CompletePostfix"));
            }
            catch (Exception ex) { Log.LogError("Медпункт: перехват пассажиров не подключён: " + ex); }
            try
            {
                MethodInfo load = AccessTools.Method(typeof(SaveGameManager), "LoadGame");
                if (load != null) h.Patch(load, new HarmonyMethod(typeof(Wards), "LoadPrefix"));
                MethodInfo save = AccessTools.Method(typeof(SaveGameManager), "DDIIEBIIGOF");
                if (save != null) h.Patch(save, new HarmonyMethod(typeof(Wards), "SavePrefix"));
                MethodInfo start = AccessTools.Method(typeof(GameManager), "StartNewGame");
                if (start != null) h.Patch(start, new HarmonyMethod(typeof(Wards), "NewGamePrefix"));
            }
            catch (Exception ex) { Log.LogWarning("Медпункт: привязка к сохранениям не подключена: " + ex.Message); }
        }

        // ---------- сохранение своего списка рядом с сохранением игры ----------
        static string FileFor(string name)
        {
            StringBuilder b = new StringBuilder();
            foreach (char c in name ?? "current") b.Append(char.IsLetterOrDigit(c) || c == '-' || c == '_' ? c : '_');
            return Path.Combine(Dir, "wards_" + b + ".tsv");
        }

        static void Write(string name)
        {
            try
            {
                Directory.CreateDirectory(Dir);
                StringBuilder sb = new StringBuilder();
                foreach (Inmate i in _list)
                    sb.Append(i.Kind).Append('\t').Append((i.Title ?? "").Replace('\t', ' ').Replace('\n', ' ')).Append('\t').Append(i.Release.Ticks).Append('\t')
                      .Append(i.PropKey).Append('\t').Append(i.BaseId).Append('\t').Append(i.Days).Append('\n');
                File.WriteAllText(FileFor(name), sb.ToString(), new UTF8Encoding(false));
            }
            catch (Exception ex) { Log.LogWarning("Медпункт: не записал список: " + ex.Message); }
        }

        static void Clear()
        {
            foreach (Inmate i in _list) if (i.Go != null) UnityEngine.Object.Destroy(i.Go);
            _list.Clear(); _cargo.Clear(); _toBase.Clear();
        }

        public static void LoadPrefix(FileInfo __0)
        {
            try
            {
                Clear();
                _save = __0 != null ? Path.GetFileNameWithoutExtension(__0.Name) : "current";
                string f = FileFor(_save);
                if (File.Exists(f))
                    foreach (string line in File.ReadAllLines(f, Encoding.UTF8))
                    {
                        string[] p = line.Split('\t');
                        if (p.Length < 6) continue;
                        Inmate i = new Inmate();
                        i.Kind = int.Parse(p[0]); i.Title = p[1]; i.Release = new DateTime(long.Parse(p[2]));
                        i.PropKey = p[3]; i.BaseId = int.Parse(p[4]); i.Days = int.Parse(p[5]);
                        _list.Add(i);
                    }
                _needSpawn = true;
                Log.LogInfo("Медпункт: загрузка «" + _save + "», записей " + _list.Count);
            }
            catch (Exception ex) { Log.LogError("Медпункт (загрузка): " + ex); }
        }

        public static void SavePrefix(string __0)
        {
            if (string.IsNullOrEmpty(__0)) return;
            _save = __0;
            Write(__0);
        }

        public static void NewGamePrefix() { Clear(); _save = "current"; }

        // ---------- кто сел в машину и насколько это серьёзно ----------
        static readonly string[] SevereCrime = { "murder", "homicide", "kill", "shoot", "shot", "gun", "armed", "weapon", "knife", "stab", "hostage", "kidnap", "bomb", "terror", "robber", "rape",
            "убий", "стрел", "оруж", "нож", "залож", "похищ", "бомб", "террор", "ограбл", "разбо", "mord", "schuss", "schie", "waffe", "messer", "geisel", "raub", "entführ" };
        static readonly string[] MediumCrime = { "theft", "thief", "burgl", "break-in", "drug", "vandal", "fraud", "assault", "steal", "stolen", "краж", "вор", "взлом", "нарко", "вандал", "мошен", "нападен",
            "diebstahl", "einbruch", "drogen", "betrug", "körperverletzung" };
        static readonly string[] SevereMed = { "fire", "explos", "crash", "accident", "collision", "shot", "stab", "heart", "cardiac", "stroke", "unconscious", "collapse", "overdose", "burn", "drown", "poison",
            "пожар", "взрыв", "авари", "дтп", "столкн", "сердц", "инсульт", "без сознан", "ожог", "утон", "отравл", "brand", "feuer", "unfall", "herz", "bewusstlos", "schlaganfall", "vergift" };

        static bool HasAny(string text, string[] keys)
        {
            foreach (string k in keys) if (text.IndexOf(k, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        // таблица тяжести по каждому вызову игры (из разбора миссий): NameId → класс; отдельно пациенты и задержанные
        static Dictionary<string, int> _sevPatient, _sevDetainee;

        static void LoadSeverity()
        {
            _sevPatient = new Dictionary<string, int>(); _sevDetainee = new Dictionary<string, int>();
            try
            {
                string f = Path.Combine(Dir, "severity.tsv");
                if (!File.Exists(f)) { Log.LogWarning("Медпункт: нет таблицы тяжести, работаю по ключевым словам"); return; }
                foreach (string line in File.ReadAllLines(f, Encoding.UTF8))
                {
                    string[] p = line.Split('	');
                    int cls;
                    if (p.Length < 4 || !int.TryParse(p[3], out cls)) continue;
                    if (p[2] == "patient") _sevPatient[p[0]] = cls; else if (p[2] == "detainee") _sevDetainee[p[0]] = cls;
                }
                Log.LogInfo("Медпункт: таблица тяжести — пациенты " + _sevPatient.Count + ", задержанные " + _sevDetainee.Count);
            }
            catch (Exception ex) { Log.LogWarning("Медпункт: таблица тяжести не прочитана: " + ex.Message); }
        }

        static Cargo Classify(IngameMissionTask task, bool medical)
        {
            if (_sevPatient == null) LoadSeverity();
            Cargo c = new Cargo();
            string srcType = "";
            IngameMission m = task.IngameMission;
            try
            {
                c.Title = m != null && m.Mission != null ? m.Mission.Name : "";
                if (m != null && !string.IsNullOrEmpty(task.DetailSourceTaskId))
                    foreach (IngameMissionTask t in m.GetActiveTasks())
                        if (t.MissionTask != null && t.MissionTask.Id.ToString() == task.DetailSourceTaskId && t.MissionTask.Type != null) { srcType = t.MissionTask.Type.name; break; }
            }
            catch { }
            string text = (c.Title ?? "") + " " + srcType + " " + (task.MissionTask != null ? task.MissionTask.Name : "");
            bool big = false;
            try { big = m != null && (m.IsMajorEvent || (m.Mission != null && m.Mission.IsEpic)); } catch { }
            int known = -1;
            try
            {
                string nameId = m != null && m.Mission != null ? m.Mission.NameId : null;
                Dictionary<string, int> table = medical ? _sevPatient : _sevDetainee;
                int v;
                if (nameId != null && table != null && table.TryGetValue(nameId, out v)) known = v;
            }
            catch { }
            if (known >= 0)
            {   // вызов есть в таблице; спецназовский арест и крупное происшествие — всегда тяжёлое
                c.Severity = (big || (!medical && srcType.IndexOf("Swat", StringComparison.OrdinalIgnoreCase) >= 0)) ? 2 : known;
                return c;
            }
            if (medical) c.Severity = (big || HasAny(text, SevereMed)) ? 2 : 0;
            else if (big || srcType.IndexOf("Swat", StringComparison.OrdinalIgnoreCase) >= 0 || HasAny(text, SevereCrime)) c.Severity = 2;
            else c.Severity = HasAny(text, MediumCrime) ? 1 : 0;
            return c;
        }

        public static void CompletePrefix(IngameMissionTask __instance, out Dictionary<int, int> __state)
        {
            __state = null;
            try
            {
                if (__instance == null || __instance.MissionTask == null || !__instance.MissionTask.Transport.GetValueOrDefault()) return;
                GameManager gm = GameManager.GBCGDHAAJPB;
                if (gm == null || gm.vehicleManager == null) return;
                __state = new Dictionary<int, int>();
                foreach (Vehicle v in gm.vehicleManager.MPODMJNHBOH) if (v != null) __state[v.Id] = v.PassengersInside;
            }
            catch (Exception ex) { Log.LogError("Медпункт (посадка): " + ex); }
        }

        public static void CompletePostfix(IngameMissionTask __instance, Dictionary<int, int> __state)
        {
            if (__state == null) return;
            try
            {
                GameManager gm = GameManager.GBCGDHAAJPB;
                foreach (Vehicle v in gm.vehicleManager.MPODMJNHBOH)
                {
                    if (v == null || v.VehicleSo == null) continue;
                    int before; __state.TryGetValue(v.Id, out before);
                    if (v.PassengersInside <= before) continue;
                    Cargo c = Classify(__instance, v.VehicleSo.jobType == JobType.Paramedic);
                    _cargo[v.Id] = c;
                    Log.LogInfo("Медпункт: в " + v.VehicleName + " посадили человека, вызов «" + c.Title + "», тяжесть " + c.Severity);
                }
            }
            catch (Exception ex) { Log.LogError("Медпункт (посадка): " + ex); }
        }

        // ---------- места на базе ----------
        static RoomType RoomFor(int kind) { return kind == 1 ? BaseRooms.InfirmaryType : BaseRooms.CellsType; }

        static List<ILIGCIOCJOC> Beds(Base b, int kind)
        {
            List<ILIGCIOCJOC> res = new List<ILIGCIOCJOC>();
            if (b == null || b.BuildingManager == null) return res;
            foreach (string id in Props.BedIds)
                foreach (ILIGCIOCJOC p in b.BuildingManager.BCJJPNMIMGL(RoomFor(kind), id, false))
                    if (p != null && p.ECJJDGKKKMH) res.Add(p);
            return res;
        }

        static bool Taken(string key)
        {
            foreach (Inmate i in _list) if (i.PropKey == key) return true;
            return false;
        }

        static ILIGCIOCJOC FreeBed(Base b, int kind)
        {
            foreach (ILIGCIOCJOC p in Beds(b, kind)) if (!Taken(p.IEILNCGHKNG)) return p;
            return null;
        }

        static int KindOf(Vehicle v)
        {
            JobType jt = v.VehicleSo.jobType;
            if (jt == JobType.Paramedic) return 1;
            if (jt == JobType.PoliceOfficer || jt == JobType.Swat) return 2;
            return 0;
        }

        // ---------- вызывается из «умного экипажа»: везти к себе? ----------
        // почему в прошлый раз повезли в город (показывается в окне мода и пишется в журнал)
        public static string LastReason = "";

        static bool City(Vehicle v, string why)
        {
            LastReason = v.VehicleName + ": " + why;
            Log.LogInfo("Медпункт: " + LastReason + " — везём в город");
            return false;
        }

        public static bool TryRouteToBase(Vehicle v)
        {
            try
            {
                if (Enabled == null || !Enabled.Value) return false;
                int kind = KindOf(v);
                if (kind == 0) return false;
                Cargo c;
                if (!_cargo.TryGetValue(v.Id, out c)) return City(v, "неизвестно, с какого вызова человек");
                if (kind == 2 && c.Severity >= 2) return City(v, "тяжёлое преступление");
                Base b = v.Base;
                if (Beds(b, kind).Count == 0) return City(v, kind == 1 ? "на базе машины нет коек в комнате «Медпункт»" : "на базе машины нет нар/кроватей в комнате «Изолятор»");
                if (FreeBed(b, kind) == null) return City(v, kind == 1 ? "все койки медпункта заняты" : "все места изолятора заняты");
                int total, duty;
                if (kind == 1) Staff.Medics(GameManager.GBCGDHAAJPB, v.BaseId, out total, out duty);
                else Staff.Guards(GameManager.GBCGDHAAJPB, v.BaseId, out total, out duty);
                if (total <= 0) return City(v, kind == 1 ? "на этой базе не нанят «Медик медпункта»" : "на этой базе не нанят «Охранник изолятора»");
                if (duty <= 0) return City(v, kind == 1 ? "все медики медпункта спят" : "все охранники изолятора спят");
                v.SendBackToBaseRequest();
                v.SendToHospital = false; v.SendToPrison = false;
                _toBase.Add(v.Id);
                LastReason = "";
                return true;
            }
            catch (Exception ex) { Log.LogError("Медпункт (маршрут): " + ex); return false; }
        }

        static void Spawn(Inmate i, GameManager gm)
        {
            try
            {
                Base b = gm.baseManager.GetBase(i.BaseId);
                if (b == null || b.BuildingManager == null) return;
                ILIGCIOCJOC bed = null;
                foreach (ILIGCIOCJOC p in Beds(b, i.Kind)) if (p.IEILNCGHKNG == i.PropKey) { bed = p; break; }
                if (bed == null) return;
                MissionDetailsManager md = MissionDetailsManager.GBCGDHAAJPB;
                if (md == null) return;
                Transform bt = bed.MJBFCAJPDKF.transform;
                if (i.Kind == 1)
                {
                    GameObject lying = SpawnLying(b, bed, gm);
                    if (lying != null) { i.Go = lying; return; }
                }
                Vector3 pos = i.Kind == 1 ? bt.position + Vector3.up * (PatientHeight.Value / 100f) : bt.position + bt.right * 0.9f;
                GameObject go = md.SpawnLoosePerson(pos, i.Kind == 1 ? PersonPose.Unconscious : PersonPose.Handcuffed);
                if (go == null) return;
                go.transform.rotation = i.Kind == 1 ? bt.rotation * Quaternion.Euler(0f, PatientYaw.Value, 0f) : bt.rotation;
                Transform floor = b.BuildingManager.HHHEPCPFCHE(bed.KAFNEGENLDF);
                if (floor != null) go.transform.SetParent(floor, true);
                i.Go = go;
            }
            catch (Exception ex) { Log.LogWarning("Медпункт: человек не поставлен: " + ex.Message); }
        }

        // пациент лежит на койке так же, как спящий сотрудник: тот же персонаж игры, та же точка у кровати и то же движение «лежит»
        static bool _lyingLogged;
        static GameObject SpawnLying(Base b, ILIGCIOCJOC bed, GameManager gm)
        {
            GameObject go = null;
            try
            {
                Vector3 pos = NIKKAOHFCDK.LHEINOJIMIA(bed, b.BuildingManager.DKAJOPPHHCB(bed), b.GridParent);
                List<GameObject> made = gm.aiManager.SpawnEmployeeAI(pos);
                go = made != null && made.Count > 0 ? made[0] : null;
                if (go == null) return null;
                go.transform.rotation = Quaternion.Euler(0f, bed.MJBFCAJPDKF.transform.eulerAngles.y, 0f);
                foreach (MonoBehaviour mb in go.GetComponents<MonoBehaviour>())
                    if (mb != null && !(mb is CharacterCreator)) mb.enabled = false;      // никуда не ходит
                foreach (Collider c in go.GetComponentsInChildren<Collider>()) c.enabled = false;   // не кликается и не мешает проходу
                CharacterCreator cc = go.GetComponent<CharacterCreator>();
                if (cc != null) cc.GenerateRandomCharacter();
                Animator a = go.GetComponentInChildren<Animator>();
                if (a == null) { UnityEngine.Object.Destroy(go); return null; }
                a.cullingMode = AnimatorCullingMode.AlwaysAnimate;
                a.SetBool("IsLying", true);
                Transform floor = b.BuildingManager.HHHEPCPFCHE(bed.KAFNEGENLDF);
                if (floor != null) go.transform.SetParent(floor, true);
                if (!_lyingLogged) { _lyingLogged = true; Log.LogInfo("Медпункт: пациент уложен как спящий сотрудник"); }
                return go;
            }
            catch (Exception ex)
            {
                if (go != null) UnityEngine.Object.Destroy(go);
                Log.LogWarning("Медпункт: уложить как сотрудника не вышло (" + ex.Message + "), кладу по-старому");
                return null;
            }
        }

        static void Admit(Vehicle v, GameManager gm)
        {
            int kind = KindOf(v);
            if (kind == 0 || v.PassengersInside <= 0) return;
            Cargo c;
            if (!_cargo.TryGetValue(v.Id, out c)) { c = new Cargo(); c.Title = ""; c.Severity = 0; }
            int admitted = 0;
            while (v.PassengersInside > 0)
            {
                ILIGCIOCJOC bed = FreeBed(v.Base, kind);
                if (bed == null) break;
                Inmate i = new Inmate();
                i.Kind = kind; i.Title = c.Title; i.BaseId = v.BaseId; i.PropKey = bed.IEILNCGHKNG;
                if (kind == 1) { i.Days = c.Severity >= 2 ? UnityEngine.Random.Range(3, 6) : UnityEngine.Random.Range(1, 3); }   // тяжёлый лежит 3–5 дней, лёгкий 1–2
                else { i.Days = c.Severity >= 1 ? 20 : 10; }
                i.Release = TimeManager.LIEMAMKIPFL.AddDays(i.Days);
                _list.Add(i);
                Spawn(i, gm);
                v.PassengersInside--;
                admitted++;
                if (kind == 2)
                {
                    string text = "Суд: " + i.Days + " дн. в изоляторе" + (string.IsNullOrEmpty(i.Title) ? "" : " («" + i.Title + "»)");
                    _note(text);
                    try { UIController.SendNotification("Изолятор", text, NotificationControl.NGDKINFOEJH.Info, 6f); } catch { }
                }
                else
                {
                    string text = "Пациент принят в медпункт, лечение " + i.Days + " дн.";
                    _note(text);
                    try { UIController.SendNotification("Медпункт", text, NotificationControl.NGDKINFOEJH.Info, 6f); } catch { }
                }
            }
            _toBase.Remove(v.Id);
            if (v.PassengersInside <= 0)
            {
                v.SendToHospital = false; v.SendToPrison = false;
                _cargo.Remove(v.Id);
                try { gm.vehicleManager.ClearPassengerCache(v.Id); if (gm.vehicleManager.onRequestPassengersUpdate != null) gm.vehicleManager.onRequestPassengersUpdate(); } catch { }
            }
            else
            {   // мест не хватило — остальных в город
                if (kind == 1) v.SendToHospital = true; else v.SendToPrison = true;
            }
            if (admitted > 0) Write(_save);
        }

        // ---------- каждые ~2 секунды ----------
        public static void Tick(GameManager gm)
        {
            if (Enabled == null || gm == null || gm.vehicleManager == null || gm.baseManager == null) return;
            try
            {
                // машины на базе с людьми внутри: разгрузить (и те, что вёз сам игрок)
                foreach (Vehicle v in gm.vehicleManager.MPODMJNHBOH)
                {
                    if (v == null || v.VehicleSo == null) continue;
                    bool ours = _toBase.Contains(v.Id);
                    if (ours) { v.SendToHospital = false; v.SendToPrison = false; }
                    if (v.PassengersInside <= 0) { if (ours) _toBase.Remove(v.Id); continue; }
                    if (!Enabled.Value || KindOf(v) == 0) continue;
                    if (!(v.CurrentBehaviour is DefaultVehicleBehaviour)) continue;
                    if (!ours && FreeBed(v.Base, KindOf(v)) == null) continue;
                    Admit(v, gm);
                }

                // после загрузки — поставить людей на места
                // (повторяем, пока человек не появится: сразу после загрузки кровати базы ещё могут быть не готовы)
                if (MissionDetailsManager.GBCGDHAAJPB != null)
                {
                    bool missing = false;
                    foreach (Inmate i in _list) if (i.Go == null) { Spawn(i, gm); if (i.Go == null) missing = true; }
                    if (missing && _needSpawn && ++_spawnTries == 30) Log.LogWarning("Медпункт: не нашёл койку/нары для человека из сохранения (кровать убрана?)");
                    if (!missing) { _needSpawn = false; _spawnTries = 0; }
                }

                // выписка и освобождение
                DateTime now = TimeManager.LIEMAMKIPFL;
                for (int n = _list.Count - 1; n >= 0; n--)
                {
                    Inmate i = _list[n];
                    if (now < i.Release) continue;
                    if (i.Go != null) UnityEngine.Object.Destroy(i.Go);
                    _list.RemoveAt(n);
                    int pay = i.Kind == 1 ? _payPatient.Value * i.Days : _payDetaineeDay.Value * i.Days;   // доход за каждый день лечения / содержания
                    try { if (pay > 0 && gm.financeManager != null) gm.financeManager.AddMoney(pay, FinanceType.Other); } catch { }
                    string text = (i.Kind == 1 ? "Пациент выписан из медпункта" : "Задержанный отбыл срок и вышел") + ", доход " + pay;
                    _note(text);
                    try { UIController.SendNotification(i.Kind == 1 ? "Медпункт" : "Изолятор", text, NotificationControl.NGDKINFOEJH.Success, 5f); } catch { }
                    Write(_save);
                }

                // раз в ~20 секунд: койки наших комнат держим «занятыми», чтобы на них не спали сотрудники
                if (++_slow >= 10)
                {
                    _slow = 0;
                    foreach (Base b in gm.baseManager.KHLFNIEJNPK)
                        for (int kind = 1; kind <= 2; kind++)
                            foreach (ILIGCIOCJOC p in Beds(b, kind))
                                if (p.CGMAAEOKHCG == 0) p.BLMBLOKFGMC(FakeHolder, false, null);
                }
            }
            catch (Exception ex) { Log.LogError("Медпункт: " + ex); }
        }

        // переложить пациентов заново (после кнопок «повернуть / выше / ниже» в окне мода)
        public static void Repose()
        {
            GameManager gm = GameManager.GBCGDHAAJPB;
            if (gm == null) return;
            foreach (Inmate i in _list)
            {
                if (i.Kind != 1) continue;
                if (i.Go != null) UnityEngine.Object.Destroy(i.Go);
                i.Go = null;
                Spawn(i, gm);
            }
        }

        // задержанные, которые сейчас стоят в изоляторе базы (для обхода камер охранником)
        public static List<GameObject> Detainees(int baseId)
        {
            List<GameObject> res = new List<GameObject>();
            foreach (Inmate i in _list) if (i.Kind == 2 && i.BaseId == baseId && i.Go != null) res.Add(i.Go);
            return res;
        }

        // ---------- для окна мода ----------
        public static void Stats(GameManager gm, out int patients, out int patientBeds, out int detainees, out int cellBeds, out string next)
        {
            patients = 0; detainees = 0; patientBeds = 0; cellBeds = 0; next = "";
            DateTime soon = DateTime.MaxValue;
            foreach (Inmate i in _list) { if (i.Kind == 1) patients++; else detainees++; if (i.Release < soon) soon = i.Release; }
            try
            {
                if (gm != null && gm.baseManager != null)
                    foreach (Base b in gm.baseManager.KHLFNIEJNPK) { patientBeds += Beds(b, 1).Count; cellBeds += Beds(b, 2).Count; }
                if (soon != DateTime.MaxValue) next = soon.ToString("dd.MM HH:mm");
            }
            catch { }
        }
    }
}
