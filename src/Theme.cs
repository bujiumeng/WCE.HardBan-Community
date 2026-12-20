using System.Collections.Generic;
using UnityEngine;

namespace WceHardBan
{
    /// <summary>课本纸色、墨蓝导航、青绿状态和琥珀色焦点。所有资源只构造一次。</summary>
    internal static class PaperTheme
    {
        static readonly List<Texture2D> _all = new List<Texture2D>();
        static bool _ready;
        internal static readonly Color Ink = Hex("#192F48"), Muted = Hex("#52677A"), Navy = Hex("#1B314D"),
            White = Hex("#FFFFFF"), Line = Hex("#DBE1E6"), Gold = Hex("#FFCA58"), Teal = Hex("#087B70"),
            Red = Hex("#AB3942"), Light = Hex("#DBE7F5"), Paper = Hex("#F6F5EE");
        static readonly Dictionary<string, Texture2D> Shapes = new Dictionary<string, Texture2D>();
        internal static Font Face;
        internal static Texture2D TrackOn, TrackOff, Knob, HLine;
        internal static GUIStyle Window, Shadow, Rail, Card, RowLine, CardButton, Board, Cover, Alert, Quiet, Hint;
        internal static GUIStyle Header, Label, MutedLabel, LockTitle, RowTitle, Title, Subhead, Body, Small, Tiny,
            Inverse, RailTitle, RailSmall, SectionLabel, HintTitle, Strong, Number, Banner, BoardText, OnGold, Good, Bad, Centre;
        internal static GUIStyle Btn, BtnOrange, BtnDanger, BtnGhost, BtnGreen, Input, MiniInput, Tab, TabActive, Nav, NavActive,
            Chip, ChipOk, ChipBad, ChipWarn, Key, Pill, ToggleOn, ToggleOff, Thumb, HoverRow, Plain, Link, LockTag;

        static Font BuildFont()
        {
            string[] names = { "Microsoft YaHei UI", "Microsoft YaHei", "SimHei", "SimSun",
                "Noto Sans CJK SC", "Source Han Sans SC", "PingFang SC", "Arial Unicode MS" };
            try
            {
                var f = Font.CreateDynamicFontFromOSFont(names, 16);
                if (f != null) return f;
            }
            catch { }
            try { return Font.CreateDynamicFontFromOSFont("Arial", 16); } catch { return null; }
        }

        static Color Hex(string s)
        {
            Color c;
            return ColorUtility.TryParseHtmlString(s, out c) ? c : Color.gray;
        }

        static Texture2D Shape(Color fill, Color line, int radius = 8, int border = 0)
        {
            string key = ColorUtility.ToHtmlStringRGBA(fill) + ColorUtility.ToHtmlStringRGBA(line) + "/" + radius + "/" + border;
            if (Shapes.TryGetValue(key, out var cached) && cached != null) return cached;
            int n = 2 * radius + 6;
            var pixels = new Color[n*n];
            for (int y = 0; y < n; ++y)
            for (int x = 0; x < n; ++x)
            {
                float dx = Mathf.Max(Mathf.Max(radius - x - .5f, x + .5f - n + radius), 0f);
                float dy = Mathf.Max(Mathf.Max(radius - y - .5f, y + .5f - n + radius), 0f);
                float inside = radius - Mathf.Sqrt(dx * dx + dy * dy);
                Color col = border == 0 ? fill : Color.Lerp(line, fill, Mathf.Clamp01(inside - border + .5f));
                col.a *= Mathf.Clamp01(inside + .5f);
                pixels[y*n+x] = col;
            }
            var t = new Texture2D(n, n, TextureFormat.RGBA32, false);
            t.wrapMode = TextureWrapMode.Clamp;
            t.hideFlags = HideFlags.HideAndDontSave;
            t.SetPixels(pixels);
            t.Apply(false, true);
            Shapes[key] = t;
            _all.Add(t);
            return t;
        }

        static GUIStyle Text(int size, Color text, bool bold=false, bool wrap=false, TextAnchor alignment=TextAnchor.MiddleLeft)
        {
            return new GUIStyle
            {
                font = Face, fontSize = size, fontStyle = bold ? FontStyle.Bold : FontStyle.Normal,
                alignment = alignment, wordWrap = wrap, richText = false, clipping = TextClipping.Clip,
                padding = wrap ? new RectOffset(0,0,3,4) : new RectOffset(),
                normal = new GUIStyleState { textColor = text }, stretchWidth = true
            };
        }

