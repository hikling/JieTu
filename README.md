# JieTu

轻量、克制、原生编译的 Windows 桌面效率工具 —— 专注 **截图 / OCR、剪贴板、翻译、录屏录音** 四项高频能力，零广告、无臃肿插件、免管理员权限一键安装。

> **下载最新版本**：前往 [Releases](https://github.com/hikling/JieTu/releases/latest) 直接下载单文件安装程序 `JieTu-1.3.0-windows-x64-setup.exe`（安装后支持在「设置 › 关于」一键自动检查与静默升级）。

---

## 核心特性

- **截图 / OCR 识字**
  - 区域框选、窗口智能框选（支持在「设置 › 截图」自由关闭自动框出窗口，纯手动拖框）
  - 截图标注（箭头、框选、文字、马赛克、序号）、长截图、桌面钉图（Pin）与离线文字识别（OCR）
  - 支持「不显示缩略图」与「关闭动态效果」，截完即存无飞入干扰动画
- **剪贴板历史**
  - 文本、图片与富文本历史记录，支持即时模糊搜索、快捷键粘贴、钉选置顶与粘贴队列
  - 后台图片 OCR 自动节流，截图或录屏期间自动暂停让路，低内存占用
- **划词 & 截图翻译（纯 AI 语种识别 + 原位盖图）**
  - 启用 AI 服务时彻底跳过本地弱规则猜语种，单次流式请求由 AI 精准识别任意国家语言并自动决定双向方向
  - 截图翻译默认支持**纯 AI 识图并原位盖回原图**（兼容 OpenAI / Azure / Anthropic 视觉模型），无需安装 Windows OCR 语言包，将译文精准覆盖回原文位置，支持原文/译文一键对照与贴图保存
  - 支持划词翻译、复制即译、浮窗**增量翻译**与 AI **附加请求参数**，密钥安全存储在 Windows 凭据管理器中
- **录屏 / 录音**
  - 区域与全屏录屏、系统音频 / 麦克风录制、顶部录制胶囊控制与快速剪辑压缩
- **曜石石墨快捷控制台、零卡顿设置与一键自动更新**
  - 实底曜石石墨「JieTu 快捷控制台」（2×2 核心 Bento 卡片 + 快捷工具区 + 实时状态底栏）与 0ms 瞬切全缓存设置中心
  - 浅色（亮银冷灰 + 纯白卡面 + 曜石黑强调）与深色（深空曜石 + 抬升石墨 + 亮银强调）双主题自适应，配备亮银取景框应用图标与自适应单色托盘图标
  - 内置 GitHub Releases 自动更新：自动检测新版本，支持应用内一键流式下载、校验并静默覆盖重启

---

## 系统要求与安装

- **系统**：Windows 10 2004（Build 19041）及以上 / Windows 11（64 位 x64）
- **安装**：下载 [JieTu-1.3.0-windows-x64-setup.exe](https://github.com/hikling/JieTu/releases/latest/download/JieTu-1.3.0-windows-x64-setup.exe) 双击即可安装，默认安装至用户目录，无需管理员权限，支持开机自启、桌面快捷方式、应用内一键更新与干净卸载。
- **技术栈**：.NET 10 Native AOT + Windows App SDK（WinUI 3）+ Win2D + Inno Setup 7（自包含运行时，无需预装 .NET 运行时）。

---

## 从源码构建

需要 Windows 10/11、[.NET 10 SDK](https://dotnet.microsoft.com/)（x64）与 [Inno Setup 7](https://jrsoftware.org/isinfo.php)：

```powershell
# 运行单元测试
dotnet test windows/KittyTools.Tests/KittyTools.Tests.csproj -c Release

# 发布 Native AOT (win-x64)
dotnet publish windows/KittyTools/KittyTools.csproj -c Release -r win-x64 -p:Platform=x64 -p:PlatformTarget=x64 -o dist/JieTu

# 打包单文件 .exe 安装程序
ISCC /DAppVersion=1.3.0 /DArch=x64 /DSourceDir="dist\JieTu" /O"artifacts" windows\installer\JieTu.iss
```

---

## 开源许可

本项目基于 [MIT License](LICENSE) 开源（底层 Windows 实现衍生自 MIT 开源项目并独立精简与重构）。
