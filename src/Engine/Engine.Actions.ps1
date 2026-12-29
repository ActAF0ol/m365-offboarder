# Engine.Actions.ps1 - the offboarding actions 1 to 16, the dispatcher and the read-only preflight. Step 18 is in Engine.Copy.ps1.
# Public: New-OffActionContext, Invoke-OffAction, Get-OffPreflight, ConvertTo-OffAutoReplyHtml, New-OffPassword.
# Everything named *-OffAct* is a helper private to this file. ASCII only, Windows PowerShell 5.1.
#
# Rule of thumb: what could not be read is never changed, and what is not certain is never reported as done.

# ------------------------------------------------------------------------------------------------ small helpers

function New-OffActResult {
    param([string]$State, [string]$Message, [string]$NewPassword)
    $r = @{ State = $State; Message = (Get-OffActSentence $Message) }
    if ($NewPassword) { $r.NewPassword = $NewPassword }
    return $r
}

# Readable error text for a message. -Person adds the on-premises explanation when that is the real cause.
function Get-OffActErrorText {
    param($ErrorRecord, $Ctx, [switch]$Person)
    $text = $null
    try { $text = [string](Get-OffErrorText $ErrorRecord) } catch { }
    if ([string]::IsNullOrWhiteSpace($text)) { $text = [string]$ErrorRecord.Exception.Message }
    $text = ($text -replace '\s+', ' ').Trim()
    if ($Person) {
        if ($text -match 'on-premises mastered|synchronized from your on-premises') { $text = "This person is synced from on-premises Active Directory, so change it there." }
        elseif ($Ctx -and $Ctx.Directory.onPremisesSyncEnabled) { $text = (Get-OffActSentence $text) + ' This person is synced from on-premises Active Directory, which can be the reason.' }
    }
    return $text
}

function Get-OffActSentence {
    param([string]$Text)
    $t = "$Text".Trim()
    if ($t -and $t -notmatch '[.!?)]$') { $t += '.' }
    return $t
}

# "A, B, C and 4 more"
function Format-OffActNames {
    param($Names, [int]$Max = 20)
    $n = @($Names | Where-Object { $null -ne $_ } | ForEach-Object { [string]$_ })
    if ($n.Count -le $Max) { return ($n -join ', ') }
    return (($n[0..($Max - 1)] -join ', ') + " and $($n.Count - $Max) more")
}

# What did not work and why, as "A, B (reason); C (other reason)". Never shortened: these are the names somebody has to act on.
function New-OffActIssue { param([string]$Name, [string]$Why) return [pscustomobject]@{ Name = $Name; Why = $Why.Trim().TrimEnd('.') } }
function Format-OffActIssues {
    param($Issues)
    $byReason = [ordered]@{}
    foreach ($i in @($Issues)) { $byReason[$i.Why] = @($byReason[$i.Why] | Where-Object { $_ }) + @($i.Name) }
    return (@($byReason.Keys | ForEach-Object { "$($byReason[$_] -join ', ') ($_)" }) -join '; ')
}

function Format-OffActCount {
    param([int]$Count, [string]$One, [string]$Many)
    if ($Count -eq 1) { return "1 $One" }
    return "$Count $Many"
}

# Graph list as a flat array without nulls, whatever way the wrapper returns 0, 1 or many items. Wrap calls in @().
function Read-OffActAll {
    param([string]$Uri)
    $res = Invoke-OffGraph -Method GET -Uri $Uri -All
    foreach ($item in @($res)) { if ($null -ne $item) { $item } }
}

# Runs one read of the context. A failure is recorded, never swallowed: the action that needs the data refuses to run.
function Read-OffActSection {
    param($Ctx, [string]$Section, [scriptblock]$Read)
    try { $items = @(& $Read) } catch { $Ctx.LoadErrors[$Section] = Get-OffActErrorText $_; return }
    $items                                                          # all or nothing: a half-read list is not handed out
}

# Exchange says "this object does not exist". A missing cmdlet, a dropped connection or any other error is NOT that.
function Test-OffActExchangeNotFound {
    param($ErrorRecord)
    if ($ErrorRecord.Exception -is [System.Management.Automation.CommandNotFoundException]) { return $false }
    $text = "$($ErrorRecord.Exception.Message) $($ErrorRecord.FullyQualifiedErrorId) $($ErrorRecord.ErrorDetails.Message)"
    if ($text -match 'ManagementObjectNotFoundException') { return $true }
    # Exchange has two wordings: "object 'x' couldn't be found on 'server'" and "Couldn't find object "x"".
    if ($text -notmatch "could(n.t| not) be found|was(n.t| not) found|could(n.t| not) find (the |any )?(object|recipient)\b") { return $false }
    return [bool](Test-OffNotFound $ErrorRecord)
}

# Graph says the tenant has no Entra ID P2 (AadPremiumLicenseRequired). Anything else, missing rights included, is a real error.
function Test-OffActNoPremium {
    param($ErrorRecord)
    $code = ''
    if ($ErrorRecord.Exception.Data) { $code = [string]$ErrorRecord.Exception.Data['OffCode'] }
    $text = "$code $($ErrorRecord.Exception.Message) $($ErrorRecord.ErrorDetails.Message)"
    return ($text -match 'AadPremiumLicenseRequired|\btenant (needs|requires|must have)\b.*\b(Premium|P2|Governance)\b.*\blicen[sc]e')
}

# Text for a mailbox that lost its license. Exchange deletes it 30 days after that, and reconnects it when the person has a license again.
# Exchange can remember a mailbox for longer than that, and one that was moved on-premises looks the same from here, so the text says when not to do it.
$global:OffActDisconnected = 'The mailbox is disconnected because its license was removed. Give the person a license with Exchange, wait until the mailbox is back, then run this again. Do not do that if the mailbox was moved on-premises or lost its license more than 30 days ago: the person would get a second, empty mailbox.'
# Exchange can show a change late. The seconds to wait before each look, 30 together.
$global:OffActWaits = 0, 2, 3, 5, 5, 5, 10

# Exchange found no mailbox. That can also mean a disconnected one, and then no license may go: the one just given back is what saves it.
# Microsoft: a mailbox that lost its license is not always listed as soft-deleted. Get-User still remembers that there was one.
function Get-OffActMailboxAbsence {
    param([string]$Id, [string]$Upn)
    $old = $false
    try {
        foreach ($who in @($Id, $Upn | Where-Object { $_ })) {
            try { $hits = @(Get-Mailbox -Identity $who -SoftDeletedMailbox -ErrorAction Stop -WarningAction SilentlyContinue) }
            catch { if (Test-OffActExchangeNotFound $_) { continue }; throw }
            foreach ($m in $hits) {                                  # an Identity nobody has can return every object, so check whose it is
                if ($null -eq $m) { continue }
                $owner = [string]$m.ExternalDirectoryObjectId
                if ($owner -eq $Id -or (-not $owner -and $Upn -and "$($m.UserPrincipalName)" -eq $Upn)) { $old = $true }
            }
        }
        if (-not $old) {
            # An object Id is not a documented value for Get-User, so a "not found" for it is only believed when the sign-in name is not found either.
            $people = @()
            foreach ($who in @($Id, $Upn | Where-Object { $_ })) {
                try { $people = @(Get-User -Identity $who -ErrorAction Stop -WarningAction SilentlyContinue | Where-Object { $null -ne $_ }) }
                catch { if (Test-OffActExchangeNotFound $_) { continue }; throw }
                if ($people.Count) { break }
            }
            foreach ($p in $people) {
                if ("$($p.ExternalDirectoryObjectId)" -and "$($p.ExternalDirectoryObjectId)" -ne $Id) { continue }
                $before = "$($p.PreviousRecipientTypeDetails)"
                if ($before -match 'Mailbox$' -and $before -notmatch '^(Remote|Group)') { $old = $true }
            }
        }
    }
    catch { return @{ State = 'unknown'; Mailbox = $null; Identity = $Id; Error = "Exchange could not say whether there is a disconnected mailbox. $(Get-OffActErrorText $_)" } }
    if ($old) { return @{ State = 'unknown'; Mailbox = $null; Identity = $Id; Error = $global:OffActDisconnected; Disconnected = $true } }
    return @{ State = 'none'; Mailbox = $null; Identity = $Id; Error = $null }
}

# Looks the mailbox up by object Id. State: found | none | unknown. "none" needs clean "does not exist" answers and no trace of a
# disconnected mailbox; a disconnected one is "unknown" with Disconnected = $true.
function Get-OffActMailbox {
    param([string]$Id, [string]$Upn)
    $mbx = $null
    $missing = $false
    try { $mbx = @(Get-Mailbox -Identity $Id -ErrorAction Stop -WarningAction SilentlyContinue | Where-Object { $null -ne $_ }) }
    catch {
        if (-not (Test-OffActExchangeNotFound $_)) { return @{ State = 'unknown'; Mailbox = $null; Identity = $Id; Error = (Get-OffActErrorText $_) } }
        $missing = $true
    }
    if (-not $missing) {
        if ($mbx.Count -eq 0) { return @{ State = 'unknown'; Mailbox = $null; Identity = $Id; Error = 'Exchange gave an empty answer.' } }
        if ($mbx.Count -gt 1) { return @{ State = 'unknown'; Mailbox = $null; Identity = $Id; Error = 'Exchange found more than one mailbox.' } }
        $owner = [string]$mbx[0].ExternalDirectoryObjectId
        if ($owner -and $owner -ne $Id) { return @{ State = 'unknown'; Mailbox = $null; Identity = $Id; Error = 'Exchange returned a different mailbox.' } }
        return @{ State = 'found'; Mailbox = $mbx[0]; Identity = $Id; Error = $null }
    }
    if (-not $Upn) { return (Get-OffActMailboxAbsence -Id $Id -Upn $Upn) }
    try { $mbx = @(Get-Mailbox -Identity $Upn -ErrorAction Stop -WarningAction SilentlyContinue | Where-Object { $null -ne $_ }) }
    catch {
        if (Test-OffActExchangeNotFound $_) { return (Get-OffActMailboxAbsence -Id $Id -Upn $Upn) }
        return @{ State = 'unknown'; Mailbox = $null; Identity = $Id; Error = (Get-OffActErrorText $_) }
    }
    if ($mbx.Count -ne 1) { return @{ State = 'unknown'; Mailbox = $null; Identity = $Id; Error = 'Exchange gave an unclear answer.' } }
    $owner = [string]$mbx[0].ExternalDirectoryObjectId
    if ($owner -eq $Id -or (-not $owner -and "$($mbx[0].UserPrincipalName)" -eq $Upn)) {
        return @{ State = 'found'; Mailbox = $mbx[0]; Identity = $Upn; Error = $null }
    }
    # The address belongs to somebody else's mailbox (common after a conversion): this person has none now.
    return (Get-OffActMailboxAbsence -Id $Id -Upn $Upn)
}

# Re-reads the mailbox into the context. Returns the lookup.
function Update-OffActMailbox {
    param($Ctx)
    $look = Get-OffActMailbox -Id $Ctx.User.Id -Upn $Ctx.Upn
    if ($look.State -eq 'found') { $Ctx.Mailbox = $look.Mailbox; $Ctx.MailboxId = $look.Identity }
    return $look
}

# $null when the mailbox can be worked on, otherwise the result to return.
function Get-OffActMailboxStop {
    param($Ctx)
    if ($Ctx.MailboxState -eq 'found') { return $null }
    if ($Ctx.MailboxState -eq 'none') { return (New-OffActResult 'nothing' 'This person has no mailbox.') }
    if ($Ctx.Disconnected) { return (New-OffActResult 'failed' "Nothing was changed. $($Ctx.MailboxError)") }
    return (New-OffActResult 'failed' ('The mailbox could not be read from Exchange, so nothing was changed. ' + (Get-OffActSentence $Ctx.MailboxError)))
}

function Get-OffActSmtpAddresses {
    param($Mailbox, [switch]$AliasesOnly)
    foreach ($a in @($Mailbox.EmailAddresses)) {
        $s = [string]$a
        if ($AliasesOnly) { if ($s -clike 'smtp:*') { $s } }        # capital SMTP: is the main address
        elseif ($s -like 'smtp:*') { $s.Substring(5) }
    }
}

# Directory sync in an Exchange hybrid company can turn a shared mailbox back into a user mailbox, and without a license that one is
# deleted after 30 days. Hybrid and plain sync look the same from here, so every synced person who has (or may have) a mailbox counts.
function Test-OffActSyncRisk {
    param($Ctx)
    return ([bool]$Ctx.Directory.onPremisesSyncEnabled -and $Ctx.MailboxState -ne 'none')
}

function Get-OffActSyncAdvice {
    param($Ctx)
    return "If the company runs Exchange hybrid, make the mailbox shared on-premises too: Set-RemoteMailbox -Identity $($Ctx.Upn) -Type Shared."
}

# The name for this person in -ManagedBy: the main address, else the sign-in name. An object Id is not a documented value there.
# Returns '' unless Exchange says that the address is this person's: without a mailbox it can belong to a colleague by now, as an alias
# for example, and Exchange would then change the colleague. $Ctx.NameTaken is that address, for the message.
function Get-OffActExchangeName {
    param($Ctx)
    $Ctx.NameTaken = ''
    $address = "$($Ctx.Mailbox.PrimarySmtpAddress)".Trim()
    if ($address -notlike '*@*') { $address = [string]$Ctx.Upn }
    try { $hits = @(Get-Recipient -Identity $address -ErrorAction Stop -WarningAction SilentlyContinue | Where-Object { $null -ne $_ }) }
    catch { if (Test-OffActExchangeNotFound $_) { return '' }; throw }
    if ($hits.Count -eq 1 -and "$($hits[0].ExternalDirectoryObjectId)" -eq [string]$Ctx.User.Id) { return $address }
    if ($hits.Count) { $Ctx.NameTaken = $address }
    return ''
}

# Every distribution list and mail-enabled security group this person owns. Exchange not knowing the person means "owns none" only
# when there is no connected mailbox; for anybody else it is an error. Also used by the snapshot.
function Read-OffActOwnedLists {
    param($Ctx)
    $name = Get-OffActExchangeName $Ctx
    if (-not $name) {
        if ($Ctx.MailboxState -eq 'none' -or $Ctx.Disconnected) { return }
        throw 'Exchange does not know this person by their own address.'
    }
    try { $lists = @(Get-DistributionGroup -ManagedBy $name -ResultSize Unlimited -ErrorAction Stop -WarningAction SilentlyContinue) }
    catch { if (($Ctx.MailboxState -eq 'none' -or $Ctx.Disconnected) -and (Test-OffActExchangeNotFound $_)) { return }; throw }
    foreach ($d in $lists) { if ($null -ne $d) { $d } }
}

function Get-OffActListId {
    param($List)
    if ("$($List.ExternalDirectoryObjectId)") { return [string]$List.ExternalDirectoryObjectId }
    return [string]$List.Identity
}

function Get-OffActSizeGb {
    param($Size)
    $m = [regex]::Match([string]$Size, '\((\d[^)a-zA-Z]*)')       # "1.2 GB (1,288,490,188 bytes)", any thousands separator
    if (-not $m.Success) { return $null }
    return [double]($m.Groups[1].Value -replace '\D', '') / 1GB
}

# Same person as the signed-in admin. (Guest admins never get this far: connecting refuses them.)
function Test-OffActSelf {
    param($Ctx)
    $account = ''
    if ($global:Off) { $account = "$($global:Off.Account)".Trim() }
    if (-not $account -or $account -notlike '*@*') { return $false }
    $names = @($Ctx.Upn, $Ctx.User.Upn, $Ctx.Directory.mail)
    return ($names -contains $account)
}

# ------------------------------------------------------------------------------------------------ context

function ConvertTo-OffActGroup {
    param($Group)
    $types = @($Group.groupTypes | Where-Object { $_ })
    $unified = $types -contains 'Unified'
    $mail = [bool]$Group.mailEnabled
    $kind = 'Security group'
    if ($unified) { $kind = 'Microsoft 365 group' }
    elseif ($mail -and $Group.securityEnabled) { $kind = 'Mail-enabled security group' }
    elseif ($mail) { $kind = 'Distribution list' }
    $name = [string]$Group.displayName
    if (-not $name) { $name = "(group without a readable name, $($Group.id))" }
    return [pscustomobject]@{
        id = [string]$Group.id; displayName = $name; kind = $kind; mail = $Group.mail; groupTypes = $types
        mailEnabled = $mail; securityEnabled = [bool]$Group.securityEnabled
        onPremisesSyncEnabled = [bool]$Group.onPremisesSyncEnabled; isAssignableToRole = [bool]$Group.isAssignableToRole
        isDynamic = ($types -contains 'DynamicMembership'); viaExchange = ($mail -and -not $unified); ownerCount = 0
    }
}

function Get-OffActGroupName {
    param($Ctx, [string]$GroupId)
    if ($Ctx.GroupNames.ContainsKey($GroupId)) { return $Ctx.GroupNames[$GroupId] }
    $name = $null
    try { $name = [string](Invoke-OffGraph -Method GET -Uri ('/groups/{0}?$select=id,displayName' -f $GroupId)).displayName } catch { }
    if (-not $name) { $name = "a group whose name could not be read ($GroupId)" }
    $Ctx.GroupNames[$GroupId] = $name
    return $name
}

