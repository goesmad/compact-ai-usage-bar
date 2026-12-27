# Token Spend Watcher

A tiny Windows overlay for Codex usage. The display is one solid black, always-on-top line with a token count, quota used, time until reset, and rough Sol and Astra prompt counts.

## Run

From PowerShell in this folder:

```powershell
.\build.ps1
.\bin\TokenSpendWatcher.exe
```

The build uses the Windows .NET Framework 4.x compiler. The resulting executable can also be opened directly from Explorer. If local execution policy blocks the build script, run `powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\build.ps1` for that build.

Click once to switch between the five-hour and weekly windows. Drag the overlay to move it or snap it to any edge of the monitor, including the edge behind the taskbar. Hover over the strip to show `[X]`. It hides five seconds after the pointer leaves. The app remembers these settings under `%LOCALAPPDATA%\TokenSpendWatcher`.

## Reading the numbers

- The app reads local Codex rollout logs every five seconds from `%USERPROFILE%\.codex\sessions`, or from `$env:CODEX_HOME\sessions` when configured. It makes no network requests.
- **Tokens** are the raw tokens recorded locally during the displayed window, including cached input. Activity on other devices and usage absent from the logs are outside this count.
- **Quota % and reset** come from the latest matching Codex quota snapshot. The app waits for a new snapshot when a reset passes.
- **Sol and Astra** are rough prompt estimates for the selected window, based on average tokens per completed turn and observed percentage changes during recent usage of each model family. Prompt size, reasoning effort, and simultaneous activity can change the result. A dash means the logs contain insufficient history for that estimate.

## Icon

The GM icon is available as [ICO](assets/gm.ico) and [PNG](assets/gm.png). It uses white Montserrat Bold lettering on a rounded black tile.
