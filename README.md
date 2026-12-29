<img src="docs/logo.png" width="96" alt="">

# Motewell

Cleans caches and temporary files, frees memory and shows what keeps the CPU busy, on Windows 10 and 11 and on Linux (64-bit). It works offline, shows what it found before it deletes anything, and leaves logins, history and documents alone.

A mote is a speck of dust. Motewell shows how much of what fills your PC is only dust, and clears it away.

![Motewell as it comes, and three other looks](docs/looks.png)

## Download

Motewell is one file with nothing to install. Get it from the [latest release](https://github.com/Gr33nOps/motewell/releases/latest).

**Windows**: open `Motewell.exe`. It isn't code-signed, so SmartScreen may warn the first time; choose **More info**, then **Run anyway**.

**Linux**: unpack `motewell-linux-x64.tar.gz` and open `motewell`, or in a terminal:

```sh
tar -xzf motewell-linux-x64.tar.gz
./motewell
```

It needs a desktop on X11, or on Wayland with XWayland, and a distribution with glibc 2.34 or newer, such as Ubuntu 22.04, Debian 12 or Fedora 35. **Add to app menu** in the ⋯ menu makes it show up among your apps. Don't run it with sudo; it only cleans files that belong to you.

## Using it

Motewell shows three separate gauges: **Storage**, **CPU** and **RAM**. **Blue** means there is room to spare, **yellow** that it is getting full, and **red** that it is full. The lighter part on top is what the button below can deal with. A gray button means there is nothing to do. Click a gauge to see what is inside it, and press Esc or the arrow to go back.

### Making it yours

Motewell comes with its own look. **Appearance**, in the ⋯ menu, changes it:

- **Theme**: Motewell, Windows, light, dark or black. **Windows** follows your PC: light or dark, and the accent colour.
- **Color**: Motewell's blue, the Windows accent, one taken from your wallpaper, a ready-made one, or any other by slider or code. **Background tint** sets how much of it the window takes on.
- **Gauges**: plain, liquid, blocks or rings, chosen for each gauge on its own. Choose which ones to show and in what order.
- **Corners** from square to round, for the window and for its buttons, four **sizes**, and any of the common **fonts** you have installed.
- **Animations** and **Always on top**.

Yellow and red keep their meaning in every look. Text stays readable whatever you pick, because Motewell adjusts colours that would be too faint. **Reset** goes back to the start. Until you choose otherwise, contrast themes and turned-off animations in Windows apply here too.

### Storage

**Clean** deletes the ticked items. While it runs the button becomes **Stop**; files already deleted stay deleted. Scanning deletes nothing.

- Safe items are ticked. Apps rebuild these files by themselves.
- Optional items start unticked. They need a download or time to rebuild (Gradle, NuGet, Playwright browsers) or can't be undone (Recycle Bin). Motewell asks again before it cleans them.
- Expand an item to see every folder it covers and open any of them in Explorer.
- The eye button goes through a clean without deleting anything.
- A warning sign means an app is open or administrator rights are needed. Expand the item to see which.
- The filter button selects the recommended items, all or none, and shows empty items.

### CPU

**Calm** gives background apps that keep the CPU busy a lower priority, so the app you are using goes first. A CPU has nothing stored in it to clean; what makes it slow is the apps using it. **Undo** appears afterwards.

In the list, **Slow down** does the same for one app; click **Slowed** to undo it. Everything returns to normal when Motewell closes.

The X closes an app as its own X would, so it can still ask to save. If the app has no window or won't close, the X ends it, after a confirmation. The RAM list has the same button.

### RAM

**Free** takes back memory that idle apps hold but are not using. Nothing is closed. Apps that are working and the app you used last are left alone, so they don't stutter. Apps take memory again when they need it, so this helps most right before starting something big. Windows moves part of that memory to its page file; if the drive with the page file is low on space, Motewell only frees what fits without making that file bigger.

**Clear file cache too**, in the menu below the list, also empties the copies of recent files Windows keeps in spare memory. Files open slower until it fills again, so it is off by default. It needs administrator rights.

Windows itself, services and other users' apps are shown as one row and are never changed.

### Menu

- **Appearance** is described above.
- **Add a folder** includes a folder of your own. Everything inside it is deleted each time you clean with it ticked.
- **Import Winapp2.ini** adds community rules from [MoscaDotTo/Winapp2](https://github.com/MoscaDotTo/Winapp2). They are all optional and unticked.
- **Free RAM after cleaning** does both with one click. It is off by default.
- **Run as administrator** is needed for Windows' own temporary files and update downloads.
- **Desktop shortcut** and **Log**.

F5 scans again and Ctrl+F searches the storage list.

### On Linux

Storage works the same, with rules for Linux apps and the Trash in place of the Recycle Bin. A few things differ because the system does:

- **RAM** has **Apps** in place of **Free**. Linux gives unused memory back by itself, so all that helps is ending an app that uses a lot.
- **Slow down** and **Calm** keep an app to a quarter of the processor cores instead of lowering its priority, which Linux wouldn't let Motewell undo.
- On Wayland, Motewell can't tell which app you are using, so **Calm** opens the list and lets you choose.
- The X ends an app, after a confirmation.
- Winapp2.ini, **Free RAM after cleaning** and **Run as administrator** are for Windows only.

## With AI apps

Claude, Codex, Antigravity and similar apps can work for hours in the background while looking idle, so Motewell stays out of their way:

- Their caches are cleaned only while the app is closed.
- The files their sessions keep in the temporary folder stay. **Old AI work files** clears those older than 30 days. It starts unticked.
- **Calm** and **Free** skip them. In the CPU list you can still slow one down yourself.

## What it won't delete

- Drive roots, Windows system folders, Program Files, `C:\Users`, other people's profiles and your personal folders.
- Cookies, saved logins, history, bookmarks, local storage and extension data. In browsers and browser-based apps only known cache folders are cleaned.
- The settings, chats and sandboxes of AI apps such as Claude, Codex, Antigravity, Cursor, Gemini, Copilot, OpenCode and Ollama.
- Anything behind a junction or symbolic link found inside a folder being cleaned.
- Temporary files created or changed in the last 24 hours, and the unpacked copies that open apps are using.
- Files that are in use. They are skipped and counted.

These limits also apply to your own folders and to imported rules.

## Command line

```powershell
.\Motewell.exe --scan         # list what can be cleaned
.\Motewell.exe --dry-run      # go through a clean, delete nothing
.\Motewell.exe --clean-safe   # clean the ticked "safe" items without asking
.\Motewell.exe --free-memory  # take back memory idle apps are not using
.\Motewell.exe --help
```

On Linux it is `./motewell` with the same options, except `--free-memory`.

Add `--out report.txt` to write the report to a file. `--clean-safe` never touches optional items or anything you unticked in the window.

| Exit code | Meaning |
| --- | --- |
| 0 | Done |
| 1 | Failed |
| 2 | Wrong arguments |
| 3 | Cancelled |

In PowerShell 7, use `--out` or a pipe rather than `>`. PowerShell doesn't wait for windowed programs when redirecting, so the file ends up empty.

## Building

Needs the .NET 10 SDK.

```powershell
dotnet run --project src/Motewell.Desktop
dotnet test tests/Motewell.Desktop.Tests  # the window, on either system
dotnet test tests/Motewell.Tests          # on Windows
dotnet test tests/Motewell.Linux.Tests    # on Linux
```

To make the single file that runs without .NET, build on the system it is for:

```powershell
dotnet publish src/Motewell.Desktop -p:PublishProfile=portable -r win-x64 -o publish    # or linux-x64
```

This compiles to machine code. On Windows it needs Visual Studio or its Build Tools with **Desktop development with C++**, on Linux `clang` and `zlib1g-dev`. The result is about 30 MB.

`src/Motewell.Core` holds everything without a window and `src/Motewell.Desktop` the window. `src/Motewell` is the Windows-only window used up to version 1.5.2.

## Rules and settings

The rules are in `src/Motewell.Core/rules.json` and `rules.linux.json` and are compiled into the program. A `rules.json` placed next to the program replaces them. If that file can't be read, Motewell says so and uses the compiled-in rules.

Settings are in `%LOCALAPPDATA%\Motewell`, together with the imported Winapp2.ini, and on Linux in `~/.config/motewell`. Delete that folder to reset everything. The program unpacks its two drawing libraries into `%LOCALAPPDATA%\Motewell\lib` or `~/.cache/motewell/lib`.

## License

[MIT](LICENSE). The components it is built with are listed in [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt).
