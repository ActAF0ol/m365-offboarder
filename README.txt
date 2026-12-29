M365 Offboarder
===============

Offboards Microsoft 365 users for any client you manage: block sign-in, reset the password,
remove groups, roles and licenses, convert the mailbox, forward mail, set an automatic reply
and more. You choose which steps to run.

Most steps have worked in a real tenant, for one test user on December 28, 2026. Some steps are not
proven for real yet. Start with a test user too: FIRST-REAL-TEST.txt says how, and which steps.

WHAT YOU NEED
- Windows 10 or 11, with .NET Framework 4.8 and Windows PowerShell 5.1. Current versions of
  Windows have both.
- An internet connection. If a proxy or firewall is in the way, it has to let Microsoft 365
  through, and the PowerShell Gallery to install Microsoft's modules.

INSTALLING WITH SETUP
- If you got a zip, extract it first. Inside the zip, Setup doesn't find the "Clients" folder.
- Start Setup.exe and follow the pages. Windows asks for administrator rights, because the app goes
  to C:\Program Files\M365 Offboarder. You can choose another folder on a hard disk of this PC, if it
  is new or empty. Program Files is the safest place: in a folder elsewhere that is there already,
  other users of the PC may be able to change the app. Setup asks you first in that case.
- Setup adds icons to the Start menu and, if you like, to the desktop. This guide and
  FIRST-REAL-TEST.txt are in the program folder.
- Setup is not signed, so Windows says "Unknown publisher" and SmartScreen may warn you. If you
  trust where you got the file, choose More info, then Run anyway.
- If a folder named "Clients" is next to Setup.exe, its client files are installed too. The app adds
  them once, on its first start on a PC. Those files hold a real client's details (domain, forwarding
  address, SharePoint site), so don't pass that folder on to people outside your company. Setup.exe
  alone has no client details in it.
- If you already have clients in the app on this PC, it doesn't add those files. Import them on the
  Clients page. Setup puts them into the folder "Clients" in the program folder.
- To update, start the newer Setup.exe. Close the app first. Your clients, settings and history stay.
- To remove the app, open Settings > Apps > Installed apps in Windows, find M365 Offboarder and
  choose Uninstall. Your clients, settings, history and results stay on the PC. WHERE FILES ARE SAVED
  below says where they are, in case you want to delete them too.

WITHOUT SETUP
- You can also run M365Offboarder.exe from any folder on a local disk of this PC. If you got a zip,
  extract it first. Don't start the app from inside the zip or from a network drive.
- Keep the "Clients" folder next to M365Offboarder.exe. Clients in it are added once, on the first
  start.
- If Windows asks again every time you connect, right-click the exe, choose Properties, check
  Unblock and choose OK.

FIRST START
- The app needs two PowerShell modules from Microsoft: Microsoft.Graph.Authentication and
  ExchangeOnlineManagement. If one is missing, the app offers to install it for your Windows
  account from the PowerShell Gallery when you connect. It only uses versions that should work
  together (Graph 2.39.0 to 2.41.2 with Exchange 3.11.1). Other versions can stay installed.

THE LIST OF COMPANIES
- The app opens on the Clients page, with a list of your companies. No company is chosen until
  you choose one, also when there is only one in the list.
- Choose Connect on a company's row. That makes it the active client and starts the sign-in. If you
  are signed in there already, the button says Open and only takes you there.
- The row says when you last connected: "Connected today", "Connected Dec 3" or "Not connected
  yet". The company you connected to last is at the top.
- "Connected before" means that an older version of the app connected and did not save the date.
- That date is about this PC only. It is not in a client file that you export.
- The three dots on a row hold Edit, Duplicate, Export to a file and Delete.
- The active client's color tints the app. Check the name, domain and color before you run
  anything.

ADDING A COMPANY
- On the Clients page, choose "Add a client". You only need a name and the domain from their
  email addresses. Everything else can wait.
- Or import a client file from a colleague. You see it first and can change it before you save.
- The first time you connect, the app checks that the tenant owns that domain and remembers the
  tenant. After that it refuses to work in any other tenant for this client.
- Exported client files do not contain the tenant ID. The next technician connects to verify it.
- A new client has no office name, and the step "Set office name" is off. All other steps are on.
  If you want the office field to say something, such as "Former employee", enter that text and
  turn the step on.
- A client from an older version of the app keeps its office name. Edit the client to clear the
  name and turn the step off.

SIGNING IN THE FIRST TIME AT A CLIENT
- You sign in twice, because Exchange has its own sign-in. The app says which one it is: "Sign-in 1
  of 2: Microsoft 365", then "Sign-in 2 of 2: Exchange". Choose the same admin account both times.
