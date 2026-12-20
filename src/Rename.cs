using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;

namespace WceHardBan
{
    /// <summary>
    /// 1.0.25：被拉黑玩家的头顶名字改成「原名，违反的规则」。
    ///
    /// 走的是游戏自带的 NameLabelComponent.SetName(name, sync: true)：
    ///   服务端改字 → BroadcastToAllExceptHost(SetNameResponse_S2C) → 客户端
    ///   RoomMessageHandler 收到后对该单位的 NameLabelComponent 覆写文本。
    /// 因此没装模组的客户端也能看到，不用新增网络消息。
    ///
    /// 只改显示标签，不动 RoleData.NetData.Name：名单匹配、结算、举报记录用的还是本名，
    /// 避免因为改名把已经拉黑的人认错。解除拉黑时换回本名。
    ///
    /// 1.1.17：名字来源与去重
    ///   客户端收到 SetNameResponse 会把 NetData.Name 一并改成标签（原版行为），
    ///   重进房间时单位刚建、真名还没同步，GetPlayerUnitName() 又会退回 playerName（就是标签），
    ///   于是每进一次就多拼一条原因，真名还可能退化成「玩家」。
    ///   现在：只读 NetData.Name、按 SteamID 记一份真名并在进程内始终以它为准、切掉尾巴上被写进去的原因，
    ///   真名未知时宁可不改，也不写「玩家」这种占位。
    /// </summary>
    internal static class Rename
    {
        const int MaxLabel = 64;     // 1.1.62：名字后面要带完整违规事项 + 30 秒踢出倒计时

        internal static bool Enabled = true;
        internal static int Applied;
        internal static int Renamed;

        static float _nextWatch;
        static readonly HashSet<string> _renameSeen = new HashSet<string>(StringComparer.Ordinal);
        static readonly Dictionary<string, float> _renameNoticeAt = new Dictionary<string, float>();

        /// <summary>
        /// 1.1.40：改名监测。每 2 秒对一次 NetData.Name，和第一次记下的真名比。
        ///   - 没拉黑：只记一条日志并计数，不动他，避免把正常改 Steam 昵称的人误伤；
        ///   - 已拉黑：按真名把头顶标签重写回去，不给他借改名换掉标签。
        /// 真名本身不会被覆盖（见 RealName）。
        /// </summary>
        internal static void Watch()
        {
            if (!Enabled) return;
            float now = Time.unscaledTime;
            if (now < _nextWatch) return;
            _nextWatch = now + 2f;

            List<Unit> snap;
            try
            {
                var pl = Core.PlayerList();
                if (pl == null || pl.Count == 0) return;
                snap = new List<Unit>(pl);
            }
            catch { return; }

            foreach (var u in snap)
            {
                if (u == null || !u.isPlayer || !u.isActived) continue;
                string sid = SidOf(u.UID);
                if (string.IsNullOrEmpty(sid)) continue;

                string raw = Clean(Core.RawNameOf(u));
                if (raw.Length == 0 || raw == "玩家") continue;

                string orig;
                if (!Orig.TryGetValue(sid, out orig) || string.IsNullOrEmpty(orig))
                {
                    Orig[sid] = raw;      // 第一次见到，记下来当真名
                    continue;
                }
                if (raw == orig) continue;
                if (raw.StartsWith(orig + "，", StringComparison.Ordinal)) continue;   // 我们写上去的标签

                string last;
                if (LastLabel.TryGetValue(sid, out last) && !string.IsNullOrEmpty(last) && raw == last) continue;

                if (!_renameSeen.Add(sid + "|" + raw)) continue;   // 同一对新旧只记一次
                Renamed++;
                bool banned = Core.IsBanned(u);
                Debug.Log("[HardBan] 改名：真名「" + orig + "」→ 现在「" + raw + "」（SteamID " + sid
                    + "，已拉黑=" + (banned ? "是" : "否") + "）");

                // 1.1.52：改名也写进全房系统提示，带旧名、新名、SteamID 和拉黑状态；
                // 同一 SteamID 8 秒内只提示一次，防止有人连续改名刷屏。
                float lastNotice;
                if (!_renameNoticeAt.TryGetValue(sid, out lastNotice) || now - lastNotice >= 8f)
                {
                    _renameNoticeAt[sid] = now;
                    try { Announce.Rename(orig, raw, sid, banned); } catch { }
                }

                if (banned && !Whitelist.Is(u))
                {
                    try { Apply(u.UID, orig, Core.ReasonOf(u.UID), Core.KickLeftOf(u.UID)); } catch { }
                }
            }
        }

        // SteamID → 真名（第一次见到的干净名字），进程内不再被标签覆盖
        static readonly Dictionary<string, string> Orig = new Dictionary<string, string>();
        // SteamID → 最近一次写上去的标签，用来识别「名字被标签污染了」
        static readonly Dictionary<string, string> LastLabel = new Dictionary<string, string>();

