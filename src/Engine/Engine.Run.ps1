# Engine.Run.ps1 - runs an offboarding: snapshot first, then the actions, then the records (status CSV, error log, SharePoint).
# Public: Invoke-OffRun, Write-OffSnapshot. Everything else here is a private helper.

$global:OffRunOrder = @(1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 15, 16, 13, 14)
$global:OffRunCopyOrder = @(1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 15, 16, 14, 18, 13)      # signed out before the OneDrive is copied, and the licenses last
$global:OffRunStopText = 'Stopped before this step'
# Microsoft's progress address of a copy, and any address with a key in it, also encoded. It works without a sign-in, so it has no place in a message or a log.
$global:OffRunProgressPattern = 'https?(://|%(25)*3A%(25)*2F%(25)*2F)([^\s''"<>/@]*@|[^\s''"<>]*(/|%(25)*2F)(monitor|operations)(/|%(25)*2F)|[^\s''"<>]*(token|auth|sig|signature|secret|key|code|password|pwd|ticket|jwt|credential)(=|%(25)*3D)|[^\s''"<>]*eyJ)[^\s''"<>]*'

# v3 status CSV columns, in v3 order. Value = action id, 0 = UPN, -1 = Exchange User.
$global:OffRunCsvColumns = [ordered]@{
    'UPN' = 0; 'Disable User' = 1; 'Reset Password To Random' = 2; 'Reset OfficeName' = 3; 'Remove Mobile Number' = 4
    'Remove Group Memberships' = 5; 'Remove Admin Roles' = 6; 'Remove AppRole Assignments' = 7; 'Exchange User' = -1
    'Hide From Address List' = 8; 'Remove Email Alias' = 9; 'Wiping Mobile Device' = 10; 'Delete Inbox Rule' = 11
    'ConvertToSharedMailbox' = 12; 'Forward Emails' = 15; 'Auto Reply' = 16; 'Remove License' = 13; 'SignOut From All Sessions' = 14
}

# Names used in the error log, as v3 wrote them.
$global:OffRunLogNames = @{
    1 = 'Disable User'; 2 = 'Reset Password To Random'; 3 = 'Reset Office Name'; 4 = 'Remove Mobile Number'; 5 = 'Remove Group Memberships'
    6 = 'Remove Admin Roles'; 7 = 'Remove App Role Assignments'; 8 = 'Hide From Address List'; 9 = 'Remove Email Alias'; 10 = 'Wiping Mobile Device'
    11 = 'Delete Inbox Rule'; 12 = 'Convert To Shared Mailbox'; 13 = 'Remove License'; 14 = 'Sign Out From All Sessions'; 15 = 'Forward Emails'; 16 = 'Set Auto Reply'
    18 = 'Copy OneDrive'
}

# v3 wording for "there was nothing to do". 6 says less than v3's "No admin roles", because roles through PIM for Groups are not checked.
$global:OffRunNothingText = @{
    5 = 'No group memberships'; 6 = 'No direct or eligible role assignments'; 7 = 'No app role assignments'; 9 = 'No alias'; 10 = 'No mobile device'
    11 = 'No inbox rule'; 13 = 'No license'
}

# ---------------------------------------------------------------- small helpers

function Get-OffRunError {
    param($ErrorRecord)
    $text = $null
    try { $text = [string](Get-OffErrorText $ErrorRecord) } catch { }
    if ([string]::IsNullOrWhiteSpace($text)) { $text = $ErrorRecord.Exception.GetBaseException().Message }
    return (ConvertTo-OffOneLine $text)
}

function ConvertTo-OffOneLine {
    param([string]$Text)
    return ($Text -replace $OffRunProgressPattern, '(address left out)' -replace '[\x00-\x1F\x7F\u2028\u2029]+', ' ').Trim()
}

# Progress is information only: a lost event must never interrupt a half-done account.
function Send-OffRunProgress {
    param([string]$Kind, $User, [int]$ActionId = 0, [string]$State = '', [string]$Message = '')
    try { Send-OffRunEvent -Kind $Kind -User $User -ActionId $ActionId -State $State -Message $Message | Out-Null } catch { }
}

# Appends text to a UTF-8 file (byte order mark on a new file, so Excel shows accents). Retries briefly if something has it open.
# All of it or nothing: a full disk can take a part of it, and the next text would go on in the middle of that line.
function Add-OffRunText {
    param([string]$Path, [string]$Text)
    $enc = New-Object Text.UTF8Encoding($true)
    for ($try = 1; $true; $try++) {
        $fs = $null
        try {
            $fs = New-Object IO.FileStream($Path, [IO.FileMode]::OpenOrCreate, [IO.FileAccess]::Write, [IO.FileShare]::Read, 1)
            $end = $fs.Length
            [byte[]]$bytes = $enc.GetBytes($Text)
            if ($end -eq 0) { $bytes = $enc.GetPreamble() + $bytes }
            [void]$fs.Seek($end, [IO.SeekOrigin]::Begin)
            try { $fs.Write($bytes, 0, $bytes.Length); return } catch { $failure = $_; try { $fs.SetLength($end) } catch { }; throw $failure }
        }
        catch { if ($try -ge 3) { throw } }
        finally { if ($fs) { $fs.Dispose() } }
        Start-Sleep -Milliseconds 250
    }
}

# Replaces a whole file in one go: after a crash or a power cut there is the old one or the new one, never a half one.
function Set-OffRunText {
    param([string]$Path, [string]$Text)
    $new = [IO.Path]::ChangeExtension($Path, 'new')              # not longer than the file itself: Windows takes 259 characters
    for ($try = 1; $true; $try++) {
        try {
            $enc = New-Object Text.UTF8Encoding($true)
            [byte[]]$bytes = $enc.GetPreamble() + $enc.GetBytes($Text)
            $fs = New-Object IO.FileStream($new, [IO.FileMode]::Create, [IO.FileAccess]::Write)
            try { $fs.Write($bytes, 0, $bytes.Length); $fs.Flush($true) } finally { $fs.Dispose() }
            if ([IO.File]::Exists($Path)) { [IO.File]::Replace($new, $Path, [NullString]::Value, $true) } else { [IO.File]::Move($new, $Path) }
            return
        }
        catch {
            $failure = $_
            if ($try -ge 3) { try { [IO.File]::Delete($new) } catch { }; throw $failure }
        }
        Start-Sleep -Milliseconds 250
    }
}

function Write-OffRunErrorLog {
    param($Run, [string]$Line)
    try {
        Add-OffRunText -Path $Run.ErrorPath -Text ((ConvertTo-OffOneLine $Line) + "`r`n")
        $Run.ErrorLogWritten = $true
    }
    catch { Send-OffRunProgress -Kind 'log' -State 'warning' -Message ('The error log could not be written: ' + (Get-OffRunError $_)) }
}

# ---------------------------------------------------------------- status CSV

# Excel runs cells that start with = + - @ as formulas, and names in a directory can be anything.
function ConvertTo-OffCsvCell {
    param([string]$Text)
    $t = ConvertTo-OffOneLine $Text
    if ($t -match '^[=+\-@\uFF1D\uFF0B\uFF0D\uFF20]') { $t = "'" + $t }
    return $t
}

function Get-OffCsvStatus {
    param($Result, $Item, $Options)
    $id = [int]$Result.ActionId
    $msg = [string]$Result.Message
    $noMailbox = ($Item.HasMailbox -eq $false) -and (@(8, 9, 10, 11, 12, 15, 16) -contains $id)
    switch ($Result.State) {
        'success' {
            if ($id -eq 13 -and @($Item.Licenses).Count -gt 0) { return 'Removed licenses - ' + (@(@($Item.Licenses) + @($Item.Removed.Licenses) | Where-Object { $_ } | Select-Object -Unique) -join ',') }      # one can have come after the snapshot
            if ($id -eq 15 -and $Options.ForwardTo) { return 'Success - ' + ([string]$Options.ForwardTo).Trim() }
            return 'Success'
        }
        'failed' { return 'Failed' }
        'warning' {
            # v3 wrote part numbers here. What else has to be known comes after them.
            if ($id -eq 13 -and $Item.Removed) { return ('Removed licenses - ' + (@($Item.Removed.Licenses) -join ',') + '. ' + $Item.Removed.Note) }
            if ($id -eq 15 -and $msg -like '*is outside the tenant*') { return 'Set, but Microsoft 365 may block it - ' + ([string]$Options.ForwardTo).Trim() + ' is outside the tenant' }
            return ('Partly done - ' + $msg)
        }
        'nothing' {
            if ($noMailbox) { return 'No Exchange license assigned to user' }
            if ($OffRunNothingText.ContainsKey($id) -and -not $Item.Has[$id]) { return $OffRunNothingText[$id] }
            if ($msg) { return ('Nothing to do - ' + $msg) }
            return 'Nothing to do'
        }
        default {
            if ($noMailbox -and $msg -ne $OffRunStopText) { return 'No Exchange license assigned to user' }
            return ('Skipped - ' + $msg)
        }
    }
}

