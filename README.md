# PC Optimizer

A Windows 11 app that finds gaming settings worth changing, applies them, and can put the original values back. In English and Italian.

**[Download the latest version](https://github.com/marchez-z/PC-Optimizer/releases)** · [User guide](docs/guide.md) · [Development](docs/development.md)

> **Test version.** It has run on two Windows 11 PCs. Laptops, AMD or Intel graphics and several tools have not been tried on real hardware yet: see [what has been tested](docs/guide.md#what-has-been-tested).

## How it works

1. **Scan.** The app reads the current settings and changes nothing.
2. **Choose a level.** Basic, Advanced, Ultra, or your own selection. Each setting explains its effect and its downside.
3. **Apply.** The app saves the original values, makes the changes, then reads each one back from Windows to confirm it.
4. **Undo.** Restore one setting or all of them, even after a restart.

It also has a before-and-after benchmark, a DNS speed test, RAM and cache cleaners, and a manager for startup apps. Files deleted by the cleaners can't be restored.

## What it won't do

- Turn off Defender, UAC, Windows Update or Memory Integrity.
- Delete personal files, run in the background, or go online by itself.
- Change a PC managed by a company or school.

## Install

Download `PCOptimizer.exe` and open it. There is no installer.

The app isn't signed, so Windows may show "Windows protected your PC". Choose **More info**, then **Run anyway**. If Smart App Control blocks it, there is [no way to allow a single app](docs/guide.md#blocked-by-smart-app-control).

## Build

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1 -Test
```

This uses the C# compiler included with Windows and runs the tests, which never touch real settings. See [Development](docs/development.md) for how to add a setting.

## Licence

Copyright (C) 2026 marchez-z. [GPL-3.0-or-later](LICENSE.txt), without any warranty. Some settings are based on [WinUtil](https://github.com/ChrisTitusTech/winutil) by Chris Titus (MIT).
