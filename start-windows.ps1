param([int]$Port = 8765)

$ErrorActionPreference = "Stop"
$root = Join-Path $PSScriptRoot "web"

$mime = @{
  ".html" = "text/html; charset=utf-8"
  ".js"   = "text/javascript; charset=utf-8"
  ".css"  = "text/css; charset=utf-8"
  ".json" = "application/json; charset=utf-8"
  ".wasm" = "application/wasm"
  ".dxf"  = "application/dxf"
  ".dwg"  = "application/octet-stream"
  ".png"  = "image/png"
  ".svg"  = "image/svg+xml"
  ".map"  = "application/json"
}

$listener = New-Object System.Net.Sockets.TcpListener([System.Net.IPAddress]::Loopback, $Port)
$listener.Start()
Write-Host ""
Write-Host "  Profile Extruder" -ForegroundColor Cyan
Write-Host "  http://localhost:$Port" -ForegroundColor Green
Write-Host "  Ctrl+C to stop"
Write-Host ""
Start-Process "http://localhost:$Port"

while ($true) {
  $client = $listener.AcceptTcpClient()
  try {
    $ns = $client.GetStream()
    $reader = New-Object System.IO.StreamReader($ns, [System.Text.Encoding]::ASCII, $false, 2048, $true)
    $request = $reader.ReadLine()
    while ($true) {
      $line = $reader.ReadLine()
      if ($null -eq $line -or $line -eq "") { break }
    }

    $path = "/"
    if ($request) {
      $parts = $request.Split(" ")
      if ($parts.Length -ge 2) { $path = $parts[1].Split("?")[0] }
    }
    $path = [System.Uri]::UnescapeDataString($path)
    if ($path -eq "/") { $path = "/index.html" }

    $relative = $path.TrimStart("/") -replace "/", "\"
    $file = Join-Path $root $relative

    if (Test-Path $file -PathType Leaf) {
      $body = [System.IO.File]::ReadAllBytes($file)
      $ext = [System.IO.Path]::GetExtension($file).ToLower()
      $ct = if ($mime.ContainsKey($ext)) { $mime[$ext] } else { "application/octet-stream" }
      $header = "HTTP/1.1 200 OK`r`nContent-Type: $ct`r`nContent-Length: $($body.Length)`r`nCache-Control: no-store`r`nConnection: close`r`n`r`n"
    } else {
      $body = [System.Text.Encoding]::UTF8.GetBytes("Not found")
      $header = "HTTP/1.1 404 Not Found`r`nContent-Type: text/plain`r`nContent-Length: $($body.Length)`r`nConnection: close`r`n`r`n"
    }

    $hb = [System.Text.Encoding]::ASCII.GetBytes($header)
    $ns.Write($hb, 0, $hb.Length)
    $ns.Write($body, 0, $body.Length)
    $ns.Flush()
  } catch {
    Write-Host ("request error: " + $_.Exception.Message) -ForegroundColor DarkYellow
  } finally {
    $client.Close()
  }
}
