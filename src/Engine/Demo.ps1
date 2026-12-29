# Demo.ps1 - an in-memory Microsoft 365 tenant.
#
# Loaded last, and only in demo mode. It defines functions with the same names as the real Graph and Exchange cmdlets, so the
# real engine code runs unchanged while nothing can reach a real tenant:
#   - module auto-loading is off and PSModulePath only holds the modules that ship with Windows,
#   - Import-Module / Install-Module / Get-Module are replaced for the two Microsoft 365 modules,
#   - Invoke-WebRequest refuses to run, and Invoke-RestMethod only answers the progress address of a pretend copy,
#   - a Graph address this file does not know throws instead of returning something made up.
#
# The cmdlets copy the behaviour that has bitten people in the real ones: accountEnabled is only returned when selected, lists
# are paged by the server, mail-enabled groups cannot be changed through Graph, the last owner of a group cannot be removed,
# Exchange errors are non-terminating unless -ErrorAction Stop is given, and only commands listed in -CommandName exist. A OneDrive can only be read and
# copied from, a copy goes on by itself, its files come in one after another, and "completed" does not mean that all of them are there.
#
# Profile notes that change the demo:  "demo:wrong-tenant" = sign-in lands in another company's tenant.
# $env:OFFBOARDER_TEST = '1' removes the delays. $env:OFFBOARDER_COPY_SPEED = '20' makes copies 20 times faster, '0.5' takes twice as long.
# $global:DemoControl lets the tests inject faults and read the call log.

# ------------------------------------------------------------------------------------------------ keep real modules out

foreach ($demoModuleName in 'Microsoft.PowerShell.Management', 'Microsoft.PowerShell.Utility', 'Microsoft.PowerShell.Security') {
    if (-not (Microsoft.PowerShell.Core\Get-Module -Name $demoModuleName)) {
        try { Microsoft.PowerShell.Core\Import-Module -Name (Join-Path $PSHOME "Modules\$demoModuleName\$demoModuleName.psd1") -Global -ErrorAction Stop } catch { }
    }
}
$global:PSModuleAutoLoadingPreference = 'None'
$env:PSModulePath = "$PSHOME\Modules"
foreach ($demoModuleName in 'Microsoft.Graph*', 'ExchangeOnlineManagement', 'tmpEXO*') {
    Microsoft.PowerShell.Core\Get-Module -Name $demoModuleName | Microsoft.PowerShell.Core\Remove-Module -Force -ErrorAction SilentlyContinue
}
Remove-Variable -Name demoModuleName -ErrorAction SilentlyContinue
Add-Type -AssemblyName System.Net.Http

$global:DemoControl = @{
    Installed       = @{ 'Microsoft.Graph.Authentication' = '2.39.0'; 'ExchangeOnlineManagement' = '3.11.1' }  # what Get-Module -ListAvailable reports
    Loaded          = @{}
    Faults          = New-Object System.Collections.ArrayList   # @{ Match = <wildcard on the call text>; Count = 1 (0 = always); Status; Code; Message; RetryAfter; After (Graph only, $true: the request is carried out, then its answer gets lost) }
    MaxRetry        = 3                                         # what Set-MgRequestContext set. Above 0 Microsoft's module repeats a request by itself after 429, 503 and 504; here only after a fault with After
    Calls           = New-Object System.Collections.ArrayList   # one text line per call; never holds request bodies
    PageSize        = 100                                       # the server never returns more than this per page
    ConvertPolls    = 1                                         # Get-Mailbox still says UserMailbox this many times after a conversion (-1 = for ever)
    GroupLicenseLag = 60                                        # seconds a license that came from a group stays after leaving the group
    DenyScopes      = @()                                       # scopes the admin "did not consent to"
    ListDisconnected = $false                                   # $true: Get-Mailbox -SoftDeletedMailbox also lists a mailbox that only lost its license (Microsoft says it often does not)
    PimLicensed     = $true                                     # $false: eligible roles answer AadPremiumLicenseRequired, as in a tenant without Entra ID P2
    Libraries       = $null                                     # replaces the SharePoint libraries when set
    ClockAhead      = 0                                         # seconds the tenant's clock is ahead of the PC's. A pretend Start-Sleep adds what it skipped; negative = files get older dates
    ClockStopped    = $null                                     # a UTC time: the tenant's clock stands still there and only ClockAhead moves it, so that a slow PC changes nothing
    CopySpeed       = $(if ("$env:OFFBOARDER_COPY_SPEED" -match '^\d{1,4}(\.\d{1,3})?$' -and [double]$env:OFFBOARDER_COPY_SPEED) { [double]$env:OFFBOARDER_COPY_SPEED } else { 1 })      # copies run this many times faster
    CopyWaits       = @{ 'ben.sato' = 40 }                      # seconds until the first file of a whole OneDrive arrives. Microsoft has needed 11 minutes for a tiny one
    CopyLeavesOut   = @{ 'marcus.oyelaran' = @('Projects/Harbor Street/Cable plan 04.vsdx', 'Attachments/Switch config 02.txt') }      # what the first copy of a whole OneDrive misses, although Microsoft says "completed"
    CopyChangesOffice = @('ben.sato')                           # people whose Office files have another size in the copy
    CopyConflictAtOnce = $false                                 # $true: a copy to a name that is taken is refused with 409. $false: it is accepted and then fails (Microsoft documents both)
    NoDriveAccess   = @('helen.castellanos')                    # people whose OneDrive the signed-in admin can't open; take a name out = access was given
    LockedDrives    = @('nora.lindholm')                        # people whose OneDrive is locked (423)
    DrivePageSize   = 200                                       # items per page of a OneDrive or a library
    DeltaExpired    = $false                                    # $true: a saved list of changes answers 410, as after a long time
    StatusNeedsSignIn = $false                                  # $true: the progress address answers 401, as Microsoft announced for April 1, 2027
    ArchiveFreeGb   = 24000                                     # what the archive site has left; $null = Microsoft does not say
}
$global:DemoTenant = $null
if ($global:Off) { $global:Off.Demo = $true }

class DemoGraphException : System.Exception {
    [object] $Response                                          # a System.Net.Http.HttpResponseMessage, like the real one
    DemoGraphException([string] $message, [object] $response) : base($message) { $this.Response = $response }
}

function Get-Module {
    [CmdletBinding()]
    param([Parameter(Position = 0, ValueFromPipeline = $true)][string[]]$Name, [object[]]$FullyQualifiedName, [switch]$All, [switch]$ListAvailable, [switch]$Refresh)
    process {
        $wanted = @(foreach ($n in @($Name) + @($FullyQualifiedName)) { if ($n -is [System.Collections.IDictionary]) { "$($n['ModuleName'])" } elseif ($n) { "$n" } })
        if ($wanted.Count -eq 0) { $wanted = @('*') }
        foreach ($known in @($global:DemoControl.Installed.Keys | Sort-Object)) {
            if (-not @($wanted | Where-Object { $known -like $_ })) { continue }
            if (-not $ListAvailable -and -not $global:DemoControl.Loaded[$known]) { continue }
            $v = $global:DemoControl.Installed[$known]
            [pscustomobject]@{ Name = $known; Version = [version]$v; ModuleType = 'Script'; ModuleBase = "C:\Demo\Modules\$known\$v"; Path = "C:\Demo\Modules\$known\$v\$known.psd1"; Description = 'Demo module' }
        }
        if (-not $ListAvailable) { foreach ($w in $wanted) { Microsoft.PowerShell.Core\Get-Module -Name $w -All:$All } }
    }
}

function Import-Module {
    [CmdletBinding()]
    param([Parameter(Position = 0, ValueFromPipeline = $true)][object[]]$Name, [object[]]$FullyQualifiedName, [version]$MinimumVersion, [string]$MaximumVersion, [version]$RequiredVersion,
        [switch]$Global, [switch]$Force, [switch]$PassThru, [string]$Scope, [switch]$DisableNameChecking, [switch]$NoClobber, [string]$Prefix, [string[]]$Function, [string[]]$Cmdlet, [string[]]$Variable, [string[]]$Alias, [object[]]$ArgumentList)
    process {
        foreach ($n in @($Name) + @($FullyQualifiedName)) {
            if (-not $n) { continue }
            $text = if ($n -is [System.Collections.IDictionary]) { "$($n['ModuleName'])" } elseif ($n -is [string]) { $n } else { "$($n.Name)" }
            $leaf = (($text -split '[\\/]')[-1]) -replace '\.ps[dm]1$', ''
            if ($global:DemoControl.Installed.ContainsKey($leaf)) {
                $have = [version]$global:DemoControl.Installed[$leaf]
                if (($MinimumVersion -and $have -lt $MinimumVersion) -or ($RequiredVersion -and $have -ne $RequiredVersion)) { throw "The specified module '$leaf' with version '$MinimumVersion$RequiredVersion' was not loaded because no valid module file was found in any module directory." }
                $global:DemoControl.Loaded[$leaf] = $true
                if ($PassThru) { Get-Module -Name $leaf }
            }
            elseif ($text -like 'Microsoft.PowerShell.*' -and $text -eq $leaf) { Microsoft.PowerShell.Core\Import-Module -Name "$PSHOME\Modules\$leaf\$leaf.psd1" -Global -PassThru:$PassThru }
            else { throw "The specified module '$text' was not loaded because no valid module file was found in any module directory. (Demo mode never loads real modules.)" }
        }
    }
}

function Install-Module {
    [CmdletBinding(SupportsShouldProcess = $true)]
    param([Parameter(Position = 0, ValueFromPipelineByPropertyName = $true)][string[]]$Name, [string]$MinimumVersion, [string]$MaximumVersion, [string]$RequiredVersion, [string[]]$Repository, [string]$Scope, [switch]$AllowClobber,
        [switch]$SkipPublisherCheck, [switch]$Force, [switch]$AllowPrerelease, [switch]$AcceptLicense, [switch]$PassThru)
    process {
        foreach ($n in $Name) {
            Start-DemoDelay
            $fault = Register-DemoCall "Install-Module $n -Scope:$Scope"
            if ($fault) { throw $fault.Message }
            $versions = @{ 'Microsoft.Graph.Authentication' = '2.39.0'; 'ExchangeOnlineManagement' = '3.11.1' }
            if (-not $versions.ContainsKey($n)) { throw "No match was found for the specified search criteria and module name '$n'. (Demo mode only knows the two Microsoft 365 modules.)" }
            $global:DemoControl.Installed[$n] = $versions[$n]
        }
    }
}
function Update-Module { [CmdletBinding()] param([Parameter(Position = 0)][string[]]$Name, [string]$RequiredVersion, [string]$Scope, [switch]$Force, [switch]$AcceptLicense) Install-Module -Name $Name -Scope $Scope }
function Get-InstalledModule { [CmdletBinding()] param([Parameter(Position = 0)][string[]]$Name, [switch]$AllVersions) Get-Module -Name $Name -ListAvailable }
function Find-Module { [CmdletBinding()] param([Parameter(Position = 0)][string[]]$Name, [string]$MinimumVersion, [string]$RequiredVersion, [string[]]$Repository) foreach ($n in $Name) { [pscustomobject]@{ Name = $n; Version = $(if ($n -like 'Exchange*') { '3.11.1' } else { '2.39.0' }); Repository = 'PSGallery' } } }
function Save-Module { throw 'Demo mode never downloads modules.' }
function Get-PackageProvider { [CmdletBinding()] param([Parameter(Position = 0)][string[]]$Name, [switch]$ListAvailable, [switch]$Force, [switch]$ForceBootstrap) [pscustomobject]@{ Name = 'NuGet'; Version = [version]'2.8.5.208' } }
function Install-PackageProvider { [CmdletBinding()] param([Parameter(Position = 0)][string[]]$Name, [string]$MinimumVersion, [string]$RequiredVersion, [string]$Scope, [switch]$Force, [switch]$ForceBootstrap) [pscustomobject]@{ Name = 'NuGet'; Version = [version]'2.8.5.208' } }
function Get-PSRepository { [CmdletBinding()] param([Parameter(Position = 0)][string[]]$Name) [pscustomobject]@{ Name = 'PSGallery'; InstallationPolicy = 'Untrusted'; SourceLocation = 'https://www.powershellgallery.com/api/v2'; Trusted = $false } }
function Set-PSRepository { [CmdletBinding()] param([Parameter(Position = 0)][string]$Name, [string]$InstallationPolicy) }
function Register-PSRepository { [CmdletBinding()] param([Parameter(Position = 0)][string]$Name, [switch]$Default, [string]$InstallationPolicy) }
function Invoke-WebRequest { throw 'Demo mode never uses the network.' }

# ------------------------------------------------------------------------------------------------ helpers

function Start-DemoDelay([int]$Max = 400) {
    if ($env:OFFBOARDER_TEST -ne '1') { Start-Sleep -Milliseconds (Get-Random -Minimum 100 -Maximum ($Max + 1)) }
}

# The same text always gives the same id, so demo ids survive a restart.
function New-DemoGuid([string]$Seed) {
    $md5 = [System.Security.Cryptography.MD5]::Create()
    try { return ([guid]$md5.ComputeHash([System.Text.Encoding]::UTF8.GetBytes($Seed))).ToString() } finally { $md5.Dispose() }
}

# Notes a call and returns the matching injected fault, if any.
function Register-DemoCall([string]$Text) {
    $calls = $global:DemoControl.Calls
    if ($calls.Count -ge 5000) { $calls.RemoveRange(0, 1000) }
    [void]$calls.Add($Text)
    foreach ($f in @($global:DemoControl.Faults)) {
        if ($Text -notlike $f.Match) { continue }
        if ($f.Count -gt 0) { $f.Count--; if ($f.Count -eq 0) { $global:DemoControl.Faults.Remove($f) } }
        return $f
    }
}

# Parsed JSON to plain hashtables and object[] (the default output of Invoke-MgGraphRequest).
function ConvertTo-DemoHashtable($Value) {
    if ($null -eq $Value) { return $null }
    if ($Value -is [System.Management.Automation.PSCustomObject]) {
        $h = @{}
        foreach ($p in $Value.PSObject.Properties) { $h[$p.Name] = ConvertTo-DemoHashtable $p.Value }
        return $h
    }
    if ($Value -is [System.Collections.IList]) {
        $list = New-Object System.Collections.ArrayList
        foreach ($v in $Value) { [void]$list.Add((ConvertTo-DemoHashtable $v)) }
        return , $list.ToArray()
    }
    return $Value
}

# ------------------------------------------------------------------------------------------------ the tenant

$global:DemoSkus = @{
    'SPB'          = @{ Id = 'cbdc14ab-d96c-4c30-b9f4-6ada7cdc1d46'; Exchange = $true; SharePoint = $true }
    'POWER_BI_PRO' = @{ Id = 'f8a1db68-be16-40ed-86d5-cb42ce701560'; Exchange = $false }
    'VISIOCLIENT'  = @{ Id = 'c5928f49-12ba-48f7-ada3-0d743a3601d5'; Exchange = $false }
    'AAD_PREMIUM'  = @{ Id = '078d2b04-f1bd-4111-bbd4-b4b1b354cef4'; Exchange = $false }
}
$global:DemoRoles = @{
    'Global Administrator'   = '62e90394-69f5-4237-9190-012177145e10'
    'User Administrator'     = 'fe930be7-5e62-47db-91af-98c3a49a38b1'
    'Exchange Administrator' = '29232cdf-9323-42fd-ade2-1d097af3e4de'
    'Helpdesk Administrator' = '729827e3-9c14-49f7-bb1b-9608f156bbb8'
}

function New-DemoTenant {
    param([string]$Domain, [string]$TenantId, [string]$TenantName, [string]$ForwardTo, [string]$Library)
    $initial = if ($Domain -like '*.onmicrosoft.com') { $Domain } else { ((($Domain -split '\.')[0] -replace '[^a-zA-Z0-9]', '').ToLowerInvariant()) + '.onmicrosoft.com' }
    $t = @{
        Id = $TenantId; Name = $TenantName; Domain = $Domain; InitialDomain = $initial; Account = "admin@$Domain"
        Users = [ordered]@{}; Groups = [ordered]@{}; Mailboxes = [ordered]@{}; Recipients = New-Object System.Collections.ArrayList
        RoleAssignments = New-Object System.Collections.ArrayList; EligibleRoles = New-Object System.Collections.ArrayList; AppAssignments = New-Object System.Collections.ArrayList
        Libraries = New-Object System.Collections.ArrayList; Folders = New-Object System.Collections.ArrayList; Files = @{}
        Graph = $null; Exchange = $null; ExchangeTenantId = $null
        SharePointHost = $null; Sites = @{}; Drives = (New-Object 'System.Collections.Generic.Dictionary[string,object]'); CopyJobs = New-Object System.Collections.ArrayList; Lists = @{}; LastOneDrive = $null; Answer = $null; Born = (Get-DemoNow); Session = [guid]::NewGuid().ToString('N')
    }
    $global:DemoTenant = $t

    $e = [string][char]0xEB; $u = [string][char]0xFC; $a = [string][char]0xE1      # keeps this file pure ASCII
    Add-DemoUser 'admin' 'Dana' 'Whitlock' 'IT manager' 'Information technology' '+1 212 555 0100' 'SPB' 8.2
    # An ordinary person, with an ordinary OneDrive.
    Add-DemoUser 'priya.raman' 'Priya' 'Raman' 'Project accountant' 'Finance' '+1 212 555 0134' 'SPB' 12.4 -Aliases 'p.raman', 'accounts.payable' -Phones 'iPhone 15' -Rules 'Vendor invoices to AP folder', 'Move newsletters'
    # Admin roles, and a hidden rule that copies mail out. The first copy of his OneDrive misses two files.
    Add-DemoUser 'marcus.oyelaran' 'Marcus' 'Oyelaran' 'Field systems engineer' 'Operations' '+1 212 555 0117' 'SPB', 'VISIOCLIENT' 21.7 -Aliases 'marcus.o' -Phones 'Pixel 9', 'iPad Air' -Rules 'Site alerts' -HiddenRules 'Copy everything out'
    # Synced from on-premises Active Directory, with a license from a group: she keeps the group and the license, because sync can undo the conversion. No access to her OneDrive.
    Add-DemoUser 'helen.castellanos' 'Helen' 'Castellanos' 'Office manager' 'Administration' '+1 212 555 0142' @() 17.9 -Aliases 'h.castellanos' -Phones 'iPhone 14' -Rules 'Building notices' -Synced
    # Sign-in already blocked. Never opened his OneDrive, so the first look creates an empty one.
    Add-DemoUser 'tom.birch' 'Tom' 'Birch' 'Estimator' 'Preconstruction' $null 'SPB' 6.3 -Aliases 'tbirch' -Disabled -Office 'New York'
    # Mailbox over 50 GB, and a role she can switch on herself (PIM). In her OneDrive: a file flagged as malware and a very long path.
    Add-DemoUser 'aiko.watanabe' 'Aiko' 'Watanabe' 'HR generalist' 'People' '+1 212 555 0155' 'SPB', 'POWER_BI_PRO' 63.4 -Aliases 'hr', 'careers', 'aiko.w' -Phones 'iPhone 13' -Rules 'Applications', 'Benefits', 'Payroll'
    # More than 100 groups, and a large OneDrive: its files arrive bit by bit, for two minutes.
    Add-DemoUser 'daniel.okafor-lindqvist' 'Daniel' 'Okafor-Lindqvist' 'Senior superintendent, northeast region' 'Operations' '+1 212 555 0163' 'SPB' 44.8 -Aliases 'd.okafor' -Phones 'Galaxy S24' -Rules 'Daily logs'
    # Long names, only owner of a team and of a distribution list. A OneDrive over 100 GB.
    Add-DemoUser 'maximiliana.featherstonehaugh-montgomery' 'Maximiliana' 'Featherstonehaugh-Montgomery' 'Regional marketing and community partnerships lead' 'Marketing and communications' '+1 212 555 0171' 'SPB' 29.6 -Aliases 'max.fm', 'press' -Phones 'iPhone 16 Pro'
    # No mailbox, never had a OneDrive.
    Add-DemoUser 'luis.ortega' 'Luis' 'Ortega' 'Warehouse associate' 'Logistics' '+1 212 555 0128' 'AAD_PREMIUM' 0
    # Offboarded earlier: shared mailbox, no license, and a OneDrive that is locked by now.
    Add-DemoUser 'nora.lindholm' 'Nora' 'Lindholm' 'Receptionist' 'Administration' $null @() 3.1 -Disabled -Shared -Office 'EXD'
    # Accents. Her license comes from a dynamic group, whose rule would drop her when sign-in is blocked (the demo does not act that out). A notebook and shortcuts in her OneDrive.
    Add-DemoUser 'zoe.muller-fernandez' "Zo$e" "M${u}ller-Fern${a}ndez" 'Interior designer' 'Design studio' '+1 212 555 0189' @() 9.5 -Aliases 'zoe' -Phones 'iPhone 15' -Rules 'Showroom'
    # Main license comes from a group. A tiny OneDrive that Microsoft doesn't start with at once, and SharePoint changes the size of his Office files.
    Add-DemoUser 'ben.sato' 'Ben' 'Sato' 'Scheduler' 'Operations' '+1 212 555 0196' 'POWER_BI_PRO' 14.0 -Aliases 'b.sato' -Phones 'Pixel 8'
    # One phone too old for an account-only wipe. The archive already has a folder with her name.
    Add-DemoUser 'carla.jimenez' 'Carla' 'Jimenez' 'Safety coordinator' 'Safety' '+1 212 555 0109' 'SPB' 11.2 -Aliases 'c.jimenez' -Phones 'iPad mini' -OldPhones 'Galaxy S5' -Rules 'Incident reports'

    $all = @('admin', 'priya.raman', 'marcus.oyelaran', 'helen.castellanos', 'aiko.watanabe', 'daniel.okafor-lindqvist', 'maximiliana.featherstonehaugh-montgomery', 'luis.ortega', 'zoe.muller-fernandez', 'ben.sato', 'carla.jimenez')
    Add-DemoGroup 'All company' Team $all 'admin'
    Add-DemoGroup 'Everyone' Distribution @($all | Where-Object { $_ -ne 'luis.ortega' }) 'admin'      # needs an email address
    Add-DemoGroup 'VPN users' Security 'marcus.oyelaran', 'daniel.okafor-lindqvist', 'priya.raman', 'tom.birch' 'admin'
    Add-DemoGroup 'Finance' Team 'priya.raman', 'admin' 'admin', 'priya.raman'
    Add-DemoGroup 'Month-end close' M365 'priya.raman', 'admin' 'admin'
    Add-DemoGroup 'Accounts payable' Distribution 'priya.raman', 'admin' 'priya.raman', 'admin'
    Add-DemoGroup 'Safety alerts' MailSecurity 'priya.raman', 'marcus.oyelaran', 'daniel.okafor-lindqvist', 'carla.jimenez' 'admin'
    Add-DemoGroup 'Operations' Team 'marcus.oyelaran', 'daniel.okafor-lindqvist', 'ben.sato', 'carla.jimenez' 'admin', 'daniel.okafor-lindqvist'
    Add-DemoGroup 'Front desk files' Synced 'helen.castellanos' @()
    Add-DemoGroup 'Preconstruction' Team 'tom.birch', 'admin' 'admin'
    Add-DemoGroup 'People and culture' Team 'aiko.watanabe', 'admin' 'admin'
    Add-DemoGroup 'Community events' Team 'maximiliana.featherstonehaugh-montgomery', 'priya.raman' 'maximiliana.featherstonehaugh-montgomery'
    Add-DemoGroup 'Brand and website refresh, spring program and regional partnerships' Team 'maximiliana.featherstonehaugh-montgomery', 'admin' 'maximiliana.featherstonehaugh-montgomery', 'admin'
    Add-DemoGroup 'Press contacts' Distribution 'maximiliana.featherstonehaugh-montgomery' 'maximiliana.featherstonehaugh-montgomery'
    Add-DemoGroup 'Design studio' Team 'zoe.muller-fernandez', 'admin' 'admin'
    Add-DemoGroup 'Design staff (automatic)' Dynamic 'zoe.muller-fernandez' 'admin' -Rule '(user.department -eq "Design studio") and (user.accountEnabled -eq true)' -Sku 'SPB'
    Add-DemoGroup 'License - Business Premium' Security 'ben.sato', 'helen.castellanos' 'admin' -Sku 'SPB'
    $streets = 'Harbor Street', 'Kingfisher Lane', 'Mill Pond', 'Quarry Road', 'Orchard Hill', 'Ferry Point', 'Lantern Court', 'Cedar Row', 'Station Yard', 'Bayview Terrace', 'Foundry Lofts', 'Juniper Square'
    for ($i = 1; $i -le 108; $i++) {
        $kind = if ($i % 4 -eq 0) { 'Security' } else { 'M365' }
        $owners = if ($i % 27 -eq 0) { @('daniel.okafor-lindqvist', 'admin') } else { @('admin') }
        Add-DemoGroup ('Project {0:000} {1}' -f $i, $streets[$i % $streets.Count]) $kind @('daniel.okafor-lindqvist', 'admin') $owners
    }

    Add-DemoRole 'admin' 'Global Administrator' '/'
    Add-DemoRole 'marcus.oyelaran' 'User Administrator' '/'
    Add-DemoRole 'marcus.oyelaran' 'Exchange Administrator' '/'
    Add-DemoRole 'marcus.oyelaran' 'Helpdesk Administrator' "/administrativeUnits/$(New-DemoGuid 'au-northeast')"

    Add-DemoRole 'aiko.watanabe' 'Helpdesk Administrator' '/' -Eligible

    # Direct app assignments, plus one that everyone in "All company" inherits from the group.
    $apps = [ordered]@{
        'priya.raman' = 'ExpensePoint', 'Ledgerline'; 'marcus.oyelaran' = , 'SiteLog'; 'helen.castellanos' = , 'FrontDesk Visitors'; 'aiko.watanabe' = , 'PeopleHub'; 'daniel.okafor-lindqvist' = 'SiteLog', 'PlanRoom'
        'maximiliana.featherstonehaugh-montgomery' = , 'BrandBox'; 'zoe.muller-fernandez' = , 'PlanRoom'; 'carla.jimenez' = , 'SiteLog'
    }
    foreach ($key in $apps.Keys) { $person = Find-DemoUser $key; foreach ($app in $apps[$key]) { Add-DemoApp $person.id $person.displayName 'User' $app } }
    Add-DemoApp (New-DemoGuid "$Domain|group|All company") 'All company' 'Group' 'Timesheets'

    # Other mailboxes in the tenant, so forwarding to a shared mailbox of the same company resolves.
    foreach ($address in "reception@$Domain", $ForwardTo) {
        if (-not $address -or $address -notlike "*@$Domain" -or (Find-DemoRecipient $address)) { continue }
        $local = ($address -split '@')[0]
        [void]$t.Recipients.Add((New-DemoMailboxRecord (New-DemoGuid "$Domain|shared|$local") $address.ToLowerInvariant() ($local.Substring(0, 1).ToUpperInvariant() + $local.Substring(1)) 'SharedMailbox' 2.2))
    }
    foreach ($name in 'Documents', 'Offboarding', $Library) { if ($name -and $t.Libraries -notcontains $name) { [void]$t.Libraries.Add($name) } }
}

