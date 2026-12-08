<#
.SYNOPSIS
  Asks a running Start-CinemaServer.ps1 to stop cleanly (it stops LiveKit and Caddy and removes the
  router forwards). Use it when the server runs in the background; otherwise press Ctrl+C there.
#>
[CmdletBinding()]
param([string]$ConfigDir = (Join-Path $env:LOCALAPPDATA 'CinemaServer'))
Set-Content -Path (Join-Path $ConfigDir 'stop.flag') -Value (Get-Date -Format o)
Write-Output 'Stop requested; the server stops within a few seconds.'
