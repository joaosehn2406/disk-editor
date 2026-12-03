$ErrorActionPreference = 'Stop'

$bootDisk = (Get-Partition -DriveLetter $env:SystemDrive[0]).DiskNumber
$volumes = @(Get-Partition -DiskNumber $bootDisk | Where-Object { $_.DriveLetter -match '^[A-Za-z]$' } |
    ForEach-Object { @{ root = "$($_.DriveLetter):\"; offset = [uint64]$_.Offset } })
$roots = @($volumes | ForEach-Object { $_.root })

function Resolve-FileCrisprPath([string] $path) {
    if ($path -notmatch '^[A-Za-z]:\\' -or $path.Substring(2).Contains(':')) {
        throw 'Informe um caminho absoluto de um volume do convidado.'
    }
    $fullPath = [IO.Path]::GetFullPath($path)
    $root = [IO.Path]::GetPathRoot($fullPath)
    if ($roots -notcontains $root) { throw 'O caminho esta fora do disco de inicializacao.' }
    $current = $root
    foreach ($name in $fullPath.Substring($root.Length).Split('\',[StringSplitOptions]::RemoveEmptyEntries)) {
        $current = [IO.Path]::Combine($current,$name)
        if ([IO.File]::GetAttributes($current) -band [IO.FileAttributes]::ReparsePoint) {
            throw 'Este caminho aponta para um link do Windows.'
        }
    }
    return $fullPath
}

function Open-GuestFile([string] $path) {
    return [IO.File]::Open($path, [IO.FileMode]::Open, [IO.FileAccess]::Read,
        ([IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete))
}

$serial = [IO.Ports.SerialPort]::new('COM1', 115200, [IO.Ports.Parity]::None, 8, [IO.Ports.StopBits]::One)
$serial.Encoding = [Text.UTF8Encoding]::new($false)
$serial.NewLine = [string][char]10
$serial.WriteTimeout = 10000
$serial.Open()
try {
    while ($true) {
        $line = $serial.ReadLine()
        if (-not $line.StartsWith('{')) { continue }
        try { $request = ConvertFrom-Json -InputObject $line }
        catch { continue }
        if ($request.id -notmatch '^[a-f0-9]{32}$') { continue }
        $reply = @{ id = $request.id }
        try {
            if ($request.command -eq 'volumes') {
                $reply.data = $volumes
            } else {
                $path = Resolve-FileCrisprPath $request.path
                switch ($request.command) {
                    'list' {
                        $reply.data = @(([IO.DirectoryInfo]::new($path)).EnumerateFileSystemInfos() | ForEach-Object {
                            if (-not ($_.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
                                @{ name = $_.Name; isDirectory = [bool]($_.Attributes -band [IO.FileAttributes]::Directory) }
                            }
                        })
                    }
                    'length' {
                        $file = Open-GuestFile $path
                        try { $reply.data = $file.Length }
                        finally { $file.Dispose() }
                    }
                    'read' {
                        $count = [int]$request.count
                        $offset = [long]$request.offset
                        if ($count -lt 1 -or $count -gt 8192 -or $offset -lt 0) { throw 'Intervalo de leitura invalido.' }
                        $file = Open-GuestFile $path
                        try {
                            $file.Position = $offset
                            $bytes = [byte[]]::new($count)
                            $received = 0
                            while ($received -lt $count) {
                                $read = $file.Read($bytes,$received,$count - $received)
                                if ($read -eq 0) { break }
                                $received += $read
                            }
                            $reply.data = [Convert]::ToBase64String($bytes,0,$received)
                        } finally { $file.Dispose() }
                    }
                    default { throw 'Operacao de arquivo desconhecida.' }
                }
            }
        } catch { $reply.error = $_.Exception.Message }
        try { $serial.WriteLine((ConvertTo-Json -InputObject $reply -Compress -Depth 5)) }
        catch [TimeoutException] { }
    }
} finally { $serial.Dispose() }
