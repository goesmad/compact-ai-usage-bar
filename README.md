# Token Spend Watcher

A tiny Windows overlay for Codex usage. The display is one solid black, always-on-top line with a token count, quota used, time until reset, and rough Sol and Astra prompt counts.

## Run

From PowerShell in this folder:

```powershell
.\build.ps1
.\register-app.ps1
.\bin\TokenSpendWatcher.exe
```

The build uses the Windows .NET Framework 4.x compiler. Registration adds a Start menu entry and registers the executable with Windows for your user account. You can also launch the executable directly from Explorer. Rerun registration if you move the project.

Click once to switch between the five-hour and weekly windows. Drag the overlay to snap it to a visible monitor edge. At the taskbar, it snaps flush to the edge of the usable desktop. Hover over the strip to show `[X]`. It hides when you click elsewhere or five seconds after the pointer leaves. The app remembers these settings under `%LOCALAPPDATA%\TokenSpendWatcher`.

## Reading the numbers

- The app reads local Codex rollout logs every five seconds from `%USERPROFILE%\.codex\sessions`, or from `$env:CODEX_HOME\sessions` when configured. It makes no network requests.
- **Tokens** are the raw tokens recorded locally during the displayed window, including cached input. Activity on other devices and usage absent from the logs are outside this count.
- **Quota % and reset** come from the latest matching Codex quota snapshot. The app waits for a new snapshot when a reset passes.
- **Est. prompts left** shows the most recently used Sol and Astra versions with enough local history for an estimate. Estimates use average tokens per completed turn and observed percentage changes for that version. Prompt size, reasoning effort, and simultaneous activity can change the result.

## Icon

The GM icon is available as [ICO](assets/gm.ico) and [PNG](assets/gm.png). It uses white Montserrat Bold lettering on a rounded black tile.
