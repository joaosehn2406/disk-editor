[CmdletBinding()]
param(
    [ValidateSet('whpx', 'tcg')]
    [string] $Accelerator = 'whpx',
    [switch] $StageOnly,
    [switch] $Resume,
    [switch] $BootInstaller
)

$ErrorActionPreference = 'Stop'
$vmDirectory = 'D:\FileCrispr'
$qemuDirectory = Join-Path $vmDirectory 'qemu'
$iso = Join-Path $vmDirectory 'Win10.iso'
$base = Join-Path $vmDirectory 'win10-base.qcow2'
$transfer = Join-Path $vmDirectory 'transfer'
$qemu = Join-Path $qemuDirectory 'qemu-system-x86_64.exe'
$qemuImg = Join-Path $qemuDirectory 'qemu-img.exe'

$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
$vs = & $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (-not $vs) { throw 'Ferramentas MSVC x64 nao encontradas.' }
$vcvars = Join-Path $vs 'VC\Auxiliary\Build\vcvars64.bat'
$repository = Split-Path $PSScriptRoot -Parent
Push-Location -LiteralPath $repository
try {
    New-Item -Path 'native\build\guest' -ItemType Directory -Force | Out-Null
    $compile = '"' + $vcvars + '" >nul && cl /nologo /W4 /WX /MT /O2 /Fo:native\build\guest\ /Fe:native\build\guest\FileCrisprGuest.exe tools\guest\FileCrisprGuest.c'
    cmd.exe /d /s /c $compile
    if ($LASTEXITCODE -ne 0) { throw 'Falha ao compilar o auxiliar.' }
    New-Item -Path $transfer -ItemType Directory -Force | Out-Null
    Copy-Item -LiteralPath 'native\build\guest\FileCrisprGuest.exe' -Destination $transfer
    Copy-Item -LiteralPath 'tools\guest\FileCrisprFiles.ps1','tools\guest\InstalarNavegacao.cmd' -Destination $transfer
} finally { Pop-Location }

if ($StageOnly) { return }
if (-not (Test-Path -LiteralPath $qemu -PathType Leaf)) { throw "QEMU nao encontrado em $qemuDirectory." }
$startInstaller = -not $Resume -or $BootInstaller
if ($startInstaller -and -not (Test-Path -LiteralPath $iso -PathType Leaf)) { throw "ISO ausente: $iso" }

if ($Resume) {
    if (-not (Test-Path -LiteralPath $base -PathType Leaf)) { throw "Imagem base ausente: $base" }
} else {
    if (Test-Path -LiteralPath $base) { throw 'A base ja existe. Use -Resume para iniciar sem a ISO.' }
    & $qemuImg create -f qcow2 $base 64G
    if ($LASTEXITCODE -ne 0) { throw 'Falha ao criar a imagem base.' }
}

$accel = if ($Accelerator -eq 'whpx') { 'whpx' } else { 'tcg,thread=multi' }
$arguments = @('-M', 'pc', '-accel', $accel, '-m', '4096', '-smp', '2', '-nic', 'none',
    '-display', 'sdl,show-cursor=on', '-device', 'qemu-xhci,id=usb',
    '-device', 'usb-tablet,bus=usb.0', '-device', 'usb-kbd,bus=usb.0',
    '-drive', "if=none,id=os,file=$base,format=qcow2",
    '-device', 'ide-hd,drive=os,id=osdisk,bus=ide.0,unit=0,logical_block_size=512',
    '-drive', "if=none,id=transfer,format=raw,readonly=on,file=fat:$transfer",
    '-device', 'usb-storage,drive=transfer,bus=usb.0')
if ($startInstaller) {
    $arguments += @('-drive', "index=2,media=cdrom,readonly=on,file=$iso", '-boot', 'order=c,once=d')
}

$launch = [System.Diagnostics.ProcessStartInfo]::new($qemu)
$launch.WorkingDirectory = $qemuDirectory
$launch.UseShellExecute = $false
$launch.Arguments = $arguments -join ' '
$vmProcess = [System.Diagnostics.Process]::Start($launch)
Write-Output "QEMU PID $($vmProcess.Id), $accel. Prepare C:\Demo no convidado e desligue pelo menu Iniciar."
