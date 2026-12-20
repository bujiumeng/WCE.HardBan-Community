using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Mirror;
using UnityEngine;

namespace WceHardBan
{
    /// <summary>
    /// 强制黑名单核心：名单写在本模组自己的文件里，处罚链路全部用游戏原生接口，
    /// 不引用任何外部模组的类型或反射桥。
    /// </summary>
    internal static class Core
    {
        // ---------- 名单 ----------
        // IdBans：服务端 PlayerID（GUID），改名/身份切换都绕不过；Names：旧版名字条目，兼容并自动迁移
        internal static readonly HashSet<string> IdBans = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        internal static readonly HashSet<string> Names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        /// <summary>1.0.27：名单条目 → 违反的规则（详细）。写在 hardban.txt 每行的 tab 后面，重启后仍在。</summary>
        internal static readonly Dictionary<string, string> Notes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        static string _dir;
        static string _file;

        internal static int Bans;
        internal static int LastReasonAt;
        internal static string LastReason = "";

        sealed class Lock
        {
            internal ulong Uid;
            internal string Name;
            internal string Why;
            internal Vector3 Pos;
            internal int Floor;
            internal float Yaw;
            internal float NextTeleport;
            internal float NextState;
            internal float NextStun;
            internal float NextStop;
            internal bool HasPos;

            // 1.0.25：走廊排队位——同一层的关押者按拉黑顺序沿走廊排开，不再叠在一个点
            internal int Order;
            internal bool HasAnchor;
            internal Vector3 Anchor;
            internal Vector3 Fwd;
            internal float AnchorYaw;
            internal float NextRename;

            // 1.1.36：单位暂时不在（退出/重建/加载中）时保留关押记录，等他回来立刻重新抓
            internal bool Missing;
            internal float MissingSince;

            // 1.1.49：这个关押位到底是谁的。UID = Compose(座位号, 序号)，座位号会被后来的玩家复用，
            // 旧版只认 UID 就会把新来的普通玩家当成在押人员一直往走廊排队位里传送。
            internal string Pid;
            internal Unit Actor; // 缺少稳定身份时只允许本次生成的单位

            // 1.1.62：检测进入黑名单后 30 秒倒计时踢出。KickAt <= 0 表示不启用。
            // 只在这个人第一次被拉黑时设置，重复命中不会重置，避免一直刷检测就永远不踢。
            internal float KickAt;

            // 1.1.62：解除时要从原生抓捕名单里剔除的旧 UID。玩家重进/换单位后 UID 会变，
            // 只按当前 UID Remove 会漏掉旧条目，导致右上角已抓人数不回落。
            internal ulong CaughtUid;
        }

        static readonly Dictionary<ulong, Lock> Locks = new Dictionary<ulong, Lock>();
        static float _nextEnforce;
        static int _orderSeq;

        // 1.1.59：还没进房的连接先记下违规；等他建好玩家单位，再按名字落黑名单。
        // 以前 uid == 0 时 Hit 只丢包不记账，人一进房就洗白了。
        sealed class PendingBan
        {
            internal NetworkConnectionToClient Connection;
            internal string Why;
            internal string Name;
            internal float At;
        }
        static readonly Dictionary<int, PendingBan> PendingBans = new Dictionary<int, PendingBan>();

        /// <summary>1.0.25：同一层关押者的排队间距（米）。</summary>
        internal const float SlotGap = 1.4f;

        /// <summary>1.1.47：走廊排队允许的最大半长（米）。走廊两侧是墙，超出去就是墙里。</summary>
        internal const float MaxHalfSpan = 4.0f;

        /// <summary>
        /// 把某一层的关押者沿走廊排开：以走廊回位点为中点，按拉黑先后向两侧铺，
        /// 间距 SlotGap，朝向统一。人多了再重排，位置始终以中点为轴对称。
        /// 1.1.47：① 已经退出/正在重建（Missing）的人不占排队位，剩下的重新居中；
        /// ② 人数多到超出走廊长度时按人数压缩间距，总长不超过 ±MaxHalfSpan，避免排到墙外。
        /// </summary>
        static void Layout(int floor)
        {
            List<Lock> list = null;
            foreach (var l in Locks.Values)
            {
                if (!l.HasAnchor || l.Floor != floor) continue;
                if (l.Missing) continue;
                if (list == null) list = new List<Lock>();
                list.Add(l);
            }
            if (list == null || list.Count == 0) return;
            list.Sort((a, b) => a.Order.CompareTo(b.Order));
            float mid = (list.Count - 1) * 0.5f;
            float gap = SlotGap;
            if (list.Count > 1)
            {
                float fit = (MaxHalfSpan * 2f) / (list.Count - 1);
                if (fit < gap) gap = fit;
            }
            for (int i = 0; i < list.Count; i++)
            {
                float off = (i - mid) * gap;
                if (off > MaxHalfSpan) off = MaxHalfSpan;
                else if (off < -MaxHalfSpan) off = -MaxHalfSpan;
                list[i].Pos = list[i].Anchor + list[i].Fwd * off;
                list[i].HasPos = true;
            }
        }

        // 豁免与位置基准
        static readonly Dictionary<ulong, float> GraceUntil = new Dictionary<ulong, float>();
        static readonly Dictionary<ulong, Vector3> BasePos = new Dictionary<ulong, Vector3>();
        static readonly Dictionary<ulong, float> LastMoveAt = new Dictionary<ulong, float>();
        static readonly Dictionary<ulong, int> LastFloor = new Dictionary<ulong, int>();
        static readonly Dictionary<ulong, float> ServerTpAt = new Dictionary<ulong, float>();
        static readonly Dictionary<ulong, float> SelfTpAt = new Dictionary<ulong, float>();
        // 1.1.67：菜单「脱离卡死」（走廊归位）是服务端权威位移，只给移速判定 2 秒豁免。
        // 不能走 ServerTpAt，否则飞行和位置拉回也会一起被豁免。
        static readonly Dictionary<ulong, float> CorridorTpAt = new Dictionary<ulong, float>();
        const float CorridorSpeedGrace = 2f;
        static readonly HashSet<ulong> SkipOnce = new HashSet<ulong>();
        static float _nextWatch;
        static float TeleportGraceUntil;
        internal static int Rollbacks;

        // 1.1.52：房间生命周期。退出房间后服务端会停一次，再开新房间时 UID 会复用，
        // 旧 BasePos 如果不清，下一局就会把房主和回来的队友拉回上一个房间的坐标。
        static bool _wasServerActive;
        static object _lastRoom;

        /// <summary>整局状态切换（结算 / 回大厅）的全局传送豁免：这段时间内位置守卫只跟基准，不回拉。</summary>
        internal static void BeginTeleportGrace(float sec)
        {
            float t = Time.unscaledTime + sec;
            if (t > TeleportGraceUntil) TeleportGraceUntil = t;
        }

        /// <summary>
        /// 1.0.2：记一次「服务端自己发的传送」。校车 boarding、上课/结算传送、电梯、我们自己的拉回都走这条，
        /// 这些位移不是玩家走出来的，位置守卫和移速/飞行判定都要立刻重新起锚。
        /// </summary>
        internal static void NoteServerTeleport(ulong uid)
        {
            if (uid != 0) ServerTpAt[uid] = Time.unscaledTime;
        }

        internal static bool ServerTpRecent(ulong uid, float sec)
        {
            float t;
            return uid != 0 && ServerTpAt.TryGetValue(uid, out t) && Time.unscaledTime - t < sec;
        }

        /// <summary>
        /// 1.0.11：客户端自报的传送（他自己的移动包）。这是玩家「自己走出来的位移」，
        /// 不能算成系统传送，也不能凭它洗掉测速锚点——原来任何传送都会重新起锚，
        /// 外挂每 2 秒发一次自我传送就能永久免疫测速。
        /// </summary>
        internal static void NoteSelfTeleport(ulong uid)
        {
            if (uid != 0) SelfTpAt[uid] = Time.unscaledTime;
        }

        internal static bool SelfTpRecent(ulong uid, float sec)
        {
            float t;
            return uid != 0 && SelfTpAt.TryGetValue(uid, out t) && Time.unscaledTime - t < sec;
        }

        /// <summary>1.1.67：脱离卡死（走廊归位）成功执行后登记，仅用于移速判定的 2 秒豁免。</summary>
        internal static void NoteCorridorReturn(ulong uid)
        {
            if (uid != 0) CorridorTpAt[uid] = Time.unscaledTime;
        }

        internal static bool CorridorReturnSpeedGrace(ulong uid)
        {
            float t;
            return uid != 0 && CorridorTpAt.TryGetValue(uid, out t)
                && Time.unscaledTime - t < CorridorSpeedGrace;
        }
        internal static bool InTeleportGrace()
        {
            return Time.unscaledTime < TeleportGraceUntil;
        }

        /// <summary>
        /// 1.1.51：场景重载 / 换局时把位置基准整体作废。
        /// 之前 BasePos 只按 UID 记住上一局的坐标，教室场景重载要几秒，
        /// 2.5 秒豁免窗根本盖不住出生传送，于是第一帧就把人「拉回原点」——
        /// 表现就是进房间后的坐标和上一局一模一样（实测被拉回 8.5~11.1 米）。
        /// 清空以后，下一次采样直接在新出生点重新起锚，不会再回拉。
        /// </summary>
        internal static void ResetPoseBaselines()
        {
            BasePos.Clear();
            LastFloor.Clear();
            LastMoveAt.Clear();
            ServerTpAt.Clear();
            SelfTpAt.Clear();
            CorridorTpAt.Clear();
            SkipOnce.Clear();
            GraceUntil.Clear();
            _nextWatch = 0f;
            try { AnchorGuard.ClearAll(); } catch { }
            try { TeleportHold.Clear(); } catch { }
        }

        static float IdentityGraceUntil;

        /// <summary>每局结束（结算 / 回大厅）后的身份豁免：这段时间内「冒用教师身份」类规则不处罚、不丢包。</summary>
        internal static void BeginIdentityGrace(float sec)
        {
            float t = Time.unscaledTime + sec;
            if (t > IdentityGraceUntil) IdentityGraceUntil = t;
            Debug.Log("[HardBan] 身份豁免 " + sec.ToString("F0") + " 秒（换身份/结算期间不判冒用身份与位置）");
        }

        internal static bool InIdentityGrace()
        {
            return Time.unscaledTime < IdentityGraceUntil;
        }

        static float RoundGraceUntil;

        /// <summary>
        /// 1.1.44：整局开始 / 结算的传送窗口只给 2 秒，且只对「自己单位的位置/姿势/头部/动画」生效。
        /// 这两段时间游戏自己会大规模传送、重置单位、强制播放结算/开场动画，
        /// 各客户端上报的位置、姿势、动画、出生包全是原生行为，任何检测都会误伤。
        /// </summary>
        internal static void BeginRoundGrace(float sec, string why)
        {
            float t = Time.unscaledTime + sec;
            if (t > RoundGraceUntil) RoundGraceUntil = t;
            Debug.Log("[HardBan] 位置豁免 " + sec.ToString("F1") + " 秒（" + why + "）：只放行自己单位的位置/姿势/头部包，攻击包照判");
        }

        internal static bool InRoundGrace()
        {
            return Time.unscaledTime < RoundGraceUntil;
        }

