param([Parameter(Mandatory=$true)][ValidatePattern('^6edit-Xbox-[a-f0-9]{32}$')][string]$PipeName)
$ErrorActionPreference = 'Stop'
$pipe = $null
$manager = $null
$http = $null
$writer = $null
$stage = 'Connect'
function Test-StorageRequest([string]$method, [string]$suffix) {
    if ($method -notin @('GET','POST','PUT','DELETE') -or $suffix -match '[\\#\s]' -or
        ($suffix -and $suffix[0] -notin @('/','?')) -or $suffix.StartsWith('//')) { return $false }
    $path = $suffix.Split('?')[0]
    for ($pass = 0; $pass -lt 4; $pass++) {
        if ($path -match '\.\.|[\\#\x00]|%2e|%2f|%5c|%00' -or $path.Contains('//')) { return $false }
        $next = [Uri]::UnescapeDataString($path)
        if ($next -eq $path) { break }
        $path = $next
    }
    if ($path.Contains('%')) { return $false }
    if ($method -eq 'GET') { return $path -eq '' -or $path -match '^/[^/]+$' }
    if ($method -eq 'DELETE') { return $path -eq '/lock' -or $path -match '^/savedgames/SARC[0-9]{4}$' }
    if ($method -eq 'POST') { return $path -match '^/atoms/[0-9A-Fa-f-]{36}$' }
    return $path -eq '/lock' -or $path -match '^/savedgames/[^/]+$'
}
try {
    $pipe = [IO.Pipes.NamedPipeClientStream]::new('.', $PipeName, [IO.Pipes.PipeDirection]::InOut, [IO.Pipes.PipeOptions]::Asynchronous)
    $pipe.Connect(30000)
    $reader = [IO.StreamReader]::new($pipe, [Text.UTF8Encoding]::new($false), $false, 65536, $true)
    $writer = [IO.StreamWriter]::new($pipe, [Text.UTF8Encoding]::new($false), 65536, $true)
    $writer.AutoFlush = $true
    Add-Type -AssemblyName System.Runtime.WindowsRuntime
    Add-Type -AssemblyName System.Net.Http
    $stage = 'XboxAppSignIn'
    $types = @{}
    foreach ($name in @('XboxAuthInitializationArgs','XboxAuthManager','User','TokenRequest','TokenRequestResult')) {
        $types[$name] = [Type]::GetType(('Microsoft.GamePlatform.Services.Identity.' + $name + ', Microsoft.GamePlatform.Services, ContentType=WindowsRuntime'), $true)
    }
    $async = [System.WindowsRuntimeSystemExtensions].GetMethods() | Where-Object {
        $_.Name -eq 'AsTask' -and $_.IsGenericMethod -and $_.GetGenericArguments().Count -eq 1 -and $_.GetParameters().Count -eq 1
    } | Select-Object -First 1
    function Complete($operation, $type) {
        $task = $async.MakeGenericMethod($type).Invoke($null, @($operation))
        if (!$task.Wait(30000)) { throw 'Xbox operation timed out' }
        return $task.Result
    }
    $argsObject = [Activator]::CreateInstance($types['XboxAuthInitializationArgs'], [object[]]@('000000004424da1f', [uint32]704208617))
    $manager = [Activator]::CreateInstance($types['XboxAuthManager'], [object[]]@($argsObject))
    $user = Complete ($manager.TryAddDefaultUserSilentlyAsync()) $types['User']
    $xuid = [string]$user.XuidStr
    if ($xuid -notmatch '^[0-9]{1,20}$') { throw 'Sign in to the Xbox app first' }
    $root = 'https://titlestorage.xboxlive.com/connectedstorage/users/xuid(' + $xuid + ')/scids/00000000-0000-0000-0000-00007952987a'
    $handler = [Net.Http.HttpClientHandler]::new()
    $handler.AllowAutoRedirect = $false
    $handler.UseCookies = $false
    $handler.UseProxy = $false
    $http = [Net.Http.HttpClient]::new($handler)
    $http.Timeout = [TimeSpan]::FromSeconds(30)
    function Send-Signed([string]$method, [string]$url, [byte[]]$body, $headers) {
        $nativeRequest = [Activator]::CreateInstance($types['TokenRequest'], [object[]]@($method, $url))
        $nativeRequest.IgnoreTitleIdentity = $true
        if ($body.Length -gt 0) {
            $buffer = [System.Runtime.InteropServices.WindowsRuntime.WindowsRuntimeBufferExtensions]::AsBuffer($body)
            $types['TokenRequest'].GetProperty('Body').SetValue($nativeRequest, $buffer, $null)
        }
        $credentials = Complete ($user.GetTokenAndSignatureAsync($nativeRequest)) $types['TokenRequestResult']
        $message = [Net.Http.HttpRequestMessage]::new([Net.Http.HttpMethod]::new($method), $url)
        $requestLimit = [Threading.CancellationTokenSource]::new(30000)
        $requestClock = [Diagnostics.Stopwatch]::StartNew()
        try {
            if ($body.Length -gt 0) { $message.Content = [Net.Http.ByteArrayContent]::new($body) }
            foreach ($property in $headers.PSObject.Properties) {
                $name = $property.Name.ToLowerInvariant()
                if ($name -eq 'content-type' -and $null -ne $message.Content) {
                    $message.Content.Headers.ContentType = [Net.Http.Headers.MediaTypeHeaderValue]::Parse([string]$property.Value)
                } elseif ($name -in @('accept','accept-encoding','ms-cv','x-xbl-contract-version','x-xbl-pfn','if-match','x-xbl-lock-ext','x-xbl-lock-ver')) {
                    $null = $message.Headers.TryAddWithoutValidation($name, [string]$property.Value)
                }
            }
            $null = $message.Headers.TryAddWithoutValidation('Authorization', [string]$credentials.Token)
            if ($credentials.Signature) { $null = $message.Headers.TryAddWithoutValidation('Signature', [string]$credentials.Signature) }
            $response = $http.SendAsync($message, [Net.Http.HttpCompletionOption]::ResponseHeadersRead, $requestLimit.Token).GetAwaiter().GetResult()
            try {
                $stream = $response.Content.ReadAsStreamAsync().GetAwaiter().GetResult()
                $bytes = [IO.MemoryStream]::new()
                try {
                    $buffer = New-Object byte[] 65536
                    while ($true) {
                        $remaining = 30000 - [int]$requestClock.ElapsedMilliseconds
                        if ($remaining -le 0) { throw 'Xbox response timed out' }
                        $reading = $stream.ReadAsync($buffer, 0, $buffer.Length, $requestLimit.Token)
                        if (!$reading.Wait($remaining)) { throw 'Xbox response timed out' }
                        $count = $reading.GetAwaiter().GetResult()
                        if ($count -eq 0) { break }
                        if ($bytes.Length + $count -gt 16777216) { throw 'Xbox response exceeds limit' }
                        $bytes.Write($buffer, 0, $count)
                    }
                    $kept = @{}
                    foreach ($header in $response.Headers) {
                        if ($header.Key.ToLowerInvariant() -in @('etag','retry-after','x-xbl-lock-ext')) { $kept[$header.Key.ToLowerInvariant()] = $header.Value -join ',' }
                    }
                    return @{ status = [int]$response.StatusCode; headers = $kept; body = [Convert]::ToBase64String($bytes.ToArray()) }
                } finally { $bytes.Dispose(); $stream.Dispose() }
            } finally { $response.Dispose() }
        } finally { $requestLimit.Cancel(); $requestLimit.Dispose(); $message.Dispose() }
    }
    $stage = 'VerifyAccount'
    $profile = Send-Signed 'GET' 'https://profile.xboxlive.com/users/me/profile/settings?settings=Gamertag' @() ([pscustomobject]@{'x-xbl-contract-version'='2'})
    if ($profile.status -ne 200) { throw 'Xbox profile check failed' }
    $verified = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($profile.body)) | ConvertFrom-Json
    if ([string]$verified.profileUsers[0].id -ne $xuid) { throw 'Xbox account mismatch' }
    $writer.WriteLine((@{ xuid = $xuid; gamertag = [string]$user.Gamertag } | ConvertTo-Json -Compress))
    $stage = 'Request'
    while ($pipe.IsConnected) {
        $line = $reader.ReadLine()
        if ($null -eq $line) { break }
        if ($line.Length -gt 24000000) { throw 'Oversized request' }
        $command = $line | ConvertFrom-Json
        $method = ([string]$command.method).ToUpperInvariant()
        $suffix = [string]$command.suffix
        # Only this signed-in user's GTA VI storage is addressable. Raw checks
        # precede URI parsing, which otherwise normalises path traversal.
        if (!(Test-StorageRequest $method $suffix)) { throw 'Unsupported storage request' }
        $body = [Convert]::FromBase64String([string]$command.body)
        if ($body.Length -gt 16777216) { throw 'Oversized request body' }
        $reply = Send-Signed $method ($root + $suffix) $body $command.headers
        $writer.WriteLine(($reply | ConvertTo-Json -Depth 6 -Compress))
    }
} catch {
    # Native errors can contain sensitive request material. Report only our stage
    # and a type name; credentials and signed headers never leave this process.
    if ($null -ne $writer) { try { $writer.WriteLine((@{error='Xbox connection failed';stage=$stage;type=$_.Exception.GetType().Name}|ConvertTo-Json -Compress)) } catch {} }
} finally {
    if ($null -ne $http) { $http.Dispose() }
    if ($null -ne $manager) { try { $manager.Dispose() } catch {} }
    if ($null -ne $pipe) { $pipe.Dispose() }
}
