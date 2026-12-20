using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;
using T = WceHardBan.PaperTheme;
using I = WceHardBan.SchoolIcons;
using M = WceHardBan.PanelModel;

namespace WceHardBan
{
    internal static partial class Ui
    {
        static Vector2 _presetScroll;
        static bool _presetLoaded;
        static float _nextPresetCheck;
        sealed class OfflineListRow
        {
            internal string Key, ReviewReason;
            internal bool Online;
            internal bool Review => !string.IsNullOrEmpty(ReviewReason);
            internal ViolationBook.Entry Violation;
        }
        static readonly List<OfflineListRow> OfflineRows = new List<OfflineListRow>();
        static HashSet<string> _offlineOnline = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        static float _offlineNextAt;
        static string _speedLimitText = "";
        static bool _speedLimitInit;
    
        static Rect _win;
        static bool _placed, _drag;

        static bool _captured, _hadIm, _prevShow, _prevVisible;
        static CursorLockMode _prevLock;

        internal static void Toggle()
        {
            if (Sw.Open) Close();
            else OpenPanel();
        }

        /// <summary>面板关着时，游戏自己把光标放出来（聊天、菜单）就认为在输入，不吃热键。</summary>
        internal static bool CanToggle()
        {
            if (Sw.Open) return true;
            if (GUIUtility.keyboardControl != 0) return false;
            var im = InputManagerOrNull();
            if (im != null && im.isCursorShowing) return false;
            return true;
        }

        internal static void OpenPanel()
        {
            Sw.Open = true;
            _summaryAt = _onlineNextAt = 0f;
            _speedLimitInit = false;
            _offlineNextAt = 0f;
            HoldCursor();
        }

        internal static void HoldCursor()
        {
            if (_captured) return;
            _captured = true;
            PanelInput.Capture(true);
            _prevVisible = Cursor.visible;
            _prevLock = Cursor.lockState;
            var im = InputManagerOrNull();
            _hadIm = im != null;
            _prevShow = im != null && im.isCursorShowing;
            Cursor.visible = true;
            Cursor.lockState = CursorLockMode.Confined;
            if (im != null) im.isCursorShowing = true;
        }

        internal static void Close()
        {
            Sw.Open = false;
            _drag = false;
            _prompt = null;
            _preview = null;
            _nextPage = -1;
            Blur();
            RoomNameFeature.Flush();
            ReleaseCursorIfIdle();
        }

        internal static void ReleaseCursorIfIdle(bool force = false)
        {
            if (!_captured || (!force && (Sw.Open || UpdateCheck.Visible))) return;
            _captured = false;
            PanelInput.Capture(false);
            Cursor.visible = _prevVisible;
            if (Cursor.lockState != CursorLockMode.Locked) Cursor.lockState = _prevLock;
            var im = InputManagerOrNull();
            if (im != null && _hadIm) im.isCursorShowing = _prevShow;
        }

        internal static void LateTick()
        {
            if (!_captured)
            {
                if (Sw.Open || UpdateCheck.Visible) HoldCursor();
                return;
            }
            if (!Sw.Open && !UpdateCheck.Visible) { ReleaseCursorIfIdle(); return; }
            if (Cursor.lockState != CursorLockMode.Confined) Cursor.lockState = CursorLockMode.Confined;
            if (!Cursor.visible) Cursor.visible = true;
            var im = InputManagerOrNull();
            if (im != null && !im.isCursorShowing) im.isCursorShowing = true;
        }

        static InputManager InputManagerOrNull()
        {
            try { return MonoSingletonT<InputManager>.Instance; } catch { return null; }
        }


        sealed class PlayerRow
        {
            internal Unit Player;
            internal ulong Id;
            internal string Name, Steam, Pid;
            internal int Number;
            internal bool Banned, White, Muted;
            internal ViolationBook.Entry Violation;
        }

        static readonly List<PlayerRow> OnlineRows = new List<PlayerRow>();
        static readonly List<string> OfflineWhite = new List<string>();
        static readonly string[] OnlineFilters = { "全部", "名单内", "白名单", "已静音" };
        static readonly string[] LocalFilters = { "黑名单", "白名单", "待复核" };
        static readonly List<int> Matches = new List<int>();
        static float _onlineNextAt, _rowY;
        static Room _cachedRoom;

        static void EnsureOnlineCache()
        {
            var room=Current();
            if(Time.unscaledTime < _onlineNextAt && ReferenceEquals(room,_cachedRoom)) return;
            _onlineNextAt=Time.unscaledTime+.5f;
            _cachedRoom=room;
            OnlineRows.Clear();
            var pl = Core.RoomPlayerList();
            if(pl==null) return;
            var all = new List<Unit>();
            foreach(var u in pl)
                if(u!=null&&u.isPlayer&&u.isActived&&!AiDecoy.IsDecoy(u.UID)) all.Add(u);
            var nums = RoomNumbers(pl);
                var banState = new Dictionary<ulong, bool>();
                var violations = new Dictionary<ulong, ViolationBook.Entry>();
                foreach (var u in all)
                {
                    banState[u.UID] = IsBanned(u);
                    violations[u.UID] = banState[u.UID] ? ViolationBook.ForUnit(u) : null;
                }
                all.Sort(delegate (Unit a, Unit b)
                {
                    bool ba = banState[a.UID];
                    bool bb = banState[b.UID];
                    if (ba != bb) return ba ? -1 : 1;
                    if (ba)
                    {
                        int byRule = ViolationBook.Compare(violations[a.UID], violations[b.UID]);
                        if (byRule != 0) return byRule;
                    }
                    int na = NumOf(nums, a);
                    int nb = NumOf(nums, b);
                    if (na <= 0) na = int.MaxValue;
                    if (nb <= 0) nb = int.MaxValue;
                    int byNumber = na.CompareTo(nb);
                    return byNumber != 0 ? byNumber : a.UID.CompareTo(b.UID);
                });

            foreach(var u in all)
            {
                string name=M.Line(Core.NameOf(u),48);
                var banned=banState[u.UID];var violation=violations[u.UID];
                if (banned && violation == null) violation=ViolationBook.ForUnit(u);
                OnlineRows.Add(new PlayerRow{
                    Player=u,Id=u.UID,Name=string.IsNullOrEmpty(name)?"未命名":name,
                    Steam=SteamId.Of(u),Pid=Core.PlayerIdOf(u),Number=NumOf(nums,u),
                    Banned=banned,White=Whitelist.Is(u),Muted=Detect.Muted(u.UID),Violation=violation
                });
            }
        }

        static void EnsureOfflineCache()
        {
            float now = Time.unscaledTime;
            if (now < _offlineNextAt) return;
            _offlineNextAt = now + 2f;

            var pl = Core.RoomPlayerList();
            _offlineOnline = OnlineNames(pl);
            string[] all = Core.NamesSnapshot();
            OfflineRows.Clear();
            foreach (var key in all)
            {
                bool online = _offlineOnline.Contains(key);
                bool review = Core.UnderReview(key);
                if (online && !review) continue;
                OfflineRows.Add(new OfflineListRow { Key=key, Online=online,
                    ReviewReason=review ? Core.NoteOf(key) : null, Violation=ViolationBook.ForKey(key) });
            }
            OfflineRows.Sort((a, b) => ViolationBook.Compare(a.Violation, b.Violation));
            OfflineWhite.Clear();
            foreach (var nm in Whitelist.Snapshot()) if(!_offlineOnline.Contains(nm)) OfflineWhite.Add(nm);
        }

