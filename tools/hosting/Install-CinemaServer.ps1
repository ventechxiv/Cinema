<#
.SYNOPSIS
  One-time setup of a Cinema streaming server on this PC (Phase 4 M3: friends watch over the internet).

.DESCRIPTION
  Creates, in %LOCALAPPDATA%\CinemaServer (inside your user profile, private to you):
    - livekit-keys.yaml   a new random API key and secret (never shipped, never leaves this PC)
    - Caddyfile           Caddy terminates TLS for wss://<name>.duckdns.org and forwards to LiveKit
  Downloads Caddy from its GitHub release and checks it against the release's SHA-512 checksums.
  Adds Windows Firewall rules (inbound, for the two programs only):
    caddy.exe TCP 443, livekit-server.exe TCP 7881 + UDP 7882.
  The firewall step needs administrator rights; run this from an elevated PowerShell, or pass
  -SkipFirewall and add the rules yourself.

  Needs: duckdns-domain.txt and duckdns-token.txt in the same folder (see Update-DuckDns.ps1), and
  livekit-server.exe (SELF_HOSTING.md). Start the server with Start-CinemaServer.ps1.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string]$LiveKitExe,
    [string]$ConfigDir = (Join-Path $env:LOCALAPPDATA 'CinemaServer'),
    [string]$CaddyVersion = '2.11.9',
    [switch]$SkipFirewall
)
$ErrorActionPreference = 'Stop'
$LiveKitExe = (Resolve-Path $LiveKitExe).Path
New-Item -ItemType Directory -Force $ConfigDir | Out-Null
# The folder keeps the profile's own permissions (you, SYSTEM, administrators): it is inside your user profile,
# which already keeps it private, and the game (often started elevated by its launcher) must be able to read the keys.

$domain = (Get-Content (Join-Path $ConfigDir 'duckdns-domain.txt') -Raw).Trim()
if ($domain -notmatch '^[a-z0-9-]{1,63}$') { throw 'Put your DuckDNS name in duckdns-domain.txt first.' }

# 1. Keys: generated once, kept if they already exist.
$keysFile = Join-Path $ConfigDir 'livekit-keys.yaml'
if (-not (Test-Path $keysFile)) {
    $bytes = New-Object byte[] 32
    [Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes)
    $secret = [Convert]::ToBase64String($bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_')
    $idBytes = New-Object byte[] 6
    [Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($idBytes)
    $key = 'CINEMA' + ([BitConverter]::ToString($idBytes) -replace '-', '')
    Set-Content -Path $keysFile -Value "${key}: $secret" -Encoding ascii
    Write-Output "Created new server keys in $keysFile"
} else {
    Write-Output "Keeping the existing server keys in $keysFile"
}

# 2. Caddy (TLS for the public address).
# Next to livekit-server.exe (not in the private folder: VPN split-tunnelling pickers can't open that).
$caddyDir = Join-Path (Split-Path (Split-Path $LiveKitExe -Parent) -Parent) 'caddy'
$caddyExe = Join-Path $caddyDir 'caddy.exe'
if (-not (Test-Path $caddyExe)) {
    New-Item -ItemType Directory -Force $caddyDir | Out-Null
    $base = "https://github.com/caddyserver/caddy/releases/download/v$CaddyVersion"
    $zipName = "caddy_${CaddyVersion}_windows_amd64.zip"
    $zip = Join-Path $caddyDir $zipName
    $sums = Join-Path $caddyDir 'checksums.txt'
    Invoke-WebRequest -UseBasicParsing "$base/$zipName" -OutFile $zip
    Invoke-WebRequest -UseBasicParsing "$base/caddy_${CaddyVersion}_checksums.txt" -OutFile $sums
    $expected = (Select-String -Path $sums -Pattern ([regex]::Escape($zipName) + '$')).Line.Split(' ', [StringSplitOptions]::RemoveEmptyEntries)[0]
    $actual = (Get-FileHash $zip -Algorithm SHA512).Hash.ToLowerInvariant()
    if (-not $expected -or $actual -ne $expected.ToLowerInvariant()) { Remove-Item $zip; throw "Caddy download failed its checksum check; nothing was installed." }
    Expand-Archive $zip -DestinationPath $caddyDir -Force
    Remove-Item $zip
    Write-Output "Caddy $CaddyVersion installed (SHA-512 checked) in $caddyDir"
}

# 3. Caddyfile: public wss:// address -> LiveKit on this PC. Certificates are stored under the folder above.
$caddyfile = Join-Path $ConfigDir 'Caddyfile'
@"
{
	storage file_system {
		root "$((Join-Path $ConfigDir 'caddy-data') -replace '\\', '/')"
	}
	# Only port 443 is forwarded, so the certificate is obtained with the TLS-ALPN challenge.
	auto_https disable_redirects
	http_port 8080
}

$domain.duckdns.org:443 {
	tls {
		issuer acme {
			disable_http_challenge
		}
	}
	# Room codes (A81): joins are answered by Cinema's companion on this PC while the game runs.
	handle /cinema/join {
		reverse_proxy 127.0.0.1:7884
	}
	# Live status for saved rooms (A103): also answered by the companion.
	handle /cinema/status {
		reverse_proxy 127.0.0.1:7884
	}
	handle {
		reverse_proxy 127.0.0.1:7880
	}
}
"@ | Set-Content -Path $caddyfile -Encoding ascii
Write-Output "Wrote $caddyfile for $domain.duckdns.org"

# 4. Firewall (inbound, these programs and ports only).
if (-not $SkipFirewall) {
    $admin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
    if (-not $admin) { throw 'Adding firewall rules needs an elevated PowerShell (or pass -SkipFirewall).' }
    Get-NetFirewallRule -Group 'Cinema server' -ErrorAction SilentlyContinue | Remove-NetFirewallRule
    New-NetFirewallRule -Group 'Cinema server' -DisplayName 'Cinema server: TLS (Caddy)' -Direction Inbound -Program $caddyExe -Protocol TCP -LocalPort 443 -Action Allow -Profile Any | Out-Null
    New-NetFirewallRule -Group 'Cinema server' -DisplayName 'Cinema server: media TCP (LiveKit)' -Direction Inbound -Program $LiveKitExe -Protocol TCP -LocalPort 7881 -Action Allow -Profile Any | Out-Null
    New-NetFirewallRule -Group 'Cinema server' -DisplayName 'Cinema server: media UDP (LiveKit)' -Direction Inbound -Program $LiveKitExe -Protocol UDP -LocalPort 7882 -Action Allow -Profile Any | Out-Null
    Write-Output 'Added firewall rules (group "Cinema server"): TCP 443 for Caddy, TCP 7881 and UDP 7882 for LiveKit.'
}
Set-Content -Path (Join-Path $ConfigDir 'livekit-exe.txt') -Value $LiveKitExe -Encoding utf8
Set-Content -Path (Join-Path $ConfigDir 'caddy-exe.txt') -Value $caddyExe -Encoding utf8
Write-Output 'Done. Start the server with Start-CinemaServer.ps1.'
