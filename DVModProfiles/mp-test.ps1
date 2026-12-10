# Runs a multiplayer host and client side by side on one PC, to test sharing the host's mod settings.
#
# The client is a second copy of the game, so that each has its own Mods folder: applying the host's
# settings rewrites every mod's Settings.xml, which a shared folder would hand straight back to the
# host. Both run under the same Steam account, so join with the server browser's manual connect to
# 127.0.0.1 rather than through the list, which can't join a lobby you already own.
#
#   -Setup   Copy the game for the client (or refresh its game files after an update, leaving its
#            Mods folder alone) and give it its own Multiplayer identity and local-only profiles.
#   -Deploy  Build in Debug and copy the mod into both installs.
#   -Launch  Start both, windowed, each logging to build/mp-test.
#
# With no switches it does all three, skipping -Setup once the client copy exists.
param(
	[switch]$Setup,
	[switch]$Deploy,
	[switch]$Launch,
	[string]$ClientPath
)

Set-Location "$PSScriptRoot"

$modInfo = Get-Content -Raw -Path "info.json" | ConvertFrom-Json
$modId = $modInfo.Id

$ReferencePath = ([xml](Get-Content -Raw -Path "Directory.Build.targets")).Project.PropertyGroup.ReferencePath.Trim()
if (!$ReferencePath) { throw "Could not read ReferencePath from Directory.Build.targets." }
$GamePath = Split-Path -Parent (Split-Path -Parent $ReferencePath)
if (!$ClientPath) { $ClientPath = "$GamePath (MP client)" }

if (!$Setup -and !$Deploy -and !$Launch) {
	$Setup = !(Test-Path $ClientPath)
	$Deploy = $true
	$Launch = $true
}

function Set-XmlValue($path, $name, $value) {
	[xml]$xml = Get-Content -Raw -Path $path
	$node = $xml.Settings.SelectSingleNode($name)
	if (!$node) { $node = $xml.Settings.AppendChild($xml.CreateElement($name)) }
	$node.InnerText = $value
	$xml.Save($path)
}

if ($Setup) {
	if (Test-Path $ClientPath) {
		robocopy $GamePath $ClientPath /E /XD (Join-Path $GamePath "Mods") /NFL /NDL /NP | Out-Null
	} else {
		robocopy $GamePath $ClientPath /E /NFL /NDL /NP | Out-Null
	}
	if ($LASTEXITCODE -ge 8) { throw "Copying the game to $ClientPath failed (robocopy exit $LASTEXITCODE)." }

	# A different player in the host's save, with a name that's easy to spot
	$mpSettings = Join-Path $ClientPath "Mods/Multiplayer/Settings.xml"
	if (Test-Path $mpSettings) {
		Set-XmlValue $mpSettings "Username" "Client"
		Set-XmlValue $mpSettings "UseSteamName" "false"
		Set-XmlValue $mpSettings "Guid" ([guid]::NewGuid().ToString())
	}

	# Both copies share a Steam account, so keep the client's profiles out of the host's Steam Cloud
	$ourSettings = Join-Path $ClientPath "Mods/$modId/Settings.xml"
	if (Test-Path $ourSettings) {
		Set-XmlValue $ourSettings "useSteamCloud" "false"
	}

	Write-Host "Client copy ready at $ClientPath"
}

if ($Deploy) {
	dotnet build -c Debug "DVModProfiles.csproj"
	if ($LASTEXITCODE -ne 0) { throw "Build failed." }

	foreach ($install in $GamePath, $ClientPath) {
		$modDir = Join-Path $install "Mods/$modId"
		if (!(Test-Path $modDir)) { throw "Mod install dir not found: $modDir. Install the mod once, or run -Setup." }
		Copy-Item -Force -Path "build/$modId.dll","build/$modId.Multiplayer.dll" -Destination $modDir
		Copy-Item -Force -Path "info.json" -Destination $modDir
	}

	Write-Host "Deployed $modId (Debug) to both installs"
}

if ($Launch) {
	$logDir = New-Item -ItemType Directory -Force -Path "build/mp-test"
	foreach ($run in @{ Name = "host"; Path = $GamePath }, @{ Name = "client"; Path = $ClientPath }) {
		$log = Join-Path $logDir "$($run.Name).log"
		Start-Process -FilePath (Join-Path $run.Path "DerailValley.exe") -WorkingDirectory $run.Path `
			-ArgumentList "-screen-fullscreen", "0", "-screen-width", "1280", "-screen-height", "720", "-logFile", "`"$log`""
		Write-Host "Started $($run.Name), logging to $log"
	}
}
