# Engine.Base.ps1: dispatcher, Graph wrapper, errors, events, JSON, modules, sign-in with tenant lock, people search.
# Windows PowerShell 5.1, pure ASCII. Loaded first, into the global scope.
# Functions named *-OffBase* are private to this file. The others are the contract the rest of the engine uses.

# Patience: how many seconds a read keeps trying when the connection is gone. LostSeconds: how long it has been gone, 0 after any answer.
# LostCount: how many calls got no answer, so that a run can see whether that happened during a step.
$global:Off = @{ Demo = $false; Profile = $null; Tenant = $null; Account = $null; Connected = $false; Patience = 10; LostSeconds = 0; LostCount = 0; Waiting = $false }
$global:ProgressPreference = 'SilentlyContinue'
Add-Type -AssemblyName System.Web

$global:OffUserSelect = 'id,userPrincipalName,displayName,givenName,surname,jobTitle,department,accountEnabled,onPremisesSyncEnabled,userType,mail'

# The module versions this app works with. The two share a sign-in library, and other pairs are known to break each other: on Windows PowerShell
# 5.1 Exchange 3.11.1 was reported to work with Graph 2.41.2 and to fail with 2.42.0 (msgraph-sdk-powershell issue 3576). Versions install side
# by side, so a newer one on the PC stays where it is. Widen this only after a real sign-in with the new pair. Install = what a PC without one gets.
$global:OffBaseModules = [ordered]@{
    'Microsoft.Graph.Authentication' = @{ Minimum = '2.39.0'; Maximum = '2.41.2'; Install = '2.41.2' }
    'ExchangeOnlineManagement'       = @{ Minimum = '3.11.1'; Maximum = '3.11.1'; Install = '3.11.1' }
}
# Connect-MgGraph gives up after two minutes, however far the technician has come.
$global:OffBaseSignInSeconds = 120
# How a broken Windows sign-in window (WAM) shows up in an error.
$global:OffBaseBrokerPattern = 'broker|\bWAM\b|window handle|msalruntime|Unknown Status|Object reference not set|\(pii\)|0xffffffff8'

# Same permissions as script v3. Sites.ReadWrite.All is added only for the SharePoint upload or when the client has a library for OneDrive copies.
# Microsoft lists it, with a normal sign-in and for an app, for all that the copy asks: sites and their drives, a drive's delta and children, a new
# folder, and the copy itself. So no Files permission is needed. Only "Get drive" (/users/{id}/drive) is not listed for apps, "List drives" is.
$global:OffBaseScopes = @('Directory.ReadWrite.All', 'AppRoleAssignment.ReadWrite.All', 'User.EnableDisableAccount.All', 'RoleManagement.ReadWrite.Directory')

# Connect-ExchangeOnline -CommandName loads only these. A cmdlet that is missing here does not exist in the session.
$global:OffBaseExchangeCommands = @(
    'Get-Mailbox', 'Set-Mailbox', 'Get-MailboxStatistics', 'Get-Recipient', 'Get-User', 'Get-Group', 'Get-CASMailbox', 'Set-CASMailbox',
    'Get-MobileDevice', 'Get-MobileDeviceStatistics', 'Clear-MobileDevice', 'Remove-MobileDevice', 'Get-InboxRule', 'Remove-InboxRule', 'Disable-InboxRule',
    'Get-DistributionGroup', 'Set-DistributionGroup', 'Get-DistributionGroupMember', 'Remove-DistributionGroupMember',
    'Get-UnifiedGroup', 'Set-UnifiedGroup', 'Get-UnifiedGroupLinks', 'Remove-UnifiedGroupLinks',
    'Get-MailboxAutoReplyConfiguration', 'Set-MailboxAutoReplyConfiguration'
)

# ---------------------------------------------------------------- JSON

# ConvertTo-Json in 5.1 writes dates as \/Date()\/, wraps some arrays as {value,Count} and turns strings that carry note properties into
# objects, so the text is built here instead.
function Write-OffBaseJson {
    param([Text.StringBuilder]$Sb, $Value, [int]$Depth)
    if ($null -eq $Value -or $Value -is [DBNull]) { [void]$Sb.Append('null'); return }
    $inv = [Globalization.CultureInfo]::InvariantCulture
    if ($Value -is [string] -or $Value -is [char]) { [void]$Sb.Append([Web.HttpUtility]::JavaScriptStringEncode([string]$Value, $true)); return }
    if ($Value -is [bool] -or $Value -is [Management.Automation.SwitchParameter]) { [void]$Sb.Append($(if ([bool]$Value) { 'true' } else { 'false' })); return }
    if ($Value -is [enum]) { [void]$Sb.Append([Web.HttpUtility]::JavaScriptStringEncode($Value.ToString(), $true)); return }
    if ($Value -is [int] -or $Value -is [long] -or $Value -is [decimal] -or $Value -is [byte] -or $Value -is [int16] -or $Value -is [uint32] -or $Value -is [uint64] -or $Value -is [uint16] -or $Value -is [sbyte]) {
        [void]$Sb.Append(([IFormattable]$Value).ToString($null, $inv)); return
    }
    if ($Value -is [double] -or $Value -is [single]) {
        if ([double]::IsNaN($Value) -or [double]::IsInfinity($Value)) { [void]$Sb.Append('null') } else { [void]$Sb.Append(([IFormattable]$Value).ToString('R', $inv)) }
        return
    }
    if ($Value -is [datetime]) {
        $d = [datetime]$Value
        if ($d.Kind -ne [DateTimeKind]::Unspecified) { $d = $d.ToUniversalTime() }
        [void]$Sb.Append('"').Append($d.ToString('o', $inv)).Append('"'); return
    }
    if ($Value -is [DateTimeOffset]) { [void]$Sb.Append('"').Append($Value.ToString('o', $inv)).Append('"'); return }
    if ($Value -is [Security.SecureString]) { throw 'A SecureString cannot be written as JSON. Pass the plain text.' }

    $isMap = $Value -is [Collections.IDictionary]
    $isObject = -not $isMap -and $Value -is [Management.Automation.PSCustomObject]
    $isList = -not $isMap -and -not $isObject -and $Value -is [Collections.IEnumerable]
    if ($Depth -le 0 -or -not ($isMap -or $isObject -or $isList)) { [void]$Sb.Append([Web.HttpUtility]::JavaScriptStringEncode([string]$Value, $true)); return }

    $first = $true
    if ($isList) {
        [void]$Sb.Append('[')
        foreach ($item in $Value) {
            if (-not $first) { [void]$Sb.Append(',') }
            $first = $false
            Write-OffBaseJson -Sb $Sb -Value $item -Depth ($Depth - 1)
        }
        [void]$Sb.Append(']')
        return
    }
    [void]$Sb.Append('{')
    $pairs = if ($isMap) { $Value.GetEnumerator() } else { $Value.PSObject.Properties }
    foreach ($p in $pairs) {
        if (-not $first) { [void]$Sb.Append(',') }
        $first = $false
        $name = if ($isMap) { [string]$p.Key } else { $p.Name }
        [void]$Sb.Append([Web.HttpUtility]::JavaScriptStringEncode($name, $true)).Append(':')
        Write-OffBaseJson -Sb $Sb -Value $p.Value -Depth ($Depth - 1)
    }
    [void]$Sb.Append('}')
}

# Pass the value as an argument, never through the pipeline (a pipeline unwraps single-item arrays).
function ConvertTo-OffJson {
    [CmdletBinding()]
    param([Parameter(Position = 0)]$InputObject)
    $sb = New-Object Text.StringBuilder
    Write-OffBaseJson -Sb $sb -Value $InputObject -Depth 12
    return $sb.ToString()
}