        static HashSet<string> OnlineNames(List<Unit> pl)
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (pl == null) return set;
            foreach (var u in pl)
            {
                if (u == null || !u.isPlayer) continue;
                string nm = Core.NameOf(u);
                if (!string.IsNullOrEmpty(nm)) set.Add(nm);
                string pid = Core.PlayerIdOf(u);
                if (!string.IsNullOrEmpty(pid)) set.Add(pid);
                string sid = SteamId.Of(u);
                if (!string.IsNullOrEmpty(sid)) set.Add(sid);
            }
            return set;
        }

        static Dictionary<ulong, int> RoomNumbers(List<Unit> pl)
        {
            var map = new Dictionary<ulong, int>();
            if (pl == null) return map;
            ulong self = Core.SelfUid();
            var list = new List<Unit>();
            foreach (var u in pl)
                if (u != null && u.isActived && u.isPlayer) list.Add(u);
            list.Sort((a, b) =>
            {
                if (a.UID == self) return b.UID == self ? 0 : -1;
                if (b.UID == self) return 1;
                return a.UID.CompareTo(b.UID);
            });
            for (int k = 0; k < list.Count; k++) map[list[k].UID] = k + 1;
            return map;
        }

        static int NumOf(Dictionary<ulong, int> map, Unit u)
        {
            int n;
            return (u != null && map.TryGetValue(u.UID, out n)) ? n : 0;
        }

        static bool IsBanned(Unit u)
        {
            return Core.IsLocked(u.UID) || Core.IsBanned(u);
        }


        static void DrawDirectory()
        {
            int index=_page==Players?0:1;
            string query=Queries[index]??"";
            string[] options=index==0?OnlineFilters:LocalFilters;
            for(int i=0;i<options.Length;i++)
            {
                if(GUI.Button(new Rect(X+i*97f,101,90,38),options[i],Filter[index]==i?T.TabActive:T.Tab))
                {
                    Filter[index]=i;Pages[index]=0;Blur();
                }
            }
            I.Draw(I.Search,X+431,108,23,T.Muted);
            GUI.SetNextControlName("hb.search");
            var search=new Rect(X+465,101,358,38);
            var next=GUI.TextField(search,query,64,T.Input);
            if(_focusSearch){GUI.FocusControl("hb.search");_focusSearch=false;}
            if(next.Length==0 && GUI.GetNameOfFocusedControl()!="hb.search")
                GUI.Label(new Rect(search.x+13,search.y,325,38),"搜索名字、Steam ID 或原因    Ctrl+F",T.Small);
            if(Control(new Rect(X+833,101,80,38),"清空",T.BtnGhost,next.Length>0)) {next="";Blur();}
            if(next!=query){Queries[index]=next;Pages[index]=0;}
            if(index==0)DrawPlayerList();
            else DrawAntiCheatRight();
        }

        static int StartRows(int index,string summary)
        {
            var page=Pages[index]=M.Page(Pages[index],Matches.Count);
            int pages=M.Pages(Matches.Count);
            GUI.Label(new Rect(X+1,689,565,44),summary,T.Small);
            if(Control(new Rect(X+612,692,92,36),"上一页",T.BtnGhost,page>0))Pages[index]=page-1;
            GUI.Label(new Rect(X+707,692,111,36),(page+1)+" / "+pages,T.Centre);
            if(Control(new Rect(X+821,692,92,36),"下一页",T.BtnGhost,page+1<pages))Pages[index]=page+1;
            _rowY=157f;
            return page*M.PageSize;
        }

        static void Empty(int icon,string title,string detail)
        {
            GUI.Box(new Rect(X,157,C,510),"",T.Card);
            I.Draw(icon,X+C/2-34,308,68,T.Teal);
            GUI.Label(new Rect(X+20,395,C-40,32),title,T.Centre);
            GUI.Label(new Rect(X+20,433,C-40,32),detail,T.Centre);
        }

        static void DrawPlayerList()
        {
            EnsureOnlineCache();
            Matches.Clear();
            int filter=Filter[0];
            for(int i=0;i<OnlineRows.Count;i++)
            {
                var row=OnlineRows[i];
                if(filter==1&&!row.Banned || filter==2&&!row.White || filter==3&&!row.Muted)continue;
                if(M.Match(Queries[0],row.Name,row.Steam,row.Pid,row.Violation?.Reason))Matches.Add(i);
            }
            int begin=StartRows(0,"找到 "+Matches.Count+" 人    ·    正常及其他（按小地图编号）");
            if(Matches.Count==0)
            {
                if(OnlineRows.Count==0) Empty(I.People,"当前没有可显示的房员","进入房间后，这里会显示真人玩家和处理状态。");
                else Empty(I.Search,"没有符合条件的玩家","试试清空搜索内容或切换到全部。");
            }
            for(int i=begin;i<Math.Min(Matches.Count,begin+M.PageSize);i++)
            {
                DrawRow(OnlineRows[Matches[i]]);
                _rowY+=86f;
            }
        }

        static void DrawAntiCheatRight()
        {
            EnsureOfflineCache();
            Matches.Clear();
            bool white=Filter[1]==1, review=Filter[1]==2;
            int total=white?OfflineWhite.Count:0;
            if (white)
            {
                for(int i=0;i<OfflineWhite.Count;++i)
                    if(M.Match(Queries[1],OfflineWhite[i])) Matches.Add(i);
            }
            else
            {
                for(int i=0;i<OfflineRows.Count;++i)
                {
                    var r=OfflineRows[i];var v=r.Violation;
                    if(r.Review!=review)continue;
                    total++;
                    if(M.Match(Queries[1],r.Key,v?.Name,v?.SteamText,r.ReviewReason??v?.Reason))Matches.Add(i);
                }
            }
            int begin=StartRows(1,review?"找到 "+Matches.Count+" 条    ·    旧版疑似误判，已暂停该条处罚和上传":
                "找到 "+Matches.Count+" 条    ·    离线 "+total+" 条    ·    每 2 秒刷新");
            if(Matches.Count==0)
            {
                if(review)Empty(I.List,total==0?"暂无待复核记录":"没有符合条件的记录","仅显示旧版松绑和音效规则产生的存疑判定。");
                else Empty(I.List,total==0?"暂无离线记录":"没有符合条件的记录",total==0?"在线记录请在房内玩家页查看。":"可用昵称、Steam ID 或部分原因查找。");
            }
            for(int i=begin;i<Math.Min(Matches.Count,begin+M.PageSize);i++)
            {
                if(white)DrawOfflineWhitelist(OfflineWhite[Matches[i]]);
                else DrawOfflineRow(OfflineRows[Matches[i]]);
                _rowY+=86f;
            }
        }

