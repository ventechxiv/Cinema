# UPnP helpers for the home router (dot-source this file). Used to read the router's public IP (right
# even while a VPN carries this PC's traffic) and to open the server's ports only while it runs.

function Get-LanConfiguration {
    # The physical adapter with a default gateway (not a VPN tunnel).
    Get-NetIPConfiguration | Where-Object {
        $_.IPv4DefaultGateway -and $_.NetAdapter.Status -eq 'Up' -and
        $_.NetAdapter.InterfaceDescription -notmatch 'Tunnel|VPN|WireGuard|TAP|Wintun|NordLynx|Virtual'
    } | Select-Object -First 1
}

function Find-UpnpGateway {
    $lan = Get-LanConfiguration
    if (-not $lan) { return $null }
    $local = $lan.IPv4Address[0].IPAddress
    $udp = New-Object System.Net.Sockets.UdpClient((New-Object System.Net.IPEndPoint([Net.IPAddress]::Parse($local), 0)))
    $udp.Client.ReceiveTimeout = 3000
    $location = $null
    try {
        $msg = "M-SEARCH * HTTP/1.1`r`nHOST: 239.255.255.250:1900`r`nMAN: `"ssdp:discover`"`r`nMX: 2`r`nST: urn:schemas-upnp-org:device:InternetGatewayDevice:1`r`n`r`n"
        $bytes = [Text.Encoding]::ASCII.GetBytes($msg)
        $null = $udp.Send($bytes, $bytes.Length, '239.255.255.250', 1900)
        $ep = New-Object System.Net.IPEndPoint([Net.IPAddress]::Any, 0)
        while (-not $location) {
            $reply = [Text.Encoding]::ASCII.GetString($udp.Receive([ref]$ep))
            if ($reply -match '(?im)^LOCATION:\s*(\S+)') { $location = [Uri]$Matches[1] }
        }
    } catch { } finally { $udp.Close() }
    if (-not $location) { return $null }

    $desc = [xml](Invoke-WebRequest -UseBasicParsing $location -TimeoutSec 5).Content
    $ns = @{ u = 'urn:schemas-upnp-org:device-1-0' }
    $svc = Select-Xml -Xml $desc -XPath '//u:service' -Namespace $ns | ForEach-Object { $_.Node } |
        Where-Object { $_.serviceType -match 'WAN(IP|PPP)Connection' } | Select-Object -First 1
    if (-not $svc) { return $null }
    [pscustomobject]@{
        ControlUrl  = (New-Object Uri($location, $svc.controlURL))
        ServiceType = $svc.serviceType
        LocalIp     = $local
        Router      = "$($desc.root.device.manufacturer) $($desc.root.device.modelName)"
    }
}

function Invoke-Upnp($Gateway, [string]$Action, [string]$Arguments = '') {
    $body = "<?xml version=`"1.0`"?><s:Envelope xmlns:s=`"http://schemas.xmlsoap.org/soap/envelope/`" s:encodingStyle=`"http://schemas.xmlsoap.org/soap/encoding/`"><s:Body><u:$Action xmlns:u=`"$($Gateway.ServiceType)`">$Arguments</u:$Action></s:Body></s:Envelope>"
    $resp = Invoke-WebRequest -UseBasicParsing $Gateway.ControlUrl -Method Post -Body $body -TimeoutSec 5 `
        -ContentType 'text/xml; charset="utf-8"' -Headers @{ SOAPAction = "`"$($Gateway.ServiceType)#$Action`"" }
    $content = $resp.Content
    if ($content -is [byte[]]) { $content = [Text.Encoding]::UTF8.GetString($content) }
    return $content
}

function Get-UpnpExternalIp($Gateway) {
    $content = Invoke-Upnp $Gateway 'GetExternalIPAddress'
    if ($content -notmatch '<NewExternalIPAddress>([^<]+)<') { return $null }
    $ip = [Net.IPAddress]::Parse($Matches[1])
    $b = $ip.GetAddressBytes()
    $private = $b[0] -eq 10 -or ($b[0] -eq 172 -and $b[1] -ge 16 -and $b[1] -le 31) -or ($b[0] -eq 192 -and $b[1] -eq 168) -or ($b[0] -eq 100 -and $b[1] -ge 64 -and $b[1] -le 127)
    if ($private) { throw "The router's internet address is $ip, a private/CGNAT address: hosting at home will not work through this connection." }
    return $ip.ToString()
}

function Add-UpnpPortMapping($Gateway, [int]$Port, [ValidateSet('TCP', 'UDP')][string]$Protocol, [string]$Description) {
    $null = Invoke-Upnp $Gateway 'AddPortMapping' ("<NewRemoteHost></NewRemoteHost><NewExternalPort>$Port</NewExternalPort><NewProtocol>$Protocol</NewProtocol>" +
        "<NewInternalPort>$Port</NewInternalPort><NewInternalClient>$($Gateway.LocalIp)</NewInternalClient><NewEnabled>1</NewEnabled>" +
        "<NewPortMappingDescription>$Description</NewPortMappingDescription><NewLeaseDuration>0</NewLeaseDuration>")
}

function Remove-UpnpPortMapping($Gateway, [int]$Port, [string]$Protocol) {
    try { $null = Invoke-Upnp $Gateway 'DeletePortMapping' "<NewRemoteHost></NewRemoteHost><NewExternalPort>$Port</NewExternalPort><NewProtocol>$Protocol</NewProtocol>" }
    catch { Write-Warning "Could not remove the router forward for $Protocol $Port ($($_.Exception.Message)); remove it in the router's settings." }
}
