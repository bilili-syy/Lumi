# PhotonDouyinXR

Unity 6000.3.30f1 空间视频播放器。用 Unity 打开 `UnityProject`，入口为 `Assets/Scenes/MinimalPlayer.unity`。在 Editor 中可直接播放随包样片。方向键上下切换视频，空格暂停，O 打开更多，R 回正，M 在模拟透视与上次虚拟环境之间切换。

左侧 **主页** 可浏览推荐、关注、本地、播放队列、最近看过、继续观看和分类。点 **快捷控制** 使用原有频道切换、上下条、静音和登录。**搜索** 支持当前队列筛选，Quest 个人版还可提交抖音视频搜索。**我的** 提供账号管理、作品、喜欢、收藏、关注、粉丝、观看历史和本机记录。点顶栏作者可浏览其作品。在线页面受登录、平台验证和内容权限限制。

打开列表后，右手摇杆上下翻页，B 返回。桌面使用上下方向键和 Esc。选择封面开始播放，搜索结果和作者作品可在页面右下方切换连续播放。气泡键切换弹幕。

从 **更多 → 弹幕设置** 调节字号、速度、密度并写入本机弹幕。按 `Y` 切换显示，按 `I` 打开设置。抖音视频支持读取平台时间轴弹幕，本机发送只写入当前设备。手柄在顶栏标题停留约 0.32 秒可展开阅读。

从 **更多 → 场景** 选择真实透视、暮光木屋、湖畔栈台、月照雪岭或火星。切换环境时继续播放，屏幕可移动、缩放和调整曲率。控制栏显示时，按住视频画面上滑切到下一条，下滑返回上一条。

- [R15 评论裁切滚动、亮度实时预览、账号隔离与交互体验优化](docs/quest3-round15.md)
- [R14 视觉清晰度、图标居中、全局对齐与火星 360° 接缝专项](docs/quest3-round14.md)
- [R13 发现页加固、Photon 视觉打磨与播放协同优化](docs/quest3-round13.md)
- [R12 主页、搜索、个人中心与作者主页](docs/quest3-round12.md)
- [R11 滑动接续、频道面板、弹幕和真机检查表](docs/quest3-round11.md)
- [R10 时间轴弹幕、标题悬停和 Quest 验证](docs/quest3-round10.md)
- [R9 Photon 播放器界面、对照记录与限制](docs/quest3-round9.md)
- [R8 环境选择、火星素材与滑动验证](docs/quest3-round8.md)
- [R7 预加载对照测试、交互截图与已知限制](docs/quest3-round7.md)
- [R6 历史版本记录](docs/quest3-round6.md)
- [构建环境](docs/environment-and-build.md)
- [依赖和授权](docs/dependencies-and-licenses.md)
- [上一轮设备记录](docs/quest3-round5-report.md)

## 版本维护

[应用内更新与 GitHub Releases 发布指南](docs/app-update.md) 覆盖多渠道清单生成、签名备份、权限与离线侧载。

`baseline-r5` 是本机接手时的源代码基线。`git log --oneline --decorate` 查看历史，`git diff baseline-r5..HEAD -- UnityProject/Assets/Scripts` 查看运行时变更。在新目录查看旧版可以执行 `git worktree add --detach ../video-r5 baseline-r5`。每个工作目录需独立同步 Android 插件并由 Unity 导入资源。

Git 保存 Unity 资源、`.meta`、工程设置、Android 权威源码和工具。`artifacts/`、Unity 缓存和抖音插件同步副本不入库。新检出的个人版工程需先同步插件。工程为本地仓库，分享前应核对第三方许可与个人版插件的分发限制。

## 改动入口