        static void DrawRow(PlayerRow row)
        {
            var u=row.Player;ulong id=row.Id;float y=_rowY;
            if(u==null || u.UID!=id || !u.isActived || !u.isPlayer || AiDecoy.IsDecoy(id))
            { _onlineNextAt=0f; return; }
            bool self=Core.SelfUid()==id, locked=Core.IsLocked(id), banned=row.Banned, white=row.White;
            bool muted=row.Muted;
            var violation=row.Violation;
            string reason=violation?.Reason;
            GUI.Box(new Rect(X,y,C,79),"",T.RowLine);
            GUI.Label(new Rect(X+13,y+13,42,34),row.Number>0?row.Number.ToString():"-",T.Chip);
            GUI.Label(new Rect(X+68,y+9,224,29),row.Name,T.Strong);
            GUI.Label(new Rect(X+296,y+10,76,27),self?"本人":u.IsTeacher?"老师":"学生",T.Chip);
            GUI.Label(new Rect(X+380,y+10,88,27),locked?"处罚中":banned?"名单内":white?"白名单":muted?"已静音":"正常",
                banned?T.ChipBad:white?T.ChipOk:muted?T.ChipWarn:T.Chip);
            int kick=locked?Core.KickLeftOf(id):-1;
            string detail;
            if (banned&&violation!=null)
            {
                detail="Steam ID："+violation.SteamText+"   原因："+M.Line(reason,42)+" · "+violation.CountText;
            }
            else
            {
                string sound=Detect.SoundStatus(id,out bool confirmed);
                detail=string.IsNullOrEmpty(sound)?(muted?"已静音，可随时恢复":self?"本人不参与名单操作":"未记录异常音效"):M.Line(sound);
            }
            if (kick>0) detail=kick+" 秒后踢出    ·    "+detail;
            if (banned && violation!=null && GUI.Button(new Rect(X+65,y+41,C-87,29),"",T.HoverRow))
                Details(row.Name,detail);
            GUI.Label(new Rect(X+68,y+41,C-90,29),detail,T.Small);
            if(self || !Host)return;
            float right=X+C-14;
            if(white)
            {
                if(RowButton(ref right,y,"取消豁免",T.BtnGhost))PlayerAction(row,"取消豁免");
                if(banned&&RowButton(ref right,y,"解除拉黑",T.BtnGreen))PlayerAction(row,"解除拉黑");
            }
            else
            {
                if (banned && RowButton(ref right,y,"踢出",T.BtnDanger,70))PlayerAction(row,"踢出");
                if (banned && RowButton(ref right,y,"解除拉黑",T.BtnGreen))PlayerAction(row,"解除拉黑");
                if (!banned && RowButton(ref right,y,"拉黑",T.BtnDanger,72,Sw.Master))PlayerAction(row,"拉黑");
                if (RowButton(ref right,y,"豁免",T.BtnGhost,72))PlayerAction(row,"豁免");
            }
            if(RowButton(ref right,y,muted?"取消静音":"静音 10 分钟",T.BtnGhost,122))
            {
                if(!SamePlayer(row,Current()) || muted!=Detect.Muted(id)) { _onlineNextAt=0;return; }
                if(muted) Detect.Unmute(id);else Detect.MuteManual(id);
                _onlineNextAt=0;
            }
        }

        static bool RowButton(ref float right,float top,string label,GUIStyle style,float width=90f,bool allow=true)
        {
            right-=width;
            var pressed=Control(new Rect(right,top+7,width,34),label,style,allow);
            right-=7;
            return pressed;
        }

        static bool SamePlayer(PlayerRow row,Room room)
        {
            var u=row.Player;
            return Host && room!=null && ReferenceEquals(room,Current()) && ReferenceEquals(room,_cachedRoom)
                && u!=null && u.isActived && u.isPlayer && u.UID==row.Id && row.Id!=0 && row.Id!=Core.SelfUid()
                && !AiDecoy.IsDecoy(row.Id) && ReferenceEquals(Core.UnitOf(row.Id),u)
                && room.GetPlayers().TryGetValue(row.Id,out var mapped) && ReferenceEquals(mapped,u)
                && string.Equals(Core.PlayerIdOf(u),row.Pid,StringComparison.OrdinalIgnoreCase)
                && string.Equals(SteamId.Of(u),row.Steam,StringComparison.OrdinalIgnoreCase)
                && (!string.IsNullOrEmpty(row.Pid) || !string.IsNullOrEmpty(row.Steam) ||
                    string.Equals(row.Name,M.Line(Core.NameOf(u),48),StringComparison.Ordinal))
                && row.White==Whitelist.Is(u) && row.Banned==IsBanned(u);
        }

        static void PlayerAction(PlayerRow row,string action)
        {
            Room room=Current();
            if(!SamePlayer(row,room)){_onlineNextAt=0;Toasts.Notice("操作已取消","玩家状态已变化，请查看最新列表。");return;}
            var link=room.GetConnectByPlayerUID(row.Id);
            if(link==null || link==Mirror.NetworkServer.localConnection)return;
            bool kick=Sw.Kick30;
            string info=action=="拉黑"?"执行本地关押"+(kick?"，30 秒后踢出":"，保留在房间内")+"。符合条件的记录进入待上传队列，仍需手动上传。":
                action=="踢出"?"立即断开该玩家的连接，保留原有名单记录。":
                action=="解除拉黑"?"解除关押并移除本机拉黑记录。本机也将忽略该玩家的对应共享记录。":
                action=="豁免"?"加入本机白名单，跳过自动拉黑。"+(row.Banned?"同时解除现有拉黑。":""):
                "移出本机白名单，恢复正常检测。";
            if(action=="豁免" && string.IsNullOrEmpty(row.Pid)) info+=" 暂无账号标识，将按名字匹配，可能影响同名玩家。";
            Ask(action+"玩家","对象  "+row.Name+"  ·  编号 "+row.Number+"\n"+info,"确认"+action,
                ()=>SamePlayer(row,room) && ReferenceEquals(link,room.GetConnectByPlayerUID(row.Id))
                    && (action!="拉黑" || Sw.Master && !row.White && !row.Banned && Sw.Kick30==kick),
                ()=>{
                    if(action=="拉黑") Core.ManualBan(row.Id);
                    else if(action=="踢出")Kick(row.Player);
                    else if(action=="解除拉黑")Core.UnbanUid(row.Id);
                    else if(action=="豁免")
                    {
                        Whitelist.Add(row.Player);
                        if(row.Banned && Whitelist.Is(row.Player)) Core.UnbanUid(row.Id);
                    }
                    else if(action=="取消豁免")Whitelist.Remove(row.Player);
                },action=="拉黑"||action=="踢出");
        }

        internal static void Details(string name,string detail)
        {
            Ask("记录详情",M.Line(name,44)+"\n"+M.Line(detail,142),"知道了",()=>true,()=>{},false);
        }

