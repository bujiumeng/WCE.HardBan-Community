using System.Collections.Generic;
using UnityEngine;

namespace WceHardBan
{
    /// <summary>
    /// 右上角拉黑弹窗：玩家被拉黑即弹一条，显示名字和原因，10 秒后自动消失。
    /// 弹窗右下角绿色「查看」按钮，点了直接打开强制黑名单面板。
    /// 不依赖面板是否打开，OnGUI 每帧都画。
    /// </summary>
    internal static class Toasts
    {
        sealed class Entry
        {
            internal ulong Uid;
            internal string Name;
            internal string Why;
            internal float Until;
        }

        static readonly List<Entry> _items = new List<Entry>();

        // 1.1.39：本机提示卡（只有自己这台机器能看到，不发全房）。
        // 「更新提醒」走这里，房里的其他玩家不会再被弹窗打扰。
        sealed class Note
        {
            internal string Title;
            internal string Body;
            internal float Until;
        }

        static readonly List<Note> _notes = new List<Note>();

        internal static void Notice(string title, string body)
        {
            float now = Time.unscaledTime;
            for (int i = _notes.Count - 1; i >= 0; i--)
                if (_notes[i].Until <= now) _notes.RemoveAt(i);

            for (int i = 0; i < _notes.Count; i++)
            {
                if (_notes[i].Title != title) continue;
                _notes[i].Body = body ?? "";
                _notes[i].Until = now + 25f;
                return;
            }

            _notes.Add(new Note { Title = title ?? "", Body = body ?? "", Until = now + 25f });
            while (_notes.Count > 3) _notes.RemoveAt(0);
        }

        static GUIStyle _wrap;

        static GUIStyle Wrap()
        {
            if (_wrap != null) return _wrap;
            _wrap = new GUIStyle(PaperTheme.Label);
            _wrap.wordWrap = true;
            return _wrap;
        }

        internal static void Push(ulong uid, string name, string why)
        {
            float now = Time.unscaledTime;
            for (int i = _items.Count - 1; i >= 0; i--)
                if (_items[i].Until <= now) _items.RemoveAt(i);

            // 同一玩家已有弹窗就刷新内容和时间，不重复堆
            for (int i = 0; i < _items.Count; i++)
            {
                if (_items[i].Uid != uid) continue;
                _items[i].Name = name ?? "";
                _items[i].Why = why ?? "";
                _items[i].Until = now + 10f;
                return;
            }
            _items.Add(new Entry
            {
                Uid = uid,
                Name = name ?? "",
                Why = why ?? "",
                Until = now + 10f
            });
            while (_items.Count > 4) _items.RemoveAt(0);
        }

        internal static void Inline(float w,float h)
        {
            float now=Time.unscaledTime;
            for (int i=_items.Count-1;i>=0;i--) if (_items[i].Until<=now) _items.RemoveAt(i);
            for (int i=_notes.Count-1;i>=0;i--) if (_notes[i].Until<=now) _notes.RemoveAt(i);
            if (_notes.Count==0 && _items.Count==0)return;
            Entry item=_items.Count>0?_items[_items.Count-1]:null;
            Note note=_notes.Count>0?_notes[_notes.Count-1]:null;
            bool incoming=item!=null && (note==null || item.Until-10f>note.Until-25f);
            string text=incoming?"已拉黑 "+item.Name+"  ·  "+item.Why:note.Title+"  ·  "+note.Body;
            var bar=new Rect(247,54,w-656,33);
            GUI.Box(bar,"",incoming?PaperTheme.Alert:PaperTheme.Quiet);
            GUI.Label(new Rect(bar.x+9,bar.y+1,bar.width-97,30),PanelModel.Line(text,85),PaperTheme.Small);
            if (GUI.Button(new Rect(bar.xMax-84,bar.y,82,32),incoming?"查看":"详情",PaperTheme.Link))
            {
                if(incoming){Ui.OpenRecord(item.Uid,item.Name);_items.Remove(item);}
                else {Ui.Details(note.Title,note.Body);_notes.Remove(note);}
            }
        }

