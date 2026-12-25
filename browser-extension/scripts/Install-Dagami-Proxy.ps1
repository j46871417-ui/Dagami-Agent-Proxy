# Dagami Proxy 0.5.7 - per-browser installer / updater for Chromium-based browsers
param(
  [ValidateSet('chrome','edge','brave','yandex','opera','operagx','all','ask')]
  [string]$Browser = 'ask',
  [switch]$UpdateOnly,
  [switch]$NoRegistry,
  [string]$InstallRoot = (Join-Path $env:LOCALAPPDATA 'DagamiProxy'),
  [string]$SourceDir = (Split-Path -Parent $PSScriptRoot),
  [string]$CrxSource = ''
)
$ErrorActionPreference = 'Stop'

$Version = '0.5.7'
$ExtensionId = 'agoglmjdgbckdpofafbagelkhjockhjp'
$extensionDir = Join-Path $InstallRoot 'extension'
$crxPath = Join-Path $InstallRoot "Dagami-Proxy-$Version.crx"

function Find-BrowserExe {
  param([string[]]$Candidates, [string]$ExeName)
  foreach ($candidate in $Candidates) {
    if ($candidate -and (Test-Path -LiteralPath $candidate -PathType Leaf)) { return $candidate }
  }
  if ($ExeName) {
    foreach ($key in @(
      "HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\$ExeName",
      "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\$ExeName",
      "HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\App Paths\$ExeName"
    )) {
      if (-not (Test-Path -LiteralPath $key)) { continue }
      try {
        $value = (Get-ItemProperty -LiteralPath $key -ErrorAction Stop).'(default)'
        if (-not $value) { continue }
        $value = $value.Trim('"')
        if (Test-Path -LiteralPath $value -PathType Leaf) { return $value }
      } catch {}
    }
  }
  return $null
}

$allBrowsers = @(
  @{
    Id = 'chrome'; Name = 'Google Chrome'; Page = 'chrome://extensions'
    Exe = Find-BrowserExe -Candidates @(
      "$env:ProgramFiles\Google\Chrome\Application\chrome.exe",
      "${env:ProgramFiles(x86)}\Google\Chrome\Application\chrome.exe",
      "$env:LOCALAPPDATA\Google\Chrome\Application\chrome.exe"
    ) -ExeName 'chrome.exe'
    Registry = @('HKCU:\Software\Google\Chrome\Extensions'); Auto = $true
  },
  @{
    Id = 'edge'; Name = 'Microsoft Edge'; Page = 'edge://extensions'
    Exe = Find-BrowserExe -Candidates @(
      "$env:ProgramFiles\Microsoft\Edge\Application\msedge.exe",
      "${env:ProgramFiles(x86)}\Microsoft\Edge\Application\msedge.exe",
      "$env:LOCALAPPDATA\Microsoft\Edge\Application\msedge.exe"
    ) -ExeName 'msedge.exe'
    Registry = @('HKCU:\Software\Microsoft\Edge\Extensions'); Auto = $true
  },
  @{
    Id = 'brave'; Name = 'Brave'; Page = 'brave://extensions'
    Exe = Find-BrowserExe -Candidates @(
      "$env:ProgramFiles\BraveSoftware\Brave-Browser\Application\brave.exe",
      "${env:ProgramFiles(x86)}\BraveSoftware\Brave-Browser\Application\brave.exe",
      "$env:LOCALAPPDATA\BraveSoftware\Brave-Browser\Application\brave.exe"
    ) -ExeName 'brave.exe'
    Registry = @('HKCU:\Software\BraveSoftware\Brave-Browser\Extensions','HKCU:\Software\BraveSoftware\Brave\Extensions'); Auto = $true
  },
  @{
    Id = 'yandex'; Name = 'Yandex Browser'; Page = 'browser://extensions'
    Exe = Find-BrowserExe -Candidates @(
      "$env:ProgramFiles\Yandex\YandexBrowser\Application\browser.exe",
      "${env:ProgramFiles(x86)}\Yandex\YandexBrowser\Application\browser.exe",
      "$env:LOCALAPPDATA\Yandex\YandexBrowser\Application\browser.exe"
    ) -ExeName 'browser.exe'
    Registry = @('HKCU:\Software\Yandex\YandexBrowser\Extensions'); Auto = $true
  },
  @{
    Id = 'opera'; Name = 'Opera'; Page = 'opera://extensions'
    Exe = Find-BrowserExe -Candidates @(
      "$env:ProgramFiles\Opera\opera.exe",
      "${env:ProgramFiles(x86)}\Opera\opera.exe",
      "$env:LOCALAPPDATA\Programs\Opera\opera.exe",
      "$env:LOCALAPPDATA\Programs\Opera Browser\opera.exe"
    ) -ExeName 'opera.exe'
    Registry = @(); Auto = $false
  },
  @{
    Id = 'operagx'; Name = 'Opera GX'; Page = 'opera://extensions'
    Exe = Find-BrowserExe -Candidates @(
      "$env:LOCALAPPDATA\Programs\Opera GX\opera.exe",
      "$env:ProgramFiles\Opera GX\opera.exe"
    ) -ExeName ''
    Registry = @(); Auto = $false
  }
)