        static void DrawOfflineRow(OfflineListRow row)
        {
            float y=_rowY;
            var violation=row.Violation;
            string key=row.Key;
            string reason=string.IsNullOrEmpty(violation.Reason)?"历史名单未记录原因":M.Line(violation.Reason,94);
            string display=M.Line(string.IsNullOrEmpty(violation.Name)?key:violation.Name,50);
            if(row.Review) reason=M.Line(row.ReviewReason,94);
            string extra="原因：" + reason + " · " + violation.CountText;
            string account="Steam ID："+violation.SteamText;
            GUI.Box(new Rect(X,y,C,79),"",T.RowLine);
            GUI.Label(new Rect(X+16,y+9,360,29),display,T.Strong);
            GUI.Label(new Rect(X+390,y+10,112,26),row.Review?"已暂停":violation.SeverityName,!row.Review&&violation.Severity>1?T.ChipBad:T.ChipWarn);
            GUI.Label(new Rect(X+514,y+10,68,26),row.Online?"在线":"离线",T.Chip);
            GUI.Label(new Rect(X+16,y+41,233,27),account,T.Small);
            GUI.Label(new Rect(X+252,y+41,642,27),extra,T.Small);
            if(row.Review)
            {
                if(GUI.Button(new Rect(X+587,y+8,78,32),"详情",T.Link)) Details(display,account+"  "+extra);
                if(GUI.Button(new Rect(X+672,y+8,102,32),"保留处罚",T.BtnGhost)) ReviewRecord(row,display,true);
                if(GUI.Button(new Rect(X+785,y+8,112,32),"撤销误判",T.BtnGreen)) ReviewRecord(row,display,false);
                return;
            }
            if(GUI.Button(new Rect(X+680,y+8,91,32),"详情",T.Link)) Details(display,account+"  "+extra);
            if(GUI.Button(new Rect(X+786,y+8,111,32),"解除拉黑",T.BtnGhost)) RemoveRecord(key,display,false);
        }

        static void ReviewRecord(OfflineListRow row,string name,bool keep)
        {
            string key=row.Key, reason=row.ReviewReason;
            string label=keep?"保留处罚":"撤销误判";
            string action=keep?"恢复这条本地处罚，旧判定不再共享。":"移除这条本地处罚及可匹配的存疑待报项。保留历史和其他独立判定。";
            Ask(label,"对象  "+name+"\n"+M.Line(reason,58)+"\n"+action,label,
                ()=>Core.SameReview(key,reason),
                ()=>{
                    bool ok=Core.ResolveReview(key,reason,keep);
                    Toasts.Notice(label,ok?"本地记录已更新。":"记录发生变化或保存失败，请核对名单。");
                },keep);
        }

        static void DrawOfflineWhitelist(string key)
        {
            float y=_rowY;
            GUI.Box(new Rect(X,y,C,79),"",T.RowLine);
            GUI.Label(new Rect(X+16,y+10,570,28),M.Line(key),T.Strong);
            GUI.Label(new Rect(X+16,y+41,440,27),"本机白名单    ·    离线",T.Good);
            if(GUI.Button(new Rect(X+766,y+20,126,38),"取消豁免",T.BtnGhost)) RemoveRecord(key,M.Line(key),true);
        }

        static void RemoveRecord(string key,string name,bool white)
        {
            string label=white?"取消豁免":"解除拉黑";
            Ask(label,"对象  "+name+"\n"+(white?"移除这条本机豁免记录，恢复正常检测。":"移除这条本机拉黑记录，保留历史判定。公开板内容不会改变。"),label,
                ()=>!OnlineNames(Core.RoomPlayerList()).Contains(key)
                    && Array.Exists(white?Whitelist.Snapshot():Core.NamesSnapshot(),x=>string.Equals(x,key,StringComparison.OrdinalIgnoreCase)),
                ()=>{if(white) Whitelist.RemoveName(key);else Core.UnbanName(key);},false);
        }
        static void Kick(Unit u)
        {
            if (!HostGate.CanToggleMaster || u == null || !u.isPlayer || u.UID == Core.SelfUid()
                || !ReferenceEquals(Core.UnitOf(u.UID), u) || AiDecoy.IsDecoy(u.UID)) return;
            if (Whitelist.Is(u))
            {
                Debug.Log("[HardBan] 白名单豁免，踢出已拦截：" + Core.NameOf(u));
                return;
            }
            try
            {
                var rm = MonoSingletonT<RoomManager>.Instance;
                if (rm == null || rm.GetConnectByPlayerUID(u.UID) == null) return;
                Core.KickTracked(rm, u.UID, Core.PlayerIdOf(u), rm.GetConnectByPlayerUID(u.UID));
            }
            catch (Exception e) { Debug.LogWarning("[HardBan] 踢出失败：" + e.Message); }
        }

        static readonly string[] RuleTabs = { "基础防护", "移速与容错", "内置检测" };
        static readonly string[] Categories = {
            "技能频率与归属","道具使用与完成","连发物品","音效归属与频率",
            "黑板书写","粉笔来源与命中","捣蛋值","模型缩放",
            "课堂状态","隐身权限","眩晕与电击","攻击间隔",
            "学生生成粉笔","物品生成上限","挂载点归属","破损消息",
            "物品销毁","跨楼层传送","入房数据","状态归属",
            "异常受力与跳跃","泡泡糖道具","老师候选","动画归属",
            "受影响玩家豁免","关押点与角色","老师补位","结算人数与分数",
            "结算传送豁免","特效频率","首波限流","传输层校验",
            "卡死恢复","抓捕与松绑","房间切换与重连","延迟音效容错"
        };
        static string _speedError="";
        static Shared.UploadPreview _preview;
        static int _previewPage;

        static void DrawSettings()
        {
            float top=99f;
            if(_page==Rules)
            {
                for(int i=0;i<RuleTabs.Length;++i)
                    if(GUI.Button(new Rect(X+i*150,99,142,39),RuleTabs[i],_ruleTab==i?T.TabActive:T.Tab))
                    {
                        _ruleTab=i;
                        Scrolls[Rules]=Vector2.zero;
                        Blur();
                    }
                GUI.Label(new Rect(X+492,99,410,39),Host?"房主身份已验证":"灰色操作需验证房主身份",T.Small);
                top=152;
            }
            GUILayout.BeginArea(new Rect(X,top,C,H-top-25));
            try
            {
                Scrolls[_page]=GUILayout.BeginScrollView(Scrolls[_page],false,false,GUIStyle.none,GUI.skin.verticalScrollbar);
                GUILayout.BeginVertical(GUILayout.Width(C-20));
                try
                {
                    switch(_page)
                    {
                        case Sharing:DrawSharedBlock();break;
                        case Rules:DrawSwitches();break;
                        case Penalty:DrawPenalty();break;
                        case RoomTools:DrawRoomPage();break;
                        case Versions:DrawVersions();break;
                    }
                    GUILayout.Space(9);
                }
                finally {GUILayout.EndVertical();GUILayout.EndScrollView();}
            }
            finally
            {
                // 当前游戏的 Unity 在事件被按钮消费时只收起布局，不关闭对应的裁剪组。
                // 比较原点，其他引擎版本若已经恢复父组就不再额外弹出。
                if (Event.current.type == EventType.Used)
                {
                    var inside = GUIUtility.GUIToScreenPoint(Vector2.zero);
                    GUILayout.EndArea();
                    if ((GUIUtility.GUIToScreenPoint(Vector2.zero)-inside).sqrMagnitude < .01f) GUI.EndGroup();
                }
                else GUILayout.EndArea();
            }
        }

        // 可换行的中文行在部分字体和缩放下会比 GUILayout 的默认行框高。
        // 按内容宽度计算多行高度，并为下沿留出少量空间。
        static void Paragraph(string text)
        {
            var content = new GUIContent(text);
            float width = C - 20f - T.Card.padding.horizontal;
            float height = Mathf.Max(32f, Mathf.Ceil(T.Label.CalcHeight(content, width)) + 8f);
            GUILayout.Label(content, T.Label, GUILayout.MinHeight(height));
        }

