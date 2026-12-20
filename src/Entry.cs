using UnityEngine;
using WorstClassEver.ModAPI;

namespace WceHardBan
{
    /// <summary>房主端防护、名单管理、联网同步和本地交互入口。</summary>
    public sealed class Entry : IMod
    {
        public const string Version = "1.4.53";

        public void OnLoad(ModContext context)
        {
            UpdateCheck.LoadedDirectory = context?.ModDirectory;
            Core.Boot(context);
            ViolationBook.Boot(context != null ? context.ConfigDirectory : null);
            Sw.Boot(context != null ? context.ConfigDirectory : null);
            RoomNameFeature.Boot(context != null ? context.ConfigDirectory : null);
            RoomPresets.Boot();
            HostGate.Force("启动验证");   // 1.1.82：未确认房主前总开关锁死
            Whitelist.Boot(context != null ? context.ConfigDirectory : null);
            Shared.Boot(context != null ? context.ConfigDirectory : null);
            ProxyRoute.Boot(context != null ? context.ConfigDirectory : null);
            LoadOrderGuard.Boot(context != null ? context.ConfigDirectory : null);
            UpdateNotice.Boot(context != null ? context.ConfigDirectory : null);
            Armor.Boot(context != null ? context.ConfigDirectory : null);   // 1.1.40：自动霸体开关

            var go = new GameObject("WCE.HardBan.Driver");
            Object.DontDestroyOnLoad(go);
            go.hideFlags = HideFlags.HideAndDontSave;
            go.AddComponent<Driver>();

            var ui = new GameObject("WCE.HardBan.UI");
            Object.DontDestroyOnLoad(ui);
            ui.hideFlags = HideFlags.DontSave;
            ui.AddComponent<UiHost>();
            PanelInput.Install();

            Detect.Install();
            NetworkSoundGuard.Install();   // 1.4.50：联网 OneShot 也可停止，超时只清音不封人
            SoundMuteGuard.Install();      // 1.4.51：人工一键静音覆盖上行与两条下发路径
            NetCull.Install();
            SyncObserverGuard.Install();   // 1.4.26：纯客户端观察端不再因释放包把远端姿态流打成等待 anchor

            SyncRecovery.Install();        // 1.4.47：波动后重播原生补包，并发现遗漏的等待 anchor
            SyncReleaseBroadcastPatch.Install();   // 只在原生成功释放后重播有效位置。
            HostSyncRepair.Install();       // 1.4.27：目标本端释放后补 anchor，修房主本人被释放包卡住
            PacketGuard.Install();
            JoinBlock.Install();
            RoomDiagnostics.Install();
            AiDecoy.Install();
            AiCaptureGuard.Install();
            RoomNameFeature.Install();
            Armor.Install();
            CrawlCameraGuard.Install();
            FxGuard.Install();
            SmokeGuard.Install();
            PillarFieldGuard.Install();
            StuckGuard.Install();
            ClassEndGuard.Install();
            SceneGuard.Install();          // 1.1.51：场景重载后清位置基准，修「进房间坐标沿用上一局」
            FlowGuard.Install();
            TeacherGuard.Install();
            ElevatorGuard.Install();
            Debug.Log("[HardBan] 已加载 v" + Version + "，按 Y 打开面板。本机记录 "
                + (Core.IdBans.Count + Core.Names.Count) + " 条，待复核 " + Core.ReviewCount() + " 条");
        }
    }

    public sealed class Driver : MonoBehaviour
    {
        internal static Driver Instance;

        void Awake()
        {
            Instance = this;
        }

        void OnApplicationQuit() { RoomNameFeature.Flush(); ViolationBook.Flush(); }

        void OnDestroy()
        {
            if (Instance != this) return;
            RoomNameFeature.Flush();
            ViolationBook.Flush();
            Instance = null;
        }

