# Codex 多开器 · Windows

[简体中文](#简体中文) · [English](#english)

## 简体中文

本项目基于 [yyyyyp233/codex-multi-launcher](https://github.com/yyyyyp233/codex-multi-launcher) 二次开发，独立维护，已在 [LINUX DO 论坛](https://linux.do/) 发布。

开始二次开发时，原项目已有较长时间没有更新。为了继续适配新版 Codex，也为了更方便地管理不同环境的规则，我决定在原有基础上继续开发。特别感谢原作者 [yyyyyp233](https://github.com/yyyyyp233) 开源这款实用的工具，让我能从已有的多开和环境隔离功能出发，继续完善它。

在同一台 Windows 电脑上，你可以为开发、学习等场景分别创建 Codex 环境，单独启动或同时运行。

- **环境隔离**：每个环境独立登录 ChatGPT，分别保存配置和本地会话。
- **规则管理**：可不设置规则，也可直接编写、选择 Markdown 文件或递归加载整个规则目录。支持合并预览和共享模板。
- **历史查看**：按环境查看或跨环境搜索本地对话，只读汇总，不合并 Codex 原生侧栏。
- **一键查额度**：按环境查询账号剩余额度、重置时间、累计用量和最近最多 7 天的可用明细。数据取决于官方 Codex 版本与账号。
- **背景与窗口**：可更换本机背景或恢复默认壁纸。重复打开会唤回已有启动器，仍可同时运行多个 Codex 环境。
- **快捷切换**：在浅色界面中搜索环境、账号备注或规则来源，一键切换到已运行的窗口。

本项目采用 [MIT 许可证](LICENSE)，为非官方工具，与 OpenAI 无隶属关系。

## English

This independently maintained project builds on [yyyyyp233/codex-multi-launcher](https://github.com/yyyyyp233/codex-multi-launcher). It has also been shared on the [LINUX DO forum](https://linux.do/).

When I started this version, the original project hadn’t seen an update in quite some time. I wanted to keep it compatible with newer Codex releases and make it easier to manage rules across environments. I’m especially grateful to [yyyyyp233](https://github.com/yyyyyp233) for open-sourcing the launcher and giving me a foundation for running multiple isolated instances.

Create separate Codex environments for development, learning, and other tasks on one Windows PC. Run them individually or side by side.

- **Isolated environments** — Sign in to ChatGPT separately in each environment and keep settings and local sessions separate.
- **Custom rules** — Leave rules unset, write them directly, select a Markdown file, or load Markdown files recursively from a folder. Preview the combined rules and reuse templates across environments.
- **Local history** — Browse one environment or search across environments. This read-only view leaves the native Codex sidebar unchanged.
- **Usage** — Check remaining limits, reset times, lifetime tokens and up to seven available daily totals per environment. Availability depends on your Codex version and account.
- **Wallpaper and windows** — Choose a local image or restore the default wallpaper. Reopening the launcher brings back its existing window while multiple Codex environments can still run.
- **Quick switching** — Search by environment name, account label, or rule source in a light interface, then switch to a running window with one click.

This unofficial project is [MIT licensed](LICENSE) and is not affiliated with OpenAI.