        static void Section(string heading,string help="")
        {
            GUILayout.BeginVertical(T.Card);
            GUILayout.Label(heading,T.Header,GUILayout.Height(30));
            if(!string.IsNullOrEmpty(help))GUILayout.Label(help,T.MutedLabel);
            GUILayout.Space(7f);
        }

        static void EndSection()
        {
            GUILayout.EndVertical();
            GUILayout.Space(12f);
        }

        static void ActionRow(string label,string description,string button,GUIStyle style,Action action,bool enabled=true,float width=146)
        {
            GUILayout.BeginHorizontal(GUILayout.MinHeight(60));
            GUILayout.BeginVertical(GUILayout.Width(C-90-width));
            GUILayout.Label(label,T.Strong,GUILayout.Height(25));
            if(!string.IsNullOrEmpty(description))GUILayout.Label(description,T.MutedLabel);
            GUILayout.EndVertical();
            GUILayout.FlexibleSpace();
            if(ActionButton(button,style,width,enabled,37f))action();
            GUILayout.EndHorizontal();
        }

        static bool ToggleRow(string label,bool value,string note,bool enabled=true)
        {
            float h=string.IsNullOrEmpty(note)?44:62;
            var r=GUILayoutUtility.GetRect(1,h,GUILayout.ExpandWidth(true));
            bool hit=Control(r,"",T.HoverRow,enabled);
            if(!string.IsNullOrEmpty(note))
            {
                GUI.Label(new Rect(r.x+6,r.y+3,r.width-130,26),label,T.Strong);
                GUI.Label(new Rect(r.x+6,r.y+29,r.width-118,26),note,T.Small);
            }
            else GUI.Label(new Rect(r.x+6,r.y,r.width-130,h),label,T.Body);
            float y=r.center.y;
            GUI.Label(new Rect(r.xMax-108,y-13,51,26),enabled?(value?"已开":"已关"):"锁定",
                !enabled?T.Tiny:value?T.Good:T.Small);
            var track=new Rect(r.xMax-57,y-12,49,24);
            GUI.Box(track,"",value?T.ToggleOn:T.ToggleOff);
            GUI.Box(new Rect(value?track.xMax-21:track.x+3,y-9,18,18),"",T.Thumb);
            return hit;
        }

        static void Row(string key,bool value,string label,string note="",bool enabled=true)
        {
            if(ToggleRow(label,value,note,enabled)) Sw.Flip(key);
        }

        static void DrawSwitches()
        {
            if(_ruleTab==0)
            {
                Section("防透视假玩家","房主保留原生 NPC 行为，远端显示学生投影。用于干扰透视识别，无法保证屏蔽所有透视。");
                Row("aidecoy",Sw.AiDecoy,"使用学生投影",AiDecoy.Status,AiDecoy.Ready);
                GUILayout.Label("跟随游戏的 NPC 数量，最多 64 个。不开额外角色，不占房主端的真人名额。",T.MutedLabel);
                GUILayout.Label("开启后从下一批学生生效。关闭后暂停新增，已有投影随本轮 NPC 退场。",T.MutedLabel);
                if(!string.IsNullOrEmpty(AiDecoy.LastError))GUILayout.Label(M.Line(AiDecoy.LastError,88),T.Bad);
                EndSection();
                Section("房间保护");
                Row("aggressive",Sw.AggressiveAntiBomb,"加强反炸房","限制首波突发消息。关闭后仍有基础限速。",Host);
                Row("antiwall",Sw.AntiWall,"穿墙观察",Sw.AntiWall?
                    "仅记录，不处罚。已扫描 "+WallCross.Scans+" 次，命中 "+WallCross.Suspects+" 次。":"记录可疑穿墙行为，不自动处罚。",Host);
                Row("releasecheck",Sw.ReleaseCheck,"校验手动松绑","检查操作者和目标的当前状态。");
                Row("remotereleasecheck",Sw.RemoteReleaseCheck,"校验远距离松绑","距离无法确认时仅拦本次松绑，不记违规。");
                EndSection();
                Section("声音校验","进食、手机等音效会核对道具使用记录。手持状态因消耗或换手消失时，不单凭缺少手持状态处罚。");
                if(ActionButton("查看房间声音工具",T.BtnGhost,182))Go(RoomTools);
                EndSection();
                return;
            }
            if(_ruleTab==1)
            {
                Section("跳跃与移动");
                Row("speedban",Sw.SpeedBan,"检测跳跃和移速","已判定超速 "+AnchorGuard.SpeedHits+" 次，飞行 "+AnchorGuard.FlyHits+" 次。");
                if(!_speedLimitInit)
                {
                    _speedLimitText = AnchorGuard.NormalizeSpeedLimitInput(Sw.SpeedLimit).ToString("0.0", CultureInfo.InvariantCulture);
                    _speedLimitInit=true;_speedError="";
                }
                GUILayout.Space(6f);
                GUILayout.BeginHorizontal();
                GUILayout.Label("固定移速（米/秒）",T.Strong,GUILayout.Width(190),GUILayout.Height(37));
                if(ActionButton("− 0.1",T.BtnGhost,75,true,37))StepSpeedLimit(-.1f);
                GUI.SetNextControlName("hb.limit");
                string s=GUILayout.TextField(_speedLimitText??"",16,T.MiniInput,GUILayout.Width(146),GUILayout.Height(37));
                if(s!=_speedLimitText){_speedLimitText=s;_speedError="";}
                if(ActionButton("+ 0.1",T.BtnGhost,75,true,37))StepSpeedLimit(.1f);
                GUILayout.FlexibleSpace();
                if(ActionButton("恢复默认",T.BtnGhost,111,true,37))
                {
                    Sw.SetSpeedLimit(AnchorGuard.NormalizeSpeedLimitInput(Sw.DefaultSpeedLimit),true);
                    SpeedSaved();
                }
                if(ActionButton("应用数值",T.BtnGreen,111,true,37))ApplySpeedLimitText();
                GUILayout.EndHorizontal();
                if(_speedError.Length!=0)GUILayout.Label(_speedError,T.Bad);
                GUILayout.Space(10);
                GUILayout.Label("固定值无上限。实际阈值取固定值与合法跑跳速度加 1 米/秒中的较大值。调整后重新采样 1 秒。",T.MutedLabel);
                GUILayout.Label(AnchorGuard.ThresholdSummary,T.MutedLabel);
                EndSection();
                Section("移动容错","连续两段独立测速超限才判定。入房 20 秒内前两次判定只重新采样，飞行单独计算。");
                Row("ruleadapt",Sw.RuleAdapt,"随房间规则调整阈值");
                Row("unbansgrace",Sw.UnbanGrace,"解除处罚后宽限 3 秒");
                Row("tpguard",Sw.TpGuard,"位置跳变时拉回","仅纠正位置，不据此拉黑。");
                EndSection();
                return;
            }
            Section("内置检测项目","随总开关运行。部分项目另受房间规则、观察模式或单项设置控制。");
            for(int i=0;i<Categories.Length;i+=3)
            {
                GUILayout.BeginHorizontal();
                for(int j=i;j<Math.Min(i+3,Categories.Length);j++)
                    GUILayout.Label(Categories[j],T.Body,GUILayout.Width(277),GUILayout.Height(32));
                GUILayout.EndHorizontal();
            }
            foreach(var category in HardBanApi.Instance.Categories())GUILayout.Label("扩展  "+M.Line(category),T.Body);
            EndSection();
            Section("本次启动后的统计");
            Paragraph("位置拉回 "+Core.Rollbacks+" 次    ·    排除老师候选 "+TeacherGuard.Filtered+" 人    ·    老师补位 "+TeacherGuard.Promoted+
                " 次    ·    结算剔除 "+ClassEndGuard.CutTotal+" 人");
            GUILayout.Label("首波拦截 "+PacketGuard.FirstWaveDrops+" 批    ·    销毁上限 "+PacketGuard.DestroyBursts+" 次    ·    消息拦截 "+
                PacketGuard.TransportDrops+" 条    ·    特效拦截 "+FxGuard.Blocked+" 次    ·    特效限流 "+FxGuard.SpamBlocked+" 次",T.MutedLabel);
            EndSection();
        }