function New-DemoMailboxRecord([string]$Id, [string]$Upn, [string]$DisplayName, [string]$Type, [double]$Gb) {
    $initial = $global:DemoTenant.InitialDomain
    $alias = ($Upn -split '@')[0]
    $addresses = New-Object System.Collections.ArrayList
    [void]$addresses.Add("SPO:SPO_$(New-DemoGuid "$Id|spo")@SPO_$($global:DemoTenant.Id)")
    [void]$addresses.Add("SIP:$Upn")
    if ($Upn -notlike "*@$initial") { [void]$addresses.Add("smtp:$alias@$initial") }
    [void]$addresses.Add("SMTP:$Upn")
    return @{
        ExternalDirectoryObjectId = $Id; UserPrincipalName = $Upn; DisplayName = $DisplayName; Alias = $alias; Name = $Id; RecipientTypeDetails = $Type; PendingType = $null; PendingPolls = 0
        ExchangeGuid = (New-DemoGuid "$Id|exchange"); Guid = (New-DemoGuid "$Id|mailbox"); DistinguishedName = "CN=$Id,OU=$initial,OU=Microsoft Exchange Hosted Organizations,DC=NAMPR01A001,DC=PROD,DC=OUTLOOK,DC=COM"
        EmailAddresses = $addresses; HiddenFromAddressListsEnabled = $false; ForwardingAddress = $null; ForwardingSmtpAddress = $null; DeliverToMailboxAndForward = $false
        SizeGb = $Gb; IsDirSynced = $false; SoftDeleted = $false; Hold = $false; Archive = $false; Rules = (New-Object System.Collections.ArrayList); Devices = (New-Object System.Collections.ArrayList)
        AutoReply = @{ State = 'Disabled'; Audience = 'All'; Internal = ''; External = '' }
    }
}

function Add-DemoUser {
    param([string]$Key, [string]$Given, [string]$Surname, [string]$Job, [string]$Department, $Mobile, [string[]]$Skus, [double]$Gb, [string[]]$Aliases, [string[]]$Phones, [string[]]$OldPhones, [string[]]$Rules, [string[]]$HiddenRules,
        [string]$Office = 'Main office', [switch]$Synced, [switch]$Disabled, [switch]$Shared)
    $t = $global:DemoTenant
    $id = New-DemoGuid "$($t.Domain)|user|$Key"
    $upn = "$Key@$($t.Domain)"
    $t.Users[$id] = @{
        id = $id; userPrincipalName = $upn; displayName = "$Given $Surname"; givenName = $Given; surname = $Surname; jobTitle = $Job; department = $Department; officeLocation = $Office; mobilePhone = $Mobile
        businessPhones = [object[]]@('+1 212 555 0100'); mail = $(if ($Gb -gt 0) { $upn } else { $null }); mailNickname = $Key; accountEnabled = (-not $Disabled); onPremisesSyncEnabled = $(if ($Synced) { $true } else { $null }); userType = 'Member'; usageLocation = 'US'
        preferredLanguage = $null; companyName = $t.Name; createdDateTime = '2023-04-17T14:05:22Z'; signInSessionsValidFromDateTime = '2026-08-02T09:11:40Z'; lastPasswordChangeDateTime = '2026-06-30T13:20:05Z'
        onPremisesImmutableId = $(if ($Synced) { 'c2FtcGxlLWFuY2hvci0wMQ==' } else { $null }); onPremisesDomainName = $(if ($Synced) { "corp.$($t.Domain)" } else { $null }); employeeId = $null; otherMails = [object[]]@()
        '~skus' = (New-Object System.Collections.ArrayList); '~lag' = (New-Object System.Collections.ArrayList); '~password' = $null; '~forceChange' = $null; '~revoked' = 0
    }
    foreach ($s in $Skus) { if ($s) { [void]$t.Users[$id]['~skus'].Add($s) } }
    if ($Gb -le 0) { return }
    $m = New-DemoMailboxRecord $id $upn "$Given $Surname" $(if ($Shared) { 'SharedMailbox' } else { 'UserMailbox' }) $Gb
    $m.IsDirSynced = [bool]$Synced
    foreach ($x in $Aliases) { if ($x) { [void]$m.EmailAddresses.Add("smtp:$x@$($t.Domain)") } }
    [void]$m.Rules.Add((New-DemoRule $id 'Junk E-mail Rule' 0 $true))          # every real mailbox has this hidden one
    $n = 1
    foreach ($x in $Rules) { if ($x) { [void]$m.Rules.Add((New-DemoRule $id $x $n $false)); $n++ } }
    foreach ($x in $HiddenRules) { if ($x) { $r = New-DemoRule $id $x $n $true; $r.ForwardTo = 'marcus.private@mailbox-example.net'; [void]$m.Rules.Add($r); $n++ } }
    foreach ($x in $Phones) { if ($x) { [void]$m.Devices.Add((New-DemoDevice $id $x $false)) } }
    foreach ($x in $OldPhones) { if ($x) { [void]$m.Devices.Add((New-DemoDevice $id $x $true)) } }
    $t.Mailboxes[$id] = $m
}

function New-DemoRule([string]$UserId, [string]$Name, [int]$Priority, [bool]$Hidden) {
    $digits = [System.BitConverter]::ToUInt64(([guid](New-DemoGuid "$UserId|rule|$Name")).ToByteArray(), 0)
    return @{ Name = $Name; RuleIdentity = $digits; Identity = "$UserId\$digits"; Priority = $Priority; Hidden = $Hidden; ForwardTo = $null }
}

function New-DemoDevice([string]$UserId, [string]$Model, [bool]$Old) {
    $g = New-DemoGuid "$UserId|device|$Model"
    $deviceId = ($g -replace '-', '').Substring(0, 26).ToUpperInvariant()
    return @{ Model = $Model; Old = $Old; Guid = $g; DeviceId = $deviceId; Identity = "$UserId\ExchangeActiveSyncDevices\$(if ($Old) { 'SamsungDevice' } else { 'Outlook' })$([char]0xA7)$deviceId"; Status = 'DeviceOk'; Wipe = $null; WipeRequested = $null }
}

function Add-DemoGroup {
    param([string]$Name, [string]$Kind, [string[]]$Members, [string[]]$Owners, [string]$Rule, [string]$Sku)
    $t = $global:DemoTenant
    $id = New-DemoGuid "$($t.Domain)|group|$Name"
    $nick = ($Name -replace '[^A-Za-z0-9]', '').ToLowerInvariant()
    if ($nick.Length -gt 40) { $nick = $nick.Substring(0, 40) }
    $unified = $Kind -eq 'Team' -or $Kind -eq 'M365'
    $mailOn = $unified -or $Kind -eq 'Distribution' -or $Kind -eq 'MailSecurity'
    [object[]]$types = @(); [object[]]$options = @(); [object[]]$addresses = @(); [object[]]$licenses = @()
    if ($unified) { $types += 'Unified' }
    if ($Kind -eq 'Dynamic') { $types += 'DynamicMembership' }
    if ($Kind -eq 'Team') { $options += 'Team' }
    if ($mailOn) { $addresses += "SMTP:$nick@$($t.Domain)" }
    if ($Sku) { $licenses += @{ skuId = $global:DemoSkus[$Sku].Id; disabledPlans = [object[]]@() } }
    $g = @{
        id = $id; displayName = $Name; description = $null; mail = $(if ($mailOn) { "$nick@$($t.Domain)" } else { $null }); mailEnabled = $mailOn; mailNickname = $nick; groupTypes = $types
        securityEnabled = (@('Security', 'MailSecurity', 'Dynamic', 'Synced') -contains $Kind); resourceProvisioningOptions = $options; membershipRule = $(if ($Rule) { $Rule } else { $null }); membershipRuleProcessingState = $(if ($Rule) { 'On' } else { $null })
        onPremisesSyncEnabled = $(if ($Kind -eq 'Synced') { $true } else { $null }); isAssignableToRole = $null; visibility = $(if ($unified) { 'Private' } else { $null }); createdDateTime = '2024-01-09T10:00:00Z'; proxyAddresses = $addresses; assignedLicenses = $licenses
        '~kind' = $Kind; '~sku' = $Sku; '~members' = (New-Object System.Collections.ArrayList); '~owners' = (New-Object System.Collections.ArrayList)
    }
    foreach ($m in $Members) { if ($m) { [void]$g['~members'].Add((New-DemoGuid "$($t.Domain)|user|$m")) } }
    foreach ($o in $Owners) { if ($o) { [void]$g['~owners'].Add((New-DemoGuid "$($t.Domain)|user|$o")) } }
    $t.Groups[$id] = $g
}

function Add-DemoRole([string]$Key, [string]$Role, [string]$Scope, [switch]$Eligible) {
    $person = Find-DemoUser $Key
    $list = if ($Eligible) { 'EligibleRoles' } else { 'RoleAssignments' }
    [void]$global:DemoTenant[$list].Add(@{ id = ((New-DemoGuid "$($person.id)|$Role|$Scope") -replace '-', '') + '-1'; principalId = $person.id; roleDefinitionId = $global:DemoRoles[$Role]; directoryScopeId = $Scope; '~name' = $Role })
}

function Add-DemoApp([string]$PrincipalId, [string]$PrincipalName, [string]$PrincipalType, [string]$App) {
    [void]$global:DemoTenant.AppAssignments.Add(@{
            id = ([System.Convert]::ToBase64String(([guid](New-DemoGuid "$PrincipalId|app|$App")).ToByteArray()) -replace '\+', '-' -replace '/', '_' -replace '=', ''); appRoleId = '00000000-0000-0000-0000-000000000000'; createdDateTime = '2025-02-03T15:42:10Z'
            principalId = $PrincipalId; principalDisplayName = $PrincipalName; principalType = $PrincipalType; resourceId = (New-DemoGuid "app|$App"); resourceDisplayName = $App; deletedDateTime = $null
        })
}

# By object id, UPN or (inside this file) the part before the @.
function Find-DemoUser([string]$Key) {
    $t = $global:DemoTenant
    if ($t.Users.Contains($Key.ToLowerInvariant())) { return $t.Users[$Key.ToLowerInvariant()] }
    foreach ($x in $t.Users.Values) { if ($x.userPrincipalName -eq $Key -or $x.mailNickname -eq $Key) { return $x } }
}

function Get-DemoGroupsOf([string]$UserId, [string]$List = '~members') {
    foreach ($g in $global:DemoTenant.Groups.Values) { if ($g[$List].Contains($UserId)) { $g } }
}

# Licenses: direct ones, the ones that come from groups, and the ones from groups the person just left (Entra takes a while).
function Get-DemoLicenseState($User) {
    foreach ($s in $User['~skus']) { @{ Sku = $s; Group = $null } }
    foreach ($g in @(Get-DemoGroupsOf $User.id)) { if ($g['~sku']) { @{ Sku = $g['~sku']; Group = $g.id } } }
    foreach ($l in @($User['~lag'])) { if ([datetime]::UtcNow -lt $l.Until) { @{ Sku = $l.Sku; Group = $l.Group } } else { $User['~lag'].Remove($l) } }
}

# Losing the last Exchange license disconnects a normal mailbox at once; a shared mailbox stays.
function Update-DemoMailboxState($User) {
    $m = $global:DemoTenant.Mailboxes[$User.id]
    if (-not $m -or $m.SoftDeleted -or $m.RecipientTypeDetails -eq 'SharedMailbox') { return }
    if (@(Get-DemoLicenseState $User | Where-Object { $global:DemoSkus[$_.Sku].Exchange }).Count -eq 0) { $m.SoftDeleted = $true }
}

# ------------------------------------------------------------------------------------------------ OneDrive and SharePoint files

$global:DemoMonitorHost = 'demo.monitor.sharepoint.com'      # two names in front of sharepoint.com: no real tenant can have this address
$global:DemoItemProperties = @('id', 'name', 'description', 'size', 'webUrl', 'eTag', 'cTag', 'createdBy', 'createdDateTime', 'lastModifiedBy', 'lastModifiedDateTime', 'fileSystemInfo', 'parentReference', 'file', 'folder', 'package', 'remoteItem', 'malware', 'deleted', 'root',
    'specialFolder', 'shared', 'sharepointIds', 'image', 'video', 'audio', 'photo', 'location', 'bundle', 'publication', 'searchResult', 'pendingOperations', 'webDavUrl')
$global:DemoDriveProperties = @('id', 'name', 'description', 'driveType', 'webUrl', 'createdBy', 'createdDateTime', 'lastModifiedBy', 'lastModifiedDateTime', 'owner', 'quota', 'system', 'sharePointIds')
$global:DemoSiteProperties = @('id', 'name', 'displayName', 'description', 'webUrl', 'createdDateTime', 'lastModifiedDateTime', 'root', 'siteCollection', 'sharepointIds', 'isPersonalSite')

# The tenant's own clock. Copies go on by it, whatever the engine is doing meanwhile.
function Get-DemoNow { $now = if ($global:DemoControl.ClockStopped) { $global:DemoControl.ClockStopped } else { [datetime]::UtcNow }; return $now.AddSeconds([double]$global:DemoControl.ClockAhead) }
function Format-DemoTime([datetime]$When) { return $When.ToString('s') + 'Z' }      # SharePoint only knows whole seconds
function Join-DemoUrl([string]$Path) { return (@($Path -split '/' | ForEach-Object { [uri]::EscapeDataString($_) }) -join '/') }
function Stop-DemoNoItem { Stop-DemoGraph 404 'itemNotFound' 'The resource could not be found.' }

# What $select leaves over. A forgotten property has to be missing here too.
function Select-DemoFields($Fields, $Query, [string[]]$Known, [string]$Type) {
    if (-not $Query['$select']) { return $Fields }
    $o = [ordered]@{}
    foreach ($n in $Query['$select'] -split ',') {
        $proper = @($Known | Where-Object { $_ -ceq $n.Trim() })[0]
        if (-not $proper) { Stop-DemoGraph 400 'invalidRequest' "Parsing OData Select and Expand failed: Could not find a property named '$n' on type 'microsoft.graph.$Type'." }
        if ($Fields.Contains($proper)) { $o[$proper] = $Fields[$proper] }
    }
    return $o
}

function Get-DemoIdentity([string]$UserId) {
    if ($UserId -eq 'app') { return @{ application = [ordered]@{ id = $global:DemoTenant.Graph.ClientId; displayName = 'M365 Offboarder' } } }
    $u = $global:DemoTenant.Users[$UserId]
    if (-not $u) { return @{ user = @{ displayName = 'System Account' } } }
    return @{ user = [ordered]@{ email = $u.userPrincipalName; id = $u.id; displayName = $u.displayName } }
}
function Get-DemoActor { if ($global:DemoTenant.Graph.AppOnly) { return 'app' } return (Find-DemoUser $global:DemoTenant.Account).id }

# --- sites and drives

# The tenant's SharePoint address is the one in the client's settings. Without one, the first address somebody asks for.
function Set-DemoSharePoint($Settings) {
    foreach ($url in "$($Settings.CopyLibraryUrl)", "$($Settings.SiteUrl)") {
        if ($url.Trim() -notmatch '^https://([^/:]+\.sharepoint\.com)(/(?:sites|teams)/[^/?#]+)?') { continue }
        $siteHost = $Matches[1]; $path = "$($Matches[2])"
        if (-not $global:DemoTenant.SharePointHost -or $url -eq "$($Settings.CopyLibraryUrl)") { $global:DemoTenant.SharePointHost = $siteHost }
        try { [void](Get-DemoLibraries (Get-DemoSite $siteHost ([uri]::UnescapeDataString($path)))) } catch { }      # a run that goes on after a restart asks for its library by id
    }
    # Everybody has a OneDrive except Luis, who has no license for one, and Tom, who never opened his. What is in them: Initialize-DemoDrive.
    foreach ($person in @($global:DemoTenant.Users.Values)) { if ($person.mailNickname -ne 'luis.ortega' -and $person.mailNickname -ne 'tom.birch') { [void](Add-DemoOneDrive $person) } }
}

function Get-DemoSite([string]$SiteHost, [string]$Path) {
    $t = $global:DemoTenant
    $Path = $Path.TrimEnd('/')
    if ($SiteHost -notlike '*.sharepoint.com' -or ($t.SharePointHost -and $SiteHost -ne $t.SharePointHost)) { Stop-DemoGraph 400 'invalidRequest' 'Invalid hostname for this tenancy' }
    if ($Path -match 'missing' -or $Path -notmatch '^(/(sites|teams)/[^/]+)?$') { Stop-DemoGraph 404 'itemNotFound' 'Requested site could not be found' }
    if (-not $t.SharePointHost) { $t.SharePointHost = $SiteHost }
    $web = "https://$SiteHost$Path".ToLowerInvariant()
    if (-not $t.Sites[$web]) { $t.Sites[$web] = @{ Id = "$SiteHost,$(New-DemoGuid "site|$web"),$(New-DemoGuid "web|$web")"; WebUrl = "https://$SiteHost$(Join-DemoUrl $Path)"; Name = $(if ($Path) { ($Path -split '/')[-1] } else { 'Home' }); Key = $web } }
    return $t.Sites[$web]
}