function New-OffCsvRow {
    param($Item, $Run)
    $byId = @{}
    foreach ($r in $Item.Result.Actions) { $byId[[int]$r.ActionId] = $r }
    $row = [ordered]@{}
    foreach ($col in $OffRunCsvColumns.Keys) {
        $id = [int]$OffRunCsvColumns[$col]
        $value = ''
        if ($id -eq 0) { $value = $Item.Result.Upn }
        elseif ($id -eq -1) {
            # like v3: only filled in when a mailbox-related action was chosen
            if (@($Run.Actions | Where-Object { @(8, 9, 10, 11, 12, 13, 15, 16) -contains $_ }).Count -gt 0) {
                if ($Item.Disconnected) { $value = 'Mailbox is disconnected' }
                elseif ($null -eq $Item.HasMailbox) { $value = 'Not checked' }
                elseif ($Item.HasMailbox) { $value = 'Yes' }
                else { $value = 'No Exchange license assigned to user' }
            }
        }
        elseif ($byId.ContainsKey($id)) { $value = Get-OffCsvStatus -Result $byId[$id] -Item $Item -Options $Run.Options }
        elseif ($Run.Actions -contains $id) {                   # between the two rounds. Only a run that was cut off leaves this in the file
            $value = $(if ($Item.Rest) { Get-OffCsvStatus -Result @{ ActionId = $id; State = $Item.Rest.State; Message = $Item.Rest.Message } -Item $Item -Options $Run.Options } else { 'Not done yet' })
        }
        $row[$col] = ConvertTo-OffCsvCell $value
    }
    return [pscustomobject]$row
}

function ConvertTo-OffCsvText {
    param([object[]]$Rows, [bool]$Header)
    $lines = @($Rows | ConvertTo-Csv -NoTypeInformation)
    if (-not $Header) { $lines = @($lines | Select-Object -Skip 1) }
    return (($lines -join "`r`n") + "`r`n")
}

# Writes the rows that are not on disk yet. In the second round they replace rows that are, so the file is written as a whole.
# If the file stays locked, the last call puts everything in a second file.
function Save-OffRunCsv {
    param($Run, [switch]$Final)
    if ($Run.Pending.Count -eq 0) { return }
    try {
        if ($Run.SecondRound) { Set-OffRunText -Path $Run.CsvPath -Text (ConvertTo-OffCsvText -Rows $Run.Rows.ToArray() -Header $true) }
        else { Add-OffRunText -Path $Run.CsvPath -Text (ConvertTo-OffCsvText -Rows $Run.Pending.ToArray() -Header (-not $Run.CsvStarted)) }
        $Run.CsvStarted = $true
        $Run.Pending.Clear()
    }
    catch {
        $why = Get-OffRunError $_
        if (-not $Final) {
            Send-OffRunProgress -Kind 'log' -State 'warning' -Message "The status file could not be written yet, trying again later: $why"
            return
        }
        Write-OffRunErrorLog -Run $Run -Line "Status File Action - $why"
        $second = [IO.Path]::Combine($Run.Folder, [IO.Path]::GetFileNameWithoutExtension($Run.CsvPath) + ' (2).csv')
        try {
            Add-OffRunText -Path $second -Text (ConvertTo-OffCsvText -Rows $Run.Rows.ToArray() -Header $true)
            $Run.CsvPath = $second
            $Run.CsvStarted = $true
            $Run.Pending.Clear()
        }
        catch {
            $why = 'The status file could not be written: ' + (Get-OffRunError $_)
            if ($Run.CsvStarted) { $why = "$(Get-OffActSentence $why) The one in the folder does not show everything that was done." }
            Send-OffRunProgress -Kind 'log' -State 'failed' -Message $why
        }
    }
}

# ---------------------------------------------------------------- snapshot

# No step changes something that the snapshot could not record. Part of the snapshot = its name, and the steps that are left out without it.
# The review says the same from this table. The account itself is not in it: when that cannot be read, or the file cannot be written, nothing runs.
$global:OffRecordNeeds = [ordered]@{
    Groups      = @{ Name = 'group memberships'; Steps = 5, 13 }
    OwnedGroups = @{ Name = 'owned groups'; Steps = @(5) }
    Lists       = @{ Name = 'owned distribution lists'; Steps = @(5) }
    Roles       = @{ Name = 'admin roles'; Steps = @(6) }
    Apps        = @{ Name = 'app assignments'; Steps = @(7) }
    Licenses    = @{ Name = 'licenses'; Steps = 5, 13 }
    Mailbox     = @{ Name = 'mailbox settings'; Steps = 5, 8, 9, 10, 11, 12, 13, 15, 16 }
    AutoReply   = @{ Name = 'automatic reply'; Steps = @(16) }
}

# Why this step is left out, or nothing. $Unread: part of the snapshot = why it could not be read.
function Get-OffRecordGap {
    param($Unread, [int]$ActionId)
    $parts = @($OffRecordNeeds.Keys | Where-Object { $Unread -and $Unread.Contains($_) -and $OffRecordNeeds[$_].Steps -contains $ActionId })
    if ($parts.Count -eq 0) { return }
    $names = @($parts | ForEach-Object { "the $($OffRecordNeeds[$_].Name)" }) -join ' and '
    return "Not done, because $names could not be read, so the snapshot would not show what this step changes. $(@($parts | ForEach-Object { $Unread[$_] } | Select-Object -Unique) -join ' ')"
}

# Runs one read for the snapshot. When it fails, the reason goes to $Unread and nothing is returned, not even the first pages.
function Read-OffSnapshotPart {
    param([string]$PartName, $Unread, [scriptblock]$PartRead)
    try { $PartItems = @(& $PartRead) } catch { $Unread[$PartName] = Get-OffRunError $_; return }
    $PartItems
}

# A part that was not read is null in the file. An empty list would say that there was nothing.
function Select-OffSnapshotPart {
    param([string]$PartName, $Unread, $Value)
    if ($Unread.Contains($PartName)) { return $null }
    return , @($Value)
}

function Get-OffRunItems {
    param([string]$Uri)
    Invoke-OffGraph -Method GET -Uri $Uri -All | ForEach-Object { $_ } | Where-Object { $null -ne $_ }
}

function ConvertTo-OffSnapshotGroup {
    param($Group)
    $types = @($Group.groupTypes)
    if ($types -contains 'Unified') { $type = 'Microsoft 365 group'; if (@($Group.resourceProvisioningOptions) -contains 'Team') { $type = 'Team' } }
    elseif ($Group.mailEnabled -and $Group.securityEnabled) { $type = 'Mail-enabled security group' }
    elseif ($Group.mailEnabled) { $type = 'Distribution list' }
    else { $type = 'Security group' }
    return [ordered]@{
        Id = [string]$Group.id; Name = [string]$Group.displayName; Type = $type; Mail = [string]$Group.mail
        Dynamic = ($types -contains 'DynamicMembership'); MembershipRule = [string]$Group.membershipRule; SyncedFromOnPremises = [bool]$Group.onPremisesSyncEnabled
    }
}

function ConvertTo-OffSnapshotDate {
    param($Value)
    if ($Value -is [datetime]) { return $Value.ToString('o') }
    return [string]$Value
}

# PowerShell 5.1 writes valid but very hard to read JSON. A person has to work from this file, so tidy it.
function ConvertTo-OffReadableJson {
    param($Data)
    $raw = ConvertTo-Json -InputObject $Data -Depth 10
    $text = [regex]::Replace($raw, '(?<=(?:^|[^\\])(?:\\\\)*)\\u(0027|003c|003e|0026)', { param($m) [string][char][Convert]::ToInt32($m.Groups[1].Value, 16) })
    $sb = New-Object Text.StringBuilder
    $depth = 0
    foreach ($line in ($text -split "`r?`n")) {
        $l = $line.Trim()
        if ($l -eq '') { continue }
        if ($l[0] -eq '}' -or $l[0] -eq ']') { $depth-- }
        $l = $l -replace '^("(?:[^"\\]|\\.)*"):\s+', '$1: '
        [void]$sb.Append('  ' * [Math]::Max(0, $depth)).Append($l).Append("`r`n")
        if ($l[$l.Length - 1] -eq '{' -or $l[$l.Length - 1] -eq '[') { $depth++ }
    }
    $tidy = $sb.ToString()
    try { [void](ConvertFrom-Json -InputObject $tidy -ErrorAction Stop); return $tidy } catch { return $raw }
}

