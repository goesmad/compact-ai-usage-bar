# Compact AI Usage Bar for Codex and Claude Code

A small, always-on-top Windows usage overlay. See Codex tokens, quota usage and reset times, with rough prompt counts for Sol, Astra and Terra. Optionally add Claude Code quota usage and reset times to the same strip.

![Compact AI Usage Bar showing sample Codex usage and Sol, Astra and Terra estimates](assets/screenshot.png)

## Build and run on Windows

```powershell
.\build.ps1
.\register-app.ps1
.\bin\CompactAiUsageBar.exe
```

The build uses the Windows .NET Framework 4.x compiler. Registration adds a Start menu entry and registers the executable for your Windows user account. Run registration again after moving the project.

## Controls

- Click the bar to switch between the five-hour and seven-day windows.
- Drag it to snap to a monitor edge. At the physical screen edge the overlay reasserts its topmost position without taking keyboard focus. Windows can still put system surfaces such as the Start menu or the secure desktop above ordinary desktop apps.
- Hover to reveal `[X]`. Click it to hide the bar in the notification area. Double-click the GM tray icon to restore the overlay. To stop the app, right-click the tray icon and choose **Exit**.
- Both right-click menus offer the same usage-window and Claude controls. The overlay has **Hide to tray**, and the tray has **Exit**.
- The bar restores its last position after relaunch. When the displayed quota goes above 90%, the bar turns red with white text.

## Where the numbers come from

**Codex** is shown while the Codex desktop window is open. The overlay reads JSONL session records from `%USERPROFILE%\.codex\sessions` or the `CODEX_HOME` override. The token total includes cached input recorded by this device. The quota percentage and reset come from the latest matching Codex snapshot. Prompt counts use completed local turns and quota changes for the displayed model version. Models without enough history are omitted.

**Claude** is shown while Claude Desktop or Claude Code is running and monitoring is enabled. Quota and reset come from the Claude Code status-line feed. The feed does not report tokens spent in the quota window or equivalent prompt estimates. Desktop detection works without a feed and shows that it is waiting for usage.

### Enable the Claude Code feed

Add a `statusLine` entry to Claude Code's user settings at `%USERPROFILE%\.claude\settings.json`. This example uses PowerShell 7 (`pwsh.exe`). Replace the path with the actual location of this project's script. If you already use a custom status line, keep it and forward the same stdin JSON to this script from your existing command.

```json
{
  "statusLine": {
    "type": "command",
    "command": "pwsh.exe -NoProfile -File \"F:/code/apps/compact-ai-usage-bar/claude-statusline.ps1\""
  }
}
```

The script saves only the two quota percentages and reset timestamps under `%LOCALAPPDATA%\CompactAiUsageBar`. It performs no network requests and reads no credentials. Claude Code emits rate-limit fields when the plan supports them and a session has received an API response. See [Claude Code's status-line documentation](https://code.claude.com/docs/en/statusline#rate-limit-usage).

## App icon

The rounded GM icon uses white Montserrat Bold lettering. [ICO](assets/gm.ico) · [PNG](assets/gm.png)