function ConvertTo-DemoSite($Site, $Query) {
    return Select-DemoFields ([ordered]@{ createdDateTime = '2024-02-06T09:30:00Z'; id = $Site.Id; lastModifiedDateTime = '2026-12-21T16:04:11Z'; name = $Site.Name; webUrl = $Site.WebUrl; displayName = $Site.Name; root = @{}; siteCollection = @{ hostname = ($Site.Id -split ',')[0] } }) $Query $global:DemoSiteProperties 'site'
}

function Add-DemoDrive([string]$SiteKey, [string]$SiteId, [string]$Name, [string]$WebUrl, [string]$Owner) {
    $bytes = foreach ($seed in "site|$SiteKey", "web|$SiteKey", "list|$SiteKey|$Name") { ([guid](New-DemoGuid $seed)).ToByteArray() }
    $id = 'b!' + [System.Convert]::ToBase64String([byte[]]$bytes).Replace('+', '-').Replace('/', '_')
    if (-not $global:DemoTenant.Drives.ContainsKey($id)) {
        $root = @{ Id = '01' + (New-DemoGuid "root|$id").Replace('-', '').ToUpperInvariant(); Parent = $null; Name = 'root'; Kind = 'folder'; Size = [long]0; Created = [datetime]'2024-02-06T09:30:00'; Modified = [datetime]'2024-02-06T09:30:00'; By = ''; Seq = 0; Kids = (New-DemoKids) }
        $items = New-Object 'System.Collections.Generic.Dictionary[string,object]'
        $items[$root.Id] = $root
        $global:DemoTenant.Drives[$id] = @{ Id = $id; SiteId = $SiteId; Name = $Name; WebUrl = $WebUrl; Owner = $Owner; Root = $root; Items = $items; Seq = 0; Filled = $false; Copied = $false }
    }
    return $global:DemoTenant.Drives[$id]
}

# The library "Documents" lives at ".../Shared Documents".
function Get-DemoLibraries($Site) {
    $names = if ($global:DemoControl.Libraries) { @($global:DemoControl.Libraries) } else { @($global:DemoTenant.Libraries) }
    foreach ($n in $names) { Add-DemoDrive $Site.Key $Site.Id $n "$($Site.WebUrl)/$([uri]::EscapeDataString($(if ($n -eq 'Documents') { 'Shared Documents' } else { $n })))" '' }
}

function Add-DemoOneDrive($User) {
    $t = $global:DemoTenant
    $siteHost = "$(if ($t.SharePointHost) { $t.SharePointHost } else { $t.InitialDomain })".Split('.')[0] + '-my.sharepoint.com'
    $key = 'personal/' + (("$($User.mailNickname)@$($t.Domain)" -replace '[.@]', '_').ToLowerInvariant())
    return Add-DemoDrive $key "$siteHost,$(New-DemoGuid "site|$key"),$(New-DemoGuid "web|$key")" 'OneDrive' "https://$siteHost/$key/Documents" $User.id
}

# For tests: a person's OneDrive as this file keeps it, by the part of the address before the @, or nothing.
function Get-DemoDriveOf([string]$Key) {
    $user = Find-DemoUser $Key
    foreach ($d in $global:DemoTenant.Drives.Values) { if ($d.Owner -and $d.Owner -eq $user.id) { Initialize-DemoDrive $d; return $d } }
}

# GET /users/{id}/drive. With a license, looking is enough to create an empty OneDrive (Microsoft: only for a signed-in person, not for an app).
function Find-DemoOneDrive($User) {
    Assert-DemoScope 'Files.Read.All', 'Files.ReadWrite.All', 'Sites.Read.All', 'Sites.ReadWrite.All'
    $d = Get-DemoDriveOf $User.id
    if ($d) { return $d }
    if ($global:DemoTenant.Graph.AppOnly -or -not @(Get-DemoLicenseState $User | Where-Object { $global:DemoSkus[$_.Sku].SharePoint })) { Stop-DemoGraph 404 'ResourceNotFound' "User's mysite not found." }
    $d = Add-DemoOneDrive $User
    $d.Filled = $true
    return $d
}

function Open-DemoDrive([string]$Id) {
    if ($Id -cnotmatch '^b![A-Za-z0-9_-]{64}$') { Stop-DemoGraph 400 'invalidRequest' 'The provided drive id appears to be malformed, or does not represent a valid drive.' }
    $d = $null
    if (-not $global:DemoTenant.Drives.TryGetValue($Id, [ref]$d)) { Stop-DemoNoItem }
    if ($d.Owner) {
        $key = $global:DemoTenant.Users[$d.Owner].mailNickname
        if ($global:DemoControl.LockedDrives -contains $key) { Stop-DemoGraph 423 'notAllowed' 'Access to this site has been blocked. Please contact the administrator to resolve this problem.' }
        if (-not $global:DemoTenant.Graph.AppOnly -and $global:DemoControl.NoDriveAccess -contains $key) { Stop-DemoGraph 403 'accessDenied' 'Access denied' }
        $global:DemoTenant.LastOneDrive = $d.Owner
    }
    Initialize-DemoDrive $d
    return $d
}

function ConvertTo-DemoDrive($Drive, $Query) {
    Initialize-DemoDrive $Drive
    $o = [ordered]@{ createdDateTime = '2024-02-06T09:30:00Z'; description = ''; id = $Drive.Id; lastModifiedDateTime = (Format-DemoTime $Drive.Root.Modified); name = $Drive.Name; webUrl = $Drive.WebUrl; driveType = $(if ($Drive.Owner) { 'business' } else { 'documentLibrary' }); createdBy = (Get-DemoIdentity '') }
    $o['owner'] = if ($Drive.Owner) { Get-DemoIdentity $Drive.Owner } else { @{ group = @{ id = (New-DemoGuid "owner|$($Drive.SiteId)"); displayName = 'Archive owners' } } }
    $free = if ($Drive.Owner) { 1TB - $Drive.Root.Size } elseif ($null -ne $global:DemoControl.ArchiveFreeGb) { [long]($global:DemoControl.ArchiveFreeGb * 1GB) }
    if ($null -ne $free) { $o['quota'] = [ordered]@{ deleted = 0; remaining = [long]$free; state = 'normal'; total = [long]($free + $Drive.Root.Size); used = $Drive.Root.Size } }
    return Select-DemoFields $o $Query $global:DemoDriveProperties 'drive'
}

# --- files and folders. Kind: folder, file, notebook (a OneNote notebook) or shortcut (to a folder in somebody else's OneDrive).

function New-DemoKids { return , (New-Object 'System.Collections.Generic.Dictionary[string,object]' ([System.StringComparer]::OrdinalIgnoreCase)) }

function Add-DemoItem($Drive, $Parent, [string]$Name, [string]$Kind, [long]$Size, [datetime]$When, [string]$By, [string]$Id) {
    $Drive.Seq++
    if (-not $Id) {
        $Id = '01' + (New-DemoGuid "$($Drive.Id)|$($Parent.Id)|$Name").Replace('-', '').ToUpperInvariant()
        if ($Drive.Items.ContainsKey($Id)) { $Id = '01' + (New-DemoGuid "$Id|$($Drive.Seq)").Replace('-', '').ToUpperInvariant() }      # the same name again after a delete
    }
    $item = @{ Id = $Id; Parent = $Parent; Name = $Name; Kind = $Kind; Size = [long]0; Created = $When; Modified = $When; By = $By; Seq = $Drive.Seq; Deleted = $false; Malware = $false; Sent = $false; Stuff = $Id; Kids = $null }
    if ($Kind -eq 'folder' -or $Kind -eq 'notebook') { $item.Kids = New-DemoKids }
    $Parent.Kids[$Name] = $item
    $Drive.Items[$Id] = $item
    if ($Size) { Set-DemoSize $item $Size }
    return $item
}

function Set-DemoSize($Item, [long]$Size) {
    $more = $Size - $Item.Size
    for ($x = $Item; $x; $x = $x.Parent) { $x.Size += $more }
}

function Remove-DemoItem($Drive, $Item) {
    foreach ($kid in @($Item.Kids.Values)) { if ($kid) { Remove-DemoItem $Drive $kid } }
    Set-DemoSize $Item 0
    $Drive.Seq++; $Item.Seq = $Drive.Seq; $Item.Deleted = $true
    [void]$Item.Parent.Kids.Remove($Item.Name)
}

function Get-DemoPath($Item) {
    $path = ''
    for ($x = $Item; $x.Parent; $x = $x.Parent) { $path = if ($path) { "$($x.Name)/$path" } else { $x.Name } }
    return $path
}

# A folder by its path, made on the way where it is missing.
function Add-DemoFolder($Drive, [string]$Path) {
    $at = $Drive.Root
    foreach ($n in $Path -split '/') { if ($n) { $at = if ($at.Kids.ContainsKey($n)) { $at.Kids[$n] } else { Add-DemoItem $Drive $at $n 'folder' 0 ([datetime]'2025-03-10T08:15:00') $Drive.Owner } } }
    return $at
}

# $Count files named by $Pattern ({0} is the number), each about $Mb big.
function Add-DemoFiles($Drive, [string]$Path, [string]$Pattern, [double]$Mb, [int]$Count = 1) {
    $folder = Add-DemoFolder $Drive $Path
    for ($i = 1; $i -le $Count; $i++) { [void](Add-DemoItem $Drive $folder ($Pattern -f $i) 'file' ([long]($Mb * 1MB * (0.8 + 0.07 * ($i % 6))) + $(if ($Mb) { 137 * $i })) ([datetime]'2025-04-02T07:40:00').AddHours(29 * $i) $Drive.Owner) }
}

# The files come when somebody opens the drive for the first time: signing in stays fast.
function Initialize-DemoDrive($Drive) {
    if ($Drive.Filled) { return }
    $Drive.Filled = $true
    $t = $global:DemoTenant
    if (-not $Drive.Owner) {
        if ($Drive.Name -ne 'Documents') { return }
        foreach ($name in 'Tonie Example', 'Robin Sample', 'Jordan Placeholder', (Find-DemoUser 'carla.jimenez').displayName) {
            Add-DemoFiles $Drive "$name/Attachments" 'Invoice {0:00}.pdf' 0.4 3
            Add-DemoFiles $Drive $name 'Handover notes.docx' 0.1
        }
        return
    }
    $e = [string][char]0xEB; $u = [string][char]0xFC
    $key = $t.Users[$Drive.Owner].mailNickname
    [void](Add-DemoFolder $Drive 'Attachments')
    [void](Add-DemoFolder $Drive 'Microsoft Teams Chat Files')
    switch ($key) {
        'priya.raman' {
            Add-DemoFiles $Drive 'Attachments' 'Vendor invoice {0:000}.pdf' 0.6 9
            Add-DemoFiles $Drive 'Microsoft Teams Chat Files' 'Receipt photo {0}.jpg' 3.1 6
            Add-DemoFiles $Drive 'Microsoft Teams Chat Files' 'Ledger question {0}.xlsx' 0.3 3
            Add-DemoFiles $Drive 'Recordings' 'Month-end review {0}.mp4' 410 3
            Add-DemoFiles $Drive 'Budget/2026' 'Budget version {0}.xlsx' 1.4 6
            foreach ($month in 'September', 'October', 'November') { Add-DemoFiles $Drive "Month-end/2026/$month" 'Trial balance.xlsx' 0.9; Add-DemoFiles $Drive "Month-end/2026/$month" 'Notes.docx' 0.1 }
            Add-DemoFiles $Drive '' 'Handover notes.docx' 0.2
            Add-DemoFiles $Drive '' 'Forecast #3 & plan 100%.xlsx' 0.7       # characters that have to be encoded in an address
            Add-DemoFiles $Drive '' 'New Text Document.txt' 0                # an empty file
            [void](Add-DemoFolder $Drive 'Pictures/Camera Roll')              # an empty folder
        }
        'marcus.oyelaran' {
            foreach ($site in 'Harbor Street', 'Quarry Road', 'Mill Pond') { Add-DemoFiles $Drive "Projects/$site" 'Cable plan {0:00}.vsdx' 2.2 6; Add-DemoFiles $Drive "Projects/$site/Photos" 'Rack {0:00}.jpg' 4.1 8 }
            Add-DemoFiles $Drive 'Attachments' 'Switch config {0:00}.txt' 0.02 5
            Add-DemoFiles $Drive 'Microsoft Teams Chat Files' 'Floor plan {0}.pdf' 3.4 4
        }
        'daniel.okafor-lindqvist' {
            foreach ($year in 2025, 2026) { foreach ($month in 1..12) { Add-DemoFiles $Drive ('Daily logs/{0}/{0}-{1:00}' -f $year, $month) 'Site log {0:00}.docx' 0.6 28; Add-DemoFiles $Drive ('Daily logs/{0}/{0}-{1:00}/Photos' -f $year, $month) 'Photo {0:000}.jpg' 4.2 17 } }
            Add-DemoFiles $Drive 'Drone footage' 'Flight {0:00}.mp4' 610 40
        }
        'maximiliana.featherstonehaugh-montgomery' {
            Add-DemoFiles $Drive 'Campaign videos/Spring program' 'Raw take {0:00}.mov' 4100 24
            Add-DemoFiles $Drive 'Campaign videos/Community events' 'Interview {0:00}.mov' 3600 12
            Add-DemoFiles $Drive 'Press' 'Press release {0:00}.docx' 0.3 14
        }
        'zoe.muller-fernandez' {
            Add-DemoFiles $Drive 'Showroom' "K${u}che {0}.pdf" 2.7 5
            Add-DemoFiles $Drive 'Attachments' 'Fabric samples {0}.jpg' 5.2 7
            $notebook = Add-DemoItem $Drive (Add-DemoFolder $Drive 'Notebooks') "Zo$e @ Work" 'notebook' 0 ([datetime]'2025-05-06T10:00:00') $Drive.Owner
            foreach ($part in 'Open Notebook.onetoc2', 'Quick Notes.one', 'Showroom ideas.one') { [void](Add-DemoItem $Drive $notebook $part 'file' 412672 ([datetime]'2026-10-14T15:20:00') $Drive.Owner) }
            foreach ($link in '|Supplier drawings', 'Showroom|Floor plans') { $where, $name = $link -split '\|'; [void](Add-DemoItem $Drive (Add-DemoFolder $Drive $where) $name 'shortcut' 0 ([datetime]'2026-03-02T09:00:00') $Drive.Owner) }
        }
        'aiko.watanabe' {
            Add-DemoFiles $Drive 'Applications/2026' 'Application {0:00}.pdf' 1.1 18
            Add-DemoFiles $Drive 'Benefits' 'Benefits overview {0}.pptx' 6.5 3
            Add-DemoFiles $Drive ('Policies/' + ((1..5 | ForEach-Object { "Revision $_ of the handbook for people who start in the field" }) -join '/')) 'Checklist.docx' 0.1      # a path of more than 300 characters
            Add-DemoFiles $Drive 'Attachments' 'Application form (macros).docm' 0.2
            $Drive.Root.Kids['Attachments'].Kids['Application form (macros).docm'].Malware = $true
        }
        'ben.sato' {
            Add-DemoFiles $Drive 'Schedules' 'Week {0:00}.xlsx' 0.5 4
            Add-DemoFiles $Drive 'Attachments' 'Delivery slip {0:00}.pdf' 0.3 8
        }
        default {
            Add-DemoFiles $Drive 'Attachments' 'Document {0:00}.pdf' 0.8 6
            Add-DemoFiles $Drive 'Microsoft Teams Chat Files' 'Image {0}.png' 1.2 4
            Add-DemoFiles $Drive '' 'Notes.docx' 0.1
        }
    }
}

function ConvertTo-DemoDriveItem($Drive, $Item, $Query, [switch]$Delta, [switch]$Stale) {
    $where = [ordered]@{ driveType = $(if ($Drive.Owner) { 'business' } else { 'documentLibrary' }); driveId = $Drive.Id }
    if ($Item.Parent) { $where['id'] = $Item.Parent.Id }
    if ($Item.Parent -and -not $Delta) {       # a list of changes never says the path
        $up = Get-DemoPath $Item.Parent
        $where['name'] = $(if ($up) { $Item.Parent.Name } else { [uri]::UnescapeDataString(($Drive.WebUrl -split '/')[-1]) }); $where['path'] = "/drives/$($Drive.Id)/root:" + $(if ($up) { '/' + (Join-DemoUrl $up) })
    }
    $where['siteId'] = $Drive.SiteId
    $o = [ordered]@{}
    if (-not $Item.Deleted) {
        $path = Get-DemoPath $Item
        $who = Get-DemoIdentity $Item.By
        $o['createdBy'] = $who; $o['createdDateTime'] = Format-DemoTime $Item.Created; $o['eTag'] = "`"{$(New-DemoGuid $Item.Id)},$($Item.Seq)`""; $o['lastModifiedBy'] = $who; $o['lastModifiedDateTime'] = Format-DemoTime $Item.Modified
        if (-not $Delta) { $o['cTag'] = "`"c:{$(New-DemoGuid $Item.Id)},$($Item.Seq)`"" }
        $o['name'] = $Item.Name
        $o['webUrl'] = if ($Item.Kind -eq 'notebook' -or $Item.Name -match '\.(doc|xls|ppt|vsd)[xm]$') { ($Drive.WebUrl -replace '/[^/]+$', '') + "/_layouts/15/Doc.aspx?sourcedoc=%7B$(New-DemoGuid $Item.Id)%7D&file=$([uri]::EscapeDataString($Item.Name))&action=default&mobileredirect=true" } elseif ($path) { "$($Drive.WebUrl)/$(Join-DemoUrl $path)" } else { $Drive.WebUrl }
        $o['fileSystemInfo'] = @{ createdDateTime = Format-DemoTime $Item.Created; lastModifiedDateTime = Format-DemoTime $Item.Modified }
    }
    $o['id'] = $Item.Id; $o['parentReference'] = $where; $o['size'] = $(if ($Stale) { [long]($Item.Size / 2) } else { $Item.Size })
    if (-not $Item.Parent) { $o['root'] = @{} }
    if ($Item.Kind -eq 'folder') { $o['folder'] = @{ childCount = $Item.Kids.Count } }
    elseif ($Item.Kind -eq 'notebook') { $o['package'] = @{ type = 'oneNote' } }
    elseif ($Item.Kind -eq 'shortcut') {
        $far = New-DemoGuid "far|$($Item.Id)"
        $o['remoteItem'] = [ordered]@{ id = '01' + $far.Replace('-', '').ToUpperInvariant(); name = $Item.Name; size = 734003200; folder = @{ childCount = 12 }; webUrl = ($Drive.WebUrl -replace '/personal/.*$', '/personal/somebody_else/Documents/') + [uri]::EscapeDataString($Item.Name); parentReference = @{ driveType = 'business'; driveId = 'b!' + $far.Replace('-', '') * 2; id = '01' + (New-DemoGuid $far).Replace('-', '').ToUpperInvariant() } }
    }
    else {
        $hash = ([guid](New-DemoGuid "$($Item.Stuff)|$($Item.Size)")).ToByteArray()
        $o['file'] = @{ mimeType = $(switch -Regex ($Item.Name) { '\.pdf$' { 'application/pdf'; break } '\.txt$' { 'text/plain'; break } '\.jpg$' { 'image/jpeg'; break } '\.csv$' { 'text/csv'; break } default { 'application/octet-stream' } }); hashes = @{ quickXorHash = [System.Convert]::ToBase64String($hash + $hash[0..3]) } }
    }
    if ($Item.Malware) { $o['malware'] = @{ description = 'Trojan:O97M/DemoFile' } }
    if ($Item.Deleted) { $o['deleted'] = @{ state = 'deleted' } }
    return Select-DemoFields $o $Query $global:DemoItemProperties 'driveItem'
}

# A real copy goes on when the app is closed, but this tenant ends with the engine. So the id of a folder made in an archive says when, for whom and
# under which name, and when a later session asks for that folder, it is back with everything that was copied into it since.
function New-DemoFolderId($Drive, [string]$Name, [datetime]$When) {
    $who = [array]::IndexOf(@($global:DemoTenant.Users.Keys), "$($global:DemoTenant.LastOneDrive)")
    $head = '{0:X2}{1:X8}' -f $(if ($who -ge 0) { $who } else { 255 }), ([System.DateTimeOffset]$When).ToUnixTimeSeconds()
    return "01DE40$head$((New-DemoGuid "$($Drive.Id)|$head|$Name").Replace('-', '').Substring(0, 18))$([System.BitConverter]::ToString([System.Text.Encoding]::UTF8.GetBytes($Name)).Replace('-', ''))".ToUpperInvariant()
}
function Restore-DemoFolder($Drive, [string]$Id) {
    if ($Drive.Owner -or $Id -cnotmatch '^01DE40(([0-9A-F]{2})([0-9A-F]{8}))([0-9A-F]{18})((?:[0-9A-F]{2})+)$') { return }
    $head = $Matches[1]; $who = [System.Convert]::ToInt32($Matches[2], 16); $when = [System.DateTimeOffset]::FromUnixTimeSeconds([System.Convert]::ToInt64($Matches[3], 16)).UtcDateTime; $check = $Matches[4]; $hex = $Matches[5]
    $name = [System.Text.Encoding]::UTF8.GetString([byte[]]@(for ($i = 0; $i -lt $hex.Length; $i += 2) { [System.Convert]::ToByte($hex.Substring($i, 2), 16) }))
    if ($when -gt $global:DemoTenant.Born -or $check -ne (New-DemoGuid "$($Drive.Id)|$head|$name").Replace('-', '').Substring(0, 18) -or $Drive.Root.Kids.ContainsKey($name)) { return }
    $folder = Add-DemoItem $Drive $Drive.Root $name 'folder' 0 $when (Get-DemoActor) $Id
    if ($who -lt $global:DemoTenant.Users.Count) {
        $source = Get-DemoDriveOf @($global:DemoTenant.Users.Keys)[$who]
        if ($source) { [void](New-DemoCopyJob $source $source.Root $true '' $Drive $folder $when.AddSeconds(1)); Update-DemoCopies }
    }
    return $folder
}

function Find-DemoItem($Drive, [string]$Id) {
    if ($Id -eq 'root') { return $Drive.Root }
    $item = $null
    if (-not $Drive.Items.TryGetValue($Id, [ref]$item)) { $item = Restore-DemoFolder $Drive $Id }
    if ($item -and -not $item.Deleted) { return $item }
}