- During the sign-in the app shows a small window called "Microsoft sign-in". Microsoft's own window
  should open on top of it. If something covers it, click "Microsoft sign-in" in the taskbar.
  Nobody has confirmed yet that it always opens there. If you don't see Microsoft's window, move or
  minimize the app and look behind it.
- Microsoft ends a sign-in that takes too long, so have your second factor ready.
- To stop, choose Cancel in the app. If a Microsoft window is still open then, close it.
- Microsoft asks to approve the permissions of "Microsoft Graph Command Line Tools". A Global
  Administrator can do that. Other admins may be told to ask for approval.
- If you check "Consent on behalf of your organization", the approval counts for everybody in that
  tenant. Leave it unchecked to approve only for yourself.
- If Windows offers to use the account in all apps, choose this app only. Otherwise the client's
  admin account is added to this PC.
- The offboarding log and the OneDrive copies need one more permission, for SharePoint. Microsoft
  asks for it when you connect to a client that has one of the two.

THE ADMIN ACCOUNT
Global Administrator is simplest. Otherwise the account needs all of these roles:
User, Groups, Exchange, Privileged Role and License Administrator.
To offboard somebody who is an admin, you need Global Administrator or Privileged Authentication
Administrator. Without it, blocking sign-in and resetting the password can be refused.
If the client has the offboarding log on, the account also has to be allowed to add files to that
site. For OneDrive copies it also needs the SharePoint Administrator role, and it has to be allowed
to add files to the library where the copies go.
You can't offboard the account you are signed in with.
The account must belong to the client's own tenant. Guest and partner (GDAP) accounts are refused,
because Exchange could open your own company's tenant instead of the client's.

SIGNING IN WITH A CERTIFICATE INSTEAD
For an app registered in the client's tenant, with its certificate installed on this PC. In Entra:
- Give the app these Microsoft Graph application permissions: Directory.ReadWrite.All,
  AppRoleAssignment.ReadWrite.All, User.EnableDisableAccount.All,
  RoleManagement.ReadWrite.Directory, User-PasswordProfile.ReadWrite.All and
  User.RevokeSessions.All. For the offboarding log or the OneDrive copies, add
  Sites.ReadWrite.All.
- Give it Office 365 Exchange Online: Exchange.ManageAsApp. Then grant admin consent for all.
- Give the app the Exchange Administrator role. To reset passwords it also needs User
  Administrator. For people who are admins it needs a higher role, such as Privileged
  Authentication Administrator.
- Create the certificate with a CSP key provider. Exchange does not accept CNG certificates.

OFFBOARDING LOG: THE STATUS FILE IN SHAREPOINT
- The app can upload the status file to SharePoint after every offboarding. It is a spreadsheet
  that opens in Excel and shows what was done. Passwords are never in it.
- It is your choice for each client, and it is off until you turn it on. Add or edit the client,
  go to "Offboarding log" and turn on "Upload status file to SharePoint".
- Open the SharePoint site or library in a browser and paste its address. If you paste a site, the
  files go into its Documents library. The app makes the right address out of what you paste and
  shows an example of where the file goes.
- There the app makes a folder with the date, in it one with the person's first and last name, and
  puts the status file in it. The file has only that person in it.
- On the Steps page, the section "SharePoint" has "Upload status file to SharePoint" and "Copy
  OneDrive to SharePoint". You see the ones that are turned on for the client. Untick the status
  file there if you don't want it for this offboarding.
- If the upload fails, the offboarding still counts. The results screen says why, and the status
  file is on this PC as always.
- If you turn it off for a client, the address stays saved.

CHOOSING THE PEOPLE
- Search by name or email address, or choose "Paste or import a list". You can paste addresses,
  a table or a whole email, or choose a .csv or .txt file.
- If a table has more than one column with addresses, the app asks which one has the people who
  are leaving.
- Addresses in the From, To and Cc lines of a pasted email are left out.
- Anyone the text only mentions, such as a manager who gets the mail, is shown as a question.
  Only the people you tick are added.
- Nothing changes until you confirm on the Review page. Read that page for every person.

AUTOMATIC REPLIES
- Every client has its own reply templates. No other client can see or use them.
- A new client starts with one template, "Default Auto Reply". Change it to fit the company.
- One template is the default. Every offboarding of that client starts with it.
- To use another one for this offboarding, choose it from the drop-down at the step "Set
  automatic reply".
- "Edit templates" is where you add, change, rename or delete templates, and choose the default.
  What you save there counts from now on, for this client only.
- After you add templates, don't edit companies in an older version of this app. It keeps only
  the default template and drops the others. It also loses the library for the OneDrive copies and
  the step that makes them.
- You can also change the text for this offboarding only. Then it says "Changed for this run".
  The template stays as it was, and the next offboarding starts with the default again.
- {Name}, {Company} and {ForwardTo} in the text are filled in for you: the person, the company
  and the address where the mail goes.
- A client always has at least one template. If you delete the default, another one becomes the
  default.
