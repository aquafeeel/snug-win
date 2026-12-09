# Known Limitations

[简体中文](limitations.md) · **English**

Known limitations and practical workarounds for SnugWin on Windows 10/11, grouped into general behavior and per-remote-app quirks.

## General

| Limitation | Details |
| :--- | :--- |
| Virtual display pipe & elevation required | Depends on the `virtual-display-rs` named pipe (`\\.\pipe\virtualdisplaydriver`, installable in-app under Settings). Uses an elevated `requireAdministrator` manifest for UIPI window control, CCD display changes, and injected touch interception; silent autostart uses Task Scheduler rather than `HKCU\Run` |
| Unofficial companion | Unaffiliated with NetEase UU Remote, CrossDesk, AskLink, RustDesk, or their developers; upstream updates to remote clients may alter detection or input behavior |
| No automatic device rotation | When switching between portrait and landscape, add one virtual screen per orientation under Settings → Multi-Screen and switch displays in your remote client |
| Each screen fits one remote app | Proportions follow the app chosen in 「适配远控」 (Fit remote) in screen details or Screen Settings; connecting with another remote leaves black bars—add a separate screen per app if you switch frequently |
| Phones taller than 2:1 keep thin bars in portrait | Portrait proportions are capped at 2:1; the excess renders as thin bars at the top and bottom |
| In desktop mode, system Open and Save panels may extend beyond the screen | System Open/Save dialogs have a minimum width wider than a portrait phone screen; desktop mode does not switch resolutions automatically, so right-side buttons can fall off screen when a dialog pops up. Pick a wider resolution for that virtual display in Windows Settings → System → Display → Display resolution; in touch mode, SnugWin automatically steps up to fit attached dialogs and steps back once closed |
| Headless hosts without a physical monitor | Windows only exposes a default desktop when a display exists; exiting the screen in Screen Settings or disabling it in Settings restores your window layout |
| Rare lingering virtual display after disconnect | Occurs if the remote client log misses a disconnect event; disable the screen in Settings or end the session from the tray menu to return windows and retire displays |
| Zoomed text may persist in VS Code / Cursor if closed from inside the app | Closing a window via shortcut or menu inside the app rather than via its close button or the App Library can retain enlarged zoom; press `Ctrl + -` as indicated in the banner to restore it |

## UU Remote

| Limitation | Details |
| :--- | :--- |
| Single active controlling device | Up to 4 virtual displays can be configured and swapped on demand; simultaneous multi-controller sessions are not supported |
| Connections start on the primary display | Select the Snug display in UU Remote's screen switcher, or mark a resident main screen / enable model matching |

## CrossDesk

| Limitation | Details |
| :--- | :--- |
| Windows CrossDesk 1.7.8 or later recommended | Older 1.7.7 and earlier enumerate displays only at launch (`CrossDeskCheck` flags `< 1.7.8` as unsupported and logs an error without reconnect prompts; Windows retains legacy `< 1.7.8` idle silent auto-restart and manual One-Click Restart fallback). `1.7.8+` natively re-lists displays while idle and is never idle-restarted |
| Enumerates displays at connection time (`1.7.8+`) | With Keep Screens Ready on, screens appear immediately on connection; otherwise SnugWin creates the screen after connection, shows 「重新连接 CrossDesk 以识别新屏幕」, and reconnecting within 15 seconds makes it selectable |
| Absolute Mouse required, with virtual mouse hidden | In Relative Mouse mode, one-finger drag only moves the cursor instead of triggering native scroll & selection. From 1.7.8 onward, a virtual mouse appears by default on each connection—taps land at its arrow tip rather than under your finger, so tap **Hide mouse** in the floating menu |
| Drag text selection unavailable on Android | After holding ~0.4 seconds (Android system long-press timeout, adjustable in Accessibility settings), CrossDesk sends a right-click and does not forward the drag that follows; double-tap a word or use Copy / Select All in the context menu |

## AskLink (连连控)

| Limitation | Details |
| :--- | :--- |
| Connections start on the primary display | Open AskLink's control panel display switcher and select the newly added last display (AskLink omits display names) |
| Enumerates displays at connection time | Enable Keep Screens Ready so screens appear immediately; otherwise reconnect within 15 seconds after initial connection for the new virtual screen to show up |
| One-finger swipe pans locally in AskLink | AskLink does not send plain one-finger swipes to the host; hold ~0.5s then drag for smooth inertial scrolling, hold ~1s for right-click (drag-selection unavailable) |
| Picture freezes after exiting viewed screen | Switch back to the primary display from AskLink's control panel |

## RustDesk (Self-Hosted)

| Limitation | Details |
| :--- | :--- |
| Self-hosted servers only | Official public servers sit overseas and are hard to reach from mainland China; configure your self-hosted ID server and Key on both ends (see [Self-hosted server](https://github.com/zephyr4123/snug/blob/main/docs/remotes/rustdesk/self-hosted.md) in Chinese) |
| Connections start on the main display | Switch displays from the toolbar menu and pick the last entry (menu shows numbers only); enabling Set as Main Display lands directly on that screen |
| Touch mode required | Select **Touch mode** via the hand icon in the remote toolbar; in Mouse mode, double-tap then drag turns into scrolling because SnugWin cannot inspect the client's selected mode |
| Drag text selection unavailable | After holding ~0.5s, the RustDesk mobile client treats it as a long-press right-click and stops sending drag motion; double-tap to select a word, use Copy / Select All from the context menu, use `Shift + Arrow` keys, or temporarily disable touch gestures |
| Slight initial jump on swipe start | RustDesk emits swipe motion only after the finger travels a short distance and catches up at once |
| Windows 1.5.3+ IPC peer-exe validation fallback | RustDesk 1.5.3 enforces `rustdesk.exe` client verification on Windows main named pipe `\\.\pipe\RustDesk\query`; SnugWin never spoofs process identity or bypasses verification—after one rejected probe per host PID generation it suppresses repeated probes, reads session stream events from `RustDesk_rCURRENT.log`, and maps `\\.\DISPLAY*` monitors + bounds to active screens |
