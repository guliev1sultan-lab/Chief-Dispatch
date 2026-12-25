// Часть мода: новые комнаты базы — «Медпункт» и «Изолятор» в меню построек.
// Шаг 1: комнаты появляются в меню, строятся, в них ставится мебель спальни и ванной.
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using BepInEx;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace GSSI.ChiefDispatch
{
    public static class BaseRooms
    {
        public const string InfirmaryId = "gr_infirmary", CellsId = "gr_cells";
        public static readonly RoomType InfirmaryType = (RoomType)100, CellsType = (RoomType)101;
        static ManualLogSource Log;
        static CollectionSO _col;
        static RoomSO _inf, _cells, _road;
        static bool _failed;
        public static string Status = "ждёт загрузки игры";

        public static void Init(Harmony h, ManualLogSource log)
        {
            Log = log;
            try
            {
                Type t = typeof(BuildableObjectRepository);
                MethodInfo awake = AccessTools.Method(t, "Awake");
                if (awake != null) h.Patch(awake, null, new HarmonyMethod(typeof(BaseRooms), "RepoPostfix"));
                MethodInfo rooms = AccessTools.Method(t, "GetRooms");
                if (rooms != null) h.Patch(rooms, new HarmonyMethod(typeof(BaseRooms), "RepoPrefix"));
                foreach (MethodInfo m in t.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
                    if (m.Name == "GetBuildableObjectData" && m.GetParameters().Length >= 1 && m.GetParameters()[0].ParameterType == typeof(string))
                        h.Patch(m, new HarmonyMethod(typeof(BaseRooms), "LookupPrefix"));
                if (awake == null && rooms == null) { Status = "не найдено меню построек"; Log.LogWarning("Комнаты: " + Status); }
            }
            catch (Exception ex) { Log.LogError("Комнаты: не удалось подключиться: " + ex); }
        }

        public static void LookupPrefix(ref string __0) { if (__0 == "gr_road") __0 = "yard"; }
        public static void RepoPostfix(BuildableObjectRepository __instance) { Ensure(__instance); }
        public static void RepoPrefix(BuildableObjectRepository __instance) { Ensure(__instance); }

        static T[] Append<T>(T[] arr, params T[] add)
        {
            List<T> l = new List<T>(arr ?? new T[0]);
            foreach (T a in add) if (!l.Contains(a)) l.Add(a);
            return l.ToArray();
        }

        static bool Has(RoomType[] arr, RoomType a, RoomType b)
        {
            if (arr == null) return false;
            foreach (RoomType r in arr) if (r == a || r == b) return true;
            return false;
        }

        public static Sprite LoadIcon(string id)
        {
            try
            {
                string f = Path.Combine(Path.Combine(Paths.PluginPath, "GSSI_icons"), id + ".png");
                if (!File.Exists(f)) return null;
                Texture2D t = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                if (!ImageConversion.LoadImage(t, File.ReadAllBytes(f))) return null;
                t.wrapMode = TextureWrapMode.Clamp;
                t.hideFlags = HideFlags.DontUnloadUnusedAsset;
                Sprite s = Sprite.Create(t, new Rect(0, 0, t.width, t.height), new Vector2(0.5f, 0.5f), 100f);
                s.hideFlags = HideFlags.DontUnloadUnusedAsset;
                return s;
            }
            catch (Exception ex) { Log.LogWarning("Комнаты: значок " + id + " не загрузился: " + ex.Message); return null; }
        }

        static RoomSO Make(RoomSO src, string id, string title, RoomType type)
        {
            RoomSO so = UnityEngine.Object.Instantiate(src);
            so.name = title;
            so.id = id;
            so.buildingName = title;
            so.roomType = type;
            so.mustBeUnlocked = false;
            so.unlockViaResearch = "";
            so.unlocked = true;
            so.hideFlags = HideFlags.DontUnloadUnusedAsset;
            Sprite icon = LoadIcon(id);
            if (icon != null) so.previewPicture = icon;
            return so;
        }

        // ---- цвета как в жизни: стены и пол медпункта (светлые) и изолятора (серый бетон) ----
        static readonly Color InfWall = new Color(0.90f, 0.94f, 0.92f), InfFloor = new Color(0.74f, 0.80f, 0.82f);
        static readonly Color CellWall = new Color(0.50f, 0.52f, 0.50f), CellFloor = new Color(0.33f, 0.34f, 0.35f);
        public static readonly Dictionary<string, GameObject> FloorTemplates = new Dictionary<string, GameObject>();
        static GameObject _holder;
        static bool _colored;

        static readonly HashSet<string> _dumped = new HashSet<string>();

        public static Material Paint(Material src, Color c, float smooth)
        {
            if (src == null) return null;
            Material m = new Material(src);
            Shader sh = m.shader;
            System.Text.StringBuilder names = new System.Text.StringBuilder();
            int painted = 0;
            if (sh != null)
            {
                int n = sh.GetPropertyCount();
                for (int k = 0; k < n; k++)
                {
                    string name = sh.GetPropertyName(k);
                    UnityEngine.Rendering.ShaderPropertyType type = sh.GetPropertyType(k);
                    names.Append(name).Append(':').Append(type).Append(' ');
                    string low = name.ToLowerInvariant();
                    if (type == UnityEngine.Rendering.ShaderPropertyType.Color && low.IndexOf("emis") < 0 && low.IndexOf("spec") < 0 && low.IndexOf("outline") < 0)
                    { m.SetColor(name, c); painted++; }
                    else if (type == UnityEngine.Rendering.ShaderPropertyType.Texture && (low == "_basemap" || low == "_maintex" || low == "_bumpmap" || low == "_normalmap" || low == "_metallicglossmap" || low == "_occlusionmap"))
                        m.SetTexture(name, null);
                    else if (low == "_smoothness") m.SetFloat(name, smooth);
                    else if (low == "_metallic") m.SetFloat(name, 0f);
                }
                if (painted == 0)
                {   // у шейдера нет цвета (пол: «Standard Triplanar») — подменяем основную текстуру одноцветной
                    Texture2D solid = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                    solid.SetPixels(new[] { c, c, c, c }); solid.Apply();
                    solid.hideFlags = HideFlags.DontUnloadUnusedAsset;
                    foreach (string tex in new[] { "_Base", "_BaseMap", "_MainTex", "_Map" })
                        if (m.HasProperty(tex)) { m.SetTexture(tex, solid); painted++; }
                    if (m.HasProperty("_Normal_Strength")) m.SetFloat("_Normal_Strength", 0f);
                    if (m.HasProperty("_Smoothness_Multiply")) m.SetFloat("_Smoothness_Multiply", smooth);
                }
                if (_dumped.Add(sh.name)) Log.LogInfo("Шейдер «" + sh.name + "»: покрашено свойств " + painted + "; свойства: " + names);
            }
            m.DisableKeyword("_NORMALMAP"); m.DisableKeyword("_METALLICSPECGLOSSMAP"); m.DisableKeyword("_OCCLUSIONMAP");
            m.hideFlags = HideFlags.DontUnloadUnusedAsset;
            return m;
        }

        static void ColorRoom(RoomSO so, string sourceId, Color wall, Color floor, float floorSmooth, bool paintWalls = true)
        {
            // стены
            if (paintWalls && so.wallMaterial != null)
            {
                so.wallMaterial = Paint(so.wallMaterial, wall, 0.15f);
            }
            // пол: копия родного пола спальни с перекрашенными материалами
            string keep = so.id; GameObject src;
            so.id = sourceId; try { src = so.Prefab; } finally { so.id = keep; }
            if (src == null) { Log.LogWarning("Комнаты: нет родного пола для «" + so.name + "»"); return; }
            if (_holder == null) { _holder = new GameObject("GSSI_RoomTemplates"); _holder.SetActive(false); UnityEngine.Object.DontDestroyOnLoad(_holder); }
            GameObject t = UnityEngine.Object.Instantiate(src, _holder.transform);
            t.name = so.id;
            Dictionary<Material, Material> done = new Dictionary<Material, Material>();
            int n = 0;
            foreach (Renderer r in t.GetComponentsInChildren<Renderer>(true))
            {
                Material[] arr = r.sharedMaterials;
                for (int i = 0; i < arr.Length; i++)
                {
                    if (arr[i] == null) continue;
                    Material m;
                    if (!done.TryGetValue(arr[i], out m)) { m = Paint(arr[i], floor, floorSmooth); done[arr[i]] = m; }
                    arr[i] = m; n++;
                }
                r.sharedMaterials = arr;
            }
            FloorTemplates[so.id] = t;
            Log.LogInfo("Комнаты: пол «" + so.name + "» перекрашен (материалов " + n + ")");
        }

        // из плагина, каждый кадр, пока не покрасим (родной пол подгружается не сразу)
        public static void Tick()
        {
            if (_colored || _failed || _inf == null || _cells == null) return;
            _colored = true;
            try
            {
                ColorRoom(_inf, "bedroom", InfWall, InfFloor, 0.45f);
                ColorRoom(_cells, "bedroom", CellWall, CellFloor, 0.08f);
            }
            catch (Exception ex) { Log.LogError("Комнаты (цвета): " + ex); }
        }

        static void Ensure(BuildableObjectRepository repo)
        {
            if (_failed || repo == null) return;
            try
            {
                if (_col != null && _inf != null && _col.roomList != null && _col.roomList.Contains(_inf)) return;
                FieldInfo f = AccessTools.Field(typeof(BuildableObjectRepository), "modelDataCollection");
                CollectionSO col = f != null ? f.GetValue(repo) as CollectionSO : null;
                if (col == null || col.roomList == null) return;
                Props.Register(col);

                RoomSO src = null, yard = null;
                foreach (RoomSO r in col.roomList)
                {
                    if (r == null) continue;
                    if (r.id == InfirmaryId) _inf = r;
                    if (r.id == CellsId) _cells = r;
                    if (r.id == "gr_road") _road = r;
                    if (r.id == "yard") yard = r;
                    if (r.roomType == RoomType.Bedroom && src == null) src = r;
                }
                if (_inf != null && _cells != null) { _col = col; return; }
                if (src == null) { _failed = true; Status = "в игре не найдена спальня-образец"; Log.LogWarning("Комнаты: " + Status); return; }

                Dump(col);

                bool ru = RuLang.Enabled == null || RuLang.Enabled.Value;
                _inf = Make(src, InfirmaryId, ru ? "Медпункт" : "Infirmary", InfirmaryType);
                _cells = Make(src, CellsId, ru ? "Изолятор" : "Holding cells", CellsType);
                col.roomList.Add(_inf);
                col.roomList.Add(_cells);

                // мебель спальни и ванной можно ставить и в наших комнатах
                FieldInfo menu = AccessTools.Field(typeof(PropSO), "buildingMenuRoomTypes");
                int props = 0, walls = 0;
                if (col.propList != null)
                    foreach (PropSO p in col.propList)
                    {
                        if (p == null) continue;
                        if (!Has(p.allowedRoomTypes, RoomType.Bedroom, RoomType.Bathroom)) continue;
                        p.allowedRoomTypes = Append(p.allowedRoomTypes, InfirmaryType, CellsType);
                        RoomType[] m = menu != null ? menu.GetValue(p) as RoomType[] : null;
                        if (m != null && m.Length > 0 && Has(m, RoomType.Bedroom, RoomType.Bathroom)) menu.SetValue(p, Append(m, InfirmaryType, CellsType));
                        if (p.differentRoomTypesForAccessPoints != null && p.differentRoomTypesForAccessPoints.Length > 0 && Has(p.differentRoomTypesForAccessPoints, RoomType.Bedroom, RoomType.Bathroom))
                            p.differentRoomTypesForAccessPoints = Append(p.differentRoomTypesForAccessPoints, InfirmaryType, CellsType);
                        props++;
                    }
                // дополнительно: шкафчик и лавка
                if (col.propList != null)
                    foreach (PropSO p in col.propList)
                    {
                        if (p == null || p.id == null) continue;
                        RoomType[] add = null;
                        if (p.id == "locker") add = new[] { InfirmaryType };
                        else if (p.id == "bench") add = new[] { InfirmaryType, CellsType };
                        else if (p.id == "workingtable") add = new[] { InfirmaryType, CellsType };   // пост охранника: стол с компьютером
                        if (add == null) continue;
                        p.allowedRoomTypes = Append(p.allowedRoomTypes, add);
                        RoomType[] m2 = menu != null ? menu.GetValue(p) as RoomType[] : null;
                        if (m2 != null && m2.Length > 0) menu.SetValue(p, Append(m2, add));
                        props++;
                    }
                // двери и окна — как у спальни
                if (col.wallAdditionList != null)
                    foreach (WallAdditionSO w in col.wallAdditionList)
                    {
                        if (w == null) continue;
                        bool any = false;
                        if (Has(w.allowedPrimaryRoomTypes, RoomType.Bedroom, RoomType.Bathroom)) { w.allowedPrimaryRoomTypes = Append(w.allowedPrimaryRoomTypes, InfirmaryType, CellsType); any = true; }
                        if (Has(w.allowedSecondaryRoomTypes, RoomType.Bedroom, RoomType.Bedroom)) { w.allowedSecondaryRoomTypes = Append(w.allowedSecondaryRoomTypes, InfirmaryType, CellsType); any = true; }
                        if (any) walls++;
                    }
                _col = col;
                Status = "комнаты добавлены (предметов " + props + ", дверей/окон " + walls + ")";
                Log.LogInfo("Комнаты: " + Status);
            }
            catch (Exception ex) { _failed = true; Status = "ошибка (см. журнал)"; Log.LogError("Комнаты: " + ex); }
        }

        // ---- разовая выгрузка: какие комнаты/предметы есть в игре и их значки (чтобы нарисовать свои в том же стиле) ----
        static string Types(RoomType[] a)
        {
            if (a == null) return "";
            List<string> l = new List<string>();
            foreach (RoomType r in a) l.Add(r.ToString());
            return string.Join(",", l.ToArray());
        }

        static void SavePng(Sprite s, string path)
        {
            if (s == null || s.texture == null) return;
            Texture2D src = s.texture;
            RenderTexture rt = RenderTexture.GetTemporary(src.width, src.height, 0, RenderTextureFormat.ARGB32);
            RenderTexture prev = RenderTexture.active;
            try
            {
                Graphics.Blit(src, rt);
                RenderTexture.active = rt;
                Rect r = s.textureRect;
                Texture2D t = new Texture2D((int)r.width, (int)r.height, TextureFormat.RGBA32, false);
                t.ReadPixels(new Rect(r.x, src.height - r.y - r.height, r.width, r.height), 0, 0);
                t.Apply();
                File.WriteAllBytes(path, ImageConversion.EncodeToPNG(t));
                UnityEngine.Object.Destroy(t);
            }
            finally { RenderTexture.active = prev; RenderTexture.ReleaseTemporary(rt); }
        }

        static void Dump(CollectionSO col)
        {
            try
            {
                string dir = Path.Combine(Paths.PluginPath, "GSSI_dump");
                if (Directory.Exists(dir)) return;
                Directory.CreateDirectory(dir);
                StringBuilder sb = new StringBuilder("ROOMS id\tname\tbuildingName\troomType\tprice\tmustBeUnlocked\n");
                foreach (RoomSO r in col.roomList)
                {
                    if (r == null) continue;
                    sb.Append(r.id).Append('\t').Append(r.name).Append('\t').Append(r.buildingName).Append('\t').Append(r.roomType).Append('\t').Append(r.price).Append('\t').Append(r.mustBeUnlocked).Append('\n');
                    try { SavePng(r.previewPicture, Path.Combine(dir, "room_" + r.id + ".png")); } catch (Exception ex) { sb.Append("  png: ").Append(ex.Message).Append('\n'); }
                }
                sb.Append("\nPROPS id\tname\tbuildingName\tprice\twidth\tlength\tallowedRoomTypes\n");
                if (col.propList != null)
                    foreach (PropSO p in col.propList)
                    {
                        if (p == null) continue;
                        sb.Append(p.id).Append('\t').Append(p.name).Append('\t').Append(p.buildingName).Append('\t').Append(p.price).Append('\t').Append(p.width).Append('\t').Append(p.length).Append('\t').Append(Types(p.allowedRoomTypes)).Append('\n');
                        try { SavePng(p.previewPicture, Path.Combine(dir, "prop_" + p.id + ".png")); } catch { }
                    }
                sb.Append("\nWALLADDITIONS id\tname\tprimary\tsecondary\n");
                if (col.wallAdditionList != null)
                    foreach (WallAdditionSO w in col.wallAdditionList)
                        if (w != null) sb.Append(w.id).Append('\t').Append(w.name).Append('\t').Append(Types(w.allowedPrimaryRoomTypes)).Append('\t').Append(Types(w.allowedSecondaryRoomTypes)).Append('\n');
                File.WriteAllText(Path.Combine(dir, "building.tsv"), sb.ToString(), new UTF8Encoding(false));
            }
            catch (Exception ex) { Log.LogWarning("Комнаты: выгрузка не удалась: " + ex.Message); }
        }
    }
}
