<#
.SYNOPSIS
  Runs the Cinema streaming server on this PC until you press Ctrl+C (Phase 4 M3).

.DESCRIPTION
  1. Asks the router (UPnP) for the public IP and points the DuckDNS name at it.
  2. Asks the router to forward TCP 443, TCP 7881 and UDP 7882 to this PC, only while the server runs.
  3. Starts LiveKit (own keys, not --dev) and Caddy (TLS for wss://<name>.duckdns.org).
  4. On Ctrl+C or if either program stops: stops both and removes the router forwards.

  Your own game connects to ws://127.0.0.1:7880 (Cinema: Settings -> "Use this PC's Cinema server");
  guests use the wss:// address in the invites you make.

  A VPN that carries all of this PC's traffic breaks hosting (replies would leave through the VPN):
  disconnect it, or exclude livekit-server.exe and caddy.exe with the VPN's split tunnelling.
#>
[CmdletBinding()]
param([string]$ConfigDir = (Join-Path $env:LOCALAPPDATA 'CinemaServer'))
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'CinemaUpnp.ps1')

$keys = Join-Path $ConfigDir 'livekit-keys.yaml'
$caddyfile = Join-Path $ConfigDir 'Caddyfile'
$caddyExeFile = Join-Path $ConfigDir 'caddy-exe.txt'
$exeFile = Join-Path $ConfigDir 'livekit-exe.txt'
foreach ($f in $keys, $caddyfile, $caddyExeFile, $exeFile) { if (-not (Test-Path $f)) { throw "Missing ${f}: run Install-CinemaServer.ps1 first." } }
$liveKitExe = (Get-Content $exeFile -Raw).Trim()
$caddyExe = (Get-Content $caddyExeFile -Raw).Trim()
$domain = (Get-Content (Join-Path $ConfigDir 'duckdns-domain.txt') -Raw).Trim()

$vpnRoute = (Find-NetRoute -RemoteIPAddress 1.1.1.1 | Select-Object -Last 1).InterfaceAlias
$vpn = Get-NetAdapter -Name $vpnRoute -ErrorAction SilentlyContinue | Where-Object { $_.InterfaceDescription -match 'Tunnel|VPN|WireGuard|TAP|Wintun|NordLynx' }
if ($vpn) {
    Write-Warning "Internet traffic goes through the VPN ($($vpn.Name)). Guests will not reach this server unless livekit-server.exe and caddy.exe are excluded from it (split tunnelling) or the VPN is off."
}

$gateway = Find-UpnpGateway
if (-not $gateway) { throw 'The router did not answer over UPnP. Turn UPnP on in the router, or forward TCP 443, TCP 7881 and UDP 7882 to this PC by hand and edit this script.' }
$publicIp = Get-UpnpExternalIp $gateway
Write-Output "Router: $($gateway.Router); public IP $publicIp; this PC $($gateway.LocalIp)"
& (Join-Path $PSScriptRoot 'Update-DuckDns.ps1') -ConfigDir $ConfigDir

# LiveKit config for this run: the public IP is advertised to guests; loopback for this PC's own game.
# stun_servers (A126): guests are told to ask only their own PC for their internet address, where nothing answers.
# Without it LiveKit sends them to Twilio's and Google's servers. Never put this server's own address there.
# The keys go inline: LiveKit refuses a key_file whose Unix-style permissions it can't confirm, which on
# Windows is every file. This file stays in the private folder like the keys file.
$runtime = Join-Path $ConfigDir 'livekit.yaml'
@"
port: 7880
bind_addresses:
  - 127.0.0.1
rtc:
  tcp_port: 7881
  udp_port: 7882
  use_external_ip: false
  node_ip: $publicIp
  enable_loopback_candidate: true
  stun_servers:
    - 127.0.0.1:9
keys:
  $((Get-Content $keys | Where-Object { $_ -match '^\s*[A-Za-z0-9]+:\s*\S+' } | Select-Object -First 1).Trim())
logging:
  level: info
"@ | Set-Content -Path $runtime -Encoding ascii

$forwards = @(@{ Port = 443; Protocol = 'TCP' }, @{ Port = 7881; Protocol = 'TCP' }, @{ Port = 7882; Protocol = 'UDP' })
$liveKit = $null
$caddy = $null
try {
    foreach ($f in $forwards) { Add-UpnpPortMapping $gateway $f.Port $f.Protocol 'Cinema server' }
    Write-Output 'Router forwards added: TCP 443, TCP 7881, UDP 7882 (removed again when the server stops).'

    $liveKit = Start-Process -FilePath $liveKitExe -ArgumentList @('--config', "`"$runtime`"") -PassThru -NoNewWindow `
        -RedirectStandardOutput (Join-Path $ConfigDir 'livekit.out.log') -RedirectStandardError (Join-Path $ConfigDir 'livekit.log')
    $caddy = Start-Process -FilePath $caddyExe -ArgumentList @('run', '--config', "`"$caddyfile`"", '--adapter', 'caddyfile') -PassThru -NoNewWindow `
        -RedirectStandardOutput (Join-Path $ConfigDir 'caddy.out.log') -RedirectStandardError (Join-Path $ConfigDir 'caddy.log')
    Write-Output "Server running: guests use wss://$domain.duckdns.org, this PC uses ws://127.0.0.1:7880. Press Ctrl+C to stop."
    $stopFlag = Join-Path $ConfigDir 'stop.flag'
    Remove-Item $stopFlag -ErrorAction SilentlyContinue
    while (-not $liveKit.HasExited -and -not $caddy.HasExited -and -not (Test-Path $stopFlag)) { Start-Sleep -Seconds 2 }
    if (Test-Path $stopFlag) { Remove-Item $stopFlag; Write-Output 'Stop requested (Stop-CinemaServer.ps1).' }
    if ($liveKit.HasExited) { Write-Warning "LiveKit stopped (exit $($liveKit.ExitCode)); see livekit.log." }
    if ($caddy.HasExited) { Write-Warning "Caddy stopped (exit $($caddy.ExitCode)); see caddy.log." }
}
finally {
    foreach ($p in $liveKit, $caddy) { if ($p -and -not $p.HasExited) { Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue } }
    foreach ($f in $forwards) { Remove-UpnpPortMapping $gateway $f.Port $f.Protocol }
    Write-Output 'Server stopped; router forwards removed.'
}
