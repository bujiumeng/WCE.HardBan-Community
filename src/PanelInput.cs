using System;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;

namespace WceHardBan
{
    // 只在面板或确认框占用鼠标时挡住后面的游戏 UI。IMGUI 自身仍处理按下、拖动与抬起。
    internal static class PanelInput
    {
        static GameObject _shield;
        static bool _captured, _failed;
        static Harmony _hook;
        internal static bool BlockerActive => _shield != null && _shield.activeInHierarchy;

        internal static void Install()
        {
            if (_hook != null) return;
            try
            {
                var send = AccessTools.DeclaredMethod(typeof(InputManager),"SendMsg",
                    new[] { typeof(eCmdType), typeof(eClickType), typeof(float) });
                if (send == null) throw new MissingMethodException("InputManager.SendMsg");
                _hook = new Harmony("wce.hardban.panelinput");
                _hook.Patch(send, prefix:new HarmonyMethod(typeof(PanelInput),nameof(GameCommand)));
            }
            catch (Exception ex) { Debug.LogWarning("[HardBan] 面板输入保护未加载 " + ex.GetType().Name); }
        }

        // 已经按下的键必须能释放。开着面板也能继续用语音。
        static bool GameCommand(eCmdType __0,eClickType __1) =>
            !_captured || __1 == eClickType.Release || __0 == eCmdType.MicroActive;

        internal static void Capture(bool active)
        {
            _captured = active;
            try
            {
                if (_shield == null && active && !_failed)
                {
                    _shield = new GameObject("WCE.HardBan.PointerShield", typeof(RectTransform));
                    _shield.hideFlags = HideFlags.HideAndDontSave;
                    UnityEngine.Object.DontDestroyOnLoad(_shield);
                    var canvas = _shield.AddComponent<Canvas>();
                    canvas.renderMode = RenderMode.ScreenSpaceOverlay;
                    canvas.sortingOrder = short.MaxValue;
                    _shield.AddComponent<GraphicRaycaster>();
                    var image = _shield.AddComponent<Image>();
                    image.color = Color.clear;
                    image.raycastTarget = true;
                }
                if (_shield != null && _shield.activeSelf != active) _shield.SetActive(active);
            }
            catch (Exception ex)
            {
                _failed = true;
                if (_shield != null) UnityEngine.Object.Destroy(_shield);
                _shield = null;
                Debug.LogWarning("[HardBan] 面板背景点击保护未启用 " + ex.GetType().Name);
            }
        }

        internal static void Destroy()
        {
            _captured = _failed = false;
            if (_shield != null) UnityEngine.Object.Destroy(_shield);
            _shield = null;
        }
    }
}
