<#
.SYNOPSIS
  Shows the router's forwards for KittyCast's hosting ports (TCP 443, TCP 7881, UDP 7882). Read-only.

.DESCRIPTION
  For checking A93–A95 by hand: after Go live the three forwards should be there, described
  "Cinema host", pointing at this PC, with a lease of at most 3600 s that goes back up every 20 minutes
  while hosting; after Stop (or after a crash and the next start) they should be gone.
  Asks the router over UPnP (GetSpecificPortMappingEntry); changes nothing.
#>
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'CinemaUpnp.ps1')

$gateway = Find-UpnpGateway
if (-not $gateway) { throw 'The router did not answer over UPnP.' }
Write-Output "Router: $($gateway.Router); this PC $($gateway.LocalIp); $(Get-Date -Format 'HH:mm:ss')"
foreach ($f in @(@{ Port = 443; Protocol = 'TCP' }, @{ Port = 7881; Protocol = 'TCP' }, @{ Port = 7882; Protocol = 'UDP' })) {
    $label = "$($f.Protocol) $($f.Port)".PadRight(9)
    try {
        $content = Invoke-Upnp $gateway 'GetSpecificPortMappingEntry' ("<NewRemoteHost></NewRemoteHost><NewExternalPort>$($f.Port)</NewExternalPort><NewProtocol>$($f.Protocol)</NewProtocol>")
        $get = { param($n) if ($content -match "<$n>([^<]*)<") { $Matches[1] } else { '?' } }
        $client = & $get 'NewInternalClient'
        $who = if ($client -eq $gateway.LocalIp) { 'this PC' } else { "another device ($client)" }
        $lease = & $get 'NewLeaseDuration'
        $leaseText = if ($lease -eq '0') { 'permanent' } else { "$lease s left" }
        Write-Output "$label -> $who, ""$(& $get 'NewPortMappingDescription')"", $leaseText, enabled $(& $get 'NewEnabled')"
    }
    catch {
        # 714 NoSuchEntryInArray: no forward on this port. Anything else: the router could not answer.
        $detail = $_.ErrorDetails.Message
        if (-not $detail -and $_.Exception.Response) {
            try { $detail = (New-Object IO.StreamReader($_.Exception.Response.GetResponseStream())).ReadToEnd() } catch { }
        }
        if ($detail -match '714') { Write-Output "$label -> none" }
        else { Write-Output "$label -> could not ask ($($_.Exception.Message))" }
    }
}
