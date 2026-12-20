using System;
using UnityEngine;
using T = WceHardBan.PaperTheme;
using I = WceHardBan.SchoolIcons;
using M = WceHardBan.PanelModel;

namespace WceHardBan
{
    internal static partial class Ui
    {
        const int Overview=0, Players=1, Records=2, Sharing=3, Rules=4, Penalty=5, RoomTools=6, Versions=7;
        const float W=M.Width,H=M.Height, X=246f, C=W-X-28f;
        static readonly string[] Titles={"防护总览","房内玩家","本地名单","名单共享","检测规则","处罚设置","房间管理","版本与帮助"};
        static readonly string[] Descriptions={
            "查看本机设置和当前房间的保护状态",
            "按小地图编号查看真人，受处罚的玩家优先显示",
            "管理离线记录，在线玩家请在房内玩家页操作",
            "下载共享记录，查看本机待上传的判定",
            "管理防透视、行为校验和移动容错",
            "选择命中规则后采取的动作",
            "调整开房偏好，处理当前房间的异常",
            "查看已加载的版本、快捷键和更新状态"
        };
        static readonly Vector2[] Scrolls=new Vector2[Titles.Length];
        static readonly string[] Queries=new string[2];
        static readonly int[] Filter={0,0}, Pages={0,0};
        static int _page, _nextPage=-1, _ruleTab;
        static bool _focusSearch, _inputFocused;
        static int _lastWidth, _lastHeight;
        static Vector2 _dragOffset;
        static M.Confirmation _prompt;
        static float _summaryAt;
        static int _toReview, _activeShares, _pendingUploads, _held, _online, _locked;
        internal static bool Typing => Sw.Open && _inputFocused;
        internal static bool Modal => Sw.Open && _prompt!=null;

        static void RefreshSummary()
        {
            if (Time.unscaledTime<_summaryAt) return;
            _summaryAt=Time.unscaledTime+1f;
            _online=Core.RoomPlayerCount();
            _locked=Core.InRoomPunishedCount();
            _activeShares=Shared.EffectiveCount;
            _toReview=Core.ReviewCount();
            _pendingUploads=Shared.PendingTotal;
            _held=Shared.HeldCount;
        }

        static Room Current()
        {
            try { return MonoSingletonT<RoomManager>.IsSingletonActive() ? MonoSingletonT<RoomManager>.Instance.CurrentRoom : null; }
            catch { return null; }
        }

        static bool Host => HostGate.CanToggleMaster && Current()!=null;

        internal static void OpenRecord(ulong uid,string name)
        {
            OpenPanel();
            var u=Core.UnitOf(uid);
            bool online=u!=null&&u.isPlayer&&u.isActived&&!AiDecoy.IsDecoy(uid);
            int i=online?0:1;
            Queries[i]=online?Core.NameOf(u):M.Line(name);
            Filter[i]=Pages[i]=0;
            Go(online?Players:Records);
        }

        static void Blur()
        {
            GUIUtility.keyboardControl=0;
            _focusSearch=_inputFocused=false;
        }

        static void Go(int page)
        {
            if (page<0||page>=Titles.Length) return;
            Blur();
            _prompt=null;
            if(page!=Sharing) _preview=null;
            _nextPage=page;
            _offlineNextAt=_onlineNextAt=_summaryAt=0f;
        }

        static void Ask(string title,string body,string label,Func<bool> verify,Action run,bool danger=true)
        {
            if (!GUI.enabled || _prompt!=null) return;
            Blur();
            _prompt=new M.Confirmation(title,body,label,Time.unscaledTime,verify,run,danger);
        }

        static void AskRoom(string title,string body,string label,Action run,bool danger=true)
        {
            var room=Current();
            if (!Host || room==null) return;
            Ask(title,body,label,()=>Host && ReferenceEquals(Current(),room),run,danger);
        }

        static bool Control(Rect r,string label,GUIStyle style,bool allowed=true)
        {
            bool before=GUI.enabled;
            GUI.enabled=before && allowed;
            try { return GUI.Button(r,label,style); }
            finally { GUI.enabled=before; }
        }

        static bool ActionButton(string label,GUIStyle style,float width,bool allowed=true,float height=34f)
        {
            bool before=GUI.enabled;
            GUI.enabled=before&&allowed;
            try { return GUILayout.Button(label,style,GUILayout.Width(width),GUILayout.Height(height)); }
            finally { GUI.enabled=before; }
        }

