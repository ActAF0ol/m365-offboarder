# Engine.Copy.ps1 - step 18: copies a person's OneDrive to the client's archive library on SharePoint. The rules are in CONTRACT.md, "OneDrive copy".
# Public: Get-OffCopyCheck, Invoke-OffActCopyOneDrive, Test-OffCopyPending, Get-OffCopyLicenseReason. Everything else here is a private helper.
#
# The OneDrive is only read. The only changes are one new folder in the archive and the copy requests.

$global:OffCopyMaxItems = 30000                # Microsoft's limits for one copy
$global:OffCopyMaxBytes = 100GB
$global:OffCopyReadMax = 100000                # a OneDrive with more than this is not counted to the end
$global:OffCopyMaxPath = 400                   # characters, from the site to the file name
$global:OffCopyBusySeconds = 300               # how long to wait in all when Microsoft is too busy for more requests
$global:OffCopyQuietMinutes = 60               # nothing new in the archive for this long = Microsoft's job is over
# The progress addresses of the copies this process started, by the ID of their folder. Some carry a key, so they are only kept in memory.
$global:OffCopyAddresses = @{}
$global:OffCopySelect = 'id,name,size,webUrl,createdDateTime,lastModifiedDateTime,folder,file,package,remoteItem,malware,deleted,root,parentReference'
$global:OffCopyStopped = 'CANCELLED|The check was stopped.'
$global:OffCopyHeld = @{ State = 'running'; Message = 'Microsoft is copying.' }
$global:OffCopyLater = "Keep the account and its licenses, and use 'Check the copy and finish' in History later."

# ---------------------------------------------------------------- small helpers

# A problem with a state of its own (CopyCheck.OneDrive) and a text that says what to do.
function New-OffCopyProblem {
    param([string]$State, [string]$Message)
    $x = New-Object Exception $Message
    $x.Data['OffCopyState'] = $State
    return $x
}

function Test-OffCopyProblem { param($ErrorRecord) return ($ErrorRecord.Exception.Data -and $ErrorRecord.Exception.Data.Contains('OffCopyState')) }

function Get-OffCopyWho { param($User) if ($User.DisplayName) { return [string]$User.DisplayName }; return [string]$User.Upn }

# Turns an error about a person's OneDrive into @{ State; Message }.
function Get-OffCopyTrouble {
    param($ErrorRecord, [string]$Who)
    if (Test-OffCopyProblem $ErrorRecord) { return @{ State = [string]$ErrorRecord.Exception.Data['OffCopyState']; Message = [string]$ErrorRecord.Exception.Message } }
    $i = Get-OffBaseErrorInfo $ErrorRecord
    if ($i.Status -eq 423 -or $i.Code -match 'locked') {
        return @{ State = 'locked'; Message = "The OneDrive of $Who is locked or archived, which happens when somebody has had no license for a while. Give the person a license with OneDrive, wait until it opens again (up to 48 hours), then try again." }
    }
    if ($i.Status -eq 403) {
        if ([string]$Off.Profile.AuthMode -eq 'certificate') { return @{ State = 'noAccess'; Message = "The app registration of this client has no access to the OneDrive of $Who. Check in Entra that it has the application permission Sites.ReadWrite.All and that an admin approved it, then try again." } }
        return @{ State = 'noAccess'; Message = "Your admin account has no access to the OneDrive of $Who. In the Microsoft 365 admin center, open the person under Active users, then OneDrive, and choose 'Create link to files'. Wait a few minutes, then try again. If the person never had a OneDrive, leave the copy out." }
    }
    if ($i.Status -eq 404) {
        return @{ State = 'none'; Message = "Microsoft finds no OneDrive for $Who. That does not prove that there is none, so look at the person's OneDrive tab in the Microsoft 365 admin center. If there is none, leave the copy out." }
    }
    return @{ State = 'failed'; Message = "The OneDrive of $Who could not be read. $(Get-OffActSentence $i.Text)" }
}

# The same for an error about the archive, as a text.
function Get-OffCopyArchiveTrouble {
    param($ErrorRecord)
    if (Test-OffCopyProblem $ErrorRecord) { return [string]$ErrorRecord.Exception.Message }
    $i = Get-OffBaseErrorInfo $ErrorRecord
    if ($i.Status -eq 403) { return 'Your admin account may not read or change the archive library. Give it the right to edit there, then try again.' }
    if ($i.Status -eq 423 -or $i.Code -match 'locked') { return 'The archive site is locked, so nothing can be added to it. Unlock it in the SharePoint admin center, then try again.' }
    return "The archive could not be used. $(Get-OffActSentence $i.Text)"
}

function Test-OffCopyStop { param($ErrorRecord) return ((Test-OffRunCancelled) -or $ErrorRecord.Exception.Message -clike 'CANCELLED|*') }

# IDs end up in addresses, and some of them come from a file. '' for anything that is not one.
function ConvertTo-OffCopyId {
    param($Value)
    $id = [string]$Value
    if ($id -match '\A[A-Za-z0-9!_.-]{1,400}\z' -and $id -notmatch '\A\.+\z') { return $id }
    return ''
}

# Dates come as text or as a date, with or without a time zone. Without one they are UTC. $null if there is none.
function ConvertTo-OffCopyUtc {
    param($Value)
    if ($Value -is [DateTimeOffset]) { return $Value.UtcDateTime }
    if ($Value -is [datetime]) { if ($Value.Kind -eq [DateTimeKind]::Local) { return $Value.ToUniversalTime() }; return [datetime]::SpecifyKind($Value, [DateTimeKind]::Utc) }
    $when = [datetime]::MinValue
    if ([datetime]::TryParse([string]$Value, [Globalization.CultureInfo]::InvariantCulture, [Globalization.DateTimeStyles]'AssumeUniversal, AdjustToUniversal', [ref]$when)) { return $when }
    return $null
}

function Format-OffCopyNumber { param([double]$Number) return $Number.ToString('N0', [Globalization.CultureInfo]::InvariantCulture) }
function Format-OffCopyCount { param([int]$Count, [string]$One, [string]$Many) if ($Count -eq 1) { return "1 $One" }; return "$(Format-OffCopyNumber $Count) $Many" }

# The same as Copies.Size in C#.
function Format-OffCopySize {
    param([double]$Bytes)
    $inv = [Globalization.CultureInfo]::InvariantCulture
    if ($Bytes -ge 1GB) { return ($Bytes / 1GB).ToString('0.0', $inv) + ' GB' }
    if ($Bytes -ge 1MB) { return ($Bytes / 1MB).ToString('0', $inv) + ' MB' }
    return [Math]::Ceiling($Bytes / 1KB).ToString('0', $inv) + ' KB'
}

# "1,202 files, 2 OneNote notebooks and 130 folders (3.4 GB)"
function Format-OffCopyContent {
    param($Content)
    $parts = @(Format-OffCopyCount $Content.Files 'file' 'files')
    if ($Content.Notebooks) { $parts += Format-OffCopyCount $Content.Notebooks 'OneNote notebook' 'OneNote notebooks' }
    if ($Content.Folders) { $parts += Format-OffCopyCount $Content.Folders 'folder' 'folders' }
    $text = $parts[-1]
    if ($parts.Count -gt 1) { $text = ($parts[0..($parts.Count - 2)] -join ', ') + " and $text" }
    return "$text ($(Format-OffCopySize $Content.Bytes))"
}

# What one call of the step, or one look for the Review page, keeps to itself. Skew = Microsoft's clock minus this PC's. Waited = seconds since the last news. At = what an error is about. Total and Done = files and folders for the progress bar.
function New-OffCopyWork { param($User) return @{ User = $User; At = 'archive'; Percent = -1; Clock = [Diagnostics.Stopwatch]::StartNew(); Skew = [TimeSpan]::Zero; Library = $null; FolderName = ''; Source = $null; Target = $null; Before = 0; Refused = @{}; Unclear = @{}; Born = $null; Waited = 0; Total = 0; Done = 0 } }

function Get-OffCopyNow { param($Work) return [datetime]::UtcNow + $Work.Skew }

function Get-OffCopyHeader {
    param($Headers, [string]$Name)
    if ($null -eq $Headers) { return '' }
    foreach ($key in @($Headers.Keys)) { if ([string]$key -eq $Name) { return [string](@($Headers[$key])[0]) } }
    return ''
}

function Set-OffCopyClock {
    param($Work, $Headers)
    $now = ConvertTo-OffCopyUtc (Get-OffCopyHeader $Headers 'Date')
    if ($now) { $Work.Skew = $now - [datetime]::UtcNow }
}

# A progress text, not more often than every five seconds.
function Send-OffCopyNews {
    param($Work, [string]$Text, [switch]$Now)
    if (-not $Now -and $Work.Clock.Elapsed.TotalSeconds -lt 5) { return }
    $Work.Clock.Restart(); $Work.Waited = 0
    if ($Work.Percent -ge 0) { Send-OffStatus -Message $Text -Percent $Work.Percent }
    else { Send-OffRunEvent -Kind 'copy' -User $Work.User -ActionId 18 -State 'running' -Message $Text -More @{ Total = $Work.Total; Done = $Work.Done } }
}

# Microsoft can ask for up to two minutes of patience at any request. Dot-source this where $work is known: then the screen hears something every 20 seconds.
$global:OffCopyPatience = {
    $calm = ${function:Wait-OffSeconds}
    function Wait-OffSeconds {
        param([double]$Seconds)
        while ($Seconds -gt 0) {
            $part = [Math]::Min(20, $Seconds)
            # Without a connection the run says so itself.
            if ($work.Waited + $part -gt 20 -and -not $Off.Waiting) { Send-OffCopyNews $work 'Waiting for Microsoft 365. The app goes on by itself.' -Now }
            $work.Waited += $part
            if (-not (& $calm $part)) { return $false }
            $Seconds -= $part
        }
        return (-not (Test-OffRunCancelled))
    }
}

# From here on there is something to count.
function Set-OffCopyCount { param($Ctx, $Work, [int]$Total, [int]$Missing) $Work.Total = $Total; $Work.Done = [Math]::Max(0, $Total - $Missing); $Ctx.CopyShown = @{ Total = $Work.Total; Done = $Work.Done } }

# Did the technician press "Finish later"? That is for all copies of the run.
function Test-OffCopyLater { return ($null -ne $Bridge -and [bool]$Bridge.LaterRequested) }

function Send-OffCopyRecord { param($Ctx) Send-OffRunEvent -Kind 'copy' -User $Ctx.User -ActionId 18 -State 'running' -Copy $Ctx.Copy }

# ---------------------------------------------------------------- sending something once

# One POST, sent once. Connect-OffBase switched off the repeats of Microsoft's module. Here it would be too late: see there.
# Returns @{ Body; Headers } or throws. OffWait in the error = the seconds Microsoft wants to be left alone.
function Send-OffCopyRequest {
    param([string]$Uri, $Body)
    $asked = @{ Wait = 0 }
    function Wait-OffSeconds { param([double]$Seconds) $asked.Wait = $Seconds; return $false }          # Invoke-OffGraph waits with this before it sends anything again after 429 or 503
    try { return (Invoke-OffGraph -Method POST -Uri $Uri -Body $Body -WithHeaders) }
    catch { $failure = $_; $failure.Exception.Data['OffWait'] = $asked.Wait; throw $failure }
}

# Did Microsoft clearly say no? Everything else, a 503 too, can have arrived.
function Test-OffCopyRefused { param($Info) return (-not $Info.Lost -and $Info.Status -ge 400 -and $Info.Status -lt 500) }

# ---------------------------------------------------------------- the archive

$global:OffCopyFixAddress = "Open the library in the browser and copy its address into the client's settings."

# The address of the library in the client's settings, as a Uri. Throws a sentence that says what to do.
function Get-OffCopyAddress {
    param($Options)
    $address = ([string]$Options.SharePoint.CopyLibraryUrl).Trim()
    $fix = $global:OffCopyFixAddress
    if (-not $address) { throw (New-OffCopyProblem 'failed' "This client has no library for OneDrive copies. $fix") }
    $u = $null
    if (-not [Uri]::TryCreate($address, [UriKind]::Absolute, [ref]$u) -or $u.Scheme -ne 'https' -or -not $u.IsDefaultPort -or $u.UserInfo -or -not $u.Host.EndsWith('.sharepoint.com', [StringComparison]::OrdinalIgnoreCase)) {
        throw (New-OffCopyProblem 'failed' "'$address' is not the address of a SharePoint library. $fix")
    }
    return $u
}