        // 1.1.44：豁免窗内「自己单位位置包」的配额。
        // 以前窗口里位置包无限放行，挂卡着换局就能在这几秒里随便瞬移；
        // 现在 2 秒内 40 条以内才认，超出就按正常位置规则判（替别人发坐标本来就不吃豁免）。
        static readonly Dictionary<ulong, float> _rgAt = new Dictionary<ulong, float>();
        static readonly Dictionary<ulong, int> _rgN = new Dictionary<ulong, int>();
        internal static bool GraceQuota(ulong uid)
        {
            if (uid == 0) return true;
            float now = Time.unscaledTime;
            float at;
            if (!_rgAt.TryGetValue(uid, out at) || now - at >= 2f)
            {
                _rgAt[uid] = now;
                _rgN[uid] = 0;
            }
            int n;
            _rgN.TryGetValue(uid, out n);
            _rgN[uid] = ++n;
            return n <= 40;
        }

        internal static void BeginGrace(ulong uid, float sec)
        {
            if (uid != 0) GraceUntil[uid] = Time.unscaledTime + sec;
        }

        internal static bool InGrace(ulong uid)
        {
            float t;
            return uid != 0 && GraceUntil.TryGetValue(uid, out t) && Time.unscaledTime < t;
        }

        /// <summary>该玩家的走动包到达时间，用来区分「自己走的」和「被别人搬的」。</summary>
        internal static void NoteMove(ulong uid)
        {
            if (uid != 0) LastMoveAt[uid] = Time.unscaledTime;
        }

        // ---------- 启动 ----------

        internal static void Boot(WorstClassEver.ModAPI.ModContext ctx)
        {
            try
            {
                _dir = ctx != null && !string.IsNullOrEmpty(ctx.ConfigDirectory)
                    ? ctx.ConfigDirectory
                    : Path.Combine(Application.persistentDataPath, "wce.hardban");
                if (!Directory.Exists(_dir)) Directory.CreateDirectory(_dir);
                _file = Path.Combine(_dir, "hardban.txt");
                Load();
            }
            catch (Exception e)
            {
                Debug.LogWarning("[HardBan] 初始化名单失败：" + e.Message);
            }
        }

        static void Load()
        {
            IdBans.Clear();
            Names.Clear();
            Notes.Clear();
            try
            {
                if (!File.Exists(_file)) return;
                foreach (var raw in File.ReadAllLines(_file))
                {
                    var line = raw ?? "";
                    if (line.TrimStart().StartsWith("#")) continue;
                    // 1.0.27：新格式「ID<TAB>违反的规则」；旧文件是纯 ID/名字，照样能读
                    string key = line, note = "";
                    int tab = line.IndexOf('\t');
                    if (tab >= 0)
                    {
                        key = line.Substring(0, tab);
                        note = line.Substring(tab + 1).Trim();
                    }
                    var n = key.Trim();
                    if (n.Length == 0) continue;
                    if (LooksLikeId(n)) IdBans.Add(n);
                    else Names.Add(n);
                    if (note.Length > 0) Notes[n] = note;
                }
            }
            catch (Exception e) { Debug.LogWarning("[HardBan] 读取名单失败：" + e.Message); }
        }

        static bool LooksLikeId(string s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            Guid g;
            if (Guid.TryParse(s, out g)) return true;
            // 1.1.26：这游戏的 PlayerID 是 32 位十六进制，以前被当成「名字」读进 Names，
            // 导致重启后按 ID 封禁失效；这里一并认作 ID。
            if (s.Length != 32) return false;
            foreach (char c in s)
            {
                bool hex = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
                if (!hex) return false;
            }
            return true;
        }

        static bool Save()
        {
            try
            {
                if (string.IsNullOrEmpty(_file)) return false;
                var all = new List<string>();
                foreach (var id in IdBans) all.Add(Line(id));
                foreach (var n in Names) all.Add(Line(n));
                LocalFile.WriteAllLines(_file, all);
                return true;
            }
            catch (Exception e) { Debug.LogWarning("[HardBan] 保存名单失败：" + e.Message); return false; }
        }

        /// <summary>1.0.27：写盘时把违反的规则一并写进同一行，方便以后翻名单直接看原因。</summary>
        static string Line(string key)
        {
            string note;
            key = LocalFile.OneLine(key);
            if (Notes.TryGetValue(key, out note) && !string.IsNullOrEmpty(note))
                return key + "\t" + note.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');
            return key;
        }

        /// <summary>记/更新某个名单条目的违反原因。</summary>
        internal static void Note(string key, string why)
        {
            if (string.IsNullOrEmpty(key) || string.IsNullOrEmpty(why)) return;
            Notes[key] = why.Trim();
        }

        /// <summary>取某个名单条目登记过的违反原因，没有就返回空。</summary>
        internal static string NoteOf(string key)
        {
            string note;
            return !string.IsNullOrEmpty(key) && Notes.TryGetValue(key, out note) ? note : "";
        }

        /// <summary>取单位的服务端 PlayerID（RoleData），取不到返回空串。</summary>
        internal static string PlayerIdOf(Unit u)
        {
            if (u == null) return "";
            try { return (u.GetData<RoleData>()?.PlayerID ?? "").Trim(); }
            catch { return ""; }
        }

        /// <summary>统一封禁判定：先查 PlayerID，再查遗留名字。</summary>
        // 限于旧检测器自动生成的判词。任意人工说明或另一次独立违规不受影响。
        internal static bool UnderReview(string key)
        {
            if (string.IsNullOrEmpty(key) || (!IdBans.Contains(key) && !Names.Contains(key))) return false;
            var note = NoteOf(key);
            return note.StartsWith("远程松绑：远距离/非老师替别人松绑", StringComparison.Ordinal)
                || note.StartsWith("进食结束音缺少手持状态", StringComparison.Ordinal)
                || note.StartsWith("伪造手机音效：当前未使用对应手机", StringComparison.Ordinal);
        }

        internal static bool SameReview(string key, string reason)
        {
            return UnderReview(key) && string.Equals(NoteOf(key), reason, StringComparison.Ordinal);
        }

        internal static bool ResolveReview(string key, string reason, bool keep)
        {
            if (!SameReview(key, reason)) return false;
            var records = IdBans.Contains(key) ? IdBans : Names;
            if (keep) Notes[key] = "房主复核保留 · " + reason;
            else { records.Remove(key); Notes.Remove(key); }
            if (!Save())
            {
                records.Add(key);
                Notes[key] = reason;
                return false;
            }
            if (LooksLikeId(key)) Shared.DropReviewed(key);
            if (keep) EnforceNow();
            return true;
        }

        internal static int ReviewCount()
        {
            int count = 0;
            foreach (var key in LocalBanKeys()) if (UnderReview(key)) count++;
            return count;
        }

        internal static bool IsBanned(Unit u)
        {
            if (u == null || AiDecoy.IsDecoy(u.UID)) return false;
            string pid = PlayerIdOf(u);
            if (pid.Length > 0 && IdBans.Contains(pid) && !UnderReview(pid)) return true;
            // 1.1.1：共享名单优先按 SteamID64 的哈希命中，PlayerID 只作老条目的兼容
            if (Shared.Hit(pid, SteamId.Of(u))) return true;
            string n = NameOf(u);
            return n.Length > 0 && Names.Contains(n) && !UnderReview(n);
        }

        /// <summary>1.1.61：进房准入用，不依赖单位是否已经建出来。</summary>
        internal static bool IsBannedJoin(string pid, string kick)
        {
            pid = (pid ?? "").Trim();
            if (pid.Length > 0 && IdBans.Contains(pid) && !UnderReview(pid)) return true;
            string sid = SteamId.FromKick(kick);
            return Shared.Hit(pid, sid);
        }

        /// <summary>1.1.61：已拉黑的人还在刷包时，提前走原生踢人；拿不到 Steam 身份也能靠 PlayerID 挡回来。</summary>
        internal static bool IsBannedUid(ulong uid)
        {
            if (uid == 0) return false;
            Unit u = UnitOf(uid);
            if (u != null && IsBanned(u)) return true;
            string pid = PlayerIdOf(u);
            return pid.Length > 0 && IdBans.Contains(pid) && !UnderReview(pid);
        }

        /// <summary>1.1.61：先让原生把 Steam 身份写进本房踢人名单，再断开当前连接。</summary>
        internal static void KickAndBlock(NetworkConnectionToClient conn, ulong uid, string why)
        {
            if (conn == null || conn == NetworkServer.localConnection || !Sw.Master || Sw.Gray
                || uid == 0 || UidOf(conn) != uid || uid == SelfUid()) return;
            var target = UnitOf(uid);
            if (target == null || !target.isPlayer || Whitelist.Is(target)) return;
            string pid = "";
            try
            {
                Unit u = UnitOf(uid);
                pid = PlayerIdOf(u);
                var rm = MonoSingletonT<RoomManager>.Instance;
                if (rm != null) KickTracked(rm, uid, pid, conn);
            }
            catch (Exception e)
            {
                Debug.LogWarning("[HardBan] 原生踢人失败：" + e.Message);
            }
            try { RoomDiagnostics.KickRequested(conn); conn.Disconnect(); } catch { }
            Debug.Log("[HardBan] 已踢出并写入进房拦截：" + (string.IsNullOrEmpty(why) ? "网络攻击" : why)
                + "（PlayerID " + (pid.Length > 0 ? pid : "?") + "）");
        }

        /// <summary>1.1.62：30 秒倒计时到点后按 UID 踢出。名单还留着，重进会被 JoinBlock 拦。</summary>
        // 只登记本模组新增的原生房间限制，解封时不能移除房主原先手动踢出的记录。
        internal static void KickTracked(RoomManager rm, ulong uid, string pid, NetworkConnectionToClient conn)
        {
            string key = conn == null ? "" : (rm.GetLoginMessageHandler()?.GetKickIdentity(conn) ?? "");
            bool existed = key.Length > 0 && rm.IsPlayerKicked(key);
            if (conn != null && UidOf(conn) == uid) RoomDiagnostics.KickRequested(conn);
            rm.KickRoomPlayer(uid);
            if (!existed && key.Length > 0 && rm.IsPlayerKicked(key)) JoinBlock.Remember(pid, key);
        }

        internal static void KickByUid(ulong uid, string why)
        {
            if (uid == 0 || !Sw.Kick30 || !Sw.Master || uid == SelfUid()) return;
            Unit u = UnitOf(uid);
            if (u == null || !u.isPlayer || Whitelist.Is(u) || !IsLocked(uid)) return;
            string n = NameOf(u);
            string pid = PlayerIdOf(u);
            try
            {
                var rm = MonoSingletonT<RoomManager>.Instance;
                if (rm != null) KickTracked(rm, uid, pid, rm.GetConnectByPlayerUID(uid));
            }
            catch (Exception e) { Debug.LogWarning("[HardBan] 倒计时踢出失败：" + e.Message); }
            Debug.Log("[HardBan] 30 秒倒计时到点，踢出：" + (string.IsNullOrEmpty(n) ? ("UID " + uid) : n)
                + "（" + why + "，PlayerID " + (pid.Length > 0 ? pid : "?") + "）");
        }

        // ---------- 对外 ----------

        /// <summary>1.1.26：本地名单里的全部键（含早就不在房间里的人），给共享名单补传用。</summary>
        internal static IEnumerable<string> LocalBanKeys()
        {
            foreach (var id in IdBans) yield return id;
            foreach (var n in Names) yield return n;
        }

