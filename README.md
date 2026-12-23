# Carrier Operations · 航母与舰载机

[Steam 创意工坊 / Workshop](https://steamcommunity.com/sharedfiles/filedetails/?id=3832204754) · [中文手册](README.txt) · [English manual](README.en.txt) · [更新记录 / Changelog](release/workshop/CHANGELOG.txt) · [反馈 / Issues](https://github.com/liangyan19950428-svg/Carrier-Operations/issues/new/choose)

《地球不屈》航空作战模组。你可以在舰船设计工具里定制突击机，让航母带它们远征，也可以从轨道空港和地面机场出击。飞机会保留各自的状态和呼号，战后可以补造、调拨或改装。

Design strike craft for *Terra Invicta*, deploy them from carriers or launch them from orbital and surface bases. Manage individual aircraft across sorties, transfers and refits. This repository covers the main mod. The Expanded Fleets and Navies balance patch is maintained separately.

## 安装 / Play

**0.12.3 公开测试版 · Terra Invicta 1.0.65 · 简体中文 / English**

1. 通过 [Steam 创意工坊](https://steamcommunity.com/sharedfiles/filedetails/?id=3832204754) 订阅模组，另行安装 [Unity Mod Manager](https://www.nexusmods.com/site/mods/21)。本次构建使用 UMM 0.33.0.0。
2. 在游戏模组菜单安装并启用，重启后按 Ctrl+F10 核对版本。请只启用一份 Carrier Operations。已有航空库存的战役请先备份再调整模组。
3. 第一次游玩可先按[中文手册](README.txt)保存飞机标准设计，再安装机库或从基地生产飞机。

Subscribe on Steam, install Unity Mod Manager separately, enable the mod in the game and restart. Check the version with Ctrl+F10. Use only one copy of the mod. Back up your campaign before changing mods. The GitHub source ZIP requires compilation.

## 参与维护 / Contribute

- [报告崩溃、提出建议 / Report a bug or suggest a change](https://github.com/liangyan19950428-svg/Carrier-Operations/issues/new/choose)
- [构建、测试和提交 PR / Build, test and submit a PR](CONTRIBUTING.md)
- [实机验收清单 / In-game checks](tests/IN-GAME-ACCEPTANCE.txt) · [来源与致谢 / Credits](release/workshop/CREDITS.txt)

| 目录 / Directory | 内容 / Contents |
| --- | --- |
| [src/Core](src/Core) | 飞行和经济规则 · Flight and economy rules |
| [src/Runtime](src/Runtime) | Harmony 补丁、界面、AI、库存与存档 · Patches, UI, AI, inventory and persistence |
| [content/dev](content/dev) | 模板、本地化、图标与配置 · Templates, localization, icons and configuration |
| [tools](tools) | 内容生成、打包与创意工坊维护 · Generators, packaging and Workshop maintenance |
| [tests](tests) | 离线测试与游戏接口检查 · Offline tests and game integration checks |

游戏、Unity Mod Manager 及其程序集需在本地安装。仓库不包含这些依赖、存档或 Steam 发布凭据。代码主要由 Codex 协助完成，部分美术资源使用了 AI 辅助生成。

Game and loader binaries, campaign saves and publishing credentials are excluded. Codex assisted with most of the code. Some artwork was generated with AI assistance.
