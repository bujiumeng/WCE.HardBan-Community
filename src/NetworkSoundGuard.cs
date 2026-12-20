using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Mirror;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace WceHardBan
{
    /// <summary>
    /// 只跟踪 AudioMessageHandler.PlayReceivedSound 收到的联网声音，不碰本地 BGM、UI、无人机螺旋桨。
    /// 任一仍在播放的联网音超过房主本地无人机 6105 的 DroneDuration 时，立即停止并清掉全部联网音。
    /// 本地配置表不可用才读取官方基础 tbitem.json；两边都不可用时暂停超时清理，不编造默认秒数。
    /// </summary>
    internal static class NetworkSoundGuard
    {
        const int DroneItemId = 6105;
        const float TickInterval = 0.25f;

        struct Tracked
        {
            internal float StartedAt;
            internal EPlaySoundType Kind;
        }

        static readonly Dictionary<ValueTuple<AudioEvents, ulong>, Tracked> Active =
            new Dictionary<ValueTuple<AudioEvents, ulong>, Tracked>();
        static readonly FieldInfo CacheField = typeof(AudioManager).GetField(
            "mCacheAudioInstance", BindingFlags.Instance | BindingFlags.NonPublic);
        static readonly MethodInfo ReadBaseJsonMethod = typeof(ConfigManager).GetMethod(
            "ReadBaseJson", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
        static readonly MethodInfo PlayPositionMethod = FindPlayPositionMethod();

        static Harmony _h;
        static float _nextTick;
        static float _nextOfficialAttempt;
        static bool _officialReady;
        static float _officialDuration;
        static string _lastWarning = "";
        static float _nextWarningAt;

        internal static int Purges;
        internal static int StoppedTotal;

        static MethodInfo FindPlayPositionMethod()
        {
            try
            {
                foreach (var method in typeof(AudioManager).GetMethods(BindingFlags.Instance | BindingFlags.Public))
                {
                    if (method.Name != "Play") continue;
                    var ps = method.GetParameters();
                    if (ps.Length == 6 && ps[0].ParameterType == typeof(AudioEvents)
                        && ps[1].ParameterType == typeof(Vector3)) return method;
                }
            }
            catch { }
            return null;
        }

        internal static void Install()
        {
            if (_h != null) return;
            try
            {
                var target = typeof(AudioMessageHandler).GetMethod("PlayReceivedSound",
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                var prefix = typeof(NetworkSoundGuard).GetMethod("BeforeReceived",
                    BindingFlags.Static | BindingFlags.NonPublic);
                if (target == null || prefix == null)
                {
                    Warn("找不到联网声音接收入口，超时清理未挂载");
                    return;
                }
                _h = new Harmony("wce.hardban.networksound");
                _h.Patch(target, prefix: new HarmonyMethod(prefix));
                Debug.Log("[HardBan] 联网音效超时守卫已安装：只跟踪接收声音，超时不封人");
            }
            catch (Exception e)
            {
                Warn("联网音效守卫挂载失败：" + e.Message);
            }
        }

        static bool BeforeReceived(PlaySoundResponse response)
        {
            try
            {
                // 静音期间即使遇到已排队的发声响应也不播放；Stop 仍允许清掉旧实例。
                if (SoundMuteGuard.Enabled && response.PlaySoundType != EPlaySoundType.Stop)
                {
                    Active.Remove(Key(response.AudioName, response.UserUID));
                    return false;
                }
                if (response.PlaySoundType == EPlaySoundType.None) return true;
                // 保持原生资源校验；未知音效不能进入跟踪，也不能绕过原生拒绝逻辑。
                if (!AudioEventsMap.TryGetResource(response.AudioName, out var _)) return false;
                if (response.PlaySoundType == EPlaySoundType.Stop)
                {
                    Active.Remove(Key(response.AudioName, response.UserUID));
                    return true;
                }

                // 每个新包都会让原生缓存替换旧实例，所以重新开始该实例的计时。
                Active[Key(response.AudioName, response.UserUID)] = new Tracked
                {
                    StartedAt = Time.unscaledTime,
                    Kind = response.PlaySoundType
                };

                if (response.PlaySoundType != EPlaySoundType.OneShoot) return true;
                var am = MonoSingletonT<AudioManager>.Instance;
                if (am == null || PlayPositionMethod == null) return true;

                // 原生 OneShoot 会 start 后立即 release，之后 StopAudio 找不到它。
                // 改为可缓存但绝不自动重播的实例；自然 STOPPED 仍由 AudioManager.Update 原生释放。
                PlaySoundRequest request = new PlaySoundRequest
                {
                    PlaySoundType = EPlaySoundType.None, // 只本地播放，不能在接收端再次联网转发
                    AudioName = response.AudioName,
                    Position = response.Position,
                    UserUID = response.UserUID,
                    IsTrickVoice = response.IsTrickVoice
                };
                PlayPositionMethod.Invoke(am, new object[]
                {
                    response.AudioName, response.Position, request, true, null, true
                });
                // 播放失败时让原生入口处理感知。成功后感知组件异常也不能再播第二次。
                try { TrickVoiceSenseComponent.NotifySound(response); }
                catch (Exception e) { Warn("声音感知通知失败：" + e.Message); }
                return false;
            }
            catch (Exception e)
            {
                Warn("联网声音接收跟踪失败：" + e.Message);
                return true;
            }
        }

        internal static void Tick()
        {
            float now = Time.unscaledTime;
            if (now < _nextTick) return;
            _nextTick = now + TickInterval;

            bool connected;
            try { connected = NetworkServer.active || NetworkClient.active; }
            catch { connected = true; }
            if (!connected)
            {
                if (Active.Count > 0) StopAll(false, "断线/离开房间");
                return;
            }
            if (Active.Count == 0) return;

            try
            {
                var am = MonoSingletonT<AudioManager>.Instance;
                if (am == null) { Active.Clear(); return; }
                var cache = CacheOf(am);
                if (cache == null)
                {
                    Warn("无法读取原生联网音缓存，已暂停超时清理");
                    return;
                }

                // 自然结束的实例先在所有端剔除，避免客户端只收包不判超时导致列表无限增长。
                List<ValueTuple<AudioEvents, ulong>> stale = null;
                foreach (var kv in Active)
                {
                    if (cache.Contains(kv.Key)) continue;
                    if (stale == null) stale = new List<ValueTuple<AudioEvents, ulong>>();
                    stale.Add(kv.Key);
                }
                if (stale != null) foreach (var key in stale) Active.Remove(key);
                if (Active.Count == 0) return;

                // 持续时长只以房主配置/房主取得的官方默认配置为准；其他端等待权威 Stop。
                if (!NetworkServer.active) return;
                float limit;
                string source;
                if (!TryDroneDuration(out limit, out source)) return;

                bool expired = false;
                string trigger = "";
                float elapsed = 0f;
                foreach (var kv in Active)
                {
                    float age = now - kv.Value.StartedAt;
                    if (age <= limit) continue;
                    expired = true;
                    trigger = kv.Key.Item1.ToString();
                    elapsed = age;
                    break;
                }
                if (!expired) return;

                int before = Active.Count;
                StopAll(true, "联网音 " + trigger + " 已播放 " + elapsed.ToString("F1")
                    + " 秒，超过无人机配置 " + limit.ToString("F1") + " 秒（" + source + "）");
                Debug.LogWarning("[HardBan] 联网音效超时：已同时清理全部 " + before
                    + " 条仍在跟踪的联网音；只停止声音，不因此封禁");
            }
            catch (Exception e) { Warn("联网音效超时巡检失败：" + e.Message); }
        }

        static ValueTuple<AudioEvents, ulong> Key(AudioEvents audio, ulong uid)
        {
            return new ValueTuple<AudioEvents, ulong>(audio, uid);
        }

        static IDictionary CacheOf(AudioManager am)
        {
            return am != null && CacheField != null ? CacheField.GetValue(am) as IDictionary : null;
        }

        static void StopAll(bool broadcast, string why)
        {
            if (Active.Count == 0) return;
            var keys = new List<ValueTuple<AudioEvents, ulong>>(Active.Keys);
            Active.Clear();
            AudioManager am = null;
            IDictionary cache = null;
            try
            {
                am = MonoSingletonT<AudioManager>.Instance;
                cache = CacheOf(am);
            }
            catch { }

            int stopped = 0;
            foreach (var key in keys)
            {
                if (am != null)
                {
                    try
                    {
                        // StopAudio 原生是 ALLOWFADEOUT；先对当前缓存实例补一次 IMMEDIATE，保证马上安静。
                        // 通过反射访问 FMOD 结构体，模组无需新增 FMOD 程序集依赖。
                        if (cache != null && cache.Contains(key))
                        {
                            object instance = cache[key];
                            if (instance != null)
                            {
                                var stop = instance.GetType().GetMethod("stop", BindingFlags.Instance | BindingFlags.Public);
                                var ps = stop != null ? stop.GetParameters() : null;
                                if (stop != null && ps != null && ps.Length == 1 && ps[0].ParameterType.IsEnum)
                                    stop.Invoke(instance, new object[] { Enum.Parse(ps[0].ParameterType, "IMMEDIATE") });
                            }
                        }
                    }
                    catch (Exception e) { Warn("立即停音失败，继续普通停止：" + key.Item1 + "：" + e.Message); }

                    // IMMEDIATE 反射失败不能阻断 StopAudio；两条停止路径相互独立。
                    try
                    {
                        am.StopAudio(key.Item1, key.Item2);
                        stopped++;
                    }
                    catch (Exception e) { Warn("普通停止联网音失败：" + key.Item1 + "：" + e.Message); }
                }

                // 本机停止失败也不能让其他客户端继续扰民；权威 Stop 单独隔离异常。
                if (broadcast && NetworkServer.active)
                {
                    try
                    {
                        var rm = MonoSingletonT<RoomManager>.Instance;
                        if (rm != null)
                        {
                            rm.BroadcastToAllExceptHost(new PlaySoundResponse
                            {
                                PlaySoundType = EPlaySoundType.Stop,
                                AudioName = key.Item1,
                                UserUID = key.Item2,
                                Position = Vector3.zero,
                                IsTrickVoice = false
                            });
                        }
                    }
                    catch (Exception e) { Warn("广播联网音 Stop 失败：" + key.Item1 + "：" + e.Message); }
                }
            }
            StoppedTotal += stopped;
            Purges++;
            Debug.Log("[HardBan] " + why + "；本机停止/释放 " + stopped + " 条"
                + (broadcast ? "，并向其他客户端补发权威 Stop" : ""));
        }

        /// <summary>一键静音开启前调用：此刻拦截尚未启用，权威 Stop 能正常到达其他客户端。</summary>
        internal static void PurgeForMute()
        {
            StopAll(true, "一键静音开启前清场");
            _nextTick = 0f;
        }

        /// <summary>场景或地图重建时只清联网音；本地背景乐和正常本地道具音不属于 Active。</summary>
        internal static void ResetForScene()
        {
            StopAll(false, "场景/房间切换");
            _nextTick = 0f;
        }

        static bool TryDroneDuration(out float seconds, out string source)
        {
            seconds = 0f;
            source = "";
            try
            {
                var table = cfg.Tables.TbItem;
                var item = table != null ? table.GetOrDefault(DroneItemId) : null;
                if (item != null && Valid(item.DroneDuration))
                {
                    seconds = item.DroneDuration;
                    source = "房主本地配置";
                    return true;
                }
            }
            catch { }

            if (_officialReady && Valid(_officialDuration))
            {
                seconds = _officialDuration;
                source = "官方默认配置";
                return true;
            }
            float now = Time.unscaledTime;
            if (now < _nextOfficialAttempt) return false;
            _nextOfficialAttempt = now + 15f;
            try
            {
                if (ReadBaseJsonMethod == null)
                {
                    Warn("找不到官方 tbitem.json 读取接口，超时清理保持暂停");
                    return false;
                }
                string json = ReadBaseJsonMethod.Invoke(null,
                    new object[] { "Assets/Pack/Data/Config/tbitem.json" }) as string;
                if (string.IsNullOrEmpty(json)) return false;
                JToken root = JToken.Parse(json);
                JArray rows = root as JArray;
                if (rows == null && root is JObject)
                {
                    var obj = (JObject)root;
                    rows = (obj["Data"] ?? obj["data"] ?? obj["Items"] ?? obj["items"]) as JArray;
                }
                if (rows == null) return false;
                foreach (var token in rows)
                {
                    var obj = token as JObject;
                    if (obj == null || obj["Id"] == null || obj["Id"].Value<int>() != DroneItemId) continue;
                    var effects = obj["Effect"] as JArray;
                    if (effects == null || effects.Count == 0) return false;
                    float value = effects[0].Value<float>();
                    if (!Valid(value)) return false;
                    _officialDuration = value;
                    _officialReady = true;
                    seconds = value;
                    source = "官方默认配置";
                    Debug.Log("[HardBan] 已从官方基础 tbitem.json 读取无人机持续时长");
                    return true;
                }
            }
            catch (Exception e) { Warn("读取官方无人机持续时长失败：" + e.Message); }
            Warn("本地与官方无人机持续时长均不可用，超时清理保持暂停");
            return false;
        }

        static bool Valid(float value)
        {
            return !float.IsNaN(value) && !float.IsInfinity(value) && value > 0.01f;
        }

        static void Warn(string message)
        {
            float now = Time.unscaledTime;
            if (message == _lastWarning && now < _nextWarningAt) return;
            _lastWarning = message;
            _nextWarningAt = now + 15f;
            Debug.LogWarning("[HardBan] " + message);
        }
    }
}