# Saves how the account looks now. Throws if the account cannot be read or the file cannot be written.
# Returns the path. Also fills $Ctx.Snapshot with the data that was saved, and $Ctx.NotRecorded with the parts that could not be read (part = why).
function Write-OffSnapshot {
    param([Parameter(Mandatory = $true)]$Ctx, [Parameter(Mandatory = $true)][string]$Folder, [string]$Stamp)
    if (-not $Stamp) { $Stamp = Get-OffRunStamp (Get-Date) }
    $id = [string]$Ctx.User.Id
    $upn = [string]$Ctx.User.Upn
    if (-not $id -or -not $upn) { throw 'The account has no object Id or sign-in name.' }
    $key = [Uri]::EscapeDataString($id)
    $notRead = New-Object Collections.ArrayList
    $unread = [ordered]@{}

    $u = Invoke-OffGraph -Method GET -Uri ("/users/$key" + '?$select=id,userPrincipalName,displayName,givenName,surname,jobTitle,department,accountEnabled,onPremisesSyncEnabled,officeLocation,mobilePhone,businessPhones,mail,proxyAddresses,usageLocation,assignedLicenses,licenseAssignmentStates')
    if ([string]$u.id -ne $id) { throw 'Microsoft 365 returned a different account than the one asked for.' }

    # groups, admin roles as memberships, administrative units
    $memberOf = @(Read-OffSnapshotPart Groups $unread { Get-OffRunItems "/users/$key/memberOf" })
    $groups = @($memberOf | Where-Object { $_.'@odata.type' -eq '#microsoft.graph.group' } | ForEach-Object { ConvertTo-OffSnapshotGroup $_ })
    $units = @($memberOf | Where-Object { $_.'@odata.type' -eq '#microsoft.graph.administrativeUnit' } | ForEach-Object { [ordered]@{ Id = [string]$_.id; Name = [string]$_.displayName } })
    $roleGroups = @($memberOf | Where-Object { $_.'@odata.type' -eq '#microsoft.graph.directoryRole' } | ForEach-Object { [ordered]@{ Id = [string]$_.id; Name = [string]$_.displayName } })

    $owned = @(Read-OffSnapshotPart OwnedGroups $unread { Get-OffRunItems "/users/$key/ownedObjects" })
    $ownedGroups = New-Object Collections.ArrayList
    $ownedOther = New-Object Collections.ArrayList
    foreach ($o in $owned) {
        if ($o.'@odata.type' -eq '#microsoft.graph.group') { [void]$ownedGroups.Add((ConvertTo-OffSnapshotGroup $o)) }
        else { [void]$ownedOther.Add([ordered]@{ Id = [string]$o.id; Name = [string]$o.displayName; Type = ([string]$o.'@odata.type' -replace '^#microsoft\.graph\.', '') }) }
    }

    $roles = @(Read-OffSnapshotPart Roles $unread {
            Get-OffRunItems ("/roleManagement/directory/roleAssignments?`$filter=principalId eq '$id'&`$expand=roleDefinition")
        } | ForEach-Object { [ordered]@{ Name = [string]$_.roleDefinition.displayName; RoleDefinitionId = [string]$_.roleDefinitionId; DirectoryScopeId = [string]$_.directoryScopeId; AssignmentId = [string]$_.id } })

    $apps = @(Read-OffSnapshotPart Apps $unread { Get-OffRunItems "/users/$key/appRoleAssignments" } |
            Where-Object { [string]$_.principalId -eq $id } |          # the API also returns assignments that come from a group
            ForEach-Object { [ordered]@{ ResourceDisplayName = [string]$_.resourceDisplayName; ResourceId = [string]$_.resourceId; AppRoleId = [string]$_.appRoleId; AssignmentId = [string]$_.id } })

    # licenses: names from licenseDetails, switched-off service plans and group assignment from the user object
    $skuNames = @{}
    $details = @(Read-OffSnapshotPart Licenses $unread { Get-OffRunItems "/users/$key/licenseDetails" })
    foreach ($d in $details) { $skuNames[([string]$d.skuId).ToLowerInvariant()] = [string]$d.skuPartNumber }
    $skuIds = @(@($details | ForEach-Object { [string]$_.skuId }) + @($u.assignedLicenses | Where-Object { $_ } | ForEach-Object { [string]$_.skuId }) |
            Where-Object { $_ } | ForEach-Object { $_.ToLowerInvariant() } | Select-Object -Unique)
    $licenses = @(foreach ($sku in $skuIds) {
            $assigned = @($u.assignedLicenses | Where-Object { $_ -and [string]$_.skuId -eq $sku }) | Select-Object -First 1
            $states = @($u.licenseAssignmentStates | Where-Object { $_ -and [string]$_.skuId -eq $sku })
            $viaGroups = @($states | Where-Object { $_.assignedByGroup } | ForEach-Object { [string]$_.assignedByGroup })
            [ordered]@{
                SkuPartNumber = [string]$skuNames[$sku]; SkuId = $sku
                DisabledPlans = @($assigned.disabledPlans | Where-Object { $_ } | ForEach-Object { [string]$_ })
                AssignedDirectly = ($states.Count -eq 0 -or @($states | Where-Object { -not $_.assignedByGroup }).Count -gt 0); AssignedByGroups = $viaGroups
            }
        })

    # distribution lists are owned in Exchange, Graph does not show it. Read the same way as the action that changes them.
    $lists = @(Read-OffSnapshotPart Lists $unread { Read-OffActOwnedLists $Ctx })
    foreach ($g in $lists) {
        if (-not $g) { continue }
        $gid = [string]$g.ExternalDirectoryObjectId
        if ($gid -and @($ownedGroups | Where-Object { $_.Id -eq $gid }).Count -gt 0) { continue }
        [void]$ownedGroups.Add([ordered]@{ Id = $gid; Name = [string]$g.DisplayName; Type = [string]$g.RecipientTypeDetails; Mail = [string]$g.PrimarySmtpAddress })
    }

    # mailbox: by object Id, then by sign-in name, the same way the actions find it
    $mb = @(Read-OffSnapshotPart Mailbox $unread {
            foreach ($who in $id, $upn) {
                try { $found = @(Get-Mailbox -Identity $who -ErrorAction Stop | Where-Object { $_ }) }
                catch { if (Test-OffActExchangeNotFound $_) { continue }; throw }
                if ($found.Count -ne 1) { throw "Exchange found $($found.Count) mailboxes for $who." }
                $owner = [string]$found[0].ExternalDirectoryObjectId
                if ($owner -and $owner -ne $id) {
                    if ($who -eq $upn) { return }          # the address now belongs to somebody else's mailbox
                    throw 'Exchange returned the mailbox of a different account.'
                }
                return $found[0]
            }
        }) | Select-Object -First 1
    # The actions trust the context, so it must agree with what is being saved. "Unknown" (a disconnected mailbox, for example) is saved as such.
    if (-not $unread.Contains('Mailbox') -and (($Ctx.MailboxState -eq 'found' -and -not $mb) -or ($Ctx.MailboxState -eq 'none' -and $mb))) { $unread['Mailbox'] = 'Exchange gave two different answers. Try again.'; $mb = $null }
    $mbId = $(if ($mb.ExternalDirectoryObjectId) { $id } else { $upn })
    $mailbox = $null
    $rules = $null
    if ($mb) {
        $reply = @(Read-OffSnapshotPart AutoReply $unread { Get-MailboxAutoReplyConfiguration -Identity $mbId -ErrorAction Stop }) | Select-Object -First 1
        $autoReply = $null
        if ($reply) {
            $autoReply = [ordered]@{
                State = [string]$reply.AutoReplyState; ExternalAudience = [string]$reply.ExternalAudience
                StartTime = (ConvertTo-OffSnapshotDate $reply.StartTime); EndTime = (ConvertTo-OffSnapshotDate $reply.EndTime)
                InternalMessage = [string]$reply.InternalMessage; ExternalMessage = [string]$reply.ExternalMessage
            }
        }
        $mailbox = [ordered]@{
            Type = [string]$mb.RecipientTypeDetails; PrimarySmtpAddress = [string]$mb.PrimarySmtpAddress
            EmailAddresses = @($mb.EmailAddresses | Where-Object { $_ } | ForEach-Object { [string]$_ })
            HiddenFromAddressLists = [bool]$mb.HiddenFromAddressListsEnabled
            ForwardingAddress = [string]$mb.ForwardingAddress; ForwardingSmtpAddress = [string]$mb.ForwardingSmtpAddress; DeliverToMailboxAndForward = [bool]$mb.DeliverToMailboxAndForward
            AutoReply = $autoReply; ExchangeGuid = [string]$mb.ExchangeGuid
        }
        # an extra, not something that can be put back exactly: a failure here is only noted
        if (@($Ctx.Actions) -contains 11) {
            try {
                $rules = @(Get-InboxRule -Mailbox $mbId -IncludeHidden -ErrorAction Stop | Where-Object { $_ } |
                        ForEach-Object { [ordered]@{ Name = [string]$_.Name; Enabled = [bool]$_.Enabled; Priority = [string]$_.Priority; Description = [string]$_.Description } })
            }
            catch { [void]$notRead.Add("inbox rules: $(Get-OffRunError $_)") }
        }
    }

    foreach ($part in $unread.Keys) { [void]$notRead.Add("$($OffRecordNeeds[$part].Name): $($unread[$part])") }
    $ownedList = @($ownedGroups.ToArray())
    if ($ownedList.Count -eq 0 -and ($unread.Contains('OwnedGroups') -or $unread.Contains('Lists'))) { $ownedList = $null }      # one of the two can be there; NotRead names the other

    $data = [ordered]@{
        About = 'How this account looked before M365 Offboarder changed anything. Use it to put things back by hand.'
        TakenAt = (Get-Date).ToString('o'); TakenBy = [string]$Off.Account
        Tenant = [ordered]@{ Id = [string]$Off.Tenant.TenantId; Name = [string]$Off.Tenant.TenantName; Demo = [bool]$Off.Demo }
        SelectedActions = @($Ctx.Actions)
        User = [ordered]@{
            Id = $id; Upn = [string]$u.userPrincipalName; DisplayName = [string]$u.displayName; GivenName = [string]$u.givenName; Surname = [string]$u.surname
            JobTitle = [string]$u.jobTitle; Department = [string]$u.department; AccountEnabled = $u.accountEnabled; OfficeLocation = [string]$u.officeLocation
            MobilePhone = [string]$u.mobilePhone; BusinessPhones = @($u.businessPhones | Where-Object { $_ } | ForEach-Object { [string]$_ }); Mail = [string]$u.mail
            ProxyAddresses = @($u.proxyAddresses | Where-Object { $_ } | ForEach-Object { [string]$_ }); UsageLocation = [string]$u.usageLocation; SyncedFromOnPremises = [bool]$u.onPremisesSyncEnabled
        }
        Groups = (Select-OffSnapshotPart Groups $unread $groups); OwnedGroups = $ownedList; OtherOwnedObjects = (Select-OffSnapshotPart OwnedGroups $unread $ownedOther.ToArray())
        AdministrativeUnits = (Select-OffSnapshotPart Groups $unread $units); RoleAssignments = (Select-OffSnapshotPart Roles $unread $roles); DirectoryRoles = (Select-OffSnapshotPart Groups $unread $roleGroups)
        AppAssignments = (Select-OffSnapshotPart Apps $unread $apps); Licenses = (Select-OffSnapshotPart Licenses $unread $licenses)
        HasMailbox = $(if ($mb) { $true } elseif ($unread.Contains('Mailbox') -or $Ctx.MailboxState -eq 'unknown') { $null } else { $false }); MailboxDisconnected = [bool]$Ctx.Disconnected; Mailbox = $mailbox; InboxRules = $rules
        NotRead = @($notRead.ToArray())
    }
    if (@($Ctx.Actions) -contains 18) {
        $plan = $Ctx.CopyPlan
        $copyTo = $(if ($plan.LeaveOut) { $null } elseif ($plan.Earlier) { [string]$plan.Earlier.FolderName } else { [string]$plan.FolderName })
        $data.Insert(5, 'OneDriveCopy', [ordered]@{ LeftOut = [bool]$plan.LeaveOut; Folder = $copyTo; StartedByEarlierRun = [bool]($plan.Earlier -and -not $plan.LeaveOut) })
        if ($plan.LeaveBehind -gt 0) { $data.OneDriveCopy.AgreedToLeaveBehind = $plan.LeaveBehind }          # files and folders that can never be copied
    }
    $json = ConvertTo-OffReadableJson $data

    # never overwrite an older snapshot, and keep the path short enough for Windows
    $name = $upn -replace '[^A-Za-z0-9._@#!^~''+-]', '_'
    $room = [Math]::Max(12, 240 - $Folder.Length - $Stamp.Length - 'Snapshot__ (99).json'.Length)
    if ($name.Length -gt $room) { $name = $name.Substring(0, $room) }
    $path = [IO.Path]::Combine($Folder, "Snapshot_${name}_$Stamp.json")
    for ($n = 2; [IO.File]::Exists($path); $n++) { $path = [IO.Path]::Combine($Folder, "Snapshot_${name}_$Stamp ($n).json") }
    $fs = $null
    try {
        $bytes = (New-Object Text.UTF8Encoding($false)).GetBytes($json)
        $fs = New-Object IO.FileStream($path, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write)
        try { $fs.Write($bytes, 0, $bytes.Length); $fs.Flush($true) } finally { $fs.Dispose() }
        if ([IO.File]::ReadAllText($path) -cne $json) { throw 'The file does not contain what was written to it.' }
    }
    catch {
        $failure = $_
        if ($null -ne $fs) { try { [IO.File]::Delete($path) } catch { } }
        throw $failure
    }
    $Ctx['Snapshot'] = $data
    $Ctx['NotRecorded'] = $unread
    return $path
}

