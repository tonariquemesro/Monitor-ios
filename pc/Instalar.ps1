# Copia o SegundaTela para a pasta de programas do usuario e cria os atalhos. Nao precisa de administrador.
$ErrorActionPreference = 'Stop'
$origem = Join-Path $PSScriptRoot 'SegundaTela'
$destino = Join-Path $env:LOCALAPPDATA 'Programs\SegundaTela'
if (-not (Test-Path "$origem\SegundaTela.exe")) { throw "Nao encontrei $origem\SegundaTela.exe" }

# O ffmpeg e filho do SegundaTela; os arquivos so ficam livres quando os dois terminam.
$abertos = @(Get-Process SegundaTela, ffmpeg -ErrorAction SilentlyContinue | Where-Object Path -like "$destino\*")
if ($abertos) { $abertos | Stop-Process -Force -ErrorAction SilentlyContinue; $abertos | Wait-Process -Timeout 15 -ErrorAction SilentlyContinue }
New-Item -ItemType Directory -Force $destino | Out-Null
# O antivirus pode segurar um arquivo por alguns segundos.
for ($i = 1; ; $i++) {
    try { Copy-Item "$origem\*" $destino -Recurse -Force; break }
    catch [System.IO.IOException] { if ($i -ge 15) { throw }; Start-Sleep 1 }
}

$shell = New-Object -ComObject WScript.Shell
foreach ($pasta in [Environment]::GetFolderPath('Programs'), [Environment]::GetFolderPath('Desktop')) {
    $a = $shell.CreateShortcut((Join-Path $pasta 'SegundaTela.lnk'))
    $a.TargetPath = "$destino\SegundaTela.exe"
    $a.WorkingDirectory = $destino
    $a.Description = 'Usa o iPad como segunda tela pelo cabo'
    $a.Save()
}
Write-Host 'SegundaTela instalado. O atalho esta na area de trabalho.'
Start-Process "$destino\SegundaTela.exe"