        static GUIStyle Box(Color bg, int radius=9, int edge=0, int pad=0)
        {
            var s = Text(16, Ink);
            s.border = new RectOffset(radius+1,radius+1,radius+1,radius+1);
            s.padding = new RectOffset(pad,pad,pad,pad);
            s.normal.background = Shape(bg, Line, radius, edge);
            return s;
        }

        static GUIStyle Button(Color normal, Color text, Color hover, Color press, int edge=0, int size=16, int radius=8, bool bold=true)
        {
            var s = Text(size, text, bold, false, TextAnchor.MiddleCenter);
            s.padding = new RectOffset(7,7,1,1);
            s.margin = new RectOffset(7,7,2,2);
            s.border = new RectOffset(radius+1,radius+1,radius+1,radius+1);
            s.normal.background = Shape(normal, Line, radius, edge);
            s.hover = new GUIStyleState { background = Shape(hover, Line, radius, edge), textColor = text };
            s.active = new GUIStyleState { background = Shape(press, Line, radius, edge), textColor = text };
            s.focused = s.hover;
            return s;
        }

        static GUIStyle Tag(Color bg, Color fg, int size=14)
        {
            var s = Box(bg, 7);
            s.normal.textColor = fg;
            s.fontSize = size;
            s.fontStyle = FontStyle.Bold;
            s.alignment = TextAnchor.MiddleCenter;
            s.padding = new RectOffset(6,6,0,0);
            return s;
        }

        internal static void Ensure()
        {
            if (_ready && Window != null && Window.normal.background != null) return;
            Face = BuildFont();
            Color ice = Hex("#E8EDF3"), mint = Hex("#E0F4EF"), coral = Hex("#FCE9E6"), cream = Hex("#FFF2CC");
            var clear = Color.clear;
            Window = Box(Paper, 17);
            Rail = Box(Navy, 14);
            Shadow = Box(new Color(.035f,.067f,.12f,.34f), 18);
            Cover = Box(new Color(.03f,.07f,.13f,.57f), 2);
            Board = Box(Hex("#146359"), 14);
            Card = Box(White, 12, 1, 14);
            RowLine = Box(White, 10, 1, 11);
            Alert = Box(coral,10,0,12);
            Quiet = Box(Hex("#EBEFF2"), 9,0,10);
            Hint = Box(cream, 9,0,10);
            Title = Text(27,Ink,true);
            Header = Text(20,Ink,true);
            RowTitle = Text(16,Ink,true);
            LockTitle = Text(18,Red,true);
            Label = Text(16,Ink,false,true);
            Body = Text(17,Ink);
            MutedLabel = Text(15,Muted,false,true);
            Small = Text(15,Muted);
            Tiny = Text(14,Muted);
            Strong = Text(17,Ink,true);
            Good = Text(16,Teal,true);
            Bad = Text(16,Red,true);
            Subhead = Text(18,Ink,true);
            HintTitle = Text(16,Hex("#865319"),true);
            SectionLabel = Text(14,Hex("#9EB4CC"),true);
            RailTitle = Text(21,White,true);
            RailSmall = Text(14,Light);
            Inverse = Text(17,White,true);
            Number = Text(30,Ink,true);
            Banner = Text(27,White,true);
            BoardText = Text(16,Hex("#E1F7EE"));
            OnGold = Text(17,Navy,true);
            Centre = Text(16,Muted,false,false,TextAnchor.MiddleCenter);
            Btn = Button(Navy,White,Hex("#2B496A"),Hex("#102539"));
            BtnGreen = Button(Teal,White,Hex("#0C897E"),Hex("#09584F"));
            BtnOrange = Button(Gold,Ink,Hex("#FFD579"),Hex("#EBB344"));
            BtnDanger = Button(Red,White,Hex("#C9444E"),Hex("#8C2F35"));
            BtnGhost = Button(White,Ink,ice,Hex("#D5DFE8"),1);
            Tab = Button(ice,Muted,Hex("#E0E6ED"),Hex("#D5DFE8"));
            TabActive = Button(Navy,White,Hex("#263E5B"),Navy);
            Nav = Button(clear,Light,Hex("#2A4362"),Hex("#375271"),0,17,10);
            NavActive = Button(Gold,Ink,Hex("#FFD371"),Hex("#F2B841"),0,17,10);
            Nav.alignment = NavActive.alignment = TextAnchor.MiddleLeft;
            Nav.padding = new RectOffset(52,8,1,1);
            NavActive.padding = new RectOffset(52,8,1,1);
            Plain = Button(clear,Ink,clear,clear);
            HoverRow = Button(clear,Ink,Hex("#F0F5F7"),ice);
            CardButton = Button(White,Ink,Hex("#F8FCFC"),mint,1,16,12);
            Link = Button(clear,Teal,mint,Hex("#C7E7E1"),0,15);
            Chip = Tag(ice,Muted);
            ChipOk = Tag(mint,Hex("#086759"));
            ChipBad = Tag(coral,Red);
            ChipWarn = Tag(cream,Hex("#865319"));
            Key = Tag(Hex("#364E69"),White,15);
            LockTag = Tag(ice,Navy);
            Pill = Tag(Hex("#27796C"),White,15);
            ToggleOn = Box(Teal,11);
            ToggleOff = Box(Hex("#8998A7"),11);
            Thumb = Box(White,9);
            TrackOn = Shape(Teal,Teal,5);
            TrackOff = Shape(ice,ice,5);
            Knob = Shape(Hex("#9AAFBF"),Muted,5);
            HLine = Shape(Line,Line,1);
            Input = new GUIStyle(GUI.skin.textField);
            Input.font = Face;
            Input.fontSize = 16;
            Input.richText = false;
            Input.border = new RectOffset(9,9,9,9);
            Input.padding = new RectOffset(11,11,2,2);
            Input.alignment = TextAnchor.MiddleLeft;
            Input.wordWrap = false;
            Input.clipping = TextClipping.Clip;
            Input.normal = new GUIStyleState {background=Shape(Hex("#F7F9FA"),Hex("#B8C7D2"),8,1),textColor=Ink};
            Input.hover = new GUIStyleState {background=Shape(White,Hex("#91A9BA"),8,1),textColor=Ink};
            Input.focused = new GUIStyleState {background=Shape(White,Teal,8,2),textColor=Ink};
            Input.active = Input.focused;
            MiniInput = new GUIStyle(Input) { alignment=TextAnchor.MiddleCenter };
            _ready = true;
        }

