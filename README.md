# MyHub

A personal Windows hub: launch all your apps from one place, and keep a dashboard of mini-app widgets.

Built with WPF on .NET 10. It has no third-party dependencies.

## Install

```powershell
./scripts/install.ps1            # builds, installs C:\Code\MyHub.exe, adds a Start Menu entry, launches
./scripts/install.ps1 -Desktop   # also adds a desktop shortcut
./scripts/uninstall.ps1          # removes MyHub.exe and the shortcuts (keeps your settings)
```

Run `scripts/install.ps1` again at any time to update the installed copy after making changes.

## Project layout

```
MyHub.sln
scripts/                 install.ps1, uninstall.ps1, make-icon.ps1 (regenerates the app icon)
src/MyHub/
  App.xaml, MainWindow.xaml    startup, single instance, sidebar shell, global hotkey
  Assets/                      app icon; claude/ holds the chat page and xterm.js (embedded in the exe)
  Themes/Styles.xaml           all control styles (colours come from ThemeService at runtime)
  Models/                      config, app entries, widget configs, themes, first-run defaults
  Services/                    config storage, theming, icons, launching, shortcuts, Start Menu scan, path safety
  Modules/                     hub modules: manifest validation, backend process host, manager
  Claude/                      Claude Code integration: finding claude.exe, the myhub MCP server and its stdio bridge
  Interop/                     Win32 calls (DWM, hotkey, system stats, shell icons, colour dialog, job object, pseudo console)
  Controls/                    GridPackPanel (dashboard grid), WidgetHost (widget frame), AnimatedBackground + Backgrounds/ (the generated backgrounds)
  Helpers/                     UI factory helpers, themed dialogs, converters
  Views/Pages/                 Dashboard, Apps, Settings, ModuleView (embedded module UI), ClaudeView (chat)
  Views/Dialogs/               Add widget, Add/edit app, Import from Start Menu
  Widgets/                     WidgetBase, WidgetRegistry and the built-in widgets
  Diagnostics/                 --selftest, --capture and --moduletest developer checks
```

## Features

**Apps**
- Add any program, shortcut, script, file, folder, or web/`ms-settings:` link (**Add app**, or drag files onto the window).
- **Import** picks from everything in your Start Menu, including Microsoft Store apps.
- Categories, search (Ctrl+F, Enter launches the top match), custom icons, arguments, "run as administrator".
- Right-click an app to pin it to Quick Launch, open its file location, edit or remove it.
- The sidebar lists your recently launched apps.