# Finds the library behind that address.
function Get-OffCopyLibrary {
    param($Options)
    $u = Get-OffCopyAddress $Options
    $address = $u.OriginalString; $fix = $global:OffCopyFixAddress
    $siteUri = "/sites/$($u.Host)"
    if ($u.AbsolutePath -match '^/(sites|teams)/[^/]+') { $siteUri += ':' + $Matches[0] }
    try {
        $siteId = [string](Invoke-OffGraph -Method GET -Uri ($siteUri + '?$select=id,webUrl')).id
        if (-not $siteId) { throw 'Microsoft 365 gave an empty answer.' }
        $drives = @(Invoke-OffGraph -Method GET -Uri "/sites/$siteId/drives?`$select=id,name,webUrl,driveType,quota" -All | Where-Object { $_ })
    }
    catch {
        $failure = $_
        $i = Get-OffBaseErrorInfo $failure
        if ($i.Status -eq 404) { throw (New-OffCopyProblem 'failed' "The SharePoint site of the archive was not found: $address. $fix") }
        if ($i.Status -eq 403) { throw (New-OffCopyProblem 'failed' 'Your admin account cannot open the SharePoint site of the archive. Make it a member of the site, then try again.') }
        throw $failure
    }
    # By address and never by name: the library called "Documents" is "Shared Documents" in its address, and other words in other languages.
    $want = [Uri]::UnescapeDataString($u.AbsolutePath).TrimEnd('/') + '/'
    $best = $null; $length = 0
    foreach ($d in $drives) {
        $w = $null
        if (-not [Uri]::TryCreate([string]$d.webUrl, [UriKind]::Absolute, [ref]$w) -or $w.Host -ne $u.Host) { continue }
        $path = [Uri]::UnescapeDataString($w.AbsolutePath).TrimEnd('/')
        if ($path.Length -gt $length -and $want.StartsWith("$path/", [StringComparison]::OrdinalIgnoreCase)) { $best = $d; $length = $path.Length }
    }
    $id = ConvertTo-OffCopyId $best.id
    if (-not $id) {
        $names = @($drives | ForEach-Object { [string]$_.name } | Where-Object { $_ })
        $there = if ($names.Count) { "The libraries on that site are: $(Format-OffActNames $names)." } else { 'That site has no library your account can see.' }
        throw (New-OffCopyProblem 'failed' "There is no library at $address. $there $fix")
    }
    return @{ Id = $id; Name = [string]$best.name; Url = [string]$best.webUrl; PathLength = $length - 1; Quota = $best.quota }
}

# The library that an earlier copy went to. The copy stays there, also when the client has got another archive since.
# Its ID comes from a file, so it only counts when it is on the same SharePoint as the client's archive.
function Get-OffCopyOldLibrary {
    param($Options, [string]$DriveId, [string]$Name)
    $u = Get-OffCopyAddress $Options
    $called = if ($Name) { "'$Name'" } else { 'of this copy' }
    try { $d = Invoke-OffGraph -Method GET -Uri "/drives/$DriveId"; $rootId = ConvertTo-OffCopyId (Invoke-OffGraph -Method GET -Uri "/drives/$DriveId/root").id }
    catch {
        $failure = $_
        $i = Get-OffBaseErrorInfo $failure
        if ($i.Status -eq 404) { throw (New-OffCopyProblem 'failed' "Microsoft does not find the library $called that this copy went to. Look into the recycle bin of its SharePoint site, or copy the OneDrive again in a new run.") }
        if ($i.Status -eq 403) { throw (New-OffCopyProblem 'failed' "Your admin account cannot open the library $called that this copy went to. Make it a member of that SharePoint site, then check again.") }
        throw $failure
    }
    $w = $null
    if ([string]$d.id -cne $DriveId -or -not $rootId -or -not [Uri]::TryCreate([string]$d.webUrl, [UriKind]::Absolute, [ref]$w) -or $w.Scheme -ne 'https' -or $w.Host -ne $u.Host) {
        throw (New-OffCopyProblem 'failed' "The library $called that this copy went to is not on the SharePoint of this client ($($u.Host)). Check the address of the archive in the client's settings, or compare the folder with the OneDrive by hand.")
    }
    return @{ Id = $DriveId; Name = [string]$d.name; Url = [string]$d.webUrl; PathLength = [Uri]::UnescapeDataString($w.AbsolutePath).Trim('/').Length; Quota = $d.quota; RootId = $rootId }
}

# What Microsoft says is left on the archive site, or $null.
function Get-OffCopyFree {
    param($Library)
    $q = $Library.Quota
    if ($null -eq $q) { try { $q = (Invoke-OffGraph -Method GET -Uri "/drives/$($Library.Id)").quota } catch { } }
    if ($null -eq $q -or $null -eq $q.remaining -or [double]$q.total -le 0) { return $null }
    return [double]$q.remaining
}

# Everything at the top of the library, for the names that are taken.
function Get-OffCopyTop {
    param($Library)
    @(Invoke-OffGraph -Method GET -Uri "/drives/$($Library.Id)/root/children?`$top=999&`$select=id,name,webUrl,createdDateTime,createdBy,folder,parentReference" -All | Where-Object { $_ })
}

# Two names with the same key are the same folder for SharePoint, or look the same to a person.
function Get-OffCopyNameKey { param([string]$Name) return (Get-OffSharePointName $Name).Normalize([Text.NormalizationForm]::FormC).ToLowerInvariant() }

# Why SharePoint does not take this name, or ''. The name is already without the characters it refuses.
function Get-OffCopyNameProblem {
    param([string]$Name)
    if (-not $Name) { return 'There is no folder name. Enter one.' }
    if ($Name -match '^(con|prn|aux|nul|com\d|lpt\d|forms|\.lock|desktop\.ini)$' -or $Name -match '_vti_') { return "SharePoint does not allow a folder called '$Name' here. Enter another name." }
    if ($Name -notmatch '[\p{L}\p{N}]') { return "'$Name' has no letter or number in it. Enter another name." }
    if ($Name.Length -gt 255) { return 'The folder name is too long. SharePoint takes at most 255 characters.' }
    return ''
}

# "First Last 2", then 3 and so on. $Used = keys of the names that can't be taken.
function Get-OffCopySuggestion {
    param([string]$Name, $Used)
    $base = $Name; $n = 2
    if ($Name -match '^(.*\S) (\d{1,2})$' -and [int]$Matches[2] -ge 2) { $base = $Matches[1]; $n = [int]$Matches[2] + 1 }
    if ($base.Length -gt 240) { $base = $base.Substring(0, 240).Trim() }
    while ($Used.ContainsKey((Get-OffCopyNameKey "$base $n"))) { $n++ }
    return "$base $n"
}

# Is this the folder that a create request without an answer made? Only if it is empty, new since that request and made by this account.
function Test-OffCopyOurs {
    param($Folder, $Made)
    if ($null -eq $Folder.folder -or "$($Folder.folder.childCount)" -ne '0') { return $false }
    $created = ConvertTo-OffCopyUtc $Folder.createdDateTime
    if (-not $created -or $created -lt $Made.FromUtc.AddSeconds(-2)) { return $false }          # Microsoft leaves out parts of a second
    if ([string]$Off.Profile.AuthMode -eq 'certificate') { $app = ([string]$Off.Profile.AppClientId).Trim(); return ($app -and [string]$Folder.createdBy.application.id -eq $app) }
    $by = $Folder.createdBy.user
    if ($Off.Account -and [string]$by.email -eq [string]$Off.Account) { return $true }
    if (-not $by.id) { return $false }
    return ([string]$by.id -eq [string](Invoke-OffGraph -Method GET -Uri '/me?$select=id').id)
}

# Creates the person's folder and returns it. Never hands out one that was there before.
# $Ctx.CopyMade remembers a create request without a clear answer, also for a second call of the step.
function New-OffCopyFolder {
    param($Ctx, $Work, [string]$Name)
    $library = $Work.Library
    $key = Get-OffCopyNameKey $Name
    $taken = "A folder called '$Name' is already in $($library.Name). Nothing was copied, and that folder was not touched. Choose another name on the Review page and run this step again."
    if ($Ctx.CopyMade -and ($Ctx.CopyMade.DriveId -cne $library.Id -or $Ctx.CopyMade.Key -cne $key)) { $Ctx.CopyMade = $null }
    for ($try = 1; ; $try++) {
        $there = @(Get-OffCopyTop $library | Where-Object { (Get-OffCopyNameKey $_.name) -ceq $key }) | Select-Object -First 1
        if ($there) {
            if ($Ctx.CopyMade -and (Test-OffCopyOurs $there $Ctx.CopyMade)) { $Ctx.CopyMade = $null; return $there }
            $Ctx.CopyMade = $null
            throw (New-OffCopyProblem 'failed' $taken)
        }
        $first = -not $Ctx.CopyMade
        if ($first) { $Ctx.CopyMade = @{ DriveId = $library.Id; Key = $key; FromUtc = (Get-OffCopyNow $Work) } }
        try {
            $folder = (Send-OffCopyRequest "/drives/$($library.Id)/root/children" @{ name = $Name; folder = @{}; '@microsoft.graph.conflictBehavior' = 'fail' }).Body
            if (-not (ConvertTo-OffCopyId $folder.id)) { throw 'Microsoft 365 gave an empty answer.' }
            $Ctx.CopyMade = $null
            return $folder
        }
        catch {
            $failure = $_
            $i = Get-OffBaseErrorInfo $failure
            if ($first -and (Test-OffCopyRefused $i)) { $Ctx.CopyMade = $null }
            if ($i.Status -eq 409 -and $first) { throw (New-OffCopyProblem 'failed' $taken) }
            if ((Test-OffCopyRefused $i) -and $i.Status -ne 409 -and $i.Status -ne 429) { throw $failure }
            if ($try -ge 4) { throw $failure }
            if (-not (Wait-OffSeconds ([Math]::Max(2 * $try, [double]$failure.Exception.Data['OffWait'])))) { throw $global:OffCopyStopped }
        }
    }
}

# ---------------------------------------------------------------- lists of files

# Items: id -> @{ Id; Name; Parent; Kind; Size; Made; Changed }. RootId = where the paths start. Link = the address for the changes since.
# Gone = IDs that were deleted. Cut = there was more than the app reads.
function New-OffCopyTree {
    param([string]$DriveId, [string]$RootId, [string]$Link)
    return @{ DriveId = $DriveId; RootId = $RootId; Link = $Link; Items = (New-Object 'Collections.Generic.Dictionary[string,object]' ([StringComparer]::Ordinal)); Gone = (New-Object 'Collections.Generic.HashSet[string]'); Cut = $false }
}

# Puts one page of an answer into the list. A later entry replaces an earlier one. With -Parent it returns the IDs of the folders that are new.
function Add-OffCopyPage {
    param($Tree, $Page, [string]$Parent)
    $has = $false
    if ($Page -is [Collections.IDictionary]) { $has = $Page.Contains('value') } elseif ($null -ne $Page) { $has = ($null -ne $Page.PSObject.Properties['value']) }
    if (-not $has) { throw 'Microsoft 365 gave an empty answer. Try again.' }
    $items = $Tree.Items
    foreach ($i in $Page.value) {
        $id = [string]$i.id
        if (-not $id) { continue }
        if ($null -ne $i.deleted) { [void]$items.Remove($id); [void]$Tree.Gone.Add($id); continue }
        [void]$Tree.Gone.Remove($id)
        if ($null -ne $i.root -and -not $Tree.RootId) { $Tree.RootId = $id }
        $kind = 'file'
        if ($null -ne $i.remoteItem) { $kind = 'shortcut' } elseif ($null -ne $i.malware) { $kind = 'blocked' } elseif ($null -ne $i.package) { $kind = 'notebook' } elseif ($null -ne $i.folder) { $kind = 'folder' }
        $up = [string]$i.parentReference.id
        if ($Parent) { $up = $Parent; if ($kind -eq 'folder' -and -not $items.ContainsKey($id) -and "$($i.folder.childCount)" -ne '0') { $id } }
        $items[$id] = @{ Id = $id; Name = [string]$i.name; Parent = $up; Kind = $kind; Size = $i.size; Made = $i.createdDateTime; Changed = $i.lastModifiedDateTime }
    }
}

# Reads a list to its end, page by page, so that Stop works in between. Returns the last page; $Take gets each one.
function Read-OffCopyPages {
    param($Tree, [string]$Uri, $Work, [string]$What, [scriptblock]$Take)
    $seen = New-Object 'Collections.Generic.HashSet[string]'
    while ($true) {
        if (Test-OffRunCancelled) { throw $global:OffCopyStopped }
        if (-not $seen.Add($Uri)) { throw 'Microsoft 365 returned an endless list. Try again.' }
        $page = Invoke-OffGraph -Method GET -Uri $Uri
        & $Take $page
        Send-OffCopyNews $Work "$What $(Format-OffCopyNumber $Tree.Items.Count) files and folders so far."
        $Uri = [string]$page.'@odata.nextLink'
        if (-not $Uri) { return $page }
        if ($Tree.Items.Count -gt $global:OffCopyReadMax) { $Tree.Cut = $true; return $page }
    }
}

# Follows a list of changes to its end and keeps the address for the next ones.
function Read-OffCopyChanges {
    param($Tree, [string]$Uri, $Work, [string]$What)
    $last = Read-OffCopyPages $Tree $Uri $Work $What { param($page) [void]@(Add-OffCopyPage $Tree $page) }
    $Tree.Link = [string]$last.'@odata.deltaLink'
}

# Reads folder by folder, starting with these. Folders that were not in the list yet are read too.
function Read-OffCopyFolders {
    param($Tree, $Start, $Work, [string]$What)
    $queue = New-Object 'Collections.Generic.Queue[string]'
    foreach ($id in @($Start)) { $queue.Enqueue($id) }
    while ($queue.Count) {
        $folder = $queue.Dequeue()
        $uri = "/drives/$($Tree.DriveId)/items/$folder/children?`$top=999&`$select=$($global:OffCopySelect)"
        [void](Read-OffCopyPages $Tree $uri $Work $What { param($page) foreach ($new in @(Add-OffCopyPage $Tree $page $folder)) { $queue.Enqueue($new) } })
        if ($Tree.Cut) { return }
    }
}

