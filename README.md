<p align="center">
  <img src="UnityProject/Assets/Branding/LumiIcon.png" width="128" alt="流光 Lumi">
</p>

<h1 align="center">流光 Lumi</h1>

<p align="center">
  在 Meta Quest 3 里躺着刷短视频 —— 一个为头显重新设计的空间短视频播放器
</p>

<p align="center">
  <a href="https://www.bilibili.com/video/BV1CEUiz2E7b/"><b>▶ B 站实机演示</b></a>
  ·
  <a href="#安装">安装</a>
  ·
  <a href="#从源码构建">从源码构建</a>
  ·
  <a href="#免责声明">免责声明</a>
</p>

<p align="center">
  <img alt="Platform" src="https://img.shields.io/badge/platform-Quest%203%20%7C%203S-1f1f1f">
  <img alt="Unity" src="https://img.shields.io/badge/Unity-6000.3%20LTS-1f1f1f">
  <img alt="License" src="https://img.shields.io/badge/license-GPL--3.0-1f1f1f">
  <a href="https://github.com/bilili-syy/Lumi/actions/workflows/build-quest.yml"><img alt="Build" src="https://github.com/bilili-syy/Lumi/actions/workflows/build-quest.yml/badge.svg"></a>
</p>

---

> **个人学习项目，非抖音官方客户端**，与抖音 / 字节跳动及 Meta 均无任何关联。请先阅读文末的[免责声明](#免责声明)。

## 演示

📺 **[B 站：在 Quest 3 里刷抖音是什么体验？（BV1CEUiz2E7b）](https://www.bilibili.com/video/BV1CEUiz2E7b/)**

## 它能做什么

**像手机一样刷，但屏幕悬浮在你面前**

- 竖屏 / 横屏 / 方形视频自适应，屏幕可抓取移动、缩放、调整曲率，位置会被记住
- 手柄在画面上 **上滑 / 下滑** 切换视频，松手带惯性过渡；预加载下一条，首页两条即播
- 推荐、关注、搜索、作者主页、我的（作品 / 喜欢 / 收藏 / 观看历史）
- 点赞、评论（可拖动的评论面板，默认贴在视频右侧）、时间轴弹幕（字号 / 速度 / 密度可调）
- 亮度实时调节，播放进度与队列自动续播

**透视环境光、全景立体与画质刷新率（v1.2.0 新增）**

- **透视环境光与暗度调节**：点击太阳按钮可独立调节「视频亮度」「环境光亮度（0%–150%）」「透视环境暗度（0%–85%）」；透视模式下支持实时动态漫反射环境光与房间背景压暗，且不遮暗视频画面本体
- **两步点击防误触 & 零黑闪**：状态栏隐藏时，第 1 次点击画面唤醒状态栏，第 2 次点击暂停/继续播放并弹出中央播放徽标；修复 URP RenderGraph XR 渲染通道拆分问题，彻底消除暂停黑闪与透视切场景丢画面
- **180° / 360° 全景 & 3D 立体视频**：新增「投影与立体」设置（自动识别 MP4 V2 / GSpherical 元数据与文件名标签，支持 Mono / 左右 SBS / 上下 TB / 交换左右眼 / 180° 后方透视 / 拖动与摇杆旋转视角 / 左摇杆按下回正），并在本地页支持导入头显本地视频文件（MP4 / MKV / WebM / MOV）
- **清晰度与智能刷新率**：新增眼缓冲倍率（1.0× / 1.15× / 1.25×，支持真机持久化保持）、在线 4K 优先 / 1080p 省流切换、以及 72 / 80 / 90 / 120 Hz 按片源帧率自动匹配与 OpenXR 性能档位调度

**直播模块（v1.1.0 新增）**

- **直播发现与快捷入口**：发现页新增「直播」主标签（推荐直播 / 关注直播 / 搜索直播），顶部快捷控制栏新增「直播」入口，支持右上角 `×` 按钮或手柄 **B 键**随时关闭返回短视频
- **直播搜索与直达**：支持关键词搜索直播间，也支持直接输入**直播间号**或**直播链接**直达开播房间
- **高清晰度原生 HLS 渲染**：Android 原生 `MediaPlayer` + `SurfaceTexture` → 零分配 PBO 直传纹理，配合 Trilinear Mipmap 与 FidelityFX CAS 锐化，最高支持 2K / 4K 直播画质
- **清晰度切换与房间信息**：顶栏内置直播清晰度胶囊 Tab 栏，一键无缝切换画质；支持 WebP 封面解码与真实在线人数显示
- **实时互动与切播体验**：支持实时直播弹幕与右侧停靠直播聊天抽屉；跟手上下滑动切播，自带方向加载过渡动画

**为头显做的观感**

- **视频边缘羽化**：基于 alpha 的柔和边缘，屏幕像“浮”在空间里而不是一块硬边的板子
- **环境光**：实时采样画面边缘颜色，在屏幕外侧投出柔和的光晕（可在「边缘：清晰」中关闭）
- **磨砂玻璃 UI**：URP 自定义 Render Feature 实现的中性灰毛玻璃面板

**场景**

| 场景 | 说明 |
| :--- | :--- |
| 真实透视（MR） | 直接在你的房间里看 |
| 湖畔栈台 | 4K HDR 天空盒，黄昏湖面 |
| 家庭影院 | 视频自动吸附到墙上的电视，锁定位置与大小 |
| 火星 | 杰泽罗陨石坑 360° 全景 |

**登录**

头显里打字很痛苦，所以登录放在手机上完成：头显会在局域网内起一个登录页（默认端口 `8899`），用同一 Wi-Fi 下的手机 / 电脑浏览器打开，支持**短信验证码**或**扫码登录**，二次验证也在手机上输入。登录凭据只保存在头显本地。

不登录也可以用本地视频模式播放头显里的视频文件。

## 支持设备

| 设备 | 状态 |
| :--- | :--- |
| Meta Quest 3 / 3S | ✅ 主要开发与实测设备 |
| Meta Quest 2 / Pro | 理论可用，未实测 |
| PICO 4 / 4 Ultra | ⚠️ 工程里保留了 PICO 构建配置，但目前 PICO 版不含在线视频功能、也未实测，**Quest 的 APK 不能直接装到 PICO 上** |

## 安装

1. 打开头显的 **开发者模式**（Meta Horizon 手机 App → 设备 → 开发者模式）
2. 从 [Releases](https://github.com/bilili-syy/Lumi/releases) 下载最新的 `Lumi-x.y.z.apk`（由 GitHub Actions 自动构建）
3. 用数据线或无线 adb 安装：

   ```bash
   adb install -r Lumi-1.2.0.apk
   ```

   也可以用 SideQuest 拖进去安装。
4. 在头显「应用库 → 未知来源」中找到 **流光 Lumi** 打开

### 操作

| 操作 | 手柄 |
| :--- | :--- |
| 切换视频 | 扳机按住画面上滑 / 下滑 |
| 移动 / 缩放屏幕 | 握把抓住屏幕拖动；抓右下角缩放 |
| 翻页 | 右摇杆上下 |
| 返回 | B 键 |
| 拖动评论面板 | 扳机按住底部横条，或握把按住面板任意处 |

## 从源码构建

### 环境

- **Unity 6000.3.30f1**（Unity 6.3 LTS），需安装 Android Build Support（含 OpenJDK、SDK & NDK）
- Python 3.10+（工具脚本；场景检查需要 `numpy`、`Pillow`）
- adb（Android Platform Tools）

主要 Unity 包：URP 17.3、OpenXR 1.18、XR Interaction Toolkit 3.0、XR Hands、Input System、AR Foundation、Unity OpenXR Meta 2.7。

### 步骤

```powershell
git clone https://github.com/bilili-syy/Lumi.git
cd Lumi

# 1. 切到 Quest 的包清单（editor / quest / pico 三套清单相互隔离，避免厂商 SDK 冲突）
python tools/switch_xr_profile.py quest

# 2. 启用在线视频模块（把 AndroidPlugin/source-bridge 的 Java 源码同步进 Unity 工程）
python tools/sync_personal_douyin_plugin.py enable
#    不想要在线功能：python tools/sync_personal_douyin_plugin.py disable  → 纯本地播放器

# 3. 用 Unity 打开 UnityProject，菜单：
#    Tools > PhotonVR > 1. Create/Update Minimal Player Scene
#    然后打包；或者用命令行：
$UNITY = "<Unity 安装目录>\Editor\Unity.exe"
& $UNITY -batchmode -quit -projectPath "$pwd\UnityProject" `
  -executeMethod PhotonVR.Editor.XRBuildTool.BuildQuestPersonalDouyinPureXrCLI `
  -logFile "$pwd\artifacts\build.log"
```

产物在 `artifacts/builds/quest-personal/`。

> 场景和 UI 都由 Editor 生成器（`Assets/Editor/MinimalSceneBuilder*.cs`）代码生成，打包时会重新生成场景。**改布局请改生成器，不要手改 `.unity` 文件**，否则下次打包会被覆盖。

### 在 Editor 里调试

直接打开 `Assets/Scenes/MinimalPlayer.unity` 点 Play，会播放随包的测试样片（由 `tools/generate_samples.py` 用 FFmpeg 生成）：

| 键 | 功能 |
| :--- | :--- |
| ↑ / ↓ | 切换视频 |
| 空格 | 暂停 |
| O | 更多 |
| R | 回正屏幕 |
| M | 透视 / 虚拟场景切换 |
| Y / I | 弹幕显示 / 弹幕设置 |

### GitHub Actions 自动构建

`.github/workflows/build-quest.yml` 使用 [GameCI](https://game.ci/) 在 GitHub 云端（Ubuntu）构建 Quest APK：

- 推送 `v*` 标签（如 `git tag v1.0.1 && git push origin v1.0.1`）→ 构建并发布到 Releases
- 也可在 Actions 页面手动运行，APK 作为构建产物下载

Fork 后需要在仓库 **Settings → Secrets and variables → Actions** 中添加 `UNITY_LICENSE`（`.ulf` 文件内容）、`UNITY_EMAIL`、`UNITY_PASSWORD`，获取方法见 [GameCI 文档](https://game.ci/docs/github/activation)。

### 测试

```powershell
python tools/run_core_tests.py          # 纯 C# 核心逻辑（状态机、手势、弹幕时间轴等）
python tools/verify_java_bridge.py      # 编译校验 Java 桥（需要 javac，可用 Unity 自带的 OpenJDK）
```

## 项目结构

```
UnityProject/
  Assets/
    Editor/            场景 / UI / 环境生成器，XR 构建工具
    Scripts/
      Core/            与引擎无关的纯逻辑：播放会话、手势、弹幕时间轴、登录状态机……
      Playback/        VideoPlayer 播放后端
      Rendering/       曲面屏网格、边缘羽化、环境光采样、毛玻璃 Render Feature、场景切换
      Sources/         媒体源（本地样片 / 在线视频桥接）
      UI/              播放器、浏览页、评论、弹幕、队列
    Shaders/           羽化、玻璃、环境光等 URP Shader
AndroidPlugin/
  source-bridge/       在线视频 Java 模块（登录、推荐流、评论、本地流代理）
  media-bridge/        本地文件选择
tools/                 构建、切换 XR 配置、样片生成、校验脚本
ArtSources/            场景美术素材的来源说明（Poly Haven CC0）
```

### 几个值得一看的实现

- **视频链路**：Unity `VideoPlayer` → 头显本地 `127.0.0.1` HTTP 流代理（`LocalStreamProxy`），代理负责补齐请求头、透传 `Range` 实现秒开与拖动进度、多 CDN 候选自动回退，并预取开头一段（`StreamPrefix`）减少首帧等待
- **直播链路**：本地 HLS 流代理（`LiveStreamProxy`）→ 原生 `AndroidLivePlayer`（`SurfaceTexture` + 零分配 PBO 纹理上传 + Trilinear Mipmap）→ `SpatialVideoScreen.shader` FidelityFX CAS 锐化，支持多档清晰度即时切换与 WebSocket 实时弹幕/聊天拉取（`DouyinLiveBridge`）
- **边缘羽化**：`Rendering/PhotonFeatherState.cs` + 对应 Shader，按屏幕物理尺寸换算羽化宽度，缩放屏幕时边缘不变形
- **环境光**：`Rendering/AmbientLightSampler.cs` 低频采样视频边缘颜色，平滑后驱动屏幕外圈的光晕
- **曲面屏**：`Rendering/SpatialCurvedMeshGenerator.cs` 按曲率实时生成网格，UV 与抓取命中同步

## 路线图

- [x] 支持眼缓冲倍率、4K 优先、72/80/90/120 Hz 智能刷新率及 OpenXR 合成层实验模式
- [x] 支持 180° / 360° 全景与 SBS / TB 立体视频播放
- [ ] PICO 版补齐在线功能并实测
- [ ] 更多场景
- [ ] 加载速度继续优化

欢迎提 Issue 和 PR。

## 免责声明

- 本项目是**个人学习与技术研究项目**，**不是抖音官方客户端**，与北京抖音信息服务有限公司、字节跳动及 Meta 无任何关联，也未获得其授权。
- 在线视频功能通过非官方接口实现，可能随时失效，也可能违反相关平台的用户协议、导致账号被风控或封禁，**风险由使用者自行承担**。
- 视频、评论等内容的版权归原作者及平台所有。本项目不存储、不分发任何平台内容，仅在用户本机播放。
- 请勿将本项目用于任何商业用途，或上架任何应用商店。
- 登录凭据仅保存在头显本地，项目不包含任何远程服务器。

## 许可证

本项目以 **[GPL-3.0](LICENSE)** 发布。

`AndroidPlugin/source-bridge` 中的在线视频协议代码（`ink.pengfei.douyin.*`）来自 [Amor5207/douyin-tv](https://github.com/Amor5207/douyin-tv)（GPL-3.0），因此整个项目沿用 GPL-3.0。第三方素材与字体的许可见 [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)。

## 致谢

- [Amor5207/douyin-tv](https://github.com/Amor5207/douyin-tv) —— 纯 Java 协议层
- [Poly Haven](https://polyhaven.com/) —— HDR 天空与材质（CC0）
- NASA / JPL-Caltech / ASU / MSSS —— 火星杰泽罗陨石坑全景（PIA26699）
