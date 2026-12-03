param(
    [string]$DataDir = "",
    [int]$Port = 47653,
    [switch]$NoBrowser
)

$ErrorActionPreference = 'Stop'
$script:WebRoot = Join-Path $PSScriptRoot 'web'
if (-not $DataDir) { $DataDir = Join-Path $env:APPDATA 'AiD' }
$DataDir = [System.IO.Path]::GetFullPath($DataDir)
if (-not (Test-Path (Join-Path $DataDir 'pools.json'))) {
    Write-Host "找不到数据目录：$DataDir（缺少 pools.json）" -ForegroundColor Red
    exit 1
}

$script:DataDir = $DataDir
$script:CropFile = Join-Path $DataDir 'portrait-crops.json'
$script:Characters = @{}
$script:Crops = @{}
$script:Camps = @()

function Read-JsonFile($path) {
    return (Get-Content -LiteralPath $path -Raw -Encoding UTF8 | ConvertFrom-Json)
}

function Write-Utf8NoBom($path, $text) {
    [System.IO.File]::WriteAllText($path, $text, (New-Object System.Text.UTF8Encoding($false)))
}

function Load-Data {
    $pools = Read-JsonFile (Join-Path $script:DataDir 'pools.json')
    $script:Characters = @{}
    $script:Camps = @()
    foreach ($camp in @(
        @{ id = 'sur'; label = '求生者'; ratio = 0.75; items = @($pools.survivors) },
        @{ id = 'hun'; label = '监管者'; ratio = 0.60; items = @($pools.hunters) }
    )) {
        $list = New-Object System.Collections.ArrayList
        foreach ($item in $camp.items) {
            $name = [string]$item.name
            if ([string]::IsNullOrWhiteSpace($name)) { continue }
            $rel = $item.fullImage
            if ([string]::IsNullOrWhiteSpace($rel)) { $rel = $item.image }
            if ([string]::IsNullOrWhiteSpace($rel)) { continue }
            $rel = ([string]$rel).Replace('\', '/')
            $full = Join-Path $script:DataDir $rel
            if (-not (Test-Path -LiteralPath $full)) { continue }
            $key = $camp.id + ':' + $name
            $script:Characters[$key] = @{ name = $name; camp = $camp.id; path = $full }
            [void]$list.Add([ordered]@{
                key = $key
                name = $name
                url = '/api/image?key=' + [uri]::EscapeDataString($key)
            })
        }
        $script:Camps += [ordered]@{
            id = $camp.id
            label = $camp.label
            ratio = $camp.ratio
            characters = @($list)
        }
    }

    $script:Crops = @{}
    if (Test-Path -LiteralPath $script:CropFile) {
        try {
            $dto = Read-JsonFile $script:CropFile
            if ($null -ne $dto.crops) {
                foreach ($p in $dto.crops.PSObject.Properties) {
                    $v = $p.Value
                    $pad = 0.0
                    if ($null -ne $v.cutExpandPx) { $pad = [Math]::Max(0.0, [double]$v.cutExpandPx) }
                    $script:Crops[$p.Name] = [ordered]@{
                        x = [double]$v.x; y = [double]$v.y; w = [double]$v.w; h = [double]$v.h
                        cutExpandPx = $pad
                    }
                }
            }
        } catch {
            Write-Host "裁切文件读取失败，继续用空覆盖：$($_.Exception.Message)" -ForegroundColor Yellow
        }
    }
}

function Save-Crops {
    $root = [ordered]@{ version = 1; crops = [ordered]@{} }
    foreach ($key in ($script:Crops.Keys | Sort-Object)) {
        $root.crops[$key] = $script:Crops[$key]
    }
    $json = $root | ConvertTo-Json -Depth 8
    Write-Utf8NoBom $script:CropFile $json
}

function Send-Bytes($ctx, [int]$status, [string]$mime, [byte[]]$bytes) {
    $ctx.Response.StatusCode = $status
    $ctx.Response.ContentType = $mime
    $ctx.Response.ContentLength64 = $bytes.Length
    $ctx.Response.OutputStream.Write($bytes, 0, $bytes.Length)
    $ctx.Response.OutputStream.Close()
}

function Send-Text($ctx, [int]$status, [string]$mime, [string]$text) {
    Send-Bytes $ctx $status $mime ([System.Text.Encoding]::UTF8.GetBytes($text))
}

function Send-Json($ctx, [int]$status, $obj) {
    Send-Text $ctx $status 'application/json; charset=utf-8' ($obj | ConvertTo-Json -Depth 10)
}

function Send-Static($ctx, [string]$relative, [string]$mime) {
    $path = Join-Path $script:WebRoot $relative
    if (-not (Test-Path -LiteralPath $path)) { Send-Text $ctx 404 'text/plain; charset=utf-8' 'Not found'; return }
    Send-Bytes $ctx 200 $mime ([System.IO.File]::ReadAllBytes($path))
}

function Get-DataPayload {
    return [ordered]@{
        version = 1
        dataDir = $script:DataDir
        cropFile = $script:CropFile
        camps = $script:Camps
        crops = $script:Crops
    }
}

function Handle-Request($ctx) {
    $request = $ctx.Request
    $path = $request.Url.AbsolutePath
    try {
        switch ($path) {
            '/' { Send-Static $ctx 'index.html' 'text/html; charset=utf-8'; return }
            '/index.html' { Send-Static $ctx 'index.html' 'text/html; charset=utf-8'; return }
            '/app.js' { Send-Static $ctx 'app.js' 'application/javascript; charset=utf-8'; return }
            '/style.css' { Send-Static $ctx 'style.css' 'text/css; charset=utf-8'; return }
            '/api/data' { Send-Json $ctx 200 (Get-DataPayload); return }
            '/api/save' {
                if ($request.HttpMethod -ne 'POST') { Send-Json $ctx 405 @{ ok = $false; error = 'POST only' }; return }
                $reader = New-Object System.IO.StreamReader($request.InputStream, [System.Text.Encoding]::UTF8)
                $bodyText = $reader.ReadToEnd(); $reader.Dispose()
                try { $body = $bodyText | ConvertFrom-Json } catch { Send-Json $ctx 400 @{ ok = $false; error = 'bad json' }; return }
                $key = [string]$body.key
                if (-not $script:Characters.ContainsKey($key)) { Send-Json $ctx 400 @{ ok = $false; error = ("unknown character: " + $key) }; return }
                if ($null -eq $body.crop) {
                    $script:Crops.Remove($key)
                } else {
                    $x = [double]$body.crop.x; $y = [double]$body.crop.y
                    $w = [double]$body.crop.w; $h = [double]$body.crop.h
                    $x = [Math]::Min(1.0, [Math]::Max(0.0, $x)); $y = [Math]::Min(1.0, [Math]::Max(0.0, $y))
                    $w = [Math]::Min(1.0 - $x, [Math]::Max(0.001, $w)); $h = [Math]::Min(1.0 - $y, [Math]::Max(0.001, $h))
                    $pad = 0.0
                    if ($null -ne $body.cutExpandPx) { $pad = [Math]::Max(0.0, [double]$body.cutExpandPx) }
                    $script:Crops[$key] = [ordered]@{ x = $x; y = $y; w = $w; h = $h; cutExpandPx = $pad }
                }
                Save-Crops
                Write-Host ("saved {0} -> {1}" -f $key, $script:CropFile)
                Send-Json $ctx 200 @{ ok = $true; key = $key; cropFile = $script:CropFile; crops = $script:Crops }
                return
            }
            '/api/image' {
                $rawKey = ''
                foreach ($pair in ($request.Url.Query.TrimStart('?') -split '&')) {
                    if ($pair.StartsWith('key=')) { $rawKey = $pair.Substring(4); break }
                }
                $key = [uri]::UnescapeDataString($rawKey)
                if (-not $script:Characters.ContainsKey($key)) { Send-Text $ctx 404 'text/plain; charset=utf-8' ("No image: " + $key); return }
                $path = [string]$script:Characters[$key].path
                $mime = 'image/png'
                if ($path -match '\.(jpg|jpeg)$') { $mime = 'image/jpeg' }
                elseif ($path -match '\.webp$') { $mime = 'image/webp' }
                Send-Bytes $ctx 200 $mime ([System.IO.File]::ReadAllBytes($path))
                return
            }
            default { Send-Text $ctx 404 'text/plain; charset=utf-8' 'Not found'; return }
        }
    } catch {
        Write-Host ("request failed: {0} -> {1}" -f $path, $_.Exception.Message) -ForegroundColor Yellow
        try { Send-Text $ctx 500 'text/plain; charset=utf-8' $_.Exception.Message } catch { }
    }
}

Load-Data
$listener = New-Object System.Net.HttpListener
$url = "http://127.0.0.1:$Port/"
$listener.Prefixes.Add($url)
try { $listener.Start() } catch {
    Write-Host "端口 $Port 启动失败：$($_.Exception.Message)" -ForegroundColor Red
    exit 1
}
Write-Host "AiD 立绘裁切编辑器"
Write-Host "  数据目录：$DataDir"
Write-Host "  裁切文件：$CropFile"
Write-Host "  角色：$($script:Characters.Count) 个"
Write-Host "  网址：$url"
Write-Host "  关闭此窗口即停止（Ctrl+C）"
if (-not $NoBrowser) { Start-Process $url | Out-Null }

try {
    while ($listener.IsListening) {
        $ctx = $listener.GetContext()
        Handle-Request $ctx
    }
} finally {
    try { $listener.Stop() } catch { }
    try { $listener.Close() } catch { }
}