# Works out the paths from the IDs, in whatever order the entries came. What a copy can't bring along is left out and listed, except with -Everything.
# Found: path -> entry. All = entries with a way up to the root, Loose = those without. Orphans: parents that are not in the list.
function Get-OffCopyContent {
    param($Tree, [switch]$Everything)
    $items = $Tree.Items
    $c = @{
        Found = (New-Object 'Collections.Generic.Dictionary[string,object]' ([StringComparer]::OrdinalIgnoreCase)); Files = 0; Folders = 0; Notebooks = 0; Bytes = [double]0; All = 0
        Shortcuts = (New-Object Collections.ArrayList); Blocked = (New-Object Collections.ArrayList); Orphans = @{}; Loose = 0
    }
    $found = $c.Found
    # id -> the path that its children start with; $false = they don't count (inside a notebook or a shortcut); $null = no way up
    $below = New-Object 'Collections.Generic.Dictionary[string,object]' ([StringComparer]::Ordinal)
    if ($Tree.RootId) { $below[$Tree.RootId] = '' }
    $chain = New-Object 'Collections.Generic.Stack[object]'
    foreach ($start in $items.Values) {
        $at = $start.Id
        while (-not $below.ContainsKey($at)) {
            $below[$at] = $null                                       # also ends a circle
            $e = $items[$at]
            $chain.Push($e)
            $at = $e.Parent
            if (-not $items.ContainsKey($at) -and -not $below.ContainsKey($at)) { $c.Orphans[$at] = $true; break }
        }
        if ($chain.Count -eq 0) { continue }
        $base = if ($below.ContainsKey($at)) { $below[$at] } else { $null }
        while ($chain.Count) {
            $e = $chain.Pop()
            if ($null -eq $base) { $c.Loose++; continue }
            $c.All++
            if ($base -is [bool]) { $below[$e.Id] = $false; continue }
            $path = if ($base) { "$base/$($e.Name)" } else { $e.Name }
            $kind = $e.Kind
            $base = $path
            if ($found.ContainsKey($path)) { $n = 2; while ($found.ContainsKey("$path (number $n with this name)")) { $n++ }; $path = "$path (number $n with this name)"; $base = $path }      # both have to be in the archive
            if ($Everything) { $found[$path] = $e }
            elseif ($kind -eq 'shortcut') { [void]$c.Shortcuts.Add($path); $base = $false }
            elseif ($kind -eq 'blocked') { [void]$c.Blocked.Add($path); $base = $false }
            else {
                $found[$path] = $e
                if ($kind -eq 'folder') { $c.Folders++ }
                else { if ($kind -eq 'notebook') { $c.Notebooks++; $base = $false } else { $c.Files++ }; $c.Bytes += [double]$e.Size }
            }
            $below[$e.Id] = $base
        }
    }
    return $c
}

# ---------------------------------------------------------------- the OneDrive

# The person's OneDrive, or the one with a saved ID. Throws unless it belongs to this person.
function Get-OffCopyDrive {
    param($User, [string]$DriveId)
    $who = Get-OffCopyWho $User
    $person = [string]$User.Id
    if ($person -notmatch '\A[0-9A-Za-z-]+\z') { throw (New-OffCopyProblem 'failed' "$who has no directory Id. Search for the person again.") }
    if ($DriveId) { $drive = Invoke-OffGraph -Method GET -Uri "/drives/$DriveId" }
    else {
        try { $drive = Invoke-OffGraph -Method GET -Uri "/users/$person/drive" }
        catch {
            $failure = $_
            $i = Get-OffBaseErrorInfo $failure
            if ($i.Lost -or @(0, 423, 429, 503) -contains $i.Status) { throw $failure }
            # Microsoft supports the first address only with a normal sign-in, and the list also for an app.
            try { $own = @(Invoke-OffGraph -Method GET -Uri "/users/$person/drives" -All | Where-Object { $_ -and $_.driveType -eq 'business' -and [string]$_.owner.user.id -eq $person }) } catch { throw $failure }
            if ($own.Count -eq 0) { throw $failure }
            if ($own.Count -gt 1) { throw (New-OffCopyProblem 'failed' "Microsoft lists $($own.Count) OneDrives for $who and does not say which one is in use, so nothing in them was looked at. Copy the files by hand in the browser, and leave the copy out here.") }
            $drive = $own[0]
        }
    }
    $id = ConvertTo-OffCopyId $drive.id
    $owner = [string]$drive.owner.user.id
    if (-not $id -or -not $owner -or ($DriveId -and $id -cne $DriveId)) { throw (New-OffCopyProblem 'failed' 'Microsoft did not say whose OneDrive this is, so nothing in it was looked at. Try again.') }
    if ($owner -ne $person) {
        $name = if ($drive.owner.user.displayName) { [string]$drive.owner.user.displayName } else { 'somebody else' }
        throw (New-OffCopyProblem 'failed' "Microsoft returned the OneDrive of $name instead of the one of $who, so nothing in it was looked at. Look at the person's OneDrive tab in the Microsoft 365 admin center.")
    }
    return @{ Id = $id; Url = [string]$drive.webUrl }
}

# Takes out what lies in a deleted folder: Microsoft can report only the folder itself.
function Remove-OffCopyGone {
    param($Tree)
    if ($Tree.Gone.Count -eq 0) { return }
    do {
        $lost = New-Object Collections.ArrayList
        foreach ($e in $Tree.Items.Values) { if ($Tree.Gone.Contains($e.Parent)) { [void]$lost.Add($e.Id) } }
        foreach ($id in $lost) { [void]$Tree.Items.Remove($id); [void]$Tree.Gone.Add($id) }
    } while ($lost.Count)
}

# Works out what is in the OneDrive. Entries without a way up are looked up: a list with a hole in it must not pass as a full one.
function Complete-OffCopySource {
    param($Source)
    $tree = $Source.Tree
    $partial = 'Microsoft gave an incomplete list of the OneDrive. Try again in a few minutes.'
    if (-not $tree.RootId) { $tree.RootId = ConvertTo-OffCopyId (Invoke-OffGraph -Method GET -Uri "/drives/$($tree.DriveId)/root").id }
    if (-not $tree.RootId) { throw $partial }
    $looks = 0
    while ($true) {
        Remove-OffCopyGone $tree
        $content = Get-OffCopyContent $tree
        if ($tree.Cut -or $content.Loose -eq 0) { break }
        if ($content.Orphans.Count -eq 0) { throw $partial }
        foreach ($id in @($content.Orphans.Keys)) {
            if (Test-OffRunCancelled) { throw $global:OffCopyStopped }
            if (++$looks -gt 200 -or -not (ConvertTo-OffCopyId $id)) { throw $partial }
            try { [void]@(Add-OffCopyPage $tree @{ value = @(Invoke-OffGraph -Method GET -Uri "/drives/$($tree.DriveId)/items/$id`?`$select=$($global:OffCopySelect)") }) }
            catch {
                $failure = $_
                if (-not (Test-OffNotFound $failure)) { throw $failure }
                # Deleted meanwhile, or only hidden? What is in it says so.
                $kid = $null
                foreach ($e in $tree.Items.Values) { if ($e.Parent -ceq $id) { $kid = ConvertTo-OffCopyId $e.Id; break } }
                try { if ($kid) { $kid = (Invoke-OffGraph -Method GET -Uri "/drives/$($tree.DriveId)/items/$kid`?`$select=id").id } }
                catch { $failure = $_; if (-not (Test-OffNotFound $failure)) { throw $failure }; $kid = $null }
                if ($kid) { throw $partial }
                [void]$tree.Gone.Add($id)
            }
        }
    }
    if ($content.All -eq 0 -and [double](Invoke-OffGraph -Method GET -Uri "/drives/$($tree.DriveId)/root").folder.childCount -gt 0) { throw $partial }
    $Source.Content = $content
}

# Everything in the OneDrive. The caller has checked whose it is.
function Read-OffCopySource {
    param([string]$DriveId, $Work, [string]$What = 'Reading the OneDrive.')
    $source = @{ Tree = (New-OffCopyTree $DriveId); Content = $null }
    Send-OffCopyNews $Work $What -Now
    $uri = "/drives/$DriveId/root/delta"
    try { Read-OffCopyChanges $source.Tree "$uri`?`$top=999&`$select=$($global:OffCopySelect)" $Work $What }
    catch {
        $failure = $_
        if ($failure.Exception.Data['OffStatus'] -ne 400) { throw $failure }
        $source.Tree = New-OffCopyTree $DriveId                       # this server doesn't take the options
        Read-OffCopyChanges $source.Tree $uri $Work $What
    }
    Complete-OffCopySource $source
    return $source
}

# What changed in the OneDrive since it was read.
function Update-OffCopySource {
    param($Work)
    $tree = $Work.Source.Tree
    if ($tree.Link) {
        try { Read-OffCopyChanges $tree $tree.Link $Work 'Looking for changes in the OneDrive.'; Complete-OffCopySource $Work.Source; return }
        catch { $failure = $_; if (@(400, 404, 410) -notcontains $failure.Exception.Data['OffStatus']) { throw $failure } }
    }
    $Work.Source = Read-OffCopySource $tree.DriveId $Work
}

# Why Microsoft would not take this OneDrive in one copy, or ''.
function Get-OffCopyTooBig {
    param($Source, [string]$Who)
    $c = $Source.Content
    if (-not $Source.Tree.Cut -and $c.All -le $global:OffCopyMaxItems -and $c.Bytes -le $global:OffCopyMaxBytes) { return '' }
    $has = if ($Source.Tree.Cut) { "more than $(Format-OffCopyNumber $global:OffCopyReadMax) files and folders" } else { "$(Format-OffCopyNumber $c.All) files and folders, $(Format-OffCopySize $c.Bytes)" }
    return "The OneDrive of $Who is too big for one copy: $has. Microsoft copies at most $(Format-OffCopyNumber $global:OffCopyMaxItems) files and folders or $(Format-OffCopySize $global:OffCopyMaxBytes) at once. Copy it in parts by hand in the browser, and leave the copy out here."
}

# ---------------------------------------------------------------- Microsoft's progress address

# The address as a Uri when it may be called: https on Microsoft's own hosts. Otherwise $null.
function Get-OffCopyStatusUri {
    param([string]$Address)
    $u = $null
    if (-not $Address -or -not [Uri]::TryCreate($Address, [UriKind]::Absolute, [ref]$u)) { return $null }
    if ($u.Scheme -ne 'https' -or -not $u.IsDefaultPort -or $u.UserInfo) { return $null }
    if ($u.Host.EndsWith('.sharepoint.com', [StringComparison]::OrdinalIgnoreCase) -or $u.Host.EndsWith('.onedrive.com', [StringComparison]::OrdinalIgnoreCase)) { return $u }
    return $null
}

# The address for the record. Some carry a key, under any name, and those stay in memory: only one without parameters and signs that could hide them is saved.
function Get-OffCopyPlainUrl {
    param([string]$Address)
    $u = Get-OffCopyStatusUri $Address
    if ($u -and $u.AbsoluteUri -cnotmatch '[?#%@=;&]|eyJ') { return $u.AbsoluteUri }
}

# The text of an answer with an error code. PowerShell 5.1 leaves it out of its error.
function Get-OffCopyErrorBody {
    param($ErrorRecord)
    try {
        $stream = $ErrorRecord.Exception.Response.GetResponseStream()
        if ($stream.CanSeek) { $stream.Position = 0 }
        $text = (New-Object IO.StreamReader $stream).ReadToEnd().Trim()
        if ($text.StartsWith('{') -and $text.Length -lt 100000) { return (ConvertFrom-Json $text) }
    }
    catch { }
}

# @{ State = running | completed | failed | unknown; Percent; Error }. Only a hint: it is asked without a sign-in, and every problem means "not known".
# The error is not looked at with Get-OffErrorText: that would count as a lost connection to Microsoft 365.
function Get-OffCopyStatus {
    param([string]$Address)
    $s = @{ State = 'unknown'; Percent = 0; Error = '' }
    $u = Get-OffCopyStatusUri $Address
    if (-not $u) { return $s }
    $told = "Invoke-RestMethod -Method Get -Uri 'https://$($u.Host)/(key hidden)'"
    try { $a = Invoke-RestMethod -Uri $u -Method Get -MaximumRedirection 0 -TimeoutSec 10 -UseBasicParsing -ErrorAction Stop }
    catch {
        # A job that failed can come with an error code, and then the reason is in the text of the answer.
        $a = Get-OffCopyErrorBody $_
        if (-not $a.status) { Send-OffCommand $told "No progress to see: $($_.Exception.Message)"; return $s }
    }
    switch ([string]$a.status) {
        'completed' { $s.State = 'completed' }
        'failed' {
            $s.State = 'failed'
            $texts = @(@($a.error) + @($a.error.details) | Where-Object { $_ } | ForEach-Object { if ($_.message) { ([string]$_.message).TrimEnd('.') } else { [string]$_.code } } | Where-Object { $_ } | Select-Object -Unique)
            $s.Error = ConvertTo-OffOneLine (Hide-OffKeys (Format-OffActNames $texts 3))
        }
        { @('notStarted', 'inProgress', 'updating', 'waiting') -contains $_ } { $s.State = 'running' }
    }
    $percent = 0.0
    if ([double]::TryParse([string]$(if ($null -ne $a.percentageComplete) { $a.percentageComplete } else { $a.percentComplete }), [Globalization.NumberStyles]::Float, [Globalization.CultureInfo]::InvariantCulture, [ref]$percent)) { $s.Percent = [int][Math]::Max(0, [Math]::Min(100, $percent)) }
    Send-OffCommand $told "$(if ($a.status) { $a.status } else { 'An answer without a status' }), $($s.Percent)%$(if ($s.Error) { ": $($s.Error)" })"
    return $s
}

