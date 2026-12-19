# 0.10.0（1.0.0 Preview 1.1）构建 17 安装包下载

[主镜像下载 APK](https://gh-proxy.com/https://github.com/DGHH-Skywalker/GRBL_Tool_mobile/releases/download/v0.10.0-preview1.1-b17/GRBL-Tool-Mobile-0.10.0-b17.apk) · [备用镜像](https://ghfast.top/https://github.com/DGHH-Skywalker/GRBL_Tool_mobile/releases/download/v0.10.0-preview1.1-b17/GRBL-Tool-Mobile-0.10.0-b17.apk)

适用于 Android 10 及以上、ARM64 或 x86_64。使用相同签名的 0.8.x、0.9.x 和 0.10.0 构建 15、16 可覆盖安装。从 0.7.x 升级前，请先导出要保留的任务，再卸载旧版。文件大小 82,203,233 字节，约 78.4 MiB。

```text
SHA256 25ff6e102e0f5f191c436ac908f2f3acfcec56efbde91f408ecb961ea003d1c0
```

## 仓库中的最新安装包

[dist/GRBL-Tool-Mobile.apk](../dist/GRBL-Tool-Mobile.apk) 随主分支通过验证的构建更新。在仓库根目录运行 `(cd dist && sha256sum -c SHA256SUMS.txt)` 核对当前文件。[build.json](../dist/build.json) 记录该 APK 的版本号、构建号、源码提交和 Actions 运行 ID。历史预览版使用对应版本的下载链接。

维护者可在构建产物保留期内手动运行 “Update dist and optionally publish a preview”，填写主分支构建运行 ID。留空更新说明时只更新 dist，填写说明时同时发布预览版。工作流会核对主分支测试结果、源码和原始 APK。

[演示流程](DEMO.md) · [设计实现](SKETCH_UI.md) · [验证记录](VALIDATION.md)
