using System;
using System.IO;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;

namespace WceHardBan
{
    /// <summary>
    /// 房间名功能（内置版）：默认房间名 + 彩色房间名。
    /// 不再依赖外部 WCE.RoomName 模块；所有改动都在 HardBan 本体里。
    /// 彩色名是服务端房间名的一部分（写 &lt;color&gt; 标签），因此本机、房间设置、公共池列表都能看到。
    /// </summary>
    internal static class RoomNameFeature
    {
        internal const int MaxNameChars = 48;

        const string FieldName = "wce.hardban.roomname";

        static Harmony _h;
        static FieldInfo _roomItemNameField;
        static FieldInfo _panelNameInputField;
        static RoomSettingPanel _panel;
        static Room _roomRef;

        static bool _armedCreate;
        static float _armedAt;

        static string _edit = "";
        static bool _editLoaded;
        static bool _dirty;
        static Room _submitting;
        static float _dirtyAt;

        static bool _captured;
        static float _hostAt;
        static float _panelCheckAt;
        static string _appliedName = "";
        static string _pendingName;
        static float _pendingAt;
        static float _retryAt;

        internal static void Boot(string configDir)
        {
            MigrateLegacy(configDir);
            _appliedName = Sw.RoomNameDefault ?? "";
            _pendingName = _appliedName;
        }