# ---------------------------------------------------------------- comparing

# The saved address for "what came in since", only when it really is one for this library: it is called with the sign-in, and it comes from a file.
function Get-OffCopySince {
    param([string]$Address, [string]$DriveId)
    # The text itself and not [Uri], which hides a part like /../ in it. Invoke-OffGraph refuses the same things.
    if ($Address -notmatch '\Ahttps://graph\.microsoft\.com/' -or $Address -match '[#\s]') { return '' }
    $path = [Uri]::UnescapeDataString($Address.Split('?')[0])
    if ($path -match '\\|/\.{1,2}(/|\z)') { return '' }
    $drive = [regex]::Escape($DriveId)
    if ($path -cmatch "\A[^/]+//[^/]+/v1\.0/drives(/$drive|\('$drive'\))/(root|items/[A-Za-z0-9!_.-]+)/(microsoft\.graph\.)?delta(\([^()]*\))?\z") { return $Address }
    return ''
}

function Get-OffCopyGoneText { param($Work, [string]$Name) return "The folder '$Name' is no longer in $($Work.Library.Name). Look into the recycle bin of the archive site, or copy the OneDrive again in a new run." }

# What is in the person's folder now.
function Update-OffCopyTarget {
    param($Work)
    $tree = $Work.Target
    $what = 'Looking at the archive.'
    if ($tree.Link) {
        try { Read-OffCopyChanges $tree $tree.Link $Work $what }
        catch { $failure = $_; if (@(400, 404, 410) -notcontains $failure.Exception.Data['OffStatus']) { throw $failure }; $tree.Cut = $true }
        # Microsoft reports only the folder, and what was in it would go on counting.
        if ($tree.Gone.Contains($tree.RootId)) { throw (New-OffCopyProblem 'failed' (Get-OffCopyGoneText $Work $Work.FolderName)) }
        if (-not $tree.Cut) { return }
        $tree.Link = ''                                               # too old for Microsoft, or too much happened in the library
    }
    $tree.Cut = $false
    $tree.Items.Clear(); $tree.Gone.Clear()
    Read-OffCopyFolders $tree $tree.RootId $Work $what
}

# Every path of the OneDrive against the archive. Odd = the name is there, but not the file: 'other' = something else has it, 'empty' = a file without its content.
# Unpacked = a notebook that arrived as a normal folder.
function Compare-OffCopy {
    param($Source, $Target)
    $missing = New-Object 'Collections.Generic.List[string]'
    $differs = New-Object 'Collections.Generic.List[string]'
    $unpacked = New-Object 'Collections.Generic.List[string]'
    $odd = @{}
    $found = $Target.Found
    foreach ($pair in $Source.Found.GetEnumerator()) {
        $path = $pair.Key; $a = $pair.Value; $b = $null
        if (-not $found.TryGetValue($path, [ref]$b)) { $missing.Add($path); continue }
        $isFile = ($b.Kind -eq 'file' -or $b.Kind -eq 'blocked')
        if ($a.Kind -eq 'file') {
            if (-not $isFile) { $missing.Add($path); $odd[$path] = 'other' }
            elseif ($null -ne $b.Size -and [double]$b.Size -eq 0 -and [double]$a.Size -gt 0) { $missing.Add($path); $odd[$path] = 'empty' }
            elseif ($null -eq $a.Size -or $null -eq $b.Size -or [double]$a.Size -ne [double]$b.Size) { $differs.Add($path) }
        }
        elseif ($a.Kind -eq 'folder') { if ($b.Kind -ne 'folder') { $missing.Add($path); $odd[$path] = 'other' } }
        elseif ($b.Kind -eq 'folder') { $unpacked.Add($path) }
        elseif ($b.Kind -ne 'notebook') { $missing.Add($path); $odd[$path] = 'other' }
    }
    foreach ($list in $missing, $differs, $unpacked) { $list.Sort([StringComparer]::OrdinalIgnoreCase) }
    return @{ Missing = $missing; Differs = $differs; Unpacked = $unpacked; Odd = $odd; Total = $Source.Found.Count; There = $Target; Short = 0; Lost = $missing.Count }
}

# How many of the files that the OneDrive had when the copy started are in neither place now. Only the number is known, not which ones.
# $Before = files then. A notebook that arrived as a folder does not count, so that this is rather too high than too low.
function Get-OffCopyShort {
    param($Source, $There, [int]$Before)
    $short = $Before - $Source.Files - $Source.Notebooks
    if ($short -le 0) { return 0 }
    foreach ($pair in $There.Found.GetEnumerator()) {
        if (@('folder', 'shortcut') -contains $pair.Value.Kind -or $pair.Key -match '\.(one|onetoc2)\z' -or $Source.Found.ContainsKey($pair.Key)) { continue }
        if (--$short -le 0) { return 0 }
    }
    return $short
}

# Up to 50 lines for the record: what is not there and why, or is different.
function Get-OffCopyNotes {
    param($Work, $Diff)
    $c = $Work.Source.Content
    $room = $global:OffCopyMaxPath - $Work.Library.PathLength - $Work.FolderName.Length - 2
    $lines = New-Object 'Collections.Generic.List[string]'
    $total = $Diff.Missing.Count + $Diff.Differs.Count + $Diff.Unpacked.Count + $c.Blocked.Count + $c.Shortcuts.Count
    foreach ($p in $Diff.Missing) {
        if ($lines.Count -ge 50) { break }
        $why = 'not in the archive'
        if ($Diff.Odd[$p] -eq 'other') { $why = 'not in the archive, something else has this name there' }
        elseif ($Diff.Odd[$p] -eq 'empty') { $why = 'the file in the archive is empty, its content is missing' }
        elseif ($Work.Unclear.ContainsKey($p)) { $why = "not in the archive, Microsoft answered with an error: $($Work.Unclear[$p])" }
        elseif ($Work.Refused.ContainsKey($p)) { $why = "not in the archive, Microsoft refused it: $($Work.Refused[$p])" }
        elseif ($p.Length -gt $room) { $why = "not in the archive, the path may be too long (SharePoint allows $($global:OffCopyMaxPath) characters)" }
        $lines.Add("${p}: $why")
    }
    # room for the other kinds, however much is missing
    $others = @(@($Diff.Differs | Select-Object -First 50 | ForEach-Object { "${_}: another size in the archive, please open it" }) +
        @($Diff.Unpacked | Select-Object -First 50 | ForEach-Object { "${_}: a OneNote notebook that arrived as a normal folder, please open it" }) +
        @($c.Blocked | Select-Object -First 50 | ForEach-Object { "${_}: not copied, Microsoft marked it as harmful" }) +
        @($c.Shortcuts | Select-Object -First 50 | ForEach-Object { "${_}: not copied, a shortcut to somebody else's files" }))
    $most = 50
    if ($total -gt 50) {
        $most = 49
        $keep = [Math]::Max(25, 49 - $others.Count)
        if ($lines.Count -gt $keep) { $lines.RemoveRange($keep, $lines.Count - $keep) }
    }
    foreach ($o in $others) { if ($lines.Count -lt $most) { $lines.Add($o) } }
    if ($total -gt $lines.Count) { $lines.Add("and $(Format-OffCopyNumber ($total - $lines.Count)) more") }
    return , @($lines | ForEach-Object { $t = ConvertTo-OffOneLine $_; if ($t.Length -gt 600) { $t.Substring(0, 600) } else { $t } })
}

# Compares both lists as they are now and writes the outcome into the record. -Quiet: the caller sends it.
function Update-OffCopyRecord {
    param($Ctx, $Work, [switch]$SameTarget, [switch]$Quiet)
    $partial = 'There are more files and folders than this app can read, so the copy could not be compared. Compare it by hand in the browser.'
    if (-not $SameTarget) { Update-OffCopyTarget $Work }
    if ($Work.Source.Tree.Cut -or $Work.Target.Cut) { throw $partial }
    $there = Get-OffCopyContent $Work.Target -Everything
    $diff = Compare-OffCopy $Work.Source.Content $there
    if ($diff.Lost -le [int]$Ctx.CopyLeave) {
        # this would be the end. Is the list still true?
        Update-OffCopySource $Work
        if ($Work.Source.Tree.Cut) { throw $partial }
        $diff = Compare-OffCopy $Work.Source.Content $there
    }
    $r = $Ctx.Copy; $c = $Work.Source.Content
    $Work.Before = [Math]::Max([int]$Work.Before, [int]$r.Files)
    $now = $c.Files + $c.Notebooks
    # Files that were there when the copy started count until they are found: they can have been deleted, or the list can be wrong.
    $diff.Short = Get-OffCopyShort $c $there $Work.Before
    $diff.Lost = $diff.Missing.Count + $diff.Short
    $notes = Get-OffCopyNotes $Work $diff
    if ($diff.Short -or ($Work.Before -and $now -eq 0)) {
        # the numbers of the start stay, for the next check
        $r.Files = $Work.Before
        $had = "The OneDrive had $(Format-OffCopyCount $Work.Before 'file' 'files') when the copy started and $(if ($now) { Format-OffCopyNumber $now } else { 'none' }) when it was checked."
        if ($diff.Short) {
            $had += " $(Format-OffCopyNumber $diff.Short) of them $(if ($diff.Short -eq 1) { 'is' } else { 'are' }) in neither place."
            # Names are known only from an earlier look.
            $named = ': not in the archive'
            $notes = @($notes) + @($r.Notes | Where-Object { $at = ([string]$_).IndexOf($named); $at -gt 0 -and $notes -notcontains $_ -and -not $there.Found.ContainsKey(([string]$_).Substring(0, $at)) })
        }
        else { $had += ' The archive has at least as many, but only the number was compared.' }
        $notes = @(@($had) + $notes | Select-Object -First 50)
    }
    else { $r.Files = $now; $r.Bytes = $c.Bytes }
    $r.Missing = $diff.Lost; $r.Differs = $diff.Differs.Count
    $r.Notes = @($notes)
    $r.CheckedUtc = Get-OffCopyNow $Work
    $r.State = if ($diff.Lost -eq 0) { 'done' } else { 'started' }
    $Ctx.CopyState = if ($diff.Lost -eq 0) { 'verified' } else { 'open' }
    if (-not $Quiet) { Send-OffCopyRecord $Ctx }
    return $diff
}

# ---------------------------------------------------------------- the copy

# Asks Microsoft once to copy one entry of the OneDrive ('root' = everything in it). Returns @{ Sent = accepted | refused | unknown; Why; Status }.
function Start-OffCopyJob {
    param($Ctx, $Work, [string]$ItemId, [string]$ParentId, [switch]$Quiet)
    $r = $Ctx.Copy
    $folder = [string]$r.TargetFolderId
    $before = @{ StartedUtc = $r.StartedUtc; StatusUrl = $r.StatusUrl; Known = $Ctx.CopyStatusUrl }
    $r.StartedUtc = Get-OffCopyNow $Work
    # The address of the job before must not speak for this one, whatever comes back now.
    $r.StatusUrl = $null; $Ctx.CopyStatusUrl = ''; $global:OffCopyAddresses.Remove($folder)
    $Ctx.CopySent = $true
    if (-not $Quiet) { Send-OffCopyRecord $Ctx }                      # before the request: the app can die right after it
    $body = @{ parentReference = @{ driveId = $r.TargetDriveId; id = $ParentId } }
    if ($ItemId -eq 'root') { $body.childrenOnly = $true }
    try { $reply = Send-OffCopyRequest "/drives/$($r.SourceDriveId)/items/$ItemId/copy" $body }
    catch {
        $i = Get-OffBaseErrorInfo $_
        if (-not (Test-OffCopyRefused $i)) { return @{ Sent = 'unknown'; Why = $i.Text; Status = $i.Status; Lost = $i.Lost } }
        # nothing was started, so everything is as it was
        $r.StartedUtc = $before.StartedUtc; $r.StatusUrl = $before.StatusUrl; $Ctx.CopyStatusUrl = $before.Known
        if ($before.Known) { $global:OffCopyAddresses[$folder] = $before.Known }
        if (-not $Quiet) { Send-OffCopyRecord $Ctx }
        return @{ Sent = 'refused'; Why = $i.Text; Status = $i.Status; Wait = [double]$_.Exception.Data['OffWait'] }
    }
    $u = Get-OffCopyStatusUri (Get-OffCopyHeader $reply.Headers 'Location')
    if ($u) {
        $Ctx.CopyStatusUrl = $u.AbsoluteUri
        $global:OffCopyAddresses[$folder] = $u.AbsoluteUri
        $r.StatusUrl = Get-OffCopyPlainUrl $u.AbsoluteUri
    }
    if (-not $Quiet) { Send-OffCopyRecord $Ctx }
    return @{ Sent = 'accepted'; Why = ''; Status = 202 }
}

