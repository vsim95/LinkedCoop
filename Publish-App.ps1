<#
.SYNOPSIS
  Builds the LinkedCoop app and every game mod, packs them the way a release needs them, and installs them on this PC.

.DESCRIPTION
  Output, in the "dist" folder:
    LinkedCoop-win-x64.zip        the app (attach to a version release, e.g. v1.2.0)
    mods\<game>-<version>.zip     one per game (attach to the release named "mods")
  It also rewrites catalog.json, the list of supported games the app reads from GitHub, and GAMES.md, the same list as a page.
  Committing catalog.json is what makes a new or updated mod visible to everyone, so upload the zips first.

  Each game's mod is built against that game's own code, so the game must be installed, and it must have been
  started once through the app (that creates the linked game folder the build reads from).
#>
param([switch]$NoInstall)
$ErrorActionPreference = 'Stop'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$repo = 'vsim95/LinkedCoop'
$root = $PSScriptRoot
$dist = Join-Path $root 'dist'
$linkedHome = Join-Path $env:USERPROFILE 'LinkedCoop'
if (Test-Path $dist) { Remove-Item $dist -Recurse -Force }
New-Item -ItemType Directory -Force (Join-Path $dist 'mods') | Out-Null

# ---- The game mods ----
dotnet build -c Release -nologo -v q (Join-Path $root 'plugin\LinkedCoop.BambooRonin')
if ($LASTEXITCODE -ne 0) { throw 'The Bamboo Ronin mod did not build.' }

# Carpet Cleaning Simulator: its Steam folder has a Japanese name, so it is found by what is inside it.
$steamCommon = Join-Path ${env:ProgramFiles(x86)} 'Steam\steamapps\common'
$carpetManaged = Get-ChildItem $steamCommon -Directory -ErrorAction SilentlyContinue |
    ForEach-Object { Join-Path $_.FullName 'SteamBuild\Carpet_Data\Managed' } | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $carpetManaged) { $carpetManaged = Join-Path $linkedHome 'CarpetCleaning\Carpet_Data\Managed' }
dotnet build -c Release -nologo -v q "-p:Managed=$carpetManaged" (Join-Path $root 'plugin\LinkedCoop.Carpet')
if ($LASTEXITCODE -ne 0) { throw 'The Carpet Cleaning Simulator mod did not build.' }

$landscaperManaged = Join-Path $steamCommon 'Landscaper Simulator\Landscaper Simulator_Data\Managed'
if (-not (Test-Path $landscaperManaged)) { $landscaperManaged = Join-Path $linkedHome 'LandscaperSimulator\Landscaper Simulator_Data\Managed' }
dotnet build -c Release -nologo -v q "-p:Managed=$landscaperManaged" (Join-Path $root 'plugin\LinkedCoop.Landscaper')
if ($LASTEXITCODE -ne 0) { throw 'The Landscaper Simulator mod did not build.' }

# Scritchy Scratchy is an IL2CPP game: its mod is built against what BepInEx 6 made in the linked folder's BepInEx\interop.
$scritchyLoader = Join-Path $linkedHome 'ScritchyScratchy\BepInEx'
dotnet build -c Release -nologo -v q "-p:BepInExRoot=$scritchyLoader" (Join-Path $root 'plugin\LinkedCoop.Scritchy')
if ($LASTEXITCODE -ne 0) { throw 'The Scritchy Scratchy mod did not build.' }

# ForgeTax is IL2CPP as well, on a newer BepInEx 6; same idea.
$forgeLoader = Join-Path $linkedHome 'ForgeTax\BepInEx'
dotnet build -c Release -nologo -v q "-p:BepInExRoot=$forgeLoader" (Join-Path $root 'plugin\LinkedCoop.ForgeTax')
if ($LASTEXITCODE -ne 0) { throw 'The ForgeTax mod did not build.' }