        static void StepSpeedLimit(float delta)
        {
            if(!M.TryNumber(_speedLimitText,out float cur)){_speedError="请输入有效的非负数字，例如 2.5。";return;}
            Sw.SetSpeedLimit(AnchorGuard.NormalizeSpeedLimitInput(cur + delta),true);SpeedSaved();
        }

        static void ApplySpeedLimitText()
        {
            if(!M.TryNumber(_speedLimitText,out float v)){_speedError="请输入有效的非负数字，例如 2.5。";return;}
            Sw.SetSpeedLimit(AnchorGuard.NormalizeSpeedLimitInput(v),true);SpeedSaved();
        }

        static void SpeedSaved()
        {
            Blur();_speedError="";_speedLimitText=Sw.SpeedLimit.ToString("0.0",CultureInfo.InvariantCulture);
            Toasts.Notice("移速阈值已应用","当前固定值 "+_speedLimitText+" 米/秒，已按房间合法下限校正。");
        }

        static void DrawPenalty()
        {
            Section("自动判定",Sw.Master?"当前房间已开启检测。":"总开关尚未生效，以下为已保存的配置。");
            Row("gray",Sw.Gray,"观察模式","只记录自动判定，不自动拉黑。房主仍可手动操作，危险消息仍会被拦截。");
            Row("stunban",Sw.StunBan,"跨目标眩晕时自动拉黑","关闭后仍拦截异常眩晕。");
            EndSection();
            Section("拉黑后的处理","拉黑后先关押到本层走廊，找不到回位点时锁定原位。可在房内玩家页解除。");
            Row("kick30",Sw.Kick30,"30 秒后自动踢出",Sw.Kick30?"到时将断开该玩家的连接。":"仅关押，不自动踢出。");
            Row("caught",Sw.CaughtAnim,"播放被抓动画");
            Row("spin",Sw.Spin,"原地转圈");
            Row("freeze",Sw.Freeze,"冻结该玩家的移动同步");
            Row("purge",Sw.Purge,"清理该玩家生成的道具");
            Row("dropmove",Sw.DropMove,"拦截该玩家的移动和生成请求");
            EndSection();
        }

        static void DrawSharedBlock()
        {
            if (!CommunityServices.CanRead && !Shared.ReportOn)
            {
                Section("共享服务未配置");
                Paragraph("社区版默认使用本地名单。未连接共享板，不会自动下载名单、收集待上传记录或发送举报。");
                Paragraph("本地封禁、待复核和白名单仍可在对应页面管理。");
                EndSection();
                return;
            }
            Section("读取共享名单","按北京时间读取最近三天的公开板。来自 3 位不同房主的有效记录才生效，本机发布的记录可直接生效。");
            if(!CommunityServices.CanRead)Paragraph("未配置下载目录。");
            else if(ToggleRow("自动下载",Shared.ReadOn,Shared.ReadOn?"同步成功后每 30 分钟检查，失败后 5 分钟重试。":"仅在手动点击下载时更新。"))
                Sw.Set("shareread",!Shared.ReadOn,true);
            GUILayout.BeginHorizontal();
            GUILayout.Label("公开板 "+Shared.BoardCount+" 条    ·    已载入 "+Shared.Count+" 条    ·    生效 "+_activeShares+" 条",T.Body,GUILayout.Height(36));
            GUILayout.FlexibleSpace();
            if(ActionButton(Shared.Pulling?"下载中":"立即下载",T.BtnGreen,115,CommunityServices.CanRead&&!Shared.Pulling))Shared.ForcePull();
            if(ActionButton("清除缓存",T.BtnGhost,118,!Shared.Flushing))
                Ask("清除共享缓存","移除本机内存里的外部共享记录，暂停自动下载一小时。保留本地名单、待上传队列和公开板内容。",
                    "清除缓存",()=>!Shared.Flushing,Shared.Clear);
            GUILayout.EndHorizontal();
            EndSection();
            if (!Shared.ReportOn)
            {
                Section("本机上报");
                Paragraph("未配置上报通道。仅下载共享名单，不会上传本机记录。");
                Paragraph(M.Line(Shared.Status ?? "",315));
                EndSection();
                return;
            }
            Section("本机上报","只有你确认上传后才会发送。内容包括双方账号摘要、玩家昵称、判定原因和时间。请先复核记录。");
            GUILayout.BeginHorizontal();
            string amount=Shared.Flushing?"已完成 "+Shared.BatchDone+" / "+Shared.BatchTotal:
                "可上传 "+_pendingUploads+" 条    ·    暂存 "+_held+" 条    ·    单批最多 300 条";
            GUILayout.Label(amount,T.Body,GUILayout.Height(38));
            GUILayout.FlexibleSpace();
            if(ActionButton(_preview==null?"预览本批":"刷新预览",T.Btn,125,!Shared.Flushing))
            {
                _preview=Shared.Preview();_previewPage=0;
                _summaryAt=0;
            }
            if(ActionButton(Shared.Flushing?"上传中":"确认上传",T.BtnOrange,119,!Shared.Flushing&&_preview!=null&&_preview.Labels.Count>0))
            {
                var approved=_preview;
                Ask("上传到公共共享板","将公开发送已预览的 "+approved.Labels.Count+" 条记录，包含昵称、原因、时间及双方账号摘要。清除本地缓存不能撤回已发送内容。",
                    "上传 "+approved.Labels.Count+" 条",approved.Valid,()=>{Shared.FlushPending(approved);_preview=null;},true);
            }
            GUILayout.EndHorizontal();
            if(Shared.Flushing)
            {
                var r=GUILayoutUtility.GetRect(1,8,GUILayout.ExpandWidth(true));
                GUI.DrawTexture(r,T.TrackOff);
                r.width*=Mathf.Clamp01((float)Shared.BatchDone/Math.Max(1,Shared.BatchTotal));
                GUI.DrawTexture(r,T.TrackOn);
            }
            if(_preview!=null)
            {
                int n=_preview.Labels.Count;
                if(n==0)GUILayout.Label("暂无可上传记录。未核验、已解除或今天已上传的项目不会发送。",T.MutedLabel);
                else
                {
                    _previewPage=M.Page(_previewPage,n);
                    GUILayout.BeginHorizontal();
                    GUILayout.Label("本批预览    "+(_previewPage+1)+" / "+M.Pages(n),T.RowTitle,GUILayout.Height(32));
                    GUILayout.FlexibleSpace();
                    if(ActionButton("上一页",T.BtnGhost,84,_previewPage>0))_previewPage--;
                    if(ActionButton("下一页",T.BtnGhost,84,_previewPage+1<M.Pages(n)))_previewPage++;
                    GUILayout.EndHorizontal();
                    for(int i=_previewPage*M.PageSize;i<Math.Min(n,(_previewPage+1)*M.PageSize);i++)
                        Paragraph((i+1).ToString("00")+"    "+M.Line(_preview.Labels[i],112));
                }
            }
            EndSection();
            Section("同步情况");
            string status=Shared.Status??"";
            if(status.Length==0||status=="未启动")status="等待首次同步。若公开板没有当天文件，会保留可用的历史记录。";
            Paragraph(M.Line(status,315));
            if(Shared.HeldCount>0)GUILayout.Label("身份未核实、当天已上报或旧版存疑的松绑及音效记录会暂存。本机解除后排除对应记录。",T.MutedLabel);
            EndSection();
        }