# ---------------------------------------------------------------- SharePoint

# Removes characters SharePoint does not allow in folder names, plus leading/trailing spaces and periods (v3).
function Get-OffSharePointName {
    param([string]$Name)
    $clean = ($Name -replace '[~"#%&*:<>?/\\{|}\x00-\x1F]', '') -replace '\s+', ' '
    return $clean.Trim().Trim('.').Trim()
}

function Get-OffSharePointFolder {
    param($User)
    $upnName = ([string]$User.Upn).Split('@')[0]
    foreach ($candidate in @("$($User.GivenName) $($User.Surname)", [string]$User.DisplayName, $upnName, 'Unknown User')) {
        $name = Get-OffSharePointName $candidate
        if ($name) { return $name }
    }
}

function ConvertTo-OffDrivePath {
    param([string[]]$Segments)
    return (($Segments | ForEach-Object { [Uri]::EscapeDataString($_) }) -join '/')
}

# Creates the folder unless it already exists (HTTP 409).
function New-OffSharePointFolder {
    param([string]$DriveId, [string]$Parent, [string]$Name)
    if ($Parent) { $uri = "/drives/$DriveId/root:/$(ConvertTo-OffDrivePath $Parent):/children" } else { $uri = "/drives/$DriveId/root/children" }
    try { Invoke-OffGraph -Method POST -Uri $uri -Body @{ name = $Name; folder = @{}; '@microsoft.graph.conflictBehavior' = 'fail' } | Out-Null }
    catch {
        $info = $_.Exception.Data          # filled in by Invoke-OffGraph
        if ($info['OffStatus'] -ne 409 -and "$($_.Exception.Message) $($_.ErrorDetails.Message) $($info['OffCode'])" -notmatch '\b409\b|\bConflict\b|nameAlreadyExists|already exists') { throw }
    }
}

