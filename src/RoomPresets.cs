using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace WceHardBan
{
    /// <summary>
    /// 1.2.00：读取游戏自己的房规预设文件（room-rule-presets.json），在模组面板里做一个
    /// 6 行高度的滚动选择器。只应用房规，不改房间设置里的自定义房间名。
    /// 游戏原版最多 20 个预设，这里直接读同一份文件，不在模组里另存一份。
    /// </summary>
    internal static class RoomPresets
    {
        [Serializable]
        internal sealed class Preset
        {
            [JsonProperty("Id")]
            public string Id;
            [JsonProperty("Name")]
            public string Name;
            [JsonProperty("Values")]
            public List<RuleValue> Values;
        }

        [Serializable]
        internal sealed class RuleValue
        {
            [JsonProperty("Category")]
            public int Category;
            [JsonProperty("RuleId")]
            public int RuleId;
            [JsonProperty("ItemID")]
            public int ItemID;
            [JsonProperty("Value")]
            public string Value;
        }

        internal const int Capacity = 20;
        internal const int VisibleRows = 6;

        static readonly List<Preset> _items = new List<Preset>();
        static string _status = "未读取";
        static string _selectedId;
        static string _sourcePath = "";
        static DateTime _fileTime;
        static Room _autoRoom;
        static bool _autoDone;
        static float _autoAt;
        static float _autoDeadline;
        static bool _autoMissingLogged;
        static float _nextAutoReloadAt;

        internal static IReadOnlyList<Preset> Items { get { return _items; } }
        internal static string Status { get { return _status; } }
        internal static string SelectedId { get { return _selectedId; } }
        internal static string SourcePath { get { return _sourcePath; } }
        internal static string DefaultKey { get { return Sw.PresetDefaultKey ?? ""; } }
        internal static bool IsSystemDefault
        {
            get
            {
                string k = DefaultKey;
                return k.Length == 0 || string.Equals(k, "default", StringComparison.Ordinal);
            }
        }

        internal static string FilePath
        {
            get { return Path.Combine(Application.persistentDataPath, "room-rule-presets.json"); }
        }

        internal static int SelectedIndex
        {
            get
            {
                if (string.IsNullOrEmpty(_selectedId)) return -1;
                for (int i = 0; i < _items.Count; i++)
                    if (string.Equals(_items[i].Id, _selectedId, StringComparison.Ordinal)) return i;
                return -1;
            }
        }

        /// <summary>1.2.04：启动就读取预设文件，并把上次保存的默认项恢复为选中状态，不再依赖先打开模组面板。</summary>
        internal static void Boot()
        {
            Reload();
            SyncSelectedFromDefault();
        }

        static void SyncSelectedFromDefault()
        {
            string k = Sw.PresetDefaultKey ?? "";
            _selectedId = (string.IsNullOrEmpty(k) || string.Equals(k, "default", StringComparison.Ordinal)) ? null : k;
        }

        internal static string Label(int index)
        {
            if (index < 0 || index >= _items.Count) return "";
            var p = _items[index];
            string name = p == null ? null : (p.Name ?? "").Trim();
            if (name.Length == 0) name = "未命名预设 #" + (index + 1);
            int n = p == null || p.Values == null ? 0 : p.Values.Count;
            string mark = p != null && string.Equals(p.Id, DefaultKey, StringComparison.Ordinal) ? "【默认】" : "";
            return mark + name + "  ·  " + n + " 项规则";
        }

        internal static void Reload()
        {
            var next = new List<Preset>();
            try
            {
                _sourcePath = FindPresetFile();
                if (string.IsNullOrEmpty(_sourcePath))
                {
                    _status = "没有检测到房间预设文件：" + FilePath;
                    Debug.LogWarning("[HardBan] 房规预设未找到：" + FilePath);
                    return;
                }
                string json = File.ReadAllText(_sourcePath);
                var timestamp = File.GetLastWriteTime(_sourcePath);

                // 1.2.02：不能用 JsonConvert 直接反序列化这些 DTO。
                // 双层混淆后 Preset 里的 Id 和 Values 字段会被重命名成同一个字段名，
                // Json.NET 按字段名建属性表时发生冲突，Values 永远为 null，
                // 面板就会显示“0 项规则”。这里改成按 JSON 字面键手工读取，完全绕开字段名。
                JToken root = JToken.Parse(json);
                JArray arr = null;
                if (root is JObject)
                    arr = ((JObject)root)["Presets"] as JArray;
                else if (root is JArray)
                    arr = (JArray)root;
                if (arr == null)
                {
                    _status = "预设文件为空或格式不对";
                    Debug.LogWarning("[HardBan] 房规预设格式异常：" + _sourcePath);
                    return;
                }

                int totalValues = 0;
                foreach (JToken token in arr)
                {
                    if (next.Count >= Capacity) break;
                    if (!(token is JObject)) continue;
                    var o = (JObject)token;

                    var p = new Preset
                    {
                        Id = Str(o["Id"]),
                        Name = Str(o["Name"]),
                        Values = new List<RuleValue>()
                    };

                    var vals = o["Values"] as JArray;
                    if (vals != null)
                    {
                        foreach (JToken vt in vals)
                        {
                            if (!(vt is JObject)) continue;
                            var vo = (JObject)vt;
                            p.Values.Add(new RuleValue
                            {
                                Category = Int(vo["Category"]),
                                RuleId = Int(vo["RuleId"]),
                                ItemID = Int(vo["ItemID"]),
                                Value = Str(vo["Value"])
                            });
                        }
                    }

                    if (p.Id.Length == 0 || p.Values.Count == 0 || next.Exists(existing => existing.Id == p.Id)) continue;
                    next.Add(p);
                    totalValues += p.Values.Count;
                }

                _fileTime = timestamp;
                _items.Clear();
                _items.AddRange(next);
                _status = "已读取 " + _items.Count + " / " + Capacity + " 个预设 · " + totalValues + " 项规则";
                string summary = "";
                for (int i = 0; i < _items.Count; i++)
                {
                    var p = _items[i];
                    summary += (i > 0 ? "，" : "") + Label(i);
                }
                Debug.Log("[HardBan] 房规预设已读取 " + _items.Count + " 个，共 " + totalValues + " 项：" + _sourcePath + " | " + summary);
                SyncSelectedFromDefault();
            }
            catch (Exception e)
            {
                _status = "读取预设失败：" + e.Message;
                Debug.LogWarning("[HardBan] 读取房规预设失败：" + e);
            }
        }

        static string Str(JToken t)
        {
            if (t == null || t.Type == JTokenType.Null || t.Type == JTokenType.Undefined) return "";
            return t.ToString();
        }

        static int Int(JToken t)
        {
            int v;
            return t != null && int.TryParse(t.ToString(), out v) ? v : 0;
        }

        static string FindPresetFile()
        {
            try
            {
                if (File.Exists(FilePath)) return FilePath;
                // 少数机器 persistentDataPath 与游戏实际 LocalLow 目录不一致，补两个维护路径。
                string localLow = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    "AppData", "LocalLow", "Funcore Games", "Worst Class Ever", "room-rule-presets.json");
                if (File.Exists(localLow)) return localLow;
                string root = Application.persistentDataPath;
                if (Directory.Exists(root))
                {
                    string[] found = Directory.GetFiles(root, "room-rule-presets.json", SearchOption.AllDirectories);
                    if (found.Length > 0) return found[0];
                }
            }
            catch { }
            return "";
        }

        internal static bool Changed()
        {
            try
            {
                if (string.IsNullOrEmpty(_sourcePath)) return File.Exists(FilePath);
                if (!File.Exists(_sourcePath)) return true;
                return File.GetLastWriteTime(_sourcePath) != _fileTime;
            }
            catch { return false; }
        }

        internal static bool Apply(int index, out string message)
        {
            message = "";
            if (index < 0 || index >= _items.Count)
            {
                message = "预设不存在";
                return false;
            }
            var p = _items[index];
            if (p == null || p.Values == null || p.Values.Count == 0)
            {
                message = "这个预设没有规则数据";
                return false;
            }

            // 1.2.01：点选预设首先就是“以后开房默认用这个”。即使当前阶段不能立即
            // 应用房规，也要先把默认项保存下来，下一次开房由 AutoTick 自动套用。
            _selectedId = p.Id;
            if (Sw.PresetDefaultKey != p.Id) { Sw.PresetDefaultKey = p.Id; Sw.Save(); }

            try
            {
                var mgr = SingletonT<RoomRuleDataManager>.Instance;
                if (mgr == null)
                {
                    message = "已保存为以后开房默认，游戏房规管理器还没准备好";
                    return false;
                }

                if (!HostGate.CanToggleMaster || MonoSingletonT<ClassroomManager>.Instance?.curState != EClassroomState.BeforeClass)
                {
                    message = "已保存默认选择，房主可在开课前应用";
                    return false;
                }
                EnsureRuleData(mgr);

                var list = new List<RoomRuleValue>(p.Values.Count);
                foreach (var v in p.Values)
                {
                    if (v == null) continue;
                    list.Add(new RoomRuleValue
                    {
                        Category = (ERoomRuleCategory)v.Category,
                        RuleId = (ERoomRuleId)v.RuleId,
                        ItemID = v.ItemID,
                        Value = v.Value ?? ""
                    });
                }

                var method = typeof(RoomRuleDataManager).GetMethod(
                    "TryLoadPresetDraft", BindingFlags.Instance | BindingFlags.NonPublic);
                if (method == null)
                {
                    message = "已保存为以后开房默认，游戏没有 TryLoadPresetDraft";
                    return false;
                }

                bool ok = (bool)method.Invoke(mgr, new object[] { list });
                if (!ok)
                {
                    message = "已保存为以后开房默认，当前阶段不能立即应用（开课前、房主端才可）";
                    Debug.LogWarning("[HardBan] 房规预载失败：" + Label(index) + "（开课前/房主检查未通过，默认项已保存）");
                    return false;
                }

                // 1.2.02：TryLoadPresetDraft 只把规则填进草稿，不按“保存”就永远不生效。
                // 必须再走一次 TrySaveDraftValues，把草稿正式应用到房间规则。
                if (!mgr.TrySaveDraftValues(out _))
                {
                    message = "预设已载入草稿，但保存应用失败，开课前再点一次";
                    Debug.LogWarning("[HardBan] 房规预设草稿保存失败：" + Label(index));
                    return false;
                }

                var prop = typeof(RoomRuleDataManager).GetProperty(
                    "SelectedLocalPresetId", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (prop != null && prop.CanWrite) prop.SetValue(mgr, p.Id, null);

                message = "已应用并设为默认：" + Label(index);
                Debug.Log("[HardBan] 房规预设已应用：" + message);
                RefreshGamePanel();
                return true;
            }
            catch (TargetInvocationException e)
            {
                message = "已保存为以后开房默认，立即应用失败：" + (e.InnerException != null ? e.InnerException.Message : e.Message);
                return false;
            }
            catch (Exception e)
            {
                message = "已保存为以后开房默认，立即应用失败：" + e.Message;
                return false;
            }
        }

        /// <summary>全部使用游戏默认房规，并把这个选择保存为以后开房的默认项。</summary>
        internal static bool ApplyDefault(out string message)
        {
            message = "";
            try
            {
                // 1.2.01：先保存默认选择，再尝试立即恢复，当前阶段不满足也不会丢选择。
                _selectedId = null;
                if (Sw.PresetDefaultKey != "default") { Sw.PresetDefaultKey = "default"; Sw.Save(); }

                var mgr = SingletonT<RoomRuleDataManager>.Instance;
                if (mgr == null)
                {
                    message = "已保存为系统默认，游戏房规管理器还没准备好";
                    return false;
                }
                if (!HostGate.CanToggleMaster || MonoSingletonT<ClassroomManager>.Instance?.curState != EClassroomState.BeforeClass)
                {
                    message = "已保存默认选择，房主可在开课前应用";
                    return false;
                }
                EnsureRuleData(mgr);
                if (!mgr.TryRestoreDefaultRules(out _))
                {
                    message = "已保存为系统默认，当前阶段不能立即恢复（开课前、房主端才可）";
                    return false;
                }
                message = "已恢复系统默认规则，并设为以后开房的默认";
                RefreshGamePanel();
                return true;
            }
            catch (Exception e)
            {
                message = "已保存为系统默认，立即恢复失败：" + e.Message;
                return false;
            }
        }

        /// <summary>
        /// 1.2.00：新房主房间出现后，自动套用面板里选中的默认预设。
        /// 只对新房间执行一次，不覆盖房主之后手动改的规则。
        /// </summary>
        internal static void AutoTick()
        {
            try
            {
                if (!MonoSingletonT<NetManager>.Instance.IsHost()) { _autoRoom = null; _autoDone = false; return; }
                var rm = MonoSingletonT<RoomManager>.Instance;
                var room = rm == null ? null : rm.CurrentRoom;
                if (room == null)
                {
                    _autoRoom = null;
                    _autoDone = false;
                    return;
                }
                if (room != _autoRoom)
                {
                    _autoRoom = room;
                    _autoDone = false;
                    _autoAt = Time.unscaledTime + 1.5f;
                    _autoDeadline = Time.unscaledTime + 15f;
                    _autoMissingLogged = false;
                }
                // 1.2.04：不打开模组面板也要能自动检测预设，并在启动/文件变化后重载。
                if (Time.unscaledTime >= _nextAutoReloadAt)
                {
                    _nextAutoReloadAt = Time.unscaledTime + 2f;
                    bool shouldReload = Changed();
                    if (shouldReload) Reload();
                }

                if (_autoDone || string.IsNullOrEmpty(Sw.PresetDefaultKey)) return;
                if (Time.unscaledTime < _autoAt) return;
                if (Time.unscaledTime > _autoDeadline)
                {
                    _autoDone = true;
                    Debug.LogWarning("[HardBan] 默认房规预设自动套用超时，本房间不再重试");
                    return;
                }

                string key = Sw.PresetDefaultKey;
                string message;
                bool ok;
                if (string.Equals(key, "default", StringComparison.Ordinal))
                {
                    ok = ApplyDefault(out message);
                }
                else
                {
                    int index = -1;
                    for (int i = 0; i < _items.Count; i++)
                        if (_items[i] != null && string.Equals(_items[i].Id, key, StringComparison.Ordinal)) { index = i; break; }
                    if (index < 0)
                    {
                        _autoDone = true;
                        if (!_autoMissingLogged)
                        {
                            _autoMissingLogged = true;
                            Debug.LogWarning("[HardBan] 默认房规预设已不存在：" + key);
                        }
                        return;
                    }
                    ok = Apply(index, out message);
                }

                if (ok)
                {
                    _autoDone = true;
                    Debug.Log("[HardBan] 已自动套用默认房规：" + message);
                }
                else
                {
                    _autoAt = Time.unscaledTime + 0.8f;
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning("[HardBan] 默认房规预设自动套用异常：" + e.Message);
            }
        }

        static void EnsureRuleData(RoomRuleDataManager mgr)
        {
            try
            {
                var field = typeof(RoomRuleDataManager).GetField(
                    "mRuleDataDic", BindingFlags.Instance | BindingFlags.NonPublic);
                var dic = field == null ? null : field.GetValue(mgr) as System.Collections.IDictionary;
                if (dic != null && dic.Count > 0) return;
                mgr.InitData(ConfigManager.RoomRuleConfig);
            }
            catch { }
        }

        /// <summary>把游戏房间设置面板里已经打开的规则页刷新一下，面板没开时静默跳过。</summary>
        static void RefreshGamePanel()
        {
            try
            {
                var objs = Resources.FindObjectsOfTypeAll(typeof(RoomRulePanel));
                if (objs == null) return;
                foreach (var obj in objs)
                {
                    if (obj == null) continue;
                    var method = obj.GetType().GetMethod(
                        "SelectSavedOrDraftTab", BindingFlags.Instance | BindingFlags.Public);
                    if (method == null) continue;
                    try { method.Invoke(obj, null); } catch { }
                }
            }
            catch { }
        }
    }
}


