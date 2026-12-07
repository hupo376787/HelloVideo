# HelloVideo
A light weight video player.

## 版本发布

构建使用仓库 `global.json` 指定的 .NET 8 SDK；本地编译也需安装 .NET 8 SDK。工作流会检查实际 SDK 版本，并单独输出依赖还原日志。

提交源码与 `.github/workflows/build.yml` 后，推送 `V*` 或 `v*` 标签即可自动构建并发布到 GitHub Releases，例如：

```powershell
git tag V1.1
git push origin master V1.1
```

Windows x64、Linux x64、macOS Intel 和 Apple Silicon 四个平台全部构建成功后，流程创建对应版本的 Release，上传四个压缩包，并自动生成版本说明。Windows 提供 ZIP；Linux 和 macOS 提供保留执行权限的 tar.gz，macOS 包含 `.app`。

发布先创建草稿，全部上传完成后公开；失败后重跑会继续处理草稿，已公开的版本保持不变。手动从普通分支运行工作流只构建，不发布 Release。使用工作流内置的 `GITHUB_TOKEN`，无需额外配置令牌。