        internal static bool Any { get { return _items.Count != 0 || _notes.Count != 0; } }

        internal static void Draw()
        {
            if (_items.Count == 0 && _notes.Count == 0) return;
            PaperTheme.Ensure();
            float now = Time.unscaledTime;
            for (int i = _items.Count - 1; i >= 0; i--)
                if (_items[i].Until <= now) _items.RemoveAt(i);
            for (int i = _notes.Count - 1; i >= 0; i--)
                if (_notes[i].Until <= now) _notes.RemoveAt(i);
            if (_items.Count == 0 && _notes.Count == 0) return;

            var oldMatrix = GUI.matrix;
            var oldColor = GUI.color;
            var oldEnabled = GUI.enabled;
            GUI.color = Color.white;
            GUI.enabled = true;

            float scale = Mathf.Clamp(Mathf.Min(Screen.width / 1920f, Screen.height / 1080f), 0.5f, 1.5f);
            GUI.matrix = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, new Vector3(scale, scale, 1f));

            const float width = 420f;
            const float height = 150f;
            float x = Screen.width / scale - width - 22f;
            float y = 22f;

            for (int i = 0; i < _items.Count; i++)
            {
                var e = _items[i];
                var box = new Rect(x, y + i * (height + 10f), width, height);
                GUI.Box(new Rect(box.x + 3f, box.y + 4f, box.width, box.height), "", PaperTheme.Shadow);
                GUI.Box(box, "", PaperTheme.Card);

                string who = string.IsNullOrEmpty(e.Name) ? ("UID " + e.Uid) : e.Name;
                GUI.Label(new Rect(box.x + 14f, box.y + 9f, width - 28f, 24f),
                    "已拉黑：" + who, PaperTheme.Header);
                GUI.Label(new Rect(box.x + 14f, box.y + 36f, width - 28f, 66f),
                    "原因：" + (string.IsNullOrEmpty(e.Why) ? "未注明" : e.Why),
                    Wrap());
                GUI.Label(new Rect(box.x + 14f, box.y + 108f, 160f, 18f),
                    Mathf.Max(0f, e.Until - now).ToString("0") + " 秒后消失",
                    PaperTheme.MutedLabel);

                if (GUI.Button(new Rect(box.xMax - 86f, box.yMax - 34f, 72f, 26f),
                    "查看", PaperTheme.BtnGreen))
                {
                    Ui.OpenRecord(e.Uid,e.Name);
                    _items.RemoveAt(i);
                    i--;
                }
            }

            // 本机提示卡排在拉黑弹窗下面
            float ny = y + _items.Count * (height + 10f);
            for (int i = 0; i < _notes.Count; i++)
            {
                var n = _notes[i];
                const float nh = 150f;
                var box = new Rect(x, ny + i * (nh + 10f), width, nh);
                GUI.Box(new Rect(box.x + 3f, box.y + 4f, box.width, box.height), "", PaperTheme.Shadow);
                GUI.Box(box, "", PaperTheme.Card);

                GUI.Label(new Rect(box.x + 14f, box.y + 9f, width - 28f, 24f), n.Title, PaperTheme.Header);
                GUI.Label(new Rect(box.x + 14f, box.y + 36f, width - 28f, 84f), n.Body, Wrap());
                GUI.Label(new Rect(box.x + 14f, box.yMax - 26f, 150f, 18f),
                    Mathf.Max(0f, n.Until - now).ToString("0") + " 秒后消失", PaperTheme.MutedLabel);

                if (GUI.Button(new Rect(box.xMax - 86f, box.yMax - 34f, 72f, 26f), "知道了", PaperTheme.BtnGreen))
                {
                    _notes.RemoveAt(i);
                    i--;
                }
            }

            GUI.matrix = oldMatrix;
            GUI.color = oldColor;
            GUI.enabled = oldEnabled;
        }
    }
}
