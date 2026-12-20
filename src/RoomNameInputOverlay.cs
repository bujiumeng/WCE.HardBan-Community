using UnityEngine;
using UnityEngine.UI;

namespace WceHardBan
{
    /// <summary>
    /// 房间设置面板里的房间名 InputField 保持纯文本，这一层负责在它上面叠一份彩色文字。
    /// 不把 &lt;color&gt; 标签塞进 InputField，避免 48 字限制把标签截断、或编辑时把标签当正文改掉。
    /// </summary>
    public sealed class RoomNameInputOverlay : MonoBehaviour
    {
        InputField _input;
        Text _src;
        Text _overlay;
        RectTransform _overlayRt;
        float _srcAlpha = 1f;
        bool _built;
        string _lastRaw;
        string _lastShown = "";

        internal void Bind(InputField input)
        {
            if (input == null) return;
            if (_built && _input == input && _src != null) return;
            _input = input;
            _src = input.textComponent;
            if (_src == null) return;
            if (!_built) Build();
            RefreshNow();
        }

        void Build()
        {
            try
            {
                _srcAlpha = _src.color.a;
                var srcRt = _src.rectTransform;

                var go = new GameObject("WCE_RoomNameColor", typeof(RectTransform));
                _overlayRt = go.GetComponent<RectTransform>();
                _overlayRt.SetParent(srcRt.parent, false);
                _overlayRt.anchorMin = srcRt.anchorMin;
                _overlayRt.anchorMax = srcRt.anchorMax;
                _overlayRt.pivot = srcRt.pivot;
                _overlayRt.sizeDelta = srcRt.sizeDelta;
                _overlayRt.anchoredPosition = srcRt.anchoredPosition;
                _overlayRt.localRotation = srcRt.localRotation;
                _overlayRt.localScale = srcRt.localScale;

                _overlay = go.AddComponent<Text>();
                _overlay.font = _src.font;
                _overlay.fontSize = _src.fontSize;
                _overlay.fontStyle = _src.fontStyle;
                _overlay.alignment = _src.alignment;
                _overlay.lineSpacing = _src.lineSpacing;
                _overlay.supportRichText = true;
                _overlay.horizontalOverflow = _src.horizontalOverflow;
                _overlay.verticalOverflow = _src.verticalOverflow;
                _overlay.resizeTextForBestFit = _src.resizeTextForBestFit;
                _overlay.resizeTextMinSize = _src.resizeTextMinSize;
                _overlay.resizeTextMaxSize = _src.resizeTextMaxSize;
                _overlay.material = _src.material;
                _overlay.raycastTarget = false;
                _overlay.color = new Color(_src.color.r, _src.color.g, _src.color.b, 1f);
                _overlay.enabled = false;

                go.transform.SetSiblingIndex(srcRt.GetSiblingIndex() + 1);

                if (srcRt.parent != null && srcRt.parent.GetComponent<LayoutGroup>() != null)
                {
                    var le = go.AddComponent<LayoutElement>();
                    le.ignoreLayout = true;
                }

                _built = true;
            }
            catch (System.Exception e)
            {
                Debug.LogWarning("[HardBan] 创建房间名彩色文字层失败：" + e.Message);
            }
        }

        void LateUpdate()
        {
            RefreshNow();
        }

        internal void RefreshNow()
        {
            if (!_built || _input == null || _src == null || _overlay == null) return;
            try
            {
                string raw = _input.text ?? "";
                if (!string.Equals(_lastRaw, raw, System.StringComparison.Ordinal))
                {
                    _lastRaw = raw;
                    string plain = RoomNameText.Limit(RoomNameText.Strip(raw), RoomNameFeature.MaxNameChars);
                    _lastShown = RoomNameText.Decorate(plain);
                }
                // 房间设置面板打开时输入框经常已经是聚焦状态；如果只在失焦时显示彩色层，
                // 玩家看到的就是黑色纯文本。这里始终显示彩色层，原文本透明，光标仍由 InputField 自己绘制。
                bool want = Sw.RoomNameRainbow && _lastShown.Length > 0;

                if (want)
                {
                    string shown = _lastShown;
                    if (_overlay.text != shown) _overlay.text = shown;
                    if (!_overlay.enabled) _overlay.enabled = true;
                    if (_src.color.a != 0f)
                        _src.color = new Color(_src.color.r, _src.color.g, _src.color.b, 0f);
                }
                else
                {
                    if (_overlay.enabled) _overlay.enabled = false;
                    if (_src.color.a != _srcAlpha)
                        _src.color = new Color(_src.color.r, _src.color.g, _src.color.b, _srcAlpha);
                }
            }
            catch { }
        }

        void OnDestroy()
        {
            try
            {
                if (_src != null)
                    _src.color = new Color(_src.color.r, _src.color.g, _src.color.b, _srcAlpha);
            }
            catch { }
            try
            {
                if (_overlay != null) Destroy(_overlay.gameObject);
            }
            catch { }
        }
    }
}
