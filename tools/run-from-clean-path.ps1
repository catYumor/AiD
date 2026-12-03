# 兼容旧入口：等同于 tools\publish.ps1 -Mode FrameworkDependent
# （框架依赖模式编译最快，适合本机反复迭代；要发给别人请用 tools\publish.ps1 的默认自包含模式）
#
# 之所以需要"部署到别的目录"这一步：
#   Windows 执行带强制完整性标签的文件时，会把进程完整性压到不高于该文件的标签。
#   本仓库所在目录（D:\workspace）带 Low 标签，编译产物继承它 → 进程以 Low 运行
#   → Windows 拒绝 Low 完整性进程使用 Windows.Graphics.Capture → 窗口捕捉退回 BitBlt。
#   拷到不带标签的目录即可恢复（拷贝本身不会带走标签）。
#
# 原始的错误结论（"这台机器的 Windows 对未打包应用关闭了 WGC"）已作废，详见 DESIGN.md §5.1。

param(
    [string]$Configuration = 'Release',
    [string]$Destination = "$env:USERPROFILE\AiD",
    [switch]$NoLaunch,
    [switch]$Debug
)

$publish = Join-Path $PSScriptRoot 'publish.ps1'
$arguments = @('-Mode', 'FrameworkDependent', '-Destination', $Destination)
if ($NoLaunch) { $arguments += '-NoLaunch' }

& powershell -NoProfile -ExecutionPolicy Bypass -File $publish @arguments
exit $LASTEXITCODE