# ---------------------------------------------------------------- errors

# What an error says when nobody knows whether the call arrived: no connection, no answer in time, or a gateway that gave up waiting.
$global:OffBaseLostPattern = 'underlying connection was closed|unable to connect to the remote server|remote name could not be resolved|no such host is known|connection (was|has been|is) (forcibly |unexpectedly )?(closed|reset|aborted|terminated)|(operation|request) (has )?timed out|error occurred while sending the request|a task was cancell?ed|TaskCanceledException|HttpClient\.Timeout|gateway time-?out'

# Everything worth knowing about an error: @{ Status; Code; Text; Deep; Lost }. Deep (types, messages, stack traces) is only for matching.
# Lost: the call may or may not have arrived.
function Get-OffBaseErrorInfo {
    param($ErrorObject)
    $info = @{ Status = 0; Code = ''; Text = ''; Deep = ''; Command = ''; Lost = $false }
    $ex = $null; $detail = ''
    if ($ErrorObject -is [Management.Automation.ErrorRecord]) {
        $ex = $ErrorObject.Exception
        if ($ErrorObject.ErrorDetails) { $detail = [string]$ErrorObject.ErrorDetails.Message }
    }
    elseif ($ErrorObject -is [Exception]) { $ex = $ErrorObject }
    else { $info.Text = [string]$ErrorObject }

    $deep = New-Object Text.StringBuilder
    [void]$deep.AppendLine($detail).AppendLine($info.Text)
    $x = $ex; $inner = $ex
    for ($i = 0; $x -and $i -lt 10; $i++) {
        if ($x.Data -and $x.Data.Contains('OffText')) {
            # already made readable by Invoke-OffGraph
            $info.Status = [int]$x.Data['OffStatus']; $info.Code = [string]$x.Data['OffCode']; $info.Text = [string]$x.Data['OffText']; $info.Deep = $info.Text
            $info.Lost = [bool]$x.Data['OffLost']
            if ($info.Lost) { $Off.LostCount++ }
            return $info
        }
        [void]$deep.AppendLine($x.GetType().FullName).AppendLine([string]$x.Message).AppendLine([string]$x.ErrorCode).AppendLine([string]$x.StackTrace)
        if ($x -is [Management.Automation.CommandNotFoundException]) { $info.Command = [string]$x.CommandName }
        if (-not $info.Status -and $x.Response -and $x.Response.StatusCode) { $info.Status = [int]$x.Response.StatusCode }
        $inner = $x
        $x = $x.InnerException
    }
    $info.Deep = $deep.ToString()

    $message = $info.Text
    if ($ex) {
        $message = [string]$ex.Message
        # these wrappers say nothing useful themselves
        if ($ex -is [AggregateException] -or $ex -is [Reflection.TargetInvocationException] -or $ex -is [Management.Automation.MethodInvocationException] -or $ex.GetType().Name -eq 'HttpRequestException') { $message = [string]$inner.Message }
    }

    # Graph puts request line, headers and the JSON error body in ErrorDetails.
    $isGraph = $false
    foreach ($source in $detail, $message) {
        $m = [regex]::Match($source, '\{\s*"error"\s*:\s*\{')
        if (-not $m.Success) { continue }
        $isGraph = $true
        $body = $source.Substring($m.Index)
        try { $parsed = (ConvertFrom-Json -InputObject $body -ErrorAction Stop).error; $info.Code = [string]$parsed.code; $message = [string]$parsed.message }
        catch {
            $c = [regex]::Match($body, '"code"\s*:\s*"((?:[^"\\]|\\.)*)"'); if ($c.Success) { $info.Code = $c.Groups[1].Value }
            $t = [regex]::Match($body, '"message"\s*:\s*"((?:[^"\\]|\\.)*)"'); if ($t.Success) { $message = [regex]::Unescape($t.Groups[1].Value) }
        }
        if (-not $message) { $message = $info.Code }
        break
    }
    if (-not $info.Status) {
        $m = [regex]::Match($detail + "`n" + $(if ($ex) { $ex.Message }), 'HTTP/[\d.]+\s+(\d{3})\b|does not indicate success:\s*(\d{3})\b')
        if ($m.Success) { $info.Status = [int]($m.Groups[1].Value + $m.Groups[2].Value) }
        elseif ($info.Deep -match 'does not indicate success:\s*(TooManyRequests|ServiceUnavailable|NotFound|Unauthorized|Forbidden|Conflict|BadRequest|Gone)') {
            $info.Status = @{ TooManyRequests = 429; ServiceUnavailable = 503; NotFound = 404; Unauthorized = 401; Forbidden = 403; Conflict = 409; BadRequest = 400; Gone = 410 }[$Matches[1]]
        }
        elseif ($info.Code -eq 'TooManyRequests') { $info.Status = 429 }
    }
    $info.Lost = (@(408, 502, 504) -contains $info.Status -or (-not $info.Status -and -not $info.Command -and $info.Deep -match $OffBaseLostPattern))
    if ($info.Lost) { $Off.LostCount++ }

    if ($info.Command) {
        if ($OffBaseExchangeCommands -contains $info.Command) { $message = "Your admin account cannot use $($info.Command) in Exchange Online. It needs the Exchange administrator role." }
    }
    elseif ($info.Status -eq 401 -or $message -match 'Authentication needed') { $message = 'Your sign-in to Microsoft 365 has expired. Disconnect and connect again.' }
    elseif ($info.Status -eq 429 -or ($info.Status -eq 503 -and -not $isGraph)) { $message = 'Microsoft 365 is too busy right now. Wait a few minutes and try again.' }

    # Exchange: "Ex6F9304|Microsoft.Exchange...Exception|text". Our own errors: "CODE|text".
    $message = $message -replace '^\s*(Ex\w+)?\|(Microsoft|System)[\w.+]*\|', ''
    if ($message -cmatch '^[A-Z][A-Z0-9_]+\|') { $message = $message.Substring($message.IndexOf('|') + 1) }
    $message = $message -replace '(?s)\r?\n\s+at\s.*$', ''
    $message = $message -replace '(?s)\s*\b(Trace ID|Correlation ID|Timestamp):.*$', ''
    $message = ($message -replace '[\x00-\x20\x7F\u2028\u2029]+', ' ').Trim()
    if (-not $message) { $message = if ($info.Status) { "Microsoft 365 answered with error $($info.Status)." } else { 'Unknown error.' } }
    if ($info.Status -eq 403 -and $message -notmatch 'role') { $message = $message.TrimEnd('.') + '. Your admin account may be missing a role or permission.' }
    if ($message.Length -gt 500) { $message = $message.Substring(0, 497) + '...' }
    $info.Text = $message
    return $info
}

function Get-OffErrorText {
    param($ErrorObject)
    return (Get-OffBaseErrorInfo $ErrorObject).Text
}

# True only when the service said the object does not exist. A missing cmdlet is not "not found": it means missing rights.
function Test-OffNotFound {
    param($ErrorObject)
    $i = Get-OffBaseErrorInfo $ErrorObject
    if ($i.Command) { return $false }
    if ($i.Status) { return ($i.Status -eq 404) }
    if ($i.Code) { return ($i.Code -match 'NotFound$') }
    return ($i.Deep -match "ManagementObjectNotFoundException|could(n.t| not) be found|could(n.t| not) find|was(n.t| not) found")
}

# ---------------------------------------------------------------- events

# Events are information only: a lost one must never turn a finished action into a failed one.
function Send-OffStatus {
    param([string]$Message, [int]$Percent = 0)
    if ($null -eq $Bridge) { return }
    try { [void]$Bridge.Emit((ConvertTo-OffJson @{ Message = $Message; Percent = $Percent })) } catch { }
}