# The names the admin center uses, for messages. Same list as in Views/Steps/ReviewStep.xaml.cs. The snapshot and the "Removed licenses"
# cell of the status file keep Microsoft's part numbers, as v3 did.
$global:OffActProducts = @{
    'SPB' = 'Microsoft 365 Business Premium'; 'O365_BUSINESS_PREMIUM' = 'Microsoft 365 Business Standard'; 'O365_BUSINESS_ESSENTIALS' = 'Microsoft 365 Business Basic'; 'O365_BUSINESS' = 'Microsoft 365 Apps for business'
    'SPE_E3' = 'Microsoft 365 E3'; 'SPE_E5' = 'Microsoft 365 E5'; 'SPE_F1' = 'Microsoft 365 F3'; 'STANDARDPACK' = 'Office 365 E1'; 'ENTERPRISEPACK' = 'Office 365 E3'; 'ENTERPRISEPREMIUM' = 'Office 365 E5'
    'EXCHANGESTANDARD' = 'Exchange Online (Plan 1)'; 'EXCHANGEENTERPRISE' = 'Exchange Online (Plan 2)'; 'AAD_PREMIUM' = 'Microsoft Entra ID P1'; 'AAD_PREMIUM_P2' = 'Microsoft Entra ID P2'
    'INTUNE_A' = 'Microsoft Intune Plan 1'; 'EMS' = 'Enterprise Mobility + Security E3'; 'EMSPREMIUM' = 'Enterprise Mobility + Security E5'; 'POWER_BI_PRO' = 'Power BI Pro'; 'VISIOCLIENT' = 'Visio Plan 2'; 'PROJECTPROFESSIONAL' = 'Project Plan 3'
}

function Get-OffActSkuName {
    param($Ctx, [string]$SkuId, [switch]$PartNumber)
    foreach ($l in $Ctx.Licenses) {
        if ($l.skuId -ne $SkuId) { continue }
        if (-not $PartNumber -and $global:OffActProducts[$l.skuPartNumber]) { return $global:OffActProducts[$l.skuPartNumber] }
        return $l.skuPartNumber
    }
    return "license $SkuId"
}

# One row per way a license reaches the person: directly, or through a group (assignedByGroup). Takes a user object from Graph.
function Get-OffActLicenseRows {
    param($Directory)
    $rows = @($Directory.licenseAssignmentStates | Where-Object { $_ })
    if ($rows.Count -eq 0) { $rows = @($Directory.assignedLicenses | Where-Object { $_ } | ForEach-Object { [pscustomobject]@{ skuId = $_.skuId; assignedByGroup = $null; state = ''; disabledPlans = $_.disabledPlans } }) }
    $rows
}

# Does this row really give a mailbox, or OneDrive? yes | no | maybe. A plan that is switched off gives nothing: licenseDetails calls it
# Disabled, and each row lists its own in disabledPlans (the same license can come twice, with different plans on).
# "maybe" is for what cannot be told. Nobody loses a license because of a "maybe".
# 'onedrive' is for the sentences about OneDrive: any plan with SharePoint in its name. 'storage' is for what the OneDrive copy relies on, and stricter:
# "yes" only for the SharePoint and OneDrive plans that are sold as such, "no" for Office for the web, Copilot, extra storage and Multi-Geo, which hold no
# OneDrive, and "maybe" for the rest, such as the basic OneDrive of Visio. Names: learn.microsoft.com/entra/identity/users/licensing-service-plan-reference
$global:OffActStoragePlans = '^(SHAREPOINT(STANDARD|ENTERPRISE|DESKLESS|LITE|_S_DEVELOPER)|ONEDRIVE(STANDARD|ENTERPRISE))(_GOV|_EDU|_MIDMARKET)?$'
$global:OffActNoStorage = '^SHAREPOINT(WAC|STORAGE|ONLINE_MULTIGEO)|COPILOT'
function Get-OffActPlan {
    param($Ctx, $Row, [ValidateSet('mailbox', 'onedrive', 'storage')][string]$What)
    $license = @($Ctx.Licenses | Where-Object { $_.skuId -eq [string]$Row.skuId })[0]
    if (-not $license -or $license.plans.Count -eq 0) { return 'maybe' }
    if ($What -eq 'mailbox') { $plans = @($license.plans | Where-Object { $_.name -like 'EXCHANGE_*' -and $_.name -notmatch 'FOUNDATION|ARCHIVE|ANALYTICS' }) }
    else { $plans = @($license.plans | Where-Object { $_.name -match 'SHAREPOINT|ONEDRIVE' -and ($What -ne 'storage' -or $_.name -notmatch $global:OffActNoStorage) }) }
    $off = @($Row.disabledPlans | Where-Object { $_ } | ForEach-Object { [string]$_ })
    $plans = @($plans | Where-Object { $_.status -ne 'Disabled' -and -not ($_.id -and $off -contains $_.id) })
    if ($plans.Count -eq 0) { return 'no' }
    if ("$($Row.state)" -notlike 'Active*') { return 'maybe' }        # in error: this row may not have been applied
    if ($What -eq 'storage') { $plans = @($plans | Where-Object { $_.name -match $global:OffActStoragePlans }) }
    if (@($plans | Where-Object { $_.status -eq 'Success' }).Count -eq 0) { return 'maybe' }
    return 'yes'
}

# Entra takes a group license back some minutes after the person has left the group, and Graph lists it until then. Does this row stay?
# yes | no | maybe. "no": the person left the group in this run or before it. "maybe": the memberships could not be read.
function Get-OffActRowStays {
    param($Ctx, $Row)
    $gid = [string]$Row.assignedByGroup
    if (-not $gid) { return 'yes' }
    if ($Ctx.RemovedGroups.ContainsKey($gid)) { return 'no' }
    if ($Ctx.LoadErrors.Memberships) { return 'maybe' }
    if (@($Ctx.Memberships | Where-Object { $_.id -eq $gid }).Count) { return 'yes' }
    return 'no'
}

# Like Get-OffActPlan, but for what is left: a license that is on its way out gives nothing.
function Get-OffActPlanLeft {
    param($Ctx, $Row, [ValidateSet('mailbox', 'onedrive', 'storage')][string]$What)
    $stays = Get-OffActRowStays $Ctx $Row
    if ($stays -eq 'no') { return 'no' }
    $plan = Get-OffActPlan $Ctx $Row $What
    if ($plan -eq 'yes') { return $stays }
    return $plan
}

# Do these rows leave the mailbox a license? yes | no | maybe
function Get-OffActMailboxCover {
    param($Ctx, $Rows)
    $cover = 'no'
    foreach ($row in @($Rows | Where-Object { $_ })) {
        $plan = Get-OffActPlanLeft $Ctx $row 'mailbox'
        if ($plan -eq 'yes') { return 'yes' }
        if ($plan -eq 'maybe') { $cover = 'maybe' }
    }
    return $cover
}

# Is the mailbox deleted when its license goes? Not when there is none, or when it is a shared or room mailbox that nothing turns back.
# A mailbox that could not be read counts as one that is.
function Test-OffActMailboxAtStake {
    param($Ctx)
    if ($Ctx.MailboxState -eq 'none') { return $false }
    return (-not ($Ctx.MailboxState -eq 'found' -and -not $Ctx.MailboxGone -and "$($Ctx.Mailbox.RecipientTypeDetails)" -ne 'UserMailbox' -and -not (Test-OffActSyncRisk $Ctx)))
}

# Warning for a user mailbox that has no license (any more), whoever took it, else nothing. Look at what is left, not at what a step took.
# A mailbox that could not be read counts as one.
function Get-OffActBareRisk {
    param($Ctx, $Rows)
    if ($Ctx.MailboxState -eq 'unknown' -and -not $Ctx.Disconnected -and (Get-OffActMailboxCover $Ctx $Rows) -ne 'yes') {
        return 'Exchange could not say whether this person has a mailbox, and no license for one is certain. A user mailbox without a license is deleted after 30 days. Look in the Exchange admin center.'
    }
    if ($Ctx.MailboxState -ne 'found' -or "$($Ctx.Mailbox.RecipientTypeDetails)" -ne 'UserMailbox') { return }
    $cover = Get-OffActMailboxCover $Ctx $Rows
    if ($cover -eq 'no') { 'This user mailbox has no license, so it will be deleted after 30 days. To keep the mail, convert it to a shared mailbox now, or give the person a license with Exchange.' }
    elseif ($cover -eq 'maybe') { 'It is not certain that this user mailbox still has a license, and without one it is deleted after 30 days. Check the licenses in the Microsoft 365 admin center.' }
}

function Test-OffActDynamicGroup {
    param($Ctx, [string]$GroupId)
    return (@($Ctx.Memberships | Where-Object { $_.id -eq $GroupId -and $_.isDynamic }).Count -gt 0)
}

# Names of the dynamic groups the mailbox depends on: they give its license and nothing more certain does.
function Get-OffActDynamicSupply {
    param($Ctx, $Rows)
    $names = @()
    foreach ($row in @($Rows)) {
        $plan = Get-OffActPlanLeft $Ctx $row 'mailbox'
        if ($plan -eq 'no') { continue }
        $gid = [string]$row.assignedByGroup
        if ($gid -and (Test-OffActDynamicGroup $Ctx $gid)) { $names += Get-OffActGroupName $Ctx $gid }
        elseif ($plan -eq 'yes') { return }
    }
    $names | Select-Object -Unique
}

# Do these rows take the mailbox's license away, with nothing certain left in $Kept?
function Test-OffActMailboxLicenseLost {
    param($Ctx, $Lost, $Kept)
    if ((Get-OffActMailboxCover $Ctx $Kept) -eq 'yes') { return $false }
    return (@($Lost | Where-Object { $_ -and (Get-OffActPlan $Ctx $_ 'mailbox') -ne 'no' }).Count -gt 0)
}

# Warning for a step that changes the account while only a dynamic group gives the mailbox its license, else nothing.
function Get-OffActDynamicRisk {
    param($Ctx)
    $rule = @(Get-OffActDynamicSupply $Ctx (Get-OffActLicenseRows $Ctx.Directory))
    if ($rule.Count -eq 0) { return }
    if (-not (Test-OffActMailboxAtStake $Ctx)) {
        $needs = @(Get-OffActLicenseNeeds $Ctx | ForEach-Object { $_.Text })      # a shared mailbox can need its license too
        if ($needs.Count) { return "The mailbox license comes from the dynamic group $($rule -join ', '), whose rule can now drop the person. $($needs -join ' ') If that matters, give the person a direct license." }
        return
    }
    $next = 'Convert the mailbox to shared now, or give the person a direct license.'
    if ($Ctx.MailboxState -ne 'found' -or (Test-OffActSyncRisk $Ctx)) { $next = 'Give the person a direct license now.' }
    elseif ($Ctx.Actions -contains 12) { $next = "If 'Convert to shared mailbox' does not succeed in this run, convert the mailbox or give the person a direct license right away." }
    return "The mailbox license comes from the dynamic group $($rule -join ', '), whose rule can now drop the person. Without a license the mailbox is deleted after 30 days. $next"
}

# Adds that warning to the first step that really changes the account, once per person. Step 5 says it again, because it is about the groups.
function Add-OffActDynamicRisk {
    param($Ctx, $Result)
    if ($Ctx.RuleTold -or @('success', 'warning') -notcontains $Result.State) { return $Result }
    $Ctx.RuleTold = $true
    $rule = Get-OffActDynamicRisk $Ctx
    if ($rule) { $Result.State = 'warning'; $Result.Message = "$($Result.Message) $rule" }
    return $Result
}

# @{ Known; Gb } of the mailbox, read once per person.
function Get-OffActMailboxSize {
    param($Ctx)
    if (-not $Ctx.MailboxSize) {
        $size = @{ Known = $true; Gb = [double]0 }
        try {
            $stats = @(Get-MailboxStatistics -Identity $Ctx.MailboxId -ErrorAction Stop -WarningAction SilentlyContinue | Where-Object { $null -ne $_ })
            if ($stats.Count) {                                       # no answer = nobody ever opened the mailbox
                $gb = Get-OffActSizeGb $stats[0].TotalItemSize
                if ($null -eq $gb) { $size.Known = $false } else { $size.Gb = [double]$gb }
            }
        }
        catch { $size.Known = $false }
        $Ctx.MailboxSize = $size
    }
    return $Ctx.MailboxSize
}

# Why even a shared mailbox needs a license, as @{ Level; Text }. Nothing when it does not.
function Get-OffActLicenseNeeds {
    param($Ctx, [switch]$SizeOnly)
    if ($Ctx.MailboxState -ne 'found') { return }
    $size = Get-OffActMailboxSize $Ctx
    if (-not $size.Known) { @{ Level = 'warning'; Text = 'The mailbox size could not be read. A shared mailbox over 50 GB needs a license.' } }
    elseif ($size.Gb -gt 50) { @{ Level = 'danger'; Text = "The mailbox is $([Math]::Round($size.Gb, 2)) GB. A shared mailbox over 50 GB needs a license, or it stops receiving mail." } }
    if ($SizeOnly) { return }
    $extra = @()
    if ($Ctx.Mailbox.LitigationHoldEnabled -eq $true) { $extra += 'is on litigation hold' }
    $archive = "$($Ctx.Mailbox.ArchiveGuid)"
    if ("$($Ctx.Mailbox.ArchiveStatus)" -eq 'Active' -or ($archive -and $archive -ne [guid]::Empty.ToString())) { $extra += 'has an online archive' }
    if ($extra.Count) { @{ Level = 'warning'; Text = "The mailbox $($extra -join ' and '), which needs an Exchange license. Losing the license can end that." } }
}

