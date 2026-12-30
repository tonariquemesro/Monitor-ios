# Gera a pasta publicado\ com o instalador do PC. Precisa do .NET SDK 9 e do ffmpeg.
$ErrorActionPreference = 'Stop'
$raiz = Split-Path $PSScriptRoot
$saida = Join-Path $raiz 'publicado'
& "$env:ProgramFiles\dotnet\dotnet.exe" publish "$PSScriptRoot\SegundaTela" -c Release --self-contained true -p:DebugType=none -o "$saida\SegundaTela" -v q --nologo
if ($LASTEXITCODE) { throw 'A compilacao falhou' }
$ff = Get-Item (Get-Command ffmpeg.exe).Source
if ($ff.LinkType) { $ff = Get-Item $ff.Target }
Copy-Item $ff.FullName "$saida\SegundaTela\ffmpeg.exe" -Force
$ipa = Join-Path $saida 'SegundaTela.ipa'
if (Test-Path $ipa) { Copy-Item $ipa "$saida\SegundaTela" -Force } else { Write-Warning 'Sem publicado\SegundaTela.ipa, o botao Instalar do programa nao funciona' }
Copy-Item "$PSScriptRoot\Instalar.ps1", "$PSScriptRoot\Instalar.cmd" $saida -Force
Write-Host "Pronto: $saida\Instalar.cmd"
