# Lumi 应用内更新

客户端从 [bilili-syy/Lumi 最新正式版清单](https://github.com/bilili-syy/Lumi/releases/latest/download/releases.json) 检查更新。清单和 APK 公开可读，无需 GitHub API 或访问令牌。`TARGET_PICO` 决定 `pico` 或 `quest`，`ENABLE_PERSONAL_DOUYIN` 决定 `personal` 或 `stable`。客户端只读取 `releases` 中与自身对应的键，例如 `quest:personal`。同平台两种渠道共用包名，发布前请核对渠道及第三方分发许可。

## 发布者操作

1. 用现有签名流程准备正式 APK 和同目录的 `build-manifest.json`。保持包名 `com.photonvr.player.quest` 或 `com.photonvr.player.pico`，递增 Android `versionCode`。同一渠道禁止重复或降低版本号。更新界面来自 `MinimalSceneBuilder`，正式构建应使用重新生成的入口场景。
2. 用 Android SDK 的 `apksigner verify --verbose --print-certs <apk>` 独立核验签名。发布证书 SHA-256 必须为 `a118930b4bc293bfe22a8edfb899a0c188850fe166a15ffc3e3418a14cc30c00`。离线加密备份原 keystore、别名和恢复凭据，分开保管密码，验证备份可恢复。禁止提交或上传私钥、密码和令牌。丢失原签名密钥会影响原地升级。
3. 从当前最新正式版下载 `releases.json` 保存为 `previous.json`。首次发布省略 `--existing`。准备 UTF-8 更新说明，运行以下离线命令。示例路径按实际构建产物替换。

```sh
python tools/publish_release.py --repo bilili-syy/Lumi --tag v1.3.0 --apk artifacts/builds/quest-personal/PhotonVR-quest-personal-1.3.0.apk --manifest artifacts/builds/quest-personal/build-manifest.json --notes-file notes.txt --existing previous.json --min-supported 3 --out releases.json
```

4. 可多次传入 `--apk`，每个 APK 自动查找同目录构建清单。显式指定多个 `--manifest` 时与 APK 顺序一一对应。也可只传带 `apk` 文件名的清单。`MetaQuest` 统一写为 `quest`。无构建清单时，脚本从 APK 的 AndroidManifest 读取包名和版本号，按构建文件名识别个人版，非标准文件名用 `--channel personal` 明确指定。脚本计算大小和 SHA-256，检查构建清单及同渠道版本递增，保留其他渠道的原标签链接。脚本写入预期证书指纹，实际包的签名必须通过第 2 步确认。非 ZIP 测试样本只能验证清单逻辑，出现此警告时禁止发布。
5. 审核输出的 `schema = 1`、平台、渠道、包名、版本、大小、摘要、最低版本和 `force`。清单不超过 256 KiB。APK 链接应类似 `https://github.com/bilili-syy/Lumi/releases/download/v1.3.0/PhotonVR-quest-personal-1.3.0.apk`。旧渠道仍依赖历史标签的资产，勿删除或覆盖。
6. 由有发布权限的维护者确认标签对应的提交，手动执行脚本打印的 `gh release create` 示例，或在 GitHub Releases 页面上传本次所有 APK 和名为 `releases.json` 的清单。使用正式 Release，设为 Latest。脚本仅生成文件、打印命令，不上传、不推送。发布后使用未登录浏览器核验最新清单直链及每个下载地址，重新比对 SHA-256，再在测试头显验证同签名升级。

## 客户端行为

- 视频稳定播放约 8 秒后检查，正常间隔 24 小时，连续失败依次退避 1、6、24 小时。自动检查失败静默处理。可选更新只提示一次，使用「更多 → 高级 → 检查更新」查看详情。手动检查绕过节流和跳过记录。
- `--min-supported 3` 对当前版本号小于 3 的兼容设备强制升级。`--force` 对所有低于本次版本的兼容设备生效。强制更新优先于跳过与灰度设置，返回键和外部点击无法关闭。发布前先验证可选更新及网络可达性。恢复常规策略时发布更高版本并取消强制标记。
- 可选更新可忽略当前版本。关闭弹窗后下载继续，点「取消下载」保留 `.part` 文件。下次使用 Range 续传，服务器返回 200 时从头下载。仅允许 HTTPS，最多五次受控资产跳转。安装前核验完整大小、SHA-256、包名、版本及签名。设备需额外预留 128 MiB。
- 首次安装请在系统设置允许本应用安装未知应用，返回后继续，最终由系统确认。取消系统确认可再次点「立即安装」。安装前保存已启用的断点续播记录与本机设置。启动清理仅处理本更新器命名的低于已安装版本的文件及超过七天的临时文件。

## GitHub 不可达时

用可联网的可信电脑从正式版获取对应平台和渠道的 APK，通过 USB 传输。Windows 可用 `Get-FileHash <apk> -Algorithm SHA256` 对照清单并核验签名。启用头显开发者模式、确认 USB 调试授权后运行 `adb devices` 和 `adb install -r <apk>`，也可通过受信任的侧载工具原地安装。同包名、同签名、更高版本才能安全升级。不要卸载旧应用或清除数据来解决签名冲突。升级后检查版本、登录状态与播放记录。