# Reads everything the actions, the snapshot and the preflight need. Read-only.
# Throws only when the user cannot be read; every other failure goes to LoadErrors and stops the action that needs it.
function New-OffActionContext {
    param($User, $Options, $Actions)
    $id = [string]$User.Id
    if ($id -notmatch '^[0-9A-Za-z-]+$') { throw 'The user has no directory Id. Search for the person again.' }
    $ctx = @{
        User = $User; Options = $Options; Actions = @(@($Actions) | Where-Object { $null -ne $_ } | ForEach-Object { [int]$_ })
        Upn = [string]$User.Upn; Directory = $null; IsSelf = $false
        Mailbox = $null; MailboxState = 'unknown'; MailboxId = $id; MailboxError = $null; MailboxWas = ''; Disconnected = $false; ConvertState = $null; MailboxSize = $null
        Memberships = @(); Ownerships = @(); RoleAssignments = @(); EligibleRoles = @(); Licenses = @(); AppAssignments = @()
        LoadErrors = @{}; GroupNames = @{}; RemovedGroups = @{}; HeldGroups = @(); MailboxGone = $false; RuleTold = $false; NameTaken = ''; ForwardSent = $null; Password = $null; ShownName = ''
        CopyPlan = $null; Copy = $null; CopyState = $null        # step 18, see Engine.Copy.ps1
    }
    $ctx.Directory = Invoke-OffGraph -Method GET -Uri ('/users/{0}?$select=id,userPrincipalName,displayName,mail,accountEnabled,officeLocation,mobilePhone,onPremisesSyncEnabled,proxyAddresses,assignedLicenses,licenseAssignmentStates' -f $id)
    if (-not $ctx.Directory -or [string]$ctx.Directory.id -ne $id) { throw 'The directory did not return this person. Search for the person again.' }
    if ($ctx.Directory.userPrincipalName) { $ctx.Upn = [string]$ctx.Directory.userPrincipalName }
    $ctx.IsSelf = Test-OffActSelf $ctx

    $look = Update-OffActMailbox $ctx
    $ctx.MailboxState = $look.State
    $ctx.MailboxError = $look.Error
    $ctx.MailboxWas = "$($ctx.Mailbox.RecipientTypeDetails)"
    $ctx.Disconnected = [bool]$look.Disconnected

    $ctx.Memberships = @(Read-OffActSection $ctx 'Memberships' {
            Read-OffActAll ('/users/{0}/memberOf?$top=999' -f $id) | Where-Object { $_.'@odata.type' -eq '#microsoft.graph.group' } |
                ForEach-Object { ConvertTo-OffActGroup $_ }
        })
    foreach ($g in $ctx.Memberships) { $ctx.GroupNames[$g.id] = $g.displayName }

    $owned = @(Read-OffActSection $ctx 'Ownerships' {
            Read-OffActAll ('/users/{0}/ownedObjects?$top=999' -f $id) | Where-Object { $_.'@odata.type' -eq '#microsoft.graph.group' } |
                ForEach-Object { ConvertTo-OffActGroup $_ } | Where-Object { -not $_.viaExchange }
        })
    # Owners of distribution lists and mail-enabled security groups live in Exchange, not in Graph.
    $ownedLists = @(Read-OffActSection $ctx 'DistributionOwnerships' {
            foreach ($d in @(Read-OffActOwnedLists $ctx)) {
                $g = ConvertTo-OffActGroup ([pscustomobject]@{
                        id = (Get-OffActListId $d); displayName = $d.DisplayName; groupTypes = @(); mail = [string]$d.PrimarySmtpAddress; mailEnabled = $true
                        securityEnabled = ("$($d.RecipientTypeDetails)" -like '*Security*'); onPremisesSyncEnabled = [bool]$d.IsDirSynced
                    })
                $g.ownerCount = @($d.ManagedBy | Where-Object { $_ }).Count
                $g
            }
        })
    $ctx.Ownerships = @($owned) + @($ownedLists)
    foreach ($g in $ctx.Ownerships) { $ctx.GroupNames[$g.id] = $g.displayName }

    $ctx.RoleAssignments = @(Read-OffActSection $ctx 'RoleAssignments' {
            foreach ($r in @(Read-OffActAll ('/roleManagement/directory/roleAssignments?$filter=principalId eq ''{0}''&$expand=roleDefinition' -f $id))) {
                if ($r.principalId -and [string]$r.principalId -ne $id) { continue }
                $name = [string]$r.roleDefinition.displayName
                if (-not $name) { $name = "role $($r.roleDefinitionId)" }
                if ($r.directoryScopeId -and [string]$r.directoryScopeId -ne '/') { $name += ' (limited scope)' }
                [pscustomobject]@{ id = [string]$r.id; roleDefinitionId = [string]$r.roleDefinitionId; directoryScopeId = [string]$r.directoryScopeId; displayName = $name }
            }
        })

    # Roles the person does not hold now but can switch on in Privileged Identity Management.
    $ctx.EligibleRoles = @(Read-OffActSection $ctx 'EligibleRoles' {
            try { $rows = @(Read-OffActAll ('/roleManagement/directory/roleEligibilityScheduleInstances?$filter=principalId eq ''{0}''&$expand=roleDefinition' -f $id)) }
            catch { if (Test-OffActNoPremium $_) { $rows = @() } else { throw } }      # no Entra ID P2 in this tenant: there cannot be any
            foreach ($r in $rows) {
                if ($r.principalId -and [string]$r.principalId -ne $id) { continue }
                $name = [string]$r.roleDefinition.displayName
                if (-not $name) { $name = "role $($r.roleDefinitionId)" }
                if ($r.directoryScopeId -and [string]$r.directoryScopeId -ne '/') { $name += ' (limited scope)' }
                [pscustomobject]@{ id = [string]$r.id; roleDefinitionId = [string]$r.roleDefinitionId; directoryScopeId = [string]$r.directoryScopeId; displayName = $name }
            }
        })

    $ctx.Licenses = @(Read-OffActSection $ctx 'Licenses' {
            $states = @($ctx.Directory.licenseAssignmentStates | Where-Object { $_ })
            foreach ($l in @(Read-OffActAll ('/users/{0}/licenseDetails' -f $id))) {
                $mine = @($states | Where-Object { [string]$_.skuId -eq [string]$l.skuId })
                $groups = @($mine | Where-Object { $_.assignedByGroup } | ForEach-Object {
                        [pscustomobject]@{ id = [string]$_.assignedByGroup; displayName = (Get-OffActGroupName $ctx ([string]$_.assignedByGroup)) }
                    })
                [pscustomobject]@{
                    skuId = [string]$l.skuId; skuPartNumber = [string]$l.skuPartNumber
                    direct = ($mine.Count -eq 0 -or @($mine | Where-Object { -not $_.assignedByGroup }).Count -gt 0)
                    groups = $groups
                    plans = @($l.servicePlans | Where-Object { $_ } | ForEach-Object { [pscustomobject]@{ id = [string]$_.servicePlanId; name = [string]$_.servicePlanName; status = [string]$_.provisioningStatus } })
                }
            }
        })

    $ctx.AppAssignments = @(Read-OffActSection $ctx 'AppAssignments' {
            foreach ($a in @(Read-OffActAll ('/users/{0}/appRoleAssignments?$top=999' -f $id))) {
                $name = [string]$a.resourceDisplayName
                if (-not $name) { $name = "app $($a.resourceId)" }
                $direct = ([string]$a.principalId -eq $id)
                $via = $null
                if (-not $direct) { $via = [string]$a.principalDisplayName }
                [pscustomobject]@{ id = [string]$a.id; displayName = $name; principalId = [string]$a.principalId; direct = $direct; via = $via }
            }
        })

    return $ctx
}

# ------------------------------------------------------------------------------------------------ account (1-4, 14)

function Test-OffActLost { param($ErrorRecord) return [bool](Get-OffBaseErrorInfo $ErrorRecord).Lost }

# When Microsoft 365 did not answer, the change can still have been made. So look before calling it failed.
function Invoke-OffActUserPatch {
    param($Ctx, [hashtable]$Body)
    try { Invoke-OffGraph -Method PATCH -Uri "/users/$($Ctx.User.Id)" -Body $Body | Out-Null }
    catch {
        $failure = $_
        if ($Body.ContainsKey('passwordProfile') -or -not (Test-OffActLost $failure)) { throw $failure }
        try { $now = Invoke-OffGraph -Method GET -Uri "/users/$($Ctx.User.Id)?`$select=id,$(@($Body.Keys) -join ',')" } catch { throw $failure }
        if ([string]$now.id -ne [string]$Ctx.User.Id) { throw $failure }
        foreach ($k in $Body.Keys) { if ("$($now.$k)" -cne "$($Body[$k])") { throw $failure } }
    }
}

function Invoke-OffActBlockSignIn {
    param($Ctx)
    if ($Ctx.Directory.accountEnabled -eq $false) { return (New-OffActResult 'success' 'Sign-in was already blocked.') }
    try { Invoke-OffActUserPatch $Ctx @{ accountEnabled = $false } }
    catch { return (New-OffActResult 'failed' ('Sign-in is NOT blocked. ' + (Get-OffActErrorText $_ $Ctx -Person))) }
    if ($Ctx.Directory.onPremisesSyncEnabled) {
        $rule = Get-OffActDynamicRisk $Ctx
        $Ctx.RuleTold = $true
        return (New-OffActResult 'warning' "Sign-in is blocked in the cloud. This person is synced from on-premises Active Directory: disable the account there too, or the next sync can turn it back on. $rule")
    }
    return (Add-OffActDynamicRisk $Ctx (New-OffActResult 'success' 'Sign-in is blocked.'))
}

function New-OffPassword {
    # 16 characters, crypto RNG, all four classes. Look-alikes (0 O 1 l I) are left out because people type this from a screen.
    $sets = @('ABCDEFGHJKLMNPQRSTUVWXYZ', 'abcdefghijkmnopqrstuvwxyz', '23456789', '!#$%*+-=?@_')
    $rng = New-Object System.Security.Cryptography.RNGCryptoServiceProvider
    try {
        $next = {
            param([int]$Below)
            $b = New-Object byte[] 1
            $limit = 256 - (256 % $Below)                            # rejection sampling: no modulo bias
            do { $rng.GetBytes($b) } while ($b[0] -ge $limit)
            return ($b[0] % $Below)
        }
        $all = $sets -join ''
        $chars = New-Object System.Collections.ArrayList
        foreach ($s in $sets) { [void]$chars.Add($s[(& $next $s.Length)]) }
        while ($chars.Count -lt 16) { [void]$chars.Add($all[(& $next $all.Length)]) }
        for ($i = $chars.Count - 1; $i -gt 0; $i--) {
            $j = & $next ($i + 1)
            $t = $chars[$i]; $chars[$i] = $chars[$j]; $chars[$j] = $t
        }
        return (-join $chars)
    }
    finally { $rng.Dispose() }
}

function Invoke-OffActPassword {
    param($Ctx)
    if (-not $Ctx.Password) { $Ctx.Password = New-OffPassword }      # the same one when the step runs again after a lost connection
    $password = $Ctx.Password
    # A plain string on purpose: Graph would store a SecureString as the text "System.Security.SecureString".
    try { Invoke-OffActUserPatch $Ctx @{ passwordProfile = @{ forceChangePasswordNextSignIn = $true; password = [string]$password } } }
    catch {
        $text = (Get-OffActErrorText $_ $Ctx -Person).Replace($password, '***')
        if ((Test-OffActLost $_) -or (Get-OffBaseErrorInfo $_).Status -ge 500) { return (New-OffActResult 'warning' "It is not certain that the password was reset, because Microsoft 365 gave no clear answer. The new password may or may not be the one that works now. Run this step again to be sure. $text" $password) }
        return (New-OffActResult 'failed' "The password was not reset. $text")
    }
    return (New-OffActResult 'success' 'A new random password was set.' $password)
}

function Invoke-OffActOffice {
    param($Ctx)
    $value = "$($Ctx.Options.OfficeValue)".Trim()
    if (-not $value) { return (New-OffActResult 'skipped' 'No office value is set for this client.') }
    if ("$($Ctx.Directory.officeLocation)" -ceq $value) { return (New-OffActResult 'success' "The office was already '$value'.") }
    try { Invoke-OffActUserPatch $Ctx @{ officeLocation = $value } }
    catch { return (New-OffActResult 'failed' ('The office was not changed. ' + (Get-OffActErrorText $_ $Ctx -Person))) }
    return (Add-OffActDynamicRisk $Ctx (New-OffActResult 'success' "The office is now '$value'."))
}

function Invoke-OffActMobile {
    param($Ctx)
    if ([string]::IsNullOrWhiteSpace([string]$Ctx.Directory.mobilePhone)) { return (New-OffActResult 'nothing' 'There is no mobile number.') }
    try { Invoke-OffActUserPatch $Ctx @{ mobilePhone = $null } }    # JSON null, not the text "null"
    catch { return (New-OffActResult 'failed' ('The mobile number was not removed. ' + (Get-OffActErrorText $_ $Ctx -Person))) }
    return (Add-OffActDynamicRisk $Ctx (New-OffActResult 'success' 'The mobile number was removed.'))
}

function Invoke-OffActSignOut {
    param($Ctx)
    try { $answer = Invoke-OffGraph -Method POST -Uri "/users/$($Ctx.User.Id)/revokeSignInSessions" }
    catch { return (New-OffActResult 'failed' ('The sessions were not ended. ' + (Get-OffActErrorText $_ $Ctx))) }
    if ($answer -and $answer.value -eq $false) { return (New-OffActResult 'failed' 'Microsoft 365 answered that the sessions were not ended. Run this step again.') }
    return (New-OffActResult 'success' 'All sessions were ended. Apps that are open can keep working for up to an hour.')
}

# ------------------------------------------------------------------------------------------------ access (5-7)

# The trailing /$ref matters: DELETE /groups/x/members/y WITHOUT it deletes the person, not the membership.
function Remove-OffActGroupRef {
    param([string]$GroupId, [ValidateSet('members', 'owners')][string]$List, [string]$UserId)
    if ($GroupId -notmatch '^[0-9A-Za-z-]+$' -or $UserId -notmatch '^[0-9A-Za-z-]+$') { throw 'The group or user Id is not valid.' }
    $uri = '/groups/{0}/{1}/{2}/$ref' -f $GroupId, $List, $UserId
    if (-not $uri.EndsWith('/$ref')) { throw 'Refused to send an unsafe delete request.' }
    Invoke-OffGraph -Method DELETE -Uri $uri | Out-Null
}

# Removes one membership. Returns $null when the person is out of the group, otherwise the reason.
function Remove-OffActMember {
    param($Ctx, $Group)
    try {
        if ($Group.viaExchange) {
            Remove-DistributionGroupMember -Identity $Group.id -Member $Ctx.User.Id -BypassSecurityGroupManagerCheck -Confirm:$false -ErrorAction Stop -WarningAction SilentlyContinue | Out-Null
        }
        else { Remove-OffActGroupRef -GroupId $Group.id -List members -UserId $Ctx.User.Id }
    }
    catch {
        $text = Get-OffActErrorText $_
        $gone = $false
        if ($Group.viaExchange) { $gone = ("$($_.Exception.Message) $text" -match "MemberNotFound|isn.t a member of|is not a member of") }
        else { $gone = [bool](Test-OffNotFound $_) }
        if (-not $gone) {
            if ($Group.isAssignableToRole -and $text -match 'denied|insufficient|forbidden|privilege|authoriz|403') {
                $text = "this group can give admin roles, so only a Privileged Role Administrator can change it: $text"
            }
            return $text
        }
    }
    $Ctx.RemovedGroups[$Group.id] = $true
    return $null
}

# Groups whose license keeps the mailbox alive: group Id -> license names. Empty when leaving the groups is safe.
# Safe means: no mailbox, a shared one that nothing turns back, or a direct license that certainly has a mailbox switched on.
# While the mailbox is unknown or disconnected nothing is safe, except a license that certainly has no mailbox in it.
function Get-OffActMailboxLicenseGroups {
    param($Ctx, $Rows)
    $map = @{}
    if (-not (Test-OffActMailboxAtStake $Ctx)) { return $map }
    if ($null -eq $Rows) { $Rows = Get-OffActLicenseRows $Ctx.Directory }
    $Rows = @($Rows | Where-Object { $_ })
    if ($Ctx.MailboxState -eq 'found') { foreach ($row in $Rows) { if (-not $row.assignedByGroup -and (Get-OffActPlan $Ctx $row 'mailbox') -eq 'yes') { return $map } } }
    foreach ($row in $Rows) {
        if (-not $row.assignedByGroup -or (Get-OffActPlanLeft $Ctx $row 'mailbox') -eq 'no') { continue }
        $gid = [string]$row.assignedByGroup
        $map[$gid] = @($map[$gid] | Where-Object { $_ }) + @(Get-OffActSkuName $Ctx $row.skuId)
    }
    return $map
}

# Do the licenses, and the groups that give the OneDrive its license, wait for step 18? Never without that step.
function Test-OffActCopyWaits { param($Ctx) return ($Ctx.Actions -contains 18 -and [bool](Test-OffCopyPending $Ctx)) }

# Groups whose license the OneDrive can depend on: group Id -> license names. Empty when no copy waits, and when a direct license certainly has
# OneDrive in it, because step 13 keeps that one until the copy is complete.
function Get-OffActCopyLicenseGroups {
    param($Ctx)
    $map = @{}
    if (-not (Test-OffActCopyWaits $Ctx)) { return $map }
    $rows = @(Get-OffActLicenseRows $Ctx.Directory)
    foreach ($row in $rows) { if (-not $row.assignedByGroup -and (Get-OffActPlan $Ctx $row 'storage') -eq 'yes') { return $map } }
    foreach ($row in $rows) {
        if (-not $row.assignedByGroup -or (Get-OffActPlanLeft $Ctx $row 'storage') -eq 'no') { continue }
        $gid = [string]$row.assignedByGroup
        $map[$gid] = @($map[$gid] | Where-Object { $_ }) + @(Get-OffActSkuName $Ctx $row.skuId)
    }
    return $map
}

# Why a membership cannot be removed from here and what to do instead, or $null. For a group whose license the mailbox or the OneDrive still
# needs, ask Get-OffActKeepReason or Get-OffActCopyKeepReason first: nobody should be told to leave that one.
function Get-OffActGroupBlock {
    param($Group)
    if ($Group.onPremisesSyncEnabled) { return 'synced from on-premises Active Directory, remove the person there' }
    if ($Group.isDynamic) { return "a rule decides who is in this group, so change the rule or the person's attributes" }
    return $null
}

# Why the person stays in a group that gives the mailbox its license, and what comes next.
function Get-OffActKeepReason {
    param($Ctx, $Group, $Skus)
    $why = "leave the person in it: it gives the mailbox its license $(Format-OffActNames $Skus)"
    if ($Ctx.Disconnected) { return "$why, and the mailbox is disconnected. Wait until it is back, then run this again" }
    if ($Ctx.MailboxState -ne 'found') { return "$why, and Exchange could not say how the mailbox is. Run this again when Exchange answers" }
    if (Test-OffActSyncRisk $Ctx) {
        $why += '. Directory sync can turn a shared mailbox back into a user mailbox, which is deleted after 30 days without a license'
        if ($Ctx.Actions -contains 13) { return "$why. The step 'Remove licenses' says when and how to take the person out" }
        return "$why. $(Get-OffActSyncAdvice $Ctx) Then take the person out"
    }
    # A rule or Active Directory decides about these, so the run cannot finish them.
    $later = $null
    if ($Group.onPremisesSyncEnabled) { $later = 'take the person out in Active Directory' }
    elseif ($Group.isDynamic) { $later = "change the group's rule or the person's attributes" }
    if ($later) { return "$why. When the mailbox is shared, $later" }
    $why += ', and without that the mailbox is deleted after 30 days'
    if ($Ctx.Actions -contains 13) { return "$why. The step 'Remove licenses' takes the person out" }
    if ($Ctx.Actions -contains 12) { return "$why. When the mailbox is shared, run 'Remove from groups' again" }
    return "$why. Convert the mailbox to shared first, then run 'Remove from groups' again"
}

# The same for a group that only the OneDrive depends on, until its copy is complete.
function Get-OffActCopyKeepReason {
    param($Group, $Skus)
    $next = "run 'Remove from groups' again, without 'Copy OneDrive to SharePoint'"
    if ($Group.onPremisesSyncEnabled) { $next = 'take the person out in Active Directory' }
    elseif ($Group.isDynamic) { $next = "change the group's rule or the person's attributes" }
    return "leave the person in it: the OneDrive can depend on its license $(Format-OffActNames $Skus). When the copy is complete, $next"
}