# <library>\<yyyy-MM-dd>\<First Last>\<status file>, holding only that person's row. Only the status file is ever uploaded. Never throws.
function Send-OffStatusToSharePoint {
    param($Run, [object[]]$Items)
    if ($Items.Count -eq 0) { return }
    $sp = $Run.Options.SharePoint
    $tempDir = $null
    foreach ($item in $Items) { Send-OffRunProgress -Kind 'upload' -User $item.User -State 'running' -Message 'Uploading the status file to SharePoint' }
    try {
        $library = ([string]$sp.Library).Trim()
        if (-not $library) { throw 'No document library is set for this client.' }
        $site = $null
        if (-not [Uri]::TryCreate(([string]$sp.SiteUrl).Trim(), [UriKind]::Absolute, [ref]$site) -or $site.Scheme -ne 'https') { throw "The SharePoint site address '$($sp.SiteUrl)' is not a full https address." }
        $sitePath = $site.AbsolutePath.TrimEnd('/')
        if ($sitePath) { $siteUri = "/sites/$($site.Host):$sitePath" } else { $siteUri = "/sites/$($site.Host)" }
        $siteId = [string](Invoke-OffGraph -Method GET -Uri $siteUri).id
        $drive = @(Get-OffRunItems "/sites/$siteId/drives" | Where-Object {
                $_.name -eq $library -or [Uri]::UnescapeDataString("$($_.webUrl)".TrimEnd('/')).EndsWith("/$library", [StringComparison]::OrdinalIgnoreCase) }) | Select-Object -First 1
        if (-not $drive) { throw "Document library '$library' was not found on $($sp.SiteUrl)." }
        $driveId = [string]$drive.id
        $fileName = [IO.Path]::GetFileName($Run.CsvPath)
        New-OffSharePointFolder -DriveId $driveId -Parent '' -Name $Run.Date
        $tempDir = [IO.Path]::Combine([IO.Path]::GetTempPath(), 'M365Offboarder_' + [guid]::NewGuid().ToString('N'))
        [void][IO.Directory]::CreateDirectory($tempDir)
        $used = @{}
        foreach ($item in $Items) {
            try {
                # two people with the same name in one run must not overwrite each other's file
                $folder = Get-OffSharePointFolder $item.User
                if ($used.ContainsKey($folder)) { $folder = "$folder ($(Get-OffSharePointName ([string]$item.Result.Upn)))" }
                $used[$folder] = $true
                $file = [IO.Path]::Combine($tempDir, [guid]::NewGuid().ToString('N') + '.csv')
                Add-OffRunText -Path $file -Text (ConvertTo-OffCsvText -Rows @($item.Row) -Header $true)
                New-OffSharePointFolder -DriveId $driveId -Parent $Run.Date -Name $folder
                $uploaded = Invoke-OffGraph -Method PUT -Uri "/drives/$driveId/root:/$(ConvertTo-OffDrivePath @($Run.Date, $folder, $fileName)):/content" -InputFile $file -ContentType 'text/csv'
                $item.Result.SharePointUrl = [string]$uploaded.webUrl
                Send-OffRunProgress -Kind 'upload' -User $item.User -State 'success' -Message ([string]$uploaded.webUrl)
            }
            catch { Set-OffSharePointFailure -Run $Run -Item $item -Why (Get-OffRunError $_) -Log }
        }
    }
    catch {
        $why = Get-OffRunError $_
        Write-OffRunErrorLog -Run $Run -Line "SharePoint Upload Action - $why"
        foreach ($item in $Items) { if (-not $item.Result.SharePointUrl -and -not $item.Result.SharePointError) { Set-OffSharePointFailure -Run $Run -Item $item -Why $why } }
    }
    finally {
        if ($tempDir) { try { [IO.Directory]::Delete($tempDir, $true) } catch { } }
    }
}

function Set-OffSharePointFailure {
    param($Run, $Item, [string]$Why, [switch]$Log)
    $Item.Result.SharePointError = $Why
    if ($Log) { Write-OffRunErrorLog -Run $Run -Line "$($Item.Result.Upn) - SharePoint Upload Action - $Why" }
    Send-OffRunProgress -Kind 'upload' -User $Item.User -State 'failed' -Message $Why
}

# ---------------------------------------------------------------- one person

function Get-OffRunStamp {
    param([datetime]$When)
    return $When.ToString('yyyy-MMM-dd-ddd hh-mm-ss tt', [Globalization.CultureInfo]::InvariantCulture)
}

# Reads the account again by object Id. Throws the reason if it must not be touched.
function Resolve-OffRunUser {
    param($RequestUser, [string]$AdminId)
    $id = [string]$RequestUser.Id
    $upn = [string]$RequestUser.Upn
    if (-not $id -or -not $upn) { throw 'The account has no object Id or sign-in name.' }
    try { $g = Invoke-OffGraph -Method GET -Uri ("/users/$([Uri]::EscapeDataString($id))" + '?$select=id,userPrincipalName,displayName,givenName,surname,jobTitle,department,accountEnabled,onPremisesSyncEnabled') }
    catch { if (Test-OffNotFound $_) { throw 'This account no longer exists in the tenant.' }; throw "The account could not be read. $(Get-OffRunError $_)" }
    if ([string]$g.id -ne $id) { throw 'Microsoft 365 returned a different account than the one you picked.' }
    if ([string]$g.userPrincipalName -ne $upn) { throw "This account's sign-in name is now $($g.userPrincipalName), not $upn. Check that it is the right person, then add them again." }
    if (($AdminId -and $id -eq $AdminId) -or ($Off.Account -and $upn -eq [string]$Off.Account)) { throw 'This is the account you are signed in with, so it cannot be offboarded from here.' }
    return (ConvertTo-OffUser $g)
}

# Turns whatever Invoke-OffAction gave back into State + Message + NewPassword.
function Invoke-OffRunAction {
    param([int]$ActionId, $Ctx)
    try { $raw = @(Invoke-OffAction -ActionId $ActionId -Ctx $Ctx) }
    catch { return @{ State = 'failed'; Message = (Get-OffRunError $_) } }
    $r = @($raw | Where-Object { $_ -and $_.State }) | Select-Object -Last 1
    if ($r -and $ActionId -eq 18 -and $Ctx.CopyHold -and [string]$r.State -eq 'running') { return @{ State = 'running'; Message = [string]$r.Message } }
    if (-not $r -or @('success', 'failed', 'skipped', 'nothing', 'warning') -notcontains [string]$r.State) {
        return @{ State = 'failed'; Message = 'This step gave no clear result. Check the account in the admin center.' }
    }
    $state = ([string]$r.State).ToLowerInvariant()
    $message = ConvertTo-OffOneLine ([string]$r.Message)
    $password = [string]$r.NewPassword
    foreach ($secret in $password, [string]$Ctx.Copy.StatusUrl) { if ($secret) { $message = $message.Replace($secret, '********') } }          # messages end up in events, logs and history
    if ($state -ne 'success' -and $state -ne 'warning') { $password = '' }          # a password that was not set would only mislead
    return @{ State = $state; Message = $message; NewPassword = $password; RemovedLicenses = @($r.RemovedLicenses | Where-Object { $_ }); Note = (ConvertTo-OffOneLine ([string]$r.Note)) }
}

# Runs one step. When a call in it got no answer, nobody knows whether that change was made. So the step runs once more as soon as the connection
# is back: every step looks at what is there, and leaves alone what is already done.
function Invoke-OffRunStep {
    param([int]$ActionId, $Ctx)
    $unsure = 'The connection to Microsoft 365 was lost during this step, so a part of it may have been done after all. Check it in the admin center, or run the step again.'
    $lost = $Off.LostCount
    $r = Invoke-OffRunAction -ActionId $ActionId -Ctx $Ctx
    if (@('failed', 'warning') -notcontains $r.State -or $Off.LostCount -eq $lost) { return $r }
    if (-not (Wait-OffConnection)) { $r.Message = "$($r.Message) $unsure"; return $r }
    $lost = $Off.LostCount
    if ($Ctx.MailboxState -eq 'found') { [void](Update-OffActMailbox $Ctx) }
    $again = Invoke-OffRunAction -ActionId $ActionId -Ctx $Ctx
    if ($again.State -eq 'failed' -and $r.NewPassword) { return $r }                    # it may be the password now, so it must not get lost
    if (@('failed', 'warning') -contains $again.State -and $Off.LostCount -ne $lost) { $again.Message = "$($again.Message) $unsure" }
    if ($again.State -eq 'nothing') { $again.Message = "The connection was lost during this step. When it was back, there was nothing left to do. $($again.Message)" }
    $again.RemovedLicenses = @(@($r.RemovedLicenses) + @($again.RemovedLicenses) | Where-Object { $_ } | Select-Object -Unique)
    return $again
}

# A date from a record in UTC, or nothing. After JSON it can be a DateTime or text.
function ConvertTo-OffRunUtc {
    param($Value)
    if ($Value -is [datetime]) { $Value = $Value.ToString('o') }
    $at = [DateTimeOffset]::MinValue
    if ([DateTimeOffset]::TryParse([string]$Value, [Globalization.CultureInfo]::InvariantCulture, [Globalization.DateTimeStyles]::AssumeUniversal, [ref]$at)) { return $at.UtcDateTime }
}

# Did this step ask Microsoft to copy something? $Earlier = the record from before the step.
function Test-OffRunCopySent {
    param($Copy, $Earlier)
    $sent = ConvertTo-OffRunUtc $Copy.StartedUtc
    $before = ConvertTo-OffRunUtc $Earlier.StartedUtc
    if (-not $sent -or -not $before) { return [bool]$sent }
    return ($sent -gt $before.AddSeconds(1))
}

