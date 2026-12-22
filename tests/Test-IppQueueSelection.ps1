$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '../src/Vego.Print.Desktop/IppQueueSelection.ps1')
function Assert-Equal($Actual, $Expected) {
    if ($Actual -ne $Expected) { throw "Esperado '$Expected', recebido '$Actual'." }
}
$old = [pscustomobject]@{ Name = 'Outra'; DriverName = 'HP'; PortName = 'USB001' }
$new = [pscustomobject]@{ Name = 'Vego IPP automático'; DriverName = 'Microsoft IPP Class Driver'; PortName = 'http://127.0.0.1:54321/ipp/print' }
$match = Find-VegoIppQueue @('Outra') @($old, $new) 'http://127.0.0.1:54321/ipp/print' 'Vego IPP desejada'
Assert-Equal $match.Name 'Vego IPP automático'
$other = [pscustomobject]@{ Name = 'IPP alheia'; DriverName = 'Microsoft IPP Class Driver'; PortName = 'http://127.0.0.1:54322/ipp/print' }
$match = Find-VegoIppQueue @('Outra') @($old, $new, $other) 'http://127.0.0.1:54321/ipp/print' 'Vego IPP desejada'
Assert-Equal $match.Name 'Vego IPP automático'
$ambiguous = Find-VegoIppQueue @('Outra') @($old, $new, $other) 'http://127.0.0.1:54323/ipp/print' 'Vego IPP desejada'
if ($null -ne $ambiguous) { throw 'Fila ambígua foi selecionada.' }
$opaque = [pscustomobject]@{ Name = 'Nome Windows'; DriverName = 'Microsoft IPP Class Driver'; PortName = 'IPP-opaque' }
$match = Find-VegoIppQueue @('Outra') @($old, $opaque) 'http://127.0.0.1:54321/ipp/print' 'Vego IPP desejada'
Assert-Equal $match.Name 'Nome Windows'
$match = Find-VegoIppQueue @() @($old, $opaque) 'http://127.0.0.1:54321/ipp/print' 'Vego IPP desejada' $true
if ($null -ne $match) { throw 'Fila preexistente sem porta identificada foi selecionada.' }
$match = Find-VegoIppQueue @('Outra') @($old, $other) 'http://127.0.0.1:54321/ipp/print' 'Vego IPP desejada'
if ($null -ne $match) { throw 'Porta conflitante foi selecionada.' }
Write-Output 'OK: identificação por porta, nome automático e ambiguidade'
