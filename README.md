# 韩漫下载助手 (Wnacg Downloader)

自己写的一个 Windows 桌面端下载工具，基于 .NET 8、WPF 和 WebView2，用来浏览、收藏和下载绅士漫画 (wnacg) 上的韩漫资源。

## 主要功能

- 分类浏览：首页提供韩漫及子分类切换，支持数字页码跳转与当前页名称过滤。
- 全局搜索：支持按关键词在全站检索，自动整理韩漫的合集与单话结果。
- 详情与下载队列：点击海报查看章节列表，支持勾选单话或整部加入下载队列，按顺序通过内置浏览器下载压缩包。
- 多目录配置：可在设置里或漫画详情页直接新建下载配置，给不同漫画分别指定保存路径。
- 本地收藏：支持收藏管理、阅读状态标记（在看 / 想看 / 看过 / 搁置 / 抛弃）以及链接导入和 JSON 备份恢复。
- 防风控开关：默认开启请求间隔、本地分页缓存与每小时下载限额保护；需要更快速度时可在设置中按需关闭总开关或单项开关。
- 外观与网络：支持浅色 / 深色主题切换、备用镜像切换和系统 / 自定义代理设置。

## 安装与使用

1. 前往 [Releases](https://github.com/Lskar/Wnacg-Downloader/releases) 下载最新的安装包 `Wnacg-Downloader-Setup-1.0.1.exe`（安装包界面为简体中文，已内置 .NET 8 运行时，安装后即可直接使用）。
2. 双击安装运行（安装包已内置 .NET 8 运行时，系统需要 Windows 10 / 11 x64 及 WebView2 运行环境）。
3. 进入设置填写网站账号密码（本地通过 Windows DPAPI 加密保存），点击登录会弹出内置浏览器窗口，手动完成滑块验证即可保持登录状态。

## 本地编译与打包

需要 .NET 8 SDK 和 Inno Setup 6：

```powershell
# 运行单元测试
dotnet run --project desktop/WnacgMangaApp.Tests/WnacgMangaApp.Tests.csproj

# 编译 Release
dotnet build desktop/WnacgMangaApp.csproj -c Release

# 生成安装包 (输出到 release/ 目录)
powershell -ExecutionPolicy Bypass -File scripts/build-installer.ps1
```

## 说明

本项目仅供个人学习与本地管理使用，请合理控制访问频率，遵守目标网站相关规定。
