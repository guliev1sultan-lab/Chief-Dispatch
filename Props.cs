// Часть мода: свои предметы для медпункта и изолятора (3D-модели .glb из папки GSSI_models).
// Предмет = копия родной кровати игры (все её свойства и поведение), у которой видимую модель
// заменяем на свою. Модель грузит встроенный в игру glTFast; красим родным материалом игры.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using BepInEx;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace GSSI.ChiefDispatch
{
    public static class Props
    {
        class Def
        {
            public string Id, File, TitleRu, TitleEn, SourceId;
            public RoomType[] Rooms;
            public int Price;
            public BuildableObjectSO So;
            public bool WallAdd;   // вставка в стену (как окно/дверь), а не предмет на полу
            public GameObject Template;
            public int Step;   // 0 не начато, 1 грузится, 2 готово, 3 ошибка
        }

        static ManualLogSource Log;
        static readonly List<Def> _defs = new List<Def>();
        static readonly Dictionary<string, Def> _byId = new Dictionary<string, Def>();
        static GameObject _holder;
        static CollectionSO _col;
        static float _wallHeight;
        static Material _plainLit;   // обычный материал игры (URP Lit) — от кровати
        public static readonly List<string> BedIds = new List<string> { "bed" };   // что считается местом в медпункте/изоляторе
        public static string Status = "";

        static string Dir { get { return Path.Combine(Paths.PluginPath, "GSSI_models"); } }

        public static void Init(Harmony h, ManualLogSource log)
        {
            Log = log;
            Add("gr_medbed", "medbed.grm", "Медицинская койка", "Hospital bed", "bed", 900, BaseRooms.InfirmaryType);
            Add("gr_bunk", "bunk.grm", "Нары", "Cell bunk", "bed", 400, BaseRooms.CellsType);
            // решётка и сдвижная решётка-дверь — вставки в стену: рисуешь стену комнатой, потом заменяешь участки
            Add("gr_bars", "bars.grm", "Решётка (вместо стены)", "Cell bars (replaces wall)", "window", 150, BaseRooms.CellsType).WallAdd = true;
            Add("gr_gate", "gate.grm", "Решётка-дверь сдвижная", "Sliding cell gate", "door", 300, BaseRooms.CellsType).WallAdd = true;
            // (дорожная разметка и зебра отменены владельцем 16.12.2026)
            try
            {
                MethodInfo getter = AccessTools.PropertyGetter(typeof(BuildableObjectSO), "Prefab");
                h.Patch(getter, null, new HarmonyMethod(typeof(Props), "PrefabPostfix"));
            }
            catch (Exception ex) { Log.LogError("Предметы: не удалось подключиться: " + ex); }
        }

        static Def Add(string id, string file, string ru, string en, string sourceId, int price, params RoomType[] rooms)
        {
            Def d = new Def();
            d.Id = id; d.File = file; d.TitleRu = ru; d.TitleEn = en; d.SourceId = sourceId; d.Price = price; d.Rooms = rooms;
            _defs.Add(d); _byId[id] = d;
            if (sourceId == "bed") BedIds.Add(id);
            return d;
        }

        // игра спрашивает модель предмета — для наших отдаём свою
        public static void PrefabPostfix(BuildableObjectSO __instance, ref GameObject __result)
        {
            if (__instance == null || __instance.id == null) return;
            Def d;
            if (_byId.TryGetValue(__instance.id, out d) && d.Template != null) { __result = d.Template; return; }
            GameObject floor;
            if (BaseRooms.FloorTemplates.TryGetValue(__instance.id, out floor) && floor != null) __result = floor;
        }

        // вызывается из BaseRooms, когда каталог построек известен
        public static void Register(CollectionSO col)
        {
            if (col == null || col.propList == null) return;
            bool ru = RuLang.Enabled == null || RuLang.Enabled.Value;
            FieldInfo menu = AccessTools.Field(typeof(PropSO), "buildingMenuRoomTypes");
            _col = col;
            foreach (Def d in _defs)
            {
                if (!d.WallAdd) continue;
                try
                {
                    if (col.wallAdditionList == null) continue;
                    WallAdditionSO src = null; bool have = false;
                    foreach (WallAdditionSO w in col.wallAdditionList) { if (w == null) continue; if (w.id == d.Id) { d.So = w; have = true; } if (w.id == d.SourceId) src = w; }
                    if (have || src == null) continue;
                    WallAdditionSO so = UnityEngine.Object.Instantiate(src);
                    so.name = ru ? d.TitleRu : d.TitleEn;
                    so.id = d.Id;
                    so.buildingName = so.name;
                    so.price = d.Price;
                    so.unlocked = true; so.unlockViaResearch = "";
                    so.visibleInBuildingMenu = true;
                    so.allowedPrimaryRoomTypes = d.Rooms;
                    if (so.allowedSecondaryRoomTypes != null && so.allowedSecondaryRoomTypes.Length > 0)
                    {
                        List<RoomType> sec = new List<RoomType>(so.allowedSecondaryRoomTypes);
                        foreach (RoomType t in new[] { BaseRooms.InfirmaryType, BaseRooms.CellsType }) if (!sec.Contains(t)) sec.Add(t);
                        so.allowedSecondaryRoomTypes = sec.ToArray();
                    }
                    if (d.SourceId == "window")
                    {   // решётка заменяет участок стены целиком и не пропускает людей
                        so.removeWall = true; so.changeWallTexture = false; so.passage = false; so.passageCustomer = false;
                        so.needsInnerAccess = false; so.needsOuterAccess = false;
                    }
                    so.hideFlags = HideFlags.DontUnloadUnusedAsset;
                    Sprite icon = BaseRooms.LoadIcon(d.Id);
                    if (icon != null) so.previewPicture = icon;
                    col.wallAdditionList.Add(so);
                    d.So = so;
                    Log.LogInfo("Предметы: в меню добавлена вставка в стену «" + so.name + "» (образец " + d.SourceId + ": removeWall=" + src.removeWall + ", passage=" + src.passage + ", changeWallTexture=" + src.changeWallTexture + ")");
                }
                catch (Exception ex) { Log.LogError("Предметы: " + d.Id + ": " + ex); }
            }
            foreach (Def d in _defs)
            {
                if (d.WallAdd) continue;
                try
                {
                    if (d.So != null && col.propList.Contains(d.So as PropSO)) continue;
                    PropSO src = null;
                    foreach (PropSO p in col.propList) { if (p == null) continue; if (p.id == d.Id) d.So = p; if (p.id == d.SourceId) src = p; }
                    if (d.So != null || src == null) continue;
                    PropSO so = UnityEngine.Object.Instantiate(src);
                    so.name = ru ? d.TitleRu : d.TitleEn;
                    so.id = d.Id;
                    so.buildingName = so.name;
                    so.price = d.Price;
                    so.unlocked = true; so.unlockViaResearch = "";
                    so.allowedRoomTypes = d.Rooms;
                    if (d.SourceId == "sidewalk") so.walkable = true;   // по дороге можно ходить и ездить
                    if (menu != null) menu.SetValue(so, d.Rooms);
                    so.hideFlags = HideFlags.DontUnloadUnusedAsset;
                    Sprite icon = BaseRooms.LoadIcon(d.Id);
                    if (icon != null) so.previewPicture = icon;
                    col.propList.Add(so);
                    d.So = so;
                    Log.LogInfo("Предметы: в меню добавлен «" + so.name + "»");
                }
                catch (Exception ex) { Log.LogError("Предметы: " + d.Id + ": " + ex); }
            }
        }

        // каждый кадр из плагина: догружаем модели
        public static void Tick()
        {
            foreach (Def d in _defs)
            {
                if (d.Step >= 2 || d.So == null) continue;
                try
                {
                    string f = Path.Combine(Dir, d.File);
                    if (!File.Exists(f)) { d.Step = 3; Status = "нет файла " + d.File; Log.LogWarning("Предметы: " + Status); continue; }
                    Build(d, f);
                }
                catch (Exception ex) { d.Step = 3; Status = "ошибка модели " + d.File; Log.LogError("Предметы: " + ex); }
            }
        }

        static Bounds LocalBounds(Transform root, Transform sub, out bool any)
        {
            Bounds b = new Bounds(); any = false;
            foreach (MeshFilter mf in sub.GetComponentsInChildren<MeshFilter>(true))
            {
                if (mf.sharedMesh == null) continue;
                Bounds mb = mf.sharedMesh.bounds;
                for (int i = 0; i < 8; i++)
                {
                    Vector3 c = mb.center + Vector3.Scale(mb.extents, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1));
                    Vector3 p = root.InverseTransformPoint(mf.transform.TransformPoint(c));
                    if (!any) { b = new Bounds(p, Vector3.zero); any = true; } else b.Encapsulate(p);
                }
            }
            return b;
        }

        static Color ParseColor(string name, out float smooth, out float metal)
        {
            // имя материала из Blender: gr_RRGGBB_rNN_mNN
            smooth = 0.4f; metal = 0f;
            Color c = new Color(0.8f, 0.8f, 0.8f);
            try
            {
                int i = name.IndexOf("gr_", StringComparison.Ordinal);
                if (i < 0) return c;
                string hex = name.Substring(i + 3, 6);
                c = new Color(int.Parse(hex.Substring(0, 2), NumberStyles.HexNumber) / 255f, int.Parse(hex.Substring(2, 2), NumberStyles.HexNumber) / 255f, int.Parse(hex.Substring(4, 2), NumberStyles.HexNumber) / 255f);
                int r = name.IndexOf("_r", i + 9, StringComparison.Ordinal), m = name.IndexOf("_m", i + 9, StringComparison.Ordinal);
                if (r > 0) smooth = 1f - int.Parse(name.Substring(r + 2, 2)) / 99f;
                if (m > 0) metal = int.Parse(name.Substring(m + 2, 2)) / 99f;
            }
            catch { }
            return c;
        }

        // читаем свою сетку: m <материал> / v x y z nx ny nz / t a b c
        static void LoadGrm(string file, Transform parent, Material baseMat, int layer)
        {
            CultureInfo inv = CultureInfo.InvariantCulture;
            string mat = null;
            List<Vector3> vs = new List<Vector3>(), ns = new List<Vector3>();
            List<int> ts = new List<int>();
            Action flush = delegate
            {
                if (mat == null || vs.Count == 0) return;
                Mesh mesh = new Mesh();
                mesh.name = mat;
                if (vs.Count > 65000) mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
                mesh.SetVertices(vs); mesh.SetNormals(ns); mesh.SetTriangles(ts, 0);
                mesh.RecalculateBounds();
                mesh.hideFlags = HideFlags.DontUnloadUnusedAsset;
                GameObject go = new GameObject(mat);
                go.layer = layer;
                go.transform.SetParent(parent, false);
                go.AddComponent<MeshFilter>().sharedMesh = mesh;
                MeshRenderer mr = go.AddComponent<MeshRenderer>();
                float smooth, metal;
                Color c = ParseColor(mat, out smooth, out metal);
                Material m = baseMat != null ? new Material(baseMat) : new Material(Shader.Find("Universal Render Pipeline/Lit"));
                foreach (string tex in new[] { "_BaseMap", "_MainTex", "_BumpMap", "_NormalMap", "_MetallicGlossMap", "_OcclusionMap", "_DetailAlbedoMap", "_DetailNormalMap" })
                    if (m.HasProperty(tex)) m.SetTexture(tex, null);
                if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", c);
                if (m.HasProperty("_Color")) m.SetColor("_Color", c);
                if (m.HasProperty("_Smoothness")) m.SetFloat("_Smoothness", smooth);
                if (m.HasProperty("_Metallic")) m.SetFloat("_Metallic", metal);
                m.DisableKeyword("_NORMALMAP"); m.DisableKeyword("_METALLICSPECGLOSSMAP"); m.DisableKeyword("_OCCLUSIONMAP");
                m.name = mat; m.hideFlags = HideFlags.DontUnloadUnusedAsset;
                mr.sharedMaterial = m;
                vs.Clear(); ns.Clear(); ts.Clear();
            };
            foreach (string line in File.ReadAllLines(file))
            {
                if (line.Length < 2) continue;
                string[] p = line.Split(' ');
                if (line[0] == 'm') { flush(); mat = p[1]; }
                else if (line[0] == 'v')
                {
                    vs.Add(new Vector3(float.Parse(p[1], inv), float.Parse(p[2], inv), float.Parse(p[3], inv)));
                    ns.Add(new Vector3(float.Parse(p[4], inv), float.Parse(p[5], inv), float.Parse(p[6], inv)));
                }
                else if (line[0] == 't') { ts.Add(int.Parse(p[1])); ts.Add(int.Parse(p[2])); ts.Add(int.Parse(p[3])); }
            }
            flush();
        }

        static void Build(Def d, string file)
        {
            GameObject srcPrefab = null;
            // родная модель кровати (минуя нашу подмену)
            Def tmp = d; string keep = d.So.id;
            d.So.id = d.SourceId; try { srcPrefab = d.So.Prefab; } finally { d.So.id = keep; }
            if (srcPrefab == null) { d.Step = 3; Status = "нет родной модели " + d.SourceId; Log.LogError("Предметы: " + Status); return; }

            if (_holder == null)
            {
                _holder = new GameObject("GSSI_PropTemplates");
                _holder.SetActive(false);
                UnityEngine.Object.DontDestroyOnLoad(_holder);
            }
            GameObject t = UnityEngine.Object.Instantiate(srcPrefab, _holder.transform);
            t.name = d.Id;
            t.transform.localPosition = Vector3.zero; t.transform.localRotation = Quaternion.identity;

            // размеры родной модели, её материал — и прячем её
            bool any;
            Bounds ob = LocalBounds(t.transform, t.transform, out any);
            Material baseMat = null;
            foreach (Renderer r in t.GetComponentsInChildren<Renderer>(true))
            {
                if (baseMat == null && r is MeshRenderer && r.sharedMaterial != null) baseMat = r.sharedMaterial;
                r.enabled = false;
            }
            foreach (MeshFilter mf in t.GetComponentsInChildren<MeshFilter>(true)) mf.sharedMesh = null;
            bool lit = baseMat != null && baseMat.shader != null && baseMat.shader.name == "Universal Render Pipeline/Lit";
            if (lit && _plainLit == null) _plainLit = baseMat;
            if (!lit && _plainLit != null) baseMat = _plainLit;

            // дорожная плитка сделана из тротуара: убираем то, что тянет на неё пешеходов и может мешать машинам
            if (d.SourceId == "sidewalk")
            {
                int removed = 0;
                foreach (Transform ch in t.GetComponentsInChildren<Transform>(true))
                    if (ch != null && ch != t.transform && ch.name == "PersonPathfindingPriority") { UnityEngine.Object.DestroyImmediate(ch.gameObject); removed++; }
                foreach (Collider c in t.GetComponentsInChildren<Collider>(true))
                {
                    string layer = LayerMask.LayerToName(c.gameObject.layer) ?? "";
                    if (layer.IndexOf("ehicle", StringComparison.Ordinal) >= 0 || layer.IndexOf("PersonPathfindingPriority", StringComparison.Ordinal) >= 0) { UnityEngine.Object.DestroyImmediate(c); removed++; }
                }
                if (removed > 0) Log.LogInfo("Предметы: у «" + d.Id + "» убрано лишних частей тротуара: " + removed);
            }

            // наша модель
            GameObject model = new GameObject("gssi_model");
            model.transform.SetParent(t.transform, false);
            LoadGrm(file, model.transform, baseMat, t.layer);

            // подгоняем под родную кровать: длинной стороной вдоль, по центру, на пол, тот же размер
            Bounds nb = LocalBounds(t.transform, model.transform, out any);
            if (d.WallAdd)
            {
                // высота стены игры — по родной стене спальни
                if (_wallHeight <= 0f)
                {
                    _wallHeight = 2.6f;
                    try
                    {
                        foreach (RoomSO r in _col.roomList)
                            if (r != null && r.id == "bedroom" && r.wallSo != null && r.wallSo.Prefab != null)
                            {
                                bool a2; Bounds wb = LocalBounds(r.wallSo.Prefab.transform, r.wallSo.Prefab.transform, out a2);
                                if (a2 && wb.size.y > 1.5f && wb.size.y < 5f) _wallHeight = wb.size.y;
                                Log.LogInfo("Предметы: родная стена " + wb.size.ToString("F2") + ", центр " + wb.center.ToString("F2"));
                            }
                    }
                    catch { }
                }
                // вдоль стены: у нашей модели ширина по X; у образца смотрим, какая ось длиннее
                bool alongZ = any && ob.size.z > ob.size.x * 1.15f;
                model.transform.localRotation = alongZ ? Quaternion.Euler(0f, 90f, 0f) : Quaternion.identity;
                model.transform.localScale = new Vector3(1f, Mathf.Clamp(_wallHeight / 2.35f, 0.8f, 1.7f), 1f);
                model.transform.localPosition = Vector3.zero;
                if (d.SourceId == "window")
                {   // стена под решёткой убрана — людей должна останавливать сама решётка
                    GameObject block = new GameObject("gssi_block");
                    int layer = LayerMask.NameToLayer("Buildable Object With Collision");
                    block.layer = layer >= 0 ? layer : t.layer;
                    block.transform.SetParent(model.transform, false);
                    BoxCollider bc = block.AddComponent<BoxCollider>();
                    bc.center = new Vector3(0f, 1.2f, 0f);
                    bc.size = new Vector3(1.0f, 2.4f, 0.2f);
                }
                Log.LogInfo("Предметы: вставка «" + d.Id + "»: образец " + ob.size.ToString("F2") + " центр " + ob.center.ToString("F2") + (alongZ ? ", повёрнута на 90°" : "") + ", высота стены " + _wallHeight.ToString("F2"));
            }
            else if (d.SourceId == "sidewalk")
            {   // накладка-разметка: без подгонки размера, по центру клетки, чуть выше покрытия
                model.transform.localPosition = new Vector3(ob.center.x, ob.min.y + 0.004f, ob.center.z);
            }
            else if (any && ob.size.x > 0.01f && ob.size.z > 0.01f)
            {
                float oa = Mathf.Max(ob.size.x, ob.size.z) / Mathf.Max(0.01f, Mathf.Min(ob.size.x, ob.size.z));
                float na = Mathf.Max(nb.size.x, nb.size.z) / Mathf.Max(0.01f, Mathf.Min(nb.size.x, nb.size.z));
                if (oa > 1.15f && na > 1.15f && (ob.size.x > ob.size.z) != (nb.size.x > nb.size.z))
                {
                    model.transform.localRotation = Quaternion.Euler(0f, 90f, 0f);
                    nb = LocalBounds(t.transform, model.transform, out any);
                }
                float k = Mathf.Clamp(Mathf.Max(ob.size.x, ob.size.z) / Mathf.Max(nb.size.x, nb.size.z), 0.5f, 2f);
                model.transform.localScale = Vector3.one * k;
                nb = LocalBounds(t.transform, model.transform, out any);
                model.transform.localPosition += new Vector3(ob.center.x - nb.center.x, ob.min.y - nb.min.y, ob.center.z - nb.center.z);
            }
            d.Template = t;
            d.Step = 2;
            Status = "модели готовы";
            Log.LogInfo("Предметы: модель «" + d.Id + "» готова (родная " + ob.size.ToString("F2") + ", материал " + (baseMat != null && baseMat.shader != null ? baseMat.shader.name : "нет") + ")");
        }
    }
}
