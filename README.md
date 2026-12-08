# PC Checkup

A quiet Windows tray app for people who have never heard of the Event Viewer. It checks the
Windows event logs one minute after sign-in and then every hour. It says nothing unless it
finds a known, serious problem. Then it explains the problem in plain English and recommends
one action. It never changes anything without asking.

## Try it

| Command | What it does |
| --- | --- |
| `dist\PCCheckup.exe /demo` | Practice mode with example problems. Changes nothing, and is a safe way to see the Windows permission prompt. |
| `dist\PCCheckup.exe` | Asks whether to install, then runs by the clock. |
| `PCCheckup.exe /demo-notifications` (run the installed copy) | Sends example notifications labeled "Example:". Changes nothing. |
| `dist\PCCheckup.exe /demo-survey` | Previews the install survey. Answers are discarded. |
| Settings > Apps > PC Checkup > Uninstall | Removes the app, its data, and its startup entry. |

## Build

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1
```

This needs only the C# compiler included with Windows. Output is `dist\PCCheckup.exe`, a single
file to share. It needs .NET Framework 4.6.1 or newer, which Windows 10 and 11 normally include.

Test tools (`build\PCCheckup.Tests.exe`):

- no arguments: run all tests
- `--scan`: list what a scan finds on this PC, without alerting
- `--render <folder>`: save a picture of every screen
- `--popup`: drive the real tray app through its notification and window flows, using temporary
  state and fake notifications
- `--updates`: run a real update search and list what would be reported
- `--center`: count this app's notifications in the notification center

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
- **Notification style:** a blue "i", no alarm or urgent modes, and no warning words. Only drive,
  hardware, and known problems play the gentle default sound. A test checks the wording.
- **Double-checks:** a stopped service must still be stopped, a full drive must still be full, and
  errors from USB drives are skipped.
- **Closing or "Remind me tomorrow"** snoozes for 24 hours. After a successful fix, only new events
  can bring the problem back. After a failed fix, it reminds again the next day and suggests getting help.
- **Admin rights:** the app runs with normal rights. Each repair starts a separate process through
  the Windows permission prompt, and that process accepts only a fixed list of actions.
- **Install survey:** after a normal first install, an optional 3-question survey asks about age range,
  computer experience, and usual use. It never appears for upgrades or silent installs, and it isn't
  repeated once answered or skipped. The answers are saved in `survey.json` and do not affect how the
  app behaves.
- **Sending survey answers:** off until `Survey.Endpoint` in `src/Core/Survey.cs` is set to an `https://`
  address. Until then, the survey says answers stay on the computer. Once set, the survey says they'll be
  sent, and finished answers are POSTed once as JSON (`age`, `experience`, `use`, `appVersion`), retrying
  on later checks if offline, up to 20 tries. Any 2xx reply counts as received. There is no ID, so
  answers can't be linked to a person, and a reinstall counts as a new response.
- **Privacy:** the only network use is the Windows Update search, which goes through Windows itself to
  Microsoft, and survey answers if sending is turned on. Data stays in `%LOCALAPPDATA%\PCCheckup`. The activity log contains no event text. Recent
  notes can include program and service names. Reports are saved only when the person asks.

## Adding a rule

Add an entry to `Rules.All` in `src/Core/Rules.cs`, then run the build. The tests check every rule
for missing text and technical jargon. Check new rules against real PCs, because event logs often
contain surprises: Microsoft Store app updates, for example, are logged as Windows Update failures.

## Before a public release

- [ ] Buy a code-signing certificate and sign `PCCheckup.exe`. Without it, Windows shows SmartScreen
      warnings and "Unknown publisher" on every permission prompt.
- [ ] Set the publisher name in `Installer.cs`, and the version in `Program.cs` and `app.manifest`.
- [ ] Test on Windows 10, on a standard (non-admin) account, and at high display scaling.
- [ ] Have someone confirm the event IDs and wording against a real failure for each rule.
- [ ] Add translations. All wording is English, in `Rules.cs` and `Fixes.cs`.
- [ ] Add a way to deliver updates. Today, a new version means running the new `.exe`.
- [ ] Add a privacy statement and a support contact.
- [ ] Set up a server to receive survey answers, set `Survey.Endpoint`, and avoid storing IP addresses
      with the answers. Any web request reveals an IP address to the server.
- [ ] Get privacy advice on the survey. Age data and the "Under 18" choice may bring legal duties,
      such as GDPR in Europe and children's privacy rules. Link the privacy statement from the survey.
