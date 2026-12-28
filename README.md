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
- Right-click the bar and choose **Hide to tray** to hide it. Double-click the GM tray icon to restore it.
- Both right-click menus offer the same usage-window and Claude controls, and both have **Exit**. In the bar's menu, **Exit** is directly below **Hide to tray**.
- The bar restores its last position after relaunch. From 90% up to 100%, the bar uses a vivid red background with white text. At 100%, it returns to black and highlights the percentage and countdown in red.
- Hover over the bar to open statistics, or choose **Statistics** from either right-click menu. The panel attaches above a bottom-docked bar. Move away to dismiss a hover panel, or press Escape after opening it from the menu.

![Overlay at 95 percent usage with a red background and white text](assets/reset-warning.png)

## Codex statistics

The bar shows green running-thread and blue subagent counts while work is in progress. Counts use recent local turn events. A turn with no completion event is dropped after 30 minutes without a log update.

**Usage** shows solid token bars by model for today, the last 7 or 31 days, or the last 12 calendar months. **Activity** uses the same range for completed turns, subagents started, and recorded MCP calls by app or server. The charts use the Codex session and archive files on this device. The Claude quota feed does not include that history.

![Attached Usage panel with demo token totals and solid bars stacked by model](assets/statistics.png)

## Reset reminders

Open **Reset notes** from the bar or tray menu and choose a provider and quota window. The note stays on this device. When that quota resets, the notification includes the note. Click the notification to reopen it, or use **Copy** in the note editor to paste it into a chat.

The bar watches a window after it reaches 100% or has a saved note. Keep the app running, including in the tray. After the deadline, it continues reading the local feeds and checks Codex through its [read-only rate-limit API](https://learn.chatgpt.com/docs/app-server#6-rate-limits-chatgpt) when the desktop CLI is available. The first check starts about five seconds after the deadline, with retries about once a minute for the first 15 minutes. Claude confirmation depends on a fresh status-line update. The bar plays a Windows notification sound when it confirms the reset.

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
