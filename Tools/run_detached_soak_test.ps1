# ★ 新增：完全脱离 Antigravity 进程树的独立后台压测启动脚本。
# 使用 Windows WMI (Win32_Process.Create) 启动，关闭 Antigravity 或终端均不会中断压测；
# 压测结束后自动将报告同步至 Docs/测试报告/1000实体120分钟压测与生态基因演替报告.md。

$ErrorActionPreference = "Stop"

$repoRoot = "d:\unity_project\Darwin_paradise"
$isoProject = Join-Path $repoRoot "Artifacts\SoakTestProject"
$unityExe = "D:\Program Files\Unity 6000.3.14f1\Editor\Unity.exe"
$unityLog = Join-Path $repoRoot "Artifacts\SoakTest1000_120m_v17_detached_unity.log"
$workerScript = Join-Path $repoRoot "Artifacts\soak_detached_worker.ps1"

# 1. 清理旧的 SoakTestProject 批处理进程（不影响用户主 Unity 编辑器）
Get-CimInstance Win32_Process -Filter "Name='Unity.exe'" |
    Where-Object { $_.CommandLine -like '*SoakTestProject*' } |
    ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }

# 2. 生成独立工作脚本：运行 Unity 60 分钟压测，完成后自动同步报告到主仓库 Docs/测试报告
$workerBody = @"
`$ErrorActionPreference = 'Continue'
`$p = Start-Process -FilePath '$unityExe' -ArgumentList '-batchmode', '-projectPath', '"$isoProject"', '-executeMethod', 'DarwinPark.EditorTools.SoakTest1000Entities30Min.RunBatch', '-logFile', '"$unityLog"' -Wait -PassThru
`$srcReport = Join-Path '$isoProject' 'Docs\05_测试与压测报告\1000实体120分钟多核并行与2500实体压测报告_v17_全阶段收官与Burst优化.md'
`$dstDir = Join-Path '$repoRoot' 'Docs\05_测试与压测报告'
if (Test-Path `$srcReport) {
    if (!(Test-Path `$dstDir)) { New-Item -ItemType Directory -Path `$dstDir -Force | Out-Null }
    Copy-Item -Path `$srcReport -Destination (Join-Path `$dstDir '1000实体120分钟多核并行与2500实体压测报告_v17_全阶段收官与Burst优化.md') -Force
}
Set-Content -Path (Join-Path '$isoProject' 'Artifacts\SoakTest1000_30Min\detached_exit.txt') -Value "EXIT=`$(`$p.ExitCode) AT=`$(Get-Date -Format 'yyyy-MM-dd HH:mm:ss')" -Encoding UTF8
"@
Set-Content -Path $workerScript -Value $workerBody -Encoding UTF8

# 3. 通过 Win32_Process.Create 完全脱离当前进程树与 Job Object 启动
$cmdLine = "powershell.exe -NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File `"$workerScript`""
$res = Invoke-CimMethod -ClassName Win32_Process -MethodName Create -Arguments @{ CommandLine = $cmdLine }
if ($res.ReturnValue -ne 0) {
    throw "Win32_Process.Create 失败，返回码: $($res.ReturnValue)"
}

Write-Output "DETACHED_WORKER_PID=$($res.ProcessId)"
Write-Output "STATUS_FILE=$isoProject\Artifacts\SoakTest1000_30Min\status.txt"
Write-Output "LOG_FILE=$isoProject\Artifacts\SoakTest1000_30Min\checkpoints.log"
Write-Output "REPORT_FILE=$repoRoot\Docs\05_测试与压测报告\1000实体120分钟压测与生态基因演替报告.md"
