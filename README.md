<p align="center"><img src="docs/pictures/banner.png" alt="M365 Offboarder: somebody leaves the company. One app closes the account, hands over the mail and keeps the files."></p>

<p align="center">
<a href="https://github.com/ActAF0ol/m365-offboarder/releases/latest/download/Setup.exe"><img src="docs/pictures/install-button.png" width="330" alt="Click here to install: downloads Setup.exe for Windows"></a><br>
<b>Version 1.2</b> for Windows 10 and 11 · <a href="#whats-new-in-12">What's new</a> · <a href="#install">How to install</a>
</p>

## What it does

When somebody leaves a company, their Microsoft 365 account needs a lot of work: block the sign-in, reset the password, take the person out of groups and roles, forward the mail, set an automatic reply, save the files, free up the licenses. By hand, that means clicking through several admin centers, and it's easy to forget something.

**M365 Offboarder does all of it from one window.** You choose the company, the people who are leaving and what should happen. The app looks everything up and shows you what it found. When you agree, it does the work step by step and tells you what was done and what still needs you.

It's made for IT teams that look after **many companies**. Every company has its own settings, reply templates and places in SharePoint.

| | |
|---|---|
| **One window**<br>17 steps that are otherwise spread over several admin centers. | **Any company**<br>Add as many as you like. The app remembers how each one wants it. |
| **Nothing by surprise**<br>Nothing changes until you've seen the Review page and confirmed. | **Mail and files are kept**<br>Mail stays in a shared mailbox. Files can go to SharePoint before the licenses are removed. |
| **[Files go to SharePoint](#copy-a-onedrive-to-sharepoint)**<br>Copies the person's OneDrive to a site you choose, into a folder with their name. | **[A log in SharePoint](#keep-an-offboarding-log-in-sharepoint)**<br>Uploads a status file for every person: a spreadsheet of what was done. |
| **Several people at once**<br>Search for them, or paste the email that says who is leaving. | **A record of every run**<br>What was done, by whom and when, and how things were before. |

## How it works

| | |
|---|---|
| ![Choosing people](docs/pictures/08-people.png) | ![Choosing steps](docs/pictures/10-steps.png) |
| **1. People:** who is leaving? | **2. Steps:** what should happen? The company's defaults are already ticked. |
| ![The review page](docs/pictures/13-review.png) | ![The run](docs/pictures/14-running.png) |
| **3. Review:** check what the app found. Nothing has changed yet. | **4. Run:** follow every step live. |

## SharePoint: the files and the log

Two things can go to SharePoint, and you choose them **for each company**. Both are in the section "SharePoint" on the Steps page, so you can also leave one out for a single offboarding.

![The SharePoint section on the Steps page](docs/pictures/10-steps-more.png)

| | What goes to SharePoint | Where it lands |
|---|---|---|
| **Copy OneDrive to SharePoint** | Everything in the person's OneDrive | `Alex Morgan` |
| **Upload status file to SharePoint** | A spreadsheet that shows what was done | `2026-12-29 > Alex Morgan` |

You paste the address of the SharePoint site from your browser, and the app makes the folders by itself.

### Copy a OneDrive to SharePoint

**Keep the files of everybody who leaves, for every company.** Turn it on when you add a company, or later under **Edit**, and paste the address of the SharePoint site. The app makes a folder there with the person's first and last name and copies everything from their OneDrive into it.

![Turning on the OneDrive copy while adding a company](docs/pictures/06-onedrive-copy.png)

**An example.** You paste `https://contoso.sharepoint.com/sites/UserArchive`, and Alex Morgan leaves:

```text
UserArchive  >  Documents
└── Alex Morgan                  new folder, made by the app
    ├── Contracts
    ├── Photos
    └── Budget 2026.xlsx         everything from Alex's OneDrive
```

- **Paste what the browser shows:** the address of the site, of a library or of a folder in it. The app makes the right address out of it and tells you where the copies will go.
- **The folder is there already?** The app asks you for another name. It never writes into a folder that exists.
- **The OneDrive stays as it is.** The licenses are removed only when every file has arrived.

<details>
<summary><b>See the copy from start to end</b> (9 pictures)</summary>
<br>

![Before the copy](docs/pictures/17-copy-access.png)

**Before the run**, you give yourself access to the files in the Microsoft 365 admin center. The Review page says how, and **Check access** tells you whether it worked.

| | |
|---|---|
| ![Access is there](docs/pictures/18-copy-checked.png) | ![The folder name is taken](docs/pictures/19-copy-name-taken.png) |
| **Access works:** you see how many files there are and where they go. | **The name is taken:** you enter another one. |

![No access yet](docs/pictures/19-copy-no-access.png)

**No access yet:** the app says for whom and what to do. The run can't start until the access works or you leave that person's copy out.

![The copy with a progress bar](docs/pictures/20-copy-progress.png)

**During the run**, a bar shows how many files have arrived. Microsoft does the copying, and it can take 10 minutes or more even for a few files.

![The commands](docs/pictures/21-copy-commands.png)

**Show commands** shows the actual PowerShell commands and Microsoft's answers. Keys are hidden, and the commands are never saved.

| | |
|---|---|
| ![Finish later](docs/pictures/22-copy-finish-later.png) | ![Finishing the copy](docs/pictures/23-copy-finish.png) |
| **Finish later:** you don't have to wait. Microsoft goes on by itself, and the licenses stay until you finish the copy. | **Check the copy and finish:** compares the OneDrive with the archive, copies what is missing and then removes the licenses. |

![The reminder at the start](docs/pictures/24-copy-reminder.png)

If a copy is still open, the app reminds you at every start.

</details>

### Keep an offboarding log in SharePoint

**A status file for everybody who leaves, where your team can find it.** Turn on **Upload status file to SharePoint** when you add a company, or later under **Edit**, and paste the address of the site. After every offboarding, the app uploads a spreadsheet for each person that shows what was done and what wasn't.

![Turning on the offboarding log while adding a company](docs/pictures/06-offboarding-log.png)

**An example.** You paste `https://contoso.sharepoint.com/sites/Offboarding`, and Alex Morgan is offboarded today:

```text
Offboarding  >  Documents
└── 2026-12-29                   a folder for each day
    └── Alex Morgan              a folder for each person
        └── M365UserOffBoarding_StatusFile.csv
```

- **It's your choice.** It is off until you turn it on for a company, and you can untick it for a single offboarding.
- **Passwords are never uploaded.** The file has only that one person in it.
- **It opens in Excel.** The same file is always saved on your PC too.
- **If the upload fails,** the offboarding still counts, and the results say why.

## All 17 steps

You can choose any of these for each offboarding. Every company has its own defaults.

| Group | Step | What it does |
|---|---|---|
| Account | Block sign-in | Disables the account so nobody can sign in with it |
| | Reset password | Sets a random 16-character password, which you see once. **Can't be undone** |
| | Set office name | Replaces the office field, for example with "Former employee" |
| | Remove mobile number | Clears the mobile number in the directory |
| Access | Remove from groups | Removes group and team memberships and ownerships |
| | Remove admin roles | Takes away the admin roles the person holds now |
| | Remove app assignments | Removes enterprise apps assigned directly to the person |
| Mailbox | Hide from address list | Coworkers no longer see the person in Outlook's address book |
| | Remove email aliases | Mail to the extra addresses will bounce. The main address stays |
| | Wipe mobile devices | Wipes phones and tablets connected to the mailbox. **Can't be undone** |
| | Delete inbox rules | Removes every rule, including hidden forwarding rules. **Can't be undone** |
| | Convert to shared mailbox | Keeps the mail without needing a license (up to 50 GB) |
| Handover | Forward email | Sends new mail to another address |
| | Set automatic reply | Tells senders inside and outside the company that the person has left |
| SharePoint | Copy OneDrive to SharePoint | Copies the person's files to a new folder with their name, in a SharePoint site you choose |
| Finish | Remove licenses | Frees up every license assigned to the person. **Can't be undone** if the mailbox wasn't converted first |
| | Sign out everywhere | Ends all active sessions |

After the last step, the app uploads the status file to SharePoint, if you turned that on.

## A look around

All pictures come from the app's demo mode or from the installer's test pictures. The companies and people in them are made up.

![The list of companies](docs/pictures/01-companies.png)

**The start page** is the list of your companies, with the one you connected to last at the top. **Connect** signs you in there. **Add a client** is below the list.

<details>
<summary><b>Companies:</b> add, edit and switch</summary>
<br>

| | |
|---|---|
| ![Adding a company](docs/pictures/04-add-company.png) | ![The menu of a company](docs/pictures/02-company-menu.png) |
| **Adding a company** needs only a name and a domain. Everything else already has a default. | **The three dots** on a row: edit, duplicate, export to a file or delete a company. A coworker can import that file. |
| ![Email settings of a company](docs/pictures/05-company-email.png) | ![Switching to another company](docs/pictures/03-switch-company.png) |
| **Email handover:** where mail goes, and this company's own reply templates. No other company can see or use them. | **The switcher** at the top left changes the company from any page. The whole app takes on the company's color, so you can see where you are. |

![The OneDrive copy when editing a company](docs/pictures/06-onedrive-copy-edit.png)

**OneDrive copy and offboarding log:** the same when you edit a company that you already have.

![The offboarding log when editing a company](docs/pictures/06-offboarding-log-edit.png)

</details>

<details>
<summary><b>Signing in and choosing people</b></summary>
<br>

![Signing in](docs/pictures/07-connecting.png)

You sign in with the company's admin account in Microsoft's own window, once for Microsoft 365 and once for Exchange. The app never sees your password.

![Pasting an email](docs/pictures/09-paste-a-list.png)

Search by name or address, or paste a list, a table or a whole email. The people it says are leaving are added. Anybody it only mentions, such as a manager who gets the mail, is a question, and you decide.

</details>

<details>
<summary><b>Steps and automatic replies</b></summary>
<br>

Changes on this page count for this run only. Steps that can't be undone say so.

| | |
|---|---|
| ![Choosing a reply](docs/pictures/11-reply-menu.png) | ![Editing reply templates](docs/pictures/12-reply-templates.png) |
| **Automatic reply:** choose one of this company's templates from the menu, or change the text for this run only. | **Edit templates:** add, change or delete templates and choose the default. `{Name}`, `{Company}` and `{ForwardTo}` are filled in for each person. |

</details>

<details>
<summary><b>The results</b></summary>
<br>

![The results](docs/pictures/15-results.png)

New passwords are shown here, and only here. Below them you see the OneDrive copies, everything that needs your attention, where the records are, and every step for every person.

![Every step in the results](docs/pictures/16-results-steps.png)

</details>

<details>
<summary><b>History, settings and dark mode</b></summary>
<br>

![History](docs/pictures/26-history.png)

**History** has every run with all its steps, who ran it, and buttons for the status file and the results folder. It never contains passwords.

| | |
|---|---|
| ![Settings](docs/pictures/27-settings.png) | ![Dark mode](docs/pictures/28-dark.png) |
| **Settings:** theme, where results are saved, and the two PowerShell modules from Microsoft that the app uses. | **Dark mode,** here on the Steps page. |

</details>

## What it protects you from

![The wrong tenant is refused](docs/pictures/25-wrong-tenant.png)

**The wrong company:** the app remembers each company's tenant. If you sign in to another one, it refuses to work there.

It also:

- keeps a person's licenses until every file of the OneDrive copy is in the archive
- warns you on the Review page about anything that could go wrong for a person
- saves a snapshot of every person before the first change, so you can put most things back by hand
- never lets you offboard the account you are signed in with
- shows what was done, what is unknown and what never ran if the PC stops during a run

> [!IMPORTANT]
> There is no undo button. Read the Review page before you start a run, and try a test user first at every new company.

## Install

1. **[Download Setup.exe](https://github.com/ActAF0ol/m365-offboarder/releases/latest/download/Setup.exe)** and open it.
2. Windows says "Unknown publisher", because Setup isn't signed. The browser or Windows may warn about the download too. Setup needs administrator rights.
3. Follow the pages. The app goes to `C:\Program Files\M365 Offboarder`, or to another folder you choose.

![The installer](docs/pictures/30-setup.png)

It looks like a Windows 95 installer on purpose.

- **To update,** start the newer `Setup.exe`. Companies, settings and history stay.
- **To give coworkers a company that you already have,** choose **Export to a file** in its menu. They choose **Import** on the list of companies. Or put the file into a folder named `Clients` next to `Setup.exe` before they install.

<details>
<summary><b>Every page of the installer</b></summary>
<br>

| | |
|---|---|
| ![Welcome](docs/pictures/31-setup-welcome.png) | ![Terms](docs/pictures/32-setup-terms.png) |
| **1. Welcome** | **2. Terms:** you have to accept them to go on. |
| ![Folder](docs/pictures/33-setup-folder.png) | ![Icons](docs/pictures/34-setup-icons.png) |
| **3. Folder:** Program Files is the safest place. Setup warns you about a folder that other people can change. | **4. Icons:** the name in the Start menu, and whether you want a desktop icon. |
| ![Summary](docs/pictures/35-setup-summary.png) | ![Copying](docs/pictures/36-setup-copying.png) |
| **5. Summary:** nothing has been copied yet. | **6. Copying:** if you cancel, everything goes back to how it was. |
| ![Complete](docs/pictures/37-setup-complete.png) | ![Exit question](docs/pictures/38-setup-exit.png) |
| **7. Complete:** opens the guide and the app if you like. | **Cancel** always asks first. |

</details>

<details>
<summary><b>Uninstalling</b></summary>
<br>

The app is in Windows' list of apps (Settings > Apps > Installed apps). Choose **Uninstall** there.

| | |
|---|---|
| ![The question](docs/pictures/40-uninstall-question.png) | ![Removed](docs/pictures/41-uninstall-done.png) |
| **It asks first.** | **It removes only what Setup installed.** Your companies, settings, history and results stay on the PC. |

</details>

## What's new in 1.2

- **An offboarding log for every company:** the app uploads each person's status file to a SharePoint site you choose. Before, only a company that already used it in the app had it.
- **A "SharePoint" section on the Steps page** has the OneDrive copy and the status file together. Untick either one for a single offboarding.

<details>
<summary><b>What was new in 1.1</b></summary>
<br>

- **The OneDrive copy is there for every company,** when you add one and when you edit one. Before, only a company that already used SharePoint in the app had it.
- **You can paste the address of a SharePoint site** or whatever else the browser shows. The exact address of the library isn't needed any more.
- **An example** shows the folder that the app will make, before you save.

</details>

## How far it is tested

- **In a real tenant:** one test user on December 28, 2026. Nine steps, the OneDrive copy and the upload of the status file worked.
- **Only in demo mode so far:** office name, mobile number, admin roles, app assignments, aliases, wiping devices, inbox rules, the progress bar and **Finish later**, several people at once, and a OneDrive copy or a status file that goes to a site whose address was pasted from the browser.
- **Automatic tests:** more than 12,000 checks of the app and 5,000 of the installer run before every version.

Start with a test user at every new company. [FIRST-REAL-TEST.txt](FIRST-REAL-TEST.txt) goes through it step by step.

## For developers

| Where | What |
|---|---|
| [README.txt](README.txt) | The full guide, which is installed with the app |
| [FIRST-REAL-TEST.txt](FIRST-REAL-TEST.txt) | The first test in a real tenant |
| `src` | The app: windows in C#, the engine in PowerShell |
| `installer` | Setup and the uninstaller |
| `docs/pictures` | The pictures on this page |

The app needs Windows 10 or 11 with .NET Framework 4.8 and Windows PowerShell 5.1. It builds with the tools that come with Windows:

```powershell
.\build.ps1 -Out C:\Temp\offboarder
.\installer\build-setup.ps1 -App C:\Temp\offboarder -Out C:\Temp\offboarder-setup
```

To look around without touching a real tenant, start `M365Offboarder.exe --demo`.
