# YakUI

**English** | [Русский](README.ru.md)

YakUI lets you install plug-ins from Rhino Packages (PackageManager) without starting Rhino. It is a simple shell for McNeel's original `Yak.exe` console tool, but it still requires you to get around regional restrictions beforehand.

## How to use

1. Open YakUI.
2. Find a plug-in in the catalog.
3. Click “Install”.
4. Open Rhino — the plug-in is already there.

Downloaded a plug-in from a website (Food4Rhino, GitHub) or got it from a colleague? Drag the file into the YakUI window — it will install everything itself. No need to unblock the archive manually.

## Features

* Plug-in catalog with search and a compatibility filter for each installed Rhino version
* Installing, updating, rolling back and pinning plug-in versions
* Installing into several Rhino versions at once
* Installing into the standard Rhino folder or your own folder, with a `.ghlink` link created in the Libraries folder
* Third-party plug-ins — `.zip`, `.gha`, `.rhp`, `.ghuser`, `.yak` and whole folders — can be installed in one of these modes:
  * **“Packages”** — like a catalog plug-in, into the selected Rhino versions; YakUI builds the package itself, without `yak`, and takes the version from the plug-in, the archive name or the build date;
  * **“Libraries”** — the Grasshopper Libraries folder, one copy for all Rhino versions; the plug-in can be disabled in the versions where you don't need it;
  * **“Custom folder”** — for example, a shared team folder.
* The entire contents of the archive are copied; the “downloaded from the Internet” mark is removed from all files
* A `.yak` downloaded from Rhino Packages is recognized and installed as a catalog plug-in, with update checks
* The “Installed” screen has two parts: **Package Manager** (catalog plug-ins, with update checks) and **Third-party**; you can select several plug-ins and remove them at once
* Disabling a plug-in from Libraries or a custom folder in a particular Rhino version
* Duplicate component check: if the same plug-in is already installed manually, YakUI offers to disable the old one or not to install the new one
* Grasshopper 2 plug-ins: with your consent, YakUI adds them to the Grasshopper 2 plug-in list and updates the path there along with the package
* “Share” button: a list (`.txt`) or an archive (`.zip`) of the checked plug-ins; a colleague drags it into the YakUI window and installs the ones they need
* Clean removal: YakUI removes exactly the files it installed
* `Yak.exe` updates for each Rhino version (if publicly available)
* A warning if automatic plug-in updates are turned on in Rhino
* Journal: what was installed, when and where
* Check for a new YakUI version on GitHub — “YakUI X available ↗” appears at the bottom of the window

Windows 10/11, Rhino 7 or 8.

The build is not code-signed, so Windows shows a SmartScreen warning on first run: click “More info” → “Run anyway”.

## Build

```
powershell -ExecutionPolicy Bypass -File build\publish.ps1
```

The output is in `artifacts\`: `YakUI-<version>-win-<arch>-setup.exe`, `YakUI-<version>-win-<arch>-portable.zip`, `SHA256SUMS.txt`.

# YakUI — folder structure after installation

`%LOCALAPPDATA%` = `C:\Users\USERNAME\AppData\Local`, `%APPDATA%` = `C:\Users\USERNAME\AppData\Roaming`.

## 1. The program itself

```
%LOCALAPPDATA%\Programs\YakUI\      ← the folder can be changed during installation
├─ YakUI.exe                        ← the program window
├─ YakUI.Cli.exe                    ← console version (list, install… commands), messages in Russian only
├─ *.dll                            ← .NET and Avalonia libraries
└─ unins000.exe                     ← uninstaller
```

- Installed **for the current user only**, without administrator rights.
- A shortcut in the Start menu; a desktop shortcut is optional.
- An entry in Settings → Apps, where you can also uninstall it.

## 2. Settings (created on first run)

```
%APPDATA%\YakUI\
└─ settings.json                    ← theme, language, folders, filters, hosts lines, etc.
```

## 3. Working data (created as you use YakUI)

```
%LOCALAPPDATA%\YakUI\
├─ yakui.db                         ← database: catalog cache, journal, pins, installation registry
├─ state\                           ← copies of important data outside the database (installation registry, downloads, etc.)
├─ icons\                           ← package icons (cache)
├─ downloads\                       ← .yak files you downloaded (the folder can be changed in Settings)
├─ cache\                           ← temporary installation files, removed automatically
├─ yak\                             ← downloaded yak.exe versions
├─ logs\                            ← technical logs, including db-open.log
└─ backups\                         ← copies of hosts and the Grasshopper 2 plug-in list made before changes
```

## 4. Where YakUI writes only at the user's command

These are no longer YakUI files but the plug-ins it installs:

| Action | Location |
|---|---|
| Standard installation and “Packages” | `%APPDATA%\McNeel\Rhinoceros\packages\<7.0 / 8.0>\<Plug-in>\<version>\` |
| “Libraries” | `%APPDATA%\Grasshopper\Libraries\<Plug-in>\` |
| “Custom folder” | `<your folder>\<Plug-in>\<version>\` + the link `%APPDATA%\Grasshopper\Libraries\<Plug-in>.ghlink` |
| `.ghuser` when installing to “Libraries” or “Custom folder” | `%APPDATA%\Grasshopper\UserObjects\<Plug-in>\` (with the standard installation they stay in the package folder) |
| Python modules (`.py`) from a plug-in archive | `%APPDATA%\McNeel\Rhinoceros\<7.0 / 8.0>\scripts\` |
| Disabling a plug-in in one Rhino version | an empty `<plug-in>.no8` file next to the `.gha` (`.no6` for Rhino 7) |
| Grasshopper 2 plug-in | a line in `%APPDATA%\Grasshopper2\Settings\CustomPluginInclude.txt`, only while Rhino is closed |
| “Open hosts” button | `C:\Windows\System32\drivers\etc\hosts` (with UAC); restored to its original state when YakUI closes |

## 5. When YakUI is uninstalled

- The program folder is removed completely.
- The uninstaller **asks** whether to remove items 2 and 3 (settings, cache, downloaded files, journal).
- **Installed Rhino plug-ins are not touched** — they stay and keep working.

## ZIP version

It is structured the same way. There is one difference: if a `portable.flag` file is next to `YakUI.exe`, items 2 and 3 are stored not in the Windows profile but in the `data\` folder next to the program.
