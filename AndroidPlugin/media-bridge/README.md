# AndroidPlugin / media-bridge

按 `implementation_plan.md` 第 2 节与第 5.1 节安排：
- **M1**：优先验证 **路径 A（Unity `VideoPlayer -> RenderTexture`）**，验证双眼画面、圆角屏幕、周边动态溢光采样与 MR 透视共存。
- **M2**：在此目录建立独立 Gradle Library（使用 Gradle Wrapper，Media3 各模块锁定同一稳定版本），实现：
  1. `ACTION_OPEN_DOCUMENT` 系统文件选择器与受控 `content://` 持久化读取；
  2. 路径 B（Media3 `ExoPlayer -> Android Surface -> XR Composition Layer`）对照实验与线程安全封装（单应用 Looper 调度）。
- 本机当前未安装 Android SDK / Gradle，待 M2 与 Android 工具链就绪后构建产出 `.aar`。
