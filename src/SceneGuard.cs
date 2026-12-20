using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace WceHardBan
{
    /// <summary>
    /// 1.1.51：场景重载守卫。
    ///
    /// 教室/楼层切换是整场景重载（Player.log 里那串 "Unloading 2069 unused Assets"），
    /// 单位全部重建、所有人换到新出生点。原来的写法只靠 ChangeState(Classing) 给 2.5 秒豁免，
    /// 而实际出生传送要等场景加载完（3~6 秒）才发生，豁免早就过期了：
    /// 位置守卫拿着上一局的 BasePos 一比对，直接判「位置跳变」把人拉回旧坐标。
    /// 表现就是进房间后站的位置和上一局一模一样（实测 8.5 / 11.1 米）。
    ///
    /// 两条信号都接：
    ///   ① 游戏自己的 SceneManager.OnSceneLoadComplete（教室加载完的准确时点）；
    ///   ② Unity 的 sceneLoaded（兜底）。
    /// 任一触发就清空位置基准并给 8 秒豁免，1 秒内只处理第一次，避免重复。
    ///
    /// ① 用反射找类型再挂 Harmony，不能直接写 SceneManager：
    /// Assembly-CSharp 里有一个全局 SceneManager，Unity 也有 UnityEngine.SceneManagement.SceneManager，
    /// 直接写名字编译器会挑到 Unity 那个，它没有 OnSceneLoadComplete。
    /// </summary>
    internal static class SceneGuard
    {
        internal static int Loads;
        internal static string LastScene = "";

        static Harmony _h;
        static bool _on;
        static float _lastReset = -99f;

        internal static void Install()
        {
            if (_on) return;
            _on = true;

            try
            {
                UnityEngine.SceneManagement.SceneManager.sceneLoaded += OnUnityLoaded;
            }
            catch (Exception e)
            {
                Debug.LogWarning("[HardBan] Unity sceneLoaded 挂载失败：" + e.Message);
            }

            try
            {
                var t = Type.GetType("SceneManager, Assembly-CSharp");
                var m = t != null
                    ? t.GetMethod("OnSceneLoadComplete", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                    : null;
                if (m != null)
                {
                    var p = typeof(SceneGuard).GetMethod("AfterSceneLoad", BindingFlags.Static | BindingFlags.NonPublic);
                    _h = new Harmony("wce.hardban.scenetransition");
                    _h.Patch(m, postfix: new HarmonyMethod(p));
                    Debug.Log("[HardBan] 场景切换守卫：已挂 SceneManager.OnSceneLoadComplete 后置");
                }
                else
                {
                    Debug.LogWarning("[HardBan] 找不到 SceneManager.OnSceneLoadComplete，只靠 Unity sceneLoaded 兜底");
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning("[HardBan] 场景切换守卫挂载失败：" + e.Message);
            }
        }

        static void AfterSceneLoad()
        {
            Reset("教室场景加载完成");
        }

        static void OnUnityLoaded(UnityEngine.SceneManagement.Scene s, UnityEngine.SceneManagement.LoadSceneMode mode)
        {
            try
            {
                string n = (s.IsValid() && !string.IsNullOrEmpty(s.name)) ? s.name : "(未命名)";
                Reset("场景加载 " + n);
            }
            catch { }
        }

        static void Reset(string why)
        {
            if (Time.unscaledTime - _lastReset < 1f) return;   // 两条信号可能挨着来，只处理一次
            _lastReset = Time.unscaledTime;
            Loads++;
            LastScene = why;
            HostGate.Force("场景变化：" + why);   // 1.1.82：换场立即重验房主，失败即锁总开关

            Core.ResetPoseBaselines();
            // 1.1.61：场景重载后旧场景的测速锚点必须一起作废。
            // 以前只清位置基准，AnchorGuard 还留着上一局坐标，开局传送一落地就按旧锚点算出 6~8 米/秒，
            // 正好在开局那一下把正常玩家判成移速拉黑。
            try { AnchorGuard.ClearAll(); } catch { }
            SoundPolicy.Reset();
            SpawnGuard.ResetScene();
            PillarFieldGuard.ResetScene();
            try { NetworkSoundGuard.ResetForScene(); } catch { }
            Core.BeginTeleportGrace(8f);
            Core.BeginRoundGrace(3f, why);
            Debug.Log("[HardBan] " + why + "：位置基准与测速锚点已清空，8 秒内只起锚不回拉");
        }
    }
}