function Invoke-OffActGroups {
    param($Ctx)
    $left = New-Object System.Collections.ArrayList                  # members the run may not or must not remove
    $failed = New-Object System.Collections.ArrayList
    $out = New-Object System.Collections.ArrayList
    $disowned = New-Object System.Collections.ArrayList
    $held = New-Object System.Collections.ArrayList
    $later = New-Object System.Collections.ArrayList                 # license groups that step 13 finishes as soon as the mailbox is shared and the OneDrive is copied
    $asked = New-Object System.Collections.ArrayList                 # lists where Exchange accepted the new owners, still to be checked
    $unsure = New-Object System.Collections.ArrayList

    if ($Ctx.LoadErrors.Memberships) { [void]$failed.Add((New-OffActIssue 'group memberships' "could not be read: $($Ctx.LoadErrors.Memberships)")) }
    $keep = Get-OffActMailboxLicenseGroups $Ctx
    $copy = Get-OffActCopyLicenseGroups $Ctx
    $finishes = ($Ctx.Actions -contains 13 -and $Ctx.MailboxState -ne 'unknown' -and -not (Test-OffActSyncRisk $Ctx))      # step 13 can take the person out
    $Ctx.HeldGroups = @()
    foreach ($g in $Ctx.Memberships) {
        $block = Get-OffActGroupBlock $g
        $box = $keep.ContainsKey($g.id)
        $drive = $copy.ContainsKey($g.id)
        if ($box -or $drive) {
            # Leaving this group takes the license away, and with it the mailbox or the OneDrive. Same rules as action 13, which finishes the ones it can.
            if (-not $block) { $Ctx.HeldGroups = @($Ctx.HeldGroups) + @($g) }
            if (-not $block -and $finishes -and (-not $box -or $Ctx.Actions -contains 12)) {
                if (-not $box) { $why = "the OneDrive can depend on its license $(Format-OffActNames $copy[$g.id])" }
                else { $why = "it gives the mailbox its license $(Format-OffActNames $keep[$g.id])"; if ($drive) { $why += ', and the OneDrive can depend on it too' } }
                [void]$later.Add((New-OffActIssue $g.displayName $why))
                continue
            }
            if (-not $box) { $why = Get-OffActCopyKeepReason $g $copy[$g.id] }
            else { $why = Get-OffActKeepReason $Ctx $g $keep[$g.id]; if ($drive) { $why += '. The OneDrive can depend on it too, so its copy has to be complete first' } }
            [void]$held.Add((New-OffActIssue $g.displayName $why))
            continue
        }
        if ($block) { [void]$left.Add((New-OffActIssue $g.displayName $block)); continue }
        $why = Remove-OffActMember $Ctx $g
        if ($why) { [void]$failed.Add((New-OffActIssue $g.displayName $why)) } else { [void]$out.Add($g.displayName) }
    }

    if ($Ctx.LoadErrors.Ownerships) { [void]$failed.Add((New-OffActIssue 'group ownerships' "could not be read: $($Ctx.LoadErrors.Ownerships)")) }
    if ($Ctx.LoadErrors.DistributionOwnerships) { [void]$failed.Add((New-OffActIssue 'ownership of distribution lists' "could not be read: $($Ctx.LoadErrors.DistributionOwnerships)")) }
    if ($Ctx.NameTaken) { [void]$left.Add((New-OffActIssue 'ownership of distribution lists' "not checked, because $($Ctx.NameTaken) belongs to somebody else in Exchange now. Look in the Exchange admin center")) }
    $sole = 'the only owner, so give the group another owner first'
    foreach ($g in $Ctx.Ownerships) {
        $label = "$($g.displayName) as owner"
        if ($g.onPremisesSyncEnabled) { [void]$left.Add((New-OffActIssue $label 'synced from on-premises Active Directory, change it there')); continue }
        try {
            if ($g.viaExchange) {
                if ($g.ownerCount -le 1) { [void]$left.Add((New-OffActIssue $label $sole)); continue }
                $name = Get-OffActExchangeName $Ctx                   # asked again right before the change
                if (-not $name) { [void]$failed.Add((New-OffActIssue $label 'Exchange does not know this person by their own address any more')); continue }
                Set-DistributionGroup -Identity $g.id -ManagedBy @{ Remove = $name } -BypassSecurityGroupManagerCheck -ErrorAction Stop -WarningAction SilentlyContinue | Out-Null
                [void]$asked.Add($g)
                continue
            }
            else {
                $others = @(Read-OffActAll ('/groups/{0}/owners?$select=id' -f $g.id) | Where-Object { [string]$_.id -ne [string]$Ctx.User.Id })
                if ($others.Count -eq 0) { [void]$left.Add((New-OffActIssue $label $sole)); continue }
                Remove-OffActGroupRef -GroupId $g.id -List owners -UserId $Ctx.User.Id
            }
            [void]$disowned.Add($g.displayName)
        }
        catch {
            $text = Get-OffActErrorText $_
            if ($text -match 'at least one owner|last owner') { [void]$left.Add((New-OffActIssue $label $sole)) }
            elseif (-not $g.viaExchange -and (Test-OffNotFound $_)) { [void]$disowned.Add($g.displayName) }
            else { [void]$failed.Add((New-OffActIssue $label $text)) }
        }
    }
    # Exchange can accept the change and still keep the owner, so ask again which lists this person owns.
    if ($asked.Count) {
        $owns = $null; $why = ''
        foreach ($wait in $global:OffActWaits) {
            if ($wait) { Start-Sleep -Seconds $wait }
            try { $owns = @(Read-OffActOwnedLists $Ctx | ForEach-Object { Get-OffActListId $_ }) } catch { $owns = $null; $why = Get-OffActErrorText $_; continue }
            if (@($asked | Where-Object { $owns -contains $_.id }).Count -eq 0) { break }
        }
        foreach ($g in $asked) {
            if ($null -eq $owns) { [void]$unsure.Add((New-OffActIssue "$($g.displayName) as owner" "Exchange accepted the change, but the owners could not be read back: $why")) }
            elseif ($owns -contains $g.id) { [void]$unsure.Add((New-OffActIssue "$($g.displayName) as owner" 'Exchange accepted the change, but the person is still an owner after 30 seconds. Look again later')) }
            else { [void]$disowned.Add($g.displayName) }
        }
    }

    $done = $out.Count + $disowned.Count
    $say = @()
    if ($out.Count) { $say += "Removed from $(Format-OffActCount $out.Count 'group' 'groups'): $(Format-OffActNames $out)." }
    if ($disowned.Count) { $say += "Removed as owner of $(Format-OffActCount $disowned.Count 'group' 'groups'): $(Format-OffActNames $disowned)." }
    if ($failed.Count) { $say += "Failed: $(Format-OffActIssues $failed)." }
    if ($unsure.Count) { $say += "Not confirmed yet: $(Format-OffActIssues $unsure)." }
    if ($later.Count) {
        $when = @()
        if ($Ctx.MailboxState -eq 'found' -and $Ctx.Actions -contains 12) { $when += 'the mailbox is shared' }
        if (Test-OffActCopyWaits $Ctx) { $when += 'the OneDrive copy is complete' }
        $say += "Left for the step 'Remove licenses', which takes the person out when $($when -join ' and '): $(Format-OffActIssues $later)."
    }
    if ($held.Count) { $say += "Still in $(Format-OffActIssues $held)." }
    if ($left.Count) { $say += "Not removed: $(Format-OffActIssues $left)." }
    $idle = (-not $say)
    if ($idle) { $say += 'This person is in no groups and owns none.' }
    $risk = @(Get-OffActDynamicRisk $Ctx)
    if ($risk.Count) { $Ctx.RuleTold = $true }
    # A shared mailbox can need its license too. Leaving a group may just have taken it.
    $rows = @(Get-OffActLicenseRows $Ctx.Directory)
    $lost = @($rows | Where-Object { (Get-OffActRowStays $Ctx $_) -eq 'no' })        # also when the person left the group before this run
    if (Test-OffActMailboxLicenseLost $Ctx $lost @($rows | Where-Object { $lost -notcontains $_ })) {
        $needs = @(Get-OffActLicenseNeeds $Ctx | ForEach-Object { $_.Text })
        if ($needs.Count) { $risk += "The license of the mailbox goes with the group. $($needs -join ' ') If that matters, give the person a license with Exchange again." }
    }
    # The steps 12 and 13 look at this themselves.
    if ($Ctx.Actions -notcontains 12 -and $Ctx.Actions -notcontains 13) {
        $risk += @(Get-OffActBareRisk $Ctx $rows)
        if ($Ctx.Disconnected) { $risk += $Ctx.MailboxError }
    }
    if ($idle -and -not $risk.Count) { return (New-OffActResult 'nothing' ($say -join ' ')) }
    $say += $risk
    $state = 'warning'
    if (-not $failed.Count -and -not $left.Count -and -not $held.Count -and -not $unsure.Count -and -not $risk.Count) { $state = 'success' }
    elseif (-not $done -and $failed.Count -and -not $unsure.Count) { $state = 'failed' }
    return (New-OffActResult $state ($say -join ' '))
}

function Invoke-OffActRoles {
    param($Ctx)
    # Eligible roles are reported in every outcome: "success" must not hide a role the person can still switch on.
    $eligible = @()
    $pim = 'Entra ID, under Privileged Identity Management'
    $unchecked = 'Eligibility through a group (PIM for Groups) is not checked.'      # reading it needs a permission this app does not ask for
    if ($Ctx.LoadErrors.EligibleRoles) { $eligible += "Could not check for eligible roles ($($Ctx.LoadErrors.EligibleRoles.TrimEnd('.'))). Look in $pim." }
    elseif ($Ctx.EligibleRoles.Count) {
        $eligible += "Can still activate $(Format-OffActCount $Ctx.EligibleRoles.Count 'eligible admin role' 'eligible admin roles'): $((@($Ctx.EligibleRoles | ForEach-Object { $_.displayName })) -join ', '). This step does not remove those. Remove them in $pim."
    }
    if ($Ctx.LoadErrors.RoleAssignments) { return (New-OffActResult 'failed' ((@('The admin roles could not be read, so none were removed.', (Get-OffActSentence $Ctx.LoadErrors.RoleAssignments)) + $eligible + $unchecked) -join ' ')) }
    $done = @(); $failed = @()
    foreach ($r in $Ctx.RoleAssignments) {
        try { Invoke-OffGraph -Method DELETE -Uri "/roleManagement/directory/roleAssignments/$($r.id)" | Out-Null; $done += $r.displayName }
        catch {
            if (Test-OffNotFound $_) { $done += $r.displayName } else { $failed += New-OffActIssue $r.displayName (Get-OffActErrorText $_) }
        }
    }
    # Roles that come through a group stay as long as the membership does.
    $groups = @($Ctx.Memberships | Where-Object { $_.isAssignableToRole -and -not $Ctx.RemovedGroups.ContainsKey($_.id) } | ForEach-Object { $_.displayName })
    $say = @()
    if ($done.Count) { $say += "Removed $(Format-OffActCount $done.Count 'admin role' 'admin roles'): $(Format-OffActNames $done)." }
    if ($failed.Count) { $say += "Failed: $(Format-OffActIssues $failed)." }
    if ($groups.Count) { $say += "Still a member of $($groups -join ', '), which can give admin roles. Remove the person from the group." }
    if ($Ctx.LoadErrors.Memberships) { $say += 'Roles that come through a group could not be checked.' }
    if (-not $done.Count -and -not $failed.Count -and $eligible.Count) { $say += 'No direct role assignments were found.' }
    $say += $eligible
    if (-not $say) { return (New-OffActResult 'nothing' "No direct or eligible role assignments were found. $unchecked") }
    $say += $unchecked
    $state = 'success'
    if ($failed.Count -and -not $done.Count) { $state = 'failed' }
    elseif ($failed.Count -or $groups.Count -or $eligible.Count -or $Ctx.LoadErrors.Memberships) { $state = 'warning' }
    return (New-OffActResult $state ($say -join ' '))
}

function Invoke-OffActApps {
    param($Ctx)
    if ($Ctx.LoadErrors.AppAssignments) { return (New-OffActResult 'failed' ('The app assignments could not be read, so none were removed. ' + (Get-OffActSentence $Ctx.LoadErrors.AppAssignments))) }
    $done = @(); $failed = @()
    foreach ($a in @($Ctx.AppAssignments | Where-Object { $_.direct })) {
        try { Invoke-OffGraph -Method DELETE -Uri "/users/$($Ctx.User.Id)/appRoleAssignments/$($a.id)" | Out-Null; $done += $a.displayName }
        catch {
            if (Test-OffNotFound $_) { $done += $a.displayName } else { $failed += New-OffActIssue $a.displayName (Get-OffActErrorText $_) }
        }
    }
    # Assignments of a group the person is in are the group's, not theirs: they end with the membership.
    $via = @($Ctx.AppAssignments | Where-Object { -not $_.direct } | ForEach-Object { "$($_.displayName) through $($_.via)" })
    $say = @()
    if ($done.Count) { $say += "Removed $(Format-OffActCount $done.Count 'app' 'apps'): $(Format-OffActNames $done)." }
    if ($failed.Count) { $say += "Failed: $(Format-OffActIssues $failed)." }
    if (-not $done.Count -and -not $failed.Count) { $say += 'No apps are assigned directly to this person.' }
    if ($via.Count) { $say += "Assigned through a group, so they end when the person leaves the group: $(Format-OffActNames $via)." }
    $state = 'success'
    if ($failed.Count) { $state = 'warning'; if (-not $done.Count) { $state = 'failed' } }
    elseif (-not $done.Count) { $state = 'nothing' }
    return (New-OffActResult $state ($say -join ' '))
}

# ------------------------------------------------------------------------------------------------ mailbox (8-12)

function Invoke-OffActHide {
    param($Ctx)
    $stop = Get-OffActMailboxStop $Ctx
    if ($stop) { return $stop }
    if ($Ctx.Mailbox.HiddenFromAddressListsEnabled -eq $true) { return (New-OffActResult 'success' 'Already hidden from the address list.') }
    try { Set-Mailbox -Identity $Ctx.MailboxId -HiddenFromAddressListsEnabled $true -ErrorAction Stop -WarningAction SilentlyContinue | Out-Null }
    catch { return (New-OffActResult 'failed' ('Not hidden from the address list. ' + (Get-OffActErrorText $_ $Ctx -Person))) }
    return (New-OffActResult 'success' 'Hidden from the address list.')
}

function Invoke-OffActAliases {
    param($Ctx)
    $stop = Get-OffActMailboxStop $Ctx
    if ($stop) { return $stop }
    $aliases = @(Get-OffActSmtpAddresses $Ctx.Mailbox -AliasesOnly)
    if ($aliases.Count -eq 0) { return (New-OffActResult 'nothing' 'There are no extra email addresses.') }
    $errors = @{}
    try { Set-Mailbox -Identity $Ctx.MailboxId -EmailAddresses @{ Remove = [string[]]$aliases } -ErrorAction Stop -WarningAction SilentlyContinue | Out-Null }
    catch {
        # One bad address makes Exchange refuse the whole list, so try them one at a time.
        if ($aliases.Count -eq 1) { $errors[$aliases[0]] = Get-OffActErrorText $_ $Ctx -Person }
        else {
            foreach ($a in $aliases) {
                try { Set-Mailbox -Identity $Ctx.MailboxId -EmailAddresses @{ Remove = [string[]]@($a) } -ErrorAction Stop -WarningAction SilentlyContinue | Out-Null }
                catch { $errors[$a] = Get-OffActErrorText $_ $Ctx -Person }
            }
        }
    }
    # Exchange can put an address back, so report what is really there. The sign-in name and the onmicrosoft.com address usually stay
    # whatever anybody does. That is not a fault, and not worth waiting for.
    $strip = { param($x) $x -replace '^(?i)smtp:', '' }
    $fixed = @($aliases | Where-Object { $a = & $strip $_; $a -eq $Ctx.Upn -or $a -match '\.onmicrosoft\.[a-z.]+$' })
    $still = @(); $look = $null
    foreach ($wait in $global:OffActWaits) {
        if ($wait) { Start-Sleep -Seconds $wait }
        $look = Update-OffActMailbox $Ctx
        if ($look.State -ne 'found') { continue }
        $now = @(Get-OffActSmtpAddresses $look.Mailbox -AliasesOnly)
        $still = @($aliases | Where-Object { $now -contains $_ })
        if (@($still | Where-Object { -not $errors.ContainsKey($_) -and $fixed -notcontains $_ }).Count -eq 0) { break }
    }
    if ($look.State -ne 'found') {
        if ($errors.Count -eq $aliases.Count) { return (New-OffActResult 'failed' ('No addresses were removed. ' + (Get-OffActSentence (@($errors.Values)[0])))) }
        return (New-OffActResult 'warning' 'Exchange accepted the change, but the addresses could not be read back. Check them in the Exchange admin center.')
    }
    $gone = @($aliases | Where-Object { $still -notcontains $_ } | ForEach-Object { & $strip $_ })
    $kept = @($still | Where-Object { $fixed -contains $_ } | ForEach-Object { & $strip $_ })
    $still = @($still | Where-Object { $fixed -notcontains $_ })
    $say = @()
    if ($gone.Count) { $say += "Removed $(Format-OffActCount $gone.Count 'address' 'addresses'): $(Format-OffActNames $gone)." }
    if ($still.Count) {
        $say += "Still there: $(Format-OffActIssues @($still | ForEach-Object {
                        $why = 'Exchange accepted the change, but still shows it after 30 seconds. Look again later'
                        if ($errors.ContainsKey($_)) { $why = $errors[$_] }
                        New-OffActIssue (& $strip $_) $why
                    }))."
    }
    if ($kept.Count) { $say += "Microsoft 365 keeps $($kept -join ' and '), so mail to that still arrives. This is normal for the sign-in name and the onmicrosoft.com address." }
    $state = 'success'
    if ($still.Count) { $state = 'warning'; if (-not $gone.Count -and @($still | Where-Object { -not $errors.ContainsKey($_) }).Count -eq 0) { $state = 'failed' } }
    elseif (-not $gone.Count) { $state = 'nothing' }
    return (Add-OffActDynamicRisk $Ctx (New-OffActResult $state ($say -join ' ')))
}