        internal static void Release()
        {
            if (_panelSkin != null) Object.Destroy(_panelSkin);
            _panelSkin = _sourceSkin = null;
            foreach (var t in _all) if (t != null) Object.Destroy(t);
            if (Face != null) Object.Destroy(Face);
            _all.Clear();
            Shapes.Clear();
            SchoolIcons.Release();
            _ready = false;
        }

        static GUISkin _sourceSkin, _panelSkin;
        internal static void ApplyScrollbar()
        {
            try
            {
                if (TrackOff == null || Knob == null || GUI.skin == _panelSkin) return;
                if (_panelSkin != null && _sourceSkin == GUI.skin) { GUI.skin = _panelSkin; return; }
                if (_panelSkin != null) Object.Destroy(_panelSkin);
                _sourceSkin = GUI.skin;
                _panelSkin = Object.Instantiate(_sourceSkin);
                _panelSkin.hideFlags = HideFlags.HideAndDontSave;
                _panelSkin.settings.cursorColor = Ink;
                _panelSkin.settings.selectionColor = new Color(.10f,.63f,.56f,.32f);
                _panelSkin.verticalScrollbarUpButton = new GUIStyle();
                _panelSkin.verticalScrollbarDownButton = new GUIStyle();
                GUI.skin = _panelSkin;
                var vs = _panelSkin.verticalScrollbar;
                if (vs != null)
                {
                    vs.fixedWidth = 11f;
                    vs.border = new RectOffset(4, 4, 4, 4);
                    vs.normal.background = TrackOff;
                    vs.hover.background = TrackOff;
                    vs.active.background = TrackOff;
                }
                var vt = _panelSkin.verticalScrollbarThumb;
                if (vt != null)
                {
                    vt.fixedWidth = 11f;
                    vt.border = new RectOffset(4, 4, 4, 4);
                    vt.normal.background = Knob;
                    vt.hover.background = Knob;
                    vt.active.background = TrackOn;
                }
            }
            catch { }
        }
    }
}