        static void HandleKeys(Event e)
        {
            if (e.type!=EventType.KeyDown || !GUI.enabled) return;
            if (e.keyCode==KeyCode.Escape)
            {
                if (_prompt!=null) _prompt=null;
                else if (_inputFocused) Blur();
                else Close();
                e.Use();
            }
            else if (_prompt==null && (_page==Players||_page==Records) && e.control && e.keyCode==KeyCode.F)
            {
                _focusSearch=true;e.Use();
            }
            else if (_prompt==null && e.keyCode==KeyCode.Return && _inputFocused)
            {
                if (GUI.GetNameOfFocusedControl()=="hb.limit") ApplySpeedLimitText();
                Blur();
                e.Use();
            }
        }

        internal static void Draw()
        {
            if(!Sw.Open) return;
            T.Ensure();T.ApplyScrollbar();
            var e=Event.current;
            if (e.type==EventType.Layout && _nextPage>=0)
            {
                _page=_nextPage;
                _nextPage=-1;
            }
            if (_prompt!=null && _prompt.Expired(Time.unscaledTime)) _prompt=null;
            HandleKeys(e);
            if (!Sw.Open) return;
            RefreshSummary();
            int width=Screen.width,height=Screen.height;
            float scale=M.Fit(width,height);
            float cw=width/scale,ch=height/scale;
            if (!_placed||_lastWidth!=width||_lastHeight!=height)
            {
                _placed=true;_lastWidth=width;_lastHeight=height;
                _win=new Rect(Mathf.Round((cw-W)*.5f),Mathf.Round((ch-H)*.5f),W,H);
            }
            var oldMatrix=GUI.matrix;
            var oldColor=GUI.color;
            int depth=GUI.depth;
            GUI.depth=-1500;
            bool enabled=GUI.enabled;
            try
            {
                GUI.color=Color.white;
                GUI.matrix=Matrix4x4.TRS(Vector3.zero,Quaternion.identity,new Vector3(scale,scale,1));
                if (enabled && _prompt==null && e.type==EventType.MouseDown && e.button==0 &&
                    new Rect(_win.x,_win.y,W-406,Toasts.Any?50:78).Contains(e.mousePosition))
                {
                    _drag=true;_dragOffset=e.mousePosition-_win.position;Blur();e.Use();
                }
                if (e.rawType==EventType.MouseUp) _drag=false;
                if (_drag && e.type==EventType.MouseDrag)
                {
                    _win.position=e.mousePosition-_dragOffset;
                    e.Use();
                }
                _win.x=Mathf.Clamp(_win.x,4f,Mathf.Max(4f,cw-W-4f));
                _win.y=Mathf.Clamp(_win.y,4f,Mathf.Max(4f,ch-H-4f));
                GUI.Box(new Rect(_win.x+5,_win.y+8,W,H),"",T.Shadow);
                GUI.Box(_win,"",T.Window);
                GUI.BeginGroup(_win);
                try
                {
                    GUI.enabled=enabled && _prompt==null;
                    DrawNavigation();
                    DrawHeader();
                    if (_page==Overview) DrawOverview();
                    else if (_page==Players||_page==Records) DrawDirectory();
                    else DrawSettings();
                    GUI.enabled=enabled;
                    if (_prompt!=null) DrawConfirmation();
                    else Toasts.Inline(W,H);
                    if (e.type==EventType.Repaint||e.type==EventType.KeyUp||e.type==EventType.MouseUp)
                    {
                        var control=GUI.GetNameOfFocusedControl();
                        _inputFocused=control=="hb.search"||control=="hb.limit"||control=="wce.hardban.roomname";
                    }
                }
                finally {GUI.EndGroup();}
                if (enabled && _win.Contains(e.mousePosition) && (e.isMouse||e.type==EventType.ScrollWheel)) e.Use();
            }
            finally
            {
                GUI.enabled=enabled;GUI.matrix=oldMatrix;GUI.color=oldColor;GUI.depth=depth;
            }
        }