**Dashboard widgets**: Clock, Quick Launch, Web Search, Calendar, Weather (Open-Meteo, no key needed; background photo of the location from Wikipedia, or your own picture),
Exchange Rates (ECB daily rates via Frankfurter, no key needed: currency pairs such as NZD → GBP with a trend line, change over 1 week to 1 year, and a converter in the Large size),
Speed Test (Cloudflare's public speed servers: a speedometer dial during the test, download, upload and latency,
and a chart of every result over time; optional automatic tests and CSV export), System Monitor (CPU, memory and disk, each with the programs using the most), Notes, To-Do, Countdown, Smart Lights (Calex / Smart Life bulbs on your Wi-Fi: on/off, brightness, whites and colours, controlled directly over the network; setup fetches each bulb's key once from your Tuya developer project, and keys are stored encrypted for your Windows account), Markets (S&P 500 and gold by default, or any Yahoo Finance symbol; delayed prices, no key), NZ ↔ UK Time (both clocks, the gap, and a 24-hour strip of when you're both awake, with the next good time to call), Daylight (sunrise, sunset and daylight left, calculated on your PC), Air & Pollen (European AQI, pollutants and today's pollen peak from Open-Meteo), Flight Deals (the best current deals from your Dealer module; click to open Dealer), Security (overall state and anything needing attention from the Guardian module), Module Status (each module's state and port, with start and stop), and Docker & Ports (running containers and the ports programs are listening on, with MyHub's modules labelled). Air & Pollen and Daylight use the Weather widget's location unless you set one. The dashboard keeps a fixed number of columns (Settings → General, default 5): resizing the window scales every widget instead of rearranging them. Widgets also shrink to fit the window's height and stop growing at the **Widget size** limit (Settings → General: Compact, Medium, Large or Fill the screen), so wide screens such as ultrawides centre the dashboard instead of blowing it up. Downloaded data (forecasts, rates, photos) is cached in `%LOCALAPPDATA%\MyHub\widget-cache` so widgets show their last data immediately, even offline. Drag a widget's top edge to move it. Use ⋯ to resize it
(1×1, 2×1, 1×2, 2×2, 3×1), rename it or remove it.

**Themes**: 8 presets, every colour editable (with the Windows colour picker), corner roundness,
card opacity, font, a background image, an animated generated background (Settings → Appearance): double helix, Helix 2.0 (the helix in perspective, growing as it comes toward the right with its near end two-thirds up the screen, wrapped in a cloud of loose dots in random colours), constellation, flow field, topographic lines, aurora, ripple grid, orbits, falling glyphs, Voronoi cells, starfield, or live weather (rain, snow, clouds, fog, storms, stars or sunny motes from the Weather widget's current conditions). Each reacts gently to the mouse. They're built to stay light: each frame's work is a few milliseconds at most, even on an ultrawide; glow and trail effects draw into a small bitmap the GPU scales up; and they slow to ~12 fps behind other windows, pause when minimised, and hold still when Windows animations are off, and saved custom themes. The title bar follows the theme.

**Hub modules**: your own programs with a web UI (for example TheInformantGUI) run *inside* MyHub.
Click **Add module** in the sidebar (or Settings → Hub modules) and pick the project folder containing
its `manifest.json` (hub contract v1). MyHub shows the command it will run and asks you to approve it.
Opening the module starts its backend on a local port, waits for `/health`, then shows the UI in an
embedded browser. Backends stop when MyHub closes, and are killed even if MyHub crashes.
Supported backend kinds: `python-uv`, `dotnet`, `exe`. Only the iframe UI mode is supported.

**Claude**: the Claude page (Ctrl+4) runs *your own* Claude Code, signed in with your Claude account (no API key),
in a terminal styled as a chat card. Type in the terminal directly, or use the message box underneath (Enter sends,
Shift+Enter adds a line, drop or attach files). Claude reaches MyHub through a `myhub` MCP server: it can list and
read about your modules, call their local APIs (MyHub starts them and supplies their tokens), add a module (you
approve it in a dialog), open pages and launch apps. **Import a bank statement to Finigan** attaches statements
(CSV, OFX, PDF…) and asks Claude to show you the import preview before anything is written. Claude Code still asks
your permission for each tool call. The session keeps running while you use other pages; ⟳ restarts it, + starts a
new conversation. Settings → Claude sets the program, working folder (default `C:\Code`) and whether to continue the
last conversation.

The 🎤 button (and **Log habits by voice**, shown once Momentum's skill is installed) opens Windows voice typing
(Win+H) in the message box. The model picker at the top switches Claude's model (`--model` at start, `/model` while
running). The module picker next to it says what you're working on: each module can be given its own model
(there or in Settings → Claude), and the chat switches to it. MyHub also starts that module's backend with
`HUB_CLAUDE_MODEL` set, which Finigan (advice, PDF reading, categorising) and The Informant use in place of their
own Claude model setting; changing it restarts a running module.

**Saved prompts**: one-click buttons under the chat. Right-click one to edit, move or delete it; **Save a prompt**
makes a new one (optionally tied to a module, so the chat switches to that module's model first).

**Claude usage** (Settings → Claude): tokens used in the last 5 hours, today and the last 7 days, for the chat
(Claude Code's own session files for the working folder) and for each module. MyHub starts every module with
`HUB_USAGE_FILE` set; a module appends one JSON line per Claude call (`at`, `model`, `input_tokens`,
`output_tokens`, `cache_read_tokens`, `cache_write_tokens`, optional `cost_usd`; counts only, never content).
Finigan and The Informant do this. Claude doesn't expose how much of a plan is left, so this shows use, not allowance.

**Module reliability**: a module gets at least 60 seconds to start, and a failed start is retried once. Each start
is logged in detail (Log button). **Settings → Module health** shows each module's typical start time, recent
failures and current memory. Optionally, modules you haven't used for a set time are stopped to free memory
(Settings → Hub modules; modules that start with MyHub are kept). When free memory drops below 1.5 GB, a banner names
the programs using the most and offers to stop running modules.

**Notifications**: the bell next to MyHub's name collects alerts from modules and MyHub's own notices (a module that
stopped, a failed backup, low memory), optionally also as Windows notifications (per module). A module publishes
alerts by adding `"x-notifications": {"path": "/api/notifications"}` to its manifest; MyHub polls running modules
every minute with `?after=<last id>` and the module's token, expecting `{"notifications": [{"id", "title", "body",
"created_at"}]}`. Dealer does this.

**Module theme**: MyHub hands its theme to every module page as CSS custom properties on `<html>` (`--hub-bg`,
`--hub-surface`, `--hub-surface-alt`, `--hub-line`, `--hub-text`, `--hub-subtext`, `--hub-accent`, `--hub-accent-soft`,
`--hub-on-accent`, `--hub-radius`, `--hub-radius-small`, `--hub-font`), sets `data-hub-theme="dark|light"`, and fires a
`hubtheme` event when you change the theme. Only colours and sizes are passed. A module can use them with fallbacks,
e.g. `background: var(--hub-bg, #15171c)`; Guardian and Privacy do.

**Automatic backups** (Settings → Your data): off, every 6 hours, daily, every 3 days or weekly; keeps the newest 3–30.
Each is a zip of MyHub's settings folder plus, optionally, each module's `.<name>_data` folder (files over 100 MB are
left out). **Restore from backup** accepts these zips.

**Lights by hand**: the Lights widget's menu can add a bulb from its device ID and local key (no Tuya account),
for keys you got another way.

**Windows integration**: Start Menu, desktop and start-with-Windows shortcuts (Settings page),
a single running instance, and **Ctrl+Alt+H** to summon or hide MyHub from anywhere.

## Keyboard

| Keys | Action |
|---|---|
| Ctrl+Alt+H | Bring MyHub to the front / minimise it (works anywhere) |
| Ctrl+F or Ctrl+K | Search apps |
| Ctrl+N | Add an app |
| Ctrl+1 / 2 / 3 / 4 | Dashboard / Apps / Settings / Claude |

## Security notes

- **No background network access to file shares.** Icons, previews and the background image are only
  loaded from local disks. Network paths (`\\server\share`, `file://host/…`, mapped network drives)
  are only touched when you launch an app or open its location, because merely probing such a path
  makes Windows send your login hash to that server. Apps on a network share show a letter instead of an icon.
- **Backups are trusted input.** A backup decides what every tile runs. Restoring one warns you how many
  apps run as administrator or point at a network share. Only restore backups you made yourself.
- **Web search only opens http(s) addresses**, and weather coordinates are validated before use.
- **Single instance per user and session.** Another account can't hijack or signal your MyHub.
- **Running MyHub as administrator** shows a warning, because every app launched from it inherits admin rights.
- **Hub modules are approved, then pinned.** MyHub stores a hash of each approved manifest. If the manifest
  changes, MyHub asks again before running it. Backends listen on 127.0.0.1 only and get a fresh random
  token each start. The token is passed in the environment and the URL fragment, never on the command line.
  The embedded browser can only navigate within the module's own origin (other links open in your browser),
  has no access to MyHub, and denies all permission requests (camera, location and so on). Restoring a
  backup clears module approvals.
- **Claude stays local to you.** The `myhub` MCP server listens on a named pipe only your Windows account can open.
  `MyHub.exe --mcp-bridge` (started by Claude Code) just relays to it. Module calls are limited to each module's
  `/api/*` and `/health` routes on 127.0.0.1, adding a module always needs your approval in a dialog, and
  the myhub tools only pass data on to your own local modules. Files you attach are read by Claude Code, so their
  contents are part of your Claude conversation (processed by Anthropic, like anything else you share with Claude). The chat page is served
  from inside the exe and can't navigate anywhere else.
- **Developer switches** (`--selftest`, `--capture`, `MYHUB_DATA`) exist only in Debug builds, not in the installed exe.
- Settings (including notes and to-dos) are stored as plain JSON in your profile, protected by normal
  Windows account permissions. Don't keep passwords in the Notes widget.

## Data

Settings live in `%APPDATA%\MyHub\config.json`. Module logs and the embedded browser profile live in `%LOCALAPPDATA%\MyHub`. Use **Settings → Your data** to back up and restore it.

## Adding a widget type

1. Create a class in `src/MyHub/Widgets/` that derives from `WidgetBase`. Build its UI in `Initialize()`,
   save its state with `Set(key, value)`, and add items to its ⋯ menu with `GetMenuItems()`.
2. Register it in `WidgetRegistry.All`.

## Development

Open `MyHub.sln` in Visual Studio or Rider, or from a terminal:

```powershell
cd src/MyHub
dotnet run
# Checks that don't touch your real settings:
$env:MYHUB_DATA = "$env:TEMP\myhub-test"
dotnet run -- --selftest $env:TEMP\myhub-test\out   # services, icons, app scan -> selftest.txt
dotnet run -- --capture  $env:TEMP\myhub-test\shots # renders each page to PNG
dotnet run -- --moduletest <module folder> <out dir> # end-to-end hub module check
```
