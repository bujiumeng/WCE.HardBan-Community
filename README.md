# WCE.HardBan Community · 云端黑名单

《Worst Class Ever》的房主端反作弊与房间管理模组，基于原版 **1.4.53**。按 **Y** 打开管理面板。

> **原作者已停止维护。** 此仓库提供可独立编译的社区源码。欢迎 Fork 后自行维护和发布。请保留 [MIT 许可证](LICENSE) 与版权声明，并为你的分支标明维护者和发布渠道。

社区版默认在本地执行反作弊、管理名单和处理房间同步。举报、共享名单下载、版本通知、工坊更新与代理探测均未配置。需要接入自己的服务时，按[部署说明](deployment/README.md)配置后再编译。

## 从哪里开始

| 目的 | 入口 |
| --- | --- |
| 编译并核对游戏接口 | [Build.ps1](Build.ps1) 和 [项目文件](WceHardBan.csproj) |
| 阅读模组实现 | [src](src) 中的 80 个原有模块与新增的 [CommunityServices.cs](src/CommunityServices.cs) |
| 运行隔离测试 | [tests](tests) 与 [检查脚本](tests/CheckGameApi.ps1) |
| 接管线上服务 | [部署说明](deployment/README.md) 和 [配置示例](deployment/Services.example.cs) |
| 查看原版改动与社区版发布边界 | [历史改动](workshop/description.txt) 和 [社区版清单](workshop/community.json) |

## 编译

准备 Windows、PowerShell、.NET SDK 和本机安装的游戏。项目目标为 .NET Standard 2.1。原版兼容检查用的是游戏 1.3.0。仓库只包含模组源码，游戏程序集和第三方依赖从本机游戏目录读取。

在项目根目录运行下列命令，把路径换成本机的游戏目录。

```powershell
.\Build.ps1 -GameDir 'D:\SteamLibrary\steamapps\common\Worst Class Ever'
```

编译脚本从游戏的 Managed 目录复制 21 个依赖到当前工作副本的 refs 目录，生成 `build\WCE.HardBan.dll`。脚本不会启动游戏或上传任何文件。

- 如果 dotnet 不在 PATH 中，使用 `-DotNet '完整路径\dotnet.exe'`。
- 项目采用离线还原。若本机 SDK 没有 NETStandard.Library.Ref 2.1.0，可用 `-ReferencePack` 指向包含 `ref\netstandard2.1\netstandard.dll` 的本地 2.1.0 目录。
- 本次使用 .NET SDK 10.0.403 编译，测试使用 .NET SDK 8.0.427。可用 `-TestDotNet` 指定测试 SDK。

## 验证与安装

运行测试还需要 Python 3.10 或更新版本及 .NET SDK 8 或更新版本。可通过 `-Python` 指定解释器。

```powershell
.\Build.ps1 -GameDir 'D:\SteamLibrary\steamapps\common\Worst Class Ever' -Tests
python -B .\tests\package.py --source
python -B .\tests\package.py --workshop
```

- 测试用游戏自带的 Mono.Cecil 核对游戏接口和编译后的服务入口。隔离测试使用本地替身，不访问真实举报和通知通道。
- 若维护者已有与游戏版本对应的合法参考源码，可额外传入 `-GameSource '参考目录'`，执行源码和原生流程回归检查。该目录不随仓库分发。
- 源码包和本地安装包生成到 `deliverables`。安装包包含 DLL、mod.json 和 LICENSE，默认不加入强制更新标记。打包命令不会发布到 Steam。
- 测试前退出游戏，备份原模组以及 `Mods\Config\wce.hardban`。社区版沿用原版的模组 ID、程序集名和配置目录，**不要同时加载两个版本**。将本地安装包里的 WCE.HardBan 文件夹放入本机 Mods 目录，重启后按 Y 确认已加载。
- 新分支若需独立安装或发布，须一起检查模组 ID、保存路径、加载顺序与更新文件校验。用隔离配置测试，避免对原有玩家记录执行处罚。

## 功能索引

| 功能 | 关键源码 |
| --- | --- |
| 房主权限、主循环和开关 | Entry、HostGate、Core、Sw |
| 座位同步、位置补帧与松绑 | SyncObserverGuard、SeatRelay、SyncRecovery、SyncSanitizer、FlowGuard |
| 手持状态、音效与静音 | Detect、SoundPolicy、SoundMuteGuard、NetworkSoundGuard |
| 入房、收包与掉线诊断 | JoinBlock、JoinGuard、MessageIntegrity、PacketGuard、ReceiveWindow、RoomDiagnostics |
| 防透视假玩家、可见性与广播 | AiDecoy、AiCaptureGuard、NetCull、ProjectionView |
| 房间设置、结算与本地名单 | RoomPresets、RoomNameFeature、Core、ViolationBook、Whitelist |
| 面板与操作 | Panel、PanelInput、PanelModel、Ui、Theme、SchoolIcons |
| 共享、通知与版本检查 | CommunityServices、Shared、ProxyRoute、SteamId、UpdateNotice、UpdateCheck、ReleaseFiles |

## 接手维护

1. 游戏更新后先核对原生接口、挂载索引与座位状态，再用房主、老师、学生三个视角检查离座、趴下和近身救援。
2. 音效判断要覆盖最后一次使用、道具提前回收、对象换人和网络乱序。证据不足的事件不应直接触发处罚。
3. 测试共享名单时使用合成数据与独立测试通道。不要上传真实玩家名单、个人配置或账号凭据。
4. 审核自己的改动后，可运行 `python -B .\tests\package.py --refresh-manifest` 更新 [源码校验清单](SOURCE.sha256)。新增文件时请同步检查打包脚本的文件范围。
5. 本仓库分发的是移除原运营信息后的社区源码。部署配置不同，产物与旧工坊 DLL 的散列值也会不同。

## 许可

Copyright (c) 2026 bujiumeng. 本仓库中的模组代码、配套测试和文档按 [MIT](LICENSE) 发布。游戏本体、游戏素材、Steam 服务、外部程序集及其相关权利不随本项目授予。请使用自己有权使用的游戏和依赖。