        static void DrawNavigation()
        {
            GUI.Box(new Rect(5,5,211,H-10),"",T.Rail);
            I.Draw(I.Shield,21,25,46,T.Gold);
            GUI.Label(new Rect(76,23,130,30),"校园守卫",T.RailTitle);
            GUI.Label(new Rect(76,51,134,22),"共享黑名单",T.RailSmall);
            GUI.Label(new Rect(27,98,164,22),"值班台",T.SectionLabel);
            GUI.Label(new Rect(27,347,164,22),"房主管理",T.SectionLabel);
            for (int i=0;i<Titles.Length;i++)
            {
                float y=129+i*51+(i>=4?44:0);
                bool chosen=_page==i;
                var r=new Rect(17,y,186,45);
                if(GUI.Button(r,Titles[i],chosen?T.NavActive:T.Nav)) Go(i);
                I.Draw(i,33,y+11,23,chosen?T.Navy:T.Light);
                if (i==Players&&_locked>0) GUI.Label(new Rect(160,y+10,32,25),_locked.ToString(),T.ChipBad);
            }
            GUI.Label(new Rect(27,624,38,28),"Y",T.Key);
            GUI.Label(new Rect(77,624,119,28),"打开或收起",T.RailSmall);
            GUI.Label(new Rect(27,661,44,28),"Esc",T.Key);
            GUI.Label(new Rect(81,661,119,28),"取消或返回",T.RailSmall);
            GUI.Label(new Rect(28,704,166,24),"HardBan   v"+Entry.Version,T.SectionLabel);
        }

        static void DrawHeader()
        {
            GUI.Label(new Rect(X,19,C-240,37),Titles[_page],T.Title);
            if (!Toasts.Any) GUI.Label(new Rect(X,57,C-390,24),Descriptions[_page],T.Small);
            if (_page!=Versions && UpdateNotice.OwnerKnown && GUI.Button(new Rect(W-395,28,173,37),"作者版本上报",T.BtnGhost)) Go(Versions);
            GUI.Label(new Rect(W-206,31,118,32),HostGate.LockTag,HostGate.CanToggleMaster?T.ChipOk:T.Chip);
            if (GUI.Button(new Rect(W-68,27,40,40),"",T.BtnGhost)) Close();
            I.Draw(I.Close,W-59,36,22,T.Ink);
        }

        static void DrawOverview()
        {
            bool host=Host;
            bool on=host&&Sw.Master;
            GUI.Box(new Rect(X,98,C,155),"",T.Board);
            I.Draw(I.Shield,X+24,130,78,T.White);
            I.Draw(I.Star,X+87,117,22,T.Gold);
            I.Draw(I.Star,X+15,200,16,T.Gold);
            GUI.Label(new Rect(X+124,116,510,26),host?"当前房间":"本机防护配置",T.BoardText);
            string title=!host?(HostIntegrity.Compromised?"房主权限已锁定":HostGate.LockTag):!on?"自动检测已关闭":Sw.Gray?"观察模式已开启":"房间防护运行中";
            GUI.Label(new Rect(X+123,145,565,42),title,T.Banner);
            string desc=!host?(HostIntegrity.Compromised?HostGate.Why:"开房并验证房主身份后，按已保存的设置运行。"):
                !on?"本轮暂停自动检测，房间工具仍可单独使用。":Sw.Gray?"保留异常记录，暂停自动拉黑。":"异常行为按规则处理，缺少道具状态的音效不计违规。";
            GUI.Label(new Rect(X+124,193,604,32),desc,T.BoardText);
            if (Control(new Rect(W-222,154,164,46),host?(on?"暂停检测":"开启检测"):"查看检测规则",T.BtnOrange))
            {
                if (!host) Go(Rules);
                else if (!on) Sw.Flip("master");
                else AskRoom("暂停自动检测","关闭后，自动校验和处罚将暂停。已保存的本地名单及各项设置都会保留。","暂停检测",()=>{if(Sw.Master)Sw.Flip("master");});
            }
            Metric(0,"房间成员",_online,I.People,Players);
            Metric(1,"处罚中",_locked,I.Rule,Players);
            Metric(2,"防透视投影",AiDecoy.Count,I.Eye,Rules);
            Metric(3,Shared.ReportOn?"待上传":"上报未配置",_pendingUploads,I.Share,Sharing);
            float half=(C-16)/2;
            GUI.Box(new Rect(X,390,half,292),"",T.Card);
            GUI.Label(new Rect(X+21,406,202,34),"常用操作",T.Header);
            Shortcut(0,I.Eye,"防透视假玩家",AiDecoy.Status,Rules);
            Shortcut(1,I.Rule,"命中后的处理",Sw.Gray?"观察模式":"按规则处罚",Penalty);
            Shortcut(2,I.Sound,"房间声音",SoundMuteGuard.Enabled?"全房音效已静音":"正常校验",RoomTools);
            float rx=X+half+16;
            GUI.Box(new Rect(rx,390,half,292),"",T.Card);
            GUI.Label(new Rect(rx+21,406,300,34),"运行摘要",T.Header);
            GUI.Label(new Rect(rx+21,452,half-42,27),"共享名单",T.Strong);
            GUI.Label(new Rect(rx+21,482,half-42,30),(!CommunityServices.CanRead?"下载未配置":Shared.ReadOn?"自动下载已开":"手动下载")+"    ·    生效 "+_activeShares+" 条",T.Small);
            GUI.DrawTexture(new Rect(rx+21,527,half-42,1),T.HLine);
            GUI.Label(new Rect(rx+21,543,half-42,29),"最近一次拉黑",T.Strong);
            GUI.Label(new Rect(rx+21,575,half-42,64),string.IsNullOrEmpty(Core.LastReason)?"本次启动后还没有拉黑记录。":M.Line(Core.LastReason,68),T.MutedLabel);
            if (_toReview>0 && GUI.Button(new Rect(rx+19,632,192,32),"待复核  "+_toReview+" 条  ·  已暂停",T.Link))
            {
                Filter[1]=2;Pages[1]=0;Queries[1]="";Go(Records);
            }
            if (GUI.Button(new Rect(rx+half-133,632,114,32),"查看本地名单",T.Link))
            {
                Filter[1]=Pages[1]=0;Queries[1]="";Go(Records);
            }
            GUI.Label(new Rect(X+2,699,C-8,32),"房间工具只对已验证的房主开放。检测开关和本地名单保存在本机。",T.Small);
        }