        static bool OwnsLock(Lock record, Unit player)
        {
            if (player == null || !player.isPlayer) return false;
            if (string.IsNullOrEmpty(record.Pid)) return ReferenceEquals(record.Actor, player);
            return string.Equals(record.Pid, PlayerIdOf(player), StringComparison.OrdinalIgnoreCase);
        }

        internal static bool IsLocked(ulong uid)
        {
            if (uid == 0 || !Locks.TryGetValue(uid, out var record)) return false;
            Unit player = UnitOf(uid);
            return player == null || OwnsLock(record, player);
        }

        internal static bool NameBanned(string name)
        {
            return !string.IsNullOrEmpty(name) && Names.Contains(name.Trim()) && !UnderReview(name.Trim());
        }

        internal static void SaveNames() { Save(); }

        /// <summary>界面手动拉黑：和检测命中走同一条处罚链路。</summary>
        internal static void BanUid(ulong uid, string why)
        {
            if (uid == 0) return;
            if (Sw.Gray) { Debug.Log("[HardBan] 灰度命中（不处罚）：" + why); return; }
            Kill(null, uid, why);
        }

        /// <summary>界面解除：停止处罚、ID/名字除名、完整复原，并给一段豁免期吸收客户端回弹的坐标。</summary>
        internal static void ManualBan(ulong uid)
        {
            if (!HostGate.CanToggleMaster || uid == 0) return;
            Kill(null, uid, "手动拉黑");
        }

        internal static void UnbanUid(ulong uid)
        {
            Unit u = UnitOf(uid);
            // 1.4.15：优先读 RoleData.NetData.Name 的真名。GetPlayerUnitName 在名字未同步时
            // 会退回 NameLabelComponent.playerName，也就是我们自己写上去的“真名，原因”标签，
            // 用它去 Names.Remove 会删不掉，导致解除后同一局仍被判在名单里。
            string n = RawNameOf(u);
            if (n.Length == 0) n = NameOf(u);
            string pid = PlayerIdOf(u);

            // 1.1.62：解除云端共享黑名单。
            // 共享板是公开的，不能直接删别人的条目；本机写入 share-ignore.txt，
            // 让 Shared.Hit / JoinBlock / 检测入口都先看这条忽略记录。
            try { Shared.Suppress(pid, SteamId.Of(u), n); } catch { }

            bool changed = false;
            if (pid.Length > 0 && IdBans.Remove(pid)) changed = true;
            if (n.Length > 0 && Names.Remove(n)) changed = true;
            if (pid.Length > 0 && Notes.Remove(pid)) changed = true;
            if (n.Length > 0 && Notes.Remove(n)) changed = true;
            if (changed) Save();
            JoinBlock.Forget(pid);
            ReleaseLock(uid, n);

            // 1.4.05：换单位/重进后 UID 会变，旧 UID 上的锁可能还挂着；
            // 只解除当前 UID 会留下旧锁，表现就是“面板已经解除，人还在走廊卡着”。
            // 只按 PlayerID 把同一人的残留锁一并清掉；当前 UID 已经处理过。
            try
            {
                var stale = new List<Lock>();
                foreach (var l in Locks.Values)
                {
                    if (l == null || l.Uid == uid) continue;
                    bool samePid = pid.Length > 0 && !string.IsNullOrEmpty(l.Pid)
                        && string.Equals(l.Pid, pid, StringComparison.OrdinalIgnoreCase);
                    if (samePid) stale.Add(l);
                }
                foreach (var l in stale)
                {
                    Unit cur = UnitOf(l.Uid);
                    if (cur != null && !OwnsLock(l, cur)) { Locks.Remove(l.Uid); continue; }
                    ReleaseLock(l.Uid, l.Name);
                }
            }
            catch (Exception e) { Debug.LogWarning("[HardBan] 解除残留锁异常：" + e.Message); }
        }

        /// <summary>1.1.62：面板上的“本局处罚”只数真正在房间里、正在被关押/名单命中的活人。
        /// 不能再用 Names.Count 冒充，否则解除一个按 PlayerID 拉黑的人时数字不会回落。</summary>
        internal static int InRoomPunishedCount()
        {
            int n = 0;
            var pl = Players();
            if (pl == null) return 0;
            foreach (var u in pl)
            {
                if (u == null || !u.isPlayer) continue;
                try
                {
                    if (Whitelist.Is(u)) continue;
                    if (IsLocked(u.UID) || IsBanned(u)) n++;
                }
                catch { }
            }
            return n;
        }

        internal static int BanListCount()
        {
            return IdBans.Count + Names.Count;
        }

        internal static int WhitelistCount()
        {
            return Whitelist.Count;
        }

        /// <summary>1.1.62：还剩多少秒踢出；没有倒计时返回 -1。</summary>
        internal static int KickLeftOf(ulong uid)
        {
            Lock l;
            if (!Sw.Kick30) return -1;
            if (!IsLocked(uid) || !Locks.TryGetValue(uid, out l) || l.KickAt <= 0f) return -1;
            float left = l.KickAt - Time.unscaledTime;
            if (left <= 0f) return 0;
            return Mathf.CeilToInt(left);
        }