# Step 18. Like Invoke-OffRunStep, except that a request to copy must never be sent twice: once there is a folder, the second round goes on with that
# record, as "Check the copy and finish" does. -Hold only starts the copy: the state 'running' then says that it has to be waited for later, with another call.
function Invoke-OffRunCopyStep {
    param($Ctx, [switch]$Hold)
    if (-not $Ctx.ContainsKey('CopyFirst')) { $Ctx.CopyFirst = $Ctx.CopyPlan.Earlier }
    $earlier = $Ctx.CopyFirst
    $Ctx.CopyHold = [bool]$Hold
    foreach ($round in 1, 2) {
        $lost = $Off.LostCount
        $r = Invoke-OffRunAction -ActionId 18 -Ctx $Ctx
        $cut = (@('failed', 'warning') -contains $r.State -and $Off.LostCount -ne $lost -and $Ctx.CopyState -ne 'verified')      # nothing is open any more then
        if (-not $cut -or $round -eq 2 -or -not ($Ctx.Copy -or $r.State -eq 'failed') -or -not (Wait-OffConnection)) { break }
        if ($Ctx.Copy) { $Ctx.CopyPlan.Earlier = [pscustomobject]$Ctx.Copy }
    }
    if ($r.State -eq 'running') { return $r }
    $say = @($r.Message)
    if ($cut) { $say += 'The connection to Microsoft 365 was lost during this step.' }
    if ($r.State -eq 'failed' -and (Test-OffRunCopySent $Ctx.Copy $earlier)) {
        $r.State = 'warning'                                    # "failed" would say that nothing was started
        $say += "The request to copy was sent before that, so Microsoft may be copying. Use 'Check the copy and finish' in History to find out."
    }
    elseif ($cut -and $r.State -eq 'warning') { $say += "Microsoft may be copying all the same. Use 'Check the copy and finish' in History to find out." }
    elseif ($cut -and $earlier) { $say += "This run sent nothing. Use 'Check the copy and finish' in History again." }
    elseif ($cut -and $Ctx.Copy) { $say += "No copy was started, there is only the new folder in the archive. Use 'Check the copy and finish' in History to go on." }
    elseif ($cut) { $say += 'No copy was started, but there may be an empty folder in the archive.' }
    $r.Message = @($say | Where-Object { $_ }) -join ' '
    return $r
}

# The chosen steps in the order they run. The same as ActionCatalog.OrderFor.
function Get-OffRunOrder {
    param($Actions)
    $order = if (@($Actions) -contains 18) { $OffRunCopyOrder } else { $OffRunOrder }
    return @($order | Where-Object { @($Actions) -contains $_ })
}

# What the steps that are still to come get instead of being run, because somebody pressed Stop.
function Stop-OffRunUser {
    param($Run, $Item)
    $Item.Rest = @{ State = 'skipped'; Message = $OffRunStopText }
    $Run.Cancelled = $true
}

# Reads the account and saves the snapshot. Afterwards there is $Item.Ctx, or $Item.Rest says why nothing may be changed.
function Start-OffRunUser {
    param($Run, $Item)
    $res = $Item.Result
    $ctx = $null
    $skip = $null
    Send-OffRunProgress -Kind 'userStart' -User $Item.User -State 'running'
    if (Test-OffRunCancelled) { Stop-OffRunUser -Run $Run -Item $Item; return }

    $shown = [string]$Item.User.DisplayName                     # the name in the preview and in Review; the account is read again below
    if (-not $shown) { $shown = [string]$Item.User.Upn }
    foreach ($round in 1, 2) {
        $lost = $Off.LostCount
        $skip = $null; $ctx = $null
        $doing = ''                                             # Resolve-OffRunUser gives a full sentence
        try {
            $Item.User = Resolve-OffRunUser -RequestUser $Item.User -AdminId $Run.AdminId
            $res.Upn = [string]$Item.User.Upn
            $res.DisplayName = [string]$Item.User.DisplayName
            $doing = 'the account could not be read'
            $ctx = @(New-OffActionContext -User $Item.User -Options $Run.Options -Actions $Run.Actions) | Select-Object -Last 1
            $ctx.ShownName = $shown
            $ctx.CopyPlan = $Run.Copies[[string]$Item.User.Id]
            $doing = 'the snapshot could not be saved'
            $res.SnapshotFile = [string](@(Write-OffSnapshot -Ctx $ctx -Folder $Run.Folder -Stamp $Run.Stamp) | Select-Object -Last 1)
            if (-not $res.SnapshotFile -or -not [IO.File]::Exists($res.SnapshotFile)) { throw 'The file is missing.' }
        }
        catch {
            $skip = if ($doing) { "Nothing was changed because ${doing}: $(Get-OffRunError $_)" } else { "Nothing was changed. $(Get-OffRunError $_)" }
            $res.SnapshotFile = $null
        }
        if ($Off.LostCount -eq $lost -or -not ($skip -or $ctx.LoadErrors.Count -or $ctx.NotRecorded.Count -or $ctx.MailboxState -eq 'unknown')) { break }
        # The connection was gone while this was read. Nothing has been changed yet, so read it all once more when it is back.
        if ($round -eq 2 -or -not (Wait-OffConnection)) { break }
        if ($res.SnapshotFile) { try { [IO.File]::Delete($res.SnapshotFile) } catch { }; $res.SnapshotFile = $null }
    }
    if ($skip) {
        Write-OffRunErrorLog -Run $Run -Line "$($res.Upn) - $skip"
        $Item.Rest = @{ State = 'skipped'; Message = $skip }
        return
    }
    $Item.Ctx = $ctx
    $Item.HasMailbox = $ctx.Snapshot.HasMailbox
    $Item.Disconnected = $ctx.Disconnected
    $Item.Licenses = @($ctx.Snapshot.Licenses | Where-Object { $_ } | ForEach-Object { if ($_.SkuPartNumber) { $_.SkuPartNumber } else { $_.SkuId } })
    # what the account did have, so the status file never says "No license" about someone who had one
    $snap = $ctx.Snapshot
    $Item.Has = @{
        5 = @(@($snap.Groups) + @($snap.OwnedGroups) | Where-Object { $_ }).Count -gt 0; 6 = @($snap.RoleAssignments | Where-Object { $_ }).Count -gt 0; 7 = @($snap.AppAssignments | Where-Object { $_ }).Count -gt 0
        9 = @($snap.Mailbox.EmailAddresses | Where-Object { $_ -clike 'smtp:*' }).Count -gt 0; 13 = @($Item.Licenses).Count -gt 0
    }
    foreach ($gap in @($snap.NotRead)) {
        Write-OffRunErrorLog -Run $Run -Line "$($res.Upn) - Snapshot Action - Not in the snapshot: $gap"
        Send-OffRunProgress -Kind 'log' -User $Item.User -State 'warning' -Message "Not in the snapshot: $gap"
    }
    $ctx.Snapshot = $null                                       # it is in the file, and the contexts of everybody can be in memory at once
}

# Before the second round. The copies of other people can have taken an hour, so look again at what the rest relies on: is this still the same account,
# is sign-in still blocked, is there still no mailbox, and which groups is the person in? Step 13 itself reads the licenses again, and a mailbox that was
# there, right before it removes something.
function Update-OffRunUser {
    param($Run, $Item)
    $ctx = $Item.Ctx
    $noMailbox = ($ctx.MailboxState -eq 'none')
    foreach ($round in 1, 2) {
        $lost = $Off.LostCount
        $why = $null; $open = $null
        try {
            $now = Resolve-OffRunUser -RequestUser $Item.User -AdminId $Run.AdminId
            # Is the person let in again? Only believed at the second look, because Microsoft 365 can show a change late.
            $block = @($Item.Result.Actions | Where-Object { $_.ActionId -eq 1 -and @('success', 'warning') -contains $_.State }) | Select-Object -First 1
            if ($block -and $now.AccountEnabled -and (Wait-OffSeconds 30) -and (Resolve-OffRunUser -RequestUser $Item.User -AdminId $Run.AdminId).AccountEnabled) { $open = $block }
            if ($Run.Actions -contains 13) {
                $ctx.LoadErrors.Remove('Memberships')
                $groups = @(Read-OffActSection $ctx 'Memberships' {
                        Read-OffActAll "/users/$($ctx.User.Id)/memberOf?`$top=999" | Where-Object { $_.'@odata.type' -eq '#microsoft.graph.group' } | ForEach-Object { ConvertTo-OffActGroup $_ }
                    })
                if (-not $ctx.LoadErrors.Memberships) {
                    $ctx.Memberships = $groups
                    foreach ($g in $groups) { $ctx.GroupNames[$g.id] = $g.displayName }
                    $ctx.HeldGroups = @($ctx.HeldGroups | Where-Object { @($groups | ForEach-Object { $_.id }) -contains $_.id })          # somebody else can have taken the person out
                }
                if ($noMailbox) {
                    $look = Update-OffActMailbox $ctx
                    $ctx.MailboxState = $look.State
                    $ctx.MailboxError = $look.Error
                    $ctx.Disconnected = [bool]$look.Disconnected
                    # A mailbox that nobody has seen, so nobody has agreed to lose it either: for step 13 it is one that was not converted.
                    if ($look.State -eq 'found') { $ctx.ConvertState = 'failed'; $ctx.Actions = @($ctx.Actions) + 12 }
                }
            }
        }
        catch { $why = "Not done. $(Get-OffRunError $_)" }
        if ($Off.LostCount -eq $lost -or -not ($why -or $ctx.LoadErrors.Memberships -or $ctx.MailboxState -eq 'unknown')) { break }
        if ($round -eq 2 -or -not (Wait-OffConnection)) { break }
    }
    if (Test-OffRunCancelled) { return }                        # the reason is Stop then
    if ($open) {                                                # step 1 must not go on saying that the person can't sign in
        $before = $open.Message
        $open.State = 'warning'
        $open.Message = 'Sign-in was blocked, but Microsoft 365 shows it as open again. Maybe somebody else, or the directory sync, has turned it back on. Check it, and block it again if that was not meant.'
        if ($open.Message -ne $before) { Write-OffRunErrorLog -Run $Run -Line "$($Item.Result.Upn) - $($OffRunLogNames[1]) Action - $($open.Message)" }
    }
    if ($why) {
        Write-OffRunErrorLog -Run $Run -Line "$($Item.Result.Upn) - $why"
        $Item.Rest = @{ State = 'failed'; Message = $why }
    }
}

