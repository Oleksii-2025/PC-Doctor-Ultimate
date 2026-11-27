<#
.SYNOPSIS
    Воспроизводимая сборка выпуска PC Doctor Ultimate: Release-сборка, тесты, self-contained публикация win-x64,
    проверки, ZIP, SHA256SUMS.txt и (по желанию) установщик Inno Setup.

.DESCRIPTION
    Все результаты — только в artifacts\ (папка в .gitignore):
      artifacts\publish\PcDoctorUltimate-<версия>-win-x64\   — опубликованная программа (обычная папка, не single-file)
      artifacts\dist\PcDoctorUltimate-<версия>-win-x64.zip  — архив без установки
      artifacts\dist\SHA256SUMS.txt                          — контрольные суммы файлов в dist
      artifacts\dist\PcDoctorUltimate-<версия>-Setup-win-x64.exe — только с -BuildInstaller и установленным Inno Setup

    Скрипт ничего не скачивает и не устанавливает. Пользовательские данные (%LocalAppData%\PcDoctorUltimate)
    не копируются и не изменяются.

    Проверка запуска (если не указан -SkipLaunchTest) открывает программу из опубликованной папки и из распакованного
    ZIP так же, как это делает пользователь: она работает с обычной папкой данных текущего пользователя.
    Окно закрывается штатно через несколько секунд; никаких действий в программе не выполняется.

.EXAMPLE
    powershell -NoProfile -ExecutionPolicy Bypass -File build\release.ps1
.EXAMPLE
    powershell -NoProfile -ExecutionPolicy Bypass -File build\release.ps1 -BuildInstaller
