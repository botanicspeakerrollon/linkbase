# Many people searching at once through real Blazor Server circuits, against a running app. See "Many circuits at once" in
# docs/performance.md. Reads only, but it does load the app and its database, so point it at a copy (scripts/circuit-load-rig.sh
# builds one), not at the real logbook.
#
#   scripts/circuit-load-test.ps1 -Url http://127.0.0.1:8081
#   scripts/circuit-load-test.ps1 -Url http://127.0.0.1:8081 -Users 100,200,300 -Seconds 60 -Interval 10000
#
# The app must be on the demo identity (Security:Identity=demo), which is how the test signs in, or pass -Cookie with the
# cookies of a signed-in session. -Containers names Docker containers whose CPU and memory are sampled during each level.
param(
    [Parameter(Mandatory)] [string] $Url,
    [int[]] $Users = @(10),
    # How long each level searches for once everyone has connected.
    [int] $Seconds = 60,
    # How long the people take to arrive, spread evenly.
    [int] $Ramp = 20,
    # One search per person every this many milliseconds.
    [int] $Interval = 10000,
    [string] $Model = "archimate",
    [string] $User = "guest",
    # Words typed into the search box, comma separated. The default suits the ArchiMate example.
    [string] $Terms = "",
    [string] $Cookie = "",
    [string[]] $Containers = @(),
    [string] $Report = "circuit-load.md",
    # Print every call between the app and the client, for one circuit.
    [switch] $Trace
)

$ErrorActionPreference = "Stop"
$env:LINKBASE_CIRCUIT_URL = $Url
$env:LINKBASE_CIRCUIT_USERS = $Users -join ","
$env:LINKBASE_CIRCUIT_SECONDS = $Seconds
$env:LINKBASE_CIRCUIT_RAMP_SECONDS = $Ramp
$env:LINKBASE_CIRCUIT_INTERVAL_MS = $Interval
$env:LINKBASE_CIRCUIT_MODEL = $Model
$env:LINKBASE_CIRCUIT_USER = $User
$env:LINKBASE_CIRCUIT_TERMS = $Terms
$env:LINKBASE_CIRCUIT_COOKIE = $Cookie
$env:LINKBASE_CIRCUIT_CONTAINERS = $Containers -join ","
$env:LINKBASE_CIRCUIT_REPORT = if ([System.IO.Path]::IsPathRooted($Report)) { $Report } else { Join-Path (Get-Location) $Report }
if ($Trace) { $env:LINKBASE_CIRCUIT_TRACE = "1" }

dotnet test -c Release --filter "FullyQualifiedName~CircuitLoadTests" --logger "console;verbosity=normal"
if ($LASTEXITCODE -eq 0) { Write-Host "Report: $env:LINKBASE_CIRCUIT_REPORT" }
exit $LASTEXITCODE