function Get-OffActDeviceName {
    param($Device)
    foreach ($p in 'FriendlyName', 'DeviceModel', 'DeviceType', 'DeviceId') { if ("$($Device.$p)".Trim()) { return "$($Device.$p)".Trim() } }
    return 'unnamed device'
}

# Outlook for iOS and Android only ever loses its own data, also when a full wipe is asked for.
function Test-OffActOutlookDevice {
    param($Device)
    if ("$($Device.DeviceType)" -eq 'Outlook' -or @('Outlook', 'REST') -contains "$($Device.ClientType)") { return $true }
    return ("$($Device.DeviceModel) $($Device.FriendlyName)" -match 'Outlook for (iOS|Android)')
}

# A phone's own mail app can only lose the work account alone from Exchange ActiveSync 16.1 on. Older ones only take a full reset.
function Test-OffActOldDevice {
    param($Device)
    if (Test-OffActOutlookDevice $Device) { return $false }
    $version = $null
    if (-not [version]::TryParse("$($Device.ClientVersion)".Trim(), [ref]$version)) { return $false }
    return ($version -lt [version]'16.1')
}

# Can the phone still pick up the wipe? Not when the account is blocked or has a new password by then.
function Test-OffActWipeCut {
    param($Ctx)
    return ($Ctx.Actions -contains 1 -or $Ctx.Actions -contains 2 -or $Ctx.Directory.accountEnabled -eq $false)
}

function Read-OffActDevices {
    param($Ctx)
    foreach ($d in @(Get-MobileDevice -Mailbox $Ctx.MailboxId -ErrorAction Stop -WarningAction SilentlyContinue)) { if ($null -ne $d) { $d } }
}

function Invoke-OffActWipe {
    param($Ctx)
    $stop = Get-OffActMailboxStop $Ctx
    if ($stop) { return $stop }
    try { $devices = @(Read-OffActDevices $Ctx) }
    catch { return (New-OffActResult 'failed' ('The list of devices could not be read, so nothing was wiped. ' + (Get-OffActErrorText $_ $Ctx))) }
    if ($devices.Count -eq 0) { return (New-OffActResult 'nothing' 'No phones or tablets are connected to the mailbox.') }
    $full = ("$($Ctx.Options.MobileWipeMode)" -eq 'full')           # anything else means the safe choice
    $done = @(); $outlook = @(); $failed = @()
    foreach ($d in $devices) {
        $name = Get-OffActDeviceName $d
        try {
            if ($full) { Clear-MobileDevice -Identity ([string]$d.Identity) -Confirm:$false -ErrorAction Stop -WarningAction SilentlyContinue | Out-Null }
            else { Clear-MobileDevice -Identity ([string]$d.Identity) -AccountOnly -Confirm:$false -ErrorAction Stop -WarningAction SilentlyContinue | Out-Null }
            if (Test-OffActOutlookDevice $d) { $outlook += $name } else { $done += $name }
        }
        catch {
            $why = Get-OffActErrorText $_ $Ctx
            if (-not $full -and (Test-OffActOldDevice $d)) { $why = "$(Get-OffActSentence $why) This phone only accepts a full reset. If the company owns it, run this step again with 'Erase the whole device'" }
            $failed += New-OffActIssue $name $why
        }
    }
    $say = @()
    if ($done.Count) {
        $what = 'Asked for the work account to be wiped on'
        if ($full) { $what = 'Asked for a full wipe (factory reset) of' }
        $say += "$what $(Format-OffActCount $done.Count 'device' 'devices'): $(Format-OffActNames $done)."
    }
    if ($outlook.Count) { $say += "Asked for a wipe of Outlook data only on $(Format-OffActCount $outlook.Count 'device' 'devices'): $(Format-OffActNames $outlook)." }
    $asked = $done.Count + $outlook.Count
    $check = 'To check: Exchange admin center > Recipients > Mailboxes > this person > Manage mobile devices.'      # always the last part: the results page gives it a line of its own
    $cut = ($asked -and (Test-OffActWipeCut $Ctx))
    if ($failed.Count) { $say += "Failed: $(Format-OffActIssues $failed)." }
    # The same words for everybody, after what is different for each person: the results page then says them once for all.
    if ($cut) { $say += "Nothing is confirmed as wiped yet. The request may never arrive, because the phone can no longer sign in, so mail can still be on it. Get the phone back, or have the work account removed from it. $check 'Wipe Successful' means it is done, 'Wipe Pending' means it is not confirmed." }
    elseif ($asked) { $say += "It happens when the device next connects. $check" }
    $state = 'success'
    if ($cut) { $state = 'warning' }
    if ($failed.Count) { $state = 'warning'; if (-not $asked) { $state = 'failed' } }
    return (New-OffActResult $state ($say -join ' '))
}

function Get-OffActRuleTargets {
    param($Rule)
    @(@($Rule.ForwardTo) + @($Rule.RedirectTo) + @($Rule.ForwardAsAttachmentTo) | Where-Object { $_ } | ForEach-Object { [string]$_ })
}

# Every rule, hidden ones included, except the ones Exchange itself keeps. A "system" rule that forwards mail is not one of those.
function Read-OffActRules {
    param($Ctx)
    foreach ($r in @(Get-InboxRule -Mailbox $Ctx.MailboxId -IncludeHidden -ErrorAction Stop -WarningAction SilentlyContinue)) {
        if ($null -eq $r) { continue }
        if ("$($r.Name)" -match '^(Junk E-mail Rule$|Microsoft\.Exchange\.OOF\.)' -and @(Get-OffActRuleTargets $r).Count -eq 0) { continue }
        $r
    }
}

function Invoke-OffActRules {
    param($Ctx)
    $stop = Get-OffActMailboxStop $Ctx
    if ($stop) { return $stop }
    try { $rules = @(Read-OffActRules $Ctx) }
    catch { return (New-OffActResult 'failed' ('The inbox rules could not be read, so none were deleted. ' + (Get-OffActErrorText $_ $Ctx))) }
    if ($rules.Count -eq 0) { return (New-OffActResult 'nothing' 'There are no inbox rules.') }
    $key = { param($r) if ("$($r.RuleIdentity)") { "$($r.RuleIdentity)" } else { "$($r.Identity)" } }
    $errors = @{}
    foreach ($r in $rules) {
        try {
            if ("$($r.RuleIdentity)") { Remove-InboxRule -Mailbox $Ctx.MailboxId -Identity "$($r.RuleIdentity)" -Force -Confirm:$false -ErrorAction Stop -WarningAction SilentlyContinue | Out-Null }
            else { Remove-InboxRule -Identity "$($r.Identity)" -Force -Confirm:$false -ErrorAction Stop -WarningAction SilentlyContinue | Out-Null }
        }
        catch { $errors[(& $key $r)] = Get-OffActErrorText $_ $Ctx }
    }
    $left = $null; $readError = $null
    foreach ($wait in $global:OffActWaits) {
        if ($wait) { Start-Sleep -Seconds $wait }
        try { $left = @(Read-OffActRules $Ctx | ForEach-Object { & $key $_ }); $readError = $null } catch { $left = $null; $readError = Get-OffActErrorText $_ $Ctx; continue }
        if (@($rules | ForEach-Object { & $key $_ } | Where-Object { $left -contains $_ -and -not $errors.ContainsKey($_) }).Count -eq 0) { break }
    }
    $done = @(); $failed = @(); $slow = @()
    foreach ($r in $rules) {
        $k = & $key $r
        $name = "$($r.Name)".Trim()
        if (-not $name) { $name = '(rule without a name)' }
        $targets = @(Get-OffActRuleTargets $r)
        if ($targets.Count) { $name += " [sent mail to $(Format-OffActNames $targets 3)]" }
        if ($null -ne $left) { $bad = $left -contains $k } else { $bad = $errors.ContainsKey($k) }
        if (-not $bad) { $done += $name; continue }
        if ($errors.ContainsKey($k)) { $failed += New-OffActIssue $name $errors[$k] }
        else { $slow += New-OffActIssue $name 'Exchange accepted this, but still lists the rule after 30 seconds. Look again later' }
    }
    $say = @()
    if ($done.Count) { $say += "Deleted $(Format-OffActCount $done.Count 'inbox rule' 'inbox rules'): $(Format-OffActNames $done)." }
    if ($failed.Count) { $say += "Failed: $(Format-OffActIssues $failed)." }
    if ($slow.Count) { $say += "Not confirmed yet: $(Format-OffActIssues $slow)." }
    if ($readError) { $say += "The rules could not be read back to check. $(Get-OffActSentence $readError)" }
    $state = 'success'
    if ($failed.Count -and -not $done.Count -and -not $slow.Count) { $state = 'failed' }
    elseif ($failed.Count -or $slow.Count -or $readError) { $state = 'warning' }
    return (New-OffActResult $state ($say -join ' '))
}

function Invoke-OffActShare {
    param($Ctx)
    $stop = Get-OffActMailboxStop $Ctx
    if ($stop) {
        if ($Ctx.MailboxState -ne 'none') { $Ctx.ConvertState = 'failed' }
        if ($Ctx.Actions -notcontains 13) { $stop.Message = "$($stop.Message) $(Get-OffActBareRisk $Ctx (Get-OffActLicenseRows $Ctx.Directory))".Trim() }
        return $stop
    }
    $risk = $null
    if (Test-OffActSyncRisk $Ctx) { $risk = "This person is synced from on-premises Active Directory, and directory sync can turn it back into a user mailbox. $(Get-OffActSyncAdvice $Ctx)" }
    if ("$($Ctx.Mailbox.RecipientTypeDetails)" -eq 'SharedMailbox') {
        $Ctx.ConvertState = 'verified'
        if ($risk) { return (New-OffActResult 'warning' "This was already a shared mailbox in the cloud. $risk") }
        return (New-OffActResult 'success' 'This was already a shared mailbox.')
    }
    $Ctx.ConvertState = 'failed'                                      # until proven otherwise: action 13 depends on it
    try { Set-Mailbox -Identity $Ctx.MailboxId -Type Shared -ErrorAction Stop -WarningAction SilentlyContinue | Out-Null }
    catch {
        $text = 'The mailbox was not converted. ' + (Get-OffActSentence (Get-OffActErrorText $_ $Ctx))
        if ($Ctx.Actions -notcontains 13) { $text += " $(Get-OffActBareRisk $Ctx (Get-OffActLicenseRows $Ctx.Directory))" }
        return (New-OffActResult 'failed' $text)
    }
    $look = $null
    foreach ($wait in 0, 2, 3, 5, 5, 5, 5, 5, 10, 10, 10) {           # about 60 seconds
        if ($wait) { Start-Sleep -Seconds $wait }
        $look = Update-OffActMailbox $Ctx
        if ($look.State -eq 'found' -and "$($look.Mailbox.RecipientTypeDetails)" -eq 'SharedMailbox') {
            $Ctx.ConvertState = 'verified'
            if ($risk) { return (New-OffActResult 'warning' "Converted to a shared mailbox in the cloud, and Exchange confirms it. $risk") }
            return (New-OffActResult 'success' 'Converted to a shared mailbox, and Exchange confirms it.')
        }
    }
    $seen = "Exchange still reports it as $($Ctx.Mailbox.RecipientTypeDetails)."
    if ($look.State -ne 'found') { $seen = "The mailbox could not be read back. $(Get-OffActSentence $look.Error)" }
    return (New-OffActResult 'warning' "Exchange accepted the change but did not confirm it within a minute. $seen Check the mailbox before you remove licenses.")
}

# ------------------------------------------------------------------------------------------------ handover (15, 16)

# Code: ok | missing | invalid | self | error. Outside = not in this tenant. Known = Exchange knows the address.
function Test-OffActForwardTarget {
    param($Ctx)
    $target = "$($Ctx.Options.ForwardTo)".Trim()
    $r = @{ Code = 'ok'; Target = $target; Message = ''; Outside = $false; Known = $false }
    if (-not $target) { $r.Code = 'missing'; $r.Message = 'No forwarding address is set.'; return $r }
    if ($target -notmatch '^[^@\s<>()\[\]",;:\\]+@[A-Za-z0-9-]+(\.[A-Za-z0-9-]+)+$') { $r.Code = 'invalid'; $r.Message = "The forwarding address '$target' is not a valid email address."; return $r }
    $own = @($Ctx.Upn, $Ctx.User.Upn, $Ctx.Directory.mail, "$($Ctx.Mailbox.PrimarySmtpAddress)") + @(Get-OffActSmtpAddresses $Ctx.Mailbox) +
        @($Ctx.Directory.proxyAddresses | Where-Object { "$_" -like 'smtp:*' } | ForEach-Object { "$_".Substring(5) })
    if ($own -contains $target) { $r.Code = 'self'; $r.Message = "The forwarding address $target belongs to this person."; return $r }
    $domains = @()
    if ($global:Off -and $global:Off.Tenant) { $domains = @($global:Off.Tenant.VerifiedDomains | Where-Object { $_ }) }
    $r.Outside = ($domains.Count -gt 0 -and $domains -notcontains $target.Split('@')[1])
    try {
        try { $hits = @(Get-Recipient -Identity $target -ErrorAction Stop -WarningAction SilentlyContinue) }
        catch {
            if (-not (Test-OffActExchangeNotFound $_)) { throw }
            $hits = @(Get-Recipient -Identity $target -RecipientTypeDetails GroupMailbox -ErrorAction Stop -WarningAction SilentlyContinue)      # Microsoft 365 groups can need this
        }
        foreach ($hit in $hits) {
            if ($null -eq $hit) { continue }
            $r.Known = $true
            if ("$($hit.ExternalDirectoryObjectId)" -eq [string]$Ctx.User.Id) { $r.Code = 'self'; $r.Message = "The forwarding address $target belongs to this person." }
        }
    }
    catch {
        if (-not (Test-OffActExchangeNotFound $_)) { $r.Code = 'error'; $r.Message = "The forwarding address $target could not be checked. $(Get-OffActSentence (Get-OffActErrorText $_))" }
    }
    return $r
}

function Get-OffActForwarding {
    param($Mailbox)
    $to = @()
    if ("$($Mailbox.ForwardingAddress)") { $to += "$($Mailbox.ForwardingAddress)" }
    if ("$($Mailbox.ForwardingSmtpAddress)") { $to += ("$($Mailbox.ForwardingSmtpAddress)" -replace '^(?i)smtp:', '') }
    return ($to -join ' and ')
}

function Test-OffActKeepsCopy { param($Mailbox) return ("$($Mailbox.DeliverToMailboxAndForward)" -eq 'True') }

# The option from the wizard. Not set means the careful choice.
function Get-OffActKeepOption {
    param($Options)
    if ($null -eq $Options.KeepCopyWhenForwarding) { return $true }
    return [bool]$Options.KeepCopyWhenForwarding
}

function Test-OffActForwardSet {
    param($Mailbox, [string]$Target, [bool]$KeepCopy)
    $to = "$($Mailbox.ForwardingSmtpAddress)" -replace '^(?i)smtp:', ''
    return ($to -eq $Target -and -not "$($Mailbox.ForwardingAddress)" -and (Test-OffActKeepsCopy $Mailbox) -eq $KeepCopy)
}

