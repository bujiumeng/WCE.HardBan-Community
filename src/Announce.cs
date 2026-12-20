using System.Collections.Generic;
using UnityEngine;

namespace WceHardBan
{
    /// <summary>
    /// 全房浮窗公告：每次拉黑向房内所有客户端推一条「某某 违反了「某规则」，已被拉入黑名单」。
    ///
    /// 走的是原生通道 ElevatorTip_S2C：
    ///   客户端 RoomMessageHandler.OnElevatorTip → ElevatorComponent.DisplayButtonTip
    ///   → GameNotifyManager.ShowRejected(text) → LocalizationMgr.GetText(text)
    ///   → 查不到键时原样回显 → ShowCommonNotify 显示在顶部通知位。
    /// 因此不新增网络消息，没装模组的玩家客户端也能正常看到。
    /// </summary>
    internal static class Announce
    {
        internal static bool Enabled = true;
        internal static int Sent;

        const float MinGap = 1.5f;      // 两条公告最小间隔，防大规模拉黑时刷屏
        const int MaxName = 20;
        const int MaxText = 260;
        const int MaxPending = 4;

        static float _last;
        static string _lastText;
        static readonly Queue<string> Pending = new Queue<string>();

        // 1.1.34：延迟公告（结算提示先出来，隔几秒再补一条状态）
        struct Later
        {
            public float Due;
            public System.Func<string> Text;
        }
        static readonly List<Later> Delayed = new List<Later>();

        /// <summary>1.1.34：到点再发一条，文案在发送时才算（状态可能这几秒里变了）。</summary>
        internal static void Delay(float sec, System.Func<string> text)
        {
            if (text == null) return;
            Delayed.Add(new Later { Due = Time.unscaledTime + Mathf.Max(0f, sec), Text = text });
        }

        static void PumpDelayed()
        {
            if (Delayed.Count == 0) return;
            float now = Time.unscaledTime;
            for (int i = Delayed.Count - 1; i >= 0; i--)
            {
                if (now < Delayed[i].Due) continue;
                System.Func<string> f = Delayed[i].Text;
                Delayed.RemoveAt(i);
                try
                {
                    string t = f != null ? f() : null;
                    if (!string.IsNullOrEmpty(t)) Tip(t);
                }
                catch (System.Exception e) { Debug.LogWarning("[HardBan] 延迟公告失败：" + e.Message); }
            }
        }

        /// <summary>开关切换时写一条本机日志，口径与霸体开关一致。</summary>
        internal static void Log(string what)
        {
            Debug.Log("[HardBan] " + what);
        }

        /// <summary>拉黑入口调用：拼一条带完整违规事项的公告并排队。</summary>
        internal static void Ban(string name, string why)
        {
            if (!Enabled) return;
            try
            {
                string who = Clean(string.IsNullOrEmpty(name) ? "未知玩家" : name, MaxName);
                string detail = Clean(string.IsNullOrEmpty(why) ? "违反反作弊规则" : why, 200);
                string text = Clean(who + " 违规：" + detail + "，已拉入黑名单", MaxText);
                Enqueue(text);
            }
            catch (System.Exception e) { Debug.LogWarning("[HardBan] 公告拼装失败：" + e.Message); }
        }

        /// <summary>改名也走全房公告，写清楚旧名、新名、SteamID 和当前拉黑状态。</summary>
        internal static void Rename(string oldName, string newName, string sid, bool banned)
        {
            if (!Enabled) return;
            try
            {
                string a = Clean(string.IsNullOrEmpty(oldName) ? "未知" : oldName, MaxName);
                string b = Clean(string.IsNullOrEmpty(newName) ? "未知" : newName, MaxName);
                // 仅房主面板保留完整编号，普通房间公告只显示便于辨认的尾号。
                string id = string.IsNullOrEmpty(sid) || sid.Length <= 4 ? "未知" : "…" + Clean(sid.Substring(sid.Length - 4), 4);
                string text = Clean("玩家「" + a + "」改名为「" + b + "」（SteamID " + id
                    + "，" + (banned ? "已拉黑" : "未拉黑") + "）", MaxText);
                Enqueue(text);
            }
            catch (System.Exception e) { Debug.LogWarning("[HardBan] 改名公告拼装失败：" + e.Message); }
        }

        static void Enqueue(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            float now = Time.unscaledTime;
            if ((text == _lastText && now - _last < 3f) || Pending.Contains(text)) return;   // 同一条短时间内不重复
            if (now - _last < MinGap)
            {
                if (Pending.Count < MaxPending) Pending.Enqueue(text);
                return;
            }
            Send(text);
        }

        /// <summary>1.0.23：霸体每秒提示这类需要固定节奏的浮窗，绕过去重与节流直接发。</summary>
        internal static void Tip(string text)
        {
            if (!Enabled || string.IsNullOrEmpty(text)) return;
            Send(text);
        }

        /// <summary>1.1.70：测试记录类公告。绕过节流直接发，但先清洗名字/富文本，避免横幅被撑爆。</summary>
        internal static void Record(string text)
        {
            if (!Enabled || string.IsNullOrEmpty(text)) return;
            Send(Clean(text, MaxText));
        }

        /// <summary>Core.Tick 每帧泵一次，把被节流压下的公告发出去。</summary>
        internal static void Tick()
        {
            PumpDelayed();
            if (Pending.Count == 0) return;
            if (Time.unscaledTime - _last < MinGap) return;
            Send(Pending.Dequeue());
        }

        static void Send(string text)
        {
            if (!HostGate.CanToggleMaster || !Enabled) return;
            _last = Time.unscaledTime;
            _lastText = text;

            // 房主本地：服务端广播不会回送到自己，单独显示一次
            try
            {
                var gm = MonoSingletonT<GameNotifyManager>.Instance;
                if (gm != null) gm.ShowCommonNotify(text, null, 4f);
            }
            catch { }

            // 其余客户端：复用原生电梯提示包，客户端侧就是顶部通知横幅
            try
            {
                var rm = MonoSingletonT<RoomManager>.Instance;
                if (rm != null) rm.BroadcastToAllExceptHost(new ElevatorTip_S2C { text = text });
            }
            catch (System.Exception e) { Debug.LogWarning("[HardBan] 全房公告发送失败：" + e.Message); }

            Sent++;
            Debug.Log("[HardBan] 全房公告：" + text);
        }

        /// <summary>清控制字符与富文本符号，并截断，防止名字把横幅撑爆或注入标签。</summary>
        static string Clean(string s, int max)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new System.Text.StringBuilder(s.Length);
            foreach (char ch in s)
            {
                if (ch < ' ') continue;
                if (ch == '<' || ch == '>') continue;
                sb.Append(ch);
                if (sb.Length >= max) break;
            }
            if (sb.Length > 0 && char.IsHighSurrogate(sb[sb.Length - 1])) sb.Length--;
            return sb.ToString().Trim();
        }

        internal static void ResetSession()
        {
            Pending.Clear();
            Delayed.Clear();
            _lastText = "";
            _last = -10f;
        }
    }
}
