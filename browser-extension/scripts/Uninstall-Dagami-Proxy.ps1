# Dagami Proxy 0.5.7 - per-browser uninstaller
param(
  [ValidateSet('chrome','edge','brave','yandex','all')]
  [string]$Browser = 'all'
)
$ErrorActionPreference = 'SilentlyContinue'
$ExtensionId = 'agoglmjdgbckdpofafbagelkhjockhjp'
$map = @{
  chrome = @('HKCU:\Software\Google\Chrome\Extensions')
  edge   = @('HKCU:\Software\Microsoft\Edge\Extensions')
  brave  = @('HKCU:\Software\BraveSoftware\Brave-Browser\Extensions','HKCU:\Software\BraveSoftware\Brave\Extensions')
  yandex = @('HKCU:\Software\Yandex\YandexBrowser\Extensions')
}

$targets = if ($Browser -eq 'all') { $map.Keys } else { @($Browser) }
foreach ($id in $targets) {
  foreach ($base in $map[$id]) {
    $key = Join-Path $base $ExtensionId
    if (Test-Path -LiteralPath $key) {
      Remove-Item -LiteralPath $key -Recurse -Force
      Write-Host "Удалён ключ ($id): $key"
    }
  }
}

if ($Browser -eq 'all') {
  $installRoot = Join-Path $env:LOCALAPPDATA 'DagamiProxy'
  if (Test-Path -LiteralPath $installRoot) {
    Remove-Item -LiteralPath $installRoot -Recurse -Force
    Write-Host "Удалена папка: $installRoot"
  }
}
Write-Host 'Готово. Перезапустите браузер.' -ForegroundColor Green