function Get-InstalledVersion([string[]]$RegBases) {
  foreach ($base in $RegBases) {
    $key = Join-Path $base $ExtensionId
    if (Test-Path -LiteralPath $key) {
      try {
        $v = (Get-ItemProperty -LiteralPath $key -ErrorAction Stop).version
        if ($v) { return $v }
      } catch {}
    }
  }
  return $null
}

$installed = @($allBrowsers | Where-Object { $_.Exe })
if ($installed.Count -eq 0) {
  Write-Host 'Установленные Chromium-браузеры не найдены.' -ForegroundColor Yellow
}

$targets = @()
if ($Browser -eq 'all') {
  $targets = $installed
} elseif ($Browser -eq 'ask') {
  if ($installed.Count -eq 0) { exit 0 }
  Write-Host ''
  Write-Host "Dagami Proxy $Version — выберите браузер:" -ForegroundColor Cyan
  for ($i = 0; $i -lt $installed.Count; $i++) {
    $b = $installed[$i]
    $ver = if ($b.Auto) { Get-InstalledVersion $b.Registry } else { $null }
    $st = if (-not $b.Auto) { 'ручная установка' } elseif ($ver) { "установлено v$ver" } else { 'не установлено' }
    Write-Host "  [$($i+1)] $($b.Name) — $st"
  }
  Write-Host "  [A] Все установленные браузеры"
  $choice = Read-Host 'Номер браузера (или A)'
  if ($choice -match '^[Aa]$') {
    $targets = $installed
  } else {
    $idx = 0
    if ([int]::TryParse($choice, [ref]$idx) -and $idx -ge 1 -and $idx -le $installed.Count) {
      $targets = @($installed[$idx - 1])
    } else {
      Write-Host 'Отменено.' -ForegroundColor Yellow
      exit 1
    }
  }
} else {
  $targets = @($installed | Where-Object { $_.Id -eq $Browser })
  if ($targets.Count -eq 0) {
    Write-Host "Браузер '$Browser' не найден." -ForegroundColor Yellow
    exit 1
  }
}

if ($UpdateOnly) {
  $targets = @($targets | Where-Object { $_.Auto -and (Get-InstalledVersion $_.Registry) })
  if ($targets.Count -eq 0) {
    Write-Host 'Нет уже установленных расширений для обновления.' -ForegroundColor DarkGray
    exit 0
  }
}

New-Item -ItemType Directory -Path $InstallRoot -Force | Out-Null
New-Item -ItemType Directory -Path $extensionDir -Force | Out-Null
Get-ChildItem -LiteralPath $SourceDir -File | ForEach-Object {
  Copy-Item -LiteralPath $_.FullName -Destination (Join-Path $extensionDir $_.Name) -Force
}
if (-not $CrxSource) {
  $candidateCrx = Join-Path (Split-Path -Parent $SourceDir) "assets\browser-extension\Dagami-Proxy-$Version.crx"
  if (Test-Path -LiteralPath $candidateCrx) { $CrxSource = $candidateCrx }
}
if ($CrxSource -and (Test-Path -LiteralPath $CrxSource)) {
  Copy-Item -LiteralPath $CrxSource -Destination $crxPath -Force
}
Set-Content -LiteralPath (Join-Path $InstallRoot 'version.txt') -Value $Version -Encoding ASCII

foreach ($b in $targets) {
  if (-not $NoRegistry -and $b.Auto -and (Test-Path -LiteralPath $crxPath)) {
    foreach ($base in $b.Registry) {
      $key = Join-Path $base $ExtensionId
      New-Item -Path $key -Force | Out-Null
      Set-ItemProperty -LiteralPath $key -Name 'path' -Value $crxPath
      Set-ItemProperty -LiteralPath $key -Name 'version' -Value $Version
    }
    Write-Host "[OK] $($b.Name): зарегистрировано v$Version. Перезапустите браузер." -ForegroundColor Green
  } else {
    Write-Host "[..] $($b.Name): откройте $($b.Page), включите «Режим разработчика», загрузите распакованное: $extensionDir" -ForegroundColor Yellow
  }
}
try { Set-Clipboard -Value $extensionDir } catch {}