function Invoke-OffActForward {
    param($Ctx)
    $stop = Get-OffActMailboxStop $Ctx
    if ($stop) { return $stop }
    $look = Update-OffActMailbox $Ctx                                # aliases may just have changed
    if ($look.State -ne 'found') { return (New-OffActResult 'failed' ('Forwarding was not set: the mailbox could not be read. ' + (Get-OffActSentence $look.Error))) }
    $check = Test-OffActForwardTarget $Ctx
    if ($check.Code -ne 'ok') { return (New-OffActResult 'failed' "$($check.Message) Forwarding was not set.") }
    $target = $check.Target
    $keep = Get-OffActKeepOption $Ctx.Options
    $copy = 'A copy stays in the mailbox.'
    if (-not $keep) { $copy = 'No copy is kept in the mailbox.' }
    $before = Get-OffActForwarding $Ctx.Mailbox
    $say = "New mail goes to $target. $copy"

    if (Test-OffActForwardSet $Ctx.Mailbox $target $keep) { $say = "Already set. $say" }
    else {
        # Always the SMTP address. An old -ForwardingAddress would take priority, so clear it, but only when there is one.
        $set = @{ Identity = $Ctx.MailboxId; ForwardingSmtpAddress = "smtp:$target"; DeliverToMailboxAndForward = $keep; ErrorAction = 'Stop'; WarningAction = 'SilentlyContinue' }
        if ("$($Ctx.Mailbox.ForwardingAddress)") { $set.ForwardingAddress = $null }
        try { Set-Mailbox @set | Out-Null }
        catch { return (New-OffActResult 'failed' ('Forwarding was not set. ' + (Get-OffActErrorText $_ $Ctx))) }
        $Ctx.ForwardSent = @{ To = $target; Keep = $keep }           # for the automatic reply, in case Exchange shows it late
        foreach ($wait in $global:OffActWaits) {
            if ($wait) { Start-Sleep -Seconds $wait }
            $look = Update-OffActMailbox $Ctx
            if ($look.State -eq 'found' -and (Test-OffActForwardSet $look.Mailbox $target $keep)) { break }
        }
        if ($look.State -ne 'found') { return (New-OffActResult 'warning' "Exchange accepted forwarding to $target, but it could not be read back to check. $(Get-OffActSentence $look.Error)") }
        if (-not (Test-OffActForwardSet $look.Mailbox $target $keep)) {
            $now = Get-OffActForwarding $look.Mailbox
            if (-not $now) { $now = 'nobody' }
            return (New-OffActResult 'warning' "Exchange accepted forwarding to $target, but does not show it after 30 seconds: the mailbox forwards to $now, keep a copy is $($look.Mailbox.DeliverToMailboxAndForward). Look again later, and set it in the Exchange admin center if it is still like that.")
        }
        if ($before -and $before -ne $target) { $say += " It went to $before before." }
    }
    if ($check.Outside) { return (New-OffActResult 'warning' "$say This address is outside the tenant. Microsoft 365 blocks automatic forwarding to outside by default, so check that the outbound spam policy allows it, and send a test email.") }
    if (-not $check.Known) { return (New-OffActResult 'warning' "$say Exchange does not know this address, so mail may bounce. Check the spelling.") }
    return (New-OffActResult 'success' $say)
}

