# AndroidPlugin / source-bridge（个人自用抖音协议桥接模块）

> **重要许可与用途声明**：本目录包含抽离自 [Amor5207/douyin-tv](https://github.com/Amor5207/douyin-tv)（v2.0.0，commit `8e3280bed0f8de22a4037727b35b9850d6704d90`）的纯 Java 协议核心文件（`ink.pengfei.douyin.{net,model,util}`），上游许可证为 **GPL-3.0**（详见 `LICENSE-GPL3-UPSTREAM.txt`）。
> - **仅供个人学习研究与个人头显（Quest 3 / PICO）自用**，严禁闭源商用或上架应用商店。
> - 默认干净构建不会自动包含此目录；需显式执行 `python tools/sync_personal_douyin_plugin.py enable` 启用，或执行 `disable` 一键移除还原无 GPL 依赖的离线版。

## 模块组成

1. `ink.pengfei.douyin.{net,model,util}`：抽离自 `douyin-tv` 的零第三方网络库纯 Java 抖音协议层（`DouyinApi`、`Abogus`、`TicketGuard`、`Dtrait`、`CookieStore`、`Sm3`、`Aweme`、`CommentItem` 等）。
2. `ink.pengfei.douyin.App`：极简无 UI 兼容垫片，消除对 Android TV Activity/UI 的依赖，上游协议文件保持原样易于升级。
3. `com.photonvr.douyin.LocalStreamProxy`：仅绑定 `127.0.0.1` 的进程内 HTTP 流代理，为 Unity `VideoPlayer`（Path A）自动补齐抖音防盗链 `Referer` / `User-Agent` / `Cookie`、透传 `Range` 实现秒开与拖动进度，并在多条 CDN 候选链间自动回退。
4. `com.photonvr.douyin.DouyinUnityBridge`：给 Unity C#（`DouyinMediaSource.cs`）调用的异步线程安全 JSON 门面，提供扫码登录、推荐流、关注流、评论、弹幕、点赞、收藏与观看历史上报。

## 启用与编译验证

```powershell
# 用本机 JDK 17 实测编译全部 17 个 Java 源文件
python tools/verify_java_bridge.py

# 启用个人自用抖音插件（同步 Java 源码到 UnityProject/Assets/Plugins/Android/）
python tools/sync_personal_douyin_plugin.py enable

# 关闭并还原为纯离线 GPL-free 构建
python tools/sync_personal_douyin_plugin.py disable
```