Add-Type -AssemblyName System.IO.Compression.FileSystem
# A mod version that is already released keeps its released download, so rebuilding does not change what the list points to.
# "Released" is the list as last committed: the copy in this folder also holds versions that were only built here,
# and every rebuild of those makes a different zip.
$catalogFile = Join-Path $root 'catalog.json'
$released = @()
$committed = $null
try { $committed = (& git -C $root show HEAD:catalog.json 2>$null) -join "`n" } catch { }
if ($LASTEXITCODE -eq 0 -and $committed) { $released = @(($committed | ConvertFrom-Json).games) }
elseif (Test-Path $catalogFile) { $released = @((Get-Content $catalogFile -Raw -Encoding UTF8 | ConvertFrom-Json).games) }
$games = @()
foreach ($folder in Get-ChildItem (Join-Path $root 'mods') -Directory) {
    $info = Get-Content (Join-Path $folder.FullName 'game.json') -Raw -Encoding UTF8 | ConvertFrom-Json
    $project = [IO.Path]::GetFileNameWithoutExtension($info.plugin)
    $stage = Join-Path $dist "stage\$($folder.Name)"
    New-Item -ItemType Directory -Force $stage | Out-Null
    # Everything in the game's mods folder goes into the zip as it is: game.json, and any ready-made files of extra mods.
    Copy-Item (Join-Path $folder.FullName '*') $stage -Recurse -Force
    # The files game.json lists that are not there already are built ones, taken from the co-op mod's build output.
    $listed = @($info.plugin)
    if ($info.files) { $listed += @($info.files | ForEach-Object { $_.from }) }
    if ($info.mods) { $listed += @($info.mods | ForEach-Object { $_.files } | ForEach-Object { $_.from }) }
    foreach ($name in $listed | Where-Object { $_ } | Select-Object -Unique) {
        $target = Join-Path $stage $name
        if (Test-Path $target) { continue }
        $built = Join-Path $root "plugin\$project\bin\Release\$name"
        if (-not (Test-Path $built)) { throw "$($folder.Name): game.json lists $name, which is neither in mods\$($folder.Name) nor in the build output." }
        New-Item -ItemType Directory -Force (Split-Path $target) | Out-Null
        Copy-Item $built $target
    }
    $zipName = "$($folder.Name)-$($info.version).zip"
    $zip = Join-Path $dist "mods\$zipName"
    [IO.Compression.ZipFile]::CreateFromDirectory($stage, $zip)
    $same = $released | Where-Object { $_.id -eq $folder.Name -and $_.version -eq $info.version } | Select-Object -First 1
    $games += [ordered]@{
        id           = $folder.Name
        name         = $info.name
        steamAppId   = $info.steamAppId
        version      = $info.version
        testedBuilds = @($info.testedBuilds)
        minApp       = $info.minApp
        loader       = if ($info.loader) { $info.loader } else { 'bepinex5' }
        url          = "https://github.com/$repo/releases/download/mods/$zipName"
        sha256       = if ($same) { $same.sha256 } else { (Get-FileHash $zip -Algorithm SHA256).Hash }
        size         = if ($same) { $same.size } else { (Get-Item $zip).Length }
        shares       = $info.shares
    }
}
$catalog = [ordered]@{ games = $games } | ConvertTo-Json -Depth 5
[IO.File]::WriteAllText($catalogFile, $catalog + "`n", (New-Object Text.UTF8Encoding $false))

# The same list as a page people can read on GitHub.
$page = @('# Supported games', '', "$($games.Count) games so far, in alphabetical order.", '', '| Game | What you share |', '| --- | --- |')
$page += $games | Sort-Object { $_.name } | ForEach-Object { "| [$($_.name)](https://store.steampowered.com/app/$($_.steamAppId)) | $($_.shares) |" }
[IO.File]::WriteAllText((Join-Path $root 'GAMES.md'), ($page -join "`n") + "`n", (New-Object Text.UTF8Encoding $false))

# ---- The app ----
$appOut = Join-Path $dist 'app'
# One file with .NET inside it, so nothing has to be installed first.
dotnet publish -c Release -nologo -v q -r win-x64 --self-contained true -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o $appOut (Join-Path $root 'launcher\LinkedCoop.Launcher')
if ($LASTEXITCODE -ne 0) { throw 'The app did not build.' }
Copy-Item (Join-Path $root 'LICENSE') $appOut
[IO.Compression.ZipFile]::CreateFromDirectory($appOut, (Join-Path $dist 'LinkedCoop-win-x64.zip'))

"Built: dist\LinkedCoop-win-x64.zip and $($games.Count) mod(s) in dist\mods"
if ($NoInstall) { return }

# ---- Install on this PC ----
$app = Join-Path $linkedHome 'app'
New-Item -ItemType Directory -Force $app | Out-Null
Copy-Item (Join-Path $appOut '*') $app -Recurse -Force
foreach ($old in 'games', 'loaders') {
    # Where earlier versions of the app kept the mods and the mod loader.
    $path = Join-Path $app $old
    if (Test-Path $path) { Remove-Item $path -Recurse -Force }
}
foreach ($game in $games) {
    $target = Join-Path $linkedHome "mods\$($game.id)"
    New-Item -ItemType Directory -Force $target | Out-Null
    Copy-Item (Join-Path $dist "stage\$($game.id)\*") $target -Recurse -Force
}
$loader = Get-ChildItem (Join-Path $root 'downloads\bepinex') -Filter 'BepInEx_win_x64_*.zip' -ErrorAction SilentlyContinue | Select-Object -First 1
if ($loader) {
    New-Item -ItemType Directory -Force (Join-Path $linkedHome 'loaders') | Out-Null
    Copy-Item $loader.FullName (Join-Path $linkedHome 'loaders') -Force
}

$desktop = [Environment]::GetFolderPath('Desktop')
$oldShortcut = Join-Path $desktop 'Linked Co-op.lnk'
if (Test-Path $oldShortcut) { Remove-Item $oldShortcut -Force }
$shortcutPath = Join-Path $desktop 'LinkedCoop.lnk'
$shortcut = (New-Object -ComObject WScript.Shell).CreateShortcut($shortcutPath)
$shortcut.TargetPath = Join-Path $app 'LinkedCoop.exe'
$shortcut.WorkingDirectory = $app
# The icon as its own file: Windows keeps showing a program's old icon from its cache after the program changes.
Copy-Item (Join-Path $root 'launcher\LinkedCoop.Launcher\app.ico') (Join-Path $app 'LinkedCoop.ico') -Force
$shortcut.IconLocation = (Join-Path $app 'LinkedCoop.ico') + ',0'
$shortcut.Description = 'Play single-player games together on one PC'
$shortcut.Save()

"Installed to $app"