# What SharePoint refuses as a name. "Forms" is taken in every library.
function Test-DemoFileName([string]$Name, [bool]$InRoot) {
    return -not ($Name -match '["*:<>?/\\|\x00-\x1F]|^\s|\s$|\.$|^$|^~\$|_vti_|^(CON|PRN|AUX|NUL|COM\d|LPT\d|\.lock|desktop\.ini)$' -or $Name.Length -gt 255 -or ($InRoot -and $Name -eq 'Forms'))
}

# --- what changed in a drive

function New-DemoLink($Drive, $Query, [string]$Token) {
    $keep = @(foreach ($k in '$select', '$top') { if ($Query[$k]) { "$k=$([uri]::EscapeDataString($Query[$k]))" } })
    return "https://graph.microsoft.com/v1.0/drives/$($Drive.Id)/root/delta?$((@("token=$Token") + $keep) -join '&')"
}

function Get-DemoDelta($Drive, $Query, [string]$Token) {
    $t = $global:DemoTenant
    $size = [int]$global:DemoControl.DrivePageSize
    if ($Query['$top']) { if ($Query['$top'] -notmatch '^([1-9]\d{0,2}|1000)$') { Stop-DemoGraph 400 'invalidRequest' 'Invalid page size.' } $size = [Math]::Min($size, [int]$Query['$top']) }
    $o = [ordered]@{ '@odata.context' = 'https://graph.microsoft.com/v1.0/$metadata#Collection(driveItem)' }
    $list = $null
    if ($Token -eq 'latest') { $list = @{ Drive = $Drive.Id; Seq = $Drive.Seq; Ids = @(); At = 0 } }
    elseif ($Token -like 'p.*') {
        $list = $t.Lists[$Token]
        if (-not $list -or $list.Drive -ne $Drive.Id) { Stop-DemoGraph 400 'invalidRequest' 'The provided token is not valid.' }
    }
    else {
        $since = -1
        if ($Token) {
            $text = try { [System.Text.Encoding]::UTF8.GetString([System.Convert]::FromBase64String($Token.Replace('-', '+').Replace('_', '/'))) } catch { '' }
            if ($text -notmatch '^([^|]+)\|([^|]+)\|(\d+)\|$' -or $Matches[1] -cne $Drive.Id.Substring(40)) { Stop-DemoGraph 400 'invalidRequest' 'The provided token is not valid.' }
            $since = [int]$Matches[3]
            if ($global:DemoControl.DeltaExpired -or $Matches[2] -ne $t.Session) { Stop-DemoGraph 410 'resyncChangesApplyDifferences' 'Resync required. Replace any local items with the server''s version (including deletes) if you''re sure that the service was up to date with your local changes when you last synced.' }
        }
        # What changed, and every folder above it. The first time nothing that is deleted.
        $wanted = New-Object 'System.Collections.Generic.HashSet[string]'
        foreach ($x in $Drive.Items.Values) {
            if ($x.Seq -le $since -or ($since -lt 0 -and $x.Deleted)) { continue }
            for ($up = $x; $up -and $wanted.Add($up.Id); $up = $up.Parent) { }
        }
        # By id, so that a file can come before its folder. Only the root is always first.
        $ids = [string[]]@($wanted); [array]::Sort($ids, [System.StringComparer]::Ordinal)
        if ($ids.Count) { $ids = @($Drive.Root.Id) + @($ids | Where-Object { $_ -ne $Drive.Root.Id }) }
        # In a long list one file comes twice, first as it was a while ago (the last one counts), and the last page is empty.
        if ($ids.Count -gt $size) { $twice = @($ids | Where-Object { $Drive.Items[$_].Kind -eq 'file' })[0]; if ($twice) { $ids = @($ids[0], "*$twice") + $ids[1..($ids.Count - 1)] } }
        $list = @{ Drive = $Drive.Id; Seq = $Drive.Seq; Ids = $ids; At = 0 }
    }
    $end = [Math]::Min($list.Ids.Count, $list.At + $size)
    [object[]]$page = @(for ($i = $list.At; $i -lt $end; $i++) { $id = $list.Ids[$i]; ConvertTo-DemoDriveItem $Drive $Drive.Items[$id.TrimStart('*')] $Query -Delta -Stale:($id[0] -eq '*') })
    if ($list.At + $page.Count -lt $list.Ids.Count -or ($page.Count -and $list.At)) {
        $next = 'p.' + [guid]::NewGuid().ToString('N')
        $t.Lists[$next] = @{ Drive = $Drive.Id; Seq = $list.Seq; Ids = $list.Ids; At = $end }
        $o['@odata.nextLink'] = New-DemoLink $Drive $Query $next
    }
    else { $o['@odata.deltaLink'] = New-DemoLink $Drive $Query ([System.Convert]::ToBase64String([System.Text.Encoding]::UTF8.GetBytes("$($Drive.Id.Substring(40))|$($t.Session)|$($list.Seq)|")).Replace('+', '-').Replace('/', '_')) }
    $o['value'] = $page
    return $o
}

# --- copies

function Start-DemoCopy($Drive, $Item, $Query, $Body) {
    $t = $global:DemoTenant
    $bad = { param([string]$Text) Stop-DemoGraph 400 'invalidRequest' $Text }
    $how = $Query['@microsoft.graph.conflictBehavior']
    if ($null -ne $how -and @('fail', 'replace', 'rename') -cnotcontains $how) { & $bad 'Invalid value for conflictBehavior.' }
    if ($Body -isnot [System.Collections.IDictionary]) { & $bad 'The request body is not valid.' }
    foreach ($k in $Body.Keys) { if (@('parentReference', 'name', 'childrenOnly', 'includeAllVersionHistory') -cnotcontains $k) { & $bad "The parameter '$k' does not exist in method 'copy'." } }
    foreach ($k in 'childrenOnly', 'includeAllVersionHistory') { if ($Body.Contains($k) -and $Body[$k] -isnot [bool]) { & $bad "Cannot convert a value to the expected type 'Edm.Boolean'." } }
    $only = [bool]$Body['childrenOnly']; $name = "$($Body['name'])"
    if (-not $Item.Parent -and -not $only) { & $bad 'Cannot copy the root folder.' }
    if ($only -and $Item.Kind -ne 'folder') { & $bad 'childrenOnly option is not valid for file items.' }
    if ($only -and $name) { & $bad 'Cannot use name parameter alongside childrenOnly.' }
    if ($name -and -not (Test-DemoFileName $name $false)) { & $bad 'The provided name contains characters that are not allowed.' }
    if ($Item.Kind -eq 'shortcut') { Stop-DemoGraph 400 'notSupported' 'Operation not supported.' }
    $to = $Body['parentReference']
    if ($to -isnot [System.Collections.IDictionary] -or -not $to['driveId'] -or -not $to['id']) { & $bad 'The parentReference has to name the driveId and the id of the target folder.' }
    if ($how -and $how -ne 'fail') { throw "Demo mode refuses this copy: '$how' can change files that are already there." }
    if (-not $Drive.Owner) { throw 'Demo mode refuses this copy: it does not come from a OneDrive.' }
    $target = Open-DemoDrive "$($to['driveId'])"
    if ($target.Owner) { throw 'Demo mode refuses this copy: the app must never change a OneDrive.' }
    $folder = Find-DemoItem $target "$($to['id'])"
    if (-not $folder) { Stop-DemoNoItem }
    if ($folder.Kind -ne 'folder') { & $bad 'The target is not a folder.' }
    if ($global:DemoControl.CopyConflictAtOnce -and @($(if ($only) { @($Item.Kids.Keys) } elseif ($name) { $name } else { $Item.Name }) | Where-Object { $folder.Kids.ContainsKey($_) })) { Stop-DemoGraph 409 'nameAlreadyExists' 'Name already exists' }
    $job = New-DemoCopyJob $Drive $Item $only $name $target $folder (Get-DemoNow)
    $t.Answer.Status = 202
    $t.Answer.Location = "https://$global:DemoMonitorHost/_api/v2.0/monitor/$($job.Id)/$($target.Id)*$($folder.Id)"        # without parameters: only such an address is saved
}

# Plans the whole copy: what comes in when. Update-DemoCopies then does what is due.
function New-DemoCopyJob($Drive, $Item, [bool]$Only, [string]$Name, $Target, $Folder, [datetime]$At) {
    $t = $global:DemoTenant; $c = $global:DemoControl
    $key = $t.Users[$Drive.Owner].mailNickname
    $plan = New-Object System.Collections.ArrayList; $errors = New-Object System.Collections.ArrayList
    $whole = $Only -and -not $Item.Parent
    [string[]]$skip = @(if ($whole -and -not $Drive.Copied) { $c.CopyLeavesOut[$key] })
    if ($whole) { $Drive.Copied = $true }
    $room = if ($null -ne $c.ArchiveFreeGb) { [long]($c.ArchiveFreeGb * 1GB) } else { [long]::MaxValue }
    $prefix = [uri]::UnescapeDataString(([uri]$Target.WebUrl).AbsolutePath).Trim('/').Length + 1 + $(if ($Folder.Parent) { (Get-DemoPath $Folder).Length + 1 } else { 0 })
    $bytes = [long]0; $count = 0
    $todo = New-Object System.Collections.Stack
    $first = @(if ($Only) { $Item.Kids.Values | Sort-Object { $_.Name } -Descending } else { $Item })
    foreach ($x in $first) { $todo.Push(@{ From = $x; Into = $null; Path = $(if ($Name) { $Name } else { $x.Name }) }) }
    foreach ($x in @($todo)) { if ($Folder.Kids.ContainsKey($x.Path)) { [void]$errors.Add([ordered]@{ code = 'nameAlreadyExists'; message = 'Name already exists'; target = $x.From.Id }) } }
    if ($errors.Count) { $todo.Clear() }       # one name that is taken stops all of it
    while ($todo.Count) {
        $x = $todo.Pop(); $from = $x.From
        if ($from.Kind -eq 'shortcut' -or $skip -contains $x.Path) { continue }
        if ($from.Malware) { [void]$errors.Add([ordered]@{ code = 'malwareDetected'; message = 'The file is infected and can not be copied.'; target = $from.Id }); continue }
        if ($prefix + $x.Path.Length -gt 400) { [void]$errors.Add([ordered]@{ code = 'invalidRequest'; message = 'The path is too long.'; target = $from.Id }); continue }
        $count++
        if (-not $from.Kids) { $bytes += $from.Size }
        if ($bytes -gt $room) { [void]$errors.Add([ordered]@{ code = 'quotaLimitReached'; message = 'Insufficient Space Available'; target = $from.Id }); break }
        [void]$plan.Add($x)
        if ($from.Kids) { foreach ($kid in @($from.Kids.Values | Sort-Object { $_.Name } -Descending)) { $todo.Push(@{ From = $kid; Into = $from.Id; Path = "$($x.Path)/$($kid.Name)" }) } }
    }
    if ($count -gt 30000 -or $bytes -gt 100GB) { $plan.Clear(); [void]$errors.Add([ordered]@{ code = 'notAllowed'; message = 'The operation exceeds the limit of 30,000 items or 100 GB.' }) }
    $speed = [Math]::Max(0.001, [double]$c.CopySpeed)
    $wait = 1 + $(if ($whole) { [double]$c.CopyWaits[$key] })
    $id = New-DemoGuid "copy|$($Folder.Id)"          # the same after a restart
    if (-not $whole -or @($t.CopyJobs | Where-Object { $_.Id -eq $id })) { $id = New-DemoGuid "copy|$($Folder.Id)|$($t.CopyJobs.Count)|$($At.Ticks)" }
    $job = @{ Id = $id; Drive = $Drive; Target = $Target; Folder = $Folder; Top = $Name; Plan = $plan; Next = 0; Errors = $errors; Made = @{}; By = (Get-DemoActor); Over = $false
        Office = ($c.CopyChangesOffice -contains $key); Begin = $At.AddSeconds($wait / $speed); Seconds = (1 + 0.1 * $plan.Count + 0.5 * $bytes / 1GB) / $speed; Done = $null }
    $job.Done = $job.Begin.AddSeconds($job.Seconds + 0.5 / $speed)
    [void]$t.CopyJobs.Add($job)
    # Somebody else works in the archive at the same time, and shows up in its list of changes.
    if ($whole -and $Target.Root.Kids.ContainsKey('Tonie Example')) {
        $other = $Target.Root.Kids['Tonie Example']
        if ($other.Kids.ContainsKey('Handover notes.docx')) { Remove-DemoItem $Target $other.Kids['Handover notes.docx']; [void](Add-DemoItem $Target $other 'Handover notes, checked.docx' 'file' 98304 $At '') }
    }
    return $job
}

function Get-DemoDue($Job) { return $Job.Begin.AddSeconds($Job.Seconds * ($Job.Next + 1) / $Job.Plan.Count) }

function Update-DemoCopies {
    $now = Get-DemoNow
    $open = @($global:DemoTenant.CopyJobs | Where-Object { -not $_.Over })
    while ($true) {
        # Two copies at the same time get in each other's way, so always the item that is due first.
        $job = $null; $due = $now
        foreach ($j in $open) { if ($j.Next -lt $j.Plan.Count) { $at = Get-DemoDue $j; if ($at -le $due) { $job = $j; $due = $at } } }
        if (-not $job) { break }
        $x = $job.Plan[$job.Next]; $from = $x.From; $job.Next++
        $into = if ($x.Into) { $job.Made[$x.Into] } else { $job.Folder }
        if (-not $into -or $into.Deleted) { continue }
        $name = if ($job.Top -and -not $x.Into) { $job.Top } else { $from.Name }
        if ($into.Kids.ContainsKey($name)) { [void]$job.Errors.Add([ordered]@{ code = 'nameAlreadyExists'; message = 'Name already exists'; target = $from.Id }); $job.Plan.RemoveRange($job.Next, $job.Plan.Count - $job.Next); $job.Done = $due; continue }
        $other = $job.Office -and $from.Name -match '\.(doc|xls|ppt)[xm]$'
        $new = Add-DemoItem $job.Target $into $name $from.Kind $(if ($from.Kids) { 0 } elseif ($other) { $from.Size + 7431 } else { $from.Size }) $due $job.By
        if (-not $other) { $new.Stuff = $from.Stuff }
        $job.Made[$from.Id] = $new
    }
    foreach ($j in $open) { if ($j.Next -ge $j.Plan.Count -and $now -ge $j.Done) { $j.Over = $true } }
}

# The progress of a copy is outside Microsoft Graph and needs no sign-in. Only the made-up address of a pretend copy gets an answer.
function Invoke-RestMethod {
    [CmdletBinding()]
    param([Parameter(Mandatory = $true, Position = 0)][uri]$Uri, [string]$Method = 'Get', [int]$TimeoutSec, [int]$MaximumRedirection, [switch]$UseBasicParsing, [System.Collections.IDictionary]$Headers, [object]$Body, [string]$ContentType, [string]$UserAgent, [switch]$DisableKeepAlive,
        [switch]$UseDefaultCredentials, [pscredential]$Credential, [string]$SessionVariable, [object]$WebSession)
    $fault = Register-DemoCall "Invoke-RestMethod $Uri"
    if (-not $Uri.IsAbsoluteUri -or $Uri.Scheme -ne 'https' -or $Uri.Host -ne $global:DemoMonitorHost -or $Uri.AbsolutePath -notmatch '^/_api/v2\.0/monitor/([0-9a-f-]{36})(?:/([^/*]+)\*([0-9A-F]+))?$' -or $Uri.Query) { throw 'Demo mode never uses the network.' }
    $id = $Matches[1]; $driveId = [string]$Matches[2]; $folderId = $Matches[3]
    if (@('Get', 'Default') -notcontains $Method -or $Body) { throw 'Demo mode only reads the progress address.' }
    $refuse = { param([int]$Status, [string]$Reason) $PSCmdlet.ThrowTerminatingError((New-Object System.Management.Automation.ErrorRecord (New-Object System.Net.WebException "The remote server returned an error: ($Status) $Reason."), 'WebCmdletWebResponseException,Microsoft.PowerShell.Commands.InvokeRestMethodCommand', ([System.Management.Automation.ErrorCategory]::InvalidOperation), $Uri)) }
    Start-DemoDelay
    if ($fault) { if ($fault.Status) { & $refuse $fault.Status $fault.Message } else { throw (New-Object System.Net.WebException $fault.Message) } }
    # A token must not leave Graph, and Microsoft refuses one here.
    if ($global:DemoControl.StatusNeedsSignIn -or $UseDefaultCredentials -or $Credential -or @($Headers.Keys | Where-Object { $_ -eq 'Authorization' -or $_ -eq 'Cookie' })) { & $refuse 401 'Unauthorized' }
    if (-not $global:DemoTenant) { & $refuse 404 'Not Found' }
    Update-DemoCopies
    $job = @($global:DemoTenant.CopyJobs | Where-Object { $_.Id -eq $id })[0]
    if (-not $job -and $global:DemoTenant.Drives.ContainsKey($driveId)) {
        $drive = $global:DemoTenant.Drives[$driveId]
        Initialize-DemoDrive $drive
        [void](Find-DemoItem $drive $folderId)      # from an earlier session
        $job = @($global:DemoTenant.CopyJobs | Where-Object { $_.Id -eq $id })[0]
    }
    $now = Get-DemoNow
    if (-not $job -or $now -gt $job.Done.AddHours(1)) { & $refuse 404 'Not Found' }      # the address does not live long
    $o = [ordered]@{ '@odata.context' = "https://$global:DemoMonitorHost/_api/v2.1/`$metadata#drives('driveId')/operations/`$entity"; id = $job.Id; createdDateTime = '0001-01-01T00:00:00Z'; lastActionDateTime = '0001-01-01T00:00:00Z' }
    if ($job.Over -and $job.Errors.Count) { $o['status'] = 'failed'; $o['error'] = [ordered]@{ message = 'Errors occurred during copy/move operation.'; details = [object[]]@($job.Errors) } }
    else {
        $percent = if ($job.Over) { 100 } elseif ($now -lt $job.Begin) { 0 } else { [Math]::Min(99.0, [Math]::Round(100 * $job.Next / [Math]::Max(1, $job.Plan.Count), 1)) }
        $o['percentageComplete'] = $percent; $o['percentComplete'] = $percent
        if ($job.Over) { $o['resourceId'] = $job.Folder.Id }
        $o['status'] = if ($job.Over) { 'completed' } elseif ($now -lt $job.Begin) { 'notStarted' } else { 'inProgress' }
    }
    return (ConvertFrom-Json (ConvertTo-Json -InputObject $o -Depth 6 -Compress))
}

# --- requests

function Invoke-DemoDriveRoute([string]$Method, [string]$Path, $Query, $Body, [string]$Url, [string]$InputFilePath, [string]$RawBody) {
    $t = $global:DemoTenant
    $unknown = "Demo mode does not know this Graph request: $Method $Url"
    if ($Path -notmatch '^drives/([^/]+)(?:/(root|items/[^/:]+)(.*))?$') { throw $unknown }
    $driveId = [uri]::UnescapeDataString($Matches[1]); $start = [uri]::UnescapeDataString(("$($Matches[2])" -replace '^items/', '')); $rest = "$($Matches[3])"; $inside = ''
    if ($rest -match '^:/(.+?):(/.+)?$') { $inside = $Matches[1]; $rest = "$($Matches[2])" } elseif ($rest -match '^:/(.+)$') { $inside = $Matches[1]; $rest = '' }
    $token = $Query['token']
    if ($rest -match "^/delta\(token='([^']*)'\)$") { $token = [uri]::UnescapeDataString($Matches[1]); $rest = '/delta' }
    $act = "$Method $rest".TrimEnd()
    $allowed = @{ 'GET' = '$select'; 'GET /children' = '$select', '$top', '$skiptoken'; 'GET /delta' = '$select', '$top', 'token'; 'POST /children' = @(); 'POST /copy' = , '@microsoft.graph.conflictBehavior'; 'PUT /content' = @() }[$act]
    if ($null -eq $allowed -or (-not $start -and $act -ne 'GET')) { throw $unknown }
    if ($Method -eq 'GET') { Assert-DemoScope 'Files.Read.All', 'Files.ReadWrite.All', 'Sites.Read.All', 'Sites.ReadWrite.All' } else { Assert-DemoScope 'Files.ReadWrite.All', 'Sites.ReadWrite.All' }
    foreach ($k in $Query.Keys) { if ($allowed -notcontains $k) { Stop-DemoGraph 400 'invalidRequest' "The query option '$k' is not supported here." } }

    $drive = Open-DemoDrive $driveId
    if (-not $start) { return ConvertTo-DemoDrive $drive $Query }
    if ($drive.Owner -and ($act -eq 'POST /children' -or $act -eq 'PUT /content')) { throw 'Demo mode refuses this request: the app must never change a OneDrive.' }
    $item = Find-DemoItem $drive $start
    if (-not $item) { Stop-DemoNoItem }
    $names = @($inside -split '/' | Where-Object { $_ } | ForEach-Object { [uri]::UnescapeDataString($_) })
    $file = $null
    if ($act -eq 'PUT /content') { $file = $names[-1]; $names = @($names | Select-Object -SkipLast 1); if (-not $file) { throw $unknown } }
    foreach ($n in $names) { if (-not $item.Kids -or -not $item.Kids.ContainsKey($n)) { Stop-DemoNoItem } $item = $item.Kids[$n] }

    switch ($act) {
        'GET' { return ConvertTo-DemoDriveItem $drive $item $Query }
        'GET /children' { return New-DemoPage @(if ($item.Kids) { $item.Kids.Values | Sort-Object { $_.Name } | ForEach-Object { ConvertTo-DemoDriveItem $drive $_ $Query } }) $Query $Url 'Collection(driveItem)' $global:DemoControl.DrivePageSize }
        'GET /delta' { if ($item.Parent) { Stop-DemoGraph 400 'invalidRequest' 'The delta of a folder is not supported, only that of the root.' } return Get-DemoDelta $drive $Query $token }
        'POST /copy' { Start-DemoCopy $drive $item $Query $Body; return }
        'POST /children' {
            if (-not $item.Kids) { Stop-DemoGraph 400 'invalidRequest' 'The parent is not a folder.' }
            if ($Body -isnot [System.Collections.IDictionary] -or $Body['folder'] -isnot [System.Collections.IDictionary] -or -not (Test-DemoFileName "$($Body['name'])" (-not $item.Parent))) { Stop-DemoGraph 400 'invalidRequest' 'The provided name is empty or contains characters that are not allowed.' }
            $how = $Body['@microsoft.graph.conflictBehavior']
            if ($null -ne $how -and @('fail', 'replace', 'rename') -cnotcontains $how) { Stop-DemoGraph 400 'invalidRequest' 'Invalid value for conflictBehavior.' }
            $name = $Body['name']; $under = Get-DemoPath $item; if ($under) { $under += '/' }
            $old = $item.Kids[$name]
            if ($old -and $old.Sent -and $t.Folders -notcontains "$driveId|$under$name") { Remove-DemoItem $drive $old; $old = $null }      # a test emptied the list
            if ($old -and $how -eq 'rename') { for ($i = 1; $item.Kids.ContainsKey("$name $i"); $i++) { } $name = "$name $i"; $old = $null }
            if ($old -and ($how -ne 'replace' -or $old.Kind -ne 'folder')) { Stop-DemoGraph 409 'nameAlreadyExists' 'Name already exists' }
            if (-not $old) {
                $now = Get-DemoNow
                $old = Add-DemoItem $drive $item $name 'folder' 0 $now (Get-DemoActor) $(if (-not $item.Parent) { New-DemoFolderId $drive $name $now })
                $old.Sent = $true
                [void]$t.Folders.Add("$driveId|$under$name")
            }
            $t.Answer.Status = 201
            return ConvertTo-DemoDriveItem $drive $old $Query
        }
        'PUT /content' {
            if (-not (Test-DemoFileName $file (-not $item.Parent))) { Stop-DemoGraph 400 'invalidRequest' 'The provided name is empty or contains characters that are not allowed.' }
            $under = Get-DemoPath $item; if ($under) { $under += '/' }
            $text = if ($InputFilePath) { [System.IO.File]::ReadAllText($InputFilePath) } else { $RawBody }
            $t.Files["$under$file"] = $text
            $old = $item.Kids[$file]
            if ($old -and $old.Kids) { Stop-DemoGraph 409 'nameAlreadyExists' 'Name already exists' }
            if ($old) { $drive.Seq++; $old.Seq = $drive.Seq; $old.Modified = Get-DemoNow; Set-DemoSize $old $text.Length } else { $t.Answer.Status = 201; $old = Add-DemoItem $drive $item $file 'file' $text.Length (Get-DemoNow) (Get-DemoActor) }
            return ConvertTo-DemoDriveItem $drive $old $Query
        }
    }
}

