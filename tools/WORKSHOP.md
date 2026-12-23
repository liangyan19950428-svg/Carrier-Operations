# Carrier Operations 创意工坊维护

只更新现有公开条目 [3832204754](https://steamcommunity.com/sharedfiles/filedetails/?id=3832204754)。在项目根目录使用 PowerShell 7、Python 3.12 或更高版本。Steam 桌面客户端需以该条目的作者账号登录。脚本使用游戏自带的 Steamworks.NET 和本机客户端，不需要填写密码或导出登录凭据。

## 准备下一版

先核对游戏版本和 UMM，更新模组版本、README、CHANGELOG 和 release/workshop 下的说明。检查 tools/package_workshop.py 和 tests/Stations/run_landing_contracts.ps1 中的版本号及输出目录，目前它们仍指向 0.12.3。每版单独使用一个目录，避免覆盖已发布版本的证据。保留原始 WorkshopItemInfo.xml 作条目身份和标签核对，用 --original 指定该文件的实际路径。

以下命令以**下一版**为示例。先根据实际版本调整变量和上述脚本。每一步成功后再继续。

~~~powershell
$new = '0.12.4'
$old = '0.12.3'
$work = Join-Path $PWD ('work\workshop-' + $new.Replace('.',''))
& .\tools\workshop_client.ps1 -Mode inspect -Snapshot "$work\before"
& .\Build.ps1 -Workshop -OutputDirectory "$work\build"
& .\tests\Packaging\check_binary.ps1 -ModDll "$work\build\CarrierOperations.dll" -Report "$work\binary-audit.json"
& .\tests\Stations\run_landing_contracts.ps1 -ModDll "$work\build\CarrierOperations.dll"
python .\tools\package_workshop.py
python .\tools\stage_workshop_update.py $new $old --original "D:\Workshop\WorkshopItemInfo.xml"
~~~

另按改动范围运行回归测试。0.12.3 发布前还在独立进程中对照了 0.12.2 和 0.12.3 的 Harmony 补丁，跳过正常战役逻辑。二进制检查和离线测试无法验证玩家的完整模组组合。

## 提交和核验

复核终端显示的简介差异、staged/changes.txt 和 staged/verified.json。暂存操作只准备文件。下列 publish 命令会立即向 Steam 提交内容、说明和更新日志，沿用原封面和标签。仅在得到本次发布授权且核对完毕后执行一次。

~~~powershell
& .\tools\workshop_client.ps1 -Mode publish -Snapshot "$work\before" -Stage "$work\staged"
& .\tools\verify_workshop_live.ps1 -Version $new
~~~

staged/receipt.txt 在发送请求前就会创建。遇到超时或状态不明时，保留回执，用 inspect 另存一份远端快照，检查公开页及更新日志。不要直接重复提交。package-report.json 记录打包时状态，最终发布结果以 Steam 回执和 live-*/verified-live.json 为准。

收到回复授权时，在原评论区核对玩家和问题后发一次。发布后给 verify_workshop_live.ps1 追加 -ReplyId 和可选的 -ExpectedReply，检查首页是否已有对应的作者留言。该命令只读，检查线上文件总大小、简介、时间戳、公开版本和完整更新日志，不会重新发布或发送评论。若留言已翻页，按评论永久链接复核。
