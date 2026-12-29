# 第三方组件与素材

| 组件 / 素材 | 位置 | 许可 |
| :--- | :--- | :--- |
| [Amor5207/douyin-tv](https://github.com/Amor5207/douyin-tv) v2.0.0（commit `8e3280b`）的 Java 协议层 `ink.pengfei.douyin.*` | `AndroidPlugin/source-bridge/src/main/java/ink/pengfei/` | GPL-3.0，原文见 `AndroidPlugin/source-bridge/LICENSE-GPL3-UPSTREAM.txt` |
| [Poly Haven](https://polyhaven.com/) HDRI 与材质：`bell_park_pier`、`lago_disola`、`qwantani_sunset`、`dark_wood` 等 | `UnityProject/Assets/Textures/Environments/` | CC0 |
| 火星全景 PIA26699 | `UnityProject/Assets/Textures/Environments/Mars_*.jpg` | NASA/JPL-Caltech/ASU/MSSS，按 [NASA 影像使用说明](https://www.nasa.gov/nasa-brand-center/images-and-media/) 使用；与 NASA 无隶属或背书关系 |
| TextMesh Pro 默认字体资源（LiberationSans SDF） | `UnityProject/Assets/TextMesh Pro/` | SIL Open Font License 1.1 |
| Unity Engine、URP、OpenXR、XR Interaction Toolkit 等 Unity 包 | 通过 Package Manager 获取，不随仓库分发 | Unity Companion License / Unity 条款 |
| Unity OpenXR Meta (`com.unity.xr.meta-openxr`) | 通过 Package Manager 获取 | Unity Companion License / Meta 条款 |
| 测试样片 `StreamingAssets/Samples/*.mp4` | 由 `tools/generate_samples.py` 用 FFmpeg 程序化生成 | 本项目，GPL-3.0 |
| 应用图标 `Assets/Branding/LumiIcon.png` 与播放器底板 `Top/Rail/Creator/Corner/Grab.png` | 本项目原创 | 本项目，GPL-3.0 |
| [Alibaba MNN](https://github.com/alibaba/MNN) 3.6.2 推理运行时 (`libMNN.so` / `libMNN_CL.so`) | `UnityProject/Assets/Plugins/Android/libs/arm64-v8a/` | Apache-2.0 |
| [ZipDepth](https://github.com/facebookresearch/ZipDepth) 实时单目深度模型 (`zipdepth_320x192.mnn`) | `UnityProject/Assets/StreamingAssets/Depth3D/` | MIT |
| Unity XR Hands 官方示例手部骨骼模型 (`LeftHand.fbx` / `RightHand.fbx`) | `UnityProject/Assets/Models/XR/Hands/` | Unity Package Distribution License v2.1，原文见同目录 `LICENSE.md` |

关于 GPL-3.0 与 Unity 运行时：源码以 GPL-3.0 发布。若你对外分发包含 `source-bridge` 的 APK，请自行评估 GPL-3.0 与 Unity / Meta 闭源运行时组合分发的兼容性。执行 `python tools/sync_personal_douyin_plugin.py disable` 可构建不含 GPL 代码的纯本地播放器。
