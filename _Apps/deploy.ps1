# KoboDL の実行物を _Tools\KoboDL\ へ配備する (起動は _Tools\KoboDL\KoboDL.exe)
# kobodl.exe と log\ は実行時データなので配備で消さない (kobodl.exe は次回起動で再取得される)
# ブランチ切替では配備しない (app-kobodl-wpf のメイン作業ツリーから明示的に実行する)
#
# 実行例 (<repo> は実パスに置換):
#   powershell.exe -NoProfile -ExecutionPolicy Bypass -File <repo>\_Apps\deploy.ps1

$ErrorActionPreference = "Stop"

# スクリプト位置基準で解決 (カレントディレクトリに依存しない)。$PSScriptRoot=_Apps
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$appDir   = Join-Path $repoRoot "_Tools\KoboDL"

# linked worktree から実行すると worktree 内の _Tools へ配備してしまう (起動はメイン作業ツリーの _Tools\KoboDL 固定)
$gitDirs = @(& git -C $PSScriptRoot rev-parse --path-format=absolute --git-dir --git-common-dir)
if ($LASTEXITCODE -ne 0) { throw "git rev-parse failed: ExitCode=$LASTEXITCODE" }
if ($gitDirs[0] -ne $gitDirs[1]) {
    throw "Run deploy.ps1 from the main working tree, not a linked worktree: $repoRoot"
}

# 実行時データ以外を先に消す (dotnet publish -o は旧ファイルを消さない)
if (Test-Path $appDir) {
    Get-ChildItem $appDir -Force | Where-Object { $_.Name -notin @("kobodl.exe", "log") } | Remove-Item -Recurse -Force
}

& dotnet publish (Join-Path $PSScriptRoot "KoboDL.csproj") -c Release -o $appDir
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed: ExitCode=$LASTEXITCODE" }

Write-Host "Deployed to $appDir"
