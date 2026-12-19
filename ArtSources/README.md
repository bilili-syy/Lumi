# 美术源文件

为控制仓库体积，Poly Haven 的原始 HDR / 材质（数百 MB）不随仓库提供，工程内已包含处理好的贴图（`UnityProject/Assets/Textures/Environments/`）。

如需重新生成，请把以下 CC0 文件下载到 `ArtSources/PolyHaven_CC0/` 后运行 `python tools/prepare_round5_cc0_assets.py`：

- https://polyhaven.com/a/bell_park_pier （4K HDR）
- https://polyhaven.com/a/lago_disola （4K HDR）
- https://polyhaven.com/a/qwantani_sunset （4K HDR）
- https://polyhaven.com/a/dark_wood （2K：diff / nor_gl / rough）

火星贴图：下载 NASA PIA26699 原图后运行 `python tools/prepare_mars.py PIA26699.jpg`。