        /// <summary>只解处罚不动名单（名单由调用方处理）。</summary>
        static void ReleaseLock(ulong uid, string name)
        {
            Lock l;
            if (!Locks.TryGetValue(uid, out l))
            {
                Detect.Forget(uid);
                AnchorGuard.Forget(uid);
                SpeedBuffGuard.Forget(uid);
                return;
            }

            Unit u = UnitOf(uid);
            if (u != null && !OwnsLock(l, u)) { Locks.Remove(uid); return; }
            Vector3 at = Vector3.zero;
            bool hasAt = false;
            if (l != null && l.HasPos) { at = l.Pos; hasAt = true; }
            else if (u != null) { at = u.Position; hasAt = true; }

            Locks.Remove(uid);

            // 1.0.25：解除后把名字标签换回本名
            Rename.Restore(uid, name);

            if (u != null) RestoreFull(u, at, u.Rotation.y);

            // 1.0.29：解除拉黑要把这个人从「已抓捕」名单里划掉。
            // 原生 OnStudentGetRelease 才会做这件事，我们这套关押/解除是绕开着押链手动复原的，
            // 不划掉的话右上角抓捕进度、CalculateProgressGap 和「全部制服」判定都还把他算在内，
            // 同时目标分也会少他那一份（FlowGuard 那边会在下次读取目标分时把份额加回来）。
            try
            {
                var cm = MonoSingletonT<ClassroomManager>.Instance;
                if (cm != null && cm.catchedPlayerList != null)
                {
                    bool removed = cm.catchedPlayerList.Remove(uid);
                    if (l != null && l.CaughtUid != 0 && l.CaughtUid != uid)
                    {
                        Unit old = UnitOf(l.CaughtUid);
                        if (old == null || OwnsLock(l, old)) removed |= cm.catchedPlayerList.Remove(l.CaughtUid);
                    }

                    // 1.1.62：玩家重进/换单位后 UID 会变，列表里可能留的是旧 UID。
                    // 再按 PlayerID 扫一遍，避免“4:7 解除后还是 4:7”这种计数不回落。
                    string pid = l != null ? l.Pid : PlayerIdOf(UnitOf(uid));
                    if (!string.IsNullOrEmpty(pid))
                    {
                        for (int i = cm.catchedPlayerList.Count - 1; i >= 0; i--)
                        {
                            Unit cu = UnitOf(cm.catchedPlayerList[i]);
                            if (cu == null) continue;
                            if (PlayerIdOf(cu) == pid)
                            {
                                cm.catchedPlayerList.RemoveAt(i);
                                removed = true;
                            }
                        }
                    }

                    if (removed)
                    {
                        var publish = typeof(ClassroomManager).GetMethod("PublishCaughtStudents",
                            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                        if (publish != null) publish.Invoke(cm, null);
                        Debug.Log("[HardBan] 解除后已从抓捕名单剔除：" + (string.IsNullOrEmpty(name) ? ("UID " + uid) : name)
                            + "（剩 " + cm.catchedPlayerList.Count + " 人）");
                    }
                }
            }
            catch (Exception e) { Debug.LogWarning("[HardBan] 解除后剔除抓捕名单失败：" + e.Message); }

            try { FlowGuard.NoteUnban(uid); } catch { }   // 1.0.29：解除即把目标分份额加回来

            // 先按服务端关押点发一次权威位置：客户端若接受，解除瞬间两边就一致
            if (u != null && hasAt) PushTeleport(u, at, u.Rotation.y, FloorOf(u));

            if (hasAt) BasePos[uid] = at;
            else if (u != null) BasePos[uid] = u.Position;
            LastFloor[uid] = u != null ? FloorOf(u) : 0;
            ServerTpAt[uid] = Time.unscaledTime;

            // 1.0.11：解除后必须立刻恢复收包。
            // 丢包闸门只看 Locks 表（Blocked → IsLocked），Locks 上面已经删了；
            // 这里再把锁位窗口和各类限流窗口清掉，避免刚放出来的一两秒还在丢他的移动包。
            try
            {
                TeleportHold.ClearFor(uid);
                AnchorGuard.Forget(uid);
                Detect.Forget(uid);
                SpeedBuffGuard.Forget(uid);
            }
            catch (Exception e) { Debug.LogWarning("[HardBan] 解除后复位失败：" + e.Message); }

            if (Sw.UnbanGrace) BeginGrace(uid, 3f);
            Debug.Log("[HardBan] 解除 " + (string.IsNullOrEmpty(name) ? ("UID " + uid) : name)
                + (Sw.UnbanGrace ? "（3 秒豁免：不做检测、不回滚位置）" : ""));
        }

        /// <summary>解除后完整复原：木桩释放、挂载修正、同步恢复、速度清零、状态归 Idle。每项独立 try。</summary>
        static void RestoreFull(Unit u, Vector3 at, float yaw)
        {
            // 1. 若绑在木桩：登记释放
            try
            {
                var um = MonoSingletonT<UnitManager>.Instance;
                if (um != null && um.unitsDict != null)
                {
                    foreach (var x in um.unitsDict.Values)
                    {
                        var p = x?.GetComponent<PunishPillarComponent>();
                        if (p != null && p.BoundStudentUID == u.UID) p.OnResponseReleaseStudent();
                    }
                }
            }
            catch (Exception e) { Debug.LogWarning("[HardBan] 木桩释放失败：" + e.Message); }

            // 1.1：服务端自己也清掉 BeCatched 的 catcher，否则服务端仍把人当成“被抓着”，
            // 移动校验/结束判定会继续按被抓处理。客户端由下面第 3 步的释放消息同步。
            try
            {
                var bc = u.GetComponent<BeCatchedComponent>();
                if (bc != null) bc.OnGetReleased(at, new Vector3(0f, yaw, 0f));
            }
            catch (Exception e) { Debug.LogWarning("[HardBan] 服务端解除抓捕失败：" + e.Message); }

            // 2. 挂载修正：必须广播（sendMsg=true）。以前传 false 只改房主本地，
            // 目标客户端的 MountingPointNet/StopSync 仍停在木桩上，解除后同一局里人还是动不了。
            try
            {
                MountingPointDataNet fix = default(MountingPointDataNet);
                fix.HaveValue = true;
                fix.isSync = true;
                fix.UseLocalPose = false;
                fix.resetLocalScale = true;
                fix.MountingUID = 0UL;
                fix.MountingPoint = EUnitPartType.None;
                u.SetMountingPoint(fix, true);
            }
            catch (Exception e) { Debug.LogWarning("[HardBan] 挂载复原失败：" + e.Message); }

            // 2.1：原生停止同步也是本地状态，房主这边清掉；客户端靠上面的挂载广播
            //（SetMountingPoint 内部会按 isSync 重新 SetStopSyncState）恢复。
            // 这里必须传 poseChanged=false：true 会让服务端姿态流等待 anchor，
            // 之后服务端会丢弃该玩家所有普通位置包，远端副本就永久停在刷新点。
            try { u.GetComponent<SyncTransformComponet>()?.SetStopSyncState(false, false); } catch { }

            // 3. 补一条原生释放消息给客户端。模组的绑桩是服务端直接做的，客户端通常没有
            // PunishPillarComponent.BoundStudentUID/绑定版本，走 pillarUID=0 的分支不校验绑桩，
            // 直接执行 BeCatched.OnGetReleased + 状态回 0，避免“房主解了、客户端还卡着”。
            SendReleased(u, at, yaw);

            // 4. 速度清零
            try { u.GetComponent<ForceComponent>()?.SetVelocity(Vector3.zero); } catch { }

            // 5. 清掉眩晕坐地姿势，避免解除后还保持被抓时的动画
            ClearStunPose(u.UID);

            // 6. 强制回到 PlayerIdle：退出 102/103 等动作状态
            RestoreIdle(u);
        }

        /// <summary>房主解除关押时，通知所有观察者清理真实挂载。离座不走这里。</summary>
        internal static void SendReleaseToAll(RoomManager rm, Unit u, StudentReleaseMessageResponse_S2C msg)
        {
            try
            {
                if (rm == null || u == null) return;
                rm.BroadcastToAllExceptHost(msg);
                SyncAnchorRepair.SendFor(u, "房主补发释放");
                SyncRecovery.NoteReleased(u, "房主补发释放");
                Debug.Log("[HardBan] 释放广播完成：目标=" + NameOf(u) + " UID=" + u.UID);
            }
            catch (Exception e) { Debug.LogWarning("[HardBan] 释放广播失败：" + e.Message); }
        }

        /// <summary>把“解除关押”的原生 S2C 补发给客户端，走 pillarUID=0 分支，不依赖客户端绑桩校验。</summary>
        static void SendReleased(Unit u, Vector3 at, float yaw)
        {
            try
            {
                var rm = MonoSingletonT<RoomManager>.Instance;
                if (rm == null || u == null) return;
                StudentReleaseMessageResponse_S2C msg = default(StudentReleaseMessageResponse_S2C);
                msg.studentUID = u.UID;
                msg.pillarUID = 0UL;
                msg.teacherUID = 0UL;
                msg.hasReleasePosition = true;
                msg.releasePosition = at;
                msg.hasReleaseYaw = true;
                msg.releaseYaw = yaw;
                SendReleaseToAll(rm, u, msg);
                Debug.Log("[HardBan] 解除同步已广播：UID " + u.UID + "，释放位置 " + at);
            }
            catch (Exception e) { Debug.LogWarning("[HardBan] 发送解除关押失败：" + e.Message); }
        }

        internal static void UnbanName(string name)
        {
            if (string.IsNullOrEmpty(name)) return;
            string n = name.Trim();
            bool removed;
            if (LooksLikeId(n)) { removed = IdBans.Remove(n); }
            else { removed = Names.Remove(n); }
            Notes.Remove(n);
            if (!removed) return;
            // 1.1.62：离线解除也要把云端共享条目在本机忽略掉，否则下次进房还会被 Shared 命中。
            if (LooksLikeId(n))
            {
                try { Shared.Suppress(n, "", n); } catch { }
                JoinBlock.Forget(n);
                // 离线解封也要撤掉留给重连者的临时锁。
                foreach (var l in new List<Lock>(Locks.Values))
                {
                    if (!string.Equals(l.Pid, n, StringComparison.OrdinalIgnoreCase)) continue;
                    var current = UnitOf(l.Uid);
                    if (current == null || !OwnsLock(l, current)) Locks.Remove(l.Uid);
                }
            }
            Save();
            var pl = Players();
            if (pl == null) return;
            foreach (var p in pl)
            {
                if (p == null) continue;
                bool match = LooksLikeId(n)
                    ? string.Equals(PlayerIdOf(p), n, StringComparison.OrdinalIgnoreCase)
                    : string.Equals(NameOf(p), n, StringComparison.OrdinalIgnoreCase);
                if (match)
                {
                    try { Shared.Suppress(PlayerIdOf(p), SteamId.Of(p), NameOf(p)); } catch { }
                    ReleaseLock(p.UID, NameOf(p));
                }
            }
        }

        internal static string ReasonOf(ulong uid)
        {
            Lock l;
            return IsLocked(uid) && Locks.TryGetValue(uid, out l) ? (l.Why ?? "") : "";
        }

        internal static List<Unit> PlayerList()
        {
            return Players();
        }

        /// <summary>
        /// 1.1.65：房间真实人数与真实玩家单位。
        /// UnitManager.playerList 只包含已经生成单位的玩家，准备阶段/换层时会比房间人数少；
        /// Room.GetPlayers() 是服务端的房间名册，能拿到还没生成单位的玩家。
        /// </summary>
        internal static int RoomPlayerCount()
        {
            try
            {
                var rm = MonoSingletonT<RoomManager>.Instance;
                if (rm != null && rm.CurrentRoom != null)
                {
                    int n = 0;
                    foreach (var pair in rm.CurrentRoom.GetPlayers())
                    {
                        var u = pair.Value;
                        if (u != null && u.isPlayer && !AiDecoy.IsDecoy(u.UID)) n++;
                    }
                    if (n > 0) return n;
                }
            }
            catch { }
            var pl = PlayerList();
            if (pl == null) return 0;
            int real = 0;
            foreach (var u in pl)
                if (u != null && u.isPlayer && !AiDecoy.IsDecoy(u.UID)) real++;
            return real;
        }

        internal static List<Unit> RoomPlayerList()
        {
            var list = new List<Unit>();
            try
            {
                var rm = MonoSingletonT<RoomManager>.Instance;
                var room = rm != null ? rm.CurrentRoom : null;
                if (room != null)
                {
                    foreach (var u in room.GetPlayers().Values)
                        if (u != null && u.isPlayer && !AiDecoy.IsDecoy(u.UID)) list.Add(u);
                    if (list.Count > 0) return list;
                }
            }
            catch { }
            var pl = PlayerList();
            if (pl != null)
                foreach (var u in pl)
                    if (u != null && u.isPlayer && !AiDecoy.IsDecoy(u.UID)) list.Add(u);
            return list;
        }

        /// <summary>离线名单快照：ID 条目与遗留名字合并，供面板解除。</summary>
        internal static string[] NamesSnapshot()
        {
            var set = new HashSet<string>(IdBans, StringComparer.OrdinalIgnoreCase);
            foreach (var n in Names) set.Add(n);
            var arr = new string[set.Count];
            set.CopyTo(arr);
            Array.Sort(arr, StringComparer.OrdinalIgnoreCase);
            return arr;
        }

        /// <summary>
        /// 1.1.59：人还没进房、还没名字时先记下违规。
        /// 只记连接号；等进房拿到名字后再补黑名单和头顶标签。
        /// </summary>
        internal static void RecordPreJoin(NetworkConnectionToClient conn, string why)
        {
            if (!NetworkServer.active || conn == null) return;
            if (conn == NetworkServer.localConnection) return;
            int id;
            try { id = conn.connectionId; } catch { return; }
            if (PendingBans.TryGetValue(id, out var old) && ReferenceEquals(old.Connection, conn)
                && Time.unscaledTime - old.At <= 120f) return;
            PendingBans[id] = new PendingBan { Connection = conn, Why = why ?? "", At = Time.unscaledTime };
            Debug.Log("[HardBan] 未进房违规已记录：连接 " + id + "：" + why);
            // 尚未绑定到真人，不提前广播“已拉黑”。
        }

        /// <summary>进房请求里带了名字，先存下来；等单位为建好时写标签用。</summary>
        internal static void RememberPreJoinName(NetworkConnectionToClient conn, string name)
        {
            if (conn == null || string.IsNullOrEmpty(name)) return;
            int id;
            try { id = conn.connectionId; } catch { return; }
            PendingBan p;
            if (!PendingBans.TryGetValue(id, out p) || !ReferenceEquals(p.Connection, conn)) return;
            p.Name = name.Trim();
            PendingBans[id] = p;
        }

        /// <summary>进房完成后落实之前的违规：按名字拉黑，头顶标签会带上原因。</summary>
        internal static bool ApplyPreJoin(NetworkConnectionToClient conn)
        {
            if (!NetworkServer.active || conn == null) return false;
            int id;
            try { id = conn.connectionId; } catch { return false; }
            PendingBan p;
            if (!PendingBans.TryGetValue(id, out p) || !ReferenceEquals(p.Connection, conn)) return false;
            if (Time.unscaledTime - p.At > 120f || conn == NetworkServer.localConnection)
            {
                PendingBans.Remove(id);
                return false;
            }
            if (!Sw.Master) return false;

            ulong uid = UidOf(conn);
            if (uid == 0) return false;
            Unit u = UnitOf(uid);
            if (u == null || !u.isPlayer || !u.isActived) return false;

            PendingBans.Remove(id);
            if (Sw.Gray || Whitelist.Is(u) || AiDecoy.IsDecoy(uid)) return false;
            string why = string.IsNullOrEmpty(p.Why) ? "进房前发送违规包" : p.Why;
            Debug.Log("[HardBan] 进房后落实未进房违规："
                + (string.IsNullOrEmpty(p.Name) ? ("UID " + uid) : p.Name) + "：" + why);
            try { Kill(conn, uid, why, true, p.Name); } catch (Exception e) { Debug.LogWarning("[HardBan] 进房后拉黑失败：" + e.Message); }
            return true;
        }

        internal static void ForgetConnection(NetworkConnectionToClient connection)
        {
            if (connection == null) return;
            int id = connection.connectionId;
            if (PendingBans.TryGetValue(id, out var waiting) && ReferenceEquals(waiting.Connection, connection))
                PendingBans.Remove(id);
            SteamId.Invalidate();
            Detect.ForgetConnection(connection);
            PacketGuard.ForgetConnection(connection);
            AntiBomb.ForgetConnection(connection);
        }

        /// <summary>兜底：连接已经建好单位但没赶上进房后置时，每 0.25 秒补一次。</summary>
        static void PumpPreJoin()
        {
            if (PendingBans.Count == 0) return;
            List<int> ids = null;
            List<NetworkConnectionToClient> ready = null;
            foreach (var kv in PendingBans)
            {
                NetworkConnectionToClient c = null;
                try { NetworkServer.connections.TryGetValue(kv.Key, out c); } catch { }
                if (c == null || !ReferenceEquals(c, kv.Value.Connection) || Time.unscaledTime - kv.Value.At > 120f)
                {
                    if (ids == null) ids = new List<int>();
                    ids.Add(kv.Key);
                    continue;
                }
                if (ready == null) ready = new List<NetworkConnectionToClient>();
                ready.Add(c);
            }
            if (ids != null)
                foreach (int id in ids) PendingBans.Remove(id);
            if (ready != null)
                foreach (var c in ready) ApplyPreJoin(c);
        }

        /// <summary>检测命中：写死名字黑名单，并立刻执行整套处罚。</summary>
        internal static void Kill(NetworkConnectionToClient conn, ulong uid, string why, bool announce = true, string nameHint = null)
        {
            if (!NetworkServer.active) return;
            if (!Sw.Master) return;   // 1.1.82：总开关关闭或非房主锁死时，任何处罚链都不执行
            if (uid == 0 || AiDecoy.IsDecoy(uid)) return;
            ulong self = SelfUid();
            if (self != 0 && uid == self) return;

            Unit u = UnitOf(uid);
            if (u == null || !u.isPlayer || (conn != null && (conn == NetworkServer.localConnection || UidOf(conn) != uid))) return;

            // 白名单：自动与手动拉黑全部拦截，先取消白名单才能处罚（按 PlayerID 与名字双重判定）
            if (Whitelist.Is(u))
            {
                string wn = NameOf(u);
                Debug.Log("[HardBan] 白名单豁免，拉黑已拦截：" + (string.IsNullOrEmpty(wn) ? ("UID " + uid) : wn) + "（原因：" + why + "）");
                return;
            }

            string name = !string.IsNullOrEmpty(nameHint) ? nameHint.Trim() : NameOf(u);
            // 新条目一律写 PlayerID；同时把对应遗留名字移除（迁移）。
            // 取不到 PlayerID 时只做当次关押、不持久化。
            string pid = PlayerIdOf(u);
            string verifiedSid = SteamId.ForRecord(u);
            ViolationBook.Record(u, pid, verifiedSid, name, why);
            bool changed = false;
            if (pid.Length > 0)
            {
                if (IdBans.Add(pid)) changed = true;
                if (name.Length > 0 && Names.Remove(name)) changed = true;
                // 1.0.27：把这次违反的规则写进名单行，下次命中直接用这条描述
                if (NoteOf(pid) != (why ?? "").Trim()) { Note(pid, why); changed = true; }
                if (name.Length > 0 && Notes.Remove(name)) changed = true;
            }
            if (changed) Save();

            LastReason = why ?? "";
            LastReasonAt = Mathf.RoundToInt(Time.unscaledTime);
            Bans++;
            bool fresh = !IsLocked(uid);
            if (fresh) Toasts.Push(uid, name, why);

            // 1.1.81：低性能模式。炸房/销毁/刷物这类命中如果继续走走廊关押，
            // 会不断广播传送、状态和旋转包，低配客户端可能先被这些处罚包拖死。
            // 只对这类攻击跳过关押演出，直接按名单踢出；普通检测的处罚链不变。
            if (Sw.LowPerf && IsBombReason(why))
            {
                try
                {
                    var rm = MonoSingletonT<RoomManager>.Instance;
                    if (rm != null && uid != 0) KickTracked(rm, uid, pid, conn ?? rm.GetConnectByPlayerUID(uid));
                }
                catch (Exception e) { Debug.LogWarning("[HardBan] 低性能模式踢出失败：" + e.Message); }
                Debug.Log("[HardBan] 低性能模式：跳过走廊关押，直接踢出 "
                    + (string.IsNullOrEmpty(name) ? ("UID " + uid) : name) + "（" + why + "）");
                try { Shared.Report(pid, verifiedSid, name, why); } catch { }
                return;
            }

            LockOn(uid, name, why);

            // 1.1.62：第一次进入黑名单时开始 30 秒倒计时；重复命中不重置。
            // 1.1.66：面板可关闭自动踢出，关闭时保持 KickAt=0，只关押不踢。
            if (Sw.Kick30)
            {
                try
                {
                    Lock lk;
                    if (Locks.TryGetValue(uid, out lk) && lk.KickAt <= 0f)
                        lk.KickAt = Time.unscaledTime + 30f;
                }
                catch { }
            }

            try { FlowGuard.NoteBan(uid); } catch { }   // 1.0.29：拉黑即扣目标分份额
            if (fresh && announce) Announce.Ban(name, why);   // 首次拉黑才向全房发浮窗，重复命中不刷屏
            Shared.Report(pid, verifiedSid, name, why);   // 拿到 SteamID 才写共享板
        }

        static bool IsBombReason(string why)
        {
            if (string.IsNullOrEmpty(why)) return false;
            return why.Contains("炸房") || why.Contains("刷包") || why.Contains("刷物")
                || why.Contains("出生包") || why.Contains("销毁");
        }

        static void LockOn(ulong uid, string name, string why)
        {
            if (AiDecoy.IsDecoy(uid)) return;
            Unit u = UnitOf(uid);

            // 1.1.36：同一个人换了单位（退出重进/换身份）时，把旧 UID 的关押记录清掉，
            // 只保留最新这一条，避免走廊排队位被同一个人的旧记录占两份。
            if (u != null)
            {
                string pid0 = PlayerIdOf(u);
                if (pid0.Length > 0)
                {
                    List<ulong> stale = null;
                    foreach (var kv in Locks)
                    {
                        if (kv.Key == uid) continue;
                        Unit o = UnitOf(kv.Key);
                        if (o == null) continue;
                        if (PlayerIdOf(o) == pid0)
                        {
                            if (stale == null) stale = new List<ulong>();
                            stale.Add(kv.Key);
                        }
                    }
                    if (stale != null)
                    {
                        foreach (ulong k in stale)
                        {
                            Locks.Remove(k);
                            Debug.Log("[HardBan] 关押记录换新单位：清掉旧 UID " + k + "（同一 PlayerID）");
                        }
                    }
                }
            }

            Lock l;
            if (!Locks.TryGetValue(uid, out l) || (u != null && !OwnsLock(l, u)))
            {
                l = new Lock { Uid = uid, Name = name, Why = why, Yaw = 0f, Actor = u,
                    KickAt = Sw.Kick30 ? Time.unscaledTime + 30f : 0f };
                try { if (u != null) l.Pid = PlayerIdOf(u); }
                catch { }
                // 1.1.62：如果拉黑时他已经在原生抓捕名单里，记下当时的 UID，解除时一起清。
                try
                {
                    var cm0 = MonoSingletonT<ClassroomManager>.Instance;
                    if (cm0 != null && cm0.catchedPlayerList != null
                        && cm0.catchedPlayerList.Contains(uid)) l.CaughtUid = uid;
                }
                catch { }
                Locks[uid] = l;
                Debug.Log("[HardBan] 拉黑 " + (string.IsNullOrEmpty(name) ? ("UID " + uid) : name) + "：" + why);
            }
            else
            {
                l.Why = why;
                if (!string.IsNullOrEmpty(name)) l.Name = name;
            }

            if (u == null) return;

            // 锚点：本层走廊回位点；取不到就锁他当前站的位置
            try
            {
                int floor = FloorOf(u);
                l.Floor = floor;
                Vector3 pt;
                Vector3 fwd;
                float yaw;
                if (CorridorPointEx(floor, out pt, out fwd, out yaw))   // 内置：走廊回位点，不给关
                {
                    l.Anchor = pt;
                    l.Fwd = fwd;
                    l.AnchorYaw = yaw;
                    l.HasAnchor = true;
                    l.Order = ++_orderSeq;
                    Layout(floor);
                    l.HasPos = true;
                    l.Yaw = yaw;
                }
                else
                {
                    l.Pos = u.Position;
                    l.HasPos = true;
                    l.Yaw = u.Rotation.y;
                    Debug.Log("[HardBan] 第 " + floor + " 层没有走廊回位点，改锁当前位置");
                }
            }
            catch { l.HasPos = false; }

            if (Sw.Freeze) StopSync(u);
            if (Sw.CaughtAnim) ApplyCaught(uid);
            Teleport(u, l, 0f);
            if (Sw.Purge) PurgeItems(uid);
            // 1.1.54：拉黑当下就把详细原因写进头顶名字，不等下一轮 5 秒刷新
            try { Rename.Apply(uid, l.Name, l.Why, KickLeftOf(uid)); } catch { }
        }

        // ---------- 每帧泵 ----------

        /// <summary>1.1.52：房间换实例 / 服务端停开时清位置基准，避免跨房间沿用旧坐标。</summary>
        internal static void WatchRoomLifecycle()
        {
            bool active = NetworkServer.active;
            if (!active && !_wasServerActive) return;
            object room = null;
            try
            {
                var rm = MonoSingletonT<RoomManager>.Instance;
                if (rm != null && rm.CurrentRoom != null && rm.CurrentRoom.RoomID >= 0)
                {
                    room = rm.CurrentRoom;
                }
            }
            catch { }

            bool justStarted = active && !_wasServerActive;
            bool roomChanged = active && !justStarted && room != null && _lastRoom != null
                && !ReferenceEquals(room, _lastRoom);
            if (roomChanged || (!active && _wasServerActive)) ResetSession();
            if (justStarted || roomChanged)
            {
                Tune.Recalc();
                ResetPoseBaselines();
                BeginTeleportGrace(8f);
                BeginRoundGrace(3f, "新房间");
                JoinSpeedGuard.ResetSession();
                Debug.Log("[HardBan] 新房间开始：位置基准已清空，8 秒内只起锚不回拉");
                UpdateCheck.Nudge("进入房间");
            }
            else if (!active && _wasServerActive)
            {
                ResetPoseBaselines();
                JoinSpeedGuard.ResetSession();
                Debug.Log("[HardBan] 房间已关闭：位置基准已清空");
                UpdateCheck.Nudge("退出房间");
            }

            _wasServerActive = active;
            // 场景重建时 CurrentRoom 可能短暂为空，不能把读不到当成换房。
            if (!active || room != null)
            {
                _lastRoom = active ? room : null;
            }
        }

        // 只清上一房间的易失状态。名单、开关、待传队列和更新记录继续保留。
        static void ResetSession()
        {
            PendingBans.Clear(); Locks.Clear();
            _rgAt.Clear(); _rgN.Clear();
            PlayerCache.Clear(); PlayerCacheSource = null; PlayerCacheFrame = -1;
            _nextEnforce = 0f;
            _orderSeq = 0;
            TeleportGraceUntil = RoundGraceUntil = IdentityGraceUntil = 0f;
            MapRefresh.ResetSession();
            Detect.ResetSession();
            SteamId.Invalidate();
            JoinBlock.ResetSession();
            RoomDiagnostics.ResetSession();
            PacketGuard.ResetSession();
            AntiBomb.Reset();
            Announce.ResetSession();
            FxGuard.ResetSession();
            Rename.ResetSession();
            RoleWatch.ResetSession();
            SoundMuteGuard.ResetSession();
            FlowGuard.ResetSession();
            SpawnGuard.ResetSession();
            Armor.ResetSession();
            PillarGuard.ResetSession();
            PillarFieldGuard.ResetScene();
            SpeedBuffGuard.ResetSession();
            ItemScaleGuard.ResetSession();
            VictimGuard.ResetSession();
            AiDecoy.ResetSession();
            IdentityRefresh.Reset();
            SeatRelay.ResetSession();
            SyncSanitizer.ResetSession();
            SyncAnchorRepair.ResetSession();
            SyncRecovery.ResetSession();
            StuckGuard.ResetSession();
            WallCross.Reset();
        }

        internal static void Tick()
        {
            if (!NetworkServer.active || !HostGate.CanToggleMaster) return;
            var room = MonoSingletonT<RoomManager>.Instance?.CurrentRoom;
            if (room == null || room.RoomID < 0) return;
            float now = Time.unscaledTime;

            Tune.Tick();

            if (now >= _nextEnforce)
            {
                _nextEnforce = now + 1f;
                RebindLocks();
                EnforceList();
            }
            Pump(now);
            Announce.Tick();
            WatchTransfers(now);
        }

        /// <summary>
        /// 位置守卫：玩家一次轮询里横跳超过阈值，就把服务端位置拉回上一次的基准。
        /// 只纠正、不拉黑——外挂把别人搬过来、或客户端延迟回弹，都不会变成误封。
        /// </summary>
        static void WatchTransfers(float now)
        {
            if (now < _nextWatch) return;
            _nextWatch = now + 0.5f;
            if (!Sw.TpGuard) return;

            var pl = Players();
            if (pl == null) return;

            // 结算 / 回大厅 / 开局 / 场景重载：系统会把全房传送，这段窗口只把基准搬到新位置，不回拉
            if (InTeleportGrace() || InRoundGrace())
            {
                foreach (var u in pl)
                {
                    if (u == null || !u.isPlayer) continue;
                    BasePos[u.UID] = u.Position;
                    LastFloor[u.UID] = FloorOf(u);
                    SkipOnce.Remove(u.UID);
                }
                return;
            }

            foreach (var u in pl)
            {
                if (u == null || !u.isPlayer || !u.isActived) continue;
                ulong id = u.UID;
                int fl = FloorOf(u);

                // 1.1.51：房主自己的位置永远不回拉。服务端就在本机，本机客户端的位置才是权威；
                // 拉回去只会把自己钉在上一局的坐标上（实测每局进房间被拉回 8~11 米，坐标不变）。
                if (id == SelfUid())
                {
                    BasePos[id] = u.Position;
                    LastFloor[id] = fl;
                    continue;
                }

                // 关押中 / 刚解除豁免：基准跟着当前位置走，不判
                if (IsLocked(id))
                {
                    BasePos[id] = u.Position;
                    LastFloor[id] = fl;
                    continue;
                }

                // 外挂攻击受害者（强制上跳/夹子等）：保护窗口内基准跟随，不回拉不拉黑
                if (VictimGuard.IsProtected(id))
                {
                    BasePos[id] = u.Position;
                    LastFloor[id] = fl;
                    continue;
                }

                // 白名单：位置守卫不拉，基准跟着走
                if (Whitelist.Is(u))
                {
                    BasePos[id] = u.Position;
                    LastFloor[id] = fl;
                    continue;
                }

                float g;
                if (GraceUntil.TryGetValue(id, out g))
                {
                    if (now < g)
                    {
                        BasePos[id] = u.Position;
                        LastFloor[id] = fl;
                        continue;
                    }
                    // 豁免刚结束：放过他回弹的那一次大位移，只把基准搬到新位置
                    GraceUntil.Remove(id);
                    SkipOnce.Add(id);
                    BasePos[id] = u.Position;
                    LastFloor[id] = fl;
                    continue;
                }

                Vector3 b;
                if (!BasePos.TryGetValue(id, out b))
                {
                    BasePos[id] = u.Position;
                    LastFloor[id] = fl;
                    continue;
                }

                int lf;
                if (LastFloor.TryGetValue(id, out lf) && lf != fl)
                {
                    BasePos[id] = u.Position;   // 换层不是瞬移
                    LastFloor[id] = fl;
                    continue;
                }

                float d = Vector3.Distance(b, u.Position);
                if (d <= Tune.JumpThreshold)
                {
                    BasePos[id] = u.Position;
                    continue;
                }

                if (Mathf.Abs(u.Position.y - b.y) > 3f)
                {
                    BasePos[id] = u.Position;   // 跳楼 / 电梯
                    continue;
                }

                float tp;
                if (ServerTpAt.TryGetValue(id, out tp) && now - tp < 1.5f)
                {
                    BasePos[id] = u.Position;   // 服务端自己刚传的
                    continue;
                }

                float mv;
                bool self = LastMoveAt.TryGetValue(id, out mv) && now - mv < 0.4f;

                if (SkipOnce.Remove(id))
                {
                    // 豁免后的第一次大位移（客户端回弹到本地坐标）直接认下
                    BasePos[id] = u.Position;
                    LastFloor[id] = fl;
                    continue;
                }

                PushTeleport(u, b, u.Rotation.y, lf > 0 ? lf : fl);
                ServerTpAt[id] = now;
                BasePos[id] = b;
                Rollbacks++;
                Debug.Log("[HardBan] 位置跳变 " + d.ToString("F1") + " 米，已拉回原点（不拉黑）："
                    + NameOf(u) + (self ? "，本端上报" : "，疑似他人搬运"));
            }
        }

        /// <summary>名单上的人只要在场，不管进房还是改名，都自动套同一套处罚。</summary>
        /// <summary>1.1.36：按当前楼层重新起锚（走廊回位点优先，取不到才原地锁）。</summary>
        static void Reanchor(Lock l, Unit u)
        {
            try
            {
                int floor = FloorOf(u);
                l.Floor = floor;
                Vector3 pt, fwd;
                float yaw;
                if (CorridorPointEx(floor, out pt, out fwd, out yaw))
                {
                    l.Anchor = pt;
                    l.Fwd = fwd;
                    l.AnchorYaw = yaw;
                    l.HasAnchor = true;
                    if (l.Order <= 0) l.Order = ++_orderSeq;
                    Layout(floor);
                    // 1.1.47：位置交给排队算法，不再用中点覆盖，否则新抓回来的人会站到别人身上
                    l.HasPos = true;
                    l.Yaw = yaw;
                }
                else
                {
                    l.Pos = u.Position;
                    l.HasPos = true;
                    l.Yaw = u.Rotation.y;
                    l.HasAnchor = false;
                }
            }
            catch { }
        }

        /// <summary>1.1.36：开局/结算切换时主动重申一遍所有关押，不等每秒扫描，也不等玩家先动。</summary>
        internal static void ReassertLocks()
        {
            if (Locks.Count == 0) return;
            if (!Sw.Master) return;
            try { RebindLocks(); } catch { }
            int n = 0;
            float now = Time.unscaledTime;
            foreach (var l in new List<Lock>(Locks.Values))
            {
                Unit u = UnitOf(l.Uid);
                if (u == null || !u.isActived)
                {
                    if (!l.Missing) { l.Missing = true; l.MissingSince = now; }
                    continue;
                }
                if (!OwnsLock(l, u) || Whitelist.Is(u)) continue;
                l.Missing = false;
                Reanchor(l, u);                    // 按当前楼层重新起锚，回走廊位
                l.NextState = 0f;
                l.NextTeleport = 0f;
                l.NextStop = 0f;
                if (Sw.Freeze) StopSync(u);
                if (Sw.CaughtAnim) ApplyCaught(l.Uid);
                n++;
            }
            if (n > 0) Debug.Log("[HardBan] 重申关押：" + n + " 人立刻回到被抓状态（剩余记录 " + Locks.Count + "）");
        }

        /// <summary>1.1.36：立刻扫一遍名单（开局用，不等下一秒）。</summary>
        internal static void EnforceNow()
        {
            try { EnforceList(); } catch { }
        }

        static void EnforceList()
        {
            if (!Sw.Master) return;
            if (IdBans.Count == 0 && Names.Count == 0 && Shared.Count == 0) return;
            var pl = Players();
            if (pl == null) return;
            ulong self = SelfUid();
            foreach (var u in pl)
            {
                if (u == null || !u.isPlayer) continue;
                if (self != 0 && u.UID == self) continue;
                if (Whitelist.Is(u)) continue;   // 白名单不重新关押

                // 旧版名字名单继续按原键匹配，不将碰巧同名的玩家固化为永久 ID 条目。
                string n = NameOf(u);
                string pid = PlayerIdOf(u);
                if (!IsBanned(u)) continue;
                if (IsLocked(u.UID)) continue;
                // 1.0.27：命中时把名单里登记的详细原因挂到名字上（旧条目没有原因就写「名单命中」）
                string why = UnderReview(pid) ? "" : NoteOf(pid);
                if (why.Length == 0 && !UnderReview(n)) why = NoteOf(n);
                if (why.Length == 0) why = Shared.ReasonOf(pid, SteamId.Of(u));
                LockOn(u.UID, n, why.Length > 0 ? why : "名单命中");
            }
        }

        /// <summary>
        /// 1.1.50：单位重建（一键解控换身份、换局）以后 UID 会变，关押记录还挂在旧 UID 上，
        /// 表现出来就是「黑名单玩家第二局没进抓捕名单」。这里按 PlayerID 把记录挪到新单位上。
        /// </summary>
        static void RebindLocks()
        {
            if (Locks.Count == 0) return;
            var pl = Players();
            if (pl == null) return;
            foreach (var l in new List<Lock>(Locks.Values))
            {
                bool hasPid = !string.IsNullOrEmpty(l.Pid);
                if (!hasPid) continue; // 临时记录不能按同名迁移给另一人
                Unit cur = UnitOf(l.Uid);
                string curPid = "";
                try { if (cur != null) curPid = PlayerIdOf(cur); } catch { }
                if (hasPid && !string.IsNullOrEmpty(curPid)
                    && string.Equals(curPid, l.Pid, StringComparison.OrdinalIgnoreCase)) continue;
                Unit hit = null;
                foreach (var u in pl)
                {
                    if (u == null || !u.isPlayer || Whitelist.Is(u)) continue;
                    if (u.UID != l.Uid && Locks.ContainsKey(u.UID)) continue;
                    if (!string.Equals(PlayerIdOf(u), l.Pid, StringComparison.OrdinalIgnoreCase)) continue;
                    hit = u;
                    break;
                }
                if (hit == null) continue;

                ulong oldUid = l.Uid;
                Locks.Remove(oldUid);
                l.Uid = hit.UID;
                l.Actor = hit;
                l.Missing = false;
                l.NextState = 0f;
                l.NextTeleport = 0f;
                l.NextStop = 0f;
                Locks[l.Uid] = l;
                try { Reanchor(l, hit); } catch { }
                try { if (Sw.Freeze) StopSync(hit); } catch { }
                try { if (Sw.CaughtAnim) ApplyCaught(l.Uid); } catch { }
                Debug.Log("[HardBan] 关押记录换到新单位："
                    + (string.IsNullOrEmpty(l.Name) ? ("UID " + l.Uid) : l.Name)
                    + "（旧 UID " + oldUid + " → 新 UID " + l.Uid + "，按 "
                    + "PlayerID 匹配）");
            }
        }

        static readonly List<Lock> LockFrame = new List<Lock>();

        static void Pump(float now)
        {
            PumpPreJoin();
            if (Locks.Count == 0 || LockFrame.Count != 0) return;
            LockFrame.AddRange(Locks.Values);
            try { PumpLocks(now); }
            finally { LockFrame.Clear(); }
        }

        static void PumpLocks(float now)
        {
            List<ulong> dead = null;
            foreach (var l in LockFrame)
            {
                if (!Locks.TryGetValue(l.Uid, out var current) || !ReferenceEquals(l, current)) continue;
                Unit u = UnitOf(l.Uid);
                if (u != null && (Whitelist.Is(u) || !u.isPlayer
                    || (string.IsNullOrEmpty(l.Pid) && !ReferenceEquals(l.Actor, u))))
                {
                    if (dead == null) dead = new List<ulong>();
                    dead.Add(l.Uid);
                    continue;
                }
                if (u != null && !string.IsNullOrEmpty(l.Pid))
                {
                    // 1.1.49：座位号被新玩家占了（UID 复用）——这条锁不属于他，直接丢掉；
                    // 原违规者回来时仍会按 PlayerID 从名单里重新抓，不会漏。
                    string now0 = "";
                    try { now0 = PlayerIdOf(u); }
                    catch { }
                    if (now0.Length == 0) continue; // 身份重建中，暂不套用旧锁
                    if (!string.Equals(now0, l.Pid, StringComparison.OrdinalIgnoreCase))
                    {
                        if (dead == null) dead = new List<ulong>();
                        dead.Add(l.Uid);
                        Debug.Log("[HardBan] 关押位换了人（UID 复用）：清掉旧记录 "
                            + (string.IsNullOrEmpty(l.Name) ? ("UID " + l.Uid) : l.Name) + "，不牵连新玩家");
                        continue;
                    }
                }
                if (u != null && string.IsNullOrEmpty(l.Pid))
                {
                    // 1.1.49：老记录没写 PlayerID，补一次；补出来的人不在名单里，说明这锁本来就不属于他。
                    string pid1 = "";
                    try { pid1 = PlayerIdOf(u); }
                    catch { }
                    if (!string.IsNullOrEmpty(pid1))
                    {
                        // 1.1.50：共享名单命中的玩家不在 IdBans 里，以前这里只查 IdBans/Names，
                        // 会把他自己的关押记录当成「别人的」丢掉，第二局就漏抓。
                        bool mine = IsBanned(u);
                        if (!mine)
                        {
                            if (dead == null) dead = new List<ulong>();
                            dead.Add(l.Uid);
                            Debug.Log("[HardBan] 关押位换了人（UID 复用）：清掉旧记录 "
                                + (string.IsNullOrEmpty(l.Name) ? ("UID " + l.Uid) : l.Name) + "，不牵连新玩家");
                            continue;
                        }
                        l.Pid = pid1;
                    }
                }

                // 1.1.62：进入黑名单满 30 秒，且仍在名单/关押中，就踢出。
                // 1.1.66：关闭「30 秒后踢出」后取消已有倒计时，只保留关押处罚。
                if (!Sw.Kick30 && l.KickAt > 0f) l.KickAt = 0f;
                if (Sw.Kick30 && l.KickAt > 0f && now >= l.KickAt && u != null && u.isActived)
                {
                    if (Whitelist.Is(u))
                    {
                        l.KickAt = 0f;
                    }
                    else if (IsBanned(u) || IsLocked(l.Uid))
                    {
                        KickByUid(l.Uid, l.Why);
                        l.KickAt = 0f;   // 只踢一次；保留关押记录，原生断开后由 Missing 逻辑收尾
                    }
                    else
                    {
                        l.KickAt = 0f;
                    }
                }

                if (u == null || !u.isActived)
                {
                    // 1.1.36：不再立刻把锁删掉。单位重建/退出重进/加载中都会走到这里，
                    // 之前直接 Remove 就出现「这一小段没被抓」；现在保留记录，单位回来立刻重抓，
                    // 超过 5 分钟还没回来才当垃圾清掉，避免残留占走廊位。
                    if (!l.Missing)
                    {
                        l.Missing = true;
                        l.MissingSince = now;
                        Debug.Log("[HardBan] 关押目标暂时不在（退出/重建）：保留关押记录，"
                            + (string.IsNullOrEmpty(l.Name) ? ("UID " + l.Uid) : l.Name) + "，回来立刻重抓");
                        // 1.1.47：他这一位空出来，剩下的人立刻重新居中，别留一个空档把人挤到墙外
                        Layout(l.Floor);
                    }
                    else if (now - l.MissingSince > 300f)
                    {
                        if (dead == null) dead = new List<ulong>();
                        dead.Add(l.Uid);
                    }
                    continue;
                }
                if (l.Missing)
                {
                    // 单位回来了：按当前楼层重新起锚（走廊回位点），立刻补状态与位置
                    l.Missing = false;
                    Reanchor(l, u);
                    l.NextState = 0f;
                    l.NextStun = 0f;
                    l.NextTeleport = 0f;
                    l.NextStop = 0f;
                    if (Sw.Purge) PurgeItems(l.Uid);   // 单位重建/重连时补清一次，不再每 2 秒全场景轮询
                    if (Sw.Freeze) StopSync(u);
                    if (Sw.CaughtAnim) ApplyCaught(l.Uid);
                    Debug.Log("[HardBan] 关押目标回来了：立刻重新锁定 "
                        + (string.IsNullOrEmpty(l.Name) ? ("UID " + l.Uid) : l.Name));
                }
                if (string.IsNullOrEmpty(l.Name))
                {
                    // 1.1.17：只认 NetData.Name，且过一遍真名归一整（切掉曾经被写进去的原因）
                    string n = Rename.RealName(l.Uid, RawNameOf(u));
                    if (!string.IsNullOrEmpty(n)) l.Name = n; // 显示名不能写成永久封禁依据
                }
                if (!l.HasPos) { l.Pos = u.Position; l.Floor = FloorOf(u); l.HasPos = true; }

                // 1.1.11：关押点跟着房间当前楼层走。房间换层后，被关的人不再锁在旧楼层的走廊，
                // 而是整体挪到新楼层的走廊回位点重新排队（同一层队列按拉黑顺序重排）。
                int room = RoomFloor();
                if (room > 0 && l.Floor != room)
                {
                    int old = l.Floor;
                    Vector3 tp; Vector3 fw; float yw;
                    if (CorridorPointEx(room, out tp, out fw, out yw))
                    {
                        l.Floor = room;
                        l.Anchor = tp;
                        l.Fwd = fw;
                        l.AnchorYaw = yw;
                        l.HasAnchor = true;
                        Layout(old);
                        Layout(room);
                        l.NextTeleport = 0f;
                        Debug.Log("[HardBan] 关押点随楼层切换：" + (string.IsNullOrEmpty(l.Name) ? ("UID " + l.Uid) : l.Name)
                            + " 第 " + old + " 层 → 第 " + room + " 层");
                    }
                    else
                    {
                        l.Floor = room;            // 新楼层没有走廊回位点：原地锁，至少楼层号对得上
                        l.Pos = u.Position;
                        l.HasPos = true;
                        l.HasAnchor = false;
                        Layout(old);
                    }
                }

                if (Sw.Freeze && now >= l.NextStop) { l.NextStop = now + 0.5f; StopSync(u); }
                if (Sw.CaughtAnim && now >= l.NextState)
                {
                    // 1.1.36：重申间隔 1 秒 → 0.25 秒，状态被原生流程冲掉时更快补回“被抓”
                    l.NextState = now + 0.25f;
                    if (u.CurState() != 102) ApplyCaught(l.Uid);
                    else if (now >= l.NextStun)
                    {
                        // 晚进来的客户端只会收到状态 102（Caught），每 2 秒补一次眩晕姿势
                        l.NextStun = now + 2f;
                        ApplyStunPose(l.Uid);
                    }
                }
                if (now >= l.NextTeleport)
                {
                    l.NextTeleport = now + 0.05f;   // 20Hz 压位置 + 18° 递增 → 约一秒一圈
                    if (Sw.Spin) l.Yaw += 18f;
                    if (l.Yaw > 360f) l.Yaw -= 360f;
                    Teleport(u, l, l.Yaw);
                }
                // 1.4.44：清物品只在拉黑、单位重建/重连时执行。
                // 这里不再每 2 秒扫描全场景，避免 O（关押人数 × 全单位数） 的周期峰值。

                // 1.0.25：名字改成「原名，违反的规则」，客户端会重新同步名字标签；被重置就再刷
                // 1.1.58：5 秒 → 0.5 秒，配合改名包拦截，循环改名也盖不掉
                if (now >= l.NextRename)
                {
                    l.NextRename = now + 0.5f;
                    int kickLeft = (Sw.Kick30 && l.KickAt > 0f)
                        ? Mathf.Max(0, Mathf.CeilToInt(l.KickAt - now)) : -1;
                    Rename.Apply(l.Uid, l.Name, l.Why, kickLeft);
                }
            }
            if (dead != null)
            {
                var floors = new HashSet<int>();
                foreach (var id in dead)
                {
                    Lock l;
                    if (Locks.TryGetValue(id, out l) && l.HasAnchor) floors.Add(l.Floor);
                    Locks.Remove(id);
                }
                foreach (var f in floors) Layout(f);
            }
        }

        // ---------- 处罚动作 ----------

        static void StopSync(Unit u)
        {
            try { u.GetComponent<SyncTransformComponet>()?.SetStopSyncState(true); } catch { }
        }

        /// <summary>用游戏自己的状态 102（被抓）广播，然后把姿势覆盖成眩晕坐地。</summary>
        static void ApplyCaught(ulong uid)
        {
            try
            {
                var h = Handler();
                if (h == null) return;
                UnitStateMessageRequest_C2S req = default(UnitStateMessageRequest_C2S);
                req.UnitUID = uid;
                req.StateID = 102;
                req.forceOnLocal = true;
                h.OnUnitStateMessageRequest(NetworkServer.localConnection, req);
            }
            catch (Exception e) { Debug.LogWarning("[HardBan] 抓人动作失败：" + e.Message); }
            ApplyStunPose(uid);
        }

        /// <summary>
        /// 被拉黑的人保持「被抓」状态，但动画改成眩晕坐地：
        /// 清掉 Caught，播 Stun。只改姿势，不动关押、位置、转圈和处罚。
        /// </summary>
        static void ApplyStunPose(ulong uid)
        {
            Unit u = UnitOf(uid);
            if (u == null) return;
            try
            {
                var anim = u.GetComponent<AnimationComponent>();
                if (anim != null)
                {
                    // 先清掉被抓动作层的残留状态，再播眩晕；否则 CaughtLayer 会压住 Stun
                    anim.ResetCatchAnim();
                    anim.PlayAnim("Stun", ESyncAnimType.Bool, "true");
                }
            }
            catch { }
            SendAnim(uid, "Caught", false);
            SendAnim(uid, "Stun", true);
        }

        /// <summary>解除拉黑时把眩晕姿势清掉，避免放出来后还保持坐地。</summary>
        static void ClearStunPose(ulong uid)
        {
            Unit u = UnitOf(uid);
            if (u != null)
            {
                try { u.GetComponent<AnimationComponent>()?.PlayAnim("Stun", ESyncAnimType.Bool, "false"); } catch { }
            }
            SendAnim(uid, "Stun", false);
        }

        /// <summary>把动画参数广播给除房主外的所有客户端；房主本地已经直接播过。</summary>
        static void SendAnim(ulong uid, string param, bool value)
        {
            try
            {
                var rm = MonoSingletonT<RoomManager>.Instance;
                if (rm == null) return;
                ChangeAnimationResponse_S2C msg = default(ChangeAnimationResponse_S2C);
                msg.UnitUID = uid;
                msg.ParamHash = UnityEngine.Animator.StringToHash(param);
                msg.ParamType = ESyncAnimType.Bool;
                msg.BoolValue = value;
                msg.ClearBeforeAct = true;
                rm.BroadcastToAllExceptHost(msg);
            }
            catch { }
        }

        /// <summary>解除时强制回到 PlayerIdle（状态 0），与游戏原生 ForceChangeStateAndSync(PlayerIdle) 同路径。</summary>
        internal static void RestoreIdle(Unit u)
        {
            try
            {
                var h = Handler();
                if (h == null || u == null) return;
                UnitStateMessageRequest_C2S req = default(UnitStateMessageRequest_C2S);
                req.UnitUID = u.UID;
                req.StateID = 0;
                req.forceOnLocal = true;
                h.OnUnitStateMessageRequest(NetworkServer.localConnection, req);
            }
            catch (Exception e) { Debug.LogWarning("[HardBan] 动作复原失败：" + e.Message); }
        }

        /// <summary>带旋转的传送：服务端应用并广播给除房主外所有人，只改朝向不改锚点。</summary>
        static void Teleport(Unit u, Lock l, float yaw)
        {
            PushTeleport(u, l.Pos, yaw, l.Floor);
        }

        /// <summary>向指定位置发一次权威传送，并把它记成「服务端主动传送」，位置守卫不会当成瞬移。</summary>
        internal static void PushTeleport(Unit u, Vector3 pos, float yaw, int floor)
        {
            if (u == null) return;
            try
            {
                var h = Handler();
                if (h == null) return;
                UnitTeleportPositionMessageRequest_C2S msg = default(UnitTeleportPositionMessageRequest_C2S);
                msg.unitUID = u.UID;
                msg.position = pos;
                msg.rotation = new Vector3(0f, yaw, 0f);
                msg.floor = floor > 0 ? floor : 1;
                h.OnUnitTeleportPositionMessageRequest(NetworkServer.localConnection, msg);
                ServerTpAt[u.UID] = Time.unscaledTime;
            }
            catch { }
        }

        /// <summary>逐个销毁该玩家生成的道具。归属用服务端校验过的 joinId，不看可伪造的 CreaterUID。</summary>
        static float _nextPurgeSceneLog;

        /// <summary>
        /// 1.4.37：判断单位是不是“玩家生成的道具”。
        /// 只允许 StudentStudyItem / StudentTrickItem；场景布局、课桌、抽屉、
        /// 画板、假 NPC 都不属于清物品范围。
        /// </summary>
        internal static bool IsPlayerSpawnedProp(Unit u)
        {
            try
            {
                if (u == null) return false;
                EUnitType t = u.UnitType;
                if (t != EUnitType.StudentStudyItem && t != EUnitType.StudentTrickItem)
                    return false;

                // 双保险：新画室的抽屉即使类型判断出错，也绝不进销毁请求。
                if (u.GetComponent<DrawerComponent>() != null) return false;
                Transform tr = u.transform;
                if (tr != null && tr.GetComponent<DoodleDrawerConfig>() != null) return false;
                return true;
            }
            catch { return false; }
        }

        internal static void PurgeItems(ulong uid)
        {
            try
            {
                var um = MonoSingletonT<UnitManager>.Instance;
                if (um == null || um.unitsDict == null) return;
                var h = Handler();
                if (h == null) return;

                List<ulong> hit = null;
                int skippedScene = 0;
                foreach (var u in um.unitsDict.Values)
                {
                    if (u == null || !u.isActived || u.isPlayer) continue;
                    if (CreatorOf(u) != uid) continue;

                    // 1.4.37：清物品只清玩家生成的道具。教室布局、课桌、抽屉、画板、
                    // 假 NPC 等场景单位即使 joinId 归到被封目标名下，也不能进销毁请求。
                    // 美术教室的 Chouti1/2 带 DrawerComponent + DoodleDrawerConfig，
                    // 课桌带 TableConfig；这些对象被清掉会表现为“抽屉/课桌直接消失”。
                    if (!IsPlayerSpawnedProp(u))
                    {
                        skippedScene++;
                        continue;
                    }
                    if (hit == null) hit = new List<ulong>();
                    hit.Add(u.UID);
                }
                if (skippedScene > 0 && Time.unscaledTime >= _nextPurgeSceneLog)
                {
                    _nextPurgeSceneLog = Time.unscaledTime + 10f;
                    Debug.Log("[HardBan] 清物品跳过场景单位 " + skippedScene
                        + " 个（含抽屉/课桌/画板等），只清玩家生成道具；本次清道具 "
                        + (hit == null ? 0 : hit.Count) + " 个");
                }
                if (hit == null) return;
                foreach (var id in hit)
                {
                    UnitDestroyMessageRequest_C2S req = default(UnitDestroyMessageRequest_C2S);
                    req.unitUID = id;
                    req.nextFrameBack = false;
                    h.OnUnitDestroyMessageRequest(NetworkServer.localConnection, req);
                }
            }
            catch (Exception e) { Debug.LogWarning("[HardBan] 清物品失败：" + e.Message); }
        }

        internal static ulong CreatorOf(Unit u)
        {
            try
            {
                uint join = (uint)(u.UID >> 32);
                if (join == 0) return 0;
                var pl = Players();
                if (pl == null) return 0;
                ulong hit = 0;
                int n = 0;
                foreach (var p in pl)
                {
                    if (p == null) continue;
                    if ((uint)(p.UID >> 32) != join) continue;
                    hit = p.UID;
                    if (++n > 1) return 0;      // 前缀撞车，无法唯一归属
                }
                return n == 1 ? hit : 0;
            }
            catch { return 0; }
        }

        // ---------- 基础查询 ----------

        static UnitMessageHandler Handler()
        {
            try { return MonoSingletonT<RoomManager>.Instance.GetUnitMessageHandler(); }
            catch { return null; }
        }

        internal static Unit UnitOf(ulong uid)
        {
            try
            {
                var um = MonoSingletonT<UnitManager>.Instance;
                Unit u;
                if (um != null && um.unitsDict != null && um.unitsDict.TryGetValue(uid, out u)) return u;
            }
            catch { }
            return null;
        }

        internal static string NameOf(Unit u)
        {
            if (u == null) return "";
            try
            {
                var n = u.GetPlayerUnitName();
                if (!string.IsNullOrEmpty(n)) return n.Trim();
            }
            catch { }
            return "";
        }

        /// <summary>
        /// 1.1.17：只读 RoleData.NetData.Name 的真名。
        /// 不能用 GetPlayerUnitName()：它在 NetData.Name 为空时会退回 NameLabelComponent.playerName，
        /// 而那正好是我们自己写上去的「真名，原因」标签——重进房间时单位刚建、名字还没同步，
        /// 就会把标签当名字再拼一次，进一次加一条原因、甚至退化成「玩家」。
        /// </summary>
        internal static string RawNameOf(Unit u)
        {
            if (u == null) return "";
            try
            {
                var d = u.GetData<RoleData>();
                if (d == null) return "";
                var n = d.NetData.Name;
                return string.IsNullOrEmpty(n) ? "" : n.Trim();
            }
            catch { }
            return "";
        }

        internal static ulong SelfUid()
        {
            try
            {
                var um = MonoSingletonT<UnitManager>.Instance;
                if (um != null) return um.localPlayerUID;
            }
            catch { }
            return 0;
        }

        internal static ulong UidOf(NetworkConnectionToClient conn)
        {
            if (conn == null) return 0;
            try { return MonoSingletonT<RoomManager>.Instance.GetPlayerUIDByConnection(conn); }
            catch { return 0; }
        }

        static readonly List<Unit> PlayerCache = new List<Unit>(64);
        static List<Unit> PlayerCacheSource;
        static int PlayerCacheFrame = -1;
        static int PlayerCacheSourceCount = -1;

        static List<Unit> Players()
        {
            try
            {
                var um = MonoSingletonT<UnitManager>.Instance;
                if (um != null && um.playerList != null)
                {
                    // 每帧最多过滤一次，避免所有检测入口重复 new List 造成 GC 峰值。
                    if (ReferenceEquals(PlayerCacheSource, um.playerList)
                        && PlayerCacheFrame == Time.frameCount
                        && PlayerCacheSourceCount == um.playerList.Count)
                        return PlayerCache;
                    PlayerCacheSource = um.playerList;
                    PlayerCacheFrame = Time.frameCount;
                    PlayerCacheSourceCount = um.playerList.Count;
                    PlayerCache.Clear();
                    for (int i = 0; i < um.playerList.Count; i++)
                    {
                        var u = um.playerList[i];
                        if (u == null || AiDecoy.IsDecoy(u.UID)) continue;
                        PlayerCache.Add(u);
                    }
                    return PlayerCache;
                }
            }
            catch { }
            return null;
        }

        internal static int FloorOf(Unit u)
        {
            try
            {
                var p = u.GetType().GetProperty("LastArrivedFloor");
                if (p != null)
                {
                    var v = p.GetValue(u, null);
                    if (v is int && (int)v > 0) return (int)v;
                }
            }
            catch { }
            return 2;   // 原生按 (LastArrivedFloor ?? 2) 处理，缺省楼层与原生一致
        }

        /// <summary>1.1.11：房间当前楼层（ClassroomManager.currentFloor），取不到返回 0。</summary>
        internal static int RoomFloor()
        {
            try
            {
                var cm = MonoSingletonT<ClassroomManager>.Instance;
                if (cm != null && cm.currentFloor > 0) return cm.currentFloor;
            }
            catch { }
            return 0;
        }

        /// <summary>1.1.11：某层讲台（老师出生点）的位置与朝向，走 ClassroomConfig 的原始配置。</summary>
        internal static bool TeacherSpawnOf(int floor, out Vector3 pos, out float yaw)
        {
            pos = Vector3.zero;
            yaw = 0f;
            try
            {
                var cfg = ClassroomConfig.Active;
                var item = cfg != null ? cfg.GetClassroomByFloor(floor) : null;
                if (item == null || item.teacherPos == null) return false;
                pos = item.teacherPos.position;
                yaw = item.teacherPos.eulerAngles.y;
                return true;
            }
            catch { return false; }
        }

        internal static int LockCount { get { return Locks.Count; } }

        internal static bool IsLockedUid(ulong uid) { return IsLocked(uid); }

        /// <summary>本层走廊回位点：ElevatorConfig.corridorReturnPoint，连同朝向一起给出。</summary>
        static bool CorridorPointEx(int floor, out Vector3 pos, out Vector3 fwd, out float yaw)
        {
            pos = Vector3.zero;
            fwd = Vector3.forward;
            yaw = 0f;
            try
            {
                var um = MonoSingletonT<UnitManager>.Instance;
                if (um == null || um.unitsDict == null) return false;
                foreach (var u in um.unitsDict.Values)
                {
                    if (u == null || !u.isActived) continue;
                    var ev = u.GetComponent<ElevatorComponent>();
                    var cfg = ev != null ? ev.Config : null;
                    if (cfg == null || cfg.corridorReturnPoint == null) continue;
                    if (cfg.floorNumber != floor) continue;
                    var t = cfg.corridorReturnPoint;
                    pos = t.position;
                    fwd = t.forward;
                    fwd.y = 0f;
                    if (fwd.sqrMagnitude < 0.001f) fwd = Vector3.forward;
                    fwd.Normalize();
                    yaw = t.eulerAngles.y;
                    return true;
                }
            }
            catch { }
            return false;
        }
    }
}