# ------------------------------------------------------------------------------------------------ Microsoft Graph

# The client being connected. $Off.Profile is only filled in after the tenant check, so read the request itself: $Cmd and $ArgsJson
# are the parameters of Invoke-OffboardCommand, and PowerShell functions can see the variables of the function that called them.
function Get-DemoClientProfile {
    if ($Cmd -eq 'connect' -and $ArgsJson) { try { $sent = (ConvertFrom-Json $ArgsJson).Profile; if ($sent) { return $sent } } catch { } }
    if ($global:Off) { return $global:Off.Profile }
}

function Connect-MgGraph {
    [CmdletBinding()]
    param([Parameter(Position = 0)][string[]]$Scopes, [string]$ClientId, [string]$TenantId, [string]$CertificateThumbprint, [string]$CertificateSubjectName, [ValidateSet('Process', 'CurrentUser')][string]$ContextScope = 'CurrentUser',
        [string]$Environment, [switch]$UseDeviceCode, [double]$ClientTimeout, [switch]$NoWelcome)
    Start-DemoDelay
    $fault = Register-DemoCall "Connect-MgGraph -TenantId:$TenantId -ClientId:$ClientId -CertificateThumbprint:$CertificateThumbprint -ContextScope:$ContextScope -NoWelcome:$NoWelcome -Scopes:$($Scopes -join ',')"
    if ($fault) { throw $fault.Message }
    $client = Get-DemoClientProfile
    $domain = "$($client.TenantDomain)".Trim().ToLowerInvariant()
    $domain = $domain.Substring($domain.LastIndexOf('@') + 1)
    if (-not $domain -and $TenantId -match '\.') { $domain = $TenantId.ToLowerInvariant() }
    if (-not $domain) { $domain = 'contoso-demo.com' }
    $name = if ($domain -eq 'contoso-demo.com') { 'Contoso Demo Ltd' } elseif ($client.TenantName) { "$($client.TenantName)" } elseif ($client.Name) { "$($client.Name)" } else { $domain }
    $id = "$($client.TenantId)".Trim().ToLowerInvariant()
    if ("$($client.Notes)" -match 'demo:wrong-tenant') { $domain = 'fabrikam-demo.com'; $name = 'Fabrikam Demo Inc'; $id = '' }
    if (-not $id) { $id = New-DemoGuid "tenant|$domain" }
    # Same company again in the same session: keep the changes made so far.
    if (-not $global:DemoTenant -or $global:DemoTenant.Id -ne $id -or $global:DemoTenant.Domain -ne $domain) {
        New-DemoTenant -Domain $domain -TenantId $id -TenantName $name -ForwardTo "$($client.ForwardTo)" -Library "$($client.SharePoint.Library)"
    }
    Set-DemoSharePoint $client.SharePoint
    $appOnly = [bool]$CertificateThumbprint
    if ($appOnly -and (-not $ClientId -or -not $TenantId)) { throw 'Parameter set cannot be resolved using the specified named parameters.' }
    $granted = if ($appOnly) { 'Directory.ReadWrite.All', 'AppRoleAssignment.ReadWrite.All', 'User.EnableDisableAccount.All', 'RoleManagement.ReadWrite.Directory', 'Sites.ReadWrite.All' }
    else { @($Scopes | ForEach-Object { "$_" -split ',' } | ForEach-Object { $_.Trim() } | Where-Object { $_ }) + @('openid', 'profile', 'email', 'User.Read') }
    $granted = @($granted | Where-Object { $global:DemoControl.DenyScopes -notcontains $_ } | Select-Object -Unique)
    $global:DemoTenant.Graph = @{ AppOnly = $appOnly; Scopes = $granted; ClientId = $(if ($ClientId) { $ClientId } else { '14d82eec-204b-4c2f-b7e8-296a70dab67e' }); Thumbprint = $CertificateThumbprint; ContextScope = $ContextScope }
    if (-not $NoWelcome) { 'Welcome to Microsoft Graph!' }
}

function Get-MgRequestContext { [CmdletBinding()] param() return [pscustomobject]@{ ClientTimeout = 300; RetryDelay = 3; MaxRetry = $global:DemoControl.MaxRetry; RetriesTimeLimit = [timespan]::Zero } }
function Set-MgRequestContext {
    [CmdletBinding(SupportsShouldProcess = $true)]
    param([ValidateRange(0, 10)][int]$MaxRetry, [ValidateRange(0, 180)][int]$RetryDelay, [int]$ClientTimeout, [timespan]$RetriesTimeLimit)
    if ($PSBoundParameters.ContainsKey('MaxRetry')) { $global:DemoControl.MaxRetry = $MaxRetry }
    # Like the real one: it drops the connection of the module, and after a sign-in the module can't build a new one.
    if ($global:DemoTenant.Graph) { $global:DemoTenant.Graph.Dropped = $true }
    return Get-MgRequestContext
}

function Get-MgContext {
    [CmdletBinding()] param()
    if (-not $global:DemoTenant -or -not $global:DemoTenant.Graph) { return }
    $g = $global:DemoTenant.Graph
    [pscustomobject]@{
        ClientId = $g.ClientId; TenantId = $global:DemoTenant.Id; Scopes = [string[]]$g.Scopes; AuthType = $(if ($g.AppOnly) { 'AppOnly' } else { 'Delegated' }); TokenCredentialType = $(if ($g.AppOnly) { 'ClientCertificate' } else { 'InteractiveBrowser' })
        CertificateThumbprint = $g.Thumbprint; Account = $(if ($g.AppOnly) { $null } else { $global:DemoTenant.Account }); AppName = 'Microsoft Graph Command Line Tools'; ContextScope = $g.ContextScope; Environment = 'Global'
    }
}

function Disconnect-MgGraph {
    [CmdletBinding()] param()
    [void](Register-DemoCall 'Disconnect-MgGraph')
    if (-not $global:DemoTenant -or -not $global:DemoTenant.Graph) { Write-Error 'No application to sign out from.'; return }
    Get-MgContext
    $global:DemoTenant.Graph = $null
}

$global:DemoUserProperties = @('id', 'userPrincipalName', 'displayName', 'givenName', 'surname', 'jobTitle', 'department', 'officeLocation', 'mobilePhone', 'businessPhones', 'mail', 'mailNickname', 'accountEnabled', 'onPremisesSyncEnabled', 'userType',
    'usageLocation', 'preferredLanguage', 'companyName', 'createdDateTime', 'signInSessionsValidFromDateTime', 'lastPasswordChangeDateTime', 'onPremisesImmutableId', 'onPremisesDomainName', 'employeeId', 'otherMails', 'proxyAddresses', 'assignedLicenses', 'licenseAssignmentStates')
$global:DemoUserDefaults = @('businessPhones', 'displayName', 'givenName', 'id', 'jobTitle', 'mail', 'mobilePhone', 'officeLocation', 'preferredLanguage', 'surname', 'userPrincipalName')
$global:DemoGroupProperties = @('id', 'displayName', 'description', 'mail', 'mailEnabled', 'mailNickname', 'groupTypes', 'securityEnabled', 'resourceProvisioningOptions', 'membershipRule', 'membershipRuleProcessingState', 'onPremisesSyncEnabled',
    'isAssignableToRole', 'visibility', 'createdDateTime', 'proxyAddresses', 'assignedLicenses')

# Raised inside the router, turned into a real-looking ErrorRecord by Invoke-MgGraphRequest.
function Stop-DemoGraph([int]$Status, [string]$Code, [string]$Message, [int]$RetryAfter) {
    $ex = New-Object System.Exception 'demo graph error'
    $ex.Data['DemoStatus'] = $Status; $ex.Data['DemoCode'] = $Code; $ex.Data['DemoMessage'] = $Message; $ex.Data['DemoRetryAfter'] = $RetryAfter
    throw $ex
}
function Stop-DemoNotFound([string]$Id) { Stop-DemoGraph 404 'Request_ResourceNotFound' "Resource '$Id' does not exist or one of its queried reference-property objects are not present." }
function Assert-DemoScope([string[]]$AnyOf) {
    foreach ($s in $AnyOf) { if ($global:DemoTenant.Graph.Scopes -contains $s) { return } }
    Stop-DemoGraph 403 'Authorization_RequestDenied' 'Insufficient privileges to complete the operation.'
}

function Get-DemoUserValue($User, [string]$Property) {
    if ($Property -eq 'proxyAddresses') {
        [object[]]$list = @()
        $m = $global:DemoTenant.Mailboxes[$User.id]
        if ($m -and -not $m.SoftDeleted) { $list = @($m.EmailAddresses) }
        return , $list
    }
    if ($Property -eq 'assignedLicenses') {
        [object[]]$list = @()
        foreach ($s in @(Get-DemoLicenseState $User | ForEach-Object { $_.Sku } | Select-Object -Unique)) { $list += @{ skuId = $global:DemoSkus[$s].Id; disabledPlans = [object[]]@() } }
        return , $list
    }
    if ($Property -eq 'licenseAssignmentStates') {
        [object[]]$list = @()
        foreach ($s in @(Get-DemoLicenseState $User)) { $list += @{ skuId = $global:DemoSkus[$s.Sku].Id; assignedByGroup = $s.Group; state = 'Active'; error = 'None'; disabledPlans = [object[]]@(); lastUpdatedDateTime = '2026-01-12T08:30:00Z' } }
        return , $list
    }
    $v = $User[$Property]
    if ($v -is [array]) { return , $v }
    return $v
}

function Select-DemoProperties($Item, [string]$Kind, $Query, [string]$OdataType) {
    $known = if ($Kind -eq 'user') { $global:DemoUserProperties } else { $global:DemoGroupProperties }
    $names = if ($Query['$select']) { @($Query['$select'] -split ',' | ForEach-Object { $_.Trim() } | Where-Object { $_ }) } elseif ($Kind -eq 'user') { $global:DemoUserDefaults } else { $global:DemoGroupProperties }
    $o = [ordered]@{}
    if ($OdataType) { $o['@odata.type'] = $OdataType }
    foreach ($n in $names) {
        $proper = @($known | Where-Object { $_ -eq $n })[0]
        if (-not $proper) {
            if ($OdataType) { continue }     # a mixed collection ignores properties of its other types
            Stop-DemoGraph 400 'BadRequest' "Parsing OData Select and Expand failed: Could not find a property named '$n' on type 'microsoft.graph.$Kind'."
        }
        if ($Kind -eq 'user') { $o[$proper] = Get-DemoUserValue $Item $proper } else { $o[$proper] = $Item[$proper] }
    }
    return $o
}

# One clause of $filter: eq, ne, in, startsWith, endsWith. Quotes inside a value must be doubled, as in Graph.
function Test-DemoFilterClause($User, [string]$Clause) {
    $c = $Clause.Trim()
    while ($c -match '^\((.*)\)$' -and $c -notmatch '^\([^()]*\)\s+(and|or)\s') { $c = $Matches[1].Trim() }
    if ($c -match "^(startswith|endswith)\(\s*(\w+)\s*,\s*'((?:[^']|'')*)'\s*\)$") {
        $how = $Matches[1]; $probe = $Matches[3] -replace "''", "'"; $value = "$(Get-DemoUserValue $User $Matches[2])"
        if ($how -eq 'startswith') { return $value.StartsWith($probe, [System.StringComparison]::OrdinalIgnoreCase) }
        return $value.EndsWith($probe, [System.StringComparison]::OrdinalIgnoreCase)
    }
    if ($c -match "^(\w+)\s+(eq|ne)\s+'((?:[^']|'')*)'$") {
        $op = $Matches[2]; $probe = $Matches[3] -replace "''", "'"
        return (("$(Get-DemoUserValue $User $Matches[1])" -eq $probe) -eq ($op -eq 'eq'))
    }
    if ($c -match '^(\w+)\s+(eq|ne)\s+(true|false|null)$') {
        $op = $Matches[2]; $literal = $Matches[3]; $v = Get-DemoUserValue $User $Matches[1]
        $same = if ($literal -eq 'null') { $null -eq $v } else { [bool]$v -eq ($literal -eq 'true') }
        return ($same -eq ($op -eq 'eq'))
    }
    if ($c -match "^(\w+)\s+in\s+\((.*)\)$") {
        $list = $Matches[2]; $v = "$(Get-DemoUserValue $User $Matches[1])"
        foreach ($q in [regex]::Matches($list, "'((?:[^']|'')*)'")) { if ($v -eq ($q.Groups[1].Value -replace "''", "'")) { return $true } }
        return $false
    }
    if ($c -match "^proxyAddresses/any\(\s*(\w+)\s*:\s*\1\s+eq\s+'((?:[^']|'')*)'\s*\)$") { $probe = $Matches[2]; return (@(Get-DemoUserValue $User 'proxyAddresses') -contains $probe) }
    Stop-DemoGraph 400 'Request_UnsupportedQuery' "Invalid filter clause: '$Clause'."
}

function Test-DemoFilter($User, [string]$Filter) {
    $outsideQuotes = "(?=(?:[^']*'[^']*')*[^']*$)"
    foreach ($or in [regex]::Split($Filter, "\s+or\s+$outsideQuotes")) {
        $ok = $true
        foreach ($and in [regex]::Split($or, "\s+and\s+$outsideQuotes")) { if (-not (Test-DemoFilterClause $User $and)) { $ok = $false; break } }
        if ($ok) { return $true }
    }
    return $false
}

# $search="displayName:pri" OR "mail:pri": every word typed must start a word of the display name; other properties use starts-with.
function Test-DemoSearch($User, [string]$Search) {
    $clauses = [regex]::Matches($Search, '"((?:[^"\\]|\\.)*)"')
    if ($clauses.Count -eq 0) { Stop-DemoGraph 400 'Request_BadRequest' "Syntax error: character ':' is not valid in '$Search'." }
    foreach ($c in $clauses) {
        $property, $value = ($c.Groups[1].Value -replace '\\(.)', '$1') -split ':', 2
        if ($null -eq $value) { Stop-DemoGraph 400 'Request_BadRequest' "Invalid `$search clause '$($c.Value)'." }
        $have = "$(Get-DemoUserValue $User $property)"
        if ($property -eq 'displayName') {
            $words = @($have -split "[\s\-.,'@]+" | Where-Object { $_ })
            $typed = @($value -split "[\s\-.,'@]+" | Where-Object { $_ })
            $hit = $typed.Count -gt 0
            foreach ($w in $typed) { if (-not @($words | Where-Object { $_.StartsWith($w, [System.StringComparison]::OrdinalIgnoreCase) })) { $hit = $false } }
            if ($hit) { return $true }
        }
        elseif ($value -and $have.StartsWith($value, [System.StringComparison]::OrdinalIgnoreCase)) { return $true }
    }
    return $false
}

function New-DemoPage($Items, $Query, [string]$Url, [string]$Context, [int]$Size = $global:DemoControl.PageSize) {
    $list = @($Items)
    $top = 0
    if ($Query['$top']) {
        $top = [int]$Query['$top']
        $most = if ($Context -eq 'Collection(driveItem)') { 1000 } else { 999 }
        if ($top -lt 1 -or $top -gt $most) { Stop-DemoGraph 400 'Request_UnsupportedQuery' "Invalid page size specified: '$top'. Must be between 1 and $most inclusive." }
    }
    if ($top -gt 0 -and $top -lt $size) { $size = $top }
    $skip = 0
    if ($Query['$skiptoken']) {
        if ($Query['$skiptoken'] -notmatch '^RFNwdAIAAQ-(\d+)$') { Stop-DemoGraph 400 'Directory_ExpiredPageToken' 'The specified page token value has expired and can no longer be included in your request.' }
        $skip = [int]$Matches[1]
    }
    $o = [ordered]@{ '@odata.context' = "https://graph.microsoft.com/v1.0/`$metadata#$Context" }
    if ($Query['$count'] -eq 'true') { $o['@odata.count'] = $list.Count }
    if ($skip + $size -lt $list.Count) {
        $clean = ($Url -replace '(\$|%24)skiptoken=[^&]*&?', '').TrimEnd('?', '&')
        $o['@odata.nextLink'] = $clean + $(if ($clean.Contains('?')) { '&' } else { '?' }) + '$skiptoken=RFNwdAIAAQ-' + ($skip + $size)
    }
    [object[]]$page = @($list | Select-Object -Skip $skip -First $size)
    $o['value'] = $page
    return $o
}

function Get-DemoRoleObject($Assignment) {
    [ordered]@{ '@odata.type' = '#microsoft.graph.directoryRole'; id = (New-DemoGuid "directoryRole|$($Assignment.roleDefinitionId)"); displayName = $Assignment['~name']; description = $null; roleTemplateId = $Assignment.roleDefinitionId }
}

