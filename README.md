# Codex Play

**一台电脑，多个 Codex，多个账号，自由切换。**

[简体中文](#简体中文) · [English](#english) · [下载最新版](https://github.com/XUZIAa/codex-play/releases) · [问题反馈](https://github.com/XUZIAa/codex-play/issues)

![Platform](https://img.shields.io/badge/Platform-Windows%20x64-0078D4)
![.NET](https://img.shields.io/badge/.NET-10.0-512BD4)
![License](https://img.shields.io/badge/License-MIT-green)
![Version](https://img.shields.io/badge/Version-2.0-blue)

## 简体中文

Codex Play 是一款开源的 Codex 多环境与多账号管理工具。

你可以在同一台电脑上同时运行多个 Codex，为不同环境配置独立的账号和规则。切换账号时，原有的环境配置和本地对话都会保留。

适合多项目开发、多账号管理以及多个 Agent 并行工作。

### 核心功能

#### 多环境并发

- 支持单开与多开模式，管理个人空间与多个隔离环境
- 每个隔离环境拥有独立的配置和本地数据
- 自定义环境名称和规则，通过颜色和编号区分环境
- 一键启动、停止或切换到对应窗口

#### 账号管理

- 在表格中搜索账号、备注或环境，编辑账号名称、密码及备注
- 将账号分配到指定环境，一键切换账号并重启目标环境
- 在账号列表中直接启动、停止已绑定的环境
- 刷新时自动识别各环境的登录账号，将新账号加入列表
- 支持正常、封号、过期、停用四种手动标记，默认只显示正常账号
- 单独或批量查询已分配账号的额度和用量
- 在本机加密保存账号资料和账号库

#### 规则管理

- 为不同环境独立配置 `AGENTS.md`，也可保留现有规则或不设置
- 直接编写规则，或引用 Markdown 文件
- 选择规则库目录，递归读取其中的所有 `.md` 文件
- 支持共享规则模板及内容预览

#### 对话历史

- 聊天记录跟随环境，切换账号保留原环境的本地对话
- 单独查看一个隔离环境，或在全局视图中汇总查看
- 搜索历史对话并打开来源环境

#### 个性化设置

- 自定义背景壁纸，调节透明度和模糊度
- 支持字体切换、关闭到系统托盘
- 在本机持久保存环境和设置

### 快速开始

1. 安装官方 Codex Windows 客户端。
2. 前往 [Releases](https://github.com/XUZIAa/codex-play/releases) 下载独立版。
3. 双击运行，无需额外安装 .NET 运行时。
4. 打开 **环境管理 → 新建环境**。
5. 在 Codex 内完成账号登录。
6. 返回 **账号管理**，点击 **刷新账号**。

需要同时运行多个环境时，打开 **系统设置 → 允许多开**。

### 隐私与安全

- 账号资料、在库登录和切换恢复记录使用当前 Windows 用户的 DPAPI 加密。
- 密码为选填项，仅供本机查看，不用于自动登录。
- 正在使用的文件型登录凭据仍由 Codex 的 `auth.json` 保存。
- 手动查询额度时，启动器通过本机官方 Codex 组件请求额度和用量。
- 全局对话历史仅提供只读汇总，不改变官方客户端侧栏。

请勿向他人分享账号库、登录文件或完整数据目录。

### 免责声明

本项目仅供学习、技术研究及合法用途使用。

- 严禁将本工具用于任何违法违规活动。
- 使用者应遵守所在国家或地区的法律法规及相关平台的服务条款。
- 因使用、修改或分发本工具所产生的后果，由使用者自行承担。
- 对于使用者的违法违规行为，作者及贡献者不参与、不支持，并在法律允许的范围内不承担相关责任。
- 本项目按现状提供，不保证其稳定性、安全性及持续可用性。

使用本工具前，请充分了解相关风险。

### 项目来源与致谢

本项目基于 [yyyyyp233/codex-multi-launcher](https://github.com/yyyyyp233/codex-multi-launcher) 进行二次开发。

开始二次开发时，原项目已有较长时间未更新。为了适配新版 Codex，并满足我在多账号、多环境和并行开发方面的需求，我决定在原有基础上继续开发和维护。

本次二次开发重新设计了界面，并扩展了账号管理、环境切换、规则管理、额度查询等功能。

**特别感谢原作者 [yyyyyp233](https://github.com/yyyyyp233) 的开源贡献，为本项目提供了良好的基础。**

本项目已在 [LINUX DO](https://linux.do/) 论坛发布。

如果这个工具对你有帮助，欢迎点个 Star。

---

## English

**One PC. Multiple Codex instances. Switch accounts freely.**

Codex Play is an open-source Windows launcher for managing multiple Codex environments and accounts.

### Features

- Run multiple Codex instances simultaneously.
- Keep settings, rules and local conversations separate for each environment.
- Manage multiple ChatGPT accounts in a single table.
- Switch accounts and restart the target environment with one click.
- Start and stop environments directly from the account list.
- Check account quotas and usage individually or in batches.
- Manage custom `AGENTS.md` files and Markdown rule libraries.
- Search local conversations across isolated environments in a read-only view.
- Customize wallpapers, fonts and appearance.
- Protect saved account details and stored logins with Windows DPAPI.

### Getting Started

1. Install the official Codex Windows application.
2. Download the standalone executable from [Releases](https://github.com/XUZIAa/codex-play/releases).
3. Run the launcher and create an environment.
4. Sign in through Codex and refresh the account list.

The standalone build includes the .NET runtime.

### Disclaimer

This project is intended for educational purposes, technical research, and lawful use only.

- Any illegal or unauthorized use is strictly prohibited.
- Users must comply with applicable laws, regulations, and platform terms of service.
- Users are responsible for the consequences of using, modifying, or distributing this software.
- The author and contributors do not endorse unlawful activities and disclaim liability for such activities to the fullest extent permitted by law.
- This software is provided as-is, without guarantees of stability, security, or continued availability.

### Acknowledgements

Codex Play is based on [yyyyyp233/codex-multi-launcher](https://github.com/yyyyyp233/codex-multi-launcher).

After a long gap in upstream updates, I continued development to support newer Codex versions and improve multi-account workflows.

Special thanks to [yyyyyp233](https://github.com/yyyyyp233) for making the original launcher available as open source.

## License

[MIT License](LICENSE) · [Third-party notices](NOTICE.md)

Copyright © 2026 yyyyyp233 and contributors.

This is an unofficial, community-developed project. It is not affiliated with OpenAI or Microsoft.
