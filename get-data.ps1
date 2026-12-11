# Downloads BIRD's revised dev set (released 6 Nov 2025) and its SQLite databases into data/.
# BIRD is licensed CC BY-SA 4.0: https://bird-bench.github.io
# Safe to run again: whatever is already there is kept.
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$data = Join-Path $PSScriptRoot 'data'
New-Item -ItemType Directory -Force $data | Out-Null

# Pinned to one dataset revision, so the numbers always refer to the same questions.
$questions = Join-Path $data 'dev_20251106.json'
if (-not (Test-Path $questions)) {
    Write-Host 'Downloading the questions (1 MB)'
    Invoke-WebRequest 'https://huggingface.co/datasets/birdsql/bird_sql_dev_20251106/resolve/3c11fb193e5439b338e23677fa0aae11e8b85db9/data/dev_20251106-00000-of-00001.json' -OutFile $questions
}
if ((Get-Item $questions).Length -ne 946793) {
    throw "$questions is not the expected file (946793 bytes). Delete it and run again."
}

# The revised set's dataset card links this package for the databases. It is BIRD's Mini-Dev
# bundle, which carries the same 11 dev databases; only the databases are used from it.
$databases = Join-Path $data 'databases'
if (-not (Get-ChildItem $databases -Recurse -Filter *.sqlite -ErrorAction SilentlyContinue)) {
    $zip = Join-Path $data 'minidev_0703.zip'
    if (-not (Test-Path $zip) -or (Get-Item $zip).Length -lt 700MB) {
        Write-Host 'Downloading the databases (763 MB)'
        curl.exe -L --fail -o $zip 'https://drive.usercontent.google.com/download?id=13VLWIwpw5E3d5DUkMvzw7hvHE67a4XkG&export=download&confirm=t'
        if ($LASTEXITCODE -ne 0) { throw 'Download failed.' }
    }
    $stream = [System.IO.File]::OpenRead($zip)
    try { $head = @($stream.ReadByte(), $stream.ReadByte()) } finally { $stream.Dispose() }
    if ($head[0] -ne 0x50 -or $head[1] -ne 0x4B) {
        throw "$zip is not a zip file. Google Drive may have sent a web page instead; download it in a browser into data\ and run again."
    }
    Write-Host 'Unpacking'
    New-Item -ItemType Directory -Force $databases | Out-Null
    tar.exe -xf $zip -C $databases
    if ($LASTEXITCODE -ne 0) { throw 'Unpacking failed.' }
    Get-ChildItem $databases -Recurse -Filter *.zip | ForEach-Object {
        tar.exe -xf $_.FullName -C $_.DirectoryName
        if ($LASTEXITCODE -ne 0) { throw "Unpacking $($_.Name) failed." }
    }
}

$found = @(Get-ChildItem $databases -Recurse -Filter *.sqlite | Where-Object { $_.Name -notlike '._*' })
Write-Host "Questions and $($found.Count) database files ready in $data"