function Send-OffRunEvent {
    param([string]$Kind, $User, [int]$ActionId = 0, [string]$State = '', [string]$Message = '', $Copy, $More)       # Copy = the CopyRecord, only with kind 'copy'. More = other fields of RunEvent
    if ($null -eq $Bridge) { return }
    $e = @{ Kind = $Kind; UserId = [string]$User.Id; Upn = [string]$User.Upn; ActionId = $ActionId; State = $State; Message = $Message }
    if ($Copy) { $e.Copy = $Copy }
    if ($More) { foreach ($k in $More.Keys) { $e[$k] = $More[$k] } }
    try { [void]$Bridge.Emit((ConvertTo-OffJson $e)) } catch { }
}

# ---------------------------------------------------------------- waiting

# Did somebody press Stop, or leave the page that asked for this?
function Test-OffRunCancelled { return ($null -ne $Bridge -and [bool]$Bridge.CancelRequested) }

# Waits, but not longer than until somebody presses Stop. $false then.
function Wait-OffSeconds {
    param([double]$Seconds)
    while ($Seconds -gt 0) {
        if (Test-OffRunCancelled) { return $false }
        $part = [Math]::Min(1, $Seconds)
        Start-Sleep -Milliseconds ([int](1000 * $part))
        $Seconds -= $part
    }
    return (-not (Test-OffRunCancelled))
}

function Stop-OffWaiting { if ($Off.Waiting) { $Off.Waiting = $false; Send-OffRunEvent -Kind 'wait' -State 'success' } }

# After a call that got no answer: is Microsoft 365 there again? Waits as long as reads do.
function Wait-OffConnection {
    if (Test-OffRunCancelled) { return $false }
    if ($Off.LostSeconds -le $Off.Patience -and -not (Wait-OffSeconds 5)) { return $false }      # no more waiting when it has been gone too long already
    try { [void](Invoke-OffGraph -Method GET -Uri '/organization?$select=id'); return $true } catch { return $false }
}

# ---------------------------------------------------------------- Graph

# Replaces keys, tokens and passwords in a text: behind their name in an address or in JSON, also encoded, and what looks like one by itself.
function Hide-OffKeys {
    param([string]$Text)
    $name = '(?:token|auth|authorization|sig|signature|secret|key|code|password|passwd|pwd|ticket|jwt|credentials?|assertion)'
    $Text = [regex]::Replace($Text, '(?i)\bbearer\s+[^\s''",}]+|\beyJ[\w.~+/=%-]+', '(key hidden)')
    $Text = [regex]::Replace($Text, "(?i)(://)[^/\s'`"<>@]+@", '$1(key hidden)@')
    $Text = [regex]::Replace($Text, "(?i)($name(?:=|%(?:25)*3D)(?:'{0,2}|%27))(?!latest(?:[&'`"\s)]|\z))(?!\(key hidden\))[^&\s'`"]+", '$1(key hidden)')
    $Text = [regex]::Replace($Text, "(?i)($name\\*[`"']\s*:\s*\\*[`"']|\b(?:\w*token|authorization|password|secret)\s*:\s*)(?!\(key hidden\))[^\s`"'\\,}]+", '$1(key hidden)')
    # A long value without commas, whatever it is called. The IDs of Graph are in the path, not here. $select is only a list of names, also when Microsoft writes %2C for the commas.
    return [regex]::Replace($Text, "([?&;](?!(?:\`$|%24)select=\w{1,40}(?:%2C\w{1,40})*(?:[&\s'`"]|\z))[^=&\s'`"]+=)[^&\s'`",()]{40,}", '$1(key hidden)')
}

# While $Off.Tell is a person, the screen gets every request as the command it is, with what came back. Only shown, never saved, and never with a key in it.
function Send-OffCommand {
    param([string]$Command, [string]$Answer)
    if (-not $Off.Tell) { return }
    $clean = foreach ($text in $Command, $Answer) {
        $text = Hide-OffKeys $text
        if ($text.Length -gt 2000) { $text.Substring(0, 2000) + '...' } else { $text }
    }
    Send-OffRunEvent -Kind 'command' -User $Off.Tell -ActionId 18 -Message $clean[0] -More @{ Answer = (ConvertTo-OffOneLine $clean[1]) }
}

function Send-OffGraphCommand {
    param($Call, $Reply, $Headers, $Failure)
    if (-not $Off.Tell) { return }
    $quote = { param([string]$Text) "'" + $Text.Replace("'", "''") + "'" }
    $text = "Invoke-MgGraphRequest -Method $($Call.Method) -Uri $(& $quote ([string]$Call.Uri))"
    if ($Call.Body -is [string]) { $text += " -ContentType $(& $quote ([string]$Call.ContentType)) -Body $(& $quote $Call.Body)" }
    if ($Failure) { $said = if ($Failure.Lost) { 'No answer' } else { "Error $(if ($Failure.Status) { $Failure.Status })" }; $said = "${said}: $($Failure.Text)" }
    elseif ($Call.Uri -match '/copy(\?|\z)') { $said = "Accepted. Microsoft's servers do the copying from here on$(if ($Headers -and @($Headers.Keys | Where-Object { [string]$_ -eq 'Location' }).Count) { ', and there is an address to ask how far they are' })." }
    elseif ($null -ne $Reply -and $Reply.PSObject.Properties['value']) { $said = "OK, $(@($Reply.value | Where-Object { $_ }).Count) entries$(if ($Reply.'@odata.nextLink') { ', and there are more' })" }
    elseif ($null -ne $Reply -and $Reply.name) { $said = "OK: $($Reply.name)" }
    else { $said = 'OK' }
    Send-OffCommand $text $said
}