- The reply goes to people inside and outside the company. Exchange answers each sender only once.
- If mail is forwarded without keeping a copy in the old mailbox, Exchange sends no automatic
  reply. The app warns you.

COPYING A ONEDRIVE TO SHAREPOINT
The step "Copy OneDrive to SharePoint" copies the files in a person's OneDrive to a new folder in a
SharePoint library of the same company. It changes nothing in the OneDrive. The first real copy
worked, but it was only one small file and three folders. Try it with a test user first: run 6 in
FIRST-REAL-TEST.txt.

Who has this step
- Every client for which you turn it on, when you add the client or later: Clients, the three dots,
  Edit, "OneDrive copy", "Offer to copy OneDrives to SharePoint".
- A field opens for the "SharePoint site or library". Open the site or the library in a browser, copy
  the address from the browser and paste it there. The app makes the right address out of it:
    A site, its home page or its contents   The copies go into its Documents library
    A library                               The copies go directly into it
    A folder or file in a library           The library is used, not the folder
  A "Copy link" sharing link doesn't say which library it leads to. Open it in the browser and paste
  the address you see then.
- The example below the field shows where the files of somebody called Alex Morgan would go:
    contoso.sharepoint.com/sites/UserArchive/Shared Documents
      Alex Morgan                           The new folder. The app makes it by itself
        All files and folders from Alex's OneDrive
- The library has to be in the same company (tenant) as the people who leave.
- After that the step is on the Steps page of each offboarding. To have it ticked from the start,
  tick it under "Default steps" in the client's settings.

Before the run
The app can't open somebody else's OneDrive until you get access to it. For each person:
1. Open the Microsoft 365 admin center with the same admin account as in the app.
2. Go to Users > Active users, click the person and open the OneDrive tab.
3. Under "Get access to files", choose "Create link to files".
4. In the app, go on to the Review page and choose "Check access". This only looks. It says how many
   files there are, or what is wrong.
- It can take a few minutes until the access works. Microsoft doesn't say how long. Wait, then check
  again. If you got the SharePoint Administrator role only just now, that can take an hour, and a
  day if you got it through a group.
- To go on without a copy for somebody, check "Leave out". The licenses are then removed as usual.
- With a certificate sign-in, steps 1 to 3 are not needed.

The new folder
- It gets the person's name. If there is a folder with that name already, the Review page asks for
  another one. The app never uses a folder that is already there.
- If somebody makes a folder with that name after the review, nothing is copied for this person and
  the licenses stay.

What happens in the run
- First the other steps are done for everybody, such as "Block sign-in" and "Sign out everywhere".
  Nobody's account stays open while the files of somebody else are copied. Then all copies start,
  and they go on at the same time.
- Microsoft does the copying, not the app or this PC. A bar shows how far it is, such as "3 of 4
  files and folders have arrived", and how long it has been running.
- It is slow. The first real copy, one small file and three folders, took about 11 minutes. Many
  files can take hours. The bar can stand still for minutes. That is not an error.
- The app waits until every file is there. Only then it removes the licenses. Keep the app open and
  the PC on until then. The PC doesn't go to sleep by itself during a run, but don't close a laptop.
- If you don't want to wait, choose "Finish later". It counts for all copies of the run. Microsoft
  goes on by itself, and you can close the app after the run.
- If nothing new arrives for an hour, the app stops waiting by itself.
- If a copy isn't complete at the end of the run, that person's licenses stay, and so do groups that
  give the person a license.
- "Show commands" shows the PowerShell commands of the copy live, with Microsoft's answers. One
  command starts the whole copy. The others make the folder, look and check. Keys are hidden. The
  commands are only shown, never saved. After the run they are on the results page until you
  leave it.

Finishing the copy
Only for a copy that wasn't complete at the end of the run, for example after "Finish later". The
run that finishes it shows the bar and waits, too.
- Choose "Check the copy and finish" on the results screen or in History, after an hour or so, or
  the next day if there are many files. Too early does no harm. The app reminds you at every start.
- The Review page opens again. If it lists missing files, that list is from the last check. Choose
  "Check access and archive" to see what has arrived since. This only looks.
- After you confirm, the app compares the OneDrive with the folder. If Microsoft is done and
  something is missing, it copies that. When every file is there, it removes the licenses.
- Keep your access until then, and don't delete the account. Don't rename or move the new folder.
- Until then, no other run can remove this person's licenses or groups. The Review page says so.
- Some files can never be copied, for example because the path is too long. If something is still
  missing after a check, the next review offers to finish without it, for example "Finish without
  the 3 files or folders that are missing". Save those files another way before you check that box.
  The licenses are removed then, and the missing files are gone when the OneDrive is deleted.

Good to know
- Your admin account keeps its access to the OneDrive until somebody removes it or the OneDrive is
  deleted.