        static bool ReadyTools => Host && !MapRefresh.IsRefreshing && !IdentityRefresh.Busy;

        static void DrawRoomPage()
        {
            Section("开房偏好","设置会保存在本机。当前阶段不支持修改时，将在下次开房生效。");
            RoomNameFeature.DrawRow();
            GUILayout.Space(8);
            bool hostOnly=ClassBellPermission.Current;
            GUILayout.BeginHorizontal();
            GUILayout.Label("允许敲上课铃",T.Strong,GUILayout.Height(35));
            GUILayout.FlexibleSpace();
            if(ActionButton("仅房主",hostOnly?T.TabActive:T.Tab,115))SetBell(true);
            if(ActionButton("所有人",!hostOnly?T.TabActive:T.Tab,115))SetBell(false);
            GUILayout.EndHorizontal();
            EndSection();
            Section("房间工具",Host?"请在房间加载完成后操作。":"验证为房主后，才能操作当前房间。");
            DrawMapRefresh();
            DrawSoundMute();
            if(ToggleRow("全房间霸体",Armor.On,"开关影响房间内所有玩家，并会发送房间提示。",Host&&Sw.Master))
            {
                bool was=Armor.On;
                AskRoom(was?"关闭全房霸体":"开启全房霸体","此操作会切换所有玩家的霸体状态，并通知房间内的玩家。","确认切换",
                    ()=>{if(Sw.Master&&was==Armor.On)Armor.Set(!was);},false);
            }
            if(ToggleRow("自动霸体",Armor.Auto,"准备阶段开启，上课时关闭。",Current()==null||Host))Armor.SetAuto(!Armor.Auto);
            ActionRow("解除异常控制","临时切换角色并恢复，随后核对身份。已完成 "+IdentityRefresh.Done+" 次。",
                IdentityRefresh.Busy?"恢复中":"一键解控",T.BtnGhost,()=>{
                    AskRoom("刷新玩家身份","短暂切换场内角色，再恢复原身份并核对。执行期间请避免刷新地图或强制结算。","开始解控",
                        ()=>{if(ReadyTools)IdentityRefresh.Start();});
                },ReadyTools);
            EndSection();
            if (Host)
            {
                Section("本房诊断","只在本机显示。长帧指耗时达到 100 毫秒的帧，进房时间与长帧重合不代表因果关系。");
                Paragraph("最长帧 "+RoomDiagnostics.PeakMs.ToString("F0")+" 毫秒    ·    长帧 "+RoomDiagnostics.Slow+
                    " 次    ·    进房 "+RoomDiagnostics.Joins+" 次    ·    最近进房处理 "+RoomDiagnostics.JoinMs.ToString("F1")+
                    " 毫秒    ·    进房后 3 秒内最长帧 "+RoomDiagnostics.JoinPeakMs.ToString("F0")+" 毫秒");
                GUILayout.Label("过滤不完整消息 "+PacketGuard.Incomplete+" 条    ·    短时削峰 "+PacketGuard.ShortBursts+
                    " 次    ·    离座同步 "+SeatRelay.Reordered+" 次    ·    暂缓松绑 "+FlowGuard.RemoteReleases+" 次",T.MutedLabel);
                if(!string.IsNullOrEmpty(RoomDiagnostics.LastExit))GUILayout.Label("最近离开    "+RoomDiagnostics.LastExit,T.MutedLabel);
                if(!string.IsNullOrEmpty(RoomDiagnostics.TeacherExit)&&RoomDiagnostics.TeacherExit!=RoomDiagnostics.LastExit)
                    GUILayout.Label("老师离开    "+RoomDiagnostics.TeacherExit,T.MutedLabel);
                EndSection();
            }
            DrawRoomPresets();
            Section("提前结束本局","仅限准备或上课阶段。需要选择获胜方，确认后无法在本面板撤回。");
            GUILayout.BeginHorizontal();
            GUILayout.Label("本次启动已执行 "+ForceEnd.Count+" 次",T.MutedLabel,GUILayout.Height(36));
            GUILayout.FlexibleSpace();
            bool active=CanFinish();
            if(ActionButton("判学生胜",T.BtnDanger,151,active)) AskEnd(false);
            if(ActionButton("判老师胜",T.BtnDanger,151,active)) AskEnd(true);
            GUILayout.EndHorizontal();
            EndSection();
        }

        static void SetBell(bool only)
        {
            if(Current()!=null&&!Host)
            {
                Sw.ClassBellHostOnly=only;Sw.Save();
                Toasts.Notice("上课铃权限","已保存下次开房的设置。");
                return;
            }
            ClassBellPermission.Set(only,out string message);
            Toasts.Notice("上课铃权限",message);
        }

        static bool CanFinish()
        {
            if (!ReadyTools || !MonoSingletonT<ClassroomManager>.IsSingletonActive()) return false;
            var stage=MonoSingletonT<ClassroomManager>.Instance.curState;
            return stage==EClassroomState.Prepare || stage==EClassroomState.Classing;
        }

        static void AskEnd(bool teacher)
        {
            if(!CanFinish())return;
            var room=Current();
            var cm=MonoSingletonT<ClassroomManager>.Instance;
            var setting=cm.currentSetting;
            int floor=cm.currentFloor;
            string side=teacher?"老师":"学生";
            Ask("提前结束本局","将立即结束当前对局，判"+side+"获胜。所有玩家都会进入结算，确认前请再次核对获胜方。",
                "判"+side+"胜",()=>CanFinish() && ReferenceEquals(room,Current())
                && ReferenceEquals(cm,MonoSingletonT<ClassroomManager>.Instance) && floor==cm.currentFloor
                && ReferenceEquals(setting,cm.currentSetting),()=>{
                    if(!ForceEnd.Run(teacher))Toasts.Notice("未结束本局","仅限准备或上课阶段。请等待地图和身份刷新完成。");
                });
        }

        static void DrawMapRefresh()
        {
            ActionRow("地图刷新","重新加载场景和模型，尝试恢复玩家位置。已执行 "+MapRefresh.Count+" 次。",
                MapRefresh.IsRefreshing?"刷新中":"刷新地图",T.BtnGhost,()=>{
                    AskRoom("刷新全房地图","所有玩家都会重新加载场景和模型，期间可能短暂无法操作。","确认刷新",
                        ()=>{MapRefresh.Run(out var msg);Toasts.Notice("地图刷新",msg);});
                },ReadyTools);
        }

