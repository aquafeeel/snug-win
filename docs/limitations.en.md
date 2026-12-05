# Known Limitations

[简体中文](limitations.md) · **English**

Known limitations and practical workarounds for SnugWin on Windows 10/11, grouped into general behavior and per-remote-app quirks.

## General

| Limitation | Details |
| :--- | :--- |
| Virtual display pipe & elevation required | Depends on the `virtual-display-rs` named pipe (`\\.\pipe\virtualdisplaydriver`, installable in-app under Settings). Uses an elevated `requireAdministrator` manifest for UIPI window control, CCD display changes, and injected touch interception; silent autostart uses Task Scheduler rather than `HKCU\Run` |
| Unofficial companion | Unaffiliated with NetEase UU Remote, CrossDesk, AskLink, RustDesk, or their developers; upstream updates to remote clients may alter detection or input behavior |
| No automatic device rotation | When switching between portrait and landscape, add one virtual screen per orientation under Settings → Multi-Screen and switch displays in your remote client |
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
| Enumerates displays only at launch | Enable 「提前准备虚拟屏」 (Keep Screens Ready). After adding/resizing a screen or if CrossDesk starts first, restart CrossDesk (via idle silent auto-restart or One-Click Restart Remote) |
| Exiting a screen returns windows only | Because CrossDesk cannot hot-detect newly recreated screens, Exit This Screen returns windows while keeping the display active |
| Mobile mouse mode must be Absolute | In Relative Mouse mode, one-finger drag only moves the cursor instead of triggering native scroll & selection |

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