function Invoke-DemoGraphRoute([string]$Method, [uri]$Uri, $Query, $Body, $Headers, [string]$InputFilePath, [string]$RawBody) {
    $t = $global:DemoTenant
    if ($Uri.AbsolutePath -notmatch '^/v1\.0/(.+)$') { Stop-DemoGraph 400 'BadRequest' "Invalid version: $($Uri.AbsolutePath)" }
    $path = $Matches[1].TrimEnd('/')
    $url = $Uri.AbsoluteUri
    $eventual = "$($Headers['ConsistencyLevel'])" -eq 'eventual'

    switch -Regex ("$Method $path") {
        '^GET organization$' {
            [object[]]$domains = @(@{ name = $t.InitialDomain; isDefault = ($t.Domain -eq $t.InitialDomain); isInitial = $true; type = 'Managed'; capabilities = 'Email, OfficeCommunicationsOnline' })
            if ($t.Domain -ne $t.InitialDomain) { $domains += @{ name = $t.Domain; isDefault = $true; isInitial = $false; type = 'Managed'; capabilities = 'Email, OfficeCommunicationsOnline' } }
            return New-DemoPage @(@{ id = $t.Id; displayName = $t.Name; verifiedDomains = $domains; countryLetterCode = 'US' }) $Query $url 'organization'
        }
        '^GET domains$' {
            $list = @(@{ id = $t.InitialDomain; isInitial = $true; isDefault = ($t.Domain -eq $t.InitialDomain); isVerified = $true })
            if ($t.Domain -ne $t.InitialDomain) { $list += @{ id = $t.Domain; isInitial = $false; isDefault = $true; isVerified = $true } }
            return New-DemoPage $list $Query $url 'domains'
        }
        '^GET me$' {
            if ($t.Graph.AppOnly) { Stop-DemoGraph 400 'BadRequest' '/me request is only valid with delegated authentication flow.' }
            return Select-DemoProperties (Find-DemoUser $t.Account) 'user' $Query
        }
        '^GET users$' {
            $list = @($t.Users.Values)
            if ($Query['$search']) {
                if (-not $eventual) { Stop-DemoGraph 400 'Request_UnsupportedQuery' "Request with `$search query parameter only works through MSGraph with a special request header: 'ConsistencyLevel: eventual'" }
                $list = @($list | Where-Object { Test-DemoSearch $_ $Query['$search'] })
            }
            if ($Query['$filter']) {
                if (-not $eventual -and ($Query['$filter'] -match 'endswith\(|\sne\s' -or $Query['$orderby'])) { Stop-DemoGraph 400 'Request_UnsupportedQuery' 'Unsupported or invalid query filter clause specified.' }
                $list = @($list | Where-Object { Test-DemoFilter $_ $Query['$filter'] })
            }
            if ($Query['$orderby']) { $by = ($Query['$orderby'] -split '\s')[0]; $list = @($list | Sort-Object { "$($_[$by])" }) }
            return New-DemoPage @($list | ForEach-Object { Select-DemoProperties $_ 'user' $Query }) $Query $url 'users'
        }
        '^GET subscribedSkus$' {
            return New-DemoPage @($global:DemoSkus.Keys | Sort-Object | ForEach-Object { @{ id = "$($t.Id)_$($global:DemoSkus[$_].Id)"; skuId = $global:DemoSkus[$_].Id; skuPartNumber = $_; capabilityStatus = 'Enabled'; consumedUnits = 11; prepaidUnits = @{ enabled = 25; suspended = 0; warning = 0 } } }) $Query $url 'subscribedSkus'
        }
        '^GET roleManagement/directory/roleEligibilityScheduleInstances$' {
            if (-not $global:DemoControl.PimLicensed) { Stop-DemoGraph 400 'AadPremiumLicenseRequired' 'The tenant needs to have Microsoft Entra ID P2 or Microsoft Entra ID Governance license.' }
            Assert-DemoScope 'RoleManagement.ReadWrite.Directory', 'RoleManagement.Read.Directory', 'RoleEligibilitySchedule.Read.Directory'
            if ($Query['$filter'] -notmatch "^\s*principalId eq '([^']+)'\s*$") { Stop-DemoGraph 400 'Request_BadRequest' 'The filter must name a principalId.' }
            $who = $Matches[1]
            $list = foreach ($r in $t.EligibleRoles) {
                if ($r.principalId -ne $who) { continue }
                $o = [ordered]@{ id = "$($r.id)-e"; principalId = $r.principalId; roleDefinitionId = $r.roleDefinitionId; directoryScopeId = $r.directoryScopeId; appScopeId = $null; startDateTime = '2026-01-05T09:00:00Z'; endDateTime = $null; memberType = 'Direct'; roleEligibilityScheduleId = (New-DemoGuid "$($r.id)|schedule") }
                if ($Query['$expand'] -match 'roleDefinition') { $o['roleDefinition'] = @{ id = $r.roleDefinitionId; displayName = $r['~name']; description = $null; isBuiltIn = $true } }
                $o
            }
            return New-DemoPage @($list) $Query $url 'roleManagement/directory/roleEligibilityScheduleInstances'
        }
        '^GET roleManagement/directory/roleAssignments$' {
            if ($Query['$filter'] -notmatch "^\s*principalId eq '([^']+)'\s*$") { Stop-DemoGraph 400 'Request_BadRequest' 'The filter for roleAssignments must name a principalId or a roleDefinitionId.' }
            $who = $Matches[1]
            $list = foreach ($r in $t.RoleAssignments) {
                if ($r.principalId -ne $who) { continue }
                $o = [ordered]@{ id = $r.id; principalId = $r.principalId; directoryScopeId = $r.directoryScopeId; roleDefinitionId = $r.roleDefinitionId }
                if ($Query['$expand'] -match 'roleDefinition') { $o['roleDefinition'] = @{ id = $r.roleDefinitionId; displayName = $r['~name']; description = $null; isBuiltIn = $true } }
                $o
            }
            return New-DemoPage @($list) $Query $url 'roleManagement/directory/roleAssignments'
        }
        '^GET roleManagement/directory/roleDefinitions/([^/]+)$' {
            $id = $Matches[1]
            foreach ($n in $global:DemoRoles.Keys) { if ($global:DemoRoles[$n] -eq $id) { return [ordered]@{ id = $id; displayName = $n; isBuiltIn = $true } } }
            Stop-DemoNotFound $id
        }
        '^DELETE roleManagement/directory/roleAssignments/([^/]+)$' {
            $id = [uri]::UnescapeDataString($Matches[1])
            Assert-DemoScope 'RoleManagement.ReadWrite.Directory'
            $r = @($t.RoleAssignments | Where-Object { $_.id -eq $id })[0]
            if (-not $r) { Stop-DemoNotFound $id }
            $t.RoleAssignments.Remove($r)
            return
        }
        '^(GET|DELETE) groups/([^/]+)(?:/(members|owners)(?:/([^/]+)/\$ref)?)?$' {
            $verb = $Matches[1]; $id = [uri]::UnescapeDataString($Matches[2]); $list = $Matches[3]; $who = [uri]::UnescapeDataString("$($Matches[4])").ToLowerInvariant()
            $g = $t.Groups[$id]
            if (-not $g) { Stop-DemoNotFound $id }
            if ($verb -eq 'GET' -and -not $list) {
                $o = Select-DemoProperties $g 'group' $Query
                if ($Query['$expand'] -match '^(members|owners)') { $part = $Matches[1]; [object[]]$people = @($g["~$part"] | ForEach-Object { Select-DemoProperties $t.Users[$_] 'user' @{} '#microsoft.graph.user' }); $o[$part] = $people }
                return $o
            }
            if ($verb -eq 'GET' -and -not $who) { return New-DemoPage @($g["~$list"] | ForEach-Object { Select-DemoProperties $t.Users[$_] 'user' $Query '#microsoft.graph.user' }) $Query $url 'directoryObjects' }
            if ($verb -eq 'GET' -or -not $list -or -not $who) { break }
            Assert-DemoScope 'Directory.ReadWrite.All', 'GroupMember.ReadWrite.All', 'Group.ReadWrite.All'
            if ($g.onPremisesSyncEnabled) { Stop-DemoGraph 400 'Request_BadRequest' 'Unable to update the specified properties for on-premises mastered Directory Sync objects or objects currently undergoing migration.' }
            if ($g['~kind'] -eq 'Distribution' -or $g['~kind'] -eq 'MailSecurity') { Stop-DemoGraph 400 'Request_BadRequest' 'Cannot Update a mail-enabled security groups and or distribution list.' }
            if ($list -eq 'members' -and $g['~kind'] -eq 'Dynamic') { Stop-DemoGraph 400 'Request_BadRequest' 'Cannot update members of a group with a dynamic membership rule.' }
            if (-not $g["~$list"].Contains($who)) { Stop-DemoNotFound $who }
            if ($list -eq 'owners' -and $g['~owners'].Count -eq 1) { Stop-DemoGraph 400 'Request_BadRequest' 'The group must have at least one owner, hence this owner cannot be removed.' }
            $g["~$list"].Remove($who)
            if ($list -eq 'members' -and $g['~sku'] -and $t.Users.Contains($who)) {
                [void]$t.Users[$who]['~lag'].Add(@{ Sku = $g['~sku']; Group = $g.id; Until = [datetime]::UtcNow.AddSeconds($global:DemoControl.GroupLicenseLag) })
                Update-DemoMailboxState $t.Users[$who]
            }
            return
        }
        '^(\w+) users/([^/]+)(?:/(.+))?$' {
            $verb = $Matches[1]; $who = [uri]::UnescapeDataString($Matches[2]); $rest = "$($Matches[3])"
            $user = Find-DemoUser $who
            if (-not $user -or ($who -notmatch '@' -and $user.id -ne $who)) { Stop-DemoNotFound $who }
            if ($verb -eq 'GET' -and -not $rest) { return Select-DemoProperties $user 'user' $Query }
            if ($verb -eq 'PATCH' -and -not $rest) { Set-DemoUser $user $Body; return }
            if ($Method -eq 'GET' -and $rest -eq 'drives') { return New-DemoPage @(ConvertTo-DemoDrive (Open-DemoDrive (Find-DemoOneDrive $user).Id) $Query) $Query $url 'drives' }
            if ($rest -match '^drive(/.+)?$') { $more = "$($Matches[1])"; return Invoke-DemoDriveRoute $Method "drives/$((Find-DemoOneDrive $user).Id)$more" $Query $Body $url $InputFilePath $RawBody }
            if ($verb -eq 'GET' -and $rest -match '^(memberOf|transitiveMemberOf|ownedObjects)(?:/microsoft\.graph\.(group|directoryRole|administrativeUnit))?$') {
                $owned = $Matches[1] -eq 'ownedObjects'; $cast = "$($Matches[2])"
                $list = @()
                if (-not $cast -or $cast -eq 'group') {
                    # Graph does not list Exchange distribution groups among owned objects.
                    $groups = if ($owned) { @(Get-DemoGroupsOf $user.id '~owners' | Where-Object { $_['~kind'] -ne 'Distribution' -and $_['~kind'] -ne 'MailSecurity' }) } else { @(Get-DemoGroupsOf $user.id) }
                    $list += @($groups | ForEach-Object { Select-DemoProperties $_ 'group' $Query '#microsoft.graph.group' })
                }
                if (-not $owned -and (-not $cast -or $cast -eq 'directoryRole')) { $list += @($t.RoleAssignments | Where-Object { $_.principalId -eq $user.id -and $_.directoryScopeId -eq '/' } | ForEach-Object { Get-DemoRoleObject $_ }) }
                if (-not $owned -and (-not $cast -or $cast -eq 'administrativeUnit') -and $user.department -eq 'Operations') { $list += [ordered]@{ '@odata.type' = '#microsoft.graph.administrativeUnit'; id = (New-DemoGuid 'au-northeast'); displayName = 'Northeast region' } }
                if ($owned -and -not $cast -and $user.mailNickname -eq 'daniel.okafor-lindqvist') { $list += [ordered]@{ '@odata.type' = '#microsoft.graph.application'; id = (New-DemoGuid 'app-registration'); displayName = 'Drone photo import' } }
                if ($cast) { foreach ($o in $list) { $o.Remove('@odata.type') } }
                return New-DemoPage $list $Query $url 'directoryObjects'
            }
            if ($verb -eq 'GET' -and $rest -eq 'licenseDetails') {
                $list = foreach ($s in @(Get-DemoLicenseState $user | ForEach-Object { $_.Sku } | Select-Object -Unique)) {
                    [object[]]$plans = @(@{ servicePlanId = (New-DemoGuid "plan|$s"); servicePlanName = $s; provisioningStatus = 'Success'; appliesTo = 'User' })
                    if ($global:DemoSkus[$s].Exchange) { $plans += @{ servicePlanId = '9aaf7827-d63c-4b61-89c3-182f06f82e5c'; servicePlanName = 'EXCHANGE_S_STANDARD'; provisioningStatus = 'Success'; appliesTo = 'User' } }
                    if ($global:DemoSkus[$s].SharePoint) { $plans += @{ servicePlanId = 'c7699d2e-19aa-44de-8edf-1736da088ca1'; servicePlanName = 'SHAREPOINTSTANDARD'; provisioningStatus = 'Success'; appliesTo = 'User' } }
                    @{ id = (New-DemoGuid "$($user.id)|$s"); skuId = $global:DemoSkus[$s].Id; skuPartNumber = $s; servicePlans = $plans }
                }
                return New-DemoPage @($list) $Query $url 'licenseDetails'
            }
            if ($verb -eq 'GET' -and $rest -eq 'appRoleAssignments') {
                # The person's own assignments AND the ones inherited from their groups, exactly like Graph.
                $principals = @($user.id) + @(Get-DemoGroupsOf $user.id | ForEach-Object { $_.id })
                return New-DemoPage @($t.AppAssignments | Where-Object { $principals -contains $_.principalId }) $Query $url 'appRoleAssignments'
            }
            if ($verb -eq 'DELETE' -and $rest -match '^appRoleAssignments/([^/]+)$') {
                $id = [uri]::UnescapeDataString($Matches[1])
                Assert-DemoScope 'AppRoleAssignment.ReadWrite.All'
                $x = @($t.AppAssignments | Where-Object { $_.id -ceq $id })[0]
                if (-not $x) { Stop-DemoNotFound $id }
                if ($x.principalId -ne $user.id) { Stop-DemoGraph 400 'Request_BadRequest' 'The assignment belongs to a group and cannot be removed from the user.' }
                $t.AppAssignments.Remove($x)
                return
            }
            if ($verb -eq 'POST' -and $rest -eq 'assignLicense') { Set-DemoLicense $user $Body; return Select-DemoProperties $user 'user' @{} }
            if ($verb -eq 'POST' -and ($rest -eq 'revokeSignInSessions' -or $rest -eq 'microsoft.graph.revokeSignInSessions')) {
                $user['~revoked']++
                $user.signInSessionsValidFromDateTime = [datetime]::UtcNow.ToString('yyyy-MM-ddTHH:mm:ssZ')
                return @{ '@odata.context' = 'https://graph.microsoft.com/v1.0/$metadata#Edm.Boolean'; value = $true }
            }
        }
        '^GET sites/([^/:,]+)(?::(/[^:]*):?)?$' {
            Assert-DemoScope 'Sites.ReadWrite.All', 'Sites.Read.All'
            return ConvertTo-DemoSite (Get-DemoSite $Matches[1] ([uri]::UnescapeDataString("$($Matches[2])"))) $Query
        }
        '^GET sites/([^/:,]+,[^/:,]+,[^/:,]+)(?:/(drives?))?$' {
            $id = $Matches[1]; $part = "$($Matches[2])"
            Assert-DemoScope 'Sites.ReadWrite.All', 'Sites.Read.All'
            $site = @($t.Sites.Values | Where-Object { $_.Id -eq $id })[0]
            if (-not $site) { Stop-DemoGraph 404 'itemNotFound' 'Requested site could not be found' }
            if (-not $part) { return ConvertTo-DemoSite $site $Query }
            $list = @(Get-DemoLibraries $site | ForEach-Object { ConvertTo-DemoDrive $_ $Query })
            if ($part -eq 'drive') { return $list[0] }
            return New-DemoPage $list $Query $url 'drives'
        }
        '^\w+ drives/' { return Invoke-DemoDriveRoute $Method $path $Query $Body $url $InputFilePath $RawBody }
    }
    throw "Demo mode does not know this Graph request: $Method $url"
}

function Set-DemoUser($User, $Body) {
    if ($Body -isnot [System.Collections.IDictionary] -or $Body.Count -eq 0) { Stop-DemoGraph 400 'Request_BadRequest' 'Empty Payload. JSON content expected.' }
    $writable = 'accountEnabled', 'officeLocation', 'mobilePhone', 'passwordProfile', 'jobTitle', 'department', 'displayName', 'givenName', 'surname', 'companyName', 'usageLocation', 'businessPhones'
    foreach ($k in $Body.Keys) {
        if ($writable -notcontains $k) { Stop-DemoGraph 400 'Request_BadRequest' "Property '$k' is read-only and cannot be set, or does not exist." }
        if ($k -ne 'usageLocation' -and $k -ne 'accountEnabled' -and $User.onPremisesSyncEnabled) { Stop-DemoGraph 400 'Request_BadRequest' 'Unable to update the specified properties for on-premises mastered Directory Sync objects or objects currently undergoing migration.' }
    }
    Assert-DemoScope 'Directory.ReadWrite.All', 'User.ReadWrite.All'
    foreach ($k in @($Body.Keys)) {
        $v = $Body[$k]
        if ($k -eq 'accountEnabled' -and $v -isnot [bool]) { Stop-DemoGraph 400 'Request_BadRequest' "Cannot convert the literal '$v' to the expected type 'Edm.Boolean'." }
        if ($k -ne 'passwordProfile') { $User[$k] = $v; continue }
        $password = $v['password']
        if ($password -isnot [string]) { Stop-DemoGraph 400 'Request_BadRequest' "A value was encountered that has a type name that is incompatible with the metadata. Expected 'Edm.String'." }
        $classes = @('[a-z]', '[A-Z]', '[0-9]', '[^a-zA-Z0-9]' | Where-Object { $password -cmatch $_ }).Count
        if ($password.Length -lt 8 -or $password.Length -gt 256 -or $classes -lt 3) { Stop-DemoGraph 400 'Request_BadRequest' 'The specified password does not comply with password complexity requirements. Please provide a different password.' }
        $User['~password'] = $password
        $User['~forceChange'] = $v['forceChangePasswordNextSignIn']
        $User.lastPasswordChangeDateTime = [datetime]::UtcNow.ToString('yyyy-MM-ddTHH:mm:ssZ')
    }
}

function Set-DemoLicense($User, $Body) {
    if ($Body -isnot [System.Collections.IDictionary] -or $Body['addLicenses'] -isnot [array] -or $Body['removeLicenses'] -isnot [array]) { Stop-DemoGraph 400 'Request_BadRequest' "One or more parameters of the operation 'assignLicense' are missing from the request payload. The missing parameters are: addLicenses, removeLicenses." }
    Assert-DemoScope 'Directory.ReadWrite.All', 'User.ReadWrite.All', 'LicenseAssignment.ReadWrite.All'
    $names = foreach ($id in $Body['removeLicenses']) {
        $name = @($global:DemoSkus.Keys | Where-Object { $global:DemoSkus[$_].Id -eq $id })[0]
        if (-not $name) { Stop-DemoGraph 400 'Request_BadRequest' "License $id does not correspond to a valid company License." }
        if ($User['~skus'] -notcontains $name) {
            if (@(Get-DemoLicenseState $User | Where-Object { $_.Sku -eq $name })) { Stop-DemoGraph 400 'Request_BadRequest' 'User license is inherited from a group membership and it cannot be removed directly from the user.' }
            Stop-DemoGraph 400 'Request_BadRequest' 'User does not have a corresponding license.'
        }
        $name
    }
    foreach ($n in $names) { $User['~skus'].Remove($n) }
    Update-DemoMailboxState $User
}

# The real module writes a SecureString into the JSON as this text, which is how script v3 set everyone's password to it.
function Convert-DemoSecureString($Value) {
    if ($Value -is [securestring]) { return 'System.Security.SecureString' }
    if ($Value -is [System.Collections.IDictionary]) { $o = [ordered]@{}; foreach ($k in $Value.Keys) { $o["$k"] = Convert-DemoSecureString $Value[$k] }; return $o }
    if ($Value -is [System.Collections.IList]) { [object[]]$list = @(); foreach ($v in $Value) { $list += , (Convert-DemoSecureString $v) }; return , $list }
    return $Value
}

function Invoke-MgGraphRequest {
    [CmdletBinding()]
    param([Parameter(Position = 0)][ValidateSet('GET', 'POST', 'PUT', 'PATCH', 'DELETE')][string]$Method = 'GET', [Parameter(Mandatory = $true, Position = 1)][uri]$Uri, [object]$Body,
        [System.Collections.IDictionary]$Headers, [string]$OutputFilePath, [switch]$InferOutputFileName, [string]$InputFilePath, [switch]$PassThru, [switch]$SkipHeaderValidation, [string]$ContentType, [string]$SessionVariable,
        [Alias('RHV')][string]$ResponseHeadersVariable, [string]$StatusCodeVariable, [switch]$SkipHttpErrorCheck, [string]$UserAgent, [ValidateSet('HashTable', 'PSObject', 'Json', 'HttpResponseMessage')][string]$OutputType = 'HashTable')
    if (-not $global:DemoTenant -or -not $global:DemoTenant.Graph) { throw 'Authentication needed. Please call Connect-MgGraph.' }
    if ($global:DemoTenant.Graph.Dropped) { throw (New-Object System.UriFormatException 'Invalid URI: The format of the URI could not be determined.') }
    $Method = $Method.ToUpperInvariant()
    $full = if ($Uri.IsAbsoluteUri) { $Uri } else { New-Object System.Uri ([uri]'https://graph.microsoft.com/'), $Uri }
    if ($full.Host -ne 'graph.microsoft.com' -or $full.Scheme -ne 'https') { throw "Demo mode does not know this address: $full" }
    Start-DemoDelay $(if ($Method -eq 'DELETE') { 140 } else { 320 })

    $query = @{}
    foreach ($pair in $full.Query.TrimStart('?') -split '&') {
        if (-not $pair) { continue }
        $k, $v = $pair -split '=', 2
        $query[[uri]::UnescapeDataString($k)] = [uri]::UnescapeDataString(("$v" -replace '\+', ' '))
    }
    $h = @{}
    if ($Headers) { foreach ($k in $Headers.Keys) { $h["$k"] = $Headers[$k] } }
    $raw = $null; $parsed = $null
    if ($null -ne $Body -and -not $InputFilePath) {
        if ($Body -is [string]) { $raw = $Body }
        elseif ($Body -is [byte[]]) { $raw = [System.Text.Encoding]::UTF8.GetString($Body) }
        else { $raw = ConvertTo-Json -InputObject (Convert-DemoSecureString $Body) -Depth 12 -Compress }
        if (-not $ContentType -or $ContentType -like 'application/json*') { try { $parsed = ConvertTo-DemoHashtable (ConvertFrom-Json $raw) } catch { $parsed = $null } }
    }

    $failure = $null; $result = $null
    Update-DemoCopies
    $answer = $global:DemoTenant.Answer = @{ Status = 0; Location = $null }      # a route fills this in when it says more than its body
    try {
        $fault = Register-DemoCall "$Method $([uri]::UnescapeDataString($full.PathAndQuery))"
        if (-not $fault -or $fault.After) { $result = Invoke-DemoGraphRoute $Method $full $query $parsed $h $InputFilePath $raw }
        if ($fault.After -and $global:DemoControl.MaxRetry -gt 0 -and @(429, 503, 504) -contains $fault.Status) { $fault = $null; $result = Invoke-DemoGraphRoute $Method $full $query $parsed $h $InputFilePath $raw }
        if ($fault) { Stop-DemoGraph $(if ($fault.Status) { $fault.Status } else { 500 }) $(if ($fault.Code) { $fault.Code } else { 'generalException' }) $fault.Message $(if ($fault.RetryAfter) { $fault.RetryAfter } else { 0 }) }
    }
    catch {
        if (-not $_.Exception.Data.Contains('DemoStatus')) { throw }
        $failure = $_.Exception.Data
    }
    if ($failure) {
        $code = [int]$failure['DemoStatus']
        $reason = @{ 400 = 'Bad Request'; 401 = 'Unauthorized'; 403 = 'Forbidden'; 404 = 'Not Found'; 409 = 'Conflict'; 410 = 'Gone'; 423 = 'Locked'; 429 = 'Too Many Requests'; 500 = 'Internal Server Error'; 502 = 'Bad Gateway'; 503 = 'Service Unavailable'; 504 = 'Gateway Timeout' }[$code]
        $response = New-Object System.Net.Http.HttpResponseMessage ([System.Enum]::ToObject([System.Net.HttpStatusCode], $code))
        $response.ReasonPhrase = $reason
        $retry = ''
        if ($failure['DemoRetryAfter'] -gt 0) { $response.Headers.Add('Retry-After', "$($failure['DemoRetryAfter'])"); $retry = "Retry-After: $($failure['DemoRetryAfter'])`r`n" }
        $json = ConvertTo-Json -Compress -Depth 5 @{ error = [ordered]@{ code = $failure['DemoCode']; message = $failure['DemoMessage']; innerError = @{ date = [datetime]::UtcNow.ToString('yyyy-MM-ddTHH:mm:ss'); 'request-id' = [guid]::NewGuid().ToString(); 'client-request-id' = [guid]::NewGuid().ToString() } } }
        $response.Content = New-Object System.Net.Http.StringContent $json, ([System.Text.Encoding]::UTF8), 'application/json'
        $label = if ($code -eq 423) { '423' } else { $reason -replace '\s', '' }      # .NET Framework has no name for 423
        $record = New-Object System.Management.Automation.ErrorRecord ([DemoGraphException]::new("Response status code does not indicate success: $label ($reason).", $response)), "$label,Microsoft.Graph.PowerShell.Authentication.Cmdlets.InvokeMgGraphRequest", ([System.Management.Automation.ErrorCategory]::InvalidOperation), $null
        $record.ErrorDetails = New-Object System.Management.Automation.ErrorDetails "$Method $($full.AbsoluteUri)`r`nHTTP/2.0 $code $reason`r`nCache-Control: no-cache`r`n${retry}Strict-Transport-Security: max-age=31536000`r`nContent-Type: application/json`r`n`r`n$json"
        $PSCmdlet.ThrowTerminatingError($record)
    }
    $status = if ($answer.Status) { $answer.Status } elseif ($null -eq $result) { 204 } else { 200 }
    # Like the real cmdlet: only after a success, in the scope of the caller, every value a list of texts.
    if ($StatusCodeVariable) { Set-Variable -Name $StatusCodeVariable -Value $status -Scope 1 }
    if ($ResponseHeadersVariable) {
        $all = New-Object 'System.Collections.Generic.Dictionary[string,System.Collections.Generic.IEnumerable[string]]' ([System.StringComparer]::OrdinalIgnoreCase)
        $all['Cache-Control'] = [string[]]@('no-cache'); $all['Strict-Transport-Security'] = [string[]]@('max-age=31536000'); $all['request-id'] = [string[]]@([guid]::NewGuid().ToString()); $all['Date'] = [string[]]@((Get-DemoNow).ToString('r'))
        if ($answer.Location) { $all['Location'] = [string[]]@($answer.Location) }
        if ($null -ne $result) { $all['Content-Type'] = [string[]]@('application/json; odata.metadata=minimal; charset=utf-8') }
        Set-Variable -Name $ResponseHeadersVariable -Value $all -Scope 1
    }
    if ($null -eq $result) { return }      # 202 Accepted or 204 No Content
    $json = ConvertTo-Json -InputObject $result -Depth 12 -Compress
    if ($OutputType -eq 'Json') { return $json }
    $object = ConvertFrom-Json $json
    if ($OutputType -eq 'PSObject') { return $object }
    return ConvertTo-DemoHashtable $object
}

