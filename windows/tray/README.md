# Jetlink tray app for Windows

A small icon that runs `jetlink-server.exe` and shows what it does. Put
`JetlinkTray.exe` in the same folder as `jetlink-server.exe` and start it.
It needs nothing else: .NET Framework 4.8 is part of Windows 11.

| Icon | Meaning |
| --- | --- |
| Grey | Stopped |
| Yellow | Starting, preparing a model, waiting for the comma, or no frames now |
| Green | Frames arrived in the last 3 seconds and were on time (50 ms) |
| Red | An error, slow frames, no answer from the server, or a comma that cannot be opened (no WinUSB driver) |

The app runs `jetlink-server serve --usb --status-port 5600 --web-auth <file>`
and reads `/events` on 127.0.0.1 ([protocol](../../docs/control-protocol.md)).
The server makes the page's password at the first start; **Show status page
password** shows it, with a button to copy it. If you change it on the page, the app cannot sign in any
more: press Stop, delete `web-password.bin`, press Start.

The log (`tray.log`, at most two files of 5 MB) and the password files are in
`%LOCALAPPDATA%\Jetlink`.

Use the charger: on battery, Windows can sleep even while the app asks it not to.

`build.cmd` builds it. To try it without a server, run
`out\try-with-fake-server\try.cmd`: it shows each state for some seconds, and
crashes after a minute.