- `MinimalSceneBuilder.Discovery.cs` 生成浏览页面。`UI/PlayerQueuePanel.cs` 与 `PlayerQueuePanel.Layout.cs` 处理导航和卡片。`MinimalPlayerController.Discovery.cs` 管理历史和播放选择。`Sources/DouyinMediaSource.Discovery.cs` 调用个人版 Java 桥。
- `Core/VideoSwipeGesture.cs` 处理拖动方向、速度和切换阈值。`Core/VideoTransitionState.cs` 控制松手后的卡片运动和延迟加载提示。`UI/MinimalPlayerController.Bars.cs` 调整频道面板位置。
- 弹幕设置由 `MinimalSceneBuilder.Danmaku.cs` 生成，`Core/DanmakuTimeline.cs` 管理分段，`UI/SpatialDanmakuLayer.cs` 管理轨道渲染。
- 场景和 UI 通过 `UnityProject/Assets/Editor/MinimalSceneBuilder.cs` 生成。顶栏、左栏和列表在同目录的 `MinimalSceneBuilder.PlayerBars.cs`。`SpatialEnvironmentBuilder.Mars.cs` 生成火星环境。打包会重新生成场景，布局调整请写入生成器或运行时脚本。
- `UnityProject/Assets/Scripts/UI/MinimalPlayerController.cs` 负责交互和频道切换。`Core/PlaybackSession.cs` 管理请求和队列。`Rendering/SpatialScreenController.cs` 控制切播视觉与单屏位置。
- 抖音 Java 源码在 `AndroidPlugin/source-bridge/src/main/java/`。修改后从仓库根目录执行 `python tools/sync_personal_douyin_plugin.py enable`。

## 本地回归

关闭占用同一工程的 Unity Editor，在根目录运行。核心测试会切到 editor 配置，结束后按目标重新选择平台。切换平台会清理旧的 OpenXR Package Settings，`XRBuildTool` 将重新生成设置。

```powershell
python -B docs/qa/quest3_paging_check.py --switch
python tools/run_core_tests.py
python tools/switch_xr_profile.py quest
python tools/sync_personal_douyin_plugin.py enable
python tools/verify_java_bridge.py --proxy-test
python -B docs/qa/quest3_player_bars_check.py
python -B docs/qa/quest3_cabin_check.py
python -B docs/qa/quest3_environment_check.py
```

Java 校验需要 `javac`，可将 Unity AndroidPlayer 的 `OpenJDK/bin` 加到当前终端的 PATH。场景检查使用 Python 和 NumPy。安装 Unity CLI 后可用下列命令生成场景并运行带渲染的 Editor 测试。

```powershell
$editor = 'E:\Unity\Editors\6000.3.30f1\Editor\Unity.exe'
New-Item -ItemType Directory -Force artifacts/round11 | Out-Null
unity run UnityProject --editor-path $editor -- -executeMethod PhotonVR.Editor.MinimalSceneBuilder.BuildMinimalSceneCLI
unity test UnityProject --editor-path $editor --mode PlayMode --filter PlayerSmokeTests --output "$pwd/artifacts/round11/test.xml"
```

测试的 PNG 和 CSV 默认写到 `artifacts/round11/editor/`。Editor 测试使用本地视频、模拟透视和单目相机。Android 抖音登录、联网、双眼画面和头显帧率需另行验证。

## Quest 个人版打包

使用 `quest` 配置并同步个人版插件之后执行。APK 在 `artifacts/builds/quest-personal/`。该入口直接启动空间播放器。

```powershell
$p = Start-Process -FilePath $editor -ArgumentList @('-batchmode','-quit','-projectPath',"$pwd\UnityProject",'-executeMethod','PhotonVR.Editor.XRBuildTool.BuildQuestPersonalDouyinPureXrCLI','-logFile',"$pwd\artifacts\round10\build.log") -Wait -PassThru
if ($p.ExitCode -ne 0) { throw 'Quest build failed' }
python -B docs/qa/quest3_environment_check.py --build-log artifacts/round10/build.log
```

PICO 离线版请先执行 `python tools/sync_personal_douyin_plugin.py disable` 和 `python tools/switch_xr_profile.py pico`，再使用 `PhotonVR.Editor.XRBuildTool.BuildPicoCLI`。不要在同一个 Unity 工程中并发执行构建和切换配置。
