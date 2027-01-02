param(
    [Parameter(Mandatory)][string]$Client,
    [ValidateSet('Projection','Queues','Rules','Lobby','Hosted','Invites','Pacing','Relay')][string[]]$Only = @('Projection','Queues'),
    [ValidatePattern('^ws://127\.0\.0\.1:[0-9]+$')][string]$RelayAddress
)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path "$PSScriptRoot\..\..").Path
$Client = (Resolve-Path -LiteralPath $Client).Path
. "$root\tools\layout.ps1"
$testClasses = "$root\forge\forge-gui-mtga\target\test-classes"
if ($Dist -or !(Test-Path -LiteralPath $testClasses -PathType Container)) {
    throw 'Build the matching Forge source checkout with test-compile before running Commander smoke tests.'
}
if ($Only -contains 'Relay' -and !$RelayAddress) { throw 'Relay smoke requires a loopback Worker address.' }
$run = (New-Item -ItemType Directory -Force "$root\tools\verify-out\commander-$([Guid]::NewGuid().ToString('N'))").FullName
$cp = "$testClasses;$ServerCp"
$tests = @{
    Projection = 'forge.mtga.forge.CommanderProjectionFixture'
    Queues = 'forge.mtga.fd.QueueCheck'
    Rules = 'forge.mtga.forge.CommanderRulesFixture'
    Lobby = 'forge.mtga.peer.CommanderLobbyFixture'
    Hosted = 'forge.mtga.forge.HostedLifecycleFixture'
    Invites = 'forge.mtga.peer.CommanderFriendInvitesFixture'
    Pacing = 'forge.mtga.forge.AiPacingFixture'
    Relay = 'forge.mtga.peer.CommanderRelaySmoke'
}
$previousAppData = $env:APPDATA
$previousLocalAppData = $env:LOCALAPPDATA
Push-Location $GuiDir
try {
    $env:APPDATA = $run
    $env:LOCALAPPDATA = $run
    foreach ($test in $Only) {
        $arguments = @(switch ($test) {
            'Queues' { $Client }
            'Invites' { if ($RelayAddress) { $GuiDir; $Client; $RelayAddress } }
            'Lobby' { $GuiDir; $Client; if ($RelayAddress) { $RelayAddress } }
            'Relay' { $GuiDir; $Client; $RelayAddress }
            default { $GuiDir; $Client }
        })
        & $JavaExe '-Xmx2g' "-Djava.io.tmpdir=$run" '-cp' $cp $tests[$test] @arguments
        if ($LASTEXITCODE -ne 0) { throw "$test failed (exit $LASTEXITCODE)." }
    }
} finally {
    $env:APPDATA = $previousAppData
    $env:LOCALAPPDATA = $previousLocalAppData
    Pop-Location
}