        static void DrawSoundMute()
        {
            bool muted=SoundMuteGuard.Enabled;
            string help=muted?"已拦截上行 "+SoundMuteGuard.DroppedIncoming+" 条，下发 "+SoundMuteGuard.DroppedOutgoing+" 条。":
                "只处理联网音效，保留背景音乐、语音和本地界面音。";
            ActionRow("全房联网音效",help,muted?"恢复联网音效":"一键静音",muted?T.BtnGreen:T.BtnGhost,()=>{
                if(!Host||SoundMuteGuard.Enabled!=muted)return;
                SoundMuteGuard.Toggle(out string msg);
                Toasts.Notice("一键静音", msg);
            },Host,158);
        }

        static float _presetAppliedAt = -10f;
        static int _lastPreset = -2;
        static bool PresetButton(int index, string label, bool selected)
        {
            bool before=GUI.enabled;
            float age=Time.unscaledTime-_presetAppliedAt;
            bool waiting=_lastPreset==index && age>=0f && age<1.5f;
            GUI.enabled=before && !waiting;
            try
            {
                if(!GUILayout.Button(label,selected?T.BtnGreen:T.BtnGhost,GUILayout.Height(38)))return false;
                _presetAppliedAt=Time.unscaledTime;
                _lastPreset=index;
                return true;
            }
            finally { GUI.enabled=before; }
        }

        static void DrawRoomPresets()
        {
            if(!_presetLoaded||Time.unscaledTime>=_nextPresetCheck)
            {
                _nextPresetCheck=Time.unscaledTime+2f;
                if(!_presetLoaded||RoomPresets.Changed())RoomPresets.Reload();
                _presetLoaded=true;
            }
            Section("默认房规","选用预设后，下次开房会自动套用。已验证房主可在开课前同步应用。");
            GUILayout.BeginHorizontal();
            GUILayout.Label(M.Line(RoomPresets.Status),T.Small,GUILayout.Height(34));
            GUILayout.FlexibleSpace();
            if(ActionButton("重新读取",T.BtnGhost,110))RoomPresets.Reload();
            GUILayout.EndHorizontal();
            GUILayout.Space(4f);
            int n=RoomPresets.Items.Count;
            _presetScroll=GUILayout.BeginScrollView(_presetScroll,false,n>4,GUIStyle.none,GUI.skin.verticalScrollbar,
                GUILayout.Height(Math.Min(5,n+1)*42+5));
            if(PresetButton(-1,RoomPresets.IsSystemDefault?"系统默认    ·    已选用":"系统默认",RoomPresets.IsSystemDefault))
            {
                RoomPresets.ApplyDefault(out var msg);Toasts.Notice("房间预设",msg);
            }
            for(int i=0;i<n;i++)
            {
                bool selected=RoomPresets.SelectedIndex==i;
                GUILayout.Space(3);
                if(PresetButton(i,M.Line(RoomPresets.Label(i),75),selected))
                {
                    RoomPresets.Apply(i,out var msg);Toasts.Notice("房间预设",msg);
                }
            }
            GUILayout.EndScrollView();
            if(n==0)GUILayout.Label("可先在游戏的房间规则页保存预设，再点重新读取。",T.MutedLabel);
            EndSection();
        }

        static void DrawVersions()
        {
            Section("版本管理","已加载 v"+Entry.Version+"    ·    "+M.Line(UpdateCheck.RunningFrom));
            if (!CommunityServices.CanUpdate)
                Paragraph("社区源码版未配置工坊更新。请从你信任的维护者获取新版本并手动安装。");
            else
            {
                Row("updcheck",Sw.UpdateCheck,"自动检查工坊更新","保留本机设置和名单。更新文件在重启游戏后加载。");
                bool checking=UpdateCheck.State==UpdateCheck.Stage.Checking;
                ActionRow("工坊检查",string.IsNullOrEmpty(UpdateCheck.Note)?"已检查 "+UpdateCheck.Checks+" 次":M.Line(UpdateCheck.Note,154),
                    checking?"检查中":UpdateCheck.State==UpdateCheck.Stage.Failed?"重新检查":"立即检查",T.BtnGreen,()=>{
                        UpdateCheck.ManualCheck=true;
                        UpdateCheck.ShowPrompt();
                        if(UpdateCheck.State==UpdateCheck.Stage.Failed)UpdateCheck.Retry();else UpdateCheck.Begin();
                    },!checking);
                if(UpdateNotice.OwnerKnown)
                {
                    string ver=UpdateNotice.TargetVersion;
                    string pub=UpdateCheck.PublishedVersion;
                    string label=UpdateNotice.Publishing?"正在提交":UpdateNotice.CanPublish?"手动上报版本更新":"等待 Steam 上线";
                    string hint=(UpdateCheck.SteamOnline()?"本机 Steam 作者已验证":"已识别作者，Steam 暂时离线")+
                        "    ·    上报 v"+ver+"    ·    "+(string.IsNullOrEmpty(pub)?"工坊版本待核对":"工坊 v"+pub);
                    ActionRow("作者更新提醒",hint,label,T.BtnOrange,()=>AskPublish(ver),UpdateNotice.CanPublish,188);
                    GUILayout.Label("仅发送检查提醒，不上传模组文件。请先在工坊发布版本。"+
                        (string.IsNullOrEmpty(UpdateNotice.LastStatus)?"":("    "+UpdateNotice.LastStatus)),T.MutedLabel);
                }
            }
            EndSection();
            Section("操作说明");
            HelpRow("Y","打开或收起面板。若其他界面占用光标，可长按约半秒。");
            HelpRow("Esc","取消当前确认，退出输入，或关闭面板。");
            HelpRow("Ctrl + F","在玩家或名单页定位搜索框。");
            HelpRow("Enter","提交移速数值，或结束当前输入。");
            HelpRow("拖动标题","移动面板。切换分辨率后自动居中。");
            EndSection();
            Section("本地数据");
            Paragraph("设置、黑白名单和待上传队列分别保存在 Mods/Config/wce.hardban。关闭面板不会重置这些内容。");
            GUILayout.Label("同步和处罚为独立功能。自动下载不会自动上传，预览共享记录也不会发出请求。",T.MutedLabel);
            EndSection();
        }

        static void AskPublish(string version)
        {
            string current=UpdateCheck.PublishedVersion;
            string check=string.IsNullOrEmpty(current)?"尚未核对工坊版本，请确保版本已发布。":
                current!=version?"最近查到工坊 v"+current+"，和上报版本不同。请先核对发布状态。":"工坊版本与本次提醒一致。";
            Ask("手动上报版本更新","将发送云端黑名单 v"+version+" 的更新检查提醒。"+check+
                "\n仅发送版本、时间及提醒文字，不会上传文件、名单或 Steam ID。",
                "发送 v"+version,()=>UpdateNotice.CanPublish && UpdateNotice.TargetVersion==version
                   && current==UpdateCheck.PublishedVersion,()=>UpdateNotice.Confirm(version),false);
        }

        static void HelpRow(string key,string note)
        {
            GUILayout.BeginHorizontal(GUILayout.Height(36));
            GUILayout.Label(key,T.Chip,GUILayout.Width(115),GUILayout.Height(29));
            GUILayout.Space(16f);
            GUILayout.Label(note,T.Body,GUILayout.Height(30));
            GUILayout.EndHorizontal();
        }

    }
}

