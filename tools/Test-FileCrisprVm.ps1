[CmdletBinding()]
param(
    [ValidateSet('whpx', 'tcg')]
    [string] $Accelerator = 'whpx',
    [switch] $Smoke
)

$ErrorActionPreference = 'Stop'
$root = 'D:\FileCrispr'
$qemu = Join-Path $root 'qemu'
$session = 'filecrispr-proof-' + [guid]::NewGuid().ToString('N')
$folder = Join-Path $root $session
$base = Join-Path $root 'win10-base.qcow2'
if (-not $Smoke -and -not (Test-Path -LiteralPath $base -PathType Leaf)) {
    throw "Prepare a base Windows 10 em $base primeiro."
}

function Invoke-Qmp($command, $parameters) {
    $request = @{ execute = $command; id = $command }
    if ($null -ne $parameters) { $request.arguments = $parameters }
    $writer.WriteLine(($request | ConvertTo-Json -Depth 6 -Compress))
    while ($true) {
        $line = $reader.ReadLine()
        if ($null -eq $line) { throw "Conexao QMP perdida durante $command." }
        $reply = $line | ConvertFrom-Json
        if (-not $reply.event) { break }
        Write-Host $line
        if ($recording -and -not $finishing -and $reply.event -in 'RESET', 'STOP', 'SHUTDOWN', 'SUSPEND') {
            throw "A VM mudou de estado: $line"
        }
    }
    if ($reply.id -ne $command) { throw "Resposta QMP inesperada durante $command." }
    if ($reply.error) { throw "$command rejeitado: $($reply.error.desc)" }
    return $reply.return
}

function Write-Status {
    $status = Invoke-Qmp 'query-status'
    Write-Host "PID $($vm.Id) $($status | ConvertTo-Json -Compress)"
    if ($status.status -ne 'running') { throw 'A VM precisa estar em execucao.' }
}

function Read-Sector([long] $offset) {
    $dump = & "$qemu\qemu-io.exe" -f raw -c "read -v $offset 512" $url
    if ($LASTEXITCODE -ne 0) { throw 'qemu-io read falhou.' }
    $bytes = [Collections.Generic.List[byte]]::new()
    foreach ($line in $dump) {
        if ($line -match '^([0-9a-f]+):  ((?:[0-9a-f]{2} ){16})') {
            if ([Convert]::ToInt64($Matches[1], 16) -ne $offset + $bytes.Count) {
                throw 'Offsets inesperados na leitura de setor.'
            }
            foreach ($hex in $Matches[2].Trim().Split(' ')) { $bytes.Add([Convert]::ToByte($hex, 16)) }
        }
    }
    if ($bytes.Count -ne 512) { throw 'Leitura incompleta de setor.' }
    return ,$bytes.ToArray()
}

New-Item -Path $folder -ItemType Directory | Out-Null
if ($Smoke) {
    $base = Join-Path $folder 'blank.qcow2'
    & "$qemu\qemu-img.exe" create -f qcow2 $base 16M
    if ($LASTEXITCODE -ne 0) { throw 'Falha ao criar base de teste.' }
}
$overlay = Join-Path $folder 'session.qcow2'
& "$qemu\qemu-img.exe" create -f qcow2 -F qcow2 -b $base $overlay
if ($LASTEXITCODE -ne 0) { throw 'Falha ao criar overlay.' }

$listeners = 1..2 | ForEach-Object { [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0) }
try {
    $listeners | ForEach-Object { $_.Start() }
    $qmpPort, $nbdPort = $listeners | ForEach-Object { $_.LocalEndpoint.Port }
} finally { $listeners | ForEach-Object { $_.Stop() } }
$accel = if ($Accelerator -eq 'whpx') { 'whpx' } else { 'tcg,thread=multi' }
$ram = if ($Smoke) { '256' } else { '4096' }
$options = @('-M', 'pc', '-name', $session, '-accel', $accel, '-m', $ram, '-smp', '2', '-nic', 'none',
    '-qmp', "tcp:127.0.0.1:$qmpPort,server=on,wait=off",
    '-blockdev', "driver=file,filename=$overlay,node-name=os-file",
    '-blockdev', 'driver=qcow2,file=os-file,node-name=os',
    '-device', 'ide-hd,drive=os,id=osdisk,share-rw=on,bus=ide.0,unit=0,logical_block_size=512')