        /// <summary>把候选名字归一成真名：去控制符、切掉被写进去的原因、拒绝占位名。</summary>
        internal static string RealName(ulong uid, string candidate)
        {
            string name = Clean(candidate).Trim();
            if (name.Length == 0) return "";
            if (name == "玩家") return "";

            string sid = SidOf(uid);
            string stored;
            if (sid != null && Orig.TryGetValue(sid, out stored) && stored.Length > 0)
            {
                // 1.1.40：真名一旦记下就锁死。以前这里会接受「新名字」并覆盖，
                // 于是挂改一次名就把记录洗掉，标签和上报都跟着变。
                // 现在只在「这个名字就是我们自己写上去的标签」时才还原成真名。
                return stored;
            }
            if (sid != null && LastLabel.TryGetValue(sid, out stored) && name == stored)
                return Orig.TryGetValue(sid, out stored) ? stored : "";

            name = StripRuleSuffix(name);
            if (name.Length == 0 || name == "玩家") return "";
            if (sid != null) Orig[sid] = name;
            return name;
        }

        internal static void Apply(ulong uid, string realName, string why, int kickIn = -1)
        {
            if (!Enabled || uid == 0) return;
            try
            {
                var u = Core.UnitOf(uid);
                if (u == null || !u.isPlayer) return;
                var nl = u.GetComponent<NameLabelComponent>();
                if (nl == null) return;

                // 真名未知（刚进房还没同步）就别写，等下一轮；绝不写「玩家」
                string who = RealName(uid, string.IsNullOrEmpty(realName) ? Core.RawNameOf(u) : realName);
                if (string.IsNullOrEmpty(who)) return;

                string rule = Detail(why);
                string whoShort = Clip(who, 18);
                string tail = kickIn > 0 ? ("，" + kickIn + "秒后踢出") : "";
                int room = MaxLabel - whoShort.Length - 1 - tail.Length;
                if (room < 12) room = 12;
                string label = whoShort + "，" + Clip(rule, room) + tail;
                if (string.IsNullOrEmpty(label)) return;

                string sid = SidOf(uid);
                if (sid != null) LastLabel[sid] = label;

                // 已经是目标标签就不重复广播，省得满房刷包
                if (!string.IsNullOrEmpty(nl.playerName) && nl.playerName == label) return;

                nl.SetName(label, true);
                Applied++;
                Debug.Log("[HardBan] 名字标签：" + label);
            }
            catch (Exception e) { Debug.LogWarning("[HardBan] 改名失败：" + e.Message); }
        }

        /// <summary>解除拉黑：把标签换回真名。</summary>
        internal static void Restore(ulong uid, string realName)
        {
            try
            {
                var u = Core.UnitOf(uid);
                if (u == null || !u.isPlayer) return;
                var nl = u.GetComponent<NameLabelComponent>();
                if (nl == null) return;
                string name = RealName(uid, string.IsNullOrEmpty(realName) ? Core.RawNameOf(u) : realName);
                if (string.IsNullOrEmpty(name)) return;
                nl.SetName(name, true);
            }
            catch { }
        }

        /// <summary>1.1.54：名字标签保留完整违规事项，不再只取冒号前的规则名。</summary>
        static string Detail(string why)
        {
            if (string.IsNullOrEmpty(why)) return "违反反作弊规则";
            string s = Clean(why).Trim();
            if (s.Length == 0) return "违反反作弊规则";
            return s;
        }

        static string SidOf(ulong uid)
        {
            try
            {
                string sid = SteamId.Of(Core.UnitOf(uid));
                return string.IsNullOrEmpty(sid) ? null : sid;
            }
            catch { return null; }
        }

        /// <summary>
        /// 切掉「，原因」尾巴。只在逗号后面那截像规则名时才切，
        /// 避免把昵称本身带的逗号也吃掉。
        /// </summary>
        static string StripRuleSuffix(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            for (int guard = 0; guard < 4; guard++)
            {
                int c = s.IndexOf('，');
                if (c <= 0) break;
                string tail = s.Substring(c + 1);
                if (!LooksLikeRule(tail)) break;
                s = s.Substring(0, c).Trim();
            }
            return s;
        }

        static readonly string[] RuleKeys =
        {
            "传送", "穿墙", "飞行", "低空", "悬停", "高速", "超距", "刷物", "闪光", "烟雾",
            "伪造", "冒用", "身份", "抓人", "模型", "放大", "压扁", "删除", "销毁", "位移",
            "眩晕", "黑板", "课堂", "名单", "违规", "反作弊", "出生", "解封", "松绑",
            "踢出", "倒计时"
        };

        static bool LooksLikeRule(string tail)
        {
            if (string.IsNullOrEmpty(tail)) return false;
            if (tail.Length > 60) return false;         // 太长多半是昵称
            // 1.1.54：详细标签里可能带逗号（例如「刷剑……，冷却……」），
            // 只要开头是已知规则名就整段切掉，不能因为后面还有逗号就当成昵称。
            foreach (var k in RuleKeys)
                if (tail.StartsWith(k, StringComparison.Ordinal)) return true;
            if (tail.IndexOf("秒后踢出", StringComparison.Ordinal) >= 0) return true;
            if (tail.IndexOf('：') >= 0)
                foreach (var k in RuleKeys)
                    if (tail.IndexOf(k, StringComparison.Ordinal) >= 0) return true;
            return false;
        }

        static string Clean(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new StringBuilder(s.Length);
            foreach (char ch in s)
            {
                if (ch < ' ') continue;
                if (ch == '<' || ch == '>') continue;
                sb.Append(ch);
            }
            return sb.ToString().Trim();
        }

        static string Clip(string s, int max)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Length <= max ? s : s.Substring(0, max);
        }

        internal static void ResetSession()
        {
            Orig.Clear(); LastLabel.Clear();
            _renameSeen.Clear(); _renameNoticeAt.Clear();
            _nextWatch = 0f;
        }
    }
}
