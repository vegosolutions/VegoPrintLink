$ErrorActionPreference = 'Stop'
function Show-VegoMessage($Message) {
    try {
        Add-Type -AssemblyName System.Windows.Forms
        [void][System.Windows.Forms.MessageBox]::Show($Message, 'Instalacao IPP Vego')
    } catch {}
}
$submitted = $false
try {
    $c = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('DATA')) | ConvertFrom-Json
    $before = @(Get-Printer -ErrorAction Stop)
    $queue = Find-VegoIppQueue @() $before $c.Address $c.Name $true
    if (($before | Where-Object { $_.Name -eq $c.Name }) -and -not $queue) {
        throw 'Ja existe uma fila com o nome solicitado.'
    }
    if (-not $queue) {
        Add-Printer -Name $c.Name -IppURL $c.Address -ErrorAction Stop
        $submitted = $true
        $names = @($before | ForEach-Object { $_.Name })
        for ($i = 0; $i -lt 60 -and -not $queue; $i++) {
            $current = @(Get-Printer -ErrorAction Stop)
            $queue = Find-VegoIppQueue $names $current $c.Address $c.Name
            if (-not $queue) { Start-Sleep -Milliseconds 500 }
        }
    }
    $submitted = $true
    if (-not $queue) {
        $added = @($current | Where-Object { $names -notcontains $_.Name } |
            ForEach-Object { $_.Name + ' | ' + $_.DriverName + ' | ' + $_.PortName }) -join [Environment]::NewLine
        Show-VegoMessage ("O Windows aceitou a solicitacao, mas a fila nao foi identificada." +
            [Environment]::NewLine + "Filas novas:" + [Environment]::NewLine + $added +
            [Environment]::NewLine + "URL: " + $c.Address)
        exit 29
    }
    if ($queue.Name -ne $c.Name) {
        Rename-Printer -InputObject $queue -NewName $c.Name -ErrorAction Stop
    }
    for ($i = 0; $i -lt 20; $i++) {
        $verified = Get-Printer -ErrorAction Stop | Where-Object { $_.Name -eq $c.Name } | Select-Object -First 1
        if ($verified) { exit 0 }
        Start-Sleep -Milliseconds 500
    }
    Show-VegoMessage ('Fila ainda nao confirmada: ' + $c.Name + ' | URL: ' + $c.Address)
    exit 29
} catch {
    Show-VegoMessage ($_.Exception.Message + [Environment]::NewLine + $_.FullyQualifiedErrorId)
    if ($submitted) { exit 29 }
    exit 1
}