# ------------------------------------------------------------------------------------------------ Exchange Online

$global:DemoQuietParameters = 'ErrorAction', 'ErrorVariable', 'WarningAction', 'WarningVariable', 'InformationAction', 'InformationVariable', 'OutVariable', 'OutBuffer', 'PipelineVariable', 'Verbose', 'Debug', 'Confirm', 'WhatIf', 'InternalMessage', 'ExternalMessage'

function Write-DemoExchangeError($Cmdlet, $Bound, [string]$Type, [string]$Message) {
    # Like the real cmdlets: only -ErrorAction Stop (or a global preference) makes this terminating.
    $action = if ($Bound.ContainsKey('ErrorAction')) { "$($Bound['ErrorAction'])" } else { "$global:ErrorActionPreference" }
    $code = 'Ex' + (New-DemoGuid $Type).Substring(0, 6).ToUpperInvariant()
    $record = New-Object System.Management.Automation.ErrorRecord (New-Object System.Exception "$code|Microsoft.Exchange.Configuration.Tasks.$Type|$Message"), "[Server=DEMO,RequestId=$([guid]::NewGuid()),TimeStamp=$([datetime]::UtcNow.ToString('r'))],Write-ErrorMessage", ([System.Management.Automation.ErrorCategory]::NotSpecified), $null
    if ($action -eq 'Stop') { $Cmdlet.ThrowTerminatingError($record) }
    $ErrorActionPreference = 'Continue'
    $Cmdlet.WriteError($record)
}

# Every Exchange command starts here: connected? listed in -CommandName? injected fault? asks for confirmation nobody can give?
function Enter-DemoExchange($Cmdlet, $Bound, [switch]$Prompts) {
    $name = $Cmdlet.MyInvocation.MyCommand.Name
    $x = if ($global:DemoTenant) { $global:DemoTenant.Exchange }
    if (-not $x -or ($x.CommandName -and $x.CommandName -notcontains $name)) {
        $missing = New-Object System.Management.Automation.CommandNotFoundException "The term '$name' is not recognized as the name of a cmdlet, function, script file, or operable program. Check the spelling of the name, or if a path was included, verify that the path is correct and try again."
        $Cmdlet.ThrowTerminatingError((New-Object System.Management.Automation.ErrorRecord $missing, 'CommandNotFoundException', ([System.Management.Automation.ErrorCategory]::ObjectNotFound), $name))
    }
    Start-DemoDelay
    $text = $name
    foreach ($k in $Bound.Keys) {
        if ($global:DemoQuietParameters -contains $k) { continue }
        $v = $Bound[$k]
        if ($v -is [System.Collections.IDictionary]) { $v = @(foreach ($part in $v.Keys) { "$part=$(@($v[$part]) -join ',')" }) -join ';' }
        $text += " -${k}:$(@($v) -join ',')"
    }
    $fault = Register-DemoCall $text
    if ($fault) { Write-DemoExchangeError $Cmdlet $Bound $(if ($fault.Code) { $fault.Code } else { 'TaskException' }) $fault.Message; return $false }
    $confirmed = ($Bound.ContainsKey('Confirm') -and -not [bool]$Bound['Confirm']) -or ($Bound.ContainsKey('Force') -and [bool]$Bound['Force'])
    if ($Prompts -and -not $confirmed) {
        $refused = New-Object System.Management.Automation.PSInvalidOperationException 'Windows PowerShell is in NonInteractive mode. Read and Prompt functionality is not available.'
        $Cmdlet.ThrowTerminatingError((New-Object System.Management.Automation.ErrorRecord $refused, 'InvalidOperation', ([System.Management.Automation.ErrorCategory]::InvalidOperation), $name))
    }
    return $true
}

function Connect-ExchangeOnline {
    [CmdletBinding()]
    param([string]$ConnectionUri, [string]$AzureADAuthorizationEndpointUri, [string]$DelegatedOrganization, [string]$Prefix, [string[]]$CommandName, [string[]]$FormatTypeName, [string]$AccessToken, [string]$AppId, [switch]$BypassMailboxAnchoring,
        [string]$CertificateThumbprint, [string]$CertificateFilePath, [securestring]$CertificatePassword, [pscredential]$Credential, [switch]$Device, [switch]$DisableWAM, [switch]$EnableErrorReporting, [string]$LogDirectoryPath, [string]$LogLevel, [switch]$LoadCmdletHelp,
        [string]$Organization, [int]$PageSize, [switch]$ShowBanner = $true, [switch]$SkipLoadingFormatData, [switch]$SkipLoadingCmdletHelp, [string]$UserPrincipalName, [switch]$UseMultithreading, [switch]$TrackPerformance)
    Start-DemoDelay
    $fault = Register-DemoCall "Connect-ExchangeOnline -UserPrincipalName:$UserPrincipalName -AppId:$AppId -CertificateThumbprint:$CertificateThumbprint -Organization:$Organization -DisableWAM:$DisableWAM -ShowBanner:$ShowBanner -CommandName:$($CommandName -join ',')"
    if ($fault) { throw $fault.Message }
    if (-not $global:DemoTenant) { throw 'Demo mode expects Connect-MgGraph to run before Connect-ExchangeOnline.' }
    if ($AppId) {
        if (-not $CertificateThumbprint) { throw 'A certificate is required for app-only sign-in.' }
        if ($Organization -notlike '*.onmicrosoft.com') { throw "UnAuthorized: use the tenant's .onmicrosoft.com domain as the organization." }
    }
    elseif (-not $UserPrincipalName) { throw 'User canceled authentication. (Demo mode expects -UserPrincipalName.)' }
    if ($Prefix) { throw 'Demo mode does not support -Prefix.' }
    $global:DemoTenant.Exchange = @{ CommandName = @($CommandName | Where-Object { $_ }); Account = $UserPrincipalName; AppId = $AppId; ConnectionId = [guid]::NewGuid().ToString(); Organization = $Organization; Thumbprint = $CertificateThumbprint }
}

function Get-ConnectionInformation {
    [CmdletBinding()] param([string[]]$ConnectionId, [string[]]$ModulePrefix)
    $t = $global:DemoTenant
    if (-not $t -or -not $t.Exchange) { return }
    if ($ConnectionId -and $ConnectionId -notcontains $t.Exchange.ConnectionId) { return }
    [pscustomobject]@{
        ConnectionId = $t.Exchange.ConnectionId; State = 'Connected'; Id = 1; Name = 'ExchangeOnline_1'; UserPrincipalName = $t.Exchange.Account; ConnectionUri = 'https://outlook.office365.com'; AzureAdAuthorizationEndpointUri = 'https://login.microsoftonline.com/organizations'
        TokenExpiryTimeUTC = [System.DateTimeOffset]::UtcNow.AddMinutes(70); CertificateAuthentication = [bool]$t.Exchange.Thumbprint; ModuleName = 'C:\Demo\tmpEXO_demo'; ModulePrefix = ''; Organization = $t.Exchange.Organization; DelegatedOrganization = $null
        AppId = $t.Exchange.AppId; PageSize = 1000; TenantID = $(if ($t.ExchangeTenantId) { $t.ExchangeTenantId } else { $t.Id }); TokenStatus = 'Active'; ConnectionUsedForInbuiltCmdlets = $true; IsEopSession = $false
    }
}

function Disconnect-ExchangeOnline {
    [CmdletBinding(SupportsShouldProcess = $true)] param([string[]]$ConnectionId, [string[]]$ModulePrefix)
    [void](Register-DemoCall 'Disconnect-ExchangeOnline')
    if (-not ($PSBoundParameters.ContainsKey('Confirm') -and -not [bool]$PSBoundParameters['Confirm'])) { throw 'Windows PowerShell is in NonInteractive mode. Read and Prompt functionality is not available.' }
    if ($global:DemoTenant) { $global:DemoTenant.Exchange = $null }
}

function Test-DemoIdentity($Record, [string]$Identity) {
    if (-not $Identity) { return $false }
    foreach ($k in 'ExternalDirectoryObjectId', 'UserPrincipalName', 'Alias', 'DistinguishedName', 'Guid', 'ExchangeGuid', 'DisplayName', 'Name') { if ("$($Record[$k])" -eq $Identity) { return $true } }
    return (@($Record.EmailAddresses) -contains "smtp:$Identity")
}

function Find-DemoMailbox([string]$Identity) {
    $t = $global:DemoTenant
    foreach ($m in @($t.Mailboxes.Values) + @($t.Recipients)) {
        if ($m.SoftDeleted -or -not (Test-DemoIdentity $m $Identity)) { continue }
        $user = $t.Users[$m.ExternalDirectoryObjectId]
        if ($user) { Update-DemoMailboxState $user }       # a group license may have run out meanwhile
        if (-not $m.SoftDeleted) { return $m }
    }
}

function ConvertTo-DemoGroupRecord($Group) {
    $kind = $Group['~kind']
    if (-not $Group.mailEnabled) { return }
    $type = if ($kind -eq 'Distribution') { 'MailUniversalDistributionGroup' } elseif ($kind -eq 'MailSecurity') { 'MailUniversalSecurityGroup' } else { 'GroupMailbox' }
    return @{ ExternalDirectoryObjectId = $Group.id; DisplayName = $Group.displayName; Name = "$($Group.mailNickname)20240109"; Alias = $Group.mailNickname; UserPrincipalName = $null; EmailAddresses = $Group.proxyAddresses; RecipientTypeDetails = $type; SoftDeleted = $false
        Guid = (New-DemoGuid "$($Group.id)|exo"); DistinguishedName = "CN=$($Group.mailNickname)20240109,OU=$($global:DemoTenant.InitialDomain),OU=Microsoft Exchange Hosted Organizations,DC=NAMPR01A001,DC=PROD,DC=OUTLOOK,DC=COM" }
}

function Find-DemoRecipient([string]$Identity) {
    $m = Find-DemoMailbox $Identity
    if ($m) { return $m }
    foreach ($g in $global:DemoTenant.Groups.Values) { $r = ConvertTo-DemoGroupRecord $g; if ($r -and (Test-DemoIdentity $r $Identity)) { return $r } }
}

function Write-DemoNotFound($Cmdlet, $Bound, [string]$Identity) {
    Write-DemoExchangeError $Cmdlet $Bound 'ManagementObjectNotFoundException' "The operation couldn't be performed because object '$Identity' couldn't be found on 'NAMPR01A001DC1.NAMPR01A001.PROD.OUTLOOK.COM'."
}

function Get-DemoPrimaryAddress($Record) {
    foreach ($x in $Record.EmailAddresses) { if ($x -clike 'SMTP:*') { return $x.Substring(5) } }
}

function ConvertTo-DemoMailboxOutput($M) {
    $user = $global:DemoTenant.Users[$M.ExternalDirectoryObjectId]
    $primary = Get-DemoPrimaryAddress $M
    [pscustomobject]@{
        Identity = $M.Name; Id = $M.Name; Name = $M.Name; Alias = $M.Alias; DisplayName = $M.DisplayName; UserPrincipalName = $M.UserPrincipalName; PrimarySmtpAddress = $primary; WindowsEmailAddress = $primary
        EmailAddresses = [string[]]@($M.EmailAddresses); RecipientType = 'UserMailbox'; RecipientTypeDetails = $M.RecipientTypeDetails; ExternalDirectoryObjectId = $M.ExternalDirectoryObjectId; ExchangeGuid = [guid]$M.ExchangeGuid; Guid = [guid]$M.Guid
        DistinguishedName = $M.DistinguishedName; HiddenFromAddressListsEnabled = $M.HiddenFromAddressListsEnabled; ForwardingAddress = $M.ForwardingAddress; ForwardingSmtpAddress = $M.ForwardingSmtpAddress; DeliverToMailboxAndForward = $M.DeliverToMailboxAndForward
        IsDirSynced = $M.IsDirSynced; IsMailboxEnabled = $true; IsShared = ($M.RecipientTypeDetails -eq 'SharedMailbox'); AccountDisabled = [bool]($user -and -not $user.accountEnabled); ArchiveStatus = $(if ($M.Archive) { 'Active' } else { 'None' }); ArchiveGuid = $(if ($M.Archive) { [guid]$M.ExchangeGuid } else { [guid]::Empty }); ArchiveState = $(if ($M.Archive) { 'Local' } else { 'None' })
        LitigationHoldEnabled = [bool]$M.Hold; InPlaceHolds = [string[]]@(); ProhibitSendReceiveQuota = '100 GB (107,374,182,400 bytes)'; WhenCreated = [datetime]'2023-04-17T14:06:00'
    }
}

function Get-Mailbox {
    [CmdletBinding()]
    param([Parameter(Position = 0, ValueFromPipeline = $true, ValueFromPipelineByPropertyName = $true)][string]$Identity, [string[]]$RecipientTypeDetails, [object]$ResultSize, [string]$Filter, [string]$Anr, [switch]$SoftDeletedMailbox, [switch]$InactiveMailboxOnly, [switch]$IncludeInactiveMailbox, [switch]$Archive, [string]$SortBy)
    process {
        if (-not (Enter-DemoExchange $PSCmdlet $PSBoundParameters)) { return }
        if ($Filter -or $Anr) { throw 'Demo mode does not support Get-Mailbox -Filter or -Anr.' }
        if ($SoftDeletedMailbox) { foreach ($m in $global:DemoTenant.Mailboxes.Values) { if ($global:DemoControl.ListDisconnected -and $m.SoftDeleted -and (-not $Identity -or (Test-DemoIdentity $m $Identity))) { ConvertTo-DemoMailboxOutput $m } } return }
        $found = if ($Identity) { @(Find-DemoMailbox $Identity) } else { @(@($global:DemoTenant.Mailboxes.Values) + @($global:DemoTenant.Recipients) | Where-Object { -not $_.SoftDeleted }) }
        foreach ($m in $found) {
            if ($m -and $m.PendingType) {      # a conversion takes a moment to show
                if ($m.PendingPolls -eq 0) { $m.RecipientTypeDetails = $m.PendingType; $m.PendingType = $null } elseif ($m.PendingPolls -gt 0) { $m.PendingPolls-- }
            }
        }
        $found = @($found | Where-Object { $_ -and (-not $RecipientTypeDetails -or $RecipientTypeDetails -contains $_.RecipientTypeDetails) })
        if ($Identity -and $found.Count -eq 0) { Write-DemoNotFound $PSCmdlet $PSBoundParameters $Identity; return }
        foreach ($m in $found) { ConvertTo-DemoMailboxOutput $m }
    }
}