if ($Smoke) { $options += @('-display', 'none') }
else {
    $options += @('-display', 'sdl,show-cursor=on', '-device', 'qemu-xhci,id=usb',
        '-device', 'usb-tablet,bus=usb.0', '-device', 'usb-kbd,bus=usb.0')
}
$launch = @{
    FilePath = "$qemu\qemu-system-x86_64.exe"; ArgumentList = $options; WorkingDirectory = $qemu
    WindowStyle = $(if ($Smoke) { 'Hidden' } else { 'Normal' })
    RedirectStandardError = (Join-Path $folder 'qemu.log'); PassThru = $true
}
$vm = Start-Process @launch
$client = $null
$writer = $null
$connected = $false
$finishing = $false
$recording = $false
Push-Location -LiteralPath $folder
try {
    for ($attempt = 0; ; $attempt++) {
        $client = [Net.Sockets.TcpClient]::new()
        try { $client.Connect('127.0.0.1', $qmpPort); break }
        catch {
            $client.Dispose()
            if ($vm.HasExited) { throw "QEMU encerrou. Consulte $folder\qemu.log." }
            if ($attempt -ge 30) { throw 'Tempo limite para conectar ao QMP.' }
            Start-Sleep -Milliseconds 200
        }
    }
    $client.ReceiveTimeout = 5000
    $client.SendTimeout = 5000
    $stream = $client.GetStream()
    $reader = [IO.StreamReader]::new($stream)
    $writer = [IO.StreamWriter]::new($stream)
    $writer.AutoFlush = $true
    $greeting = $reader.ReadLine() | ConvertFrom-Json
    if ($null -eq $greeting.QMP) { throw 'Saudacao QMP invalida.' }
    $null = Invoke-Qmp 'qmp_capabilities'
    if ((Invoke-Qmp 'query-name').name -ne $session) { throw 'O monitor pertence a outra VM.' }
    $connected = $true
    $device = Invoke-Qmp 'query-block' | Where-Object { $_.qdev -in 'osdisk', '/machine/peripheral/osdisk' }
    if ($device.inserted.'node-name' -ne 'os' -or $device.inserted.ro) {
        throw 'Disco de boot gravavel nao encontrado no no os.'
    }
    $lastLba = [long]($device.inserted.image.'virtual-size' / 512) - 1
    if ($Smoke) { $lbas = @(0L, $lastLba) }
    else {
        Write-Host 'Na VM, execute C:\Demo\FileCrisprGuest.exe C:\Demo\prova.bin em terminal administrativo.'
        $lba = 0L
        $inputLba = Read-Host 'LBA decimal informado pelo auxiliar, com setor 512 e byte 41'
        if (-not [long]::TryParse($inputLba, [ref]$lba) -or $lba -lt 0 -or $lba -gt $lastLba) {
            throw 'LBA fora da capacidade do disco.'
        }
        $lbas = @($lba)
    }

    Write-Status
    $recording = $true
    $null = Invoke-Qmp 'nbd-server-start' @{ addr = @{ type = 'inet'; data = @{ host = '127.0.0.1'; port = "$nbdPort" } }; 'max-connections' = 1 }
    $null = Invoke-Qmp 'block-export-add' @{ type = 'nbd'; id = $session; name = $session; 'node-name' = 'os'; writable = $true }
    $export = Invoke-Qmp 'query-block-exports'
    if ($export.id -ne $session -or $export.'node-name' -ne 'os') { throw 'Exportacao do no ativo nao confirmada.' }
    $url = "nbd://127.0.0.1:$nbdPort/$session"
    foreach ($lba in $lbas) {
        $offset = $lba * 512
        $expected = [byte[]]::new(512)
        if (-not $Smoke) {
            for ($i = 0; $i -lt $expected.Length; $i++) { $expected[$i] = 0x2E }
            [Text.Encoding]::ASCII.GetBytes('A File Crispr - prova por LBA').CopyTo($expected, 0)
        }
        [byte[]] $before = Read-Sector $offset
        if ([Convert]::ToBase64String($before) -ne [Convert]::ToBase64String($expected)) {
            throw 'O setor nao confere com o marcador esperado. Nenhuma gravacao solicitada.'
        }
        $expected[0] = 0x42
        [IO.File]::WriteAllBytes((Join-Path $folder 'sector.bin'), $expected)
        & "$qemu\qemu-io.exe" -f raw -c "write -s sector.bin $offset 512" -c 'flush' $url
        if ($LASTEXITCODE -ne 0) { throw 'Falha na gravacao ou no flush. Confira o setor antes de tentar de novo.' }
        [byte[]] $after = Read-Sector $offset
        if ([Convert]::ToBase64String($after) -ne [Convert]::ToBase64String($expected)) {
            throw 'Setor relido difere do setor enviado.'
        }
        Write-Host ('LBA {0} (offset {1}), byte 0: {2:X2} -> {3:X2}. Demais bytes conferem.' -f $lba, $offset, $before[0], $after[0])
    }
    Write-Status
    if ($Smoke) {
        $endOffset = ($lastLba + 1) * 512
        & "$qemu\qemu-io.exe" -f raw -c "read $endOffset 512" $url
        if ($LASTEXITCODE -eq 0) { throw 'Foi aceita uma leitura alem do ultimo setor.' }
        Write-Host 'A leitura alem do ultimo setor foi rejeitada.'
    } else {
        Read-Host 'Confira no convidado o byte 42, o mesmo LBA e uptime maior. Pressione Enter para encerrar' | Out-Null
        Write-Status
    }
} finally {
    $finishing = $true
    if ($connected -and -not $vm.HasExited) {
        try {
            if ($Smoke) { $null = Invoke-Qmp 'quit' }
            else {
                try { $null = Invoke-Qmp 'nbd-server-stop' }
                finally { $null = Invoke-Qmp 'system_powerdown' }
            }
        } catch { Write-Warning $_.Exception.Message }
    }
    if ($client) { $client.Dispose() }
    $vm.Dispose()
    Pop-Location
}
