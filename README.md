# 滴答（Dida）

电脑端（Windows / WPF）+ 手机端（Android）双端日程软件：待办、便签、闹钟、课表一处管理，两端自动同步。提醒在设备本地排程，断网也会准时响。

## 界面预览

### 手机端

手机端五个页面（纸感主题、底部导航固定）：

| 课表 | 学业 | 专注 |
| :---: | :---: | :---: |
| ![课表](docs/design/shots/readme/preview-schedule.png) | ![学业](docs/design/shots/readme/preview-study.png) | ![专注](docs/design/shots/readme/preview-focus.png) |

| 第二课堂（活动） | 第二课堂（个人） | 设置 |
| :---: | :---: | :---: |
| ![第二课堂（活动）](docs/design/shots/readme/preview-second.png) | ![第二课堂（个人）](docs/design/shots/readme/preview-second-personal.png) | ![设置](docs/design/shots/readme/preview-settings.png) |

> 课表支持固定色块 + 上下滑动，教室与教师完整显示；底栏可在五个页面间切换。

### 电脑端

电脑端（Windows / WPF）界面：课表、日 / 周 / 月 / 年视图、专注、已完成与设置。

| 课表（周视图） | 日视图 |
| :---: | :---: |
| ![课表](docs/design/shots/readme/pc-schedule.png) | ![日视图](docs/design/shots/readme/pc-day.png) |

| 周视图 | 月视图 |
| :---: | :---: |
| ![周视图](docs/design/shots/readme/pc-week.png) | ![月视图](docs/design/shots/readme/pc-month.png) |

| 年视图 | 专注 |
| :---: | :---: |
| ![年视图](docs/design/shots/readme/pc-year.png) | ![专注](docs/design/shots/readme/pc-focus.png) |

| 已完成 | 设置 |
| :---: | :---: |
| ![已完成](docs/design/shots/readme/pc-done.png) | ![设置](docs/design/shots/readme/pc-settings.png) |

> 课表支持教务导入与一键同步；日 / 周 / 月 / 年四种视图随时切换；专注内置倒计时、秒表与闹钟；已完成可回看历史；设置里可配同步服务器与全局快捷键。

## 快速上手

### 1. 下载安装

到 [Releases](https://github.com/Yaki-Blake/dida/releases) 下载最新版：

| 文件 | 装在哪 | 说明 |
| --- | --- | --- |
| `dida.msi` | Windows | **推荐**。双击安装（约 62 MB，自带 .NET 运行时，什么环境都能跑），装完在系统托盘运行 |
| `dida-0.4.9.zip` | Windows | **精简版（仅 2 MB）**。功能与 MSI 完全一样，但是打包时不带 .NET ——运行的话**要求电脑已装 .NET 10  + ASP.NET Core **（没装的话可以去 [dotnet.microsoft.com](https://dotnet.microsoft.com/download/dotnet/10.0) 下载安装，懒得折腾的可以直接下msi）。解压后双击 `dida.exe` 直接用，不写注册表，删掉目录即卸载 |
| `dida.apk` | Android | 直接安装 |
| `dida-uninstall.cmd` | Windows | 卸载后清理残留注册信息，右键「以管理员身份运行」；加 `-CheckOnly` 参数只查看不动 |

### 2. 打通同步

### **电脑端**：打开滴答 → 设置 → 同步服务器。默认已填好公共服务器地址，**自己起一个用户名和密码**点登录即可——首次登录会自动注册这个账号，之后两端都用同一组。

2. **手机端**：打开滴答 → 设置 → 填同一个服务器地址、同一组用户名密码 → 确认。
3. **手机端**主界面点「同步」。之后日常改动两端点同步即可合流。

## 各端功能一览

| 功能 | 电脑端 | 手机端 |
| --- | --- | --- |
| 待办 / 提醒 | ✔（日视图、月/年视图、专注） | ✔（提醒与全屏闹钟） |
| 便签 | ✔ | ✔（可查看、编辑，双向同步） |
| 闹钟 | ✔ | ✔（手机上停用/删除闹钟，电脑端列表跟着刷新） |
| 课表 | ✔（教务导入） | 无 |
| 系统日历读入 / 写出 | — | ✔ |

## 数据与隐私

- 不上传任何数据到第三方；数据只存在你的设备和**你自己登录的那台同步服务器**上，密码以 PBKDF2 派生值存储，明文不落库。
- 电脑端数据目录：`%LOCALAPPDATA%\DidaLite`（本地库 + `.env` 配置）。
- 手机端数据在应用私有目录，卸载即清空；需要连残留注册一起清就用 `dida-uninstall.cmd`。

## 同步模式

| 模式 | 适合 | 怎么配 |
| --- | --- | --- |
| 公共服务器（默认） | 普通用户，出门在外也能同步 | 什么都不用改，两端填同一账号即可 |
| 自建服务器 | 想完全自己掌控数据 | 一台 Linux 服务器，按 [`docs/deploy/README.md`](docs/deploy/README.md) 跑 `install.sh`，再把两端的服务器地址改成你的域名 |
| 本机 / 局域网 | 只在家里、宿舍同步 | 电脑端「本机」模式自己起服务，手机填电脑的局域网地址（`scripts/` 里的 `setup-db`、`start-server` 是这套玩法的辅助脚本） |

## 目录结构

```
dida
├─ android\                     手机端（Gradle 工程，包名 com.didalite.android）
│  ├─ app\src\main\...\         界面、本地库（SQLite）、同步、日历读写、提醒排程
│  ├─ app\src\test\...\         单元测试（日历删除回流等核心逻辑）
│  └─ run_tests.py              中文路径下跑单测的辅助脚本
├─ pc\DidaLite\
│  ├─ src\DidaLite.App          WPF 界面、托盘、提醒、设置
│  ├─ src\DidaLite.Core         模型、重复规则、提醒推导
│  ├─ src\DidaLite.Data         本地库与同步存储（远程权威库 / 本机模式）
│  ├─ src\DidaLite.Sync         Linux 服务端（自建同步服务器用）
│  ├─ src\DidaLite.Tests        集成测试
│  ├─ installer\                MSI 打包（build-msi.ps1 一键出包）
│  └─ scripts\                  setup-db / start-server / start-frp（本机模式辅助脚本）
└─ docs\
   ├─ design\                   开发计划书、UI 草图、设计令牌
   └─ deploy\                   Linux 自建服务器部署脚本（install.sh / systemd / nginx 示例）
```
