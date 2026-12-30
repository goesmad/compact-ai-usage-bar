# Compact AI Usage Bar for Codex and Claude Code

A small, always-on-top Windows usage overlay. See Codex tokens, quota usage and reset times, with rough prompt counts for models used today. Codex and Claude are detected automatically and appear side by side when both are open.

![Compact AI Usage Bar showing sample Codex usage and prompt estimates](assets/screenshot.png)

## Build and run on Windows

```powershell
.\build.ps1
.\register-app.ps1
.\bin\CompactAiUsageBar.exe
```

The build uses the Windows .NET Framework 4.x compiler. Registration adds a Start menu entry and registers the executable for your Windows user account. Run registration again after moving the project.

## Controls

- The default window is 7D. When a provider has both windows available, click the bar or use the right-click switch to change between 5H and 7D.
- Use **Refresh Codex usage** in either right-click menu to fetch the current account quota after a plan change. The bar also queries Codex when it opens and about every five minutes. When Codex reports a single quota window, the bar uses it automatically and hides the window prefix.
- Toggle **Show estimated prompts left** in either right-click menu. Hiding estimates also turns off the warning for fewer than five estimated prompts.
- Turn on **Show token speed** in either right-click menu to see the Codex output rate. It is off by default and the bar remembers your choice.
- **Thread notification sounds** is on by default. Toggle it from the bar or tray menu. The bar still plays thread sounds while hidden in the tray.
- Drag it to snap to a monitor edge. At the physical screen edge the overlay reasserts its topmost position without taking keyboard focus. Windows can still put system surfaces such as the Start menu or the secure desktop above ordinary desktop apps.
- The bar runs without a taskbar button or an Alt+Tab entry. Right-click the bar and choose **Hide to tray** to hide it from the desktop. Double-click the GM tray icon to restore it.
- Both right-click menus include a control to switch the usage window and an **Exit** command. In the bar's menu, **Exit** is directly below **Hide to tray**.
- The bar restores its last position after relaunch. From 90% up to 100%, the bar uses a vivid red background with white text. At 100%, it returns to black and highlights the percentage and countdown in red.
- Hover over the bar to open statistics, or choose **Statistics** from either right-click menu. The panel attaches above a bottom-docked bar. Move away to dismiss a hover panel, or press Escape after opening it from the menu.

![Overlay at 95 percent usage with a red background and white text](assets/reset-warning.png)

## Codex statistics

Running threads appear in amber, switching to green when the usage percentage turns yellow. Subagents appear in blue. Both counts pulse together from three dots down to one and back. Prompt estimates use white when their accent color is already in use.

Counts use recent local turn events and their timestamps. A turn with no completion event is dropped after 30 minutes without a log update.

The `tok/s` value estimates active Codex output over the last 10 seconds across running threads and subagents. Codex reports output in batches, so the value updates as those counts arrive and disappears when there is no recent output.

Codex thread completion plays a soft two-note chime. An input request or terminal error plays a shorter sound. The bar uses new local turn records and supported Desktop request events, including questions and MCP approval prompts. Questions at the end of a response use the input sound when the final message ends in a question mark.

The dashboard combines token usage, completed turns, subagent starts and MCP calls. The **7D**, **31D** and **12M** buttons apply to the whole view. Move the pointer away or press Escape to close it. The dashboard fits the available screen space and uses page buttons when the subagent or MCP list has more rows.

**Tokens by model** estimates USD cost for recorded requests with a token breakdown and a published Standard API rate. It uses 30-minute cache writes and includes long-context pricing. If the estimate covers only some tokens, the dashboard shows the number priced. Tool charges and surcharges are outside this estimate. [OpenAI API pricing](https://developers.openai.com/api/docs/pricing)

**Subagents** can group runs by role and skill, agent name, project, or workspace folder. Use **Prefix** to filter by any of those fields. A task name such as `tsw__reviewer__antislop_code` records the project, role, and primary skill. Omit the skill when the task needs none. Numbered suffixes such as `__02` identify separate agents in the same chat and share the same group. Older runs use the recorded role when available. Choose **Agent name** to inspect their original names.

**Project** uses the task's project prefix when recorded. It can also match older runs to that prefix when their repository or workspace uniquely identifies the project. Without a prefix it uses the repository or workspace root. **Workspace folder** groups by the folder recorded for the run, with the spawning chat's folder as a fallback.

The table shows starts in the selected range, how many logged a successful completion, tokens recorded in the range, and the first reported reasoning effort for each run. Codex Auto Review appears in the model chart.

Select a subagent and a **Run** to see the Codex chat that spawned it. Use **Open chat** to review that conversation in Codex before choosing **Helpful** or **Not helpful**. Nested subagents link to their top-level chat. The Helpful column shows how many of your rated runs you marked helpful. Ratings are stored on this device. Counts and token usage come from local Codex sessions and archives.

![Codex statistics dashboard with sample token usage, subagent ratings and MCP activity](assets/statistics.png)

## Reset reminders

Open **Reset notes** from the bar or tray menu and choose a provider and quota window. The note stays on this device. When that quota resets, the notification includes the note. Click the notification to reopen it, or use **Copy** in the note editor to paste it into a chat.

The bar watches a window after it reaches 100% or has a saved note. Keep the app running, including in the tray. After the deadline, it continues reading the local feeds and checks Codex through its [read-only rate-limit API](https://learn.chatgpt.com/docs/app-server#6-rate-limits-chatgpt) when the desktop CLI is available. The first check starts about five seconds after the deadline, with retries about once a minute for the first 15 minutes. Claude confirmation depends on a fresh status-line update. The bar plays a Windows notification sound when it confirms the reset.

## Where the numbers come from

**Codex** is shown while the Codex desktop window is open. The overlay reads JSONL session records from `%USERPROFILE%\.codex\sessions` or the `CODEX_HOME` override. The token total includes cached input recorded by this device. The quota percentage and reset come from the latest matching Codex snapshot. Models used in your threads today appear with an estimate once enough data is available. The Codex bar turns red if an estimate falls below five, and zero counts are hidden.

**Claude** is shown while Claude Desktop or Claude Code is running. Quota and reset come from the Claude Code status-line feed. The bar shows a waiting message until the feed supplies quota data.

### Enable the Claude Code feed

Add a `statusLine` entry to Claude Code's user settings at `%USERPROFILE%\.claude\settings.json`. This example uses PowerShell 7 (`pwsh.exe`). Replace the path with the actual location of this project's script. If you already use a custom status line, keep it and forward the same stdin JSON to this script from your existing command.

```json
{
  "statusLine": {
    "type": "command",
    "command": "pwsh.exe -NoProfile -File \"F:/code/projects/apps/compact-ai-usage-bar/claude-statusline.ps1\""
  }
}
```

The script saves only the two quota percentages and reset timestamps under `%LOCALAPPDATA%\CompactAiUsageBar`. It performs no network requests and reads no credentials. Claude Code emits rate-limit fields when the plan supports them and a session has received an API response. See [Claude Code's status-line documentation](https://code.claude.com/docs/en/statusline#rate-limit-usage).

## App icon

The rounded icon pairs white Montserrat Bold GM lettering with a small pink AI label. [ICO](assets/gm.ico) · [PNG](assets/gm.png)