        /// <summary>把旧 WCE.RoomName 模块的配置搬进 HardBan flags，避免升级后默认名丢失。</summary>
        static void MigrateLegacy(string configDir)
        {
            try
            {
                if (Sw.RoomNameKeySeen || !string.IsNullOrEmpty(Sw.RoomNameDefault)) return;
                if (string.IsNullOrEmpty(configDir)) return;

                string parent = Path.GetDirectoryName(configDir);
                if (string.IsNullOrEmpty(parent)) return;
                string legacy = Path.Combine(parent, "wce.roomname", "roomname.txt");
                if (!File.Exists(legacy)) return;

                bool migrated = false;
                foreach (var raw in File.ReadAllLines(legacy))
                {
                    var line = (raw ?? "").Trim();
                    if (line.Length == 0 || line[0] == '#') continue;
                    int i = line.IndexOf('=');
                    if (i <= 0) continue;
                    string key = line.Substring(0, i).Trim().ToLowerInvariant();
                    string val = line.Substring(i + 1).Trim();
                    if (key == "default" && val.Length > 0)
                    {
                        Sw.RoomNameDefault = Clamp(val);
                        migrated = true;
                    }
                    else if (key == "rainbow")
                    {
                        Sw.RoomNameRainbow = val == "1";
                        migrated = true;
                    }
                }
                if (migrated)
                {
                    Sw.Save();
                    Debug.Log("[HardBan] 已从旧房间名模块迁移配置：默认="
                        + (Sw.RoomNameDefault.Length == 0 ? "(空)" : Sw.RoomNameDefault)
                        + "，彩色=" + Sw.RoomNameRainbow);
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning("[HardBan] 迁移旧房间名配置失败：" + e.Message);
            }
        }

        internal static void Install()
        {
            if (_h != null) return;
            try
            {
                _h = new Harmony("wce.hardban.roomname");
                _roomItemNameField = typeof(RoomItem).GetField("mNameTxt", BindingFlags.Instance | BindingFlags.NonPublic);
                _panelNameInputField = typeof(RoomSettingPanel).GetField("mRoomNameInput", BindingFlags.Instance | BindingFlags.NonPublic);

                PatchMethod(typeof(UILoginView), "OnCreateGameBtnClick", prefix: nameof(OnCreateGame_Prefix));
                PatchMethod(typeof(NetManager), "SetRoomName", prefix: nameof(SetRoomName_Prefix), paramCount: 1);
                PatchMethod(typeof(SteamLobbyRoomClient), "BuildRoomPayload", postfix: nameof(BuildRoomPayload_Postfix), paramCount: 1);
                PatchMethod(typeof(SteamLobbyRoomClient), "BuildUpdateRoomPayload", postfix: nameof(BuildUpdateRoomPayload_Postfix), paramCount: 6);
                PatchMethod(typeof(RoomItem), "SetData", postfix: nameof(RoomItemSetData_Postfix), paramCount: 1);
                PatchMethod(typeof(RoomSettingPanel), "RefreshRoomData", postfix: nameof(SyncNameInput_Postfix), paramCount: 0);
                PatchMethod(typeof(RoomSettingPanel), "RestorePendingRoomSettingsControls", postfix: nameof(SyncNameInput_Postfix), paramCount: 0);
                PatchMethod(typeof(RoomSettingPanel), "OnChangeRoomName", prefix: nameof(OnChangeRoomName_Prefix), paramCount: 1);
                PatchMethod(typeof(RoomManager), "SubmitRoomSettingsAsync", prefix: nameof(SubmitRoomSettings_Prefix), paramCount: 3);

                Debug.Log("[HardBan] 房间名功能已内置：默认名 + 服务端彩色名");
            }
            catch (Exception e)
            {
                Debug.LogWarning("[HardBan] 房间名功能安装失败：" + e);
            }
        }

        static void PatchMethod(Type type, string name, string prefix = null, string postfix = null, int paramCount = -1)
        {
            try
            {
                MethodInfo mi = null;
                var methods = type.GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                foreach (var m in methods)
                {
                    if (m.Name != name) continue;
                    if (paramCount >= 0 && m.GetParameters().Length != paramCount) continue;
                    mi = m;
                    break;
                }
                if (mi == null)
                {
                    Debug.LogWarning("[HardBan] 房间名找不到方法 " + type.Name + "." + name);
                    return;
                }
                var pre = prefix == null ? null : new HarmonyMethod(typeof(RoomNameFeature).GetMethod(prefix, BindingFlags.Static | BindingFlags.NonPublic));
                var post = postfix == null ? null : new HarmonyMethod(typeof(RoomNameFeature).GetMethod(postfix, BindingFlags.Static | BindingFlags.NonPublic));
                _h.Patch(mi, pre, post);
            }
            catch (Exception e)
            {
                Debug.LogWarning("[HardBan] 房间名补丁 " + type.Name + "." + name + " 失败：" + e.Message);
            }
        }

        // ---------- 每帧：配置落盘、开房后读一次实际房名、输入框停手后实时改名 ----------

        internal static void Tick()
        {
            FlushDirty();
            CaptureTick();
            RenameTick();
            EnsurePanelOverlay();
        }

        internal static void Flush() { if (_dirty) { Sw.Save(); _dirty = false; } }

        static void FlushDirty()
        {
            if (!_dirty) return;
            if (Time.unscaledTime - _dirtyAt < 0.6f) return;
            _dirty = false;
            Sw.Save();
        }

        static void CaptureTick()
        {
            try
            {
                var rm = MonoSingletonT<RoomManager>.IsSingletonActive() ? MonoSingletonT<RoomManager>.Instance : null;
                var room = rm != null ? rm.CurrentRoom : null;
                if (!ReferenceEquals(room, _roomRef))
                {
                    _roomRef = room;
                    _submitting = null;
                    _captured = false;
                    _hostAt = 0f;
                    _retryAt = 0f;
                }

                bool host = false;
                try
                {
                    var nm = MonoSingletonT<NetManager>.Instance;
                    host = nm != null && nm.IsHost() && room != null;
                }
                catch { }

                if (!host)
                {
                    _captured = false;
                    _hostAt = 0f;
                    return;
                }
                if (_captured) return;
                if (_hostAt <= 0f) _hostAt = Time.unscaledTime;
                if (Time.unscaledTime - _hostAt < 1.5f) return;
                _captured = true;

                string pending = null;
                if (rm != null) pending = rm.PendingRoomName;
                if (string.IsNullOrWhiteSpace(pending))
                {
                    var nm = MonoSingletonT<NetManager>.Instance;
                    if (nm != null) pending = nm.RoomName;
                }

                var plain = Clamp(RoomNameText.Strip(pending));
                if (!_dirty && plain.Length > 0 && plain != Sw.RoomNameDefault)
                {
                    Sw.RoomNameDefault = plain;
                    Sw.Save();
                    SyncEdit();
                    Debug.Log("[HardBan] 开房后读取房间名：" + plain);
                }
                _appliedName = plain;
                _pendingName = plain;
                _retryAt = 0f;
            }
            catch { }
        }

        static void RenameTick()
        {
            string name = Sw.RoomNameDefault ?? "";
            if (name == _appliedName)
            {
                _pendingName = name;
                return;
            }
            if (name != _pendingName)
            {
                _pendingName = name;
                _pendingAt = Time.unscaledTime;
                return;
            }
            if (Time.unscaledTime - _pendingAt < 0.65f) return;
            if (Time.unscaledTime < _retryAt) return;

            if (TryRenameCurrentRoom(name))
            {
                _appliedName = name;
                _retryAt = 0f;
            }
            else
            {
                _retryAt = Time.unscaledTime + 2f;
            }
        }

        // ---------- UI：和原模块完全一样的一行 ----------

        internal static void DrawRow()
        {
            if (!_editLoaded)
            {
                _editLoaded = true;
                _edit = Sw.RoomNameDefault ?? "";
            }

            GUILayout.BeginHorizontal();

            GUILayout.Label("默认房间名", PaperTheme.RowTitle, GUILayout.Width(102f), GUILayout.Height(36f));

            GUI.SetNextControlName(FieldName);
            string typed = GUILayout.TextField(_edit ?? "", MaxNameChars, PaperTheme.Input, GUILayout.Height(36f));
            if (typed != _edit)
            {
                _edit = typed;
                Sw.RoomNameDefault = Clamp(RoomNameText.Strip(typed));
                _dirty = true;
                _dirtyAt = Time.unscaledTime;
                PreviewCurrentRoomName(Sw.RoomNameDefault);
            }

            var caption = Sw.RoomNameRainbow ? "彩色房名已开" : "彩色房名已关";
            if (GUILayout.Button(caption, Sw.RoomNameRainbow ? PaperTheme.BtnOrange : PaperTheme.BtnGhost,
                GUILayout.Width(145f), GUILayout.Height(36f)))
            {
                Sw.RoomNameRainbow = !Sw.RoomNameRainbow;
                Sw.Save();
                RefreshAllRoomItems();
                if (_roomRef != null)
                    Toasts.Notice("房间名显示已切换", "本机预览已更新。仅切换颜色时，其他玩家会在下次实际改名或重新开房后看到新样式。");
            }

            GUILayout.EndHorizontal();

            if (GUI.GetNameOfFocusedControl() != FieldName)
            {
                if (_edit != Sw.RoomNameDefault) _edit = Sw.RoomNameDefault;
                FlushDirty();
            }
        }

        internal static void SyncEdit()
        {
            _editLoaded = true;
            _edit = Sw.RoomNameDefault ?? "";
        }

        // ---------- 建房：把默认房名（含颜色标签）填进去 ----------

        static void OnCreateGame_Prefix()
        {
            _armedCreate = true;
            _armedAt = Time.unscaledTime;
        }

        static void SetRoomName_Prefix(ref string __0)
        {
            if (!_armedCreate) return;
            _armedCreate = false;
            if (Time.unscaledTime - _armedAt > 6f) return;

            var wanted = Clamp(RoomNameText.Strip(Sw.RoomNameDefault));
            if (wanted.Length == 0) return;
            // UOS 创建房间的 Name 字段会校验长度/字符，服务端 Name 必须保持纯文本；
            // 彩色显示名放到 customProperties["roomName"]，公共池的 GetDisplayName 优先读这个字段。
            __0 = wanted;
            var shown = BuildPublishedName(wanted);
            Debug.Log("[HardBan] 建房房间名发布：Name=" + wanted + "，显示名=" + shown
                + "，显示长度=" + shown.Length + "，bytes=" + System.Text.Encoding.UTF8.GetByteCount(shown));
        }

        // ---------- 房间内改名：游戏设置里改名回写默认值，输入框改名主动提交 ----------

        static void OnChangeRoomName_Prefix(ref string __0)
        {
            try
            {
                var rule = SingletonT<RoomRuleDataManager>.Instance;
                if (rule == null || !rule.CanSetInHost() || !rule.CanSetInClassState()) return;
            }
            catch { return; }

            var plain = Clamp(RoomNameText.Strip(__0));
            if (plain.Length == 0) return;
            __0 = plain;

            if (plain != Sw.RoomNameDefault)
            {
                Sw.RoomNameDefault = plain;
                Sw.Save();
                SyncEdit();
            }
        }

        static void SubmitRoomSettings_Prefix(ref string __0)
        {
            if (__0 == null) return;
            try
            {
                var nm = MonoSingletonT<NetManager>.Instance;
                if (nm == null || !nm.IsHost()) return;
            }
            catch { return; }

            var plain = Clamp(RoomNameText.Strip(__0));
            if (plain.Length == 0) return;

            if (plain != Sw.RoomNameDefault)
            {
                Sw.RoomNameDefault = plain;
                Sw.Save();
                SyncEdit();
            }

            // UOS updateRoom 的 RoomName 同样要纯文本；颜色由 BuildUpdateRoomPayload 写进 CustomProperties。
            __0 = plain;
        }

        /// <summary>把当前房间的房名改成 name（仅房主、仅上课前）。名字不变但颜色开关变了也会重新提交。</summary>
        internal static bool TryRenameCurrentRoom(string name)
        {
            try
            {
                var nm = MonoSingletonT<NetManager>.Instance;
                if (nm == null || !nm.IsHost()) return false;

                var rm = MonoSingletonT<RoomManager>.Instance;
                if (rm == null || rm.CurrentRoom == null) return false;

                var cm = MonoSingletonT<ClassroomManager>.Instance;
                if (cm != null && cm.curState != EClassroomState.BeforeClass) return false;

                var clean = Clamp(RoomNameText.Strip(name));
                if (clean.Length == 0) return false;

                if (ReferenceEquals(rm.CurrentRoom, _submitting)) return false;
                if (string.Equals(RoomNameText.Strip(nm.RoomName), clean, StringComparison.Ordinal)) return true;
                _submitting = rm.CurrentRoom;
                SubmitRename(rm, _submitting, clean);
                return true;
            }
            catch (Exception e)
            {
                Debug.LogWarning("[HardBan] 实时改名失败：" + e.Message);
                return false;
            }
        }

        static async void SubmitRename(RoomManager rm, Room room, string name)
        {
            bool ok = false;
            try { ok = await rm.UpdateRoomSettingsAsync(name, null, null); }
            catch (Exception e) { Debug.LogWarning("[HardBan] 实时改名失败：" + e.Message); }
            if (!ReferenceEquals(_submitting, room)) return;
            _submitting = null;
            if (ok || rm == null || !ReferenceEquals(rm.CurrentRoom, room) || name != Sw.RoomNameDefault) return;
            try { Toasts.Notice("房间名未应用", "已保留本机默认名，当前房间未确认改名。请在准备阶段重新设置。"); } catch { }
        }

        internal static string BuildPublishedName(string plain)
        {
            var clean = Clamp(RoomNameText.Strip(plain));
            return Sw.RoomNameRainbow ? RoomNameText.Decorate(clean) : clean;
        }

        // ---------- UOS 请求层：Name 保持纯文本，颜色只进 customProperties["roomName"] ----------

        static void BuildRoomPayload_Postfix(JSONObject __result)
        {
            try
            {
                if (!Sw.RoomNameRainbow || __result == null) return;
                var nameNode = __result["name"];
                if (nameNode == null) return;
                var plain = RoomNameText.Strip(nameNode.Value ?? "");
                if (plain.Length == 0) return;
                var props = __result["customProperties"];
                if (props == null) return;

                props["roomName"] = BuildPublishedName(plain);
                Debug.Log("[HardBan] UOS 创建请求：Name 保持纯文本，customProperties.roomName 写入彩色显示名");
            }
            catch (Exception e)
            {
                Debug.LogWarning("[HardBan] 创建请求彩色名处理失败：" + e.Message);
            }
        }

        static void BuildUpdateRoomPayload_Postfix(JSONObject __result)
        {
            try
            {
                if (!Sw.RoomNameRainbow || __result == null) return;
                var nameNode = __result["RoomName"];
                if (nameNode == null) return;
                var plain = RoomNameText.Strip(nameNode.Value ?? "");
                if (plain.Length == 0) return;
                var props = __result["CustomProperties"];
                if (props == null) return;

                props["roomName"] = BuildPublishedName(plain);
                Debug.Log("[HardBan] UOS 更新请求：RoomName 保持纯文本，CustomProperties.roomName 写入彩色显示名");
            }
            catch (Exception e)
            {
                Debug.LogWarning("[HardBan] 更新请求彩色名处理失败：" + e.Message);
            }
        }

        internal static string Clamp(string name) { return RoomNameText.Limit(name, MaxNameChars); }

        static void RoomItemSetData_Postfix(RoomItem __instance, object __0)
        {
            try
            {
                if (__instance == null || _roomItemNameField == null) return;
                var txt = _roomItemNameField.GetValue(__instance) as Text;
                if (txt == null) return;

                var tag = txt.GetComponent<RoomNameTag>();
                if (tag == null) tag = txt.gameObject.AddComponent<RoomNameTag>();

                tag.Txt = txt;
                tag.Raw = txt.text ?? "";
                tag.Plain = RoomNameText.Strip(tag.Raw);
                tag.RoomCode = null;
                if (__0 != null)
                {
                    var type = __0.GetType();
                    tag.RoomCode = (type.GetProperty("RoomCode")?.GetValue(__0, null)
                        ?? type.GetField("RoomCode")?.GetValue(__0)) as string;
                }
                tag.Mine = OwnRoom(tag.RoomCode);
                tag.Colored = Sw.RoomNameRainbow && tag.Mine;
                tag.Apply();
            }
            catch (Exception e)
            {
                Debug.LogWarning("[HardBan] 房间列表上色失败：" + e.Message);
            }
        }

        static bool OwnRoom(string code)
        {
            if (string.IsNullOrWhiteSpace(code)) return false;
            try
            {
                var nm = MonoSingletonT<NetManager>.Instance;
                return nm != null && nm.IsHost() && string.Equals(code.Trim(), nm.UOSRoomCode, StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        internal static void RefreshAllRoomItems()
        {
            try
            {
                var tags = Resources.FindObjectsOfTypeAll<RoomNameTag>();
                foreach (var t in tags)
                {
                    if (t == null || t.Txt == null) continue;
                    t.Mine = OwnRoom(t.RoomCode);
                    t.Colored = Sw.RoomNameRainbow && t.Mine;
                    t.Apply();
                }
            }
            catch { }
            RefreshRoomSettingInputs();
        }

        // ---------- 房间设置面板：输入框纯文本，叠加层负责彩色 ----------

        static RoomSettingPanel FindPanel()
        {
            if (_panel != null) return _panel;
            try
            {
                var all = Resources.FindObjectsOfTypeAll<RoomSettingPanel>();
                foreach (var p in all)
                {
                    if (p == null) continue;
                    if (!p.gameObject.scene.IsValid()) continue;
                    _panel = p;
                    break;
                }
            }
            catch { }
            return _panel;
        }

        static InputField GetPanelInput(RoomSettingPanel panel)
        {
            if (panel == null || _panelNameInputField == null) return null;
            try { return _panelNameInputField.GetValue(panel) as InputField; }
            catch { return null; }
        }

        static void EnsurePanelOverlay()
        {
            if (Time.unscaledTime < _panelCheckAt) return;
            _panelCheckAt = Time.unscaledTime + 1f;
            try
            {
                var panel = FindPanel();
                var input = GetPanelInput(panel);
                if (input == null) return;
                var textComp = input.textComponent;
                if (textComp == null) return;

                var plain = RoomNameText.Strip(input.text);
                if (!input.isFocused && plain != input.text) input.SetTextWithoutNotify(plain);

                var overlay = textComp.GetComponent<RoomNameInputOverlay>();
                if (overlay == null) overlay = textComp.gameObject.AddComponent<RoomNameInputOverlay>();
                overlay.Bind(input);
                overlay.RefreshNow();
            }
            catch { }
        }

        static void SyncNameInput_Postfix(RoomSettingPanel __instance)
        {
            try
            {
                if (__instance == null || _panelNameInputField == null) return;
                _panel = __instance;
                var input = GetPanelInput(__instance);
                if (input == null) return;

                var plain = RoomNameText.Strip(input.text);
                // 面板打开时输入框可能已经被自动聚焦；这里也必须剥掉标签，
                // 否则玩家会看到 <color=...> 原文。只有正在编辑纯文本时本来就不会有差异。
                if (plain != input.text) input.SetTextWithoutNotify(plain);

                var textComp = input.textComponent;
                if (textComp != null)
                {
                    var overlay = textComp.GetComponent<RoomNameInputOverlay>();
                    if (overlay == null) overlay = textComp.gameObject.AddComponent<RoomNameInputOverlay>();
                    overlay.Bind(input);
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning("[HardBan] 房间设置彩色层失败：" + e.Message);
            }
        }

        internal static void PreviewCurrentRoomName(string plain)
        {
            try
            {
                var input = GetPanelInput(FindPanel());
                if (input == null || input.isFocused) return;
                var clean = Clamp(RoomNameText.Strip(plain));
                if (input.text != clean) input.SetTextWithoutNotify(clean);
                var textComp = input.textComponent;
                if (textComp != null)
                {
                    var overlay = textComp.GetComponent<RoomNameInputOverlay>();
                    if (overlay != null) overlay.RefreshNow();
                }
            }
            catch { }
        }

        internal static void RefreshRoomSettingInputs()
        {
            try
            {
                var input = GetPanelInput(FindPanel());
                if (input == null) return;
                if (!input.isFocused)
                {
                    var plain = RoomNameText.Strip(input.text);
                    if (input.text != plain) input.SetTextWithoutNotify(plain);
                }
                var textComp = input.textComponent;
                if (textComp != null)
                {
                    var overlay = textComp.GetComponent<RoomNameInputOverlay>();
                    if (overlay != null) overlay.RefreshNow();
                }
            }
            catch { }
        }
    }
}