- Microsoft copies at most 30,000 files and folders or 100 GB per person. If there is more, the app
  copies nothing. Copy those files by hand.
- Not copied: sharing, older versions, original dates, shortcuts to other people's files, and files
  that Microsoft marks as harmful.
- Everybody who can open the library can read the copies.
- Office files can have a slightly different size after the copy, because SharePoint can write a
  little into them. That is normal. The app mentions it, so open one or two of them.
- The app compares a OneNote notebook only by its name. Open it in the library after the copy.

DEMO MODE
Run: M365Offboarder.exe --demo
It works on a made-up tenant and shows "Demo: nothing real is changed". Demo mode keeps its own
clients, settings, history and results, so nothing you do there touches your real clients.

FIRST RUN FOR A REAL CLIENT
1. Create a test user in the client's tenant, with a license and a mailbox. Add it to a group and
   a distribution list.
2. Connect, choose only that user, and choose the steps you normally use.
3. Read the Review page, run it, then compare the results with the Microsoft 365 admin center.
4. Send the test user an email from outside to check forwarding and the automatic reply.
Do this once per client before you offboard a real person there. The very first time you use the
app on a real tenant, follow FIRST-REAL-TEST.txt instead. It is longer and goes step by step.

IF A RUN IS CUT OFF
- If the app or the PC stops during a run, the next start shows a note with the client's name, and
  "Show in History" opens what was done, what is unknown and what never ran.
- Check the unknown steps in the Microsoft 365 admin center, then run the same steps for the same
  people again. A new password from the run that was cut off isn't saved anywhere, so the next run
  has to set another one.
- A OneDrive copy that had started goes on at Microsoft. Finish it with "Check the copy and finish"
  in History. If History doesn't show the copy, look in the library for a folder with that name.

WHERE FILES ARE SAVED
- Clients, history and settings: %APPDATA%\M365Offboarder
- Results of each run: C:\Users\<you>\M365 Offboarder\<client>\<date>, unless you set another
  folder in Settings. Avoid folders that sync to OneDrive: these files can hold passwords.
  You get a status CSV, a snapshot of each person from before the changes, an errors log if
  something wasn't fully done, and an invalid users log if your list had addresses nobody has.
  With the offboarding log, each person's part of the status CSV is uploaded to SharePoint too.
- New passwords are shown once, on the results screen. History never contains them. If "Save new
  passwords to a file" is on for the client, they are also written to a plain text file in the
  results folder. Move them to your password manager and delete that file.
- Demo mode: %APPDATA%\M365Offboarder Demo, with its results in the folder "output" there.

WHAT THE STATUS CSV SAYS
It has the same columns as the older offboarding script. The OneDrive copy has no column: see the
results screen or History for that. A cell says one of these:
- Success, or what was done, such as "Removed licenses - ...". If more text follows the licenses,
  read it: something is left to do or to check.
- Set, but Microsoft 365 may block it: mail is forwarded to an address outside the tenant.
- Partly done: read the rest of the cell, something is left to do or to check.
- Failed: it did not work. The errors log says why.
- Skipped: the app decided not to do it, for example to keep a mailbox. The reason follows.
- Nothing to do, or what was missing, such as "No alias", "No license" or "No Exchange license
  assigned to user".
- Not done yet: with OneDrive copies, the licenses come last. If the file still says this after the
  run, the run was cut off.
- Empty: you didn't choose that step.
If you filter the file for problems, look for Failed, Partly done, Skipped and "Set, but", and
read every cell that starts with "Removed licenses". The results screen and the errors log show
the same problems. The file is UTF-8 with a byte order mark, so Excel shows accents correctly.

PEOPLE SYNCED FROM ON-PREMISES ACTIVE DIRECTORY
- Some steps have to be done in Active Directory. The Review page lists them for each person.
- If such a person has a mailbox, the app keeps the licenses. If the company runs Exchange hybrid,
  a sync can turn the shared mailbox back into a user mailbox, and without a license it is deleted
  after 30 days.

WHAT THE APP CAN'T SEE
- Admin roles someone can get by activating membership in a group (PIM for Groups). Check those
  in Entra ID if the client uses them.
- Other products and local accounts. The app only works in Microsoft 365 and Entra ID.

WHAT YOU CAN'T UNDO
There is no undo button. The snapshot lists the person's groups, roles, apps, licenses, email
addresses, forwarding, automatic reply, office and mobile number, so you can put those back by
hand. FIRST-REAL-TEST.txt says where. These are final:
- Reset password: the old password is gone.
- Wipe mobile devices.
- Delete inbox rules. The snapshot has a description of each rule, but no copy to restore.
- Remove licenses: if the mailbox was not converted to a shared mailbox, it is deleted after
  30 days.
"Stop after this step" lets the current step finish. Steps already done stay done.
