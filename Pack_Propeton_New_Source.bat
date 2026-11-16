@echo off
setlocal
rem Propeton Next - source-only ZIP collector for Windows 10/11.
rem Put this BAT in D:\pimakina, or run it from elsewhere to use D:\pimakina.
rem Does not modify project files, connect to PLC, or execute project programs.
set "PACK_BATCH_FILE=%~f0"
set "PACK_ROOT=%~dp0"
powershell.exe -NoProfile -ExecutionPolicy Bypass -Command "$b=[System.IO.File]::ReadAllText($env:PACK_BATCH_FILE); $m='# ===BEGIN_PS1==='; $i=$b.LastIndexOf($m); if($i -lt 0){throw 'Missing embedded PowerShell payload'}; & ([ScriptBlock]::Create($b.Substring($i+$m.Length)))"
set "RC=%ERRORLEVEL%"
echo.
if not "%RC%"=="0" echo ERROR: Source packaging failed. Exit code: %RC%
pause
exit /b %RC%
# ===BEGIN_PS1===
$ErrorActionPreference = 'Stop'
$stage = $null
try {
    $root = $env:PACK_ROOT
    if (-not (Test-Path -LiteralPath (Join-Path $root 'src') -PathType Container)) {
        $root = 'D:\pimakina'
    }
    if (-not (Test-Path -LiteralPath (Join-Path $root 'src') -PathType Container)) {
        throw 'Cannot find the new project. Put this BAT inside D:\pimakina (next to src) or ensure D:\pimakina\src exists.'
    }
    $root = [System.IO.Path]::GetFullPath($root).TrimEnd('\')

    # ONLY the new project's source/config/build instructions; never old Probeton or PLC data.
    $includedFolders = @('src','tests','scripts','tools','installer','config','docs','assets')
    $rootFiles = @(
        '.gitignore','.editorconfig','Directory.Build.props','Directory.Build.targets',
        'Directory.Packages.props','global.json','NuGet.Config','packages.lock.json',
        'README_AR.md','README.md','MASTER_IMPLEMENTATION_PROMPT_AR.md'
    )
    $extensions = @(
        '.cs','.csproj','.xaml','.sln','.slnx','.props','.targets','.resx',
        '.sql','.json','.xml','.config','.yml','.yaml','.md','.txt',
        '.ps1','.psm1','.bat','.cmd','.svg','.png','.jpg','.jpeg','.ico','.bmp','.webp'
    )
    $excludeDirectoryNames = @(
        'bin','obj','.vs','.git','.idea','node_modules','packages','vendor',
        'Debug','Release','publish','dist','build','TestResults','coverage',
        '.cache','.venv','venv','__pycache__','analysis-output','artifacts',
        'legacy-reference','PLC_Exports','Probeton','propeton'
    )
    $excludedFileNames = @(
        '.env','appsettings.json','appsettings.Development.json',
        'appsettings.Production.json','launchSettings.json'
    )
    $maxFileBytes = 15MB
    $files = New-Object 'System.Collections.Generic.List[System.IO.FileInfo]'

    foreach ($folder in $includedFolders) {
        $dir = Join-Path $root $folder
        if (-not (Test-Path -LiteralPath $dir -PathType Container)) { continue }
        foreach ($file in (Get-ChildItem -LiteralPath $dir -File -Recurse -Force -ErrorAction Stop)) {
            $rel = $file.FullName.Substring($root.Length).TrimStart('\','/')
            $parts = $rel -split '[\\/]'
            $exclude = $false
            foreach ($part in $parts[0..($parts.Length - 2)]) {
                if ($excludeDirectoryNames -contains $part) { $exclude = $true; break }
            }
            if ($exclude) { continue }
            if ($file.Attributes -band [System.IO.FileAttributes]::ReparsePoint) { continue }
            if ($file.Length -gt $maxFileBytes) { continue }
            if ($extensions -notcontains $file.Extension.ToLowerInvariant()) { continue }
            if ($excludedFileNames -contains $file.Name) { continue }
            if ($file.Name -match '(?i)(^\.env($|\.)|(^|[._-])(secret|secrets|password|credentials|privatekey|api[-_]?key|token)([._-]|$))') { continue }
            if ($file.Name -match '(?i)^appsettings\.(?!example\.|sample\.|template\.).*\.json$') { continue }
            $files.Add($file)
        }
    }
    foreach ($name in $rootFiles) {
        $filePath = Join-Path $root $name
        if (Test-Path -LiteralPath $filePath -PathType Leaf) {
            $f = Get-Item -LiteralPath $filePath
            if ($f.Length -le $maxFileBytes) { $files.Add($f) }
        }
    }
    foreach ($f in (Get-ChildItem -LiteralPath $root -File -Force)) {
        if ($f.Extension.ToLowerInvariant() -in @('.sln','.slnx','.csproj','.props','.targets')) {
            if ($f.Length -le $maxFileBytes) { $files.Add($f) }
        }
    }
    $files = @($files | Sort-Object -Property FullName -Unique)
    if ($files.Count -eq 0) { throw 'No source files found. Check the src folder.' }

    $desktop = [Environment]::GetFolderPath('DesktopDirectory')
    if (-not $desktop) { $desktop = Join-Path $env:USERPROFILE 'Desktop' }
    $timestamp = Get-Date -Format 'yyyyMMdd_HHmmss'
    $zipPath = Join-Path $desktop ("Propeton_Next_Source_$timestamp.zip")
    $stage = Join-Path ([IO.Path]::GetTempPath()) ("Propeton_Source_" + [guid]::NewGuid().ToString('N'))
    [void](New-Item -ItemType Directory -Path $stage -Force)

    $manifest = New-Object 'System.Collections.Generic.List[string]'
    $manifest.Add("SHA256`tBYTES`tRELATIVE_PATH")
    foreach ($f in $files) {
        $rel = $f.FullName.Substring($root.Length).TrimStart('\','/')
        $dest = Join-Path $stage $rel
        $destDir = Split-Path -Parent $dest
        if (-not (Test-Path -LiteralPath $destDir)) { [void](New-Item -Path $destDir -ItemType Directory -Force) }
        Copy-Item -LiteralPath $f.FullName -Destination $dest -Force
        $sha = (Get-FileHash -LiteralPath $f.FullName -Algorithm SHA256).Hash
        $manifest.Add("$sha`t$($f.Length)`t$rel")
    }
    [System.IO.File]::WriteAllLines((Join-Path $stage 'SOURCE_MANIFEST_SHA256.tsv'), $manifest, [Text.Encoding]::UTF8)
    [System.IO.File]::WriteAllText((Join-Path $stage 'PACKAGE_SCOPE.txt'), @'
Propeton Next - NEW SOURCE CODE ONLY
Included: WPF/C# code, solution/project files, scripts, SQL schemas, tests, docs, selected configuration templates, lightweight UI assets.
Excluded: original Probeton application, PLC exports, legacy reference, compiled binaries, database records, analysis artifacts, cache, and obvious secrets.
Notice: Review source/config contents for hardcoded credentials BEFORE sharing. This collector does not inspect file contents for secrets.
This package does not execute the app or communicate with the PLC.
'@, [Text.Encoding]::UTF8)

    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [System.IO.Compression.ZipFile]::CreateFromDirectory($stage, $zipPath, [System.IO.Compression.CompressionLevel]::Optimal, $false)
    $zip = Get-Item -LiteralPath $zipPath
    if ($zip.Length -le 0) { throw 'Created ZIP appears empty.' }
    Write-Host ''
    Write-Host ('SUCCESS: ' + $files.Count + ' source files packaged.') -ForegroundColor Green
    Write-Host ('ZIP: ' + $zipPath) -ForegroundColor Green
    Write-Host ('Size: ' + [math]::Round($zip.Length / 1MB, 2) + ' MB')
    Write-Host 'Excluded: Probeton, PLC_Exports, legacy-reference, data files, EXE/DLL, build folders, known secret names.'
    Write-Host 'IMPORTANT: Review the ZIP for embedded credentials before uploading.' -ForegroundColor Yellow
}
catch {
    Write-Host ('ERROR: ' + $_.Exception.Message) -ForegroundColor Red
    exit 1
}
finally {
    if ($stage -and (Test-Path -LiteralPath $stage)) {
        Remove-Item -LiteralPath $stage -Recurse -Force -ErrorAction SilentlyContinue
    }
}