# How far the requests of this run are.
function Get-OffCopyJobStatus {
    param($Ctx)
    $jobs = $Ctx.CopyJobs
    if (-not $jobs -or $jobs.All -lt 2) { return (Get-OffCopyStatus $Ctx.CopyStatusUrl) }
    # Several pieces are over when each of them is. The percentage is the part of them that is.
    $clock = [Diagnostics.Stopwatch]::StartNew()
    while ($jobs.Open.Count) {
        $s = if ($clock.Elapsed.TotalSeconds -gt 10 -or (Test-OffRunCancelled)) { @{ State = 'running'; Error = '' } } else { Get-OffCopyStatus $jobs.Open[0] }
        $s.Percent = [int][Math]::Floor(100 * ($jobs.All - $jobs.Open.Count) / $jobs.All)
        if (@('completed', 'failed') -notcontains $s.State) { return $s }
        if ($s.State -eq 'failed') { $jobs.Failed = $s }
        $jobs.Open.RemoveAt(0)
    }
    if ($jobs.Failed) { return $jobs.Failed }
    return @{ State = 'completed'; Percent = 100; Error = '' }
}

# Waits until everything is in the archive. Returns @{ Diff; Status; Stopped; Later; Quiet }. Diff is $null when Stop came first. Later = the technician does not
# want to wait. Quiet = nothing new for so many $Minutes, so Microsoft's job counts as over. After any sign of life it is the whole hour again: a second request
# could stop the first one. Rest = every piece that was asked for is there, and the others don't come by themselves. A look that fails is tried again twice.
function Watch-OffCopy {
    param($Ctx, $Work, [int]$Minutes = $global:OffCopyQuietMinutes)
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $w = @{ Diff = $null; Status = @{ State = 'unknown'; Percent = 0; Error = '' }; Stopped = $false; Later = $false; Quiet = $false; Rest = $false }
    $waited = 0; $ended = 0; $bad = 0; $lost = $Off.LostCount
    $mark = "$([int]$Ctx.Copy.Missing)|$($Work.Total)"; $idle = 0; $then = 0; $sent = -1; $sentAt = 0; $next = 0; $over = $false
    for ($n = 0; ; $n++) {
        $gap = if ($n -lt 5) { (3, 5, 7, 10, 10)[$n] } else { 15 }
        for ($s = 0; $s -lt $gap -and -not (Test-OffCopyLater); $s++) { if (-not (Wait-OffSeconds 1)) { $w.Stopped = $true; break }; $waited++ }
        $w.Later = Test-OffCopyLater
        $now = [Math]::Max($waited, $clock.Elapsed.TotalSeconds)
        $idle += [Math]::Min(300, $now - $then); $then = $now         # the clock goes on while the PC sleeps, and nobody looked in that time
        $looked = $false
        if (-not $w.Stopped) {
            if (-not $over) { $w.Status = Get-OffCopyJobStatus $Ctx }     # a job that is over stays over, also when its address is gone
            $over = @('completed', 'failed') -contains $w.Status.State
            # A long list takes its time to read, so not all the time.
            if ($over -or $w.Later -or $now -ge $next -or $idle -ge 60 * $Minutes) {
                $look = [Diagnostics.Stopwatch]::StartNew()
                try { $w.Diff = Update-OffCopyRecord $Ctx $Work -Quiet; $looked = $true; $bad = 0; $Off.LostCount = $lost }
                catch {
                    if (Test-OffCopyStop $_) { $w.Stopped = $true }
                    elseif ($w.Later -or (Test-OffCopyProblem $_) -or ++$bad -ge 3) { if ($sent -ge 0) { Send-OffCopyRecord $Ctx }; throw }
                    else { Send-OffCopyNews $Work 'The archive could not be read just now. The app tries again.' -Now; continue }
                }
                $next = [Math]::Max($waited, $clock.Elapsed.TotalSeconds) + [Math]::Min(60, 5 * $look.Elapsed.TotalSeconds)
            }
        }
        if ($w.Stopped) { if ($sent -ge 0) { Send-OffCopyRecord $Ctx }; $w.Diff = $null; return $w }
        if ($w.Diff) {
            Set-OffCopyCount $Ctx $Work $w.Diff.Total $w.Diff.Missing.Count
            $seen = "$($w.Diff.Lost)|$($w.Diff.Total)"
            if ($seen -ne $mark -or $w.Status.State -eq 'running') { $mark = $seen; $idle = 0; $Minutes = $global:OffCopyQuietMinutes }
            if ($over) { $ended++ }                                   # the list of the archive can be a little late
            $w.Quiet = ($looked -and $idle -ge 60 * $Minutes)         # only a look that began after that time can say so
            if ($Ctx.CopyAsked) { $w.Rest = -not @($w.Diff.Missing | Where-Object { $p = $_; while ($p -and -not $Ctx.CopyAsked.ContainsKey($p)) { $p = $p.Substring(0, [Math]::Max(0, $p.LastIndexOf('/'))) }; $p }).Count }
            $end = ($w.Diff.Lost -eq 0 -or $w.Later -or $w.Quiet -or $w.Rest -or $ended -ge 3)
            if ($end -or $w.Diff.Lost -ne $sent -or $now - $sentAt -ge 300) { Send-OffCopyRecord $Ctx; $sent = $w.Diff.Lost; $sentAt = $now }
            if ($end) { return $w }
        }
        $text = if ($over) { 'Microsoft says that it is finished. Looking for the last files.' } elseif ($Work.Done) { "$(Format-OffCopyNumber $Work.Done) of $(Format-OffCopyNumber $Work.Total) files and folders are in the archive." } else { 'Waiting for Microsoft. Nothing has arrived yet.' }
        if (-not $over -and $w.Status.State -eq 'running' -and $w.Status.Percent) { $text += " Microsoft says $($w.Status.Percent)%." }
        Send-OffCopyNews $Work $text -Now
    }
}

# ---------------------------------------------------------------- results

function Get-OffCopyPlace { param($Ctx) return "$($Ctx.Copy.LibraryName) / $($Ctx.Copy.FolderName)" }

# "a, b, c and 4 more" as the end of a sentence
function Format-OffCopyPaths { param($Paths, [int]$Max = 5) return (ConvertTo-OffOneLine (Format-OffActNames $Paths $Max)) }

# What a copy never brings along, as sentences.
function Get-OffCopyLeftOut {
    param($Content)
    $say = @()
    if ($Content.Blocked.Count) { $say += "Not copied, because Microsoft marked them as harmful: $(Format-OffCopyPaths $Content.Blocked)." }
    if ($Content.Shortcuts.Count) { $say += "Not copied, because they are only shortcuts to other people's files: $(Format-OffCopyPaths $Content.Shortcuts)." }
    return ($say -join ' ')
}

# The result when nothing is missing.
function Get-OffCopyDone {
    param($Ctx, $Work, $Diff)
    $c = $Work.Source.Content
    $had = "The OneDrive had $(Format-OffCopyCount $Work.Before 'file' 'files') when the copy started"
    $files = $c.Files; $books = $c.Notebooks; $lost = $Diff.Missing.Count
    if (-not $Diff.Lost -and ($c.Found.Count -eq 0 -or ($Work.Before -and $files + $books -eq 0))) {
        return (New-OffActResult 'warning' "$had and has none now. The archive has at least as many ($(Get-OffCopyPlace $Ctx)), so the copy counts as done, but only the number of files was compared. Look into that folder before you delete the account. $(Get-OffCopyLeftOut $c)")
    }
    if ($Diff.Lost) {
        foreach ($p in $Diff.Missing) { $kind = $c.Found[$p].Kind; if ($kind -eq 'file') { $files-- } elseif ($kind -ne 'folder') { $books-- } }
        $say = @("Finished without $(Format-OffCopyCount $Diff.Lost 'file or folder' 'files or folders'), as you chose.")
        if ($lost) { $say += "Not in the archive: $(Format-OffCopyPaths $Diff.Missing)." }
        if ($Diff.Short) { $say += "$had, and $(Format-OffCopyNumber $Diff.Short) of them $(if ($Diff.Short -eq 1) { 'is' } else { 'are' }) neither there nor in the archive now. Look into the recycle bin of the OneDrive." }
        $say += 'If somebody needs that, save it another way before you delete the account.'
        if ($Diff.Total) { $say += "In $(Get-OffCopyPlace $Ctx): $(Format-OffCopyNumber ($Diff.Total - $lost)) of $(Format-OffCopyNumber $Diff.Total) files and folders." }
    }
    else { $say = @("Every file that can be copied is in the archive: $(Format-OffCopyContent $c), in $(Get-OffCopyPlace $Ctx).") }
    if ($Diff.Differs.Count) {
        $say += "Compared by name. $(Format-OffCopyCount $Diff.Differs.Count 'file has' 'files have') another size there: $(Format-OffCopyPaths $Diff.Differs). SharePoint changes Office files a little, so that can be normal, but open them before you delete the account."
    }
    elseif ($files -gt 0) { $say += 'Compared by name and size.' }
    if ($books) { $say += "$(Format-OffCopyCount $books 'OneNote notebook was' 'OneNote notebooks were') compared by name only, so open $(if ($books -eq 1) { 'it' } else { 'them' }) in the archive before you delete the account." }
    if ($Diff.Unpacked.Count) { $say += "Arrived as a normal folder and not as a notebook: $(Format-OffCopyPaths $Diff.Unpacked)." }
    if (-not $Diff.Short -and $Work.Before -gt ($c.Files + $c.Notebooks)) { $say += "$had and has fewer now. Only what is in it now was compared." }
    $say += Get-OffCopyLeftOut $c
    return (New-OffActResult $(if ($Diff.Lost) { 'warning' } else { 'success' }) (@($say | Where-Object { $_ }) -join ' '))
}

# The technician chose to finish without what can't be copied. $null = not now: more is missing than they saw, or not everything was tried.
# Only call it when Microsoft's job is over and $Diff is complete.
function Get-OffCopyWithout {
    param($Ctx, $Work, $Diff)
    if (-not $Ctx.CopyTried -or $Diff.Lost -gt [int]$Ctx.CopyLeave -or (Test-OffRunCancelled)) { return $null }
    $Ctx.Copy.State = 'done'
    if (-not $Diff.Short) { $Ctx.Copy.Notes = Get-OffCopyNotes $Work $Diff }          # now with the reasons
    $Ctx.CopyState = 'verified'
    Send-OffCopyRecord $Ctx
    return (Get-OffCopyDone $Ctx $Work $Diff)
}

# What to do about files that are still missing after everything was tried, or ''. The box is called what CopyPanel calls it.
function Get-OffCopyAdvice {
    param($Ctx, $Work, $Diff)
    $say = @()
    if ([int]$Ctx.CopyLeave -gt 0 -and $Diff.Lost -gt $Ctx.CopyLeave) { $say += "You chose to finish without $(Format-OffCopyCount $Ctx.CopyLeave 'file or folder' 'files or folders'), but $(Format-OffCopyNumber $Diff.Lost) are missing, so the copy stays open." }
    if ($Diff.Short) { $say += "Open the OneDrive and its recycle bin in the browser and restore what was deleted, then check again." }
    $box = "tick 'Finish without the $(if ($Diff.Lost -eq 1) { '1 file or folder that is missing' } else { "$(Format-OffCopyNumber $Diff.Lost) files or folders that are missing" })' on the Review page the next time."
    if ($Ctx.CopyTried -eq 'pieces' -and $Diff.Missing.Count) { $say += "Save what is missing another way, for example by hand into $(Get-OffCopyPlace $Ctx), or $box" }
    elseif ($Diff.Short) { $say += "If nobody needs it, $box" }
    return ($say -join ' ')
}

# The result while something is missing, or after Stop. $Lead = what this step did.
function Get-OffCopyOpen {
    param($Ctx, $Work, $Watch, [string]$Lead)
    if ($Watch.Stopped) { return (New-OffActResult 'warning' "$Lead You pressed Stop, so it was not checked. Stop does not end a copy that Microsoft has started. $($global:OffCopyLater)") }
    $d = $Watch.Diff
    $say = @($Lead)
    $over = (-not $Watch.Status -or @('completed', 'failed') -contains $Watch.Status.State)
    $count = "$(Format-OffCopyNumber ($d.Total - $d.Missing.Count)) of $(Format-OffCopyNumber $d.Total) files and folders are in the archive ($(Get-OffCopyPlace $Ctx))."
    if ($over -and $d.Missing.Count -eq 0) {
        # only files that are gone from the OneDrive
        if ($Watch.Status.State -eq 'failed') { $say += "Microsoft stopped it with an error$(if ($Watch.Status.Error) { " ($($Watch.Status.Error))" })." } elseif ($Watch.Status) { $say += 'Microsoft says that it is finished.' }
        if ($d.Total) { $say += "Everything that is in the OneDrive now is in the archive ($(Get-OffCopyPlace $Ctx))." }
    }
    elseif ($Watch.Status.State -eq 'completed') { $say += "Microsoft says that it is finished, but only $count Missing: $(Format-OffCopyPaths $d.Missing)." }
    elseif ($Watch.Status.State -eq 'failed') { $say += "Microsoft stopped it with an error$(if ($Watch.Status.Error) { " ($($Watch.Status.Error))" }). Only $count Missing: $(Format-OffCopyPaths $d.Missing)." }
    elseif ($d.Total) { $say += "So far $count" }
    else { $say += 'The OneDrive shows nothing to copy now.' }
    $other = @($d.Odd.Keys | Where-Object { $d.Odd[$_] -eq 'other' } | Sort-Object); $empty = @($d.Odd.Keys | Where-Object { $d.Odd[$_] -eq 'empty' } | Sort-Object)
    if ($other.Count) { $say += "Something else has the name of $(Format-OffCopyPaths $other) in the archive. Rename that there." }
    if ($empty.Count -and $over) { $say += "Empty in the archive, although not in the OneDrive: $(Format-OffCopyPaths $empty). Delete $(if ($empty.Count -eq 1) { 'that empty file' } else { 'those empty files' }) there, then check again." }
    if ($over -and $d.Short) {
        $now = $Work.Source.Content.Files + $Work.Source.Content.Notebooks
        $say += "The OneDrive had $(Format-OffCopyCount $Work.Before 'file' 'files') when the copy started and has $(if ($now) { Format-OffCopyNumber $now } else { 'none' }) now, and $(Format-OffCopyNumber $d.Short) of them $(if ($d.Short -eq 1) { 'is' } else { 'are' }) not in the archive either$(if (-not $d.Total) { " ($(Get-OffCopyPlace $Ctx))" })."
    }
    if ($over -and ($Ctx.CopyTried -or $d.Short)) { $say += Get-OffCopyAdvice $Ctx $Work $d }
    $say += $global:OffCopyLater
    if (-not $over -and $Ctx.Copy.PiecesUtc -and [int]$Ctx.CopyLeave -ge $d.Lost) { $say += 'Tick the same box again then, and the copy ends without what is still missing.' }
    return (New-OffActResult 'warning' (@($say | Where-Object { $_ }) -join ' '))
}

