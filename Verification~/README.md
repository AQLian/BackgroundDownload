# BackgroundDownload 最小验证工程

下载或克隆整个修复分支，保留目录结构。用 Unity Hub 打开本目录（Verification~），建议用 Unity 2021.3.45f1。Packages/manifest.json 从 Packages 目录向上两级引用仓库根包。不要单独复制本工程。目录尾部的 ~ 让 Unity 在导入包时跳过测试工程。

1. 双击 Assets/Smoke.unity 并按 Play。自动下载 [W3C 测试 PDF](https://www.w3.org/WAI/ER/tests/xhtml/testfiles/resources/pdf/dummy.pdf)。EDITOR 只通过 UnityWebRequest 验证网络和内容，插件没有 Editor 实现。
2. 在 Build Settings 切换 Android 或 iOS，确认 Smoke 是唯一启用场景。设置有效的应用标识符。Android 安装 Unity Android Build Support、SDK、NDK 和 JDK，插件 Gradle 脚本还指定 Android SDK Platform 28。iOS 需在 Mac 上配置 Xcode 签名。Build And Run 到联网真机。
3. 首次安装启动后无需点击。预期 DEVICE / BackgroundDownload / NEW，随后 PASS / 13264 bytes / SHA-256 OK。Console 或设备日志包含完整路径。目标是 Application.persistentDataPath/native-smoke.pdf。若 FAIL，查看错误与日志，检查网络和写入权限。
4. 点击 Run again (same path)。保留原文件重新请求，预期再次 PASS。若系统不支持替换，预期 FAIL，检查旧文件仍完好。相同内容的哈希不能单独证明发生了替换。

SHA-256 预期值为 3df79d34abbca99308e79cb94461c1893582604d68329a41fd4bec1885e6adb4。若 W3C 改动文件，校验会失败。手机端还要求原生状态 Done 且没有残留 .part。90 秒超时会结束本次检查并释放任务。若启动时找到同路径任务，显示 RESTORED。小文件不保证能触发进程恢复，不能覆盖所有竞态、大文件或长时间后台测试。

Android 工程导出时仅给测试工程合并接收器的 exported=false 声明，满足 Android 12 的显式声明要求。未更改插件 Gradle 配置。此工程尚未经过 Unity 编译和真机验证。