# Reads are tried again while the connection is gone ($Off.Patience). A change is not: it may have arrived. The run looks after that.
# What it throws has the answer in Exception.Data: OffStatus (410), OffCode ('resyncRequired'), OffLost, OffText.
function Invoke-OffGraph {
    [CmdletBinding()]
    param(
        [ValidateSet('GET', 'POST', 'PATCH', 'DELETE', 'PUT')][string]$Method = 'GET',
        [Parameter(Mandatory = $true)][string]$Uri,
        $Body,
        [switch]$All,
        [string]$InputFile,
        [string]$ContentType,
        [hashtable]$Headers,       # for example @{ ConsistencyLevel = 'eventual' }; sent with every page
        [switch]$WithHeaders       # returns @{ Body; Headers } instead of the answer: the copy request answers only with a Location header. Not with -All.
                                   # Headers is a hashtable with one text for each name: $r.Headers.Location
    )
    if ($WithHeaders -and $All) { throw 'Invoke-OffGraph reads the headers of one answer, so -WithHeaders does not go with -All.' }
    if ($Uri -notmatch '^https://') {
        $Uri = '/' + $Uri.TrimStart('/')
        if ($Uri -notmatch '^/(v1\.0|beta)/') { $Uri = '/v1.0' + $Uri }
        $Uri = 'https://graph.microsoft.com' + $Uri
    }
    $call = @{ Method = $Method; OutputType = 'PSObject'; ErrorAction = 'Stop' }
    if ($Headers) { $call.Headers = $Headers }
    if ($WithHeaders) { $call.ResponseHeadersVariable = 'replyHeaders' }
    if ($InputFile) {
        $call.InputFilePath = $InputFile
        $call.ContentType = if ($ContentType) { $ContentType } else { 'application/octet-stream' }
    }
    elseif ($null -ne $Body) {
        $text = if ($Body -is [string]) { $Body } else { ConvertTo-OffJson $Body }
        $call.ContentType = if ($ContentType) { $ContentType } else { 'application/json' }
        # Without a charset the cmdlet may encode the text as Latin-1, which breaks accents. Pure ASCII is safe everywhere.
        if ($call.ContentType -match 'json') { $text = [regex]::Replace($text, '[^\x00-\x7F]', { param($m) '\u{0:x4}' -f [int][char]$m.Value }) }
        $call.Body = $text
        # Where PowerShell module logging is on, Windows writes text parameters to the event log. A hashtable shows up there only as its type name.
        if ($Body -is [Collections.IDictionary] -and $Body.Contains('passwordProfile')) { $call.Body = [hashtable]$Body }
    }

    $items = New-Object Collections.ArrayList
    $visited = New-Object 'Collections.Generic.HashSet[string]'      # not a hashtable: two pages of a long list can differ only in the case of a letter
    while ($true) {
        # The sign-in goes along with every request, also to an address from an answer or from History.
        if ($Uri -notmatch '^https://graph\.microsoft\.com/') { throw 'That address does not belong to Microsoft Graph, so nothing was sent to it.' }
        # An ID or a saved address with /../ in it would lead to another person's data. After a # Windows leaves the rest out.
        if ($Uri.Contains('#') -or [Uri]::UnescapeDataString($Uri.Split('?')[0]) -match '\\|/\.{1,2}(/|\z)') { throw 'That address is damaged, so nothing was sent to it.' }
        $call.Uri = $Uri
        [void]$visited.Add($Uri)
        $reply = $null
        $gap = 1; $known = $Off.LostCount
        for ($try = 1; ; $try++) {
            $clock = [Diagnostics.Stopwatch]::StartNew()
            $replyHeaders = $null       # filled by the cmdlet; never those of the try before
            try { $reply = Invoke-MgGraphRequest @call; $Off.LostSeconds = 0; $Off.LostCount = $known; Stop-OffWaiting; break }
            catch {
                $failure = $_
                $info = Get-OffBaseErrorInfo $failure
                # The module throws this about an answer that is not JSON, after the change was accepted. So it counts as arrived or not, never as refused.
                if ($Method -ne 'GET' -and "$($failure.FullyQualifiedErrorId)" -like 'InvokeGraphContentTypeException*') {
                    $info.Lost = $true; $info.Text = 'Microsoft 365 answered in a way this app cannot read.'; $Off.LostCount++; $Off.LostSeconds = 0
                }
                Send-OffGraphCommand -Call $call -Failure $info
                if (-not $info.Lost) { $Off.LostSeconds = 0 }
                elseif ($Method -eq 'GET') {
                    $first = ($Off.LostSeconds -eq 0)
                    $gap = [Math]::Min(10, 2 * $gap)
                    $Off.LostSeconds += [Math]::Min(60, $clock.Elapsed.TotalSeconds) + $gap          # the clock goes on while the PC sleeps, and that is no lost connection
                    if ($Off.LostSeconds -le $Off.Patience) {
                        if ($first -and $Off.Patience -gt 60) { Send-OffRunEvent -Kind 'wait' -State 'running' -Message 'No connection to Microsoft 365. Waiting for it to come back, for up to 2 minutes.'; $Off.Waiting = $true }
                        if (Wait-OffSeconds $gap) { $try--; continue }
                    }
                }
                if (($info.Status -eq 429 -or $info.Status -eq 503) -and $try -le 4) {
                    $wait = 0
                    try { $wait = [int][Math]::Ceiling($failure.Exception.Response.Headers.RetryAfter.Delta.TotalSeconds) } catch { }
                    if ($wait -le 0 -and "$($failure.ErrorDetails.Message)" -match '(?im)^\s*Retry-After:\s*(\d{1,4})') { $wait = [int]$Matches[1] }
                    if ($wait -le 0) { $wait = [int][Math]::Pow(2, $try) }
                    if (Wait-OffSeconds ([Math]::Min($wait, 120))) { continue }
                }
                Stop-OffWaiting
                $readable = New-Object Exception($info.Text, $failure.Exception)
                $readable.Data['OffText'] = $info.Text; $readable.Data['OffStatus'] = $info.Status; $readable.Data['OffCode'] = $info.Code; $readable.Data['OffLost'] = $info.Lost
                throw $readable
            }
        }
        if ($reply -is [string]) {
            # 204 No Content comes back as an empty string
            if ([string]::IsNullOrWhiteSpace($reply)) { $reply = $null }
            elseif ($reply -match '^\s*[\{\[]') { $reply = ConvertFrom-Json -InputObject $reply }
        }
        Send-OffGraphCommand -Call $call -Reply $reply -Headers $replyHeaders
        if ($WithHeaders) {
            # the module gives a list of values for each name
            $answered = @{}
            if ($replyHeaders) { foreach ($pair in $replyHeaders.GetEnumerator()) { $answered[[string]$pair.Key] = @($pair.Value) -join ', ' } }
            return @{ Body = $reply; Headers = $answered }
        }
        if (-not $All) { return $reply }

        if ($null -ne $reply) {
            $hasValue = if ($reply -is [Collections.IDictionary]) { $reply.Contains('value') } else { $null -ne $reply.PSObject.Properties['value'] }
            if ($hasValue) { foreach ($item in $reply.value) { if ($null -ne $item) { [void]$items.Add($item) } } } else { [void]$items.Add($reply) }
        }
        $next = [string]$reply.'@odata.nextLink'
        if (-not $next) { return $items.ToArray() }
        # A partial list would look like a complete one, so a paging loop is an error.
        if ($visited.Contains($next)) { throw 'Microsoft 365 returned an endless list. Try again.' }
        $Uri = $next
    }
}

function ConvertTo-OffUser {
    param($GraphUser)
    return [pscustomobject][ordered]@{
        Id = [string]$GraphUser.id; Upn = [string]$GraphUser.userPrincipalName; DisplayName = [string]$GraphUser.displayName
        GivenName = [string]$GraphUser.givenName; Surname = [string]$GraphUser.surname; JobTitle = [string]$GraphUser.jobTitle; Department = [string]$GraphUser.department
        AccountEnabled = [bool]$GraphUser.accountEnabled; OnPremisesSynced = [bool]$GraphUser.onPremisesSyncEnabled
    }
}

# ---------------------------------------------------------------- modules

# Demo and tests replace the cmdlets with functions. Loading the real module then would put the live commands back on top.
function Test-OffBaseSimulated { return ([bool]$Off.Demo -or (Test-Path -LiteralPath 'function:\Connect-MgGraph')) }

# The newest copy on this PC with a version this app works with, or nothing.
function Get-OffBaseModule {
    param([string]$Name, $Found)
    $range = $OffBaseModules[$Name]
    if ($null -eq $Found) { $Found = @(Get-Module -ListAvailable -Name $Name -ErrorAction SilentlyContinue) }
    @($Found | Where-Object { $_.Name -eq $Name -and $_.Version -ge [version]$range.Minimum -and $_.Version -le [version]$range.Maximum }) | Sort-Object -Property Version -Descending | Select-Object -First 1
}

# Installed means: a version this app works with is there. Otherwise Version is the newest other one, which can be too old or too new.
function Get-OffBaseModuleStatus {
    $simulated = Test-OffBaseSimulated
    $found = if ($simulated) { @() } else { @(Get-Module -ListAvailable -Name @($OffBaseModules.Keys) -ErrorAction SilentlyContinue) }
    foreach ($name in @($OffBaseModules.Keys)) {
        $range = $OffBaseModules[$name]
        $use = if ($simulated) { [version]$range.Install } else { (Get-OffBaseModule -Name $name -Found $found).Version }
        $have = if ($use) { $use } else { $found | Where-Object { $_.Name -eq $name } | ForEach-Object { $_.Version } | Sort-Object -Descending | Select-Object -First 1 }
        @{ Name = $name; Installed = [bool]$use; Version = $(if ($have) { [string]$have } else { $null }); MinimumVersion = $range.Minimum; MaximumVersion = $range.Maximum; InstallVersion = $range.Install }
    }
}

