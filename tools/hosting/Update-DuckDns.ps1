<#
.SYNOPSIS
  Points a DuckDNS name at this home connection's public IP.

.DESCRIPTION
  The IP is asked from the router over UPnP (GetExternalIPAddress), so the result is right even
  while a VPN carries this PC's traffic (DuckDNS's own detection would record the VPN's address).
  Falls back to DuckDNS detection only when no VPN route is active.

  The name and token are read from %LOCALAPPDATA%\CinemaServer (duckdns-domain.txt and
  duckdns-token.txt), a folder only your Windows account can open. Nothing secret is kept in the
  project. Run it once by hand; Install-CinemaServer.ps1 can schedule it every 5 minutes.
#>
[CmdletBinding()]
param(
    [string]$ConfigDir = (Join-Path $env:LOCALAPPDATA 'CinemaServer')
)
$ErrorActionPreference = 'Stop'

. (Join-Path $PSScriptRoot 'CinemaUpnp.ps1')

function Get-RouterPublicIp {
    $gateway = Find-UpnpGateway
    if (-not $gateway) { return $null }
    return Get-UpnpExternalIp $gateway
}

$domainFile = Join-Path $ConfigDir 'duckdns-domain.txt'
$tokenFile = Join-Path $ConfigDir 'duckdns-token.txt'
if (-not (Test-Path $domainFile) -or -not (Test-Path $tokenFile)) { throw "Put the DuckDNS name (without .duckdns.org) in $domainFile and the token in $tokenFile." }
$domain = (Get-Content $domainFile -Raw).Trim()
$token = (Get-Content $tokenFile -Raw).Trim()
if ($domain -notmatch '^[a-z0-9-]{1,63}$') { throw "duckdns-domain.txt should hold just the name, e.g. 'myname' for myname.duckdns.org." }
if ($token -notmatch '^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$') { throw 'duckdns-token.txt does not look like a DuckDNS token.' }

$ip = Get-RouterPublicIp
if (-not $ip) {
    $vpn = Get-NetAdapter | Where-Object { $_.Status -eq 'Up' -and $_.InterfaceDescription -match 'Tunnel|VPN|WireGuard|TAP|Wintun|NordLynx' }
    if ($vpn) { throw "The router did not report its address (UPnP off?) and a VPN is active ($($vpn.Name)): DuckDNS would record the VPN's address. Turn the VPN off and run this again." }
}

$url = "https://www.duckdns.org/update?domains=$domain&token=$token" + $(if ($ip) { "&ip=$ip" } else { '' })
$content = (Invoke-WebRequest -UseBasicParsing $url -TimeoutSec 15).Content
if ($content -is [byte[]]) { $content = [Text.Encoding]::ASCII.GetString($content) } # PowerShell 5.1 with text/plain
$answer = "$content".Trim()
$stamp = Get-Date -Format 'yyyy-MM-dd HH:mm:ss'
$line = "$stamp $domain.duckdns.org -> $(if ($ip) { $ip } else { '(detected by DuckDNS)' }): $answer"
Add-Content -Path (Join-Path $ConfigDir 'duckdns.log') -Value $line
if ($answer -ne 'OK') { throw "DuckDNS answered '$answer' (KO = wrong name or token)." }
Write-Output $line