        void Update()
        {
            HostGate.Tick();   // 1.1.82：先验房主，再跑任何检测
            Core.WatchRoomLifecycle(); // 关闭检测也必须识别离房
            SteamId.Tick();
            Detect.TickVoice();   // 1.1.52：一键静音的原生房间语音，注册晚/换 UID 时补上
            try { IdentityRefresh.Tick(); }   // 1.1.83：解控是管理员动作，放在最前，避免被其它 Tick 阻塞
            catch (System.Exception e) { Debug.LogWarning("[HardBan] 解控 Tick 异常：" + e.Message); }
            UpdateCheck.Tick();
            LoadOrderGuard.Tick();
            Sw.TickHotkey();
            ProxyRoute.Tick();
            Shared.Tick();
            ViolationBook.Tick();
            MapRefresh.Tick();
            RoomPresets.AutoTick();
            ClassBellPermission.Tick();
            UpdateNotice.Tick();
            AiDecoy.Tick();
            SeatRelay.Tick();
            SyncSanitizer.Tick();
            HostSyncRepair.Tick();
            SyncRecovery.Tick();
            RoomNameFeature.Tick();
            RoomDiagnostics.Tick();
            HardBanApi.Instance.Pump();
            // 1.4.50：即使总开关关闭，也要能终止已经进入本机的扰民联网音；这里绝不执行封禁。
            try { NetworkSoundGuard.Tick(); }
            catch (System.Exception e) { Debug.LogWarning("[HardBan] 联网音超时 Tick 异常：" + e.Message); }
            try { SoundMuteGuard.Tick(); }
            catch (System.Exception e) { Debug.LogWarning("[HardBan] 一键静音 Tick 异常：" + e.Message); }
            try { JoinSpeedGuard.Tick(); }
            catch (System.Exception e) { Debug.LogWarning("[HardBan] 入房移速窗口 Tick 异常：" + e.Message); }

            if (!Sw.Master) return;   // 1.1.82：总开关是唯一总闸，关闭后所有检测/处罚链停止
            Core.Tick();
            PacketGuard.Tick();
            AntiBomb.Tick();
            FlowGuard.Tick();
            Armor.Tick();
            AnchorGuard.Tick();
            SpeedReport.Tick();
            SpeedBuffGuard.Tick();
            PillarGuard.Tick();
            PillarFieldGuard.Tick();
            Detect.WatchStun();
            RoleWatch.Tick();
            Rename.Watch();   // 1.1.40：改名监测
            Detect.WatchStructure();   // 1.1.41：房间结构巡检
            VictimGuard.Sweep();
            ItemScaleGuard.Tick();
            TeleportHold.Tick();
            WallCross.Tick();   // 1.1.50：穿墙探针（只记录）
        }

    }

    public sealed class UiHost : MonoBehaviour
    {
        static float _lastUiError = -60f;
        static readonly System.Action DrawPanel = Ui.Draw;
        static readonly System.Action DrawUpdate = UpdateCheck.Draw;
        static readonly System.Action DrawToasts = Toasts.Draw;

        // 每块独立恢复 IMGUI 状态；异常不能把缩放、颜色和禁用状态带给游戏。
        static void DrawSafe(System.Action draw)
        {
            var skin = GUI.skin;
            var matrix = GUI.matrix;
            var color = GUI.color;
            bool enabled = GUI.enabled;
            try { draw(); }
            catch (ExitGUIException) { throw; }
            catch (System.Exception e)
            {
                if (Time.unscaledTime - _lastUiError > 10f)
                {
                    _lastUiError = Time.unscaledTime;
                    Debug.LogWarning("[HardBan] 界面绘制异常：" + e);
                }
            }
            finally
            {
                if (GUI.skin != skin) GUI.skin = skin;
                GUI.matrix = matrix;
                GUI.color = color;
                GUI.enabled = enabled;
            }
        }

        void LateUpdate()
        {
            Ui.LateTick();
        }

        void OnDisable()
        {
            if (Sw.Open) Ui.Close();
            Ui.ReleaseCursorIfIdle(true);
        }

        void OnDestroy()
        {
            PanelInput.Destroy();
            PaperTheme.Release();
        }

        void OnGUI()
        {
            // 模态更新提示独占输入，避免点击穿透触发上传、踢出等操作。
            if (UpdateCheck.Visible) { DrawSafe(DrawUpdate); return; }
            if (Sw.Open) DrawSafe(DrawPanel);
            if (!Sw.Open && Toasts.Any) DrawSafe(DrawToasts);
        }
    }
}