function Set-Mailbox {
    [CmdletBinding(SupportsShouldProcess = $true)]
    param([Parameter(Mandatory = $true, Position = 0, ValueFromPipeline = $true, ValueFromPipelineByPropertyName = $true)][string]$Identity, [bool]$HiddenFromAddressListsEnabled, [object]$EmailAddresses, [ValidateSet('Regular', 'Room', 'Equipment', 'Shared', 'Workspace')][string]$Type,
        [AllowNull()][object]$ForwardingAddress, [AllowNull()][object]$ForwardingSmtpAddress, [bool]$DeliverToMailboxAndForward, [object]$GrantSendOnBehalfTo, [bool]$LitigationHoldEnabled, [bool]$AccountDisabled, [switch]$Force)
    process {
        if (-not (Enter-DemoExchange $PSCmdlet $PSBoundParameters)) { return }
        $m = Find-DemoMailbox $Identity
        if (-not $m) { Write-DemoNotFound $PSCmdlet $PSBoundParameters $Identity; return }
        foreach ($k in 'HiddenFromAddressListsEnabled', 'EmailAddresses') {
            if ($m.IsDirSynced -and $PSBoundParameters.ContainsKey($k)) {
                Write-DemoExchangeError $PSCmdlet $PSBoundParameters 'InvalidOperationException' "The operation on mailbox `"$($m.Name)`" failed because it's out of the current user's write scope. The action 'Set-Mailbox', '$k', can't be performed on the object '$($m.Name)' because the object is being synchronized from your on-premises organization. This action should be performed on the object in your on-premises organization."
                return
            }
        }
        $changed = $false
        if ($PSBoundParameters.ContainsKey('HiddenFromAddressListsEnabled') -and $m.HiddenFromAddressListsEnabled -ne $HiddenFromAddressListsEnabled) { $m.HiddenFromAddressListsEnabled = $HiddenFromAddressListsEnabled; $changed = $true }
        if ($PSBoundParameters.ContainsKey('EmailAddresses')) {
            $new = New-Object System.Collections.ArrayList
            if ($EmailAddresses -is [System.Collections.IDictionary]) {
                $new.AddRange(@($m.EmailAddresses))
                foreach ($r in @($EmailAddresses['Remove'])) {
                    if (-not $r) { continue }
                    $probe = if ("$r" -match '^\w+:') { "$r" } else { "smtp:$r" }
                    foreach ($x in @($new)) { if ($x -eq $probe) { $new.Remove($x) } }      # not case sensitive: removing the main address is possible to ask for
                }
                foreach ($r in @($EmailAddresses['Add'])) { if ($r) { [void]$new.Add($(if ("$r" -match '^\w+:') { "$r" } else { "smtp:$r" })) } }
            }
            else { foreach ($r in @($EmailAddresses)) { [void]$new.Add("$r") } }
            if (@($new | Where-Object { $_ -clike 'SMTP:*' }).Count -ne 1) { Write-DemoExchangeError $PSCmdlet $PSBoundParameters 'DataValidationException' "There is no primary SMTP address for the recipient `"$($m.Name)`". You must specify one primary SMTP address."; return }
            if ($new.Count -ne $m.EmailAddresses.Count -or @($new | Where-Object { $m.EmailAddresses -cnotcontains $_ })) { $m.EmailAddresses = $new; $changed = $true }
        }
        if ($Type) {
            $target = if ($Type -eq 'Shared') { 'SharedMailbox' } elseif ($Type -eq 'Regular') { 'UserMailbox' } else { "${Type}Mailbox" }
            if ($m.RecipientTypeDetails -ne $target) { $m.PendingType = $target; $m.PendingPolls = $global:DemoControl.ConvertPolls; $changed = $true }
        }
        if ($PSBoundParameters.ContainsKey('ForwardingAddress')) {
            $target = $null
            if ($ForwardingAddress) { $r = Find-DemoRecipient "$ForwardingAddress"; if (-not $r) { Write-DemoNotFound $PSCmdlet $PSBoundParameters "$ForwardingAddress"; return } $target = $r.Name }
            if ($m.ForwardingAddress -ne $target) { $m.ForwardingAddress = $target; $changed = $true }
        }
        if ($PSBoundParameters.ContainsKey('ForwardingSmtpAddress')) {
            $target = $null
            if ($ForwardingSmtpAddress) {
                $plain = "$ForwardingSmtpAddress" -replace '^smtp:', ''
                if ($plain -notmatch '^[^@\s:]+@[^@\s]+\.[^@\s]+$') { Write-DemoExchangeError $PSCmdlet $PSBoundParameters 'ProxyAddressException' "The address '$ForwardingSmtpAddress' is invalid."; return }
                $target = "smtp:$plain"
            }
            if ($m.ForwardingSmtpAddress -ne $target) { $m.ForwardingSmtpAddress = $target; $changed = $true }
        }
        if ($PSBoundParameters.ContainsKey('DeliverToMailboxAndForward') -and $m.DeliverToMailboxAndForward -ne $DeliverToMailboxAndForward) { $m.DeliverToMailboxAndForward = $DeliverToMailboxAndForward; $changed = $true }
        if (-not $changed) { Write-Warning "The command completed successfully but no settings of '$($m.Name)' have been modified." }
    }
}

function Get-MailboxStatistics {
    [CmdletBinding()] param([Parameter(Mandatory = $true, Position = 0, ValueFromPipeline = $true, ValueFromPipelineByPropertyName = $true)][string]$Identity, [switch]$Archive, [switch]$IncludeSoftDeletedRecipients)
    process {
        if (-not (Enter-DemoExchange $PSCmdlet $PSBoundParameters)) { return }
        $m = Find-DemoMailbox $Identity
        if (-not $m) { Write-DemoNotFound $PSCmdlet $PSBoundParameters $Identity; return }
        $text = [string]::Format([System.Globalization.CultureInfo]::InvariantCulture, '{0:0.##} GB ({1:N0} bytes)', $m.SizeGb, [long]($m.SizeGb * 1GB))
        $size = New-Object psobject $text
        $size | Add-Member -NotePropertyName Value -NotePropertyValue $text
        [pscustomobject]@{ DisplayName = $m.DisplayName; MailboxGuid = [guid]$m.ExchangeGuid; ItemCount = [int]($m.SizeGb * 5200); TotalItemSize = $size; TotalDeletedItemSize = '212 MB (222,298,112 bytes)'; LastLogonTime = [datetime]'2026-12-18T16:42:00'; MailboxTypeDetail = $m.RecipientTypeDetails }
    }
}

function Get-Recipient {
    [CmdletBinding()] param([Parameter(Position = 0, ValueFromPipeline = $true, ValueFromPipelineByPropertyName = $true)][string]$Identity, [object]$ResultSize, [string]$Filter, [string[]]$RecipientTypeDetails, [string[]]$RecipientType, [string]$Anr)
    process {
        if (-not (Enter-DemoExchange $PSCmdlet $PSBoundParameters)) { return }
        if ($Filter -or $Anr -or -not $Identity) { throw 'Demo mode only supports Get-Recipient -Identity.' }
        $r = Find-DemoRecipient $Identity
        if (-not $r -or ($RecipientTypeDetails -and $RecipientTypeDetails -notcontains $r.RecipientTypeDetails)) { Write-DemoNotFound $PSCmdlet $PSBoundParameters $Identity; return }
        $broad = if ($r.RecipientTypeDetails -like '*Group') { $r.RecipientTypeDetails } elseif ($r.RecipientTypeDetails -eq 'GroupMailbox') { 'MailUniversalDistributionGroup' } else { 'UserMailbox' }
        [pscustomobject]@{ Identity = $r.Name; Name = $r.Name; Alias = $r.Alias; DisplayName = $r.DisplayName; PrimarySmtpAddress = (Get-DemoPrimaryAddress $r); EmailAddresses = [string[]]@($r.EmailAddresses); ExternalDirectoryObjectId = $r.ExternalDirectoryObjectId
            RecipientType = $broad; RecipientTypeDetails = $r.RecipientTypeDetails; DistinguishedName = $r.DistinguishedName; Guid = [guid]$r.Guid }
    }
}

# Every account is known to Exchange. PreviousRecipientTypeDetails is all that is left to see of a mailbox that lost its license.
function Get-User {
    [CmdletBinding()] param([Parameter(Position = 0, ValueFromPipeline = $true, ValueFromPipelineByPropertyName = $true)][string]$Identity, [object]$ResultSize, [string]$Filter, [string]$Anr, [string[]]$RecipientTypeDetails)
    process {
        if (-not (Enter-DemoExchange $PSCmdlet $PSBoundParameters)) { return }
        if (-not $Identity) { throw 'Demo mode only supports Get-User -Identity.' }
        $user = Find-DemoUser $Identity
        if (-not $user) { Write-DemoNotFound $PSCmdlet $PSBoundParameters $Identity; return }
        $m = Find-DemoMailbox $user.id
        $old = $global:DemoTenant.Mailboxes[$user.id]
        [pscustomobject]@{ Identity = $user.id; Name = $user.id; DisplayName = $user.displayName; UserPrincipalName = $user.userPrincipalName; ExternalDirectoryObjectId = $user.id; IsDirSynced = [bool]$user.onPremisesSyncEnabled
            RecipientType = $(if ($m) { 'UserMailbox' } else { 'User' }); RecipientTypeDetails = $(if ($m) { $m.RecipientTypeDetails } else { 'User' }); PreviousRecipientTypeDetails = $(if ($old -and $old.SoftDeleted) { $old.RecipientTypeDetails } else { 'None' }) }
    }
}

function Get-MobileDevice {
    [CmdletBinding()] param([Parameter(Position = 0)][string]$Identity, [string]$Mailbox, [object]$ResultSize, [string]$Filter, [switch]$ActiveSync, [switch]$RestApi, [switch]$UniversalOutlook)
    if (-not (Enter-DemoExchange $PSCmdlet $PSBoundParameters)) { return }
    $boxes = @($global:DemoTenant.Mailboxes.Values)
    if ($Mailbox) { $m = Find-DemoMailbox $Mailbox; if (-not $m) { Write-DemoNotFound $PSCmdlet $PSBoundParameters $Mailbox; return } $boxes = @($m) }
    foreach ($m in $boxes) {
        foreach ($d in $m.Devices) {
            if ($Identity -and $d.Identity -ne $Identity -and $d.Guid -ne $Identity) { continue }
            $leaf = ($d.Identity -split '\\')[-1]
            [pscustomobject]@{ Identity = $d.Identity; Id = $d.Identity; Name = $leaf; FriendlyName = $d.Model; DeviceId = $d.DeviceId; DeviceModel = $d.Model; DeviceType = $(if ($d.Old) { 'SamsungDevice' } else { 'Outlook' }); DeviceOS = $(if ($d.Old) { 'Android 5.0' } else { 'OS 18.2' })
                ClientType = $(if ($d.Old) { 'EAS' } else { 'Outlook' }); ClientVersion = $(if ($d.Old) { '14.1' } else { '16.1' }); DeviceAccessState = 'Allowed'; UserDisplayName = $m.DisplayName; FirstSyncTime = [datetime]'2025-03-02T09:00:00'; WhenCreated = [datetime]'2025-03-02T09:00:00'
                Guid = [guid]$d.Guid; DistinguishedName = "CN=$leaf,CN=ExchangeActiveSyncDevices,$($m.DistinguishedName)"; IsDisabled = $false; IsManaged = $false }
        }
    }
}

function Get-MobileDeviceStatistics {
    [CmdletBinding()] param([Parameter(Position = 0, ValueFromPipeline = $true, ValueFromPipelineByPropertyName = $true)][string]$Identity, [string]$Mailbox, [switch]$ActiveSync, [switch]$RestApi, [switch]$ShowRecoveryPassword)
    process {
        if (-not (Enter-DemoExchange $PSCmdlet $PSBoundParameters)) { return }
        $boxes = @($global:DemoTenant.Mailboxes.Values)
        if ($Mailbox) { $m = Find-DemoMailbox $Mailbox; if (-not $m) { Write-DemoNotFound $PSCmdlet $PSBoundParameters $Mailbox; return } $boxes = @($m) }
        foreach ($m in $boxes) {
            foreach ($d in $m.Devices) {
                if ($Identity -and $d.Identity -ne $Identity -and $d.Guid -ne $Identity) { continue }
                [pscustomobject]@{ Identity = $d.Identity; Guid = [guid]$d.Guid; DeviceId = $d.DeviceId; DeviceModel = $d.Model; DeviceFriendlyName = $d.Model; DeviceType = $(if ($d.Old) { 'SamsungDevice' } else { 'Outlook' }); ClientType = $(if ($d.Old) { 'EAS' } else { 'Outlook' }); Status = $d.Status; DeviceAccessState = 'Allowed'
                    LastSuccessSync = [datetime]'2026-12-20T07:55:00'; LastSyncAttemptTime = [datetime]'2026-12-20T07:55:00'; DeviceWipeRequestTime = $(if ($d.Wipe -eq 'full') { $d.WipeRequested }); DeviceWipeSentTime = $null; DeviceWipeAckTime = $null
                    AccountOnlyDeviceWipeRequestTime = $(if ($d.Wipe -eq 'accountOnly') { $d.WipeRequested }); AccountOnlyDeviceWipeSentTime = $null; AccountOnlyDeviceWipeAckTime = $null }
            }
        }
    }
}

function Clear-MobileDevice {
    [CmdletBinding(SupportsShouldProcess = $true)] param([Parameter(Mandatory = $true, Position = 0, ValueFromPipeline = $true, ValueFromPipelineByPropertyName = $true)][string]$Identity, [switch]$AccountOnly, [switch]$Cancel, [string[]]$NotificationEmailAddresses)
    process {
        if (-not (Enter-DemoExchange $PSCmdlet $PSBoundParameters -Prompts)) { return }
        foreach ($m in $global:DemoTenant.Mailboxes.Values) {
            foreach ($d in $m.Devices) {
                if ($d.Identity -ne $Identity -and $d.Guid -ne $Identity) { continue }
                if ($Cancel) { $d.Status = 'DeviceOk'; $d.Wipe = $null; return }
                if ($AccountOnly -and $d.Old) { Write-DemoExchangeError $PSCmdlet $PSBoundParameters 'CannotAccountOnlyWipeDeviceException' "Account Only Remote Wipe Device command isn't supported on device '$($d.DeviceId)' because it uses Exchange ActiveSync protocol version 14.1. Version 16.1 or later is required."; return }
                $d.Wipe = if ($AccountOnly) { 'accountOnly' } else { 'full' }
                $d.Status = if ($AccountOnly) { 'DeviceAccountOnlyWipePending' } else { 'DeviceWipePending' }
                $d.WipeRequested = [datetime]::UtcNow
                return
            }
        }
        Write-DemoNotFound $PSCmdlet $PSBoundParameters $Identity
    }
}

function Get-InboxRule {
    [CmdletBinding()] param([Parameter(Position = 0)][string]$Identity, [string]$Mailbox, [switch]$IncludeHidden, [string]$DescriptionTimeFormat, [string]$DescriptionTimeZone, [switch]$BypassScopeCheck, [object]$ResultSize)
    if (-not (Enter-DemoExchange $PSCmdlet $PSBoundParameters)) { return }
    $m = Find-DemoMailbox $Mailbox
    if (-not $m) { Write-DemoNotFound $PSCmdlet $PSBoundParameters $Mailbox; return }
    foreach ($r in $m.Rules) {
        if ($r.Hidden -and -not $IncludeHidden) { continue }
        if ($Identity -and $Identity -ne $r.Identity -and $Identity -ne "$($r.RuleIdentity)" -and $Identity -ne $r.Name) { continue }
        [string[]]$forward = @(if ($r.ForwardTo) { "`"$($r.ForwardTo)`" [SMTP:$($r.ForwardTo)]" })
        $what = if ($r.ForwardTo) { "forward the message to '$($r.ForwardTo)'" } else { "move the message to the following folder: 'Filed'" }
        [pscustomobject]@{ Name = $r.Name; Identity = $r.Identity; RuleIdentity = $r.RuleIdentity; Enabled = $true; Priority = $r.Priority; InError = $false; Description = "If the message:`r`n`tarrives`r`nTake the following actions:`r`n`t$what`r`n"
            MailboxOwnerId = $m.Name; ForwardTo = $(if ($r.ForwardTo) { , $forward } else { $null }); RedirectTo = $null; ForwardAsAttachmentTo = $null; MoveToFolder = $(if (-not $r.ForwardTo) { 'Filed' } else { $null }); DeleteMessage = $false }
    }
}

function Remove-InboxRule {
    [CmdletBinding(SupportsShouldProcess = $true)] param([Parameter(Mandatory = $true, Position = 0, ValueFromPipeline = $true, ValueFromPipelineByPropertyName = $true)][string]$Identity, [string]$Mailbox, [switch]$AlwaysDeleteOutlookRulesBlob, [switch]$Force)
    process {
        if (-not (Enter-DemoExchange $PSCmdlet $PSBoundParameters -Prompts)) { return }
        $boxes = @($global:DemoTenant.Mailboxes.Values)
        if ($Mailbox) { $m = Find-DemoMailbox $Mailbox; if (-not $m) { Write-DemoNotFound $PSCmdlet $PSBoundParameters $Mailbox; return } $boxes = @($m) }
        foreach ($m in $boxes) {
            foreach ($r in @($m.Rules)) {
                if ($Identity -eq $r.Identity -or ($Mailbox -and ($Identity -eq "$($r.RuleIdentity)" -or $Identity -eq $r.Name))) { $m.Rules.Remove($r); return }
            }
        }
        Write-DemoExchangeError $PSCmdlet $PSBoundParameters 'ManagementObjectNotFoundException' "The rule with Identity '$Identity' couldn't be found."
    }
}

function Set-MailboxAutoReplyConfiguration {
    [CmdletBinding(SupportsShouldProcess = $true)] param([Parameter(Mandatory = $true, Position = 0, ValueFromPipeline = $true, ValueFromPipelineByPropertyName = $true)][string]$Identity, [ValidateSet('Disabled', 'Enabled', 'Scheduled')][string]$AutoReplyState, [ValidateSet('None', 'Known', 'All')][string]$ExternalAudience,
        [string]$InternalMessage, [string]$ExternalMessage, [datetime]$StartTime, [datetime]$EndTime, [bool]$CreateOOFEvent)
    process {
        if (-not (Enter-DemoExchange $PSCmdlet $PSBoundParameters)) { return }
        $m = Find-DemoMailbox $Identity
        if (-not $m) { Write-DemoNotFound $PSCmdlet $PSBoundParameters $Identity; return }
        if ($AutoReplyState) { $m.AutoReply.State = $AutoReplyState }
        if ($ExternalAudience) { $m.AutoReply.Audience = $ExternalAudience }
        if ($PSBoundParameters.ContainsKey('InternalMessage')) { $m.AutoReply.Internal = $InternalMessage }
        if ($PSBoundParameters.ContainsKey('ExternalMessage')) { $m.AutoReply.External = $ExternalMessage }
        # Exchange keeps automatic replies as hidden rules, which Get-InboxRule -IncludeHidden also lists.
        foreach ($r in @($m.Rules)) { if ($r.Name -like 'Microsoft.Exchange.OOF.*') { $m.Rules.Remove($r) } }
        if ($m.AutoReply.State -ne 'Disabled') { foreach ($n in 'Microsoft.Exchange.OOF.InternalSenders.Global', 'Microsoft.Exchange.OOF.AllExternalSenders.Global') { [void]$m.Rules.Add((New-DemoRule $m.ExternalDirectoryObjectId $n 0 $true)) } }
    }
}

function Get-MailboxAutoReplyConfiguration {
    [CmdletBinding()] param([Parameter(Mandatory = $true, Position = 0, ValueFromPipeline = $true, ValueFromPipelineByPropertyName = $true)][string]$Identity, [object]$ResultSize)
    process {
        if (-not (Enter-DemoExchange $PSCmdlet $PSBoundParameters)) { return }
        $m = Find-DemoMailbox $Identity
        if (-not $m) { Write-DemoNotFound $PSCmdlet $PSBoundParameters $Identity; return }
        # Exchange returns the message reformatted, so comparing it with what was sent never matches exactly.
        $tidy = foreach ($html in $m.AutoReply.Internal, $m.AutoReply.External) { "$html" -replace '<html><body>', "<html>`r`n<body>`r`n" -replace '</body></html>', "`r`n</body>`r`n</html>`r`n" }
        [pscustomobject]@{ Identity = $m.Name; MailboxOwnerId = $m.Name; AutoReplyState = $m.AutoReply.State; ExternalAudience = $m.AutoReply.Audience; InternalMessage = $tidy[0]; ExternalMessage = $tidy[1]; StartTime = [datetime]'2026-12-23T12:00:00'; EndTime = [datetime]'2026-12-24T12:00:00'; CreateOOFEvent = $false }
    }
}

function Get-DistributionGroup {
    [CmdletBinding()] param([Parameter(Position = 0, ValueFromPipeline = $true, ValueFromPipelineByPropertyName = $true)][string]$Identity, [object]$ResultSize, [string]$Filter, [string]$ManagedBy, [string[]]$RecipientTypeDetails, [string]$Anr)
    process {
        if (-not (Enter-DemoExchange $PSCmdlet $PSBoundParameters)) { return }
        $owner = $null
        if ($Filter) {
            if ($Filter -notmatch "^\s*ManagedBy\s+-eq\s+['`"](.+)['`"]\s*$") { throw "Demo mode does not know this filter: $Filter" }
            $dn = $Matches[1]
            # The real filter only matches a distinguished name; anything else silently finds nothing.
            foreach ($m in $global:DemoTenant.Mailboxes.Values) { if ($m.DistinguishedName -eq $dn) { $owner = $m.ExternalDirectoryObjectId } }
            if (-not $owner) { return }
        }
        if ($ManagedBy) { $m = Find-DemoMailbox $ManagedBy; if (-not $m) { Write-DemoNotFound $PSCmdlet $PSBoundParameters $ManagedBy; return } $owner = $m.ExternalDirectoryObjectId }
        $any = $false
        foreach ($g in @($global:DemoTenant.Groups.Values)) {
            if ($g['~kind'] -ne 'Distribution' -and $g['~kind'] -ne 'MailSecurity') { continue }
            $r = ConvertTo-DemoGroupRecord $g
            if (($Identity -and -not (Test-DemoIdentity $r $Identity)) -or ($owner -and -not $g['~owners'].Contains($owner))) { continue }
            $any = $true
            [pscustomobject]@{ Identity = $r.Name; Name = $r.Name; Alias = $r.Alias; DisplayName = $r.DisplayName; PrimarySmtpAddress = $g.mail; EmailAddresses = [string[]]@($r.EmailAddresses); ExternalDirectoryObjectId = $g.id; GroupType = 'Universal'; RecipientType = $r.RecipientTypeDetails
                RecipientTypeDetails = $r.RecipientTypeDetails; ManagedBy = [string[]]@($g['~owners']); IsDirSynced = $false; DistinguishedName = $r.DistinguishedName; Guid = [guid]$r.Guid }
        }
        if ($Identity -and -not $any) { Write-DemoNotFound $PSCmdlet $PSBoundParameters $Identity }
    }
}

function Find-DemoDistributionGroup([string]$Identity) {
    foreach ($g in $global:DemoTenant.Groups.Values) { if (($g['~kind'] -eq 'Distribution' -or $g['~kind'] -eq 'MailSecurity') -and (Test-DemoIdentity (ConvertTo-DemoGroupRecord $g) $Identity)) { return $g } }
}

# The object id behind an Exchange identity, mailbox or not.
function Find-DemoPerson([string]$Identity) {
    $m = Find-DemoMailbox $Identity
    if ($m) { return $m.ExternalDirectoryObjectId }
    $u = Find-DemoUser $Identity
    if ($u) { return $u.id }
}

function Remove-DistributionGroupMember {
    [CmdletBinding(SupportsShouldProcess = $true)] param([Parameter(Mandatory = $true, Position = 0, ValueFromPipeline = $true, ValueFromPipelineByPropertyName = $true)][string]$Identity, [string]$Member, [switch]$BypassSecurityGroupManagerCheck)
    process {
        if (-not (Enter-DemoExchange $PSCmdlet $PSBoundParameters -Prompts)) { return }
        $g = Find-DemoDistributionGroup $Identity
        if (-not $g) { Write-DemoNotFound $PSCmdlet $PSBoundParameters $Identity; return }
        if (-not $BypassSecurityGroupManagerCheck -and -not $g['~owners'].Contains((Find-DemoUser $global:DemoTenant.Account).id)) { Write-DemoExchangeError $PSCmdlet $PSBoundParameters 'OperationRequiresGroupManagerException' "You don't have sufficient permissions. This operation can only be performed by a manager of the group."; return }
        $id = Find-DemoPerson $Member
        if (-not $id) { Write-DemoNotFound $PSCmdlet $PSBoundParameters $Member; return }
        if (-not $g['~members'].Contains($id)) { Write-DemoExchangeError $PSCmdlet $PSBoundParameters 'MemberNotFoundException' "The recipient `"$id`" isn't a member of the group `"$($g.displayName)`"."; return }
        $g['~members'].Remove($id)
    }
}

function Set-DistributionGroup {
    [CmdletBinding(SupportsShouldProcess = $true)] param([Parameter(Mandatory = $true, Position = 0, ValueFromPipeline = $true, ValueFromPipelineByPropertyName = $true)][string]$Identity, [object]$ManagedBy, [switch]$BypassSecurityGroupManagerCheck, [switch]$ForceUpgrade)
    process {
        if (-not (Enter-DemoExchange $PSCmdlet $PSBoundParameters)) { return }
        $g = Find-DemoDistributionGroup $Identity
        if (-not $g) { Write-DemoNotFound $PSCmdlet $PSBoundParameters $Identity; return }
        if (-not $PSBoundParameters.ContainsKey('ManagedBy')) { return }
        $new = New-Object System.Collections.ArrayList
        if ($ManagedBy -is [System.Collections.IDictionary]) {
            $new.AddRange(@($g['~owners']))
            foreach ($part in 'Remove', 'Add') {
                foreach ($x in @($ManagedBy[$part])) {
                    if (-not $x) { continue }
                    $id = Find-DemoPerson "$x"
                    if (-not $id) { Write-DemoNotFound $PSCmdlet $PSBoundParameters "$x"; return }
                    if ($part -eq 'Remove') { $new.Remove($id) } elseif (-not $new.Contains($id)) { [void]$new.Add($id) }
                }
            }
        }
        else { foreach ($x in @($ManagedBy)) { if ($x) { $id = Find-DemoPerson "$x"; if ($id) { [void]$new.Add($id) } } } }
        if ($new.Count -eq 0) { Write-DemoExchangeError $PSCmdlet $PSBoundParameters 'RecipientTaskException' "A group must have at least one owner. You can't remove the last owner of `"$($g.displayName)`"."; return }
        $g['~owners'] = $new
    }
}