# After a request: watch, then say how it stands. $Lead = what was done. $Going = the same for when Microsoft is still at it and all is as it should be.
# The Results and History pages know that case by the words "not finished" and "still copying", so no other text may have them.
# $Ctx keeps both for a second call of the step.
function Get-OffCopyOutcome {
    param($Ctx, $Work, [string]$Lead, [string]$Going)
    $Ctx.CopyLead = $Lead; $Ctx.CopyGoing = $Going
    if (-not $Ctx.CopyShown) { $all = $Work.Source.Content.Found.Count; Set-OffCopyCount $Ctx $Work $all ([Math]::Min($all, [int]$Ctx.Copy.Missing)) }
    Send-OffCopyNews $Work 'Microsoft has the request. Waiting for the files to arrive.' -Now
    if ($Ctx.CopyHold) { return $global:OffCopyHeld }
    # An hour without anything new was enough: a second call after a lost connection only looks once more.
    try { $w = Watch-OffCopy $Ctx $Work $(if ($Ctx.CopyQuiet) { 0 } else { $global:OffCopyQuietMinutes }); $Ctx.CopyQuiet = $w.Quiet }
    catch {
        if (Test-OffCopyStop $_) { $w = @{ Stopped = $true } }
        else { return (New-OffActResult 'warning' "$Lead It could not be checked: $(Get-OffActSentence (Get-OffErrorText $_)) $($global:OffCopyLater)") }
    }
    if (-not $w.Stopped -and $w.Diff.Lost -eq 0) { return (Get-OffCopyDone $Ctx $Work $w.Diff) }
    $over = ($w.Quiet -or $w.Rest -or @('completed', 'failed') -contains $w.Status.State)
    if ($w.Quiet) { $Lead += ' Nothing new arrived for an hour, so the app stopped waiting.' }
    if ($Going -and -not $w.Stopped -and -not $over) { return (Get-OffCopyOpen $Ctx $Work $w $Going) }
    if (-not $w.Stopped -and $over) { $done = Get-OffCopyWithout $Ctx $Work $w.Diff; if ($done) { return $done } }
    return (Get-OffCopyOpen $Ctx $Work $w $Lead)
}

# The one request for the whole OneDrive, into the folder in the record.
function Invoke-OffCopyWhole {
    param($Ctx, $Work)
    Send-OffCopyNews $Work 'Asking Microsoft to start the copy.' -Now
    $job = Start-OffCopyJob $Ctx $Work 'root' $Ctx.Copy.TargetFolderId
    if ($job.Sent -eq 'refused' -and $job.Status -eq 400) {
        # Microsoft doesn't take this request, and would refuse it the next time too. One entry after the other is an ordinary copy. Nothing was started, so nothing is in the way.
        Send-OffCopyNews $Work 'Microsoft does not copy everything at once here, so the app asks for one folder or file after the other.' -Now
        return (Invoke-OffCopyPieces $Ctx $Work (Update-OffCopyRecord $Ctx $Work))
    }
    if ($job.Sent -eq 'refused') {
        $Ctx.CopyRefused = "The copy was not started. $(Get-OffActSentence $job.Why) The empty folder $(Get-OffCopyPlace $Ctx) stays in the archive. 'Check the copy and finish' in History starts the copy into it."
        return (New-OffActResult 'failed' $Ctx.CopyRefused)
    }
    if ($job.Sent -eq 'unknown') { return (Get-OffCopyOutcome $Ctx $Work "$(if ($job.Lost) { 'Microsoft did not answer the request to copy' } else { "Microsoft answered the request to copy with an error ($($job.Why.TrimEnd('.')))" }), so it is not certain that the copy started. It was not sent again, because two copies can stop each other.") }
    $Ctx.CopyTried = 'whole'
    return (Get-OffCopyOutcome $Ctx $Work 'Copy started.' 'Copy started, not finished. Microsoft goes on by itself, also when this app is closed.')
}

# A copy that starts from nothing.
function Invoke-OffCopyStart {
    param($Ctx, $Work)
    $who = Get-OffCopyWho $Ctx.User
    $Work.Library = Get-OffCopyLibrary $Ctx.Options
    $name = Get-OffSharePointName ([string]$Ctx.CopyPlan.FolderName)
    $problem = Get-OffCopyNameProblem $name
    if ($problem) { throw (New-OffCopyProblem 'failed' $problem) }
    $Work.FolderName = $name

    $Work.At = 'onedrive'
    $drive = Get-OffCopyDrive $Ctx.User
    $Work.Source = Read-OffCopySource $drive.Id $Work
    $c = $Work.Source.Content
    $big = Get-OffCopyTooBig $Work.Source $who
    if ($big) { throw (New-OffCopyProblem 'tooBig' $big) }
    if ($c.Found.Count -eq 0) {
        $Ctx.CopyState = 'verified'
        if ($c.Blocked.Count) { return (New-OffActResult 'warning' "There is nothing in this OneDrive that can be copied, and no folder was created. $(Get-OffCopyLeftOut $c)") }
        if ($c.Shortcuts.Count) { return (New-OffActResult 'nothing' "This OneDrive has no files of its own, so no folder was created. $(Get-OffCopyLeftOut $c)") }
        return (New-OffActResult 'nothing' 'This OneDrive is empty, so no folder was created.')
    }

    # From here on Microsoft can tell what came into the library. This has to be known before the folder exists.
    $Work.At = 'archive'
    $uri = "/drives/$($Work.Library.Id)/root/delta?token=latest"
    try { $mark = Invoke-OffGraph -Method GET -Uri "$uri&`$select=$($global:OffCopySelect)" -WithHeaders }
    catch { $failure = $_; if ($failure.Exception.Data['OffStatus'] -ne 400) { throw $failure }; $mark = Invoke-OffGraph -Method GET -Uri $uri -WithHeaders }
    Set-OffCopyClock $Work $mark.Headers
    $since = Get-OffCopySince ([string]$mark.Body.'@odata.deltaLink') $Work.Library.Id

    # Reading can take minutes. Whose OneDrive it is gets checked once more before anything is created or copied.
    $Work.At = 'onedrive'
    [void](Get-OffCopyDrive $Ctx.User $drive.Id)
    $Work.At = 'archive'
    if (Test-OffRunCancelled) { throw $global:OffCopyStopped }
    Send-OffCopyNews $Work 'Creating the folder in the archive.' -Now
    $folder = New-OffCopyFolder $Ctx $Work $name
    $Ctx.Copy = @{
        State = 'started'; FolderName = $name; FolderUrl = [string]$folder.webUrl; LibraryName = $Work.Library.Name; TargetDriveId = $Work.Library.Id; TargetFolderId = [string]$folder.id
        SourceDriveId = $drive.Id; SourceUrl = $drive.Url; Since = $since; StatusUrl = $null; StartedUtc = $null; CheckedUtc = $null
        Files = $c.Files + $c.Notebooks; Bytes = $c.Bytes; Missing = $c.Found.Count; Differs = 0; Notes = @(); PiecesUtc = $null
    }
    $Ctx.CopyState = 'open'
    Send-OffCopyRecord $Ctx
    $Work.Target = New-OffCopyTree $Work.Library.Id ([string]$folder.id) $since
    return (Invoke-OffCopyWhole $Ctx $Work)
}

# How long ago the last thing happened in the archive, as @{ Span; Dated }. Dated = the archive says so itself. $null = not known.
function Get-OffCopyQuiet {
    param($Ctx, $Work, $Diff, $Old)
    $now = Get-OffCopyNow $Work
    $start = ConvertTo-OffCopyUtc $Ctx.Copy.StartedUtc
    $last = $start; $dated = $true
    $from = $Work.Source.Content.Found
    foreach ($pair in $Diff.There.Found.GetEnumerator()) {
        $e = $pair.Value; $when = $null; $a = $null
        foreach ($value in $e.Made, $e.Changed) { if ($null -ne $value) { $x = ConvertTo-OffCopyUtc $value; if ($x -and (-not $when -or $x -gt $when)) { $when = $x } } }
        # Dates that came along with the file don't say when it arrived: exactly those of the original, older than the folder it is in, or in the future.
        if (-not $when -or $when -gt $now.AddMinutes(5) -or ($Work.Born -and $when -lt $Work.Born.AddMinutes(-1)) -or
            ($from.TryGetValue($pair.Key, [ref]$a) -and "$($a.Made)|$($a.Changed)" -ceq "$($e.Made)|$($e.Changed)")) { $dated = $false; break }
        if (-not $last -or $when -gt $last) { $last = $when }
    }
    if ($dated) { return @{ Dated = $true; Span = $(if ($last) { $now - $last } else { [TimeSpan]::MaxValue }) } }
    # Then only an earlier look can tell: just as much was missing.
    $checked = ConvertTo-OffCopyUtc $Old.CheckedUtc
    if ($checked -and (-not $start -or $checked -ge $start) -and [int]$Old.Missing -eq $Diff.Lost) { return @{ Dated = $false; Span = $now - $checked } }
    return $null
}

# Why nothing may be sent yet: @{ Lead; Status; Left }, or $null when Microsoft's job is over. Left = minutes without anything new until it counts as over.
function Get-OffCopyNotOver {
    param($Ctx, $Work, $Diff, $Old)
    $status = Get-OffCopyStatus $Ctx.CopyStatusUrl
    if (@('completed', 'failed') -contains $status.State) { return $null }
    $still = { param([string]$Lead, [int]$Left) @{ Lead = $Lead; Status = $status; Left = $Left } }
    $wait = 'Nothing new was started, because a second copy can stop the first one.'
    if ($status.State -eq 'running') { return (& $still "Microsoft is still copying ($($status.Percent)%). $wait" $global:OffCopyQuietMinutes) }
    $quiet = Get-OffCopyQuiet $Ctx $Work $Diff $Old
    if ($null -eq $quiet) { return (& $still "It is not known whether Microsoft is still copying. $wait Check again in an hour." $global:OffCopyQuietMinutes) }
    if ($quiet.Span.TotalMinutes -ge $global:OffCopyQuietMinutes) { return $null }
    # Without dates the hour starts again with this look.
    $left = if ($quiet.Dated) { [int][Math]::Ceiling([Math]::Min($global:OffCopyQuietMinutes, $global:OffCopyQuietMinutes - $quiet.Span.TotalMinutes)) } else { $global:OffCopyQuietMinutes }
    return (& $still "It looks as if Microsoft is still copying: the last sign of it is less than an hour old. $wait Check again in $(Format-OffCopyCount $left 'minute' 'minutes') at the earliest." $left)
}

# Is something missing that nobody can have asked for or seen yet: newer than the last request, or not named by the last check? Dates in the future say nothing.
function Test-OffCopyNewer {
    param($Work, $Diff, $Utc, $Named)
    $now = Get-OffCopyNow $Work
    $lines = @($Named | ForEach-Object { [string]$_ })
    foreach ($path in $Diff.Missing) {
        if ($lines.Count -lt 50 -and -not @($lines | Where-Object { $_.StartsWith("${path}: ", [StringComparison]::Ordinal) }).Count) { return $true }          # with 50 lines there can be more than the notes have room for
        $e = $Work.Source.Content.Found[$path]
        foreach ($value in $e.Made, $e.Changed) { $when = ConvertTo-OffCopyUtc $value; if ($when -and $when -gt $Utc -and $when -le $now) { return $true } }
    }
    return $false
}

