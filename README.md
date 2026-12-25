# Usage Monitor

A small always-on-top Windows widget showing how much Claude and ChatGPT (Codex) usage you have left.

![The widget, taskbar strip and settings](new-ui.png)

Run `UsageWidget-Setup.exe` to install it (no administrator rights needed). Uninstall it from Windows Settings > Apps. Each computer needs Claude Code and the ChatGPT app installed and signed in.

Drag to move it. Drag its bottom-right corner to resize it. A small strip on the taskbar shows the same usage; drag it along the taskbar to move it. Right-click either one for settings.

| Color | Meaning |
|---|---|
| Black | Usage left, 5-hour timer running |
| Green | Timer not running: send a message to start it |
| Red | 5-hour or weekly limit used up |
| Gray | Usage can't be read (the card says why) |

- `build.cmd` rebuilds the setup file with the compiler included in Windows.
- Every 2 minutes it asks the installed Claude Code (`/usage`) and Codex (`account/rateLimits/read`) programs. This sends no messages and uses none of your plan. The widget never reads your login tokens.
- `src/Core.cs` reads usage and picks the color, `src/App.cs` is the window, `src/Look.cs` draws it, `src/Taskbar.cs` finds free taskbar space, `src/Setup.cs` is the installer, `src/Tests.cs` is the tests.