#>
[CmdletBinding()]
param(
    [switch]$SkipTests,
    [switch]$SkipLaunchTest,
    [switch]$BuildInstaller
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$Root = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$AppProject = Join-Path $Root 'src\PcDoctor.App\PcDoctor.App.csproj'
$Solution = Join-Path $Root 'PcDoctor.slnx'
$IssFile = Join-Path $Root 'installer\PcDoctorUltimate.iss'
$Runtime = 'win-x64'
$ExeName = 'PcDoctorUltimate.exe'

function Write-Step([string]$Text) { Write-Host ''; Write-Host "=== $Text" -ForegroundColor Cyan }
function Fail([string]$Text) { throw "RELEASE CHECK FAILED: $Text" }
function Invoke-Checked([string]$File, [string[]]$Arguments) {
    & $File @Arguments
    if ($LASTEXITCODE -ne 0) { Fail "$File $($Arguments -join ' ') exited with code $LASTEXITCODE" }
}

# --- Версия из Directory.Build.props --------------------------------------------------------------------------
[xml]$props = Get-Content (Join-Path $Root 'Directory.Build.props') -Raw
$versionNode = $props.SelectSingleNode('/Project/PropertyGroup/Version')
if (-not $versionNode) { Fail 'Version not found in Directory.Build.props' }
$Version = $versionNode.InnerText.Trim()
$Name = "PcDoctorUltimate-$Version-$Runtime"
$Artifacts = Join-Path $Root 'artifacts'
$PublishDir = Join-Path $Artifacts "publish\$Name"
$DistDir = Join-Path $Artifacts 'dist'
$ZipPath = Join-Path $DistDir "$Name.zip"
$SumsPath = Join-Path $DistDir 'SHA256SUMS.txt'
Write-Host "PC Doctor Ultimate $Version ($Runtime)"
Write-Host "Repository: $Root"

# Защита: удаляем только папки внутри artifacts этого репозитория.
function Reset-Folder([string]$Path) {
    $full = [System.IO.Path]::GetFullPath($Path)
    if (-not $full.StartsWith($Artifacts + '\', [System.StringComparison]::OrdinalIgnoreCase)) { Fail "Refusing to clean $full" }
    if (Test-Path $full) { Remove-Item -LiteralPath $full -Recurse -Force }
    New-Item -ItemType Directory -Force -Path $full | Out-Null
}

# --- 1. Сборка и тесты -----------------------------------------------------------------------------------------
Write-Step 'Release build'
Invoke-Checked 'dotnet' @('build', $Solution, '-c', 'Release', '-nologo', '-v', 'minimal')

if (-not $SkipTests) {
    Write-Step 'Tests'
    Invoke-Checked 'dotnet' @('test', $Solution, '-c', 'Release', '--no-build', '-nologo', '-v', 'minimal')
}

# --- 2. Публикация -----------------------------------------------------------------------------------------------
Write-Step "Publish self-contained $Runtime"
Reset-Folder $PublishDir
Invoke-Checked 'dotnet' @('publish', $AppProject, '-c', 'Release', '-r', $Runtime, '--self-contained', 'true',
    '-p:PublishSingleFile=false', '-p:PublishReadyToRun=false', '-p:PublishTrimmed=false',
    '-o', $PublishDir, '-nologo', '-v', 'minimal')

# --- 3. Проверка опубликованной папки --------------------------------------------------------------------------
Write-Step 'Verify published files'
$required = @(
    $ExeName, 'PcDoctorUltimate.dll', 'PcDoctorUltimate.runtimeconfig.json', 'PcDoctorUltimate.deps.json',
    'PcDoctor.Core.dll', 'PcDoctor.Application.dll', 'PcDoctor.Infrastructure.dll',
    # .NET runtime (self-contained)
    'hostfxr.dll', 'hostpolicy.dll', 'coreclr.dll', 'clrjit.dll', 'System.Private.CoreLib.dll',
    # WPF
    'PresentationCore.dll', 'PresentationFramework.dll', 'WindowsBase.dll', 'wpfgfx_cor3.dll',
    'PresentationNative_cor3.dll', 'D3DCompiler_47_cor3.dll', 'PresentationFramework.Fluent.dll',
    # SQLite
    'Microsoft.Data.Sqlite.dll', 'SQLitePCLRaw.core.dll', 'SQLitePCLRaw.provider.e_sqlite3.dll',
    'SQLitePCLRaw.batteries_v2.dll', 'e_sqlite3.dll',
    # PDF, журнал, MVVM
    'PdfSharp.dll', 'MigraDoc.DocumentObjectModel.dll', 'Serilog.dll', 'Dapper.dll', 'CommunityToolkit.Mvvm.dll',
    # Локализация и лицензии
    'en\PcDoctorUltimate.resources.dll', 'fr\PcDoctorUltimate.resources.dll',
    'LICENSE.txt', 'THIRD-PARTY-NOTICES.txt'
)
$missing = @($required | Where-Object { -not (Test-Path (Join-Path $PublishDir $_)) })
if ($missing.Count -gt 0) { Fail "Missing files in publish folder: $($missing -join ', ')" }

$files = @(Get-ChildItem $PublishDir -Recurse -File)
$forbidden = @($files | Where-Object {
    $_.Extension -in '.pdb', '.db', '.db-wal', '.db-shm', '.log', '.pdf', '.tmp', '.user', '.zip' -or
    $_.Name -like 'appsettings*.json' -or $_.Name -like '*.corrupt-*' -or $_.Name -like '*.Tests.dll' -or
    $_.Name -like 'xunit*' -or $_.Name -like 'PdfPig*' -or $_.Name -like 'UglyToad*'
})
if ($forbidden.Count -gt 0) { Fail "Development or user files in publish folder: $(($forbidden | ForEach-Object Name) -join ', ')" }

$runtimeConfig = Get-Content (Join-Path $PublishDir 'PcDoctorUltimate.runtimeconfig.json') -Raw | ConvertFrom-Json
if (-not ($runtimeConfig.runtimeOptions.PSObject.Properties.Name -contains 'includedFrameworks')) {
    Fail 'runtimeconfig.json does not describe a self-contained application'
}

$exe = Get-Item (Join-Path $PublishDir $ExeName)
$info = $exe.VersionInfo
if ($info.ProductVersion -ne $Version) { Fail "EXE ProductVersion '$($info.ProductVersion)' differs from $Version" }
if ($info.CompanyName -ne 'Oleksii Ovchynnykov') { Fail "EXE CompanyName '$($info.CompanyName)'" }
if ($info.LegalCopyright -notlike '*2026 Oleksii Ovchynnykov') { Fail "EXE LegalCopyright '$($info.LegalCopyright)'" }

$publishBytes = ($files | Measure-Object Length -Sum).Sum
Write-Host ("OK: {0} files, {1:N1} MB; {2} {3:N0} KB, version {4}, {5}" -f $files.Count, ($publishBytes / 1MB), $ExeName, ($exe.Length / 1KB), $info.ProductVersion, $info.LegalCopyright)

# --- 4. Проверка запуска без системного .NET -------------------------------------------------------------------
function Test-Launch([string]$Folder, [string]$Label) {
    $exePath = Join-Path $Folder $ExeName
    $saved = @{ DOTNET_ROOT = $env:DOTNET_ROOT; DOTNET_MULTILEVEL_LOOKUP = $env:DOTNET_MULTILEVEL_LOOKUP; PATH = $env:PATH }
    try {
        # Системный .NET недоступен: ложный DOTNET_ROOT и PATH без папки dotnet.
        $env:DOTNET_ROOT = Join-Path $env:TEMP 'no-dotnet-here'
        $env:DOTNET_MULTILEVEL_LOOKUP = '0'
        $env:PATH = (($env:PATH -split ';') | Where-Object { $_ -and $_ -notmatch '\\dotnet\\?$' }) -join ';'

        $process = Start-Process -FilePath $exePath -WorkingDirectory $Folder -PassThru
        $watch = [System.Diagnostics.Stopwatch]::StartNew()
        while ($watch.Elapsed.TotalSeconds -lt 60) {
            $process.Refresh()
            if ($process.HasExited) { Fail "$Label exited during startup with code $($process.ExitCode)" }
            if ($process.MainWindowHandle -ne [IntPtr]::Zero) { break }
            Start-Sleep -Milliseconds 100
        }
        if ($process.MainWindowHandle -eq [IntPtr]::Zero) { Stop-Process -Id $process.Id -Force; Fail "$Label window did not appear" }
        $startup = $watch.Elapsed.TotalSeconds
        Start-Sleep -Seconds 3
        $process.Refresh()

        $modules = @($process.Modules | Where-Object { $_.ModuleName -in 'hostfxr.dll', 'hostpolicy.dll', 'coreclr.dll', 'wpfgfx_cor3.dll', 'e_sqlite3.dll' })
        $outside = @($modules | Where-Object { -not $_.FileName.StartsWith($Folder, [System.StringComparison]::OrdinalIgnoreCase) })
        $loaded = ($modules | ForEach-Object ModuleName | Sort-Object) -join ', '

        [void]$process.CloseMainWindow()
        if (-not $process.WaitForExit(15000)) { Stop-Process -Id $process.Id -Force; Fail "$Label did not close" }
        if ($process.ExitCode -ne 0) { Fail "$Label exit code $($process.ExitCode)" }
        if ($modules.Count -lt 4) { Fail "$Label runtime modules not found (loaded: $loaded)" }
        if ($outside.Count -gt 0) { Fail "$Label loaded runtime files from outside the app folder: $(($outside | ForEach-Object FileName) -join ', ')" }
        Write-Host ("OK: {0} started in {1:N1} s without system .NET, modules from app folder: {2}; exit code 0" -f $Label, $startup, $loaded)
    }
    finally {
        $env:DOTNET_ROOT = $saved.DOTNET_ROOT
        $env:DOTNET_MULTILEVEL_LOOKUP = $saved.DOTNET_MULTILEVEL_LOOKUP
        $env:PATH = $saved.PATH
    }
}

if (-not $SkipLaunchTest) {
    Write-Step 'Launch test (publish folder)'
    Test-Launch $PublishDir 'Published app'
}

# --- 5. ZIP ---------------------------------------------------------------------------------------------------------
Write-Step 'ZIP archive'
if (-not (Test-Path $DistDir)) { New-Item -ItemType Directory -Force -Path $DistDir | Out-Null }
foreach ($old in @($ZipPath, $SumsPath)) { if (Test-Path $old) { Remove-Item -LiteralPath $old -Force } }
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
# Архив содержит одну папку PcDoctorUltimate-<версия>-win-x64 — распаковка не смешивает файлы с чужими.
# Записи создаются вручную: ZipFile.CreateFromDirectory в Windows PowerShell 5.1 пишет пути с «\»,
# что нарушает формат ZIP (в 7-Zip и других программах файлы распаковываются с неверными именами).
$zipStream = [System.IO.File]::Open($ZipPath, [System.IO.FileMode]::CreateNew)
$archive = New-Object System.IO.Compression.ZipArchive($zipStream, [System.IO.Compression.ZipArchiveMode]::Create)
try {
    foreach ($file in ($files | Sort-Object FullName)) {
        $entryName = "$Name/" + $file.FullName.Substring($PublishDir.Length + 1).Replace('\', '/')
        $entry = $archive.CreateEntry($entryName, [System.IO.Compression.CompressionLevel]::Optimal)
        $entry.LastWriteTime = $file.LastWriteTime
        $target = $entry.Open()
        $source = [System.IO.File]::OpenRead($file.FullName)
        try { $source.CopyTo($target) } finally { $source.Dispose(); $target.Dispose() }
    }
}
finally { $archive.Dispose(); $zipStream.Dispose() }

# ZIP открывается и содержит ровно опубликованные файлы того же размера.
$zip = [System.IO.Compression.ZipFile]::OpenRead($ZipPath)
try {
    $entries = @{}
    foreach ($entry in $zip.Entries) {
        if ($entry.FullName.Contains('\')) { Fail "ZIP entry uses a backslash: $($entry.FullName)" }
        if ($entry.Name) { $entries[$entry.FullName.Replace('/', '\')] = $entry.Length }
    }
}
finally { $zip.Dispose() }
foreach ($file in $files) {
    $key = "$Name\" + $file.FullName.Substring($PublishDir.Length + 1)
    if (-not $entries.ContainsKey($key)) { Fail "ZIP is missing $key" }
    if ($entries[$key] -ne $file.Length) { Fail "ZIP entry size differs: $key" }
}
if ($entries.Count -ne $files.Count) { Fail "ZIP has $($entries.Count) files, publish folder has $($files.Count)" }
Write-Host ("OK: {0} ({1:N1} MB), {2} files, identical to the publish folder" -f (Split-Path $ZipPath -Leaf), ((Get-Item $ZipPath).Length / 1MB), $entries.Count)

if (-not $SkipLaunchTest) {
    Write-Step 'Launch test (extracted ZIP)'
    $extractRoot = Join-Path $Artifacts 'zip-test'
    Reset-Folder $extractRoot
    [System.IO.Compression.ZipFile]::ExtractToDirectory($ZipPath, $extractRoot)
    Test-Launch (Join-Path $extractRoot $Name) 'App from ZIP'
    Remove-Item -LiteralPath $extractRoot -Recurse -Force
}

# --- 6. Установщик (только если Inno Setup уже установлен и запрошен) ------------------------------------------------
if ($BuildInstaller) {
    Write-Step 'Installer (Inno Setup)'
    $iscc = @(
        (Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe'),
        (Join-Path $env:ProgramFiles 'Inno Setup 6\ISCC.exe'),
        (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe')
    ) | Where-Object { Test-Path $_ } | Select-Object -First 1
    if (-not $iscc) { Fail 'Inno Setup 6 (ISCC.exe) is not installed; the installer was not built' }
    Invoke-Checked $iscc @("/DAppVersion=$Version", "/DPublishDir=$PublishDir", "/O$DistDir", $IssFile)
}
else {
    Write-Host ''
    Write-Host 'Installer skipped (use -BuildInstaller when Inno Setup 6 is installed).'
}

# --- 7. SHA256SUMS.txt ------------------------------------------------------------------------------------------------
Write-Step 'SHA256 checksums'
$distFiles = @(Get-ChildItem $DistDir -File | Where-Object { $_.Name -ne 'SHA256SUMS.txt' } | Sort-Object Name)
$lines = foreach ($file in $distFiles) { '{0}  {1}' -f (Get-FileHash $file.FullName -Algorithm SHA256).Hash.ToLowerInvariant(), $file.Name }
[System.IO.File]::WriteAllLines($SumsPath, [string[]]$lines, (New-Object System.Text.UTF8Encoding $false))

# Контроль: суммы в файле совпадают с фактическими файлами.
foreach ($line in [System.IO.File]::ReadAllLines($SumsPath)) {
    $hash, $fileName = $line -split '  ', 2
    $actual = (Get-FileHash (Join-Path $DistDir $fileName) -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($actual -ne $hash) { Fail "SHA256 mismatch for $fileName" }
    Write-Host "OK: $hash  $fileName"
}

Write-Step 'Done'
Write-Host "EXE:     $($exe.FullName)"
Write-Host ("Publish: {0} ({1} files, {2:N1} MB)" -f $PublishDir, $files.Count, ($publishBytes / 1MB))
Get-ChildItem $DistDir -File | ForEach-Object { Write-Host ("Dist:    {0} ({1:N1} MB)" -f $_.FullName, ($_.Length / 1MB)) }