# Copies what is missing, piece by piece: the highest missing folder as a whole, into the folder that is there.
function Invoke-OffCopyPieces {
    param($Ctx, $Work, $Diff)
    $r = $Ctx.Copy
    $todo = New-Object Collections.ArrayList
    foreach ($path in $Diff.Missing) {
        if ($Diff.Odd.ContainsKey($path)) { continue }
        $cut = $path.LastIndexOf('/')
        $parent = $r.TargetFolderId
        if ($cut -ge 0) {
            $up = $null
            if (-not $Diff.There.Found.TryGetValue($path.Substring(0, $cut), [ref]$up) -or $up.Kind -ne 'folder') { continue }      # comes along with the folder above it
            $parent = $up.Id
        }
        [void]$todo.Add(@{ Path = $path; Id = $Work.Source.Content.Found[$path].Id; Parent = $parent })
    }
    if ($todo.Count -eq 0) {
        $Ctx.CopyTried = 'pieces'; $r.PiecesUtc = Get-OffCopyNow $Work
        Send-OffCopyRecord $Ctx
        $done = Get-OffCopyWithout $Ctx $Work $Diff
        if ($done) { return $done }
        return (Get-OffCopyOpen $Ctx $Work @{ Diff = $Diff } 'Nothing new was started.')
    }

    $sent = @{}; $Ctx.CopyAsked = $null
    $asked = 0; $unsure = 0; $halt = ''; $waited = 0; $busy = 0
    $jobs = @{ Open = (New-Object Collections.ArrayList); All = 0; Failed = $null }
    $clock = [Diagnostics.Stopwatch]::StartNew()
    for ($n = 0; $n -lt $todo.Count; $n++) {
        $t = $todo[$n]
        if (Test-OffRunCancelled) { $halt = 'You pressed Stop, so the rest was not asked for.'; break }
        if (-not (ConvertTo-OffCopyId $t.Id) -or -not (ConvertTo-OffCopyId $t.Parent)) { $Work.Refused[$t.Path] = 'it has no usable ID'; continue }
        $quiet = ($asked -gt 0 -and $clock.Elapsed.TotalSeconds -lt 20)      # the record goes out before the first one, and then now and again
        if (-not $quiet) { $clock.Restart() }
        $job = Start-OffCopyJob $Ctx $Work $t.Id $t.Parent -Quiet:$quiet
        if ($job.Sent -eq 'accepted') { $asked++; $busy = 0; $sent[$t.Path] = $true; $jobs.All++; [void]$jobs.Open.Add([string]$Ctx.CopyStatusUrl) }
        elseif ($job.Sent -eq 'unknown') {
            $unsure++; $sent[$t.Path] = $true
            if ($job.Lost -or $job.Status -eq 503) { $halt = 'Then Microsoft stopped answering, so the rest was not asked for.'; break }
            $Work.Unclear[$t.Path] = $job.Why                         # an error for this one says nothing about the next one
        }
        elseif ($job.Status -eq 429) {
            # Too many at once: Microsoft did nothing and says how long to wait. After that the same one may be sent again.
            $pause = [Math]::Max($job.Wait, 10 * ++$busy)
            if ($asked -gt 0 -and $waited + $pause -le $global:OffCopyBusySeconds) {
                $waited += $pause
                if (-not (Wait-OffSeconds $pause)) { $halt = 'You pressed Stop, so the rest was not asked for.'; break }
                $n--; continue
            }
            $halt = 'Microsoft 365 is too busy right now, so the rest was not asked for.'; break
        }
        elseif ($job.Status -eq 401) { $halt = "$(Get-OffActSentence $job.Why) The rest was not asked for."; break }
        else { $Work.Refused[$t.Path] = $job.Why }
        Send-OffCopyNews $Work "Asking Microsoft for what is missing: $(Format-OffCopyNumber ($asked + $unsure + $Work.Refused.Count)) of $(Format-OffCopyNumber $todo.Count)."
    }
    if (-not $unsure) { $Ctx.CopyJobs = $jobs }
    if ($asked + $unsure -lt $Diff.Missing.Count) { $Ctx.CopyAsked = $sent }      # nobody has to wait for the others
    if (-not $halt) { $r.PiecesUtc = Get-OffCopyNow $Work; if (-not $unsure) { $Ctx.CopyTried = 'pieces' } }
    # The record has room for one address, and that can't speak for several jobs.
    if ($asked + $unsure -gt 1) { $Ctx.CopyStatusUrl = ''; $r.StatusUrl = $null; $global:OffCopyAddresses.Remove([string]$r.TargetFolderId) }
    if (-not $Diff.Short) { $r.Notes = Get-OffCopyNotes $Work $Diff }
    Send-OffCopyRecord $Ctx
    if ($asked + $unsure -eq 0) {
        $why = if ($halt) { $halt } else { "Microsoft refused: $(Get-OffActSentence (Format-OffCopyPaths @($Work.Refused.Values | Select-Object -Unique) 3))" }
        $Ctx.CopyRefused = "$(Format-OffCopyCount $Diff.Missing.Count 'file or folder is' 'files and folders are') still missing in the archive, and nothing new was started. $why Missing: $(Format-OffCopyPaths $Diff.Missing). $(if ($halt) { "Try again later, or copy them by hand in the browser into $(Get-OffCopyPlace $Ctx) and check again." } else { Get-OffCopyAdvice $Ctx $Work $Diff })"
        $done = Get-OffCopyWithout $Ctx $Work $Diff
        if ($done) { return $done }
        return (New-OffActResult $(if (Test-OffRunCancelled) { 'warning' } else { 'failed' }) $Ctx.CopyRefused)
    }
    $lead = "$(Format-OffCopyCount $Diff.Missing.Count 'file or folder was' 'files and folders were') missing in the archive. Microsoft was asked to copy $(Format-OffCopyNumber ($asked + $unsure)) of $(Format-OffCopyCount $todo.Count 'piece' 'pieces')."
    $going = if (-not $unsure -and -not $halt -and -not $Work.Refused.Count) { "$lead That is not finished: Microsoft goes on by itself, also when this app is closed." }
    if ($Work.Unclear.Count) { $lead += " Microsoft answered with an error for $(Format-OffCopyPaths @($Work.Unclear.Keys | Sort-Object)), so it is not certain that it copies $(if ($Work.Unclear.Count -eq 1) { 'that' } else { 'those' })." }
    if ($unsure -gt $Work.Unclear.Count) { $lead += ' There was no answer to the last request, so it is not certain that it arrived.' }
    if ($halt) { $lead += " $halt" }
    if ($Work.Refused.Count) { $lead += " Microsoft refused $(Format-OffCopyCount $Work.Refused.Count 'piece' 'pieces'): $(Format-OffCopyPaths @($Work.Refused.Keys | Sort-Object))." }
    return (Get-OffCopyOutcome $Ctx $Work $lead $going)
}

# The folder of an earlier copy. Throws unless it is where it was and has the name it had.
function Get-OffCopyFolder {
    param($Work, [string]$Id, [string]$Name)
    try { $answer = Invoke-OffGraph -Method GET -Uri "/drives/$($Work.Library.Id)/items/$Id" -WithHeaders }
    catch {
        $failure = $_
        if (Test-OffNotFound $failure) { throw (New-OffCopyProblem 'failed' (Get-OffCopyGoneText $Work $Name)) }
        throw $failure
    }
    Set-OffCopyClock $Work $answer.Headers
    $folder = $answer.Body
    if ([string]$folder.id -cne $Id -or $null -eq $folder.folder -or $null -ne $folder.root) { throw (New-OffCopyProblem 'failed' "The saved record of this copy does not lead to a folder of its own in $($Work.Library.Name). Compare the archive with the OneDrive by hand.") }
    if ([string]$folder.parentReference.id -cne $Work.Library.RootId) { throw (New-OffCopyProblem 'failed' "The folder '$Name' is not directly in $($Work.Library.Name) any more. Move it back there, then check again.") }
    # An ID can lead to somebody else's folder. The name is the only other thing that says whose it is.
    $called = ConvertTo-OffOneLine ([string]$folder.name)
    if ((Get-OffCopyNameKey $called) -cne (Get-OffCopyNameKey $Name)) { throw (New-OffCopyProblem 'failed' "The folder of this copy was called '$Name' and is called '$called' now. If somebody renamed it, name it '$Name' again and check once more.") }
    return $folder
}

# Checks a copy that was started before, and finishes it, in the library it went to. Creates no folder. Also the second call of the step after a lost connection.
function Invoke-OffCopyFinish {
    param($Ctx, $Work, $Old)
    $Ctx.CopyState = 'open'
    # The record comes from a file: nothing in it is used before it was checked.
    $libraryId = ConvertTo-OffCopyId $Old.TargetDriveId; $targetId = ConvertTo-OffCopyId $Old.TargetFolderId; $sourceId = ConvertTo-OffCopyId $Old.SourceDriveId
    $name = ConvertTo-OffOneLine ([string]$Old.FolderName)
    if (-not $targetId -or -not $sourceId -or -not $libraryId -or -not (Get-OffCopyNameKey $name)) { throw (New-OffCopyProblem 'failed' 'The saved record of this copy is damaged. Compare the folder in the archive with the OneDrive by hand.') }
    $Work.Library = Get-OffCopyOldLibrary $Ctx.Options $libraryId (ConvertTo-OffOneLine ([string]$Old.LibraryName))
    $folder = Get-OffCopyFolder $Work $targetId $name
    $Work.Born = ConvertTo-OffCopyUtc $folder.createdDateTime
    $Work.At = 'onedrive'
    $drive = Get-OffCopyDrive $Ctx.User $sourceId
    $Work.FolderName = [string]$folder.name

    $started = ConvertTo-OffCopyUtc $Old.StartedUtc
    if ($null -eq $Ctx.CopyStatusUrl) { $Ctx.CopyStatusUrl = [string]$(if ($global:OffCopyAddresses[$targetId]) { $global:OffCopyAddresses[$targetId] } else { $Old.StatusUrl }) }
    $Ctx.Copy = @{
        State = 'started'; FolderName = $Work.FolderName; FolderUrl = [string]$folder.webUrl; LibraryName = $Work.Library.Name; TargetDriveId = $Work.Library.Id; TargetFolderId = $targetId
        SourceDriveId = $sourceId; SourceUrl = $drive.Url; Since = (Get-OffCopySince $Old.Since $Work.Library.Id); StatusUrl = $(Get-OffCopyPlainUrl $Old.StatusUrl); StartedUtc = $started; CheckedUtc = (ConvertTo-OffCopyUtc $Old.CheckedUtc)
        Files = [int]$Old.Files; Bytes = [double]$Old.Bytes; Missing = [int]$Old.Missing; Differs = [int]$Old.Differs; Notes = @($Old.Notes | Where-Object { $_ } | ForEach-Object { [string]$_ })
        PiecesUtc = (ConvertTo-OffCopyUtc $Old.PiecesUtc)
    }
    $Work.Source = Read-OffCopySource $sourceId $Work
    if ($Work.Source.Tree.Cut) { throw (New-OffCopyProblem 'tooBig' (Get-OffCopyTooBig $Work.Source (Get-OffCopyWho $Ctx.User))) }
    $Work.At = 'archive'
    $Work.Target = New-OffCopyTree $Work.Library.Id $targetId $Ctx.Copy.Since
    $diff = Update-OffCopyRecord $Ctx $Work
    if ($diff.Lost -eq 0) { return (Get-OffCopyDone $Ctx $Work $diff) }

    if ($Ctx.CopySent) {                                              # this run has asked already. Only look
        if ($Ctx.CopyRefused) {
            $done = Get-OffCopyWithout $Ctx $Work $diff
            if ($done) { return $done }
            return (New-OffActResult 'failed' $Ctx.CopyRefused)
        }
        return (Get-OffCopyOutcome $Ctx $Work $Ctx.CopyLead $Ctx.CopyGoing)
    }

    $wait = Get-OffCopyNotOver $Ctx $Work $diff $Old
    if ($wait) {
        Set-OffCopyCount $Ctx $Work $diff.Total $diff.Missing.Count
        Send-OffCopyNews $Work 'Microsoft may still be copying. Waiting for the files to arrive.' -Now
        if ($Ctx.CopyHold) { $Ctx.CopyOld = $Old; return $global:OffCopyHeld }
        $w = Watch-OffCopy $Ctx $Work $wait.Left
        if ($w.Stopped) { throw $global:OffCopyStopped }
        $diff = $w.Diff
        if ($diff.Lost -eq 0) { return (Get-OffCopyDone $Ctx $Work $diff) }
        $wait = if (-not $w.Quiet -and @('completed', 'failed') -notcontains $w.Status.State) { Get-OffCopyNotOver $Ctx $Work $diff $Old }
        if ($wait) { return (Get-OffCopyOpen $Ctx $Work @{ Diff = $diff; Status = $wait.Status } $wait.Lead) }
        [void](Get-OffCopyFolder $Work $targetId $name)                # the wait can have taken hours
    }

    # Look again folder by folder: the list of changes can be late, and what is there must not be sent again.
    $parents = @{}
    foreach ($path in $diff.Missing) {
        $cut = $path.LastIndexOf('/'); $up = $null
        if ($cut -lt 0) { $parents[$targetId] = $true }
        elseif ($diff.There.Found.TryGetValue($path.Substring(0, $cut), [ref]$up) -and $up.Kind -eq 'folder') { $parents[$up.Id] = $true }
    }
    Read-OffCopyFolders $Work.Target @($parents.Keys) $Work 'Looking at the archive.'
    $before = $diff.Lost
    $diff = Update-OffCopyRecord $Ctx $Work -SameTarget
    if ($diff.Lost -eq 0) { return (Get-OffCopyDone $Ctx $Work $diff) }
    if ($diff.Lost -ne $before) { $wait = Get-OffCopyNotOver $Ctx $Work $diff $Old; if ($wait) { return (Get-OffCopyOpen $Ctx $Work @{ Diff = $diff; Status = $wait.Status } $wait.Lead) } }

    # Everything that is missing was asked for in an earlier run, and that is over: asking again would never end.
    if ([int]$Ctx.CopyLeave -and $Ctx.Copy.PiecesUtc -and -not (Test-OffCopyNewer $Work $diff $Ctx.Copy.PiecesUtc $Old.Notes)) {
        $Ctx.CopyTried = 'pieces'
        $done = Get-OffCopyWithout $Ctx $Work $diff
        if ($done) { return $done }
    }

    # A folder without a request: the app or the connection went away in between. There is no job to wait for.
    if (-not $started -and $diff.There.Found.Count -eq 0 -and $diff.Total) {
        $big = Get-OffCopyTooBig $Work.Source (Get-OffCopyWho $Ctx.User)
        if ($big) { throw (New-OffCopyProblem 'tooBig' $big) }
        if (Test-OffRunCancelled) { throw $global:OffCopyStopped }
        return (Invoke-OffCopyWhole $Ctx $Work)
    }

    if (Test-OffRunCancelled) { throw $global:OffCopyStopped }
    return (Invoke-OffCopyPieces $Ctx $Work $diff)
}