# Hands out the new password. Returns what to add when the password file could not be written.
function Save-OffRunPassword {
    param($Run, $Item, [string]$Password)
    $Item.Result.NewPassword = $Password
    if (-not $Run.Options.SavePasswordFile) { return }
    try { Add-OffRunText -Path $Run.PasswordPath -Text "$($Item.Result.Upn) - $Password`r`n"; $Run.PasswordWritten = $true }
    catch { return "The password file could not be written ($(Get-OffRunError $_)). Copy the password from the results screen." }
}

# Runs these steps, or records why not: each of them exactly once. With -Hold a copy is only started, and gets its result in a later round.
function Invoke-OffRunSteps {
    param($Run, $Item, $Steps, [switch]$Hold)
    $res = $Item.Result
    $ctx = $Item.Ctx
    foreach ($id in $Steps) {
        if ($id -eq 18 -and @($res.Actions | Where-Object { $_.ActionId -eq 18 }).Count) { continue }       # it ended before there was anything to wait for
        $held = ($id -eq 18 -and $Item.Held)                    # Microsoft is copying. Whatever happened since then, this must not say that nothing was started
        if (-not $Item.Rest -and -not $held -and (Test-OffRunCancelled)) { Stop-OffRunUser -Run $Run -Item $Item }
        $gap = $(if (-not $Item.Rest) { Get-OffRecordGap $ctx.NotRecorded $id })
        if ($Item.Rest -and $held) {
            $r = Get-OffCopyUnchecked -Ctx $ctx -Why (Get-OffActSentence $Item.Rest.Message)
            $r.Message = ConvertTo-OffOneLine $r.Message
            Write-OffRunErrorLog -Run $Run -Line "$($res.Upn) - $($OffRunLogNames[$id]) Action - $($r.Message)"
        }
        elseif ($Item.Rest) {
            $r = @{ State = $Item.Rest.State; Message = $Item.Rest.Message }
            if ($id -eq 13 -and $r.State -eq 'failed' -and $ctx) { $r.Message = "$(Get-OffActSentence $r.Message) $(Get-OffActStillIn $ctx)".Trim() }      # step 5 left these groups to this one
        }
        elseif ($gap) {
            $r = @{ State = 'skipped'; Message = $gap }
            Write-OffRunErrorLog -Run $Run -Line "$($res.Upn) - $($OffRunLogNames[$id]) Action - $gap"
        }
        else {
            Send-OffRunProgress -Kind 'action' -User $Item.User -ActionId $id -State 'running'
            $Item.Attempted = $true
            try { $r = $(if ($id -eq 18) { Invoke-OffRunCopyStep -Ctx $ctx -Hold:$Hold } else { Invoke-OffRunStep -ActionId $id -Ctx $ctx }) }
            finally { $res.Copy = $ctx.Copy }                   # whatever happens next, the result knows about a copy that was started
            if ($r.State -eq 'running') { $Item.Held = $true; continue }
            if ($id -eq 18 -and @('verified', 'leftOut') -notcontains $ctx.CopyState -and (Test-OffRunCancelled)) { $Run.Cancelled = $true }      # Stop ended the waiting, and there may be no step after it to say so
            if (@($r.RemovedLicenses).Count) { $Item.Removed = @{ Licenses = $r.RemovedLicenses; Note = $r.Note } }      # only the status file needs this
            if ($r.NewPassword) {
                $unsaved = Save-OffRunPassword -Run $Run -Item $Item -Password $r.NewPassword
                if ($unsaved) { $r.State = 'warning'; $r.Message = "$($r.Message) $unsaved".Trim() }
            }
            # "skipped" here means the step itself decided against it, for example to keep the licenses
            if (@('failed', 'warning', 'skipped') -contains $r.State) { Write-OffRunErrorLog -Run $Run -Line "$($res.Upn) - $($OffRunLogNames[$id]) Action - $($r.Message)" }
        }
        [void]$res.Actions.Add(@{ ActionId = $id; State = $r.State; Message = $r.Message })
        Send-OffRunProgress -Kind 'action' -User $Item.User -ActionId $id -State $r.State -Message $r.Message
    }
}

# Fills $Item, in one round or in several. $Round = @{ Steps; First; Last; Hold }.
function Invoke-OffRunUser {
    param($Run, $Item, $Round)
    if ($Round.First) { Start-OffRunUser -Run $Run -Item $Item }
    elseif (-not $Item.Rest -and -not (Test-OffRunCancelled)) { Update-OffRunUser -Run $Run -Item $Item }
    Invoke-OffRunSteps -Run $Run -Item $Item -Steps $Round.Steps -Hold:([bool]$Round.Hold)
    if (-not $Round.Last) { return }

    $Item.Ctx = $null
    $res = $Item.Result
    $counts = @{}
    foreach ($a in $res.Actions) { $counts[$a.State] = 1 + [int]$counts[$a.State] }
    $overall = @('failed', 'warning', 'success', 'nothing', 'skipped') | Where-Object { $counts[$_] } | Select-Object -First 1
    $words = [ordered]@{ success = 'done'; warning = 'partly done'; failed = 'failed'; nothing = 'nothing to do'; skipped = 'skipped' }
    $summary = @($words.Keys | Where-Object { $counts[$_] } | ForEach-Object { "$($counts[$_]) $($words[$_])" }) -join ', '
    Send-OffRunProgress -Kind 'userDone' -User $Item.User -State $overall -Message $summary
}

# ---------------------------------------------------------------- the run

# The address of a document library as the browser shows it. The same as Copies.IsLibrary.
function Test-OffRunLibrary {
    param([string]$Url)
    $u = $null
    return ([Uri]::TryCreate($Url.Trim(), [UriKind]::Absolute, [ref]$u) -and $u.Scheme -eq 'https' -and $u.Host -like '*.sharepoint.com' -and $u.AbsolutePath.Trim('/') -ne '' -and -not $u.AbsolutePath.StartsWith('/:'))
}

# What to do with each OneDrive, by user Id. A mistake in it refuses the whole run while nothing is changed yet: later it would leave people half done,
# and a plan that is not what the technician meant can cost somebody the license.
function Get-OffRunCopyPlans {
    param($Request, $People)
    if (-not (Test-OffRunLibrary $Request.Options.SharePoint.CopyLibraryUrl)) { throw "BAD_REQUEST|This client has no library for copies of OneDrives. Enter its address in the client's settings, or leave out 'Copy OneDrive to SharePoint'." }
    $plans = @{}
    $names = New-Object 'Collections.Generic.Dictionary[string,string]' ([StringComparer]::OrdinalIgnoreCase)      # SharePoint does not tell upper from lower case
    foreach ($u in $People) {
        $id = [string]$u.Id
        $who = $(if ($u.DisplayName) { [string]$u.DisplayName } else { [string]$u.Upn })
        $found = @($Request.Copies | Where-Object { $_ -and $id -and [string]$_.UserId -eq $id })
        if ($found.Count -ne 1) { throw "BAD_REQUEST|It is not clear what to do with the OneDrive of $who. Enter a folder name on the Review page, or leave the copy out there." }
        $plan = @{ UserId = $id; LeaveOut = [bool]$found[0].LeaveOut; FolderName = (Get-OffSharePointName ([string]$found[0].FolderName)); Earlier = $found[0].Earlier; LeaveBehind = 0 }
        if ($plan.Earlier -and -not $plan.LeaveOut) { $plan.LeaveBehind = [Math]::Max(0, [int]($found[0].LeaveBehind -as [int])) }      # nobody can agree to that before a check has found it
        $plans[$id] = $plan
        if ($plan.LeaveOut -or $plan.Earlier) { continue }
        if (-not $plan.FolderName) { throw "BAD_REQUEST|The folder name for $who cannot be used. Enter another one on the Review page." }
        if ($names.ContainsKey($plan.FolderName)) { throw "BAD_REQUEST|$($names[$plan.FolderName]) and $($u.Upn) would get the same folder, $($plan.FolderName). Enter another name for one of them on the Review page." }
        $names[$plan.FolderName] = [string]$u.Upn
    }
    return $plans
}