        static void Metric(int i,string title,int value,int icon,int page)
        {
            float w=(C-42)/4,x=X+i*(w+14);
            if(GUI.Button(new Rect(x,269,w,105),"",T.CardButton))
            {
                if(page==Players){Filter[0]=i==1?1:0;Queries[0]="";Pages[0]=0;}
                if(page==Rules)_ruleTab=0;
                Go(page);
            }
            GUI.Label(new Rect(x+18,281,w-58,27),title,T.Small);
            I.Draw(icon,x+w-42,285,22,i==1&&value>0?T.Red:T.Teal);
            GUI.Label(new Rect(x+18,313,w-45,43),value.ToString(),T.Number);
            I.Draw(I.Arrow,x+w-37,329,16,T.Muted);
        }

        static void Shortcut(int i,int icon,string label,string value,int page)
        {
            float y=448+74*i;
            if (GUI.Button(new Rect(X+10,y,427,68),"",T.HoverRow))
            {
                if (page==Rules) _ruleTab=0;
                Go(page);
            }
            I.Draw(icon,X+23,y+19,28,T.Teal);
            GUI.Label(new Rect(X+67,y+5,320,26),label,T.Strong);
            GUI.Label(new Rect(X+67,y+31,332,27),value,T.Small);
            I.Draw(I.Arrow,X+404,y+24,18,T.Muted);
        }

        static void DrawConfirmation()
        {
            var prompt=_prompt;
            if (prompt==null) return;
            GUI.Box(new Rect(0,0,W,H),"",T.Cover);
            float left=(W-540)/2, top=(H-284)/2;
            GUI.Box(new Rect(left+4,top+6,540,284),"",T.Shadow);
            GUI.Box(new Rect(left,top,540,284),"",T.Card);
            I.Draw(I.Shield,left+24,top+24,36,prompt.Danger?T.Red:T.Teal);
            GUI.Label(new Rect(left+74,top+22,435,40),prompt.Title,T.Header);
            GUI.Label(new Rect(left+28,top+76,484,106),prompt.Detail,T.Label);
            GUI.DrawTexture(new Rect(left+27,top+194,486,1),T.HLine);
            GUI.Label(new Rect(left+28,top+215,135,40),"Esc 取消",T.Small);
            if(GUI.Button(new Rect(left+228,top+215,118,42),"取消",T.BtnGhost)) _prompt=null;
            if(GUI.Button(new Rect(left+358,top+215,154,42),prompt.Label,prompt.Danger?T.BtnDanger:T.BtnGreen))
            {
                _prompt=null;
                try
                {
                    if(!prompt.Confirm(Time.unscaledTime)) Toasts.Notice("操作未执行","房间、对象或状态已变化，请刷新后重试。");
                }
                finally {_onlineNextAt=_offlineNextAt=_summaryAt=0f;}
            }
        }
    }
}