# ---------------------------------------------------------------- public

# A copy that was started before: its folder in the archive against $Work.Source, with the checks and the comparison of Invoke-OffCopyFinish, so that the
# Review page and the run say the same. Read-only. Returns @{ Total; Missing; Notes }, or throws what is wrong with the folder.
function Compare-OffCopyEarlier {
    param($User, $Options, $Old, $Work)
    function Send-OffRunEvent { }                                     # this is not a run, so nobody waits for its record
    $libraryId = ConvertTo-OffCopyId $Old.TargetDriveId; $targetId = ConvertTo-OffCopyId $Old.TargetFolderId
    $name = ConvertTo-OffOneLine ([string]$Old.FolderName)
    if (-not $targetId -or -not (ConvertTo-OffCopyId $Old.SourceDriveId) -or -not $libraryId -or -not (Get-OffCopyNameKey $name)) { throw (New-OffCopyProblem 'failed' 'The saved record of this copy is damaged. Compare the folder in the archive with the OneDrive by hand.') }
    if ($Work.Source.Tree.Cut) { throw (New-OffCopyProblem 'failed' 'The OneDrive has more files and folders than this app can read. Compare it with the folder in the archive by hand.') }
    $Work.Library = Get-OffCopyOldLibrary $Options $libraryId (ConvertTo-OffOneLine ([string]$Old.LibraryName))
    $folder = Get-OffCopyFolder $Work $targetId $name
    $Work.FolderName = [string]$folder.name
    $Work.Target = New-OffCopyTree $libraryId $targetId (Get-OffCopySince $Old.Since $libraryId)
    $ctx = @{ User = $User; CopyLeave = 0; Copy = @{ Files = [int]$Old.Files; Bytes = [double]$Old.Bytes; Notes = @($Old.Notes | Where-Object { $_ } | ForEach-Object { [string]$_ }) } }
    try {
        $diff = Update-OffCopyRecord $ctx $Work
        # The list of changes can be late, so finishing looks into the folders where something is missing. With very many of them the copy is far from done anyway.
        if ($diff.Missing.Count -and $Work.Target.Link) {
            $parents = @{}
            foreach ($path in $diff.Missing) {
                $cut = $path.LastIndexOf('/'); $up = $null
                if ($cut -lt 0) { $parents[$targetId] = $true }
                elseif ($diff.There.Found.TryGetValue($path.Substring(0, $cut), [ref]$up) -and $up.Kind -eq 'folder') { $parents[$up.Id] = $true }
            }
            if ($parents.Count -le 200) {
                Read-OffCopyFolders $Work.Target @($parents.Keys) $Work 'Looking at the archive.'
                $diff = Update-OffCopyRecord $ctx $Work -SameTarget
            }
        }
    }
    catch {
        $failure = $_
        if ($Work.Target.Cut -or $Work.Source.Tree.Cut) { throw (New-OffCopyProblem 'failed' "There are more files and folders than this app can read. Compare the folder '$name' with the OneDrive by hand.") }
        throw $failure
    }
    return @{ Total = $diff.Total; Missing = $diff.Lost; Notes = @($ctx.Copy.Notes) }
}

# For the Review page. Read-only. Names = folder name by user Id. Without -OneDrive it looks only at the archive.
# Earlier = the records of the copies to finish, by user Id. With -OneDrive they are compared too.
function Get-OffCopyCheck {
    param($Users, $Options, $Names, [bool]$OneDrive, $Earlier)
    $people = @($Users | Where-Object { $_ })
    $work = New-OffCopyWork $null; $work.Percent = 1
    . $global:OffCopyPatience
    $library = $null; $used = $null; $free = $null; $why = ''
    Send-OffStatus -Message 'Looking at the archive' -Percent 1
    try {
        $library = Get-OffCopyLibrary $Options
        $free = Get-OffCopyFree $library
        $used = @{}
        foreach ($item in @(Get-OffCopyTop $library)) { $used[(Get-OffCopyNameKey $item.name)] = $true }
    }
    catch {
        if (Test-OffCopyStop $_) { throw $global:OffCopyStopped }
        $used = $null
        $why = if (Test-OffCopyProblem $_) { $_.Exception.Message } else { "The archive could not be checked. $(Get-OffActSentence (Get-OffErrorText $_)) Try again." }
    }
    # A suggestion must not be a name that somebody else in this check wants.
    $avoid = @{}
    if ($used) { foreach ($k in @($used.Keys)) { $avoid[$k] = $true } }
    foreach ($u in $people) { $avoid[(Get-OffCopyNameKey ([string]$Names.([string]$u.Id)))] = $true }

    $mine = @{}; $n = 0
    foreach ($u in $people) {
        if (Test-OffRunCancelled) { throw $global:OffCopyStopped }
        $who = Get-OffCopyWho $u
        $name = Get-OffSharePointName ([string]$Names.([string]$u.Id))
        $key = Get-OffCopyNameKey $name
        $c = [ordered]@{
            UserId = [string]$u.Id; FolderName = $name; FolderState = 'unknown'; Suggestion = $null; LibraryName = $library.Name; LibraryUrl = $library.Url; OneDrive = 'notChecked'; Message = ''
            SourceUrl = $null; Files = 0; Folders = 0; Bytes = [double]0; Notebooks = 0; Shortcuts = 0; LongPaths = 0; FreeBytes = $free
            Compared = $false; Total = 0; Missing = 0; Notes = @()
        }
        $old = if ($OneDrive -and $Earlier) { $Earlier.([string]$u.Id) }
        $say = @()
        $bad = Get-OffCopyNameProblem $name
        if (-not $used) { $say += $why }
        elseif ($bad) { $say += $bad }
        elseif ($used.ContainsKey($key)) { $c.FolderState = 'taken' }
        elseif ($mine.ContainsKey($key)) { $c.FolderState = 'taken'; $say += "The folder for $($mine[$key]) in this run has the same name. Enter another name for $who." }
        else { $c.FolderState = 'free'; $mine[$key] = $who }
        if ($c.FolderState -eq 'taken') { $c.Suggestion = Get-OffCopySuggestion $name $avoid; $avoid[(Get-OffCopyNameKey $c.Suggestion)] = $true }
        if ($old) { $say = @() }                                      # its folder is there already, and maybe in another library

        if ($OneDrive) {
            $work = New-OffCopyWork $u
            $work.Percent = [int](5 + 95 * $n / $people.Count)
            try {
                $drive = Get-OffCopyDrive $u $(if ($old) { ConvertTo-OffCopyId $old.SourceDriveId })
                $c.SourceUrl = $drive.Url
                $source = Read-OffCopySource $drive.Id $work "Reading the OneDrive of $who."
                $x = $source.Content
                $c.Files = $x.Files + $x.Notebooks; $c.Folders = $x.Folders; $c.Bytes = $x.Bytes; $c.Notebooks = $x.Notebooks; $c.Shortcuts = $x.Shortcuts.Count
                $room = $global:OffCopyMaxPath - $(if ($library) { $library.PathLength } else { 0 }) - $name.Length - 2
                foreach ($path in $x.Found.Keys) { if ($path.Length -gt $room) { $c.LongPaths++ } }
                $big = Get-OffCopyTooBig $source $who
                if ($big) { $c.OneDrive = 'tooBig'; if (-not $old) { $say += $big } } else { $c.OneDrive = 'ready' }
            }
            catch {
                if (Test-OffCopyStop $_) { throw $global:OffCopyStopped }
                $t = Get-OffCopyTrouble $_ $who
                $c.OneDrive = $t.State; $say += $t.Message
                $old = $null
            }
            if ($old) {
                $work.Source = $source
                Send-OffCopyNews $work "Comparing the archive with the OneDrive of $who." -Now
                try { $now = Compare-OffCopyEarlier $u $Options $old $work; $c.Total = $now.Total; $c.Missing = $now.Missing; $c.Notes = $now.Notes; $c.Compared = $true }
                catch {
                    if (Test-OffCopyStop $_) { throw $global:OffCopyStopped }
                    $say += Get-OffCopyArchiveTrouble $_
                }
            }
        }
        $c.Message = $say -join ' '
        $n++
        [pscustomobject]$c
    }
}

# Step 18. Uses $Ctx.CopyPlan (CopyPlan or $null), fills $Ctx.Copy (CopyRecord as a hashtable) and $Ctx.CopyState ($null | 'open' | 'verified' | 'leftOut').
# Its own notes in $Ctx are for a second call after a lost connection: CopyMade (a folder that may exist), CopySent (Microsoft was asked to copy),
# CopyLead and CopyGoing (what was done then), CopyRefused (why Microsoft said no), CopyTried ('whole' or 'pieces': nothing is left to ask for),
# CopyLeave (how many files and folders the technician finishes without), CopyStatusUrl, CopyJobs (the addresses when there are several), CopyShown (the numbers
# of the progress bar), CopyOld (the record of an earlier run that is still being waited for), CopyQuiet (nothing new came for an hour), CopyAsked (the pieces that
# were asked for, when that is not everything).
# With $Ctx.CopyHold it does not wait for Microsoft: the state 'running' then means that the step has to be called once more, without it.
function Invoke-OffActCopyOneDrive {
    param($Ctx)
    $plan = $Ctx.CopyPlan
    if ($plan.LeaveOut) { $Ctx.CopyState = 'leftOut'; return (New-OffActResult 'skipped' 'The copy of this OneDrive was left out on the Review page.') }
    $old = if ($Ctx.CopyOld) { $Ctx.CopyOld } elseif ($Ctx.Copy) { $Ctx.Copy } else { $plan.Earlier }
    $Ctx.CopyOld = $null
    if ($null -eq $Ctx.CopyLeave) { $Ctx.CopyLeave = $(if ($plan.Earlier) { [Math]::Max(0, [int]($plan.LeaveBehind -as [int])) } else { 0 }) }      # a second call can have an Earlier that is from this run
    $work = New-OffCopyWork $Ctx.User
    if ($Ctx.CopyShown) { $work.Total = $Ctx.CopyShown.Total; $work.Done = $Ctx.CopyShown.Done }
    . $global:OffCopyPatience
    $Off.Tell = $Ctx.User
    try {
        if ($old) { return (Invoke-OffCopyFinish $Ctx $work $old) }
        return (Invoke-OffCopyStart $Ctx $work)
    }
    catch {
        $stopped = Test-OffCopyStop $_
        if ($stopped) { $why = 'You pressed Stop.' }
        elseif ($work.At -eq 'onedrive') { $why = (Get-OffCopyTrouble $_ (Get-OffCopyWho $Ctx.User)).Message }
        else { $why = Get-OffCopyArchiveTrouble $_ }
        if ($Ctx.CopySent -and -not $Ctx.CopyRefused) { return (New-OffActResult 'warning' "$($Ctx.CopyLead) It could not be checked. $why $($global:OffCopyLater)") }
        if ($old) { return (New-OffActResult $(if ($stopped) { 'warning' } else { 'failed' }) "The copy was not checked to the end, and nothing new was started. $why The copy stays open in History.") }
        if ($stopped -and -not $Ctx.CopyMade) { return (New-OffActResult 'skipped' 'You pressed Stop before the copy was started. Nothing was created.') }
        if ($Ctx.CopyMade) { $why += " Microsoft did not answer when the folder was created, so an empty folder called '$($work.FolderName)' may be in the archive." }
        return (New-OffActResult 'failed' "Nothing was copied. $why")
    }
    finally { $Off.Tell = $null }
}

# The result for a copy that was started and could not be looked at again.
function Get-OffCopyUnchecked { param($Ctx, [string]$Why) return (New-OffActResult 'warning' "$(if ($Ctx.CopyLead) { $Ctx.CopyLead } else { 'Microsoft was asked to copy before.' }) It could not be checked. $Why $($global:OffCopyLater)") }

# $true while licenses, and groups that give the OneDrive its license, have to wait: step 18 was chosen for this person and the copy is not confirmed.
function Test-OffCopyPending {
    param($Ctx)
    return ($Ctx.Actions -contains 18 -and -not $Ctx.CopyPlan.LeaveOut -and $Ctx.CopyState -ne 'verified')
}

# Why step 13 leaves the licenses alone because of the copy, as a full sentence that says what to do next, or $null. History knows it by the words "OneDrive copy".
function Get-OffCopyLicenseReason {
    param($Ctx)
    if (-not (Test-OffCopyPending $Ctx)) { return $null }
    if ($Ctx.Copy -or $Ctx.CopyPlan.Earlier) { return "The OneDrive copy is not checked yet, and the licenses wait for it. When Microsoft is done, use 'Check the copy and finish' in History." }
    return 'The OneDrive copy was not made, so the licenses stay. Run this person again when the problem is solved, or leave the OneDrive out.'
}