# Group Policy can forbid scripts for the whole PC, and then even Microsoft's own modules do not load. $null when that is not the case.
function Get-OffBasePolicyProblem {
    $policy = ''
    try { $policy = [string](Get-ExecutionPolicy) } catch { }
    if (@('Restricted', 'AllSigned') -notcontains $policy) { return $null }
    return "This PC does not allow PowerShell scripts, and Microsoft's modules are scripts. The execution policy is $policy, set by Group Policy, so this app cannot change it. Ask whoever manages this PC to set it to RemoteSigned, or use another PC."
}

function Install-OffBaseModule {
    param([string[]]$Names)
    foreach ($n in $Names) { if (@($OffBaseModules.Keys) -notcontains $n) { throw "BAD_REQUEST|This app does not use a module called '$n'." } }
    if (-not (Test-OffBaseSimulated)) {
        [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
        $current = 'the package installer'
        try {
            Send-OffStatus -Message 'Preparing the PowerShell Gallery' -Percent 5
            Install-PackageProvider -Name NuGet -MinimumVersion 2.8.5.201 -Scope CurrentUser -Force -ForceBootstrap -Confirm:$false -ErrorAction Stop | Out-Null
            $done = 0
            foreach ($n in $Names) {
                $current = $n
                Send-OffStatus -Message "Installing $n. This can take a few minutes." -Percent ([int](10 + 85 * $done / $Names.Count))
                Install-Module -Name $n -RequiredVersion $OffBaseModules[$n].Install -Scope CurrentUser -Force -AllowClobber -Confirm:$false -ErrorAction Stop | Out-Null
                $done++
            }
        }
        catch {
            $policy = Get-OffBasePolicyProblem
            if ($policy) { throw "INSTALL_FAILED|Could not install ${current}. $policy" }
            throw "INSTALL_FAILED|Could not install ${current}: $(Get-OffErrorText $_) Check the internet connection and try again."
        }
    }
    $status = @(Get-OffBaseModuleStatus)
    $missing = @($status | Where-Object { $Names -contains $_.Name -and -not $_.Installed } | ForEach-Object { $_.Name })
    if ($missing.Count) { throw "INSTALL_FAILED|$($missing -join ' and ') was installed but Windows PowerShell cannot find it. Restart the app and try again." }
    Send-OffStatus -Message 'Modules installed' -Percent 100
    return $status
}

# Both modules must share one copy of the sign-in library, and that has to be arranged before the first of them is imported (SignInLibraries.cs).
function Initialize-OffBaseModules {
    if (Test-OffBaseSimulated) { return }
    $folders = @(foreach ($name in 'ExchangeOnlineManagement', 'Microsoft.Graph.Authentication') {
            $m = Get-OffBaseModule -Name $name
            if (-not $m) { throw "MODULE_FAILED|$name $($OffBaseModules[$name].Install) is not on this PC. Open Settings and install it there." }
            [string]$m.ModuleBase
        })
    try { [void]$Bridge.ShareSignInLibraries([string[]]$folders) }
    catch { throw "MODULE_FAILED|Could not prepare Microsoft's sign-in library: $(Get-OffErrorText $_)" }
}

# By file, so that it is exactly the version Initialize-OffBaseModules looked at.
function Import-OffBaseModule {
    param([string]$Name)
    if (Test-OffBaseSimulated) { return }
    $m = Get-OffBaseModule -Name $Name
    if (-not $m) { throw "MODULE_FAILED|$Name $($OffBaseModules[$Name].Install) is not on this PC. Open Settings and install it there." }
    try { Import-Module -Name ([string]$m.Path) -Global -ErrorAction Stop -WarningAction SilentlyContinue }
    catch {
        $policy = Get-OffBasePolicyProblem
        if ($policy) { throw "MODULE_FAILED|Could not load $Name. $policy" }
        throw "MODULE_FAILED|Could not load $Name $($m.Version): $((Get-OffErrorText $_).TrimEnd('.')). Its files may be damaged. Close this app, delete the folder $($m.ModuleBase), then connect again: the app will offer to install the module."
    }
}

# Exchange keeps the sign-in client it made first and hands it out again, so a second try would get the same broken one. Only that list is
# emptied: no account or token is read. Another module version can lack it, and then the second try goes ahead as it is.
function Clear-OffBaseExchangeClient {
    try {
        $flags = [Reflection.BindingFlags]'NonPublic, Public, Static'
        foreach ($asm in [AppDomain]::CurrentDomain.GetAssemblies()) {
            if ($asm.GetName().Name -ne 'Microsoft.Exchange.Management.AdminApiProvider') { continue }
            $type = $asm.GetType('Microsoft.Exchange.Management.AdminApiProvider.Authentication.MSALTokenProvider')
            if (-not $type) { continue }
            $field = $type.GetField('publicClientApplicationMap', $flags)
            if (-not $field) { continue }
            $map = $field.GetValue($null)
            if ($map) { [void]$map.Clear() }
        }
    }
    catch { }
}

# ---------------------------------------------------------------- tenant lock

# A tenant ID as lower-case text, or $null for anything that is not a real one.
function ConvertTo-OffBaseTenantId {
    param($Value)
    $g = [guid]::Empty
    if ([guid]::TryParse(([string]$Value).Trim(), [ref]$g) -and $g -ne [guid]::Empty) { return $g.ToString() }
    return $null
}

# "@Contoso.com" or "admin@contoso.com" -> "contoso.com". $null if it is not a domain name ("common" and "organizations" would let any tenant in).
function ConvertTo-OffBaseDomain {
    param($Value)
    $d = ([string]$Value).Trim().TrimEnd('.').ToLowerInvariant()
    $d = $d.Substring($d.LastIndexOf('@') + 1)
    try { $d = (New-Object Globalization.IdnMapping).GetAscii($d) } catch { return $null }
    if ($d -match '^([a-z0-9]([a-z0-9-]*[a-z0-9])?\.)+[a-z][a-z0-9-]*[a-z0-9]$') { return $d }
    return $null
}

# Reads which tenant Graph is really in. TenantId is $null when Graph does not say.
function Get-OffBaseGraphTenant {
    $orgs = @(Invoke-OffGraph -Method GET -Uri '/organization' -All)
    $org = if ($orgs.Count -eq 1) { $orgs[0] } else { $null }
    $domains = @($org.verifiedDomains | Where-Object { $_ -and $_.name })
    $id = ConvertTo-OffBaseTenantId $org.id
    # The token names a tenant too. If both are known they must agree.
    $fromToken = ConvertTo-OffBaseTenantId (Get-MgContext).TenantId
    if ($fromToken -and $id -ne $fromToken) { $id = $null }
    return @{
        TenantId = $id; TenantName = [string]$org.displayName
        InitialDomain = [string]($domains | Where-Object { $_.isInitial } | Select-Object -First 1).name
        VerifiedDomains = @($domains | ForEach-Object { [string]$_.name })
    }
}

# $null when every Exchange connection is in the tenant, otherwise what is wrong. No answer counts as wrong.
function Get-OffBaseExchangeProblem {
    param([string]$TenantId, [string]$TenantName)
    $unknown = "Exchange Online did not confirm that it is connected to $TenantName."
    try { $connections = @(Get-ConnectionInformation -ErrorAction Stop | Where-Object { $_ }) } catch { return $unknown }
    if (-not $TenantId -or $connections.Count -eq 0) { return $unknown }
    foreach ($c in $connections) {
        $id = ConvertTo-OffBaseTenantId $c.TenantID
        if (-not $id) { return $unknown }
        if ($id -ne $TenantId) {
            $who = if ($c.UserPrincipalName) { " (signed in as $($c.UserPrincipalName))" } else { '' }
            return "Exchange Online connected to a different tenant than $TenantName$who."
        }
    }
    return $null
}

function Disconnect-OffBase {
    # Only call what is already loaded: auto-loading Exchange before Graph causes the sign-in library clash.
    if ((Test-Path -LiteralPath 'function:\Disconnect-ExchangeOnline') -or (Get-Module -Name ExchangeOnlineManagement)) {
        try { Disconnect-ExchangeOnline -Confirm:$false -ErrorAction Stop -WarningAction SilentlyContinue -InformationAction SilentlyContinue | Out-Null } catch { }
    }
    if ((Test-Path -LiteralPath 'function:\Disconnect-MgGraph') -or (Get-Module -Name Microsoft.Graph.Authentication)) {
        try { Disconnect-MgGraph -ErrorAction Stop | Out-Null } catch { }
    }
    $Off.Connected = $false; $Off.Tenant = $null; $Off.Account = $null; $Off.Profile = $null
}

# Returns nothing. Throws WRONG_TENANT and disconnects unless Graph and Exchange are both in the expected tenant right now.
function Assert-OffTenant {
    param([string]$ExpectedTenantId)
    $expected = ConvertTo-OffBaseTenantId $ExpectedTenantId
    $problem = $null
    if (-not $expected) { $problem = 'The app did not say which tenant it expects.' }
    elseif ($Off.Tenant -and $expected -ne (ConvertTo-OffBaseTenantId $Off.Tenant.TenantId)) { $problem = "This was meant for a different tenant than $($Off.Tenant.TenantName)." }
    else {
        try { $now = Get-OffBaseGraphTenant }
        catch { throw "TENANT_CHECK|Could not check which tenant you are connected to, so nothing was changed. $(Get-OffErrorText $_)" }
        if (-not $now.TenantId) { $problem = 'Microsoft Graph did not confirm which tenant it is connected to.' }
        elseif ($now.TenantId -ne $expected) { $problem = "You are connected to $($now.TenantName), which is a different tenant." }
        else { $problem = Get-OffBaseExchangeProblem -TenantId $expected -TenantName $now.TenantName }
    }
    if ($problem) {
        Disconnect-OffBase
        throw "WRONG_TENANT|$problem Nothing was changed and you have been disconnected. Connect to the client again."
    }
}

# ---------------------------------------------------------------- connect

# Turns a sign-in failure into "CODE|text". At = the sign-in that was going on in a window of Microsoft, for example 'sign-in 1 of 2: Microsoft 365'.
# That window belongs to Windows, not to this app, so it can still be there.
function ConvertTo-OffBaseSignInError {
    param($ErrorObject, [string]$Client, [string]$At)
    $message = if ($ErrorObject -is [Management.Automation.ErrorRecord]) { [string]$ErrorObject.Exception.Message } else { [string]$ErrorObject }
    if ($message -cmatch '^[A-Z][A-Z0-9_]+\|') { return $message }
    $info = Get-OffBaseErrorInfo $ErrorObject
    $deep = $info.Deep
    $where = if ($At) { " You were at $At." } else { '' }
    $close = if ($At) { ' If a Microsoft window is still open, close it.' } else { '' }
    if ($deep -match 'AADSTS(50020|90072|50177|50178)\b') { return "WRONG_TENANT|The account you signed in with does not belong to $Client. You have been disconnected. Connect again with an admin account from that tenant.$close" }
    if ($deep -match 'AADSTS(90002|900023)\b') { return "SIGNIN_FAILED|Microsoft does not know a tenant called $Client. Check the tenant domain in the client settings.$close" }
    if ($deep -match 'AADSTS65004\b') { return 'SIGNIN_CANCELLED|Sign-in was cancelled because the requested permissions were declined. Connect again and accept them to continue.' }
    if ($deep -match 'AADSTS(65001|90094|90095)\b') { return "SIGNIN_FAILED|Your account cannot approve the permissions this app needs in $Client. Ask a Global Administrator there to approve them, then connect again.$close" }
    if ($deep -notmatch 'AADSTS\d' -and (Test-OffBaseCancelled $deep)) { return "SIGNIN_CANCELLED|Sign-in was cancelled.$where Connect again when you are ready." }
    if ($deep -notmatch 'AADSTS\d' -and $deep -match ($OffBaseBrokerPattern + '|Method not found|MissingMethodException')) {
        return "SIGNIN_FAILED|Microsoft's sign-in window did not work on this PC, so you are not connected to $Client.$where$close Restart the app and try again. If it keeps failing, try another PC, or set up certificate sign-in for this client. Microsoft said: $($info.Text)"
    }
    $text = $info.Text
    if ($At -and $text -notmatch '[.!?]$') { $text += '.' }
    return "SIGNIN_FAILED|Could not connect to ${Client}: $text$where$close"
}

function Test-OffBaseCancelled {
    param([string]$Deep)
    return ($Deep -match 'authentication_cancell?ed|user_?cancell?ed|user cancell?ed|cancell?ed by (the )?user|cancell?ed (the )?(authentication|sign|log)|(operation|task) was cancell?ed|(OperationCanceled|TaskCanceled)Exception|0x800704C7')
}

# Is it the address of a document library? The same rule as Copies.IsLibrary: without one there is no step 18.
function Test-OffBaseLibrary {
    param([string]$Url)
    $u = $null
    return ([Uri]::TryCreate($Url.Trim(), [UriKind]::Absolute, [ref]$u) -and $u.Scheme -eq 'https' -and $u.Host -like '*.sharepoint.com' -and $u.AbsolutePath.Trim('/') -ne '' -and -not $u.AbsolutePath.StartsWith('/:'))
}

function Connect-OffBase {
    param($ClientProfile)
    if (-not $ClientProfile) { throw 'BAD_REQUEST|No client was chosen.' }
    $pinned = ConvertTo-OffBaseTenantId $ClientProfile.TenantId
    $domain = ConvertTo-OffBaseDomain $ClientProfile.TenantDomain
    if (([string]$ClientProfile.TenantId).Trim() -and -not $pinned) { throw 'BAD_PROFILE|The tenant ID saved for this client is not valid. Open the client settings, check the tenant domain and save it again.' }
    if (-not $pinned -and -not $domain) { throw 'BAD_PROFILE|This client has no valid tenant domain. Open the client settings and enter one, for example contoso.com.' }
    $client = if ($domain) { $domain } elseif ($ClientProfile.TenantName) { [string]$ClientProfile.TenantName } else { $pinned }

    $useCertificate = $ClientProfile.AuthMode -eq 'certificate'
    $appId = ([string]$ClientProfile.AppClientId).Trim()
    $thumbprint = [string]$ClientProfile.CertificateThumbprint -replace '[^0-9A-Fa-f]', ''      # copying it from Windows adds spaces and a hidden character
    if ($useCertificate -and (-not $appId -or -not $thumbprint)) { throw 'BAD_PROFILE|Certificate sign-in needs an application ID and a certificate thumbprint. Add them in the client settings.' }

    $scopes = @($OffBaseScopes)
    if ($ClientProfile.SharePoint -and ($ClientProfile.SharePoint.Enabled -or (Test-OffBaseLibrary $ClientProfile.SharePoint.CopyLibraryUrl))) { $scopes += 'Sites.ReadWrite.All' }
    if (-not $useCertificate) { $scopes += 'Directory.AccessAsUser.All' }
    else { $scopes += 'User-PasswordProfile.ReadWrite.All', 'User.RevokeSessions.All' }      # an app gets no rights from an admin's role: steps 2 and 14 need these

    # Both modules sign in by themselves, each in a window of its own. With a certificate, and in the demo, there is no window.
    $windows = -not $useCertificate -and -not $Off.Demo
    $at = ''
    Disconnect-OffBase
    try {
        # Graph first, then Exchange. The other way round the two modules load clashing versions of the sign-in library.
        Send-OffStatus -Message 'Loading the Microsoft 365 modules' -Percent 5
        Initialize-OffBaseModules
        Import-OffBaseModule 'Microsoft.Graph.Authentication'
        $graph = @{ TenantId = $(if ($pinned) { $pinned } else { $domain }); ContextScope = 'Process'; NoWelcome = $true; ErrorAction = 'Stop'; WarningAction = 'SilentlyContinue' }
        if ($useCertificate) {
            Send-OffStatus -Message 'Signing in to Microsoft 365 with the certificate' -Percent 15
            $graph.ClientId = $appId; $graph.CertificateThumbprint = $thumbprint
        }
        else {
            if ($windows) { $at = 'sign-in 1 of 2: Microsoft 365' }
            Send-OffStatus -Message $(if ($windows) { 'Sign-in 1 of 2: Microsoft 365. Use your admin account for this client.' } else { 'Connecting to Microsoft 365' }) -Percent 15
            $graph.Scopes = $scopes
        }
        # The module repeats a request by itself after 429, 503 and 504, also a POST, and that could start a OneDrive copy twice. Invoke-OffGraph repeats what is safe.
        # Only here, before the sign-in: the command drops the module's connection. After the first request with a full address the module doesn't know the
        # sign-in server any more, so it can't build a new one, and every request ends with "Invalid URI". tests/Module.Tests.ps1 shows both.
        try { Set-MgRequestContext -MaxRetry 0 -Confirm:$false -ErrorAction Stop | Out-Null } catch { }
        $clock = [Diagnostics.Stopwatch]::StartNew()
        try { Connect-MgGraph @graph | Out-Null }
        catch {
            # Running out of time looks exactly like closing the window, except for how long it took.
            $deep = (Get-OffBaseErrorInfo $_).Deep
            if ($useCertificate -or $deep -match 'AADSTS\d' -or $clock.Elapsed.TotalSeconds -lt ($OffBaseSignInSeconds - 5) -or -not ((Test-OffBaseCancelled $deep) -or $deep -match 'timed?[ -]?out')) { throw }
            throw "SIGNIN_TIMEOUT|Sign-in 1 of 2 (Microsoft 365) was not finished in time, so Microsoft ended it. If a Microsoft window is still open, close it. Then connect again and have your second factor ready. If you don't see a window, click 'Microsoft sign-in' in the taskbar."
        }
        $at = ''
        $context = Get-MgContext
        if (-not $context) { throw 'Microsoft Graph did not keep the sign-in. Try again.' }

        Send-OffStatus -Message 'Checking the tenant' -Percent 45
        $tenant = Get-OffBaseGraphTenant
        $again = 'You have been disconnected. Connect again with an admin account from that tenant.'
        if (-not $tenant.TenantId) { throw "WRONG_TENANT|Microsoft Graph did not confirm that it is connected to $client. $again" }
        $name = if ($tenant.TenantName) { $tenant.TenantName } else { $tenant.InitialDomain }
        $verified = @($tenant.VerifiedDomains | ForEach-Object { ConvertTo-OffBaseDomain $_ } | Where-Object { $_ })
        if ($pinned -and $tenant.TenantId -ne $pinned) { throw "WRONG_TENANT|You signed in to $name, but this client is $client. $again" }
        # Also with a pinned tenant: the domain is what the technician sees on screen, so it must belong to the tenant that gets changed.
        if ($domain -and $verified -notcontains $domain) { throw "WRONG_TENANT|You signed in to $name, which does not own the domain $domain. $again If the client changed its domain, update it in the client settings first." }

        $account = [string]$context.Account
        if ($useCertificate) { $account = if ($context.AppName) { [string]$context.AppName } else { "App $appId" } }
        elseif (-not $account) { throw "WRONG_TENANT|Microsoft Graph did not say which account signed in to $name. $again" }
        # A guest or partner account can open this tenant in Graph, but Exchange would silently open that account's own tenant.
        elseif ($account -match '#EXT#' -or $verified -notcontains (ConvertTo-OffBaseDomain $account)) { throw "WRONG_TENANT|$account belongs to another tenant and is only a guest in $name. $again" }

        Send-OffStatus -Message 'Connecting to Exchange Online' -Percent 60
        Import-OffBaseModule 'ExchangeOnlineManagement'
        $exchange = @{ ShowBanner = $false; CommandName = $OffBaseExchangeCommands; ErrorAction = 'Stop'; WarningAction = 'SilentlyContinue' }
        if ($useCertificate) { $exchange.AppId = $appId; $exchange.CertificateThumbprint = $thumbprint; $exchange.Organization = $tenant.InitialDomain }
        else { $exchange.UserPrincipalName = $account }
        if ((Get-Command Connect-ExchangeOnline).Parameters.ContainsKey('SkipLoadingFormatData')) { $exchange.SkipLoadingFormatData = $true }     # Microsoft's advice for a program that hosts PowerShell
        if ($windows) {
            $at = 'sign-in 2 of 2: Exchange'
            Send-OffStatus -Message 'Sign-in 2 of 2: Exchange. Use the same admin account.' -Percent 65
        }
        try { Connect-ExchangeOnline @exchange | Out-Null }
        catch {
            $deep = (Get-OffBaseErrorInfo $_).Deep
            $broker = $deep -match $OffBaseBrokerPattern
            if ($useCertificate -or -not $broker -or $deep -match 'AADSTS\d' -or (Test-OffBaseCancelled $deep) -or -not (Get-Command Connect-ExchangeOnline).Parameters.ContainsKey('DisableWAM')) { throw }
            Send-OffStatus -Message $(if ($windows) { 'Sign-in 2 of 2: Exchange. The first window did not work, so Microsoft opens another one. Use the same admin account.' } else { 'Connecting to Exchange Online again' }) -Percent 70
            Clear-OffBaseExchangeClient
            Connect-ExchangeOnline @exchange -DisableWAM | Out-Null
        }
        $at = ''

        Send-OffStatus -Message 'Checking the Exchange Online tenant' -Percent 90
        $problem = Get-OffBaseExchangeProblem -TenantId $tenant.TenantId -TenantName $name
        if ($problem) { throw "WRONG_TENANT|$problem $(if ($windows) { 'You have been disconnected. Connect again and use the same admin account in both sign-ins.' } else { $again })" }

        $granted = @($context.Scopes)
        $tenant.TenantName = $name
        $tenant.Account = $account
        $tenant.MissingPermissions = @($scopes | Where-Object { $granted -notcontains $_ })
        $Off.Profile = $ClientProfile; $Off.Tenant = $tenant; $Off.Account = $account; $Off.Connected = $true
        Send-OffStatus -Message "Connected to $name" -Percent 100
        return $tenant
    }
    catch {
        $text = ConvertTo-OffBaseSignInError $_ $client $at
        Disconnect-OffBase
        throw $text
    }
}

# ---------------------------------------------------------------- people

function Search-OffBaseUser {
    param([string]$Query)
    $q = ($Query -replace '[\x00-\x1F\x7F]+', ' ').Trim()
    if ($q.Length -gt 100) { $q = $q.Substring(0, 100).Trim() }
    $eventual = @{ ConsistencyLevel = 'eventual' }
    $properties = 'displayName', 'givenName', 'surname', 'userPrincipalName', 'mail'
    $common = '$count=true&$top=25&$select=' + $OffUserSelect
    $noGuests = "userType ne 'Guest'"
    $ordered = '&$orderby=displayName&$filter=' + [Uri]::EscapeDataString($noGuests)
    if ($q) {
        # $search: each clause is one double-quoted "property:text", so \ and " inside the text need a backslash
        $text = $q.Replace('\', '\\').Replace('"', '\"')
        $search = ($properties | ForEach-Object { '"' + $_ + ':' + $text + '"' }) -join ' OR '
        try { $reply = Invoke-OffGraph -Uri ("/users?$common$ordered" + '&$search=' + [Uri]::EscapeDataString($search)) -Headers $eventual }
        catch {
            if ((Get-OffBaseErrorInfo $_).Status -ne 400) { throw }
            # Graph rejected the search text: fall back to a plain "starts with" filter
            $literal = $q.Replace("'", "''")
            $filter = "$noGuests and (" + (($properties | ForEach-Object { "startswith($_,'$literal')" }) -join ' or ') + ')'
            $reply = Invoke-OffGraph -Uri ("/users?$common" + '&$filter=' + [Uri]::EscapeDataString($filter)) -Headers $eventual
        }
    }
    else { $reply = Invoke-OffGraph -Uri "/users?$common$ordered" -Headers $eventual }
    @($reply.value) | Where-Object { $_ -and $_.userType -ne 'Guest' } | ForEach-Object { ConvertTo-OffUser $_ } | Sort-Object DisplayName, Upn | Select-Object -First 25
}

function Resolve-OffBaseUser {
    param([string[]]$Upns)
    $found = New-Object Collections.ArrayList
    $notFound = New-Object Collections.ArrayList
    $seen = @{}
    foreach ($entry in $Upns) {
        $upn = ([string]$entry).Trim()
        if (-not $upn -or $seen.ContainsKey($upn)) { continue }
        $seen[$upn] = $true
        $user = $null
        if ($upn -match '^[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}$') {        # an object Id: somebody from an earlier run, whose address can be another one now
            try { $user = Invoke-OffGraph -Uri ("/users/$upn" + '?$select=' + $OffUserSelect) }
            catch { if (-not (Test-OffNotFound $_)) { throw } }
        }
        elseif ($upn -match '^[^@\s]+@[^@\s]+$') {
            try { $user = Invoke-OffGraph -Uri ("/users/$([Uri]::EscapeDataString($upn))" + '?$select=' + $OffUserSelect) }
            catch { if (-not (Test-OffNotFound $_) -and (Get-OffBaseErrorInfo $_).Status -ne 400) { throw } }
            if (-not $user -or -not $user.id) {
                # Perhaps it is somebody's main email address, and the sign-in name is another one. Only when that is one person for sure: an alias
                # can be a shared address, and a guest's address belongs to another company.
                $user = $null
                try {
                    $filter = [Uri]::EscapeDataString("mail eq '" + $upn.Replace("'", "''") + "'")
                    $hits = @((Invoke-OffGraph -Uri ('/users?$filter=' + $filter + '&$top=3&$select=' + $OffUserSelect)).value | Where-Object { $_ -and $_.id })
                    if ($hits.Count -eq 1 -and [string]$hits[0].userType -ne 'Guest') { $user = $hits[0] }
                }
                catch { if (-not (Test-OffNotFound $_) -and (Get-OffBaseErrorInfo $_).Status -ne 400) { throw } }
            }
        }
        if (-not $user -or -not $user.id) { [void]$notFound.Add($upn); continue }
        if ($seen.ContainsKey("id:$($user.id)")) { continue }
        $seen["id:$($user.id)"] = $true
        [void]$found.Add((ConvertTo-OffUser $user))
    }
    return @{ Found = $found.ToArray(); NotFound = $notFound.ToArray() }
}

function Get-OffBasePreflight {
    param($Users, $Actions, $Options)
    $list = @($Users | Where-Object { $_ })
    $ids = @($Actions | Where-Object { $_ } | ForEach-Object { [int]$_ })
    $i = 0
    foreach ($u in $list) {
        if (Test-OffRunCancelled) { throw 'CANCELLED|The check was stopped.' }
        Send-OffStatus -Message "Checking $(if ($u.DisplayName) { $u.DisplayName } else { $u.Upn }) ($($i + 1) of $($list.Count))" -Percent ([int](100 * $i / $list.Count))
        $i++
        try { Get-OffPreflight -User $u -Actions $ids -Options $Options | Select-Object -Last 1 }
        catch {
            if ($_.Exception.Message -clike 'WRONG_TENANT|*') { throw }
            throw "Could not check $($u.Upn): $(Get-OffErrorText $_)"
        }
    }
}

# ---------------------------------------------------------------- dispatcher

# Returns one JSON string or throws. "CODE|text" keeps its code, everything else is thrown as readable text.
function Invoke-OffboardCommand {
    param([string]$Cmd, [string]$ArgsJson)
    $ErrorActionPreference = 'Stop'       # applies to the engine functions called from here too
    $ConfirmPreference = 'None'
    $Off.Patience = 10; $Off.LostSeconds = 0        # a run waits longer
    try {
        $a = if ([string]::IsNullOrWhiteSpace($ArgsJson)) { $null } else { ConvertFrom-Json -InputObject $ArgsJson }
        if (@('searchUsers', 'resolveUsers', 'preflight', 'checkCopy', 'run') -contains $Cmd -and -not $Off.Connected) { throw 'NOT_CONNECTED|Connect to the client first.' }
        switch ($Cmd) {
            'checkModules' { $result = @(Get-OffBaseModuleStatus) }
            'installModules' { $result = @(Install-OffBaseModule -Names @($a.Names | Where-Object { $_ })) }
            'connect' { $result = Connect-OffBase $a.Profile }
            'searchUsers' { $result = @(Search-OffBaseUser -Query $a.Query) }
            'resolveUsers' { $result = Resolve-OffBaseUser -Upns @($a.Upns) }
            'preflight' {
                Assert-OffTenant -ExpectedTenantId $Off.Tenant.TenantId
                $result = @(Get-OffBasePreflight -Users $a.Users -Actions $a.Actions -Options $a.Options)
            }
            'checkCopy' {
                Assert-OffTenant -ExpectedTenantId $Off.Tenant.TenantId
                $result = @(Get-OffCopyCheck -Users $a.Users -Options $a.Options -Names $a.Names -Earlier $a.Earlier -OneDrive ([bool]$a.OneDrive))
            }
            'run' {
                if (-not $a.ProfileId -or [string]$a.ProfileId -ne [string]$Off.Profile.Id) { throw 'WRONG_CLIENT|This run is for another client than the one you are signed in to. Nothing was changed. Connect again.' }
                Assert-OffTenant -ExpectedTenantId $a.ExpectedTenantId
                $result = Invoke-OffRun -Request $a | Select-Object -Last 1
            }
            'disconnect' { Disconnect-OffBase; $result = $null }
            'cancel' { $result = $null }  # the host handles it on the pipe thread
            default { throw "UNKNOWN_COMMAND|The engine does not know the command '$Cmd'." }
        }
        return (ConvertTo-OffJson $result)
    }
    catch {
        $message = [string]$_.Exception.Message
        if ($message -cmatch '^[A-Z][A-Z0-9_]+\|') { throw $message }
        throw (Get-OffErrorText $_)
    }
}
