function Find-VegoIppQueue($BeforeNames, $Printers, $Address, $DesiredName, [bool]$IncludeExisting = $false) {
    $uri = [Uri]$Address
    $authority = $uri.Authority
    $candidates = @($Printers | Where-Object { $IncludeExisting -or $BeforeNames -notcontains $_.Name })
    # Prefer an explicit match to this unique loopback endpoint.
    $escaped = [Regex]::Escape($authority)
    $byPort = @($candidates | Where-Object { $_.PortName -match ($escaped + '(?![0-9])') })
    if ($byPort.Count -eq 1) { return $byPort[0] }
    if ($byPort.Count -gt 1 -or $IncludeExisting) { return $null }
    # Some Windows versions expose an opaque port name. Only accept a sole
    # newly created IPP queue when no explicit, conflicting endpoint is visible.
    if ($candidates.Count -eq 1) {
        $only = $candidates[0]
        if ($only.DriverName -match 'IPP' -and $only.PortName -notmatch '127\.0\.0\.1:[0-9]+') {
            return $only
        }
    }
    return $null
}