function Invoke-OffRun {
    param([Parameter(Mandatory = $true)]$Request)
    if (-not $Request.ExpectedTenantId) { throw 'WRONG_TENANT|This run does not say which tenant it is for. Nothing was changed.' }
    Assert-OffTenant -ExpectedTenantId $Request.ExpectedTenantId | Out-Null
    $Off.Patience = 120                                         # a run outlasts a short drop of the connection

    $actions = @(Get-OffRunOrder $Request.Actions)
    if ($actions.Count -eq 0) { throw 'BAD_REQUEST|Choose at least one action.' }
    $people = New-Object Collections.ArrayList
    $seen = @{}
    foreach ($u in @($Request.Users)) {
        if (-not $u) { continue }
        $k = if ($u.Id) { [string]$u.Id } else { [string]$u.Upn }
        if ($seen.ContainsKey($k)) { continue }
        $seen[$k] = $true
        [void]$people.Add($u)
    }
    if ($people.Count -eq 0) { throw 'BAD_REQUEST|Choose at least one person to offboard.' }
    $copies = @{}
    if ($actions -contains 18) { $copies = Get-OffRunCopyPlans -Request $Request -People $people }

    try {
        if (-not $Request.OutputFolder) { throw 'No folder was given.' }
        $folder = [IO.Path]::GetFullPath([string]$Request.OutputFolder)
        [void][IO.Directory]::CreateDirectory($folder)
    }
    catch { throw "OUTPUT_FOLDER|The records folder '$($Request.OutputFolder)' cannot be used, so nothing was changed. $(Get-OffRunError $_)" }

    # the signed-in admin's own object Id catches guest and renamed admins that the account name would miss
    $adminId = ''
    if ([string]$Off.Profile.AuthMode -ne 'certificate') {
        try { $adminId = [string](Invoke-OffGraph -Method GET -Uri '/me?$select=id,userPrincipalName').id } catch { }
    }

    $now = Get-Date
    $stamp = Get-OffRunStamp $now
    $run = @{
        Options = $Request.Options; Actions = $actions; Copies = $copies; Folder = $folder; Stamp = $stamp; AdminId = $adminId
        Date = $now.ToString('yyyy-MM-dd', [Globalization.CultureInfo]::InvariantCulture)
        CsvPath = [IO.Path]::Combine($folder, "M365UserOffBoarding_StatusFile_$stamp.csv")
        PasswordPath = [IO.Path]::Combine($folder, "PasswordLogFile_$stamp.txt")
        ErrorPath = [IO.Path]::Combine($folder, "ErrorsLogFile$stamp.txt")
        Rows = (New-Object Collections.ArrayList); Pending = (New-Object Collections.ArrayList); CsvStarted = $false; SecondRound = $false
        ErrorLogWritten = $false; PasswordWritten = $false; Cancelled = $false
    }

    # Addresses from the technician's list that this tenant does not know: the same file as in v3, so that nobody is forgotten.
    $unknown = @($Request.NotFound | ForEach-Object { ConvertTo-OffOneLine ([string]$_) } | Where-Object { $_ })
    $unknownPath = $null
    if ($unknown.Count) {
        $path = [IO.Path]::Combine($folder, "InvalidUsersLogFile$stamp.txt")
        try { Add-OffRunText -Path $path -Text (($unknown -join "`r`n") + "`r`n"); $unknownPath = $path }
        catch { Send-OffRunProgress -Kind 'log' -State 'warning' -Message ('The list of addresses that were not found could not be saved: ' + (Get-OffRunError $_)) }
    }

    $items = New-Object Collections.ArrayList
    foreach ($u in $people) {
        [void]$items.Add(@{
                User = $u; HasMailbox = $null; Disconnected = $false; Licenses = @(); Removed = $null; Has = @{}; Attempted = $false; Row = $null; Ctx = $null; Rest = $null; Held = $false
                Result = @{
                    UserId = [string]$u.Id; Upn = [string]$u.Upn; DisplayName = [string]$u.DisplayName; Actions = (New-Object Collections.ArrayList)
                    NewPassword = $null; SnapshotFile = $null; SharePointUrl = $null; SharePointError = $null; Copy = $null
                }
            })
    }

    # Copies of OneDrives take their time. So with several people everybody is locked out and signed out before the first copy starts. Then all copies are
    # started, because Microsoft works on them at the same time, and then each of them is waited for. The licenses wait for the copy.
    $rounds = @(@{ Steps = $actions; First = $true; Last = $true })
    if ($actions -contains 18 -and $people.Count -gt 1) {
        $copyAt = [array]::IndexOf($actions, 18)
        $rounds = @(
            @{ Steps = @($actions | Select-Object -First $copyAt); First = $true; Last = $false }
            @{ Steps = @(18); First = $false; Last = $false; Hold = $true }
            @{ Steps = @($actions | Select-Object -Skip $copyAt); First = $false; Last = $true }
        )
    }
    foreach ($round in $rounds) {
        $run.SecondRound = -not $round.First
        for ($i = 0; $i -lt $items.Count; $i++) {
            $item = $items[$i]
            try { Invoke-OffRunUser -Run $run -Item $item -Round $round | Out-Null }
            catch {
                # not expected: every step above handles its own errors. Say what did not happen and go on with the next person.
                $why = "Not done because of an unexpected error: $(Get-OffRunError $_)"
                Write-OffRunErrorLog -Run $run -Line "$($item.Result.Upn) - $why"
                $item.Rest = @{ State = 'failed'; Message = $why }
                $have = @($item.Result.Actions | ForEach-Object { $_.ActionId })
                foreach ($id in $round.Steps) {
                    if ($have -contains $id) { continue }
                    $r = @{ ActionId = $id; State = 'failed'; Message = $why }
                    if ($id -eq 18 -and $item.Ctx -and (Test-OffRunCopySent $item.Ctx.Copy $item.Ctx.CopyFirst)) {      # "failed" would say that nothing was started
                        $r.State = 'warning'
                        $r.Message = ConvertTo-OffOneLine (Get-OffCopyUnchecked -Ctx $item.Ctx -Why (Get-OffActSentence $why)).Message
                    }
                    if ($id -eq 2 -and $item.Ctx -and $item.Ctx.Password) {         # it broke during step 2, so this may be the password now
                        $r.State = 'warning'
                        $r.Message = "$(Get-OffActSentence $why) The new password may or may not be the one that works now. Run this step again to be sure. $(Save-OffRunPassword -Run $run -Item $item -Password $item.Ctx.Password)".Trim()
                    }
                    [void]$item.Result.Actions.Add($r)
                    if (-not $round.Last) { Send-OffRunProgress -Kind 'action' -User $item.User -ActionId $id -State $r.State -Message $r.Message }      # the others come first, so say it now
                }
                if ($round.Last) { $item.Ctx = $null; Send-OffRunProgress -Kind 'userDone' -User $item.User -State 'failed' -Message $why }
            }
            $row = New-OffCsvRow -Item $item -Run $run
            if ($round.First) { [void]$run.Rows.Add($row) } else { $run.Rows[$i] = $row }
            if ("$row" -cne "$($item.Row)") { [void]$run.Pending.Add($row) }
            $item.Row = $row
            Save-OffRunCsv -Run $run
        }
    }
    Save-OffRunCsv -Run $run -Final

    # like v3, people nothing was done for get no SharePoint folder
    if ($run.Options.SharePoint -and $run.Options.SharePoint.Enabled) {
        Send-OffStatusToSharePoint -Run $run -Items @($items | Where-Object { $_.Attempted }) | Out-Null
    }

    $users = @(foreach ($item in $items) { $item.Result.Actions = @($item.Result.Actions.ToArray()); $item.Result })
    return @{
        RunId = $Request.RunId; Cancelled = [bool]$run.Cancelled; Users = $users; NotFound = $unknown; InvalidUsersFile = $unknownPath
        StatusCsv = $(if ($run.CsvStarted) { $run.CsvPath }); ErrorLog = $(if ($run.ErrorLogWritten) { $run.ErrorPath }); PasswordFile = $(if ($run.PasswordWritten) { $run.PasswordPath })
    }
}
