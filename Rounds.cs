// Часть мода: охранник изолятора время от времени встаёт из-за стола, заходит в камеру и бьёт задержанного.
// Сделано своим «поведением» сотрудника (как у игры: еда, туалет, сон): дойти до задержанного → бить несколько секунд → вернуться к работе.
using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace GSSI.ChiefDispatch
{
    public class GuardRoundBehaviour : EmployeeBehaviour<EmptyEmployeeBehaviourData>
    {
        protected override string HMIFNFGLECK() { return RuLang.Enabled == null || RuLang.Enabled.Value ? "в камере у задержанных" : "inside the cell"; }

        protected override IBehaviourState[] ICMLDICLALF() { return new IBehaviourState[] { new GuardRoundState() }; }
    }

    public class GuardRoundState : BehaviourState<IEmployeeBehaviour, EmptyStateData>
    {
        Rounds.Job _job;
        bool _arrived, _done;
        float _deadline, _until;

        public override void PAJIOJHCAKF()
        {
            try
            {
                Employee e = PIDCNGNPHDC;
                if (e == null || !Rounds.Jobs.TryGetValue(e.OBHPAKBCHKN, out _job) || _job.Inmate == null) { Finish(); return; }
                _deadline = Time.unscaledTime + 150f;
                Vector3 to = _job.Inmate.transform.position;
                Vector3 from = e.OEHBFAMMIJJ;
                Vector3 dir = from - to; dir.y = 0f;
                dir = dir.sqrMagnitude > 0.01f ? dir.normalized : Vector3.forward;
                Vector3 side = new Vector3(-dir.z, 0f, dir.x);
                Vector3[] spots = { to + dir * 0.8f, to + side * 0.8f, to - side * 0.8f, to - dir * 0.8f };
                bool ok = false;
                foreach (Vector3 s in spots)
                    if (e.DKFEAJEKHPN(s, Vector3.negativeInfinity, false, 150, false, true, PathFindingManager.DFFNNOMOLKH.Employee, Arrived)) { _job.Spot = s; ok = true; break; }
                if (!ok) { Rounds.Fail(e, "в камеру нет прохода (нужна дверь камеры)"); Finish(); }
            }
            catch (Exception ex) { Rounds.Error(ex); Finish(); }
        }

        void Arrived()
        {
            if (_arrived || _done) return;
            _arrived = true;
            try
            {
                Employee e = PIDCNGNPHDC;
                GameObject body = e != null ? e.BPFHDFDJFGB : null;
                if (body == null || _job == null || _job.Inmate == null) { Finish(); return; }
                _until = Time.unscaledTime + Rounds.Seconds;
                Puncher p = body.GetComponent<Puncher>();
                if (p == null) p = body.AddComponent<Puncher>();
                p.Begin(_job.Inmate);
                Rounds.Started(e);
            }
            catch (Exception ex) { Rounds.Error(ex); Finish(); }
        }

        // игра вызывает это несколько раз в секунду
        public override void EFGKPJJDIHP()
        {
            if (_done) return;
            try
            {
                Employee e = PIDCNGNPHDC;
                if (_job == null || _job.Inmate == null || e == null) { Finish(); return; }
                if (!_arrived)
                {
                    Vector3 d = e.OEHBFAMMIJJ - _job.Spot; d.y = 0f;
                    if (d.sqrMagnitude < 0.35f * 0.35f) Arrived();
                    else if (Time.unscaledTime > _deadline) { Rounds.Fail(e, "не дошёл до камеры"); Finish(); }
                }
                else if (Time.unscaledTime > _until) Finish();
            }
            catch (Exception ex) { Rounds.Error(ex); Finish(); }
        }

        void Finish()
        {
            if (_done) return;
            _done = true;
            Cleanup();
            try { OABPMKLKODB(); } catch (Exception ex) { Rounds.Error(ex); }   // вернуться к обычной работе (игра сама посадит за стол)
        }

        void Cleanup()
        {
            try
            {
                Employee e = PIDCNGNPHDC;
                if (e != null)
                {
                    Rounds.Jobs.Remove(e.OBHPAKBCHKN);
                    GameObject body = e.BPFHDFDJFGB;
                    Puncher p = body != null ? body.GetComponent<Puncher>() : null;
                    if (p != null) p.End();
                }
            }
            catch { }
        }

        public override void FBKAELFBGLC() { _done = true; Cleanup(); }   // поведение прервали (голод, сон, увольнение)
        public override void LLHLEADANAJ() { }
        protected override void ELKBDCJKLPJ(EmptyStateData d) { }
        protected override void OOHJPCALGOC(EmptyStateData d) { }
    }

    // Движения: охранник поворачивается к задержанному и бьёт; задержанный вздрагивает.
    public class Puncher : MonoBehaviour
    {
        static readonly int Fighting = Animator.StringToHash("Fighting");
        static readonly int Standing = Animator.StringToHash("Standing");
        GameObject _victim;
        Animator _anim;
        Transform _rArm, _lArm, _rFore, _lFore, _spine;
        bool _native, _on;
        float _t0;
        Vector3 _victimPos;

        public void Begin(GameObject victim)
        {
            _victim = victim; _on = true; _t0 = Time.unscaledTime;
            _victimPos = victim.transform.localPosition;
            _anim = GetComponentInChildren<Animator>();
            _native = false;
            try
            {
                if (_anim != null)
                {
                    if (_anim.HasState(0, Fighting)) { _anim.CrossFadeInFixedTime(Fighting, 0.2f, 0); _native = true; }
                    else if (_anim.isHuman)
                    {
                        _rArm = _anim.GetBoneTransform(HumanBodyBones.RightUpperArm); _lArm = _anim.GetBoneTransform(HumanBodyBones.LeftUpperArm);
                        _rFore = _anim.GetBoneTransform(HumanBodyBones.RightLowerArm); _lFore = _anim.GetBoneTransform(HumanBodyBones.LeftLowerArm);
                        _spine = _anim.GetBoneTransform(HumanBodyBones.Spine);
                    }
                }
                Rounds.AnimInfo(_anim, _native, _rArm != null);
                MissionDetailsManager.SetPersonPose(victim, PersonPose.Scared);
            }
            catch (Exception ex) { Rounds.Error(ex); }
        }

        public void End()
        {
            if (!_on) return;
            _on = false;
            try
            {
                if (_native && _anim != null && _anim.HasState(0, Standing)) _anim.CrossFadeInFixedTime(Standing, 0.2f, 0);
                if (_victim != null)
                {
                    _victim.transform.localPosition = _victimPos;
                    MissionDetailsManager.SetPersonPose(_victim, PersonPose.Handcuffed);
                }
            }
            catch { }
            _victim = null;
            Destroy(this);
        }

        void LateUpdate()
        {
            if (!_on || _victim == null) return;
            Vector3 dir = _victim.transform.position - transform.position; dir.y = 0f;
            if (dir.sqrMagnitude < 0.0001f) return;
            dir.Normalize();
            transform.rotation = Quaternion.Slerp(transform.rotation, Quaternion.LookRotation(dir), 0.25f);

            float t = (Time.unscaledTime - _t0) * 1.8f;          // ударов в секунду
            int n = (int)t;
            float k = Mathf.Sin((t - n) * Mathf.PI);              // 0 → 1 → 0 за один удар
            k = k * k;
            if (!_native && _rArm != null && _lArm != null)
            {
                Vector3 right = transform.right;
                bool rightHand = (n & 1) == 0;
                Transform arm = rightHand ? _rArm : _lArm, fore = rightHand ? _rFore : _lFore;
                Transform other = rightHand ? _lArm : _rArm, otherFore = rightHand ? _lFore : _rFore;
                arm.rotation = Quaternion.AngleAxis(-35f - 55f * k, right) * arm.rotation;          // рука вперёд
                if (fore != null) fore.rotation = Quaternion.AngleAxis(-70f * (1f - k), right) * fore.rotation;   // согнута → выпрямляется
                other.rotation = Quaternion.AngleAxis(-35f, right) * other.rotation;               // вторая рука в стойке
                if (otherFore != null) otherFore.rotation = Quaternion.AngleAxis(-80f, right) * otherFore.rotation;
                if (_spine != null) _spine.rotation = Quaternion.AngleAxis(12f * k, right) * _spine.rotation;   // корпус подаётся вперёд
            }
            // задержанный вздрагивает от удара
            Transform vp = _victim.transform.parent;
            _victim.transform.localPosition = _victimPos + (vp != null ? vp.InverseTransformDirection(dir) : dir) * (0.06f * k);
        }

        void OnDisable() { if (_on) End(); }
    }

    public static class Rounds
    {
        public class Job { public GameObject Inmate; public Vector3 Spot; }

        public static ConfigEntry<bool> Enabled;
        static ConfigEntry<int> _every, _seconds;
        public static readonly Dictionary<int, Job> Jobs = new Dictionary<int, Job>();
        static readonly Dictionary<int, DateTime> _next = new Dictionary<int, DateTime>();   // по базам: когда следующий заход
        static ManualLogSource Log;
        static Action<string> _note;
        static MethodInfo _switch;
        static bool _animLogged;
        public static int Count;
        public static string Last = "";

        public static float Seconds { get { return _seconds != null ? Mathf.Clamp(_seconds.Value, 3, 60) : 9f; } }

        public static void Init(Harmony h, ConfigFile cfg, ManualLogSource log, Action<string> note)
        {
            Log = log; _note = note;
            Enabled = cfg.Bind("Wards", "GuardBeating", true, "Охранник изолятора время от времени заходит в камеру и бьёт задержанных");
            _every = cfg.Bind("Wards", "GuardBeatingEveryMinutes", 120, "Как часто (игровых минут, в среднем) охранник заходит в камеру");
            _seconds = cfg.Bind("Wards", "GuardBeatingSeconds", 9, "Сколько секунд бьёт");
            try
            {
                // в сохранение наше поведение не пишем (без мода игра его не поймёт): записываем «обычное»
                MethodInfo save = AccessTools.Method(typeof(Employee), "GFFMPHNLLNH");
                if (save != null) h.Patch(save, null, new HarmonyMethod(typeof(Rounds), "SavePostfix"));
                else Log.LogWarning("Обход камер: защита сохранения не подключена");
            }
            catch (Exception ex) { Log.LogError("Обход камер: " + ex); }
        }

        public static void SavePostfix(EmployeeSaveData __result)
        {
            if (__result == null || __result.currentBehaviour != "GuardRoundBehaviour") return;
            __result.currentBehaviour = "DefaultEmployeeBehaviour";
            __result.currentBehaviourData = "{}";
            __result.currentBehaviourDataType = "EmptyEmployeeBehaviourData";
            __result.currentBehaviourState = "DefaultEmployeeState";
            __result.currentStateData = "{}";
            __result.currentStateDataType = "DefaultEmployeeStateData";
        }

        public static void Error(Exception ex) { if (Log != null) Log.LogError("Обход камер: " + ex); }

        public static void Fail(Employee e, string why)
        {
            Last = "не вышло: " + why;
            if (Log != null) Log.LogInfo("Обход камер: охранник " + e.OBHPAKBCHKN + " — " + why);
        }

        public static void Started(Employee e)
        {
            Count++;
            Last = "охранник зашёл в камеру (" + TimeManager.LIEMAMKIPFL.ToString("HH:mm") + ")";
            if (Log != null) Log.LogInfo("Обход камер: охранник " + e.OBHPAKBCHKN + " бьёт задержанного");
            if (_note != null) _note("Охранник изолятора зашёл в камеру к задержанному");
        }

        public static void AnimInfo(Animator a, bool native, bool bones)
        {
            if (_animLogged || Log == null) return;
            _animLogged = true;
            Log.LogInfo("Обход камер: движения — " + (a == null ? "аниматора нет" : native ? "родная «драка»" : bones ? "свои удары (кости рук)" : "костей нет, только поворот"));
        }

        static bool AtDesk(Employee e)
        {
            IEmployeeBehaviour b = e.GNLJFMMNOJA;
            if (b == null) return false;
            string n = b.GetType().Name;
            if (n == "DefaultEmployeeBehaviour") return true;
            if (n != "CallHandlingBehaviour") return false;
            IBehaviourState s = b.OKLMBGMGKGO;
            return s != null && s.GetType().Name == "UseWorkingTableState";
        }

        // вызывается раз в ~2 секунды
        public static void Tick(GameManager gm)
        {
            if (Enabled == null || !Enabled.Value || gm == null || gm.employeeManager == null || gm.baseManager == null) return;
            try
            {
                DateTime now = TimeManager.LIEMAMKIPFL;
                foreach (Base b in gm.baseManager.KHLFNIEJNPK)
                {
                    if (b == null) continue;
                    int baseId = b.Id;
                    List<GameObject> inmates = Wards.Detainees(baseId);
                    DateTime at;
                    if (inmates.Count == 0) { _next.Remove(baseId); continue; }
                    if (!_next.TryGetValue(baseId, out at) || at > now.AddMinutes(_every.Value * 3)) { _next[baseId] = Plan(now); continue; }
                    if (now < at) continue;
                    bool busy = false;
                    Employee guard = null;
                    foreach (Employee e in gm.employeeManager.JDDNGECDDBE)
                    {
                        if (!(e is CellGuard) || e.BMLCHKHOLLC || e.LFEOKJBJDJN != baseId) continue;
                        if (Jobs.ContainsKey(e.OBHPAKBCHKN)) { busy = true; break; }
                        if (guard == null && e.BPFHDFDJFGB != null && AtDesk(e)) guard = e;
                    }
                    if (busy) continue;
                    if (guard == null) { _next[baseId] = now.AddMinutes(10); continue; }   // все заняты — попробуем позже
                    _next[baseId] = Plan(now);
                    Send(guard, inmates[UnityEngine.Random.Range(0, inmates.Count)]);
                }
            }
            catch (Exception ex) { Error(ex); }
        }

        static DateTime Plan(DateTime now)
        {
            int m = Mathf.Max(10, _every.Value);
            return now.AddMinutes(UnityEngine.Random.Range(m * 0.6f, m * 1.4f));
        }

        // «сходи сейчас» — кнопка в окне мода
        public static void Now() { _next.Clear(); _force = true; }
        static bool _force;

        public static void TickForce(GameManager gm)
        {
            if (!_force) return;
            _force = false;
            DateTime now = TimeManager.LIEMAMKIPFL;
            foreach (Base b in gm.baseManager.KHLFNIEJNPK) if (b != null) _next[b.Id] = now;
        }

        static void Send(Employee guard, GameObject inmate)
        {
            IEmployeeBehaviour cur = guard.GNLJFMMNOJA;
            if (cur == null) return;
            if (_switch == null || _switch.DeclaringType == null || !_switch.DeclaringType.IsAssignableFrom(cur.GetType()))
                _switch = AccessTools.Method(cur.GetType(), "HHLJCHHPIDG", new[] { typeof(IEmployeeBehaviour), typeof(Action) });
            if (_switch == null) { Fail(guard, "игра обновилась: нет переключателя поведения"); return; }
            Job j = new Job(); j.Inmate = inmate;
            Jobs[guard.OBHPAKBCHKN] = j;
            _switch.Invoke(cur, new object[] { new GuardRoundBehaviour(), null });
        }
    }
}
