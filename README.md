# ILMAGUIDE

ILMAGUIDE is a Windows overlay for TERA Phoenix. It shows the current dungeon
and guide status in the upper-right corner, with combat alerts in the center.
It reads a local event stream and can run alongside ShinraMeter.

## Install from source

On Windows x64, install Git, Node.js and the .NET 8 SDK. Have a compatible
TERA Phoenix installation with its ShinraMeter files present. Download the
source archive from GitHub Releases and extract it, or clone this repository.
Open PowerShell in the extracted or cloned repository and run:

```powershell
.\Install-ILMAGUIDE.ps1 -Phoenix 'G:\Phoenix\Phoenix-Launcher'
```

Replace the example path with your Phoenix launcher directory. The script
downloads pinned versions of the JavaScript modules from their upstream
repositories, verifies and copies the decoder files from your local Phoenix
installation, then compiles and tests ILMAGUIDE. It installs to
`%LOCALAPPDATA%/ILMAGUIDE` by default. Use `-Destination` to choose another
directory, for example when testing a new build alongside an existing one.
A separately installed TERA Toolbox is not required.

## Run ILMAGUIDE

1. Open `ILMAGUIDE.exe` from its complete local folder.
2. Launch TERA Phoenix normally. If TERA is already open, wait for the guide
   to report the current zone.
3. Use **Start Guide** and **Stop Guide** to control the guide. The minimize
   button sends ILMAGUIDE to the Windows notification area. Left-click its
   icon to restore the dashboard. Right-click for **Open ILMAGUIDE** and **Exit**.
4. Use **Test dungeon banner** and **Test combat alert** to check both display
   positions with sample messages.

Settings are stored in `%LOCALAPPDATA%/PhoenixHsdnOverlay/settings.json`.
Guide coverage varies by dungeon and by the events available to the overlay.
Dungeon names follow the selected language when localized data is available.

## Building the dashboard

| Directory | Contents |
| --- | --- |
| `ILMAGUIDE/` | WinForms dashboard and process orchestration |
| `Consumer/` | C# sources for the event reader and decoder tests |
| `Overlay/` | C# sources for the overlay window and its tests |

The dashboard also builds independently of the downloader.

```powershell
dotnet build .\ILMAGUIDE\ILMAGUIDE.csproj -c Release
```

This repository contains recovered source files. The command above builds the
dashboard only. Use `Install-ILMAGUIDE.ps1` to assemble the working application.

## Downloads

Releases contain installable source. The installer assembles the application
on your machine using supported local Phoenix files and pinned upstream
dependencies. The assembled bundle is for local use.
