# PC Checkup

**Version 0.5.0 Personal**

A quiet Windows tray app for people who have never heard of the Event Viewer. It checks the
Windows event logs one minute after sign-in and then every hour. It says nothing unless it
finds a known, serious problem. Then it explains the problem in plain English and recommends
one action. It never changes anything without asking.

## Try it

| Command | What it does |
| --- | --- |
| `dist\PCCheckup-Personal.exe /demo` | Practice mode with example problems. Changes nothing, and is a safe way to see the Windows permission prompt. |
| `dist\PCCheckup-Personal.exe` | Asks whether to install, then runs by the clock. |
| `PCCheckup.exe /demo-notifications` (run the installed copy) | Sends example notifications labeled "Example:". Changes nothing. |
| `dist\PCCheckup-Personal.exe /demo-survey` | Previews the install survey. Answers are discarded. |
| Settings > Apps > PC Checkup Personal > Uninstall | Removes the app, its data, and its startup entry. |

## Build

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1
```

This builds `dist\PCCheckup-Personal.exe` and runs its tests.

| Folder | What's in it |
| --- | --- |
| `src/Core`, `src/App` | The app. Most changes belong here. |
| `src/Personal` | The personal edition's label and settings |
| `survey-server` | The small web service that receives survey answers. Not part of the program. |

The version is set in `src/Core/AppInfo.cs` and `app.manifest`. A test checks that they match. The version and
edition are shown in the tray menu, in Settings > Apps, and in the file's Properties > Details.

This needs only the C# compiler included with Windows. The program is a single file to share. It needs .NET Framework 4.6.1 or newer, which Windows 10 and 11 normally include.

Test tools (`build\PCCheckup.Tests-Personal.exe`):

- no arguments: run all tests
- `--scan`: list what a scan finds on this PC, without alerting
- `--render <folder>`: save a picture of every screen, plus `dark-*` pictures of the main screens in the dark look
- `--popup`: drive the real tray app through its notification and window flows, using temporary
  state and fake notifications
- `--updates`: run a real update search and list what would be reported
- `--center`: count this app's notifications in the notification center
- `--test-survey-send <url>`: send one example answer to a survey server, to check that it works

## How it behaves

- **Schedule:** starts at sign-in, checks after 60 seconds, then hourly. After sleep it checks right
  away. It looks back over the events for each rule's window (up to 30 days), so nothing is missed
  while the PC is off.
- **Live checks:** the app asks Windows to report new errors as they're logged, then checks about 5
  seconds later, at most once a minute. The hourly check stays as a backup.
- **Never a pop-up:** the app only speaks through notifications. Its window opens only when someone
  clicks a notification or the tray icon. If notifications are turned off, only the tray icon shows a problem.
- **Known problems:** the rules in `src/Core/Rules.cs` get a calm notification. Important ones are
  repeated daily until dealt with, others weekly, and right away whenever the problem happens again.
  Problems the person hid or chose "remind me later" for stay quiet.
- **All other errors:** errors in the Application, Security, Setup, and System logs get a plain-English
  notification (`src/Core/Notes.cs`) every time they happen, with no daily limit and no waiting period
  for repeats. Live checks run at most once a minute, so errors within the same minute arrive together.
  Errors the app recognizes as harmless go straight to the notification center without popping up.
  Everything else pops up, including errors from sources it doesn't recognize. Related errors share
  one notification, and a repeat replaces its earlier one in the notification center. Each check sends
  up to 3, and any others follow about a minute later. Errors from before the app first ran are never
  mentioned. Warnings aren't included.
- **Security log:** Windows blocks it from normal programs. One permission prompt, offered at install and
  in the tray menu, adds the account to the read-only Event Log Readers group. It works from the next
  sign-in, and everything else works without it.
- **Updates:** checked 5 minutes after startup, then daily. It only searches, and never downloads or
  installs. It reports Windows updates and hardware updates that manufacturers publish through Windows
  Update. Antivirus definitions and other software are left out, and so is anything offered only
  through a manufacturer's own app.
- **Run time:** past 2 days without a restart, it suggests one action based on current use: finish
  pending updates, then free up memory, then clear drive space, then a general restart. It repeats at
  most daily, replaces its old notification, and clears after a restart. The Restart button only opens
  a confirmation screen. Sleep and, with Fast Startup on, "Shut down" don't reset the clock.
- **Appearance:** light, dark, or "Match Windows" (the default, which follows Windows' app mode and changes
  with it). Choose it under Appearance in the tray menu. Open windows change straight away, including the title bar
  and scrollbars. High contrast mode always uses the system's own colors. A test checks that every text color in
  both looks meets WCAG AA contrast (4.5 to 1).
- **New versions:** the app looks for a new version of itself 10 minutes after startup, then daily, or when someone
  chooses "Check for a new version" in the tray menu. It sends a notification once per version, then weekly. Nothing
  is downloaded until the person chooses "Update now". Then the app downloads the new version, checks it, replaces
  itself, and comes back. Settings, history, and survey answers are kept, and the survey isn't shown again.
- **Update safety:** each release is signed with a private key that isn't on GitHub. The app refuses anything that
  isn't signed with it, was changed, is for the other edition, or is older than what's installed.
- **Notification style:** a blue "i", no alarm or urgent modes, and no warning words. Only drive,
  hardware, and known problems play the gentle default sound. A test checks the wording.
- **Double-checks:** a stopped service must still be stopped, a full drive must still be full, and
  errors from USB drives are skipped.
- **Closing or "Remind me tomorrow"** snoozes for 24 hours. After a successful fix, only new events
  can bring the problem back. After a failed fix, it reminds again the next day and suggests getting help.
- **Admin rights:** the app runs with normal rights. Each repair starts a separate process through
  the Windows permission prompt, and that process accepts only a fixed list of actions.
- **Install survey (Personal only):** after a normal first install, an optional 3-question survey asks about age range,
  computer experience, and usual use. It never appears for upgrades or silent installs, and it isn't
  repeated once answered or skipped. The answers are saved in `survey.json` and do not affect how the
  app behaves.
- **Sending survey answers:** answers go to `Survey.Endpoint` in `src/Core/Survey.cs`, and the survey says so. If it's
  empty, nothing is sent and the survey says answers stay on the computer. Finished answers are POSTed once as JSON (`age`, `experience`, `use`, `appVersion`), retrying
  on later checks if offline, up to 20 tries. Any 2xx reply counts as received. There is no ID, so
  answers can't be linked to a person, and a reinstall counts as a new response. Answers are never sent if the
  person chose "Under 18", or if they answered when the survey said answers stay on the computer. The server is
  in [`survey-server/`](survey-server/README.md). It stores the choices, the app version, and the day.
- **Privacy:** the only network use is the Windows Update search, which goes through Windows itself to
  Microsoft, the daily look for a new version on GitHub, and finished survey answers. The new version
  check sends nothing about the person or computer, but like any web request it shows GitHub the IP address.
  Data stays in `%LOCALAPPDATA%\PCCheckup`. The activity log contains no event text. Recent
  notes can include program and service names. Reports are saved only when the person asks.

## Releasing a new version

1. Raise the version in `src/Core/AppInfo.cs` and `app.manifest`.
2. Commit and push to `main`.
3. Run this. It builds, tests, and signs the program, and puts it on GitHub as a release:
   ```powershell
   powershell -ExecutionPolicy Bypass -File release.ps1 -Notes "What's new, in plain words." -Publish
   ```
   Leave out `-Publish` to prepare everything in `release\` without publishing.

Installed copies find it within a day. People see the `-Notes` text under "What's new".

**The signing key** is `%USERPROFILE%\.pccheckup-signing\update-key.xml`. Keep a private backup, and never add it to
this repo. If it's lost, installed copies can't be updated, and everyone has to run a new `.exe` by hand. If someone
else gets it, they could sign a fake update.

Versions before 0.5.0 can't update themselves, so they need 0.5.0 installed by hand once.

## Adding a rule

Add an entry to `Rules.All` in `src/Core/Rules.cs`, then run the build. The tests check every rule
for missing text and technical jargon. Check new rules against real PCs, because event logs often
contain surprises: Microsoft Store app updates, for example, are logged as Windows Update failures.

## Before a public release

- [ ] Buy a code-signing certificate and sign the program. Without it, Windows shows SmartScreen
      warnings and "Unknown publisher" on every permission prompt.
- [ ] Set the publisher name in `Installer.cs`, and the version in `AppInfo.cs` and `app.manifest`.
- [ ] Test on Windows 10, on a standard (non-admin) account, and at high display scaling.
- [ ] Have someone confirm the event IDs and wording against a real failure for each rule.
- [ ] Add translations. All wording is English, in `Rules.cs` and `Fixes.cs`.
- [ ] Add a privacy statement and a support contact.
- [ ] Get privacy advice on the survey. Age data may bring legal duties, such as GDPR in Europe. "Under 18"
      answers are never sent. Link the privacy statement from the survey.
