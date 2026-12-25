// Часть мода: команды «снаружи» — чтобы помощник мог сохранить игру и загрузить последнее сохранение без владельца.
// Команда = пустой файл в папке BepInEx/plugins/GSSI_cmd:
//   save         — сохранить игру сейчас (имя «GSSI»); когда готово, появится файл saved
//   load_latest  — в главном меню нажать «Продолжить» (последнее сохранение)
using System;
using System.IO;
using System.Reflection;
using BepInEx;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace GSSI.ChiefDispatch
{
    public static class Remote
    {
        static ManualLogSource Log;
        static float _next, _menuSince = -1f;
        static string Dir { get { return Path.Combine(Paths.PluginPath, "GSSI_cmd"); } }

        public static void Init(ManualLogSource log)
        {
            Log = log;
            try { Directory.CreateDirectory(Dir); File.Delete(Path.Combine(Dir, "saved")); File.Delete(Path.Combine(Dir, "save")); } catch { }
        }

        // вызывается каждый кадр, сама себя притормаживает до раза в секунду
        public static void Tick()
        {
            if (Time.unscaledTime < _next) return;
            _next = Time.unscaledTime + 1f;
            try
            {
                string save = Path.Combine(Dir, "save"), load = Path.Combine(Dir, "load_latest");
                bool menu = GlobalState.MainMenu;
                if (File.Exists(save) && !menu && GameManager.GBCGDHAAJPB != null && SaveGameManager.GBCGDHAAJPB != null)
                {
                    File.Delete(save);
                    Log.LogInfo("Команда: сохраняю игру как «GSSI»");
                    UnityMainThreadDispatcher.Instance().StartCoroutine(SaveAndMark());
                }
                if (!File.Exists(load)) { _menuSince = -1f; return; }
                Form form = menu && SaveGameManager.GBCGDHAAJPB != null && GameManager.GBCGDHAAJPB != null ? GlobalUIController.GetForm(typeof(MainMenuForm)) : null;
                if (form == null || !form.IsVisible()) { _menuSince = -1f; return; }
                if (_menuSince < 0f) { _menuSince = Time.unscaledTime; return; }
                if (Time.unscaledTime - _menuSince < 6f) return;     // дать меню полностью появиться
                File.Delete(load);
                _menuSince = -1f;
                System.Collections.Generic.List<Savegame> list = SaveGameManager.GBCGDHAAJPB.GetSaveGameList();
                Savegame last = null;
                foreach (Savegame sg in list)
                    if (sg != null && sg.fileInfo != null && (sg.Meta == null || sg.Meta.playmodeString != "MissionEditorTest")) { last = sg; break; }   // список уже отсортирован: новые первыми
                if (last == null) { Log.LogWarning("Команда: сохранений нет"); return; }
                Log.LogInfo("Команда: загружаю последнее сохранение «" + last.fileInfo.Name + "»");
                SaveGameManager.GBCGDHAAJPB.LoadGame(last.fileInfo, typeof(Save), GameManager.GBCGDHAAJPB.GetCameraObject());
                GlobalUIController.ShowForm(typeof(LoadingForm));
                form.Hide();
            }
            catch (Exception ex) { Log.LogError("Команда: " + ex); }
        }

        static System.Collections.IEnumerator SaveAndMark()
        {
            yield return SaveGameManager.GBCGDHAAJPB.SaveGameAsync(new Save(), "GSSI", false);
            try { File.WriteAllText(Path.Combine(Dir, "saved"), DateTime.Now.ToString("s")); } catch { }
            Log.LogInfo("Команда: игра сохранена");
        }
    }
}
