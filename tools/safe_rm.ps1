# 受控删除：只允许删仓库 tmp/ 或 dist/ 下的绝对路径；其它一律拒绝。
param([Parameter(Mandatory=$true)][string]$Path, [switch]$Force)
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$allowed = @((Join-Path $repo 'tmp'), (Join-Path $repo 'dist')) | ForEach-Object { [IO.Path]::GetFullPath($_) }
$full = [IO.Path]::GetFullPath($Path)
Write-Host ('目标: ' + $full)

if (-not (Test-Path -LiteralPath $full)) { Write-Host '不存在，无需删除' -ForegroundColor Yellow; exit 0 }

$inside = $false
foreach ($a in $allowed) { if ($full -eq $a) { $inside = $true; break }; if ($full.StartsWith($a + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) { $inside = $true; break } }
if (-not $inside) {
    Write-Host '拒绝：只允许删除仓库 tmp/ 或 dist/ 下的路径' -ForegroundColor Red
    Write-Host ('  仓库根: ' + $repo)
    exit 2
}

if ($full.TrimEnd('\') -eq $repo.TrimEnd('\')) { Write-Host '拒绝：不能删仓库根' -ForegroundColor Red; exit 2 }

Write-Host '正在删除…' -ForegroundColor Cyan
Remove-Item -LiteralPath $full -Recurse -Force
Write-Host '完成' -ForegroundColor Green