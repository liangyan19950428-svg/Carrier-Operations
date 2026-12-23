# 参与维护 / Contributing

欢迎使用中文或英文反馈。先搜索 [Issues](https://github.com/liangyan19950428-svg/Carrier-Operations/issues)，如有相同问题，可补充复现步骤、版本和去除个人信息的调用栈。请勿公开完整存档、日志、本机路径或账号信息。

Chinese and English reports are welcome. Search for an existing issue first. Include the mod, game, DLC and UMM versions, other mods, steps and a redacted stack trace. Keep saves, full logs, local paths and account information private.

## 快速检查 / Offline checks

在仓库根目录使用 Windows x64、PowerShell 7、Python 3.12+ 和 .NET Framework 4.x 自带的 64 位 C# 编译器。以下检查无需游戏、存档或 Steam 登录。

Run from the repository root on Windows x64 with PowerShell 7, Python 3.12+ and the .NET Framework 4.x compiler. No game, save or Steam login is required for this step.

~~~powershell
./tests/run_offline.ps1
~~~

其他平台可单独执行 Python 检查。These three checks use the Python standard library.

~~~sh
python -X utf8 tests/UI/audit_localization.py
python -X utf8 tests/Logistics/audit_transfers.py
python -X utf8 tests/Logistics/audit_blueprint_selection.py
~~~

## 编译和回归测试 / Build and regression tests

请安装游戏和 UMM，并将下方路径换成本机游戏目录。构建只读取本地依赖。带 -Workshop 的构建会排除测试存档初始化代码，输出到 build/workshop，**不会上传 Steam**。

Install the game and UMM first. Adjust the path below. The Workshop build excludes test-save hooks and only writes local build files. It does not publish anything.

~~~powershell
$game = 'C:\Program Files (x86)\Steam\steamapps\common\Terra Invicta'
./Build.ps1 -GamePath $game -Workshop
$dll = './build/workshop/CarrierOperations.dll'
./tests/Stations/run_landing_contracts.ps1 -GamePath $game -ModDll $dll
./tests/Stations/run_harmony_probe.ps1 -GamePath $game -ModDll $dll
~~~

最后一项检查会在独立进程中应用并移除着陆补丁，跳过正常战役逻辑。若本地保留了 0.12.2 的 DLL，可传入 -OldModDll 对照复现旧异常。运行 tests/Packaging/check_binary.ps1 时可用 -Cecil 指定 Mono.Cecil.dll。部分历史审计脚本还需要本地存档、旧版资料或 ILSPY_DLL 环境变量。

The probe applies and removes the landing patch in a separate process and skips normal campaign logic. Optionally provide a local 0.12.2 DLL via -OldModDll to reproduce the old exception. Some historical audits require additional local data. For the binary audit, use -Cecil to specify Mono.Cecil.dll.

## 开发包 / Local development package

~~~powershell
./Build.ps1 -GamePath $game
python -X utf8 tools/package_preview.py
python -X utf8 tests/Packaging/audit_install_layout.py
~~~

开发包输出至 outputs，含测试钩子，建议用独立测试存档。安装及测试环境脚本会改动本机模组目录，请先阅读脚本。发布维护者可参考 [Workshop 指南](tools/WORKSHOP.md)。

The local preview under outputs includes test hooks. Use a separate test save. Review install scripts before running them as they can change the local mod installation. Workshop publishing is separate.

## Pull requests

1. Fork 仓库，从 main 创建分支。一次 PR 集中解决一个问题。Fork the repository and branch from main. Keep each change focused.
2. 修改玩家可见文字时同步检查中英文。涉及模板时核对对应生成脚本，避免下次生成覆盖修改。Check both languages and update the relevant generator when changing generated content.
3. 运行相关检查，在 PR 中列出结果、未测场景和存档影响。涉及实机操作时可参考[验收清单](tests/IN-GAME-ACCEPTANCE.txt)。List tests, untested cases and save compatibility. Distinguish offline checks from in-game results.
4. 仅提交相关源码、模组自有资源、文档与测试。Keep game files, external DLLs, local builds and private data out of commits.
