# PowerTray

Lightweight Windows tray utility for laptop power, battery, thermal, and process monitoring. It can switch Dell BIOS battery charge settings through Dell Command | Configure `cctk.exe` when Dell hardware/tools are available, and it shows live graphs of battery, CPU, temperature, memory, GPU, disk and network above a list of every process and what it costs on battery.

<img src="assets/main_view.png" alt="PowerTray main dashboard" width="760">

## Status

PowerTray is an early public beta. It was designed and tested on a Dell XPS 14 (2026), and Dell battery mode switching should also work on other Dell laptops supported by Dell Command | Configure. Hardware support can vary by model, BIOS version, Windows version, and available sensors.

## Requirements

- Windows 11 x64
- .NET 10 Desktop Runtime (x64): the installer downloads it from Microsoft when it is missing. To build PowerTray, the .NET 10 SDK.
- Dell Command | Configure Application is required for Dell BIOS battery charge setting changes. Download it from Dell: [Dell Command | Configure Application](https://www.dell.com/support/home/en-us/drivers/DriversDetails?driverId=F2V9N).
- Optional: the [PawnIO](https://pawnio.eu) driver, to show the CPU temperature on Intel processors. The installer contains it.
- Optional: HWiNFO with Shared Memory Support, if you want its sensors instead, for example for fan speeds

Default `cctk.exe` paths checked automatically:

- `C:\Program Files (x86)\Dell\Command Configure\X86_64\cctk.exe`
- `C:\Program Files\Dell\Command Configure\X86_64\cctk.exe`

If neither path exists, open Settings and browse to `cctk.exe`.

Dell thermal profile names vary by model. For the Ultra Performance selection,
PowerTray tries `UltraPerformance` and, if Dell reports that value as unsupported,
retries with `Performance`. Both readback names appear as Ultra Performance in
the dashboard.

## Install

Use the installer from the release page. The installer requests administrator access because it registers the optional PowerTray battery-impact helper service. It always installs in `C:\Program Files\PowerTray`: the helper service has all rights, and in another folder any user could replace it. When an older version is installed elsewhere, uninstall that first; settings and history stay.

If the .NET 10 Desktop Runtime is missing, the installer downloads it from Microsoft (about 60 MB), checks that Microsoft signed it, and installs it. The last page before the installation says so.

If the PawnIO driver is missing, the installer offers to install it, so PowerTray can show the CPU temperature. Untick it if you do not want a driver; everything else works without it. Other sensor tools use the same driver, so uninstalling PowerTray leaves it: remove *PawnIO* under Installed apps if nothing else needs it.

The helper service lets the tray app read Windows battery impact data, the CPU temperature and the network use of each app without running the full UI as Administrator. The dashboard, settings, power-plan switching, battery history, and basic monitoring work without running PowerTray as Administrator.

## Build

From the repo root:

```powershell
dotnet build .\PowerTray.slnx -c Release
```

The projects use `UseAppHost=false` by default, so CLI builds produce `PowerTray.dll` and `PowerTray.Service.dll`. Run the tray app from the build output with:

```powershell
dotnet PowerTray.dll
```

To build the installer, install [Inno Setup 6](https://jrsoftware.org/isinfo.php) and run:

```powershell
.\installer\build-installer.ps1
```

It downloads the official PawnIO setup once (checked against a fixed hash), publishes `PowerTray.exe` (with the app icon, precompiled with ReadyToRun for faster startup) and the helper service, then writes `.private\dist\PowerTraySetup.exe`. The version comes from `Directory.Build.props`. When something else holds the new file for a moment, such as an antivirus, the script tries again by itself.

To sign PowerTray, the setup and its uninstaller, pass the thumbprint of a code signing certificate in your own certificate store:

```powershell
.\installer\build-installer.ps1 -CertificateThumbprint <thumbprint>
```

The checks in `tests\` are console apps; CI runs ThermalChecks and MonitoringChecks on every push. It also builds the setup, installs it on a Windows without .NET 10, looks whether PowerTray and its helper service work, and removes it again (`installer\check-setup.ps1`, which also runs in Windows Sandbox):

```powershell
dotnet run --project .\tests\PowerTray.ThermalChecks -c Release
```

## Admin Behavior

The app does not require administrator rights for the dashboard, settings, reading current status, power-plan switching, or normal battery history. Dell BIOS battery and thermal mode changes need administrator rights because they are applied through Dell Command | Configure.

When the helper service is installed, it applies these Dell changes for the tray app without a UAC prompt. It accepts only a fixed list of charge and thermal modes and runs only `cctk.exe` from Dell's install folder. Any user signed in at this PC can use it to change those modes; services and network logons cannot. Without the helper service, PowerTray launches only the needed command through UAC, captures the elevated `cctk.exe` result through a temp JSON handoff, and shows the command result in the dashboard status area.

Windows battery impact data also needs elevated access. The installer registers a local helper service named `PowerTrayBatteryImpact` for this, so the tray UI can stay unelevated. If the helper service is not installed or not running, PowerTray shows a message in the battery impact panel instead of silently failing.

The app does not repeatedly write BIOS settings. It writes the battery charge mode only when you choose one, when **Have it full by** starts at its time, and when **Charge to Full Once** or **Have it full by** switches back to your earlier mode. It writes the thermal profile when you choose one, or when a thermal rule you turned on (power source, power plan, or Wi-Fi) calls for a change.

## Uninstall

Uninstall PowerTray from Windows Settings > Apps > Installed apps. The uninstaller removes the `PowerTrayBatteryImpact` helper service.

User settings and logs are stored under `%AppData%\PowerTray`. You can delete that folder after uninstalling if you want to remove local app data too.

## Battery Presets

- Battery Health: `Custom:50-80`
- Balanced: `Custom:70-90`
- Charge to Full: `Standard`
- Primarily AC Use: `PrimAcUse`
- Adaptive: `Adaptive`

The custom ranges can be changed in Settings.

**Charge to Full Once** (battery menu and tray menu) switches to `Standard` for one charge, then switches back to the mode you had: when the battery reaches 100% on the charger, or when the charger has been unplugged for more than a minute. Picking any mode by hand cancels it. The switch back runs through the helper service, or through one UAC prompt without it; if it fails, PowerTray says so and leaves the mode for you to pick.

**Have it full by** (the *Battery* card of the Live tab, and *Charge to Full by a Time...* in the battery menu and tray menu) keeps the battery at its limit and reaches 100% just before a time you pick within the next 24 hours. That is easier on the battery than being full all night. It works once: pick a time again the next day. Afterwards your earlier mode comes back, as with *Charge to Full Once*.

- PowerTray learns how fast this PC charges from the last 7 days and starts half an hour earlier than that needs.
- It needs the helper service, because nobody is there at night to answer an administrator question.
- On the charger it keeps the PC awake until the charge starts; the screen may turn off. Leave the lid open and do not put the PC to sleep: Windows then stops PowerTray, and the charge starts only after waking. Once it is charging, the PC may sleep.

**Drain alert**: set *Drain alert watts* in Settings to get a notification when the battery drains at least that much on average for 5 minutes, with the busiest CPU process named. It needs background readings while the dashboard is closed, and repeats at most every 30 minutes.

**App alert** (on by default at 20%, *App alert CPU %* in Settings, 0 turns it off): names an app that used at least that much of the whole CPU on average for 10 minutes on battery. It says how much longer the battery would last without the app, and has two buttons: *Slow it down* (Efficiency mode) and *Show* (the Apps tab with that app). It needs background readings while the dashboard is closed, and repeats at most every 2 hours per app.

**Forgotten app alert** (on by default after 30 minutes, *Forgotten app alert, minutes* in Settings, 0 turns it off): names an app that has kept working on battery all that time although you did not use it, for example a script or a page left open. It can also be a job you want, so PowerTray only asks: *Slow down*, *End* (asks once more) or *Show*. Apps that play sound are left out. It needs background readings while the dashboard is closed, and repeats at most every 2 hours per app.

**Too hot alert** (on by default, *CPU too hot* in Settings): tells you when the processor was at 95 °C or more, or slowed itself down because of the heat, for most of the last 3 minutes, and which app did most of the work. Buttons: *Slow it down* (Efficiency mode), *Use Balanced* when the power plan is Performance, and *Show* (the temperature on the Apps tab). It works on the charger too, needs background readings while the dashboard is closed, and repeats at most every 2 hours.

**Memory alert** (on by default at 90%, *Memory alert, % in use* in Settings, 0 turns it off): tells you when the memory of the PC stays that full for a minute, and which app has the most. Buttons: *End* (asks once more) and *Show* (the memory on the Apps tab). It needs background readings while the dashboard is closed, and repeats at most every 2 hours.

**What used your battery** (on by default, *Summary when plugged in* in Settings): when you plug in after at least 10 minutes on battery, a small window says how long it was, how much it used, and the five apps that used the most. *Slow on battery* next to an app runs it in Efficiency mode whenever you are on battery.

**Weekly report** (on by default): once a week, from Monday on, a small window lists the five apps that used the most battery in the last 7 days, and how much more or less that is than in the 7 days before. *Show* opens the Apps tab with the same numbers. It needs at least an hour on battery in those days, recorded with background readings on or the dashboard open.

**Battery lasts shorter** (on by default, *Battery lasts shorter than before* in Settings): tells you, at most once a week, when the last 3 days on battery used at least 25% more watts than the 11 days before, and what the likely reason is: a new app, an app that does more, or a brighter screen. It needs an hour on battery in the last 3 days and 3 hours before that, and counts only time with the screen on.

**App got busier with an update** (on by default): PowerTray remembers the version of each app. When a new version uses at least half as much CPU or GPU again as the one before, it tells you once, with both numbers. It compares the time the app was running, and needs three hours with the old version and two with the new one. A higher number can also come from doing more with the app.

**Do not warn me about this app**: *Don't warn again* on an alert, or *Don't warn me about it* when you right-click the app. *Apps* in Settings lists these apps and takes them back. The memory alert still comes, because it is about the whole PC.

**Mouse or headset low** (on by default, *Battery of a mouse or headset low* in Settings): tells you once when a connected Bluetooth device has 20% battery or less, and again only after it was charged. It works for devices that tell Windows their battery level, and needs background readings while the dashboard is closed.

**Quiet during full screen** (on by default, *Wait until a film, game or presentation is over* in Settings): alerts wait while an app fills the whole screen and come together afterwards. Messages about a low battery come at once.

Missed one? *Alerts* on the History tab keeps the last 100 messages.

**Sleep loss alert** (on by default, *Battery loss during sleep* in Settings): notifies you after waking up when the battery lost 5% or more in at least an hour of sleep, at 0.5% per hour or faster. It also says what Windows recorded about that sleep: how much of it was deep sleep, how often it was interrupted, and what ended it. PowerTray must have been running, with background readings on if the dashboard is closed.

**Report of the night** (on by default, in Settings under *Alerts*): once in the morning, after at least 3 hours of sleep, one message with how long the PC was asleep, what the battery lost, how often the sleep was interrupted, which app used the most of it, and what the night before lost.

**Memory that keeps growing** (on by default, *App whose memory keeps growing* in Settings): names an app whose memory only ever went up, by at least 1 GB, and is now at least twice as much. Buttons: *Restart* or *End*, *Show*, and *Don't warn again*. At most once a day per app.

**SSD alert** (on by default, *SSD wears out or has problems* in Settings): tells you once when an NVMe SSD reports a problem, or when 90% of its planned life is used.

**Lower refresh rate on battery** (off by default, *Screen refresh rate* under *Battery* in Settings): lowers the built-in screen to the rate you pick when you unplug, and goes back to your own rate when you plug in or close PowerTray. It never raises the rate. The screen can go dark for a moment. Windows keeps your own rate saved, so signing out also brings it back.

**Screen power saving** (not changed at first, under *Battery* in Settings): the graphics driver of Intel can let the built-in screen use less power by changing the picture a little. Choose a level for battery and one for the charger: the higher, the less power, and the more you may see it in dark pictures. *Off* shows the picture as it is. When PowerTray closes, the driver has its own level again. The choice is there only when the driver and the screen can do it.

<a id="save-battery-by-itself"></a>**Save battery by itself** (off by default, *Save battery button* under *Battery* in Settings): below that level on battery, PowerTray turns on *Save battery* and tells you. The button or the charger puts everything back. If you turn it off by hand, it stays off until you plug in or restart PowerTray. It waits while an app test runs, and Wi-Fi profiles do not change the power plan while it is on. It needs background readings while the dashboard is closed.

**Slow background apps when the battery is low** (off by default, *Slow background apps below battery %* in Settings): below that level, apps that averaged 5% CPU or more over the last 5 minutes run in Efficiency mode if you did not use them in that time. That includes long jobs you started yourself, such as a calculation or a backup. Apps that play or record sound are left alone. An app gets its normal speed back when you switch to it, when it plays sound, or when you plug in. Turning it off by hand for an app holds until you plug in. It needs background readings while the dashboard is closed.

**Charger problem alert** (on by default, *Charger problems* in Settings): PowerTray notifies you when the charger drops out for up to 30 seconds twice within 30 minutes. It also notifies you when, for 10 minutes on the charger, the battery drains at 2 W or more, or charges at under 10 W while below 70%. The 10-minute checks need background readings while the dashboard is closed. It repeats at most every 3 hours.

**Wrong watts**: on battery, PowerTray compares the reported watts with how fast the percentage falls. When the two do not fit, for example because the reading is stuck, it shows the watts that the percentage gives (*using about 14 W*). It notices after the battery has fallen about 4%, and goes back to the reported watts when they fit again.

**Battery wear history**: PowerTray saves the battery's full-charge capacity once a day. *Battery health* on the History tab shows it over time.

## Dashboard Layout

Four tabs with a quick bar above them. The window opens on **Live**. **View** on top hides what you do not need and brings it back: see [Hide and Show Parts](#hide-and-show-parts). You can resize and maximize it. It remembers its place and what you chose on the pages, such as the graph, the period, the sorting and the opened apps, also after a restart.

- **Live** has two parts. On top, what the PC does right now, as graphs that glide along:
  - On the left one card per reading: battery, CPU, temperature, memory, GPU, NPU, disk, network and internet. A card is there only when something reports it. Click one to see it large. **Ctrl+click a second card** for its graph below the first one, for example CPU and temperature; Ctrl+click it again, or the cross, closes it. The battery card shows the watts of the battery on battery and while charging, and those of the CPU otherwise.
  - **CPU** has one small graph per processor; *fast* marks the performance cores. *Overall* shows one graph for all. **Held back by** below the graph says why it does not run faster: heat, the power limit of the PC, a signal from the charger or another part, a limit of Windows or the BIOS, or the Efficiency plan. With few processors full it is the app itself, which cannot use more of them. The power limit and the signal need the helper service of version 0.28.0 or newer; with an older one it says *Unknown*.
  - **Battery** also shows the level, the time left, when it will be empty, and where you unplugged. On the charger: whether it charges, and your Dell charge limits as marks on the bar. Point at it for more. **Make it last until** takes a time from the list and says whether the battery gets there with what the PC uses now. If not, it says what would be enough: first a darker screen (never below 40%, once PowerTray has learned the watts of your screen), then closing the apps that cost the most. PowerTray tells you when the time gets out of reach later. It keeps 5% of the battery, because Windows goes to sleep at about that level.
  - **Where the watts go**: the colored bar below the battery graph splits the watts of the last minute on battery into screen, CPU, graphics and everything else. It is an estimate from what PowerTray learned about your PC (see [Learn Now](#learn-now)). Before that it shows only the processor chip and the rest. With the charger there is no such bar: nothing measures what the whole PC uses then.
  - **Temperature** has a dashed line at 95 °C. From there on the card says *Too hot*. Below the graph it names the apps behind the heat, going by the CPU work of the last 10 minutes, and when the processor last slowed itself down because of it. That last part needs the helper service of version 0.23.0 or newer.
  - **Disk** and **Network** show reading and writing, or download and upload, together in megabytes per second. With more than one drive or network adapter in use, each has its own card. Network counts only real adapters, because a VPN or a virtual switch sends the same bytes through them again.
  - **Memory** shows below the graph what fills it: programs, Windows and drivers, files kept ready, and what is empty. **GPU** shows how much memory the graphics use.
  - **NPU** is the processor for AI, in PCs that have one: how busy it is, and which apps use it.
  - **Internet** (off by default, *Internet check* under *Features* in Settings) shows how long the internet takes to answer, and says where the slow part is: the Wi-Fi, the way to the router, or behind it. Below: the router alone, lost answers, and the strength of the Wi-Fi. It asks only while the Live tab is open. What it asks is under [Settings And Data](#settings-and-data).
  - Switch between the last minute and the last 10 minutes. Point at a large graph for the value at that moment. **Drag over a peak** to open the Apps tab with the apps of exactly that time. *Details* opens the page with longer times.
  - **Your order**: drag a card up or down, or press Ctrl with the up or down key. The order is the same on the Live, Apps and History tabs.
- Below that, **every app and its processes**, highest battery use first. **Drag the bar** between the graphs and the list up or down to give one of them more room; it stays where you leave it. The Apps and History tabs have their own bar.
  - Click a column to sort by it, again to turn the order around. The stronger the color, the larger the share. The header has the totals. Filter by name or process number (PID).
  - **Apps** (what has a window) come first, **Background processes** below. Click a group to close it. *Apps above, background processes below* in Settings turns this off and makes it one list again.
  - The small graph on each line is its CPU use over the last 5 minutes. Each line has its own scale, so it shows when the app was busy, not how it compares with others.
  - The arrow opens an app and shows its processes.
  - PowerShell, Python, Node.js and other scripts count for the terminal, editor or other app they were started in: one line with the watts of all of them. Open it to see each script, or type its name into the filter. *Slow down* and *End* on that line mean all of them. *Scripts under the app they were started in* in Settings turns this off. The Apps tab does the same, from version 0.23.0 on.
  - **Battery** is what the work of the app costs right now, in watts. It uses what PowerTray learned about your PC on battery (see [Learn Now](#learn-now)); until then it goes by the power reading of the CPU. On battery, **You gain** says how much longer the battery would last without the app.
  - **Wake-ups** is how many times a second the app wakes the CPU. An app that does almost nothing but wakes it 100 times a second or more keeps the CPU from resting, and that costs battery: point at the line and it says so. In a narrow window, and beside the details, the column is hidden.
  - **Disk** is what the app reads from and writes to the disks right now. What Windows takes from memory instead does not count.
  - **Network** is what the app sends and receives right now, also inside this PC. Windows tells that to administrators only, so the column needs the helper service of version 0.22.0 or newer. The service counts only while this list is open.
  - **Slow down** runs the chosen app in Efficiency mode, **End** ends it after asking, and **History** opens its page with runs, history and test. Double-click and right-click work too. Windows needs an administrator to end some processes, and PowerTray does not end parts of Windows.
  - **Which app is this?** Drag the target beside the filter onto any window and let go: the list jumps to its process.
  - **Why is it slow right now?** The button beside the target checks the processor, heat, memory, disk and graphics, and says in short lines what slows the PC and which app is behind it: also an app that does not answer, or one that PowerTray itself slows down. The answer changes along until you close it. When nothing holds the PC back, it says so. It cannot see a slow internet.
  - **Restart** in the right-click menu closes an app and starts it again. The app is asked to close first, so it can offer to save your work. It is there for apps with a window, but not for terminals, because what runs in them would be lost, and not while PowerTray runs as administrator.
  - **Details** opens a panel beside the list for the chosen app or process: small graphs of its CPU, memory, GPU, disk and network use over the last 10 minutes, its file, what started it and what it started, and its connections. There you can also change its **priority**, until it closes, and **pause** it. For a priority that stays, see [Rules for One App](#rules-for-one-app).
  - **Pause** stops an app where it is without losing work, for example a long calculation while you are on battery. Its window does not answer until you click *Continue*. Paused apps also go on by themselves when PowerTray closes. It needs Windows 11, and does not work for parts of Windows. A program that waits for an answer from the internet may lose its connection.
  - **Hardware interrupts** is work of drivers. When it is 3% CPU or more, or when you choose it, PowerTray listens for 3 seconds, at most once a minute, and names the busiest driver on the line. *Details* lists the others. It needs the helper service of version 0.28.0 or newer.
  - An app that did something but does not run any more says *ended*.

  The graphs move only while the window is open, and in larger steps on battery.
- **Apps**: which apps use the CPU, the GPU and the battery. See [Apps Tab](#apps-tab).
- **History**: battery, power use, CPU, temperature and memory of a day or a week, with the apps behind it, every sleep, and battery health. See [History Tab](#history-tab).
- **System**: startup apps, services, network connections, short-lived programs, and what this PC is made of. See [System Tab](#system-tab).

The **quick bar** stays at the top of every tab, with the power plan, the screen dimmer and the mode. Everything else that can be switched is in [Controls](#controls).

- **Power plan**: Efficiency, Balanced or Performance, one click each. These are always there.
- **Modes**: several settings with one click, for example *Travel*, *Meeting* or *Work*. See [Modes and Shortcuts](#modes-and-shortcuts).
- **Screen dimmer**: drag the slider. Up to the small mark it lowers the brightness of the built-in screen itself, which saves battery. Behind the mark the picture itself gets darker than the screen can go, with the mouse pointer, Alt+Tab and Start. On a screen whose brightness Windows cannot set, all of it does that and there is no mark. For the picture PowerTray uses the color effect of the Windows Magnifier. While the Magnifier, a Windows color filter or another program uses that, a dark overlay takes its place, which leaves the mouse pointer and Alt+Tab bright and has no colors. Screenshots get darker as well. Administrator questions and the sign-in stay bright. Click the sun to go back to the brightness before the mark or to the last dark level, right-click it for presets, *Warm colors* (less blue) and *Grey picture* (no colors, for reading). *Dim by itself in the evening* under *General* in Settings (off by default) darkens the screen between two times and then goes back to your level; what you change by hand in between stays. With *Own dimmer level for battery and charger* (off by default) the last level you used on battery comes back when you unplug the charger, and the other one when you plug it in. For photos or films, right-click the app and choose *No screen dimmer while it is in front*.
  - **Dark when you are away** (on after 2 minutes when the dimmer is on, under *General* in Settings): on battery, the screen gets very dark when nobody touches the mouse or keyboard for that long, and comes back at the first touch. It waits during films, calls and presentations, that is, while a program asks Windows to keep the screen on.
  - **Slow evening**: with *Dim by itself in the evening* the screen gets dark little by little, over 30 minutes at first. *Gets dark over* changes that, and *Colors in the evening* makes it warm or grey as well. When you move the dimmer meanwhile, it stays where you put it.

The **top buttons**: [Controls](#controls), search, [View](#hide-and-show-parts) and Settings. In a narrow window only their icons are there. About is in Settings.

### Controls

**Controls** at the top opens a panel with a switch for everything, by name. It lies over the window, so nothing moves, and closes when you click somewhere else or press Esc. *Keep open* leaves it there, also the next time; in a very wide window it then stands beside the page. A blue dot on the button says that something is not as usual, for example that *Save battery* is on or the camera is off; point at the button to see what.

- **Save battery**: one click sets the power plan to Power efficiency, halves the screen brightness (never below 20%), lowers the built-in screen to 60 Hz, and runs busy apps you are not using in Efficiency mode. *Save battery button* under *Battery* in Settings chooses how dark the screen gets, and whether it changes the refresh rate and slows apps. Another click puts everything back, and so does plugging in the charger. What you changed yourself in between stays as you set it. External screens keep their brightness. The switch works only on battery. It can also turn on by itself: see [Save battery by itself](#save-battery-by-itself).
- **CPU boost**: with boost the CPU runs faster than its basic speed for heavy work, which needs the most power and heat. Off makes heavy work slower, and the PC cooler, quieter and longer on battery. Battery and charger each have their own choice, also under *Laptop* in Settings, and a mode can have one too. PowerTray changes *Processor performance boost mode* of the Windows power plan and puts it back when it closes. The switch is not there when Windows has boost turned off itself.
- **CPU**: a slider from saving to speed, in five steps. It says how soon the CPU speeds up when there is work, and is the same as *Speed or saving* under *Laptop* in Settings. *Undo* leaves it to Windows again.
- **Highest speed**: the CPU never runs faster than this.
- **Keep awake**: the PC does not fall asleep by itself. *How long* changes that to some hours. See [Screen, Sleep, CPU and Devices](#screen-sleep-cpu-and-devices).
- **Wi-Fi, Bluetooth, Touch screen, Camera**: those your PC has. Below them are the Wi-Fi profiles.
- **Dark theme**: for Windows and its apps.
- **Charging** and **Cooling**: the Dell charge mode and thermal profile. They need Dell Command | Configure.

CPU boost, the CPU slider and the highest speed have one choice for the battery and one for the charger. The title of the group says which one you are changing.

### Hide and Show Parts

The Live page has three parts: the **cards** of the readings, the large **graph**, and the **app list**. The small eye on each part hides it, and the others get its place. **View** on top brings it back; it is blue while something is hidden. View also has *Everything*, *Only apps*, *Only graphs*, and *Cards and apps*, the [small window](#small-window), and whether this window hides by itself, stays until you close it, or stays on top. Without the graph, the cards are one row above the list. Without the cards, the graph keeps the reading you chose last. One part is always there.

Below that, View has a tick for the parts of the top bar and of Controls. Off also stops what they do: without *Modes* no mode starts by itself, and without *CPU boost* boost is as in Windows. The power plans are always there. PowerTray remembers all of it. Settings has the same choices under *Features*, and more.

**Search** (the magnifier, or Ctrl+K) finds apps, services, startup items and settings in one box. Enter or a click opens the page of the app, the line on the System tab, or the setting.

**Who is using this file?** Drop a file or folder on the window, or paste its path into the search box, and PowerTray lists the apps that have it open. In a folder it looks at the first 1,000 files. Windows does not always tell which files of other users or of its own are open.

**Keys**: Ctrl+1 to Ctrl+4 open the four tabs, Ctrl+K searches everything, Ctrl+F goes to the filter of the list, and Delete ends the chosen process after asking.

The first opening after a start takes longest. For 10 minutes after you close it, the window stays ready in memory and opens almost at once; then PowerTray gives that memory back. *Open the window faster* under *General* in Settings (off by default) prepares it 20 seconds after the start and keeps it ready all the time. That takes about 55 MB more memory.

**Turn off what you do not use** under *Features* in Settings. Each switch has a line that says what it does, for the top bar and Controls, the readings, the tabs, every list on the System tab, the work in the background and the items of the tray menu. Off means off: it is not shown, does no work and writes nothing down. CPU, battery and memory are always read, because the rest builds on them. *Simple*, *Normal* and *Everything* set all of it with one click, also in the guide of the first start. The page *Window* only hides things: parts of the Live page, columns and buttons.

### Screen, Sleep, CPU and Devices

**Laptop** in Settings sets these in Windows, each for the battery and for the charger:

- After how long the **screen** turns off, the PC goes to **sleep**, and it **hibernates**.
- What closing the **lid** does. With *Do nothing* the PC keeps running: do not put it into a bag like that, it gets hot.
- Whether it stays **online during sleep**. Offline can save battery at night; mail and messages then arrive only after you wake it.
- **Speed or saving**: how soon the CPU speeds up when there is work, in five steps.
- The **highest speed** of the CPU in GHz. Lower is slower, cooler and quieter.

At first nothing is changed. What you choose counts in all three power plans while PowerTray runs. When it closes, Windows has its own values again, also after a crash, except what you changed in Windows meanwhile. Lines that this PC does not have are not shown.

**Does it work?** After a change PowerTray asks Windows which value it really uses, and for the highest speed it lets one core work for a second and reads its GHz. If something else is stronger, such as a rule of your company, it tells you. The list *By PowerTray* on the System tab shows the result for each choice.

**Find the best "Speed or saving"** measures it for your PC, on battery, in about 16 minutes. PowerTray gives the CPU the same small jobs with each of the five choices and without any, each one twice, and measures the watts. It then names the fastest choice of those that save the most, and how much longer the work takes, with a button to use it. Leave the PC alone meanwhile. It makes no claim when the difference can be chance, or when other apps were busy. The watts are those of this test, not of your own day.

**Keep awake** (in [Controls](#controls), and in the tray menu): the PC does not fall asleep by itself for 1, 2 or 4 hours, or until you turn it off. The screen may still turn off, and closing the lid works as always. Meanwhile the sleep time of Windows is "never", because on battery Windows otherwise stops listening to programs that want to stay awake. It ends when PowerTray closes.

**Devices** (in [Controls](#controls), and in the tray menu) turns Wi-Fi, Bluetooth, the touch screen and the camera off and on. A [mode](#modes-and-shortcuts) can do that too. The touch screen and the camera need the helper service; any user signed in at this PC can switch them through it. They always come back with a restart of the PC; PowerTray then turns them off again until you turn them on.

### Small Window

A small window that stays on top of all others: watts, temperature and CPU use, with small graphs of the last minute, and the three apps that use the most battery right now. *Graphs in the small window* in Settings turns the graphs off. Open it under *View* at the top or in the tray menu, and drag it where you like. A double-click opens the dashboard. It remembers its place, and is there again after a restart if you left it open. PowerTray keeps reading while it is open.

## Apps Tab

The Apps tab shows which apps used the PC, and roughly how much battery each one cost. It looks like the Live tab: cards on the left, one large graph, and a colored table with every app below. Click a column to sort by it.

- **Period**: 10 minutes (default), 1, 6 or 24 hours, or 7 days. Beyond 10 minutes the graph shows averages (1 to 5 minutes, or 1 hour for 7 days), and gaps stay empty where nothing was recorded (sleep, or PowerTray closed).
- **The cards** choose what the graph shows: CPU, temperature, memory, GPU, disk or network. Disk and network are recorded from version 0.22.0 on, temperature and memory from version 0.24.0 on. The table sorts by the same thing. In it, disk use per app is recorded from version 0.23.0 on; network use per app comes from Windows, which counts it all the time, also for days before you installed PowerTray. Windows takes a few seconds to answer, and does not tell whether you were on battery.
  - **Temperature** has a red line at the bottom where the processor slowed itself down because of the heat, and says for how long. The list below it shows the apps by CPU work, which is what makes the heat.
  - **Memory** lists how much each app had on average and at most. *Keeps growing* marks an app that needed more and more over at least half an hour. That can be a memory leak: closing and opening the app helps. Apps below 100 MB are not recorded.
- **Point at the graph** for the value and time at that moment. **Drag over it** to list the apps for exactly that time. Click the graph to go back to the whole period.
- **Click an app** to open its page and to draw its part over the total: its CPU, memory, GPU or disk use, depending on the card. For network there is no line per app. The arrow goes back to the list. The page has three views:
  - **Running now**: every process of the app with its number (PID), start time, CPU, memory, and what started it, for example `Started by Windows Terminal › PowerShell (nightly.ps1)`.
  - **Runs**: when the app was busy in the last two weeks, for how long, how much CPU it used, and what that cost on battery or would have cost. A run is 1% CPU or more; pauses under 5 minutes do not end it. Click a run of the last 7 days to see it on the graph.
  - **History**: estimated battery use per day, and at what hours of the day it is busy.
- **Right-click an app** for more. See [Rules for One App](#rules-for-one-app).
- **Test this app** measures what an app really costs. See [Test an App](#test-an-app).
- **7 d** compares each app with the 7 days before, once those are recorded.
- **Slow down** turns on Windows' Efficiency mode: the app runs slower and uses less power until it closes, PowerTray closes, or you click the button again. After a few minutes its row shows CPU use before and since, and a notification sums it up after 10 minutes; the app may also simply have had less to do. Right-click the button or the app for *Always use Efficiency mode on battery*, which remembers the app: it is slowed whenever the laptop is unplugged and restored when the charger is back. Settings lists the remembered apps. It works for your own apps, not for parts of Windows or apps running as administrator.
- The list has five views. **Apps** is the table with battery, CPU, GPU, memory, disk and more for the period or the selection. **What to do** shows up to five changes that would save the most battery, by your last 7 days, each with a button; the weekly report has a button for it too. **Windows data** is what Windows itself recorded per app; it needs the helper service or administrator access. **Live score** ranks apps by CPU, GPU and battery watts since you last unplugged. **Measured** lists what apps really cost and what your changes saved, highest watts first: see [Test an App](#test-an-app).
- **Battery check-up**, below *What to do*: Windows examines the PC for a minute, and PowerTray says in short words what wastes power, for example a USB device that never sleeps, a program that keeps the PC awake, or a setting. Leave the PC alone meanwhile. It needs the helper service of version 0.29.0 or newer, or administrator access.
- **On battery** counts only time without the charger and ranks apps by estimated battery use in Wh. *Screen* appears once PowerTray has learned what the screen of your PC uses. *Other hardware* is the rest of the measured drain: Wi-Fi, idle hardware, and the GPU until PowerTray has learned its watts.
- **Away** counts only time with the screen off or Windows locked, to find apps that keep running while nobody uses the PC. It fills up from version 0.9.10 on.
- On battery, a green line names the app whose closing would gain the most time, for example `Close Python (train.py): about +45 min`. It goes by the last 10 minutes. Hover any app to see its own number. A `✓` means the watts come from a test instead of an estimate; they are used while the app is about as busy as usual. Plugged in, the list shows in grey what each app would use on battery, once PowerTray has learned the watts of your PC.
- The list includes Windows and other users' processes and adds up to the graph. *Hardware interrupts* is work of drivers, which Windows charges to no program; its page names the drivers. *Other / short-lived* is what is left: processes that started and ended between two readings. Click it to see which ones start right now: see [System Tab](#system-tab).
- Programs that run scripts show which one, for example `Python (train.py)`, `PowerShell (nightly.ps1)` or `Node.js (server.mjs)`. Without a script they show what started them, for example `PowerShell (from Windows Terminal)`. Only the file name is shown and saved, never the rest of the command line. The second line of each app says how many processes it has and how much memory they use.
- The page of a browser (Chrome, Edge, Brave, Opera, Vivaldi, Firefox and Edge WebView2) shows what its processes were for in the time of the graph, with about how many watts: pages, extensions, graphics and video, network, sound and the browser itself. That tells whether an extension is the problem. Which page or extension it is, only the browser knows: press Shift+Esc there. In Firefox, extensions count as pages. Open a browser in the process list to see the kind of each process. It is recorded from now on, so older days have no split.
- **Marks** at the top of the graphs, here and on the History tab, show alerts, app updates, *Save battery*, modes, power plan changes, and crashes and blue screens from the Windows log. Point at one to read what happened. *Marks for alerts, updates and power plan changes* under *Window* in Settings turns them off.

Longer periods need background readings, otherwise only time with the dashboard open is recorded. The Wh numbers split the measured battery drain by CPU use. PowerTray learns how many watts your PC uses when idle, per 1% CPU, per 1% GPU and for the screen from about 2 hours on battery with varying use and brightness; until then it uses a rule of thumb (2% of the drain per 1% CPU). Hover the line above the list to see what it has learned. External screens and other devices blur the result: good for finding the apps that drain the battery most, not an exact measurement.

### Rules for One App

Right-click an app on the Live or Apps tab. The rules hold every time the app runs, and *Apps* in Settings lists them, with a *Remove* button.

- **Processors**: the app gets only some of them, for example 10 of 16. It takes longer, but the PC stays quick and cooler. On processors with fast and slow cores it gets the slow ones first, so the fast ones stay free for you. It gets all of them back when you choose *All* or close PowerTray. Programs with another name that the app started meanwhile keep the limit until they close.
- **Power plan while it runs**: for example Performance for a long calculation, and your own plan again when it closes. When several such apps run, the strongest plan wins. A plan that you click meanwhile stays until the app is started again. *Save battery* goes before it, and a Wi-Fi profile waits until the app is done.
- **Priority**: who gets the CPU first when many programs want it. *Below normal* for a long calculation keeps the PC quick, although the app still uses all processors when nobody else needs them. Efficiency mode goes before it. The app gets its own priority back when you choose *Do not change* or close PowerTray.
- **Battery budget a day**: PowerTray tells you when the app has used 2, 5, 10, 20 or 40 Wh of the battery in one day. With *Slow it down from then on* it also runs in Efficiency mode on battery until midnight.
- **Graphics chip**, on PCs with two: the power-saving one or the fast one, from the next start of the app on. It is the same choice as in the Windows settings, so it stays without PowerTray. The app has to run while you choose; Store apps have it only in the Windows settings.
- **Don't warn me about it** and **No screen dimmer while it is in front**.
- **When it is done**: choose what happens when the app closes.
  - *Tell me*: a message with how long it ran, its CPU use, and about how much battery it used.
  - *Tell me, and keep the PC awake until then*: the PC does not go to sleep by itself. The screen may turn off. Leave the lid open, and plug in the charger: on battery Windows allows this only for some minutes.
  - *Keep the PC awake until then, then let it sleep*: a minute after the app closes the PC goes to sleep, unless you use it or another program still has to finish.

  In an opened app on the Live tab you can also pick one process. PowerTray keeps reading until then, also with the dashboard closed. It is meant for one time, and forgotten when PowerTray closes.

Processors, power plan, priority and budget need background readings while the dashboard is closed. Windows does not let PowerTray change programs that run as administrator.

### Learn Now

*Learn now* on the Live tab learns the watts of your PC in 15 minutes instead of 2 hours. On battery, PowerTray sets the screen to 20, 60 and 100% brightness and keeps none, an eighth or a third of the processor busy, in 12 steps, and measures the watts of each. Leave the PC alone meanwhile. At the end, when you click *Stop*, or when you plug in, your brightness comes back. It needs at least 25% battery. The link disappears once the watts are known. PowerTray reminds you of it once, when you unplug. If PowerTray or the PC stops in the middle, your brightness comes back at the next start of PowerTray.

### Test an App

The Wh and watts in the list are estimates. *Test this app* on the page of an app measures them, on battery:

1. PowerTray measures the battery watts for 3 minutes with the app running. Leave the PC alone.
2. A notification asks you to close the app. PowerTray never closes it for you.
3. It measures 3 minutes without the app and tells you the difference, for example `Without Teams: 3.1 W less`, and how much longer the battery lasts.

Each part starts with 30 seconds to let the PC calm down. The last result of each app stays on its page with the date, also after a restart. PowerTray keeps the screen on during the test. It gives no number when the difference is smaller than the normal ups and downs, or when other apps or the screen brightness changed. The test stops when you plug in the charger.

**Without a test**: when you close an app on battery that averaged 3% CPU or more, PowerTray compares the watts of the 3 minutes before and after by itself. It keeps the result only when the difference is clear and the other apps and the screen stayed the same, so often there is none. It never replaces the result of a real test. *Measured* on the Apps tab lists both kinds. It needs background readings while the dashboard is closed.

**Did it help?** When you change the power plan, the brightness, the dimmer or *Save battery* on battery, or slow an app down, PowerTray compares the 3 minutes before and after in the same way. *Last change* below the battery graph on the Live tab shows the answer after about 4 minutes, for example `Power efficiency plan: 2.3 W less`, and *Measured* keeps the last one of each kind. Changes less than 4 minutes apart count as one. When the PC had more or less to do afterwards, it says so instead of giving a number. A notification comes only for a clear difference, and never for the brightness or the dimmer alone.

<img src="assets/CPU_GPU_details.png" alt="Apps tab" width="760">

## History Tab

The switch at the top picks **Day**, **Week**, **3 months**, **Battery health** or **Alerts**.

**Day** and **Week** look like the Live tab. On the left one card each for battery, power use, CPU, temperature and memory; click one to see it large. The graph marks sleep in grey, and has a colored line at the bottom where the battery was charging, was plugged in without charging, or Energy saver was on. The arrows go to earlier days or weeks. The battery level is kept for 7 days, the rest for two weeks.

**Drag over the graph** to see only that time: the numbers below it and the lists then count only that part. Click the graph to go back to all of it.

**The dashed line** on today's battery graph shows where the battery goes if you use the PC as on the last 7 days, by what it usually lost at each time of day. It is there only on battery, and *Battery forecast* under *Window* in Settings turns it off.

**Save** keeps the chosen time as a report, as a picture, or as a table for Excel (CSV) with every app or with the readings of the graph. The report is one page for the browser (HTML) with all graphs, the apps that used the most and what happened in that time. It is one file that loads nothing from the internet. The report and the picture also show what is on the page, such as the names of your apps: look at them before you send them to somebody.

Below the graph are five lists:

- **Apps**: what each app used in that time, by PowerTray's own readings. For battery and power use only time on battery counts. Click an app to open its page.
- **Windows data**: the battery use per app that Windows recorded for that time. It needs the helper service or administrator access.
- **Sleep**: every sleep of a minute or more: when, what woke the PC, how much of it was deep sleep, and how much battery it cost. A loss of 5% or more at 0.5% per hour or faster is red. When the last three nights on battery all lost that much, a tip above the list says what may help. The numbers come from the Windows event log, so they are there even if PowerTray was not running. For classic sleep (S3) and hibernation Windows does not record the battery level.
- **Compare**: this time and the same hours one day before, or one week before in the week view: the earlier time as a grey line in the graph, and below it which apps used more or less. *Further back* goes one more day or week back. To compare other hours, choose them on the graph, also on another day. *Start from here* makes the time shown now the first one. All numbers are averages, so the two times can have different lengths. Watts need at least 5 minutes on battery in both times; otherwise they are estimated from what PowerTray learned about your PC, or left out.
- **Charges**: every time the battery was charged: when, from and to what level, and the average and the highest watts. A charge that was much slower than the battery can take is red: check the charger and the cable. Watts are there only for the time PowerTray was running.

**3 months** shows one bar per day: the battery energy used that day, sleep included, going by the battery percentage. Hover a bar for the details, click it to open that day. **How long a full battery lasted you**, below it, has one number per week: your time on battery for every 100% of the battery. It counts only weeks in which you used 30% or more on battery. **How long a full battery lasts with each mode** compares your modes, *Save battery* and the power plans over the last 14 days: how long a full battery would last, the average watts, and the CPU use and screen brightness, which show whether you did alike things. Only time in which you used the PC on battery counts, from 30 minutes on.

**Battery health** shows the full-charge capacity over time, compared with the capacity of a new battery. The health and the number of cycles are also next to the title of every history view.

**Alerts** lists what PowerTray told you by itself, newest first, in case you missed it.

The top of the page names the programs and drivers that keep the PC or its screen awake at the moment. Windows shows those to administrators only, so this needs the helper service of version 0.9.10 or newer.

<img src="assets/Battery_usage_details.png" alt="History tab" width="760">

## System Tab

Nine lists and a page about this PC. Click a column to sort by it, again to turn the order around, and a third time for the first order. The filter looks in every column.

- **Startup apps**: what starts when you sign in, from the registry, the startup folders, the Store and scheduled tasks, whether it is on, and what it costs: the CPU time, the disk use and the battery that the app and everything it started used in the first 5 minutes after your last sign-in. PowerTray measures that at every sign-in when it starts with Windows itself. Programs that ran for less than about 10 seconds can be missing. The battery number counts only the CPU work. *Turn off* works for your own apps, from the next sign-in on. Apps for everyone and from the Store can only be switched in Windows: *Windows settings* opens that page. Scheduled tasks are listed when they start at sign-in or with Windows; those of Windows itself are left out. *Task Scheduler* opens the list of Windows.
- **Services**: every Windows service with how it starts, its process, and the CPU that process uses, with a small graph of the last 5 minutes. Several services can share one process. *Stop* asks first, and Windows asks for an administrator. *Windows services* opens the list of Windows, where you can also change how a service starts.
- **Connections**: every TCP connection with its app, the address of the other side, and whether that is on the internet, in your local network or on this PC. *Waiting* means the app lets others connect to it. The small graph is the network use of its app; it needs the helper service, like the Network column on the Live tab. Windows does not tell the other side of UDP connections, which browsers also use, so those are not listed. PowerTray does not look up names for the addresses.
- **Short-lived**: programs that start and end too fast for the other lists, how often they start, how long they last, the CPU they use, and which app or script starts them. A script that starts a program many times a second can keep a quiet PC busy, and no list with one reading every 2 seconds shows it. PowerTray listens only while this list is open. Windows tells it to administrators only, so it needs the helper service of version 0.30.0 or newer.
- **May wake it**: what Windows lets wake this PC from sleep: the setting of the power plan for battery and for the charger, scheduled tasks with their next time, devices such as a mouse or the network card, and programs that set a wake-up time. *Turn off* works for all but the last. A task that is off here still runs while the PC is awake. Windows asks for an administrator for devices. Programs with a wake-up time need the helper service of version 0.31.0 or newer.
- **By PowerTray**: everything PowerTray changes at the moment or when an app runs: slowed and paused apps, processor limits, priorities, power plan rules, CPU boost, screen power saving, the choices under *Laptop*, devices that are off, *Save battery* and staying awake. *Put back* ends one of them for good, *Put everything back* all of them.
- **Problems**: what went wrong in the last 30 days, from the logs of Windows: apps and services that crashed, blue screens, and errors of drivers and drives, with how often and when last. *Reliability history* opens the page of Windows about it.
- **Space**: the largest folders of your drives, and how much each one grew since the measurement before. PowerTray measures when you open the list, and once a week while the charger is in; that takes about a minute or a few, depending on the drive. A folder's own line does not count the folders inside it that have a line too. *Drive almost full* under *Alerts* in Settings (on by default) tells you when a drive runs low, and what grew the most.
- **Background**: Store apps that may work while their window is closed, what starts them, and a switch for each. It is the same permission as in the Windows settings of the app.
- **Right-click** a line to open the folder of its file, to copy it, or to go from a connection or service to its process.
- **This PC**: on top a card for each drive, with the free space and what was read and written in the last 10 minutes, one for the battery, one for each NVMe SSD with its health (what is left of its planned life), temperature, total written and hours on, and one for each connected Bluetooth device that tells its battery level. Below: which app uses the **camera** and the **microphone** now or used them last, then model, Windows version, processor, memory, graphics driver, screens, drives, battery, network address and BIOS version. Your serial number is not shown.

## Advanced Sensors

### Modes and Shortcuts

A **mode** sets the power plan, CPU boost, the dimmer, warm colors or a grey picture, and the refresh rate, turns Wi-Fi, Bluetooth, touch screen or camera off, and slows the apps you name, all with one click on *Modes* in the quick bar or in the tray menu. One more click puts everything back, except what you changed yourself in between. *Save battery* and a mode end each other. *Save how it is now as a mode* makes a new one from what is set at the moment. A mode can also start by itself when the PC joins a certain Wi-Fi, and ends when it leaves it.

**Shortcuts**: *Modes and keys* in Settings gives keys to each mode, the dimmer, the next power plan, *Save battery*, CPU boost, slowing the app in front, and the small window. They work everywhere in Windows. None is set at first. Keys that another program has already taken do not work; PowerTray tells you.

### Browser Tabs

A browser is dozens of processes with the same name. With a small extension PowerTray shows which site each one belongs to in the process list, and on the page of the browser which sites used the most since PowerTray started. It works in Chrome, Edge, Brave, Vivaldi, Opera and other browsers built on Chromium, not in Firefox.

1. In Settings, under *Window*, turn on *Sites of browser tabs*, save, and click *Open the extension*. A folder opens.
2. In the browser, open the page *Extensions*, turn on *Developer mode*, click *Load unpacked*, and choose that folder.

The extension tells PowerTray only the names of sites, for example `github.com`, and the number of the process behind each tab: no full addresses, titles or contents. It talks to this PC only (`127.0.0.1`, port 47621). PowerTray keeps the names in memory until it closes and never writes them to a file.

### Tray icon and shortcut

Hover the tray icon for the time left on battery, or for whether the battery charges and why not, plus the power plan and the CPU temperature when a sensor reports it. Right-click it for the power plan, *Save battery* (on battery only), the Dell modes and Settings.

*Open PowerTray with Ctrl+Alt+P* under *General* in Settings (off by default) opens the window from anywhere, and closes it when it is in front. Word and Visual Studio use the same keys; while this is on, PowerTray gets them.

### Background readings

Right-click the tray icon and toggle **Background readings**, or use the same
option in Settings.
The choice is saved across restarts and defaults to off.

With background readings off, closing the dashboard stops scheduled battery,
sensor, process, and history collection and releases the built-in hardware sensor
connection and GPU counters. A reading already in progress may finish. Opening
the dashboard resumes live readings. Charger-change notifications still keep
power-profile automation working. The tray tooltip shows **Readings paused**
while collection is stopped.

Turn it on to collect readings and history while the dashboard is closed. To
compare battery drain, use the same workload and brightness for several minutes
with it on and off. HWiNFO is a separate application: if it is running, pausing
PowerTray does not stop its own sensor polling.

### Sensor sources

The dashboard tries advanced sensors in this order:

1. HWiNFO shared memory, if enabled and available
2. Built-in sensors, if enabled
3. Windows fallback stats

You do not need HWiNFO. The built-in sensors are:

- **CPU use** and **CPU package watts**: from Windows itself, without administrator rights. The watts need a processor whose energy meter Windows supports.
- **CPU temperature**: read by the helper service through the PawnIO driver, on Intel processors. Only administrators may use that driver, so the service reads the temperature and gives PowerTray only the number. Without the driver or the service the temperature stays empty, and the log says why.

There is no built-in source for fan speeds. Battery charge/discharge watts always come from Windows. To use HWiNFO instead, enable its Shared Memory Support and keep its sensors window active.

With both sources off, the app keeps running with Windows fallback stats:

- Battery percentage and AC status
- Estimated battery time if Windows exposes it
- CPU usage from Windows system counters
- Memory totals
- Disk and network speed
- Top CPU and memory processes

The app does not fake missing temperature, fan, package-power, or watt values. Unavailable chart panels show unavailable stats until HWiNFO, the built-in sensors, or Windows expose the relevant sensor.

## Settings And Data

Type a word into *Search* at the top of the Settings window (Ctrl+F) to see only the lines with it, on all tabs. *Guide* opens the three steps from the first start again.

**New PC or fresh start** under *General* saves all settings to one file and loads them again. The BIOS password, the path of `cctk.exe`, your own HWiNFO recovery script and window places are never in the file, and loading one does not change them. The file holds the names of your Wi-Fi networks if you made Wi-Fi profiles. Loading keeps your old settings as `settings.json.old`.

Settings:

```text
%AppData%\PowerTray\settings.json
```

Battery wear history:

```text
%AppData%\PowerTray\battery-health.json
```

CPU, disk, memory and estimated battery use per app, and the temperature, memory use, disk and network speed of the PC, one line per minute for about the last 24 hours and one per hour for two weeks, the runs of each app for two weeks, and the learned watts of this PC. They hold app and script names, never full command lines:

```text
%AppData%\PowerTray\app-usage-history.jsonl
%AppData%\PowerTray\app-usage-hours.jsonl
%AppData%\PowerTray\app-runs.jsonl
%AppData%\PowerTray\drain-model.json
```

Battery readings of the last 7 days, and the battery session totals:

```text
%AppData%\PowerTray\battery-usage-samples.jsonl
%AppData%\PowerTray\battery-usage-history.json
```

Battery used per day, one line per day for a year:

```text
%AppData%\PowerTray\battery-days.jsonl
```

What programs used in the first minutes after the last sign-in (file paths and numbers, no command lines):

```text
%AppData%\PowerTray\startup-costs.json
```

The version of each app (file name and number):

```text
%AppData%\PowerTray\app-versions.json
```

The last 100 alerts:

```text
%AppData%\PowerTray\alerts.jsonl
```

The last 500 power plan changes, app updates and switches of *Save battery*, for the marks on the graphs:

```text
%AppData%\PowerTray\events.jsonl
```

The size of the large folders at the last measurements, for *Space*:

```text
%AppData%\PowerTray\folders.json
```

Other programs that PowerTray slowed, limited or gave another priority, so they can go back after a crash. Only process numbers, and only while there are any:

```text
%AppData%\PowerTray\changed-processes.json
```

Logs:

```text
%AppData%\PowerTray\logs\app.log
```

**After a crash** Windows starts PowerTray again by itself, if it ran for at least a minute. It then puts back what it had changed on other programs, tells you, and your rules work again.

No telemetry or analytics. PowerTray goes online only when you click *Check for updates* under *About* in Settings, turn on the *Internet check* card (off by default), or turn on *Tell me about new versions* under *General* (off by default): once a week it then asks GitHub for the newest release and tells you when there is one. The *Internet check* card asks your router and the public server `1.1.1.1` of Cloudflare every few seconds whether they are there, only while the Live tab is open. PowerTray sends nothing about you or your PC, and downloads nothing by itself.

**Install** in that message, or in *About*, downloads the setup of the new version from the release page on GitHub. PowerTray compares it with the SHA-256 checksum that GitHub shows for the file, deletes it when it is different, and otherwise starts it. Windows asks for an administrator, PowerTray closes, and the new version starts. The checksum protects against a damaged or exchanged download, not against somebody who can publish a release.

## Known Limitations

- HWiNFO sensor names vary by machine; matching is flexible but should be validated on each target laptop.
- The built-in CPU temperature works on Intel processors only.
- Windows does not tell the watts of one app. The Wh and watts per app are estimates from its CPU and GPU use, unless you [test the app](#test-an-app).
- Windows does not expose fan RPM, and the CPU temperature only through a driver.
- The installer registers the PowerTray battery-impact helper service so Windows battery impact can be read without running the tray UI as Administrator.

## License

PowerTray is licensed under the GNU General Public License v3.0. See [LICENSE](LICENSE). The setup also contains PawnIO and LibreHardwareMonitorLib: see [THIRD-PARTY-NOTICES.txt](installer/THIRD-PARTY-NOTICES.txt).

## Support / Donations

PowerTray is a personal project shared for free. If it saves you time and you want to support continued development, donations are welcome but completely optional.

Donation link: [ko-fi.com/andreys](https://ko-fi.com/andreys)

Testing on other Dell laptops, opening issues, sharing feedback, and suggesting useful features also helps a lot.
