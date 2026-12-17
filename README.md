# ILMAGUIDE

ILMAGUIDE is a Windows overlay for TERA Phoenix. It shows the current dungeon
and guide status in the upper-right corner, with combat alerts in the center.
It reads a local event stream and can run alongside ShinraMeter.

## Using an existing local build

1. Open `ILMAGUIDE.exe` from its complete local folder.
2. Launch TERA Phoenix normally. If TERA is already open, wait for the guide
   to report the current zone.
3. Use **Start Guide** and **Stop Guide** to control the guide. The minimize
   button sends ILMAGUIDE to the Windows notification area. Double-click its
   icon or select **Open ILMAGUIDE** to restore the dashboard.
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

The dashboard builds on Windows with the .NET 8 SDK or a compatible later SDK.

```powershell
dotnet build .\ILMAGUIDE\ILMAGUIDE.csproj -c Release
```

This repository contains recovered source files. A complete portable build also
requires the Consumer and Overlay build projects and compatible local Phoenix
and Guide components. The command above builds the dashboard only.

## Downloads

The full portable bundle is not distributed from this repository. It includes
third-party components for which the project does not have redistribution
permission.