# Plain text template to HTML that reads like the preview in the app: every character that starts a new line there becomes <br>, and extra
# blanks and tabs survive as &nbsp;. {ForwardTo} becomes a mailto link and a blank next to it &nbsp;, so Exchange cannot glue the words together.
# Everything else is sent as before: a text with single blanks and normal line ends has to stay what script v3 sent.
function ConvertTo-OffAutoReplyHtml {
    param([string]$Template, [string]$ForwardTo, [string]$Company, [string]$Name)
    $ends = '\n\x0B\f\r\x85\u2028\u2029'
    $address = [Net.WebUtility]::HtmlEncode($ForwardTo.Trim())
    $parts = [regex]::Split($Template.TrimEnd([char[]](10, 11, 12, 13, 0x85, 0x2028, 0x2029)), '(?i)\{ForwardTo\}')
    $html = New-Object System.Text.StringBuilder
    for ($i = 0; $i -lt $parts.Count; $i++) {
        if ($i) { [void]$html.Append("<a href=`"mailto:$address`">$address</a>") }
        # One pass: a name that contains braces is never expanded again.
        $text = [regex]::Replace($parts[$i], '(?i)\{(Company|Name)\}', { param($m) if ($m.Groups[1].Value -eq 'Name') { $Name } else { $Company } })
        $pos = 0
        foreach ($m in [regex]::Matches($text, "\r\n|[$ends]|[ \t]{2,}|\t|\A | \z")) {
            [void]$html.Append([Net.WebUtility]::HtmlEncode($text.Substring($pos, $m.Index - $pos)))
            $pos = $m.Index + $m.Length
            if ($m.Value -match "^[$ends]") { [void]$html.Append('<br>'); continue }
            $size = $m.Value.Replace("`t", '    ').Length
            $afterLink = $i -gt 0 -and $m.Index -eq 0
            $beforeLink = $i -lt $parts.Count - 1 -and $pos -eq $text.Length
            $first = $m.Index -eq 0 -or $text[$m.Index - 1] -match "[$ends]"
            # One of the blanks stays an ordinary one, so the line can still wrap there: the last one, or else one away from the link and from the start of the line.
            $plain = if (-not $beforeLink -and ($size -gt 1 -or -not $afterLink)) { $size - 1 } elseif ($size -gt 1 -and -not $first) { 0 } elseif ($size -gt 2) { 1 } else { -1 }
            [void]$html.Append($(if ($plain -lt 0) { '&nbsp;' * $size } else { ('&nbsp;' * $plain) + ' ' + ('&nbsp;' * ($size - 1 - $plain)) }))
        }
        [void]$html.Append([Net.WebUtility]::HtmlEncode($text.Substring($pos)))
    }
    return "<html><body>$html</body></html>"
}

# What is wrong with the automatic reply text, or $null.
function Get-OffActReplyProblem {
    param($Options)
    if ([string]::IsNullOrWhiteSpace("$($Options.AutoReplyMessage)")) { return 'No automatic reply text is set.' }
    if ("$($Options.AutoReplyMessage)" -match '\{ForwardTo\}' -and [string]::IsNullOrWhiteSpace("$($Options.ForwardTo)")) { return 'The automatic reply mentions the forwarding address, but none is set.' }
    return $null
}

function Invoke-OffActAutoReply {
    param($Ctx)
    $stop = Get-OffActMailboxStop $Ctx
    if ($stop) { return $stop }
    $problem = Get-OffActReplyProblem $Ctx.Options
    if ($problem) { return (New-OffActResult 'failed' "$problem The automatic reply was not set.") }
    $name = [string]$Ctx.User.DisplayName
    if (-not $name) { $name = [string]$Ctx.User.Upn }                       # the same as the preview
    $renamed = ''
    if ($Ctx.ShownName -and $name -cne $Ctx.ShownName -and "$($Ctx.Options.AutoReplyMessage)" -match '\{Name\}') { $renamed = " The name changed since Review: the reply says `"$name`", not `"$($Ctx.ShownName)`"." }
    $html = ConvertTo-OffAutoReplyHtml -Template $Ctx.Options.AutoReplyMessage -ForwardTo $Ctx.Options.ForwardTo -Company $Ctx.Options.CompanyName -Name $name
    try { Set-MailboxAutoReplyConfiguration -Identity $Ctx.MailboxId -AutoReplyState Enabled -ExternalAudience All -InternalMessage $html -ExternalMessage $html -ErrorAction Stop -WarningAction SilentlyContinue | Out-Null }
    catch { return (New-OffActResult 'failed' ('The automatic reply was not set. ' + (Get-OffActErrorText $_ $Ctx))) }
    # Exchange sends no automatic replies from a mailbox that forwards everything away. 'Forward email' ran just before this step, so look again.
    $look = Update-OffActMailbox $Ctx
    if ($look.State -ne 'found') { return (New-OffActResult 'warning' "The automatic reply is set, but the forwarding of the mailbox could not be checked. Exchange sends no automatic replies when mail is forwarded without keeping a copy. $(Get-OffActSentence $look.Error)$renamed") }
    $to = Get-OffActForwarding $look.Mailbox
    $keeps = Test-OffActKeepsCopy $look.Mailbox
    if ($Ctx.ForwardSent) { $to = $Ctx.ForwardSent.To; $keeps = $Ctx.ForwardSent.Keep }      # set a moment ago in this run, Exchange may still show the old value
    $say = 'The automatic reply is on for people inside and outside the company.'
    if (-not $to) { return (New-OffActResult 'success' "$say$renamed") }
    if (-not $keeps) { return (New-OffActResult 'warning' "The automatic reply is set, but Exchange will not send it: the mailbox forwards to $to without keeping a copy. Keep a copy in the old mailbox and run 'Forward email' again.$renamed") }
    return (New-OffActResult 'success' "$say The mailbox also forwards, so send a test email from outside to check that the reply arrives.$renamed")
}

# ------------------------------------------------------------------------------------------------ licenses (13)

# Two sentences for a synced person: why the licenses stay, and how to finish by hand. Fits direct and group licenses.
function Get-OffActSyncReason {
    param($Ctx)
    $how = @()
    $why = 'This person is synced from on-premises: in a company with Exchange hybrid, the sync can turn a shared mailbox back into a user mailbox, which is deleted after 30 days without a license.'
    $fix = "run Set-RemoteMailbox -Identity $($Ctx.Upn) -Type Shared on-premises."
    $rows = @(Get-OffActLicenseRows $Ctx.Directory | Where-Object { -not $_.assignedByGroup -or -not $Ctx.RemovedGroups.ContainsKey([string]$_.assignedByGroup) })
    if ($rows.Count -eq 0) { return "$why With hybrid, $fix" }
    if (@($rows | Where-Object { -not $_.assignedByGroup }).Count) { $how += 'remove the licenses in the Microsoft 365 admin center' }
    foreach ($gid in @($rows | Where-Object { $_.assignedByGroup } | ForEach-Object { [string]$_.assignedByGroup } | Select-Object -Unique)) {
        $name = Get-OffActGroupName $Ctx $gid
        $group = @($Ctx.Memberships | Where-Object { $_.id -eq $gid })[0]
        if ($group.isDynamic) { $how += "change the rule of $name or the person's attributes" }
        elseif ($group.onPremisesSyncEnabled) { $how += "take the person out of $name in Active Directory" }
        else { $how += "take the person out of $name" }
    }
    $convert = ''
    if ("$($Ctx.Mailbox.RecipientTypeDetails)" -ne 'SharedMailbox') { $convert = 'convert the mailbox to shared, then ' }
    return "$why Without hybrid, $convert$($how -join ' and '); with hybrid, first $fix"
}

# $null when no OneDrive copy holds the licenses, otherwise the reason. Counts for everybody, also without a mailbox.
function Get-OffActCopyGate {
    param($Ctx)
    if (-not (Test-OffActCopyWaits $Ctx)) { return $null }
    $reason = [string](Get-OffCopyLicenseReason $Ctx)
    if (-not $reason) { $reason = 'The OneDrive copy is not complete yet, and the licenses wait for it.' }
    return (Get-OffActSentence $reason)
}

# What is wrong with the mailbox, for when the copy is a reason too. Without the usual advice: following it would take the licenses before the copy is complete.
function Get-OffActMailboxAlso {
    param($Ctx)
    if ($Ctx.Disconnected -or $Ctx.MailboxGone) { return 'The mailbox is disconnected too, and it needs a license to come back.' }
    if ($Ctx.MailboxState -ne 'found') { return 'Exchange could not say whether this person has a mailbox either.' }
    if (Test-OffActSyncRisk $Ctx) { return 'The mailbox needs them too, because this person is synced from on-premises. When the copy is complete, this step says what to do about that.' }
    return 'The mailbox is not confirmed as shared either, and without a license a user mailbox is deleted after 30 days.'
}

# $null when the mailbox allows removing licenses, otherwise the reason to leave them. Without a license Exchange deletes a user mailbox after 30 days.
function Get-OffActLicenseGate {
    param($Ctx)
    $risk = 'Without a license a user mailbox is deleted after 30 days.'
    $again = "Run 'Convert to shared mailbox' and 'Remove licenses' again, both in one run."      # 13 alone would remove them without looking at 12
    if ($Ctx.MailboxState -eq 'none') { return $null }
    if ($Ctx.Disconnected) { return "$($Ctx.MailboxError) If nobody needs the mail, take the licenses away by hand." }
    if ($Ctx.MailboxState -ne 'found') { return "Exchange could not say whether this person has a mailbox. $(Get-OffActSentence $Ctx.MailboxError) $risk" }
    if (Test-OffActSyncRisk $Ctx) { return (Get-OffActSyncReason $Ctx) }
    $chosen = $Ctx.Actions -contains 12
    if ($chosen -and $Ctx.ConvertState -eq 'failed') { return "The mailbox is not confirmed as shared. $risk $again" }
    foreach ($wait in $global:OffActWaits) {                          # look again right before the point of no return
        if ($wait) { Start-Sleep -Seconds $wait }
        $look = Update-OffActMailbox $Ctx
        # Step 12 has seen it as shared. Another server of Exchange can still show the old value.
        if (-not $chosen -or $look.State -ne 'found' -or "$($look.Mailbox.RecipientTypeDetails)" -eq 'SharedMailbox') { break }
    }
    if ($look.Disconnected) { $Ctx.MailboxGone = $true; return $look.Error }
    if ($look.State -eq 'none') { $Ctx.MailboxGone = $true; return "Exchange no longer finds the mailbox. $risk" }
    if ($look.State -ne 'found') { return "The mailbox could not be checked just before removing them. $(Get-OffActSentence $look.Error) $risk" }
    if ($chosen -and "$($look.Mailbox.RecipientTypeDetails)" -ne 'SharedMailbox') { return "The mailbox is still $($look.Mailbox.RecipientTypeDetails), not shared. $risk $again" }
    # Nobody was warned about this one: it was safe when the run began, and somebody or the directory sync has turned it back since.
    if ("$($look.Mailbox.RecipientTypeDetails)" -eq 'UserMailbox' -and $Ctx.MailboxWas -and $Ctx.MailboxWas -ne 'UserMailbox') { return "The mailbox was $($Ctx.MailboxWas) when the run began and is UserMailbox now. $risk $again" }
    return $null
}

function Read-OffActLicensesNow {
    param($Ctx)
    $now = Invoke-OffGraph -Method GET -Uri ('/users/{0}?$select=id,assignedLicenses,licenseAssignmentStates' -f $Ctx.User.Id)
    if ([string]$now.id -ne [string]$Ctx.User.Id) { throw 'The directory gave an empty answer.' }      # not the same as "no licenses"
    Get-OffActLicenseRows $now
}

# The result when this step leaves the licenses alone. What the person still has is read back, never assumed: leaving a group in step 5,
# or a group rule, can have taken a license already. $Reason is about the mailbox, $Copy about the OneDrive copy; at least one of them is given.
function Get-OffActLicensesLeft {
    param($Ctx, [string]$Reason, [string]$Copy)
    $mailboxReason = $Reason
    if ($Copy -and $Reason) { $Reason = "$Copy $(Get-OffActMailboxAlso $Ctx)" } elseif ($Copy) { $Reason = $Copy }
    $atStake = Test-OffActMailboxAtStake $Ctx
    try { $rows = @(Read-OffActLicensesNow $Ctx) }
    catch {
        $stillIn = Get-OffActStillIn $Ctx
        $state = 'skipped'
        if ($stillIn) { $state = 'warning'; $Reason = "$stillIn $Reason" }
        return (New-OffActResult $state "This step removed no licenses. What the person has now could not be read back: $(Get-OffActSentence (Get-OffActErrorText $_ $Ctx)) $Reason")
    }
    $before = @(Get-OffActLicenseRows $Ctx.Directory)
    $named = @($rows | Where-Object { $_.assignedByGroup } | ForEach-Object { [string]$_.assignedByGroup })
    $stillIn = Get-OffActStillIn $Ctx $named                          # the message names the group of every license it lists
    if ($stillIn) { $Reason = "$stillIn $Reason" }
    if ($rows.Count -eq 0 -and $before.Count -eq 0) {
        $state = 'nothing'
        if ($atStake) { $state = 'warning' }                          # the mailbox is on its way out: never let that pass quietly
        if ($Copy) { $Reason = $mailboxReason; if (-not $Reason) { $Reason = "$(Get-OffActBareRisk $Ctx $rows)" } }      # no license waits for the copy
        return (New-OffActResult $state "This person has no licenses. $Reason")
    }

    $stay = @($rows | Where-Object { (Get-OffActRowStays $Ctx $_) -ne 'no' })
    $ending = @($rows | Where-Object { $stay -notcontains $_ })
    $name = {
        param($Row)
        $text = Get-OffActSkuName $Ctx $Row.skuId
        if ($Row.assignedByGroup) { $text += " from the group $(Get-OffActGroupName $Ctx ([string]$Row.assignedByGroup))" }
        $text
    }
    $say = @()
    if ($stay.Count) { $say += "Licenses were kept: $(Format-OffActNames @($stay | ForEach-Object { & $name $_ }))." }
    else { $say += 'This step removed no licenses, but none stay.' }
    if ($ending.Count) { $say += "Ending soon because the person left the group: $(Format-OffActNames @($ending | ForEach-Object { & $name $_ }))." }
    $gone = @($before | Where-Object { $was = $_; @($rows | Where-Object { $_.skuId -eq $was.skuId }).Count -eq 0 } | ForEach-Object { Get-OffActSkuName $Ctx $_.skuId } | Select-Object -Unique)
    if ($gone.Count) { $say += "Gone since the run started: $(Format-OffActNames $gone)." }

    $state = 'skipped'
    if (@($Ctx.HeldGroups).Count -and $Ctx.ConvertState -eq 'verified' -and -not $Copy -and -not (Test-OffActSyncRisk $Ctx)) { $state = 'warning' }      # step 5 counted on this step
    if ($Copy -and @($before | Where-Object { (Get-OffActPlan $Ctx $_ 'storage') -ne 'no' }).Count -and -not @($stay | Where-Object { (Get-OffActPlan $Ctx $_ 'storage') -ne 'no' }).Count) {
        $state = 'warning'
        $say += 'No license for the OneDrive is left. It becomes read-only after 60 days and is archived after 93, so finish the copy before then.'
    }
    $cover = Get-OffActMailboxCover $Ctx $stay
    $rule = @(Get-OffActDynamicSupply $Ctx $stay)
    if ($rule.Count) { $say += "The mailbox license comes from the dynamic group $($rule -join ', '), whose rule can still drop the person now that the account has changed." }
    if ($atStake -and $cover -eq 'no') {
        return (New-OffActResult 'warning' "$($say -join ' ') No license for the mailbox is left, so give the person one again now and wait until the mailbox is back before you run anything else. $Reason")
    }
    if ($atStake -and $cover -eq 'maybe') {
        return (New-OffActResult 'warning' "$($say -join ' ') It is not certain that one of them is for the mailbox, so check the licenses in the Microsoft 365 admin center. $Reason")
    }
    return (New-OffActResult $state "$($say -join ' ') $Reason")
}

# Step 5 left these groups to step 13 and called that done, so whenever step 13 does not finish them, it says so. Empty when there are none.
function Get-OffActStillIn {
    param($Ctx, $Named = @())
    $left = @($Ctx.HeldGroups | Where-Object { $_ -and $Named -notcontains $_.id } | ForEach-Object { $_.displayName })
    if ($left.Count -eq 0) { return '' }
    return "The person is still in $(Format-OffActNames $left)."
}

# Takes licenses away. Throws when that did not work. After a call without an answer it looks whether they are gone.
function Remove-OffActLicense {
    param($Ctx, [string[]]$SkuIds)
    try { Invoke-OffGraph -Method POST -Uri "/users/$($Ctx.User.Id)/assignLicense" -Body @{ addLicenses = @(); removeLicenses = @($SkuIds) } | Out-Null }
    catch {
        $failure = $_
        if (-not (Test-OffActLost $failure)) { throw $failure }
        try { $now = @(Read-OffActLicensesNow $Ctx) } catch { throw $failure }
        if (@($now | Where-Object { -not $_.assignedByGroup -and $SkuIds -contains [string]$_.skuId }).Count) { throw $failure }
    }
}

function Invoke-OffActLicenses {
    param($Ctx)
    $copy = Get-OffActCopyGate $Ctx
    $reason = Get-OffActLicenseGate $Ctx
    if ($copy -or $reason) { return (Get-OffActLicensesLeft $Ctx $reason $copy) }
    $why = $Ctx.LoadErrors.Licenses
    $states = @()
    if (-not $why) { try { $states = @(Read-OffActLicensesNow $Ctx) } catch { $why = Get-OffActErrorText $_ $Ctx } }
    if ($why) { return (New-OffActResult 'failed' ((@('The licenses could not be read, so none were removed.', (Get-OffActSentence $why), (Get-OffActStillIn $Ctx)) + @(Get-OffActBareRisk $Ctx (Get-OffActLicenseRows $Ctx.Directory)) | Where-Object { $_ }) -join ' ')) }
    $direct = @($states | Where-Object { -not $_.assignedByGroup } | ForEach-Object { [string]$_.skuId } | Select-Object -Unique)
    $viaGroup = @($states | Where-Object { $_.assignedByGroup })

    $done = @(); $errors = @{}
    if ($direct.Count) {
        try {
            Remove-OffActLicense $Ctx $direct
            $done = @($direct)
        }
        catch {
            $errors[$direct[0]] = Get-OffActErrorText $_ $Ctx
            if ($direct.Count -gt 1) {
                # One license that cannot go blocks all of them. Do them one by one; a second pass covers add-ons that depend on each other.
                $todo = @($direct); $errors = @{}
                foreach ($pass in 1, 2) {
                    $again = @()
                    foreach ($sku in $todo) {
                        try { Remove-OffActLicense $Ctx $sku; $done += $sku; $errors.Remove($sku) }
                        catch {
                            $text = Get-OffActErrorText $_ $Ctx
                            if ($text -match 'does not have a corresponding license') { $done += $sku; $errors.Remove($sku) }
                            else { $errors[$sku] = $text; $again += $sku }
                        }
                    }
                    if ($again.Count -eq 0 -or $again.Count -eq $todo.Count) { break }
                    $todo = $again
                }
            }
        }
    }

    # Groups that action 5 left alone because their license kept the mailbox or the OneDrive alive. That is safe to finish now.
    $left = @(); $groupsOut = @(); $failed = @()
    foreach ($g in @($Ctx.HeldGroups)) {
        $why = Remove-OffActMember $Ctx $g
        if ($why) { $failed += New-OffActIssue "membership of $($g.displayName)" $why } else { $groupsOut += $g.displayName }
    }
    $Ctx.HeldGroups = @($Ctx.HeldGroups | Where-Object { -not $Ctx.RemovedGroups.ContainsKey($_.id) })
    $pending = @(); $freed = @()
    $lost = @($states | Where-Object { (-not $_.assignedByGroup -and $done -contains [string]$_.skuId) -or ($_.assignedByGroup -and (Get-OffActRowStays $Ctx $_) -eq 'no') })
    $kept = @($states | Where-Object { $lost -notcontains $_ })
    $needed = Get-OffActMailboxLicenseGroups $Ctx $kept               # with the direct licenses gone, a group can be all the mailbox has
    foreach ($s in $viaGroup) {
        $gid = [string]$s.assignedByGroup
        $sku = Get-OffActSkuName $Ctx $s.skuId
        $group = Get-OffActGroupName $Ctx $gid
        if ($lost -contains $s) {
            $pending += "$sku (from $group)"
            if ($Ctx.RemovedGroups.ContainsKey($gid)) { $freed += Get-OffActSkuName $Ctx $s.skuId -PartNumber }      # not the work of this run otherwise
            continue
        }
        $why = $null
        $member = @($Ctx.Memberships | Where-Object { $_.id -eq $gid })[0]
        if ($member) { $why = Get-OffActGroupBlock $member }
        if ($needed.ContainsKey($gid) -and (Get-OffActPlan $Ctx $s 'mailbox') -ne 'no') { $why = 'leave the person in this group: it gives the mailbox its license, and without that the mailbox is deleted after 30 days. Convert the mailbox to shared first' }
        elseif (-not $why) { $why = 'take the person out of the group to free it' }
        $left += New-OffActIssue "$sku from the group $group" $why
    }
    foreach ($sku in @($errors.Keys)) { $failed += New-OffActIssue (Get-OffActSkuName $Ctx $sku) $errors[$sku] }

    $say = @()
    if ($groupsOut.Count) { $say += "Also removed from $(Format-OffActNames $groupsOut), which gave a license." }
    if ($pending.Count) { $say += "Freed in a few minutes because the person left the group: $(Format-OffActNames $pending)." }
    if ($failed.Count) { $say += "Failed: $(Format-OffActIssues $failed)." }
    if ($left.Count) { $say += "Not removed: $(Format-OffActIssues $left)." }
    $bare = @(Get-OffActBareRisk $Ctx $kept)
    if (-not $say -and -not $done.Count) {
        if ($bare.Count) { return (New-OffActResult 'warning' "This person has no licenses. $bare") }
        return (New-OffActResult 'nothing' 'This person has no licenses.')
    }
    $isUserMailbox = ($Ctx.MailboxState -eq 'found' -and "$($Ctx.Mailbox.RecipientTypeDetails)" -eq 'UserMailbox')
    $risk = @()
    $gone = Test-OffActMailboxLicenseLost $Ctx $lost $kept
    $rule = @(Get-OffActDynamicSupply $Ctx $kept)
    if ($isUserMailbox) {
        if ($rule.Count) { $risk += "This is still a user mailbox, and its license comes from the dynamic group $($rule -join ', '), whose rule can drop the person. Convert it to shared now, or give the person a direct license." }
        elseif ($gone) { $risk += "This is still a user mailbox, so it will be deleted after 30 days unless a license is given back. To keep the mail, give the person a license with Exchange, wait until the mailbox is back, then run 'Convert to shared mailbox' and 'Remove licenses' in one run." }
        else { $risk += $bare }
    }
    elseif ($gone -or $rule.Count) {
        $needs = @(Get-OffActLicenseNeeds $Ctx | ForEach-Object { $_.Text })
        if ($needs.Count -and $rule.Count) { $needs = @("The mailbox license comes from the dynamic group $($rule -join ', ').") + $needs }
        if ($needs.Count) { $risk += "$($needs -join ' ') If that matters, give the person a license with Exchange again." }
    }
    $say += $risk
    if (@($lost | Where-Object { (Get-OffActPlan $Ctx $_ 'onedrive') -ne 'no' }).Count -and -not @($kept | Where-Object { (Get-OffActPlanLeft $Ctx $_ 'onedrive') -eq 'yes' }).Count) {
        $say += 'OneDrive becomes read-only after 60 days without a license and is archived after 93.'
    }
    $worked = $done.Count + $groupsOut.Count
    $state = 'nothing'
    if ($worked) { $state = 'success' }
    if ($left.Count -or $failed.Count -or $risk.Count) { $state = 'warning' }
    if ($failed.Count -and -not $worked -and -not $pending.Count) { $state = 'failed' }
    $note = $say -join ' '
    if ($done.Count) { $say = @("Removed $(Format-OffActCount $done.Count 'license' 'licenses'): $(Format-OffActNames @($done | ForEach-Object { Get-OffActSkuName $Ctx $_ })).") + $say }
    $r = New-OffActResult $state ($say -join ' ')
    # For the status file, which names licenses the way v3 did.
    $r.RemovedLicenses = @(@($done | ForEach-Object { Get-OffActSkuName $Ctx $_ -PartNumber }) + $freed | Select-Object -Unique)
    $r.Note = $note
    return $r
}

# ------------------------------------------------------------------------------------------------ dispatcher

# Runs one action. Never throws: every problem becomes a state with a readable message.
function Invoke-OffAction {
    param([int]$ActionId, $Ctx)
    try {
        if ($Ctx.IsSelf) { return (New-OffActResult 'skipped' 'This is the account you are signed in with, so nothing was changed.') }
        $out = @(switch ($ActionId) {
                1 { Invoke-OffActBlockSignIn $Ctx }
                2 { Invoke-OffActPassword $Ctx }
                3 { Invoke-OffActOffice $Ctx }
                4 { Invoke-OffActMobile $Ctx }
                5 { Invoke-OffActGroups $Ctx }
                6 { Invoke-OffActRoles $Ctx }
                7 { Invoke-OffActApps $Ctx }
                8 { Invoke-OffActHide $Ctx }
                9 { Invoke-OffActAliases $Ctx }
                10 { Invoke-OffActWipe $Ctx }
                11 { Invoke-OffActRules $Ctx }
                12 { Invoke-OffActShare $Ctx }
                13 { Invoke-OffActLicenses $Ctx }
                14 { Invoke-OffActSignOut $Ctx }
                15 { Invoke-OffActForward $Ctx }
                16 { Invoke-OffActAutoReply $Ctx }
                18 { Invoke-OffActCopyOneDrive $Ctx }
                default { New-OffActResult 'failed' "There is no action number $ActionId." }
            })
        $res = @($out | Where-Object { $_ -is [hashtable] -and $_.ContainsKey('State') })
        if ($res.Count -eq 0) { return (New-OffActResult 'failed' 'The action ended without a result. Check the person in the admin center.') }
        return $res[-1]
    }
    catch { return (New-OffActResult 'failed' ('Stopped by an unexpected error: ' + (Get-OffActErrorText $_ $Ctx))) }
}

# ------------------------------------------------------------------------------------------------ preflight (read-only)

# For the review: the chosen steps that the run leaves out when a part of the snapshot cannot be read.
function Get-OffActLeftOut {
    param($Part, $Want)
    $titles = @{
        5 = 'Remove from groups'; 6 = 'Remove admin roles'; 7 = 'Remove app assignments'; 8 = 'Hide from address list'; 9 = 'Remove email aliases'; 10 = 'Wipe mobile devices'
        11 = 'Delete inbox rules'; 12 = 'Convert to shared mailbox'; 13 = 'Remove licenses'; 15 = 'Forward email'; 16 = 'Set automatic reply'
        18 = 'Copy OneDrive to SharePoint'
    }
    $out = @($Part.Steps | Where-Object { $Want -contains $_ } | ForEach-Object { "'$($titles[$_])'" })
    if ($out.Count) { return " If that is still so in the run, it leaves out $($out -join ', '), because the snapshot would not show what was changed." }
}

# Does this client have a library for OneDrive copies? The same as Copies.Has in Copies.cs.
function Test-OffActHasArchive { param($Options) return ("$($Options.SharePoint.CopyLibraryUrl)".Trim() -match '^https://[^/?#]+\.sharepoint\.com(:\d+)?/+(?!:)[^/?#]') }

function Get-OffPreflight {
    param($User, $Actions, $Options)
    $want = @(@($Actions) | Where-Object { $null -ne $_ } | ForEach-Object { [int]$_ })
    $warn = New-Object System.Collections.ArrayList
    $add = { param([string]$Level, [int]$ActionId, [string]$Message) [void]$warn.Add([pscustomobject]@{ Level = $Level; ActionId = $ActionId; Message = $Message }) }
    $result = [pscustomobject]@{
        UserId = [string]$User.Id; Upn = [string]$User.Upn; MailboxType = 'None'; MailboxSizeGb = 0.0; GroupCount = 0; OwnedGroupCount = 0; AliasCount = 0
        DeviceCount = 0; OutlookDeviceCount = 0; InboxRuleCount = 0; AppCount = 0; Licenses = @(); AdminRoles = @(); Warnings = @()
    }
    $ctx = $null
    try { $ctx = New-OffActionContext -User $User -Options $Options -Actions $want }
    catch {
        $text = 'This person could not be read from the directory, so they cannot be offboarded now. ' + (Get-OffActErrorText $_)
        if (Test-OffNotFound $_) { $text = 'This person no longer exists in the directory.' }
        & $add 'block' 0 $text
        $result.Warnings = @($warn)
        return $result
    }
    $mbx = $ctx.Mailbox
    $found = ($ctx.MailboxState -eq 'found')
    $synced = [bool]$ctx.Directory.onPremisesSyncEnabled
    $syncRisk = Test-OffActSyncRisk $ctx
    $rows = @(Get-OffActLicenseRows $ctx.Directory)
    $removes = ($want -contains 13 -and $ctx.MailboxState -ne 'unknown' -and -not $syncRisk)      # step 13 will really take licenses away
    # What happens to each group: held = the mailbox needs its license and the run leaves it, waits = the same for the OneDrive copy,
    # stays = cannot be changed here, else the run leaves it.
    $keep = Get-OffActMailboxLicenseGroups $ctx
    $copy = Get-OffActCopyLicenseGroups $ctx
    $held = @(); $waits = @(); $stays = @(); $leaves = @{}
    if ($want -contains 5) {
        foreach ($g in $ctx.Memberships) {
            $why = Get-OffActGroupBlock $g
            if ($keep.ContainsKey($g.id) -and ($syncRisk -or -not $found -or ($why -and $want -notcontains 12) -or (-not $why -and $want -notcontains 13))) { $held += $g }
            elseif ($copy.ContainsKey($g.id) -and ($why -or -not $removes)) { $waits += $g }
            elseif ($why) { $stays += $g }
            else { $leaves[$g.id] = $true }
        }
    }
    $ended = @($rows | Where-Object { (Get-OffActRowStays $ctx $_) -eq 'no' })      # the person left that group before, Microsoft 365 is about to take the license back
    $goes = @($rows | Where-Object { $ended -contains $_ -or ($_.assignedByGroup -and $leaves.ContainsKey([string]$_.assignedByGroup)) -or (-not $_.assignedByGroup -and $removes) })
    $keeps = @($rows | Where-Object { $goes -notcontains $_ })
    $loses = Test-OffActMailboxLicenseLost $ctx $goes $keeps            # the mailbox ends up without a license
    $bare = @(Get-OffActBareRisk $ctx $rows)                            # it has none already, or that cannot be told
    $given = { param($Group) @($rows | Where-Object { [string]$_.assignedByGroup -eq $Group.id } | ForEach-Object { Get-OffActSkuName $ctx $_.skuId } | Select-Object -Unique) -join ', ' }
    $result.Upn = $ctx.Upn
    $result.GroupCount = $ctx.Memberships.Count
    $result.OwnedGroupCount = $ctx.Ownerships.Count
    $result.AppCount = @($ctx.AppAssignments | Where-Object { $_.direct }).Count
    $result.Licenses = @($ctx.Licenses | ForEach-Object { $_.skuPartNumber })
    $result.AdminRoles = @($ctx.RoleAssignments | ForEach-Object { $_.displayName } | Select-Object -Unique)
    if ($found) {
        $result.MailboxType = "$($mbx.RecipientTypeDetails)"
        $result.AliasCount = @(Get-OffActSmtpAddresses $mbx -AliasesOnly).Count
    }
    elseif ($ctx.Disconnected) { $result.MailboxType = 'Disconnected' }
    elseif ($ctx.MailboxState -eq 'unknown') { $result.MailboxType = 'Unknown' }

    # --- the person
    $signIn = [string]$ctx.Directory.userPrincipalName                 # the run refuses this too
    if ($signIn -and [string]$User.Upn -and $signIn -ne [string]$User.Upn) { & $add 'block' 0 "This account's sign-in name is now $signIn, not $($User.Upn). Check that it is the right person, then add them again." }
    if ($ctx.IsSelf) { & $add 'block' 0 'This is the account you are signed in with. Sign in with another admin account to offboard this person.' }
    if ($result.AdminRoles.Count) {
        $text = "Holds admin roles: $(Format-OffActNames $result.AdminRoles)."
        if ($result.AdminRoles -contains 'Global Administrator') { $text += ' Make sure another Global Administrator can still sign in.' }
        if ($want -notcontains 6) { $text += ' Removing admin roles is not selected.' }
        & $add 'danger' 0 $text
    }
    if ($ctx.EligibleRoles.Count) {
        & $add 'danger' 0 "Can activate eligible admin roles: $(Format-OffActNames @($ctx.EligibleRoles | ForEach-Object { $_.displayName } | Select-Object -Unique)). The run does not remove these. Remove them in Entra ID, under Privileged Identity Management."
    }
    if ($ctx.LoadErrors.EligibleRoles) { & $add 'warning' 6 "Could not check for eligible admin roles. $(Get-OffActSentence $ctx.LoadErrors.EligibleRoles) Look in Entra ID, under Privileged Identity Management." }
    if ($synced) {
        $text = 'Synced from on-premises Active Directory.'
        $here = @(@{ 1 = 'block sign-in'; 2 = 'reset password'; 3 = 'set office name'; 4 = 'remove mobile number'; 8 = 'hide from address list'; 9 = 'remove email aliases' }.GetEnumerator() |
                Where-Object { $want -contains $_.Key } | Sort-Object Key | ForEach-Object { $_.Value })
        if ($here.Count) { $text += " Do these in Active Directory, because the cloud refuses them or the next sync undoes them: $($here -join ', ')." }
        & $add 'warning' 0 $text
    }
    if ($ctx.Directory.accountEnabled -eq $false) { & $add 'info' 1 'Sign-in is already blocked.' }
    # What cannot be read cannot be recorded, and then the run leaves out the steps that change it (OffRecordNeeds in Engine.Run.ps1).
    $parts = @{ Memberships = 'Groups', 5; Ownerships = 'OwnedGroups', 5; DistributionOwnerships = 'Lists', 5; RoleAssignments = 'Roles', 6; Licenses = 'Licenses', 13; AppAssignments = 'Apps', 7 }
    foreach ($k in @($ctx.LoadErrors.Keys | Where-Object { $parts[$_] } | Sort-Object)) {
        $part = $OffRecordNeeds[$parts[$k][0]]
        & $add 'warning' $parts[$k][1] "The $($part.Name) could not be read. $(Get-OffActSentence $ctx.LoadErrors[$k])$(Get-OffActLeftOut $part $want)"
    }

    # --- groups
    if ($want -contains 5) {
        if ($ctx.NameTaken) { & $add 'warning' 5 "$($ctx.NameTaken) belongs to somebody else in Exchange now, so the distribution lists this person owns cannot be looked up. Look in the Exchange admin center." }
        if ($stays.Count) {
            $blocked = @($stays | ForEach-Object { $sku = & $given $_; $why = Get-OffActGroupBlock $_; if ($sku) { "$($_.displayName) (gives $sku; $why)" } else { "$($_.displayName) ($why)" } })
            & $add 'info' 5 "Stays in $(Format-OffActCount $blocked.Count 'group' 'groups') that cannot be changed here: $(Format-OffActNames $blocked 5)."
        }
        if ($held.Count) {
            $names = Format-OffActNames @($held | ForEach-Object { "$($_.displayName) ($(& $given $_))" })
            $text = 'the mailbox needs that license.'
            if ($syncRisk) { $text += ' A synced person''s mailbox must keep one.' }
            elseif (-not $found) { $text += ' Run this again when the mailbox can be read.' }
            elseif ($want -contains 12) { $text += " Select 'Remove licenses' too, or run 'Remove from groups' again when the mailbox is shared." }
            elseif (@($held | Where-Object { -not (Get-OffActGroupBlock $_) }).Count) { $text += " Select 'Convert to shared mailbox' and 'Remove licenses' to leave it safely." }
            else { $text += " Select 'Convert to shared mailbox' before you take the person out." }
            & $add 'warning' 5 "Stays in ${names}: $text"
        }
        if ($waits.Count) {
            $names = Format-OffActNames @($waits | ForEach-Object { "$($_.displayName) ($(& $given $_))" })
            $next = "Select 'Remove licenses' too, or run 'Remove from groups' again after the copy."
            if ($want -contains 13 -or -not @($waits | Where-Object { -not (Get-OffActGroupBlock $_) }).Count) { $next = 'Take the person out after that.' }
            & $add 'warning' 5 "Stays in ${names}: the OneDrive can depend on that license until its copy is complete. $next"
        }
    }

    # --- mailbox
    $mailboxActions = @($want | Where-Object { 8, 9, 10, 11, 12, 15, 16 -contains $_ })
    if ($ctx.MailboxState -eq 'none' -and $mailboxActions.Count) { & $add 'info' 0 'Has no mailbox, so the mailbox steps have nothing to do.' }
    if ($ctx.MailboxState -eq 'unknown') {
        $text = "The mailbox could not be read from Exchange. $(Get-OffActSentence $ctx.MailboxError)$(Get-OffActLeftOut $OffRecordNeeds.Mailbox $want)"
        $level = 'warning'
        if ($ctx.Disconnected) { $level = 'danger'; $text = "$($ctx.MailboxError) The mailbox steps will fail." }
        if ($want -contains 13 -and $ctx.Disconnected) { $text += ' Licenses will be kept.' }
        & $add $level 0 $text
        if ($bare.Count) { & $add 'danger' 0 "$bare" }
    }
    if ($found -and $syncRisk -and ($want -contains 12 -or $want -contains 13)) {
        $text = 'Directory sync can turn a shared mailbox back into a user mailbox when the company runs Exchange hybrid, and without a license that is deleted after 30 days.'
        $about = 12
        if ($want -contains 13) { $about = 13; $text += ' So the run keeps the licenses.' }
        & $add 'danger' $about "$text $(Get-OffActSyncAdvice $ctx)"
    }
    # A group with a rule can drop the person by itself as soon as the account changes, and the license goes with it.
    $rule = @(Get-OffActDynamicSupply $ctx $keeps)                      # after step 13 has taken the direct licenses, a rule can be all that is left
    $trigger = @(1, 3, 4, 5, 9 | Where-Object { $want -contains $_ })
    if ($rule.Count -and $found -and -not (Test-OffActMailboxAtStake $ctx)) {
        # A shared mailbox on hold, with an archive or over 50 GB needs its license too, and the rule can take it.
        if ($trigger.Count) { foreach ($need in @(Get-OffActLicenseNeeds $ctx)) { & $add $need.Level $trigger[0] "The mailbox license comes from the dynamic group $($rule -join ', '), whose rule can drop the person when this run changes the account. $($need.Text)" } }
    }
    elseif ($rule.Count -and $trigger.Count) {
        $text = "The mailbox license comes from the dynamic group $($rule -join ', '). Its rule can drop the person when this run changes the account, for example by blocking sign-in, and without a license the mailbox is deleted after 30 days."
        if ($want -contains 12 -and -not $syncRisk) { & $add 'warning' 12 "$text The run converts the mailbox a few steps later, normally before the group updates. Check that step." }
        elseif ($result.MailboxType -eq 'SharedMailbox' -or $syncRisk) { & $add 'danger' $trigger[0] "$text Give the person a direct license first." }
        else { & $add 'danger' $trigger[0] "$text Select 'Convert to shared mailbox' too." }
    }
    if ($found) {
        $result.MailboxSizeGb = [Math]::Round((Get-OffActMailboxSize $ctx).Gb, 2)
        # The license goes in 13, or in 5 when it comes from a group the run leaves.
        $about = 5
        if ($removes) { $about = 13 }
        $safe = ($want -contains 12 -and -not $syncRisk)
        if ($bare.Count -and -not $safe) { & $add 'danger' 0 "$bare" }
        elseif ($loses -and $result.MailboxType -eq 'UserMailbox' -and $want -notcontains 12) { & $add 'danger' $about "Removing the licenses deletes this mailbox after 30 days. Select 'Convert to shared mailbox' too if you want to keep the mail." }
        if ($loses) { foreach ($need in @(Get-OffActLicenseNeeds $ctx)) { & $add $need.Level $about $need.Text } }
        elseif ($want -contains 12 -and $rule.Count) { foreach ($need in @(Get-OffActLicenseNeeds $ctx)) { & $add $need.Level 12 $need.Text } }
        elseif ($want -contains 12) { foreach ($need in @(Get-OffActLicenseNeeds $ctx -SizeOnly)) { & $add $need.Level 12 $need.Text } }
        $devices = $null
        try { $devices = @(Read-OffActDevices $ctx); $result.DeviceCount = $devices.Count; $result.OutlookDeviceCount = @($devices | Where-Object { Test-OffActOutlookDevice $_ }).Count }
        catch { if ($want -contains 10) { & $add 'warning' 10 ('The list of phones and tablets could not be read. ' + (Get-OffActErrorText $_)) } }
        if ($want -contains 10) {
            $outlook = @($devices | Where-Object { $null -ne $_ -and (Test-OffActOutlookDevice $_) } | ForEach-Object { Get-OffActDeviceName $_ })
            $others = @($devices | Where-Object { $null -ne $_ -and -not (Test-OffActOutlookDevice $_) } | ForEach-Object { Get-OffActDeviceName $_ })
            if ("$($Options.MobileWipeMode)" -eq 'full' -and ($null -eq $devices -or $others.Count)) {
                if ($null -eq $devices) { $which = 'every connected device except those that use Outlook' } else { $which = "$(Format-OffActCount $others.Count 'device' 'devices'): $(Format-OffActNames $others 5)" }
                & $add 'danger' 10 "Full wipe is on. This erases everything, personal photos and apps too, on $which."
            }
            if ($outlook.Count) { & $add 'info' 10 "Outlook data only will be wiped on $(Format-OffActCount $outlook.Count 'device' 'devices'): $(Format-OffActNames $outlook 5). Outlook for iOS and Android cannot reset the phone." }
            $old = @($devices | Where-Object { $null -ne $_ -and (Test-OffActOldDevice $_) } | ForEach-Object { Get-OffActDeviceName $_ })
            if ($old.Count -and "$($Options.MobileWipeMode)" -ne 'full') { & $add 'warning' 10 "This will fail on $(Format-OffActCount $old.Count 'device' 'devices'), too old to lose only the company data: $(Format-OffActNames $old 5). Only 'Erase the whole device' works there, and that is for phones the company owns." }
            if (($null -eq $devices -or $devices.Count) -and (Test-OffActWipeCut $ctx)) { & $add 'warning' 10 'A wipe only reaches a phone that still connects to the mailbox, and this person can no longer sign in by then. Get the phone back, or have the person remove the account from it.' }
        }
        try { $result.InboxRuleCount = @(Read-OffActRules $ctx).Count }
        catch { if ($want -contains 11) { & $add 'warning' 11 ('The inbox rules could not be read. ' + (Get-OffActErrorText $_)) } }

        $forward = Get-OffActForwarding $mbx
        if ($forward) {
            $text = "Mail is already forwarded to $forward."
            if ($want -notcontains 15) { $text += ' This run does not change that.' }
            & $add 'info' 15 $text
        }
    }
    if ($ctx.MailboxState -ne 'none') {
        if ($want -contains 15) {
            $check = Test-OffActForwardTarget $ctx
            if ($check.Code -eq 'error') { & $add 'warning' 15 $check.Message }
            elseif ($check.Code -ne 'ok') { & $add 'block' 15 "$($check.Message) Change it, or leave out 'Forward email'." }
            elseif ($check.Outside) { & $add 'warning' 15 "Mail will leave the company: $($check.Target) is outside this tenant. Microsoft 365 blocks automatic forwarding to outside by default, unless the outbound spam policy allows it." }
            elseif (-not $check.Known) { & $add 'danger' 15 "Exchange does not know the address $($check.Target), so forwarded mail may bounce. Check the spelling." }
        }
        if ($want -contains 16) {
            if ($found) {
                try { [void]@(Get-MailboxAutoReplyConfiguration -Identity $ctx.MailboxId -ErrorAction Stop -WarningAction SilentlyContinue) }
                catch { & $add 'warning' 16 "The automatic reply that is set now could not be read. $(Get-OffActSentence (Get-OffActErrorText $_))$(Get-OffActLeftOut $OffRecordNeeds.AutoReply $want)" }
            }
            $problem = Get-OffActReplyProblem $Options
            if ($problem) { & $add 'danger' 16 "$problem The automatic reply will fail." }
            if ($want -contains 15) {
                if (-not (Get-OffActKeepOption $Options)) { & $add 'warning' 16 "The automatic reply will not be sent: Exchange sends none when mail is forwarded without keeping a copy. Turn on 'Keep a copy in the old mailbox'." }
            }
            elseif ($found -and (Get-OffActForwarding $mbx) -and -not (Test-OffActKeepsCopy $mbx)) {
                & $add 'warning' 16 "The automatic reply will not be sent: the mailbox already forwards to $(Get-OffActForwarding $mbx) without keeping a copy. Select 'Forward email' too, with a copy kept."
            }
        }
    }

    # --- licenses
    $ends = ($removes -and @($goes | Where-Object { (Get-OffActPlan $ctx $_ 'onedrive') -ne 'no' }).Count -and -not @($keeps | Where-Object { (Get-OffActPlan $ctx $_ 'onedrive') -eq 'yes' }).Count)
    if ($want -contains 18) {
        # Who is left out of the copy is decided after this check, so the text says both.
        if ($removes -and $rows.Count) {
            $text = 'The licenses go last, and only once every file of the OneDrive is in the archive. If you leave the OneDrive out, they go in this run'
            if ($ends) { $text += ', and it becomes read-only after 60 days and is archived after 93' }
            & $add 'info' 13 "$text."
        }
        if (-not @($rows | Where-Object { (Get-OffActPlan $ctx $_ 'storage') -ne 'no' }).Count) {
            & $add 'warning' 18 'Has no license for a OneDrive. If there is one from before, it becomes read-only 60 days after its license went and is archived after 93. If it does not open any more, give the person a license with OneDrive and check access again after 2 days.'
        }
    }
    elseif ($ends -and (Test-OffActHasArchive $Options)) {
        & $add 'warning' 13 "'Copy OneDrive to SharePoint' is not selected. Without a license the OneDrive becomes read-only after 60 days, is archived after 93 and can be deleted after a year. If you delete the account, it is deleted too, by default after 30 days."
    }
    elseif ($ends) {
        & $add 'warning' 13 "Without a license this person's OneDrive becomes read-only after 60 days and is archived after 93. Save the files somebody needs before then."
    }
    if ($ended.Count) { & $add 'info' 13 "Ending soon, because the person is no longer in the group: $(Format-OffActNames @($ended | ForEach-Object { "$(Get-OffActSkuName $ctx $_.skuId) from $(Get-OffActGroupName $ctx ([string]$_.assignedByGroup))" }))." }
    # Group licenses: only the ones that no message above has covered. Groups the person stays in are named under step 5.
    if ($removes) {
        $from = { param($Row) "$(Get-OffActSkuName $ctx $Row.skuId) from $(Get-OffActGroupName $ctx ([string]$Row.assignedByGroup))" }
        $ending = @($goes | Where-Object { $_.assignedByGroup -and $ended -notcontains $_ } | ForEach-Object { & $from $_ })
        if ($ending.Count) { & $add 'info' 13 "Some licenses come from a group and end when this run takes the person out of it: $(Format-OffActNames $ending)." }
        $staying = @($keeps | Where-Object { $_.assignedByGroup } | ForEach-Object { & $from $_ })
        if ($staying.Count -and $want -notcontains 5) { & $add 'info' 13 "Not removed, because the license comes from a group and 'Remove from groups' is not selected: $(Format-OffActNames $staying)." }
    }

    $order = @{ block = 0; danger = 1; warning = 2; info = 3 }
    $i = 0
    $result.Warnings = @($warn | ForEach-Object { [pscustomobject]@{ W = $_; L = $order[$_.Level]; N = ($i++) } } | Sort-Object L, N | ForEach-Object { $_.W })
    return $result
}
