# Pictures of WinZap

Pictures of WinZap for others to see are taken of its demo, never of somebody's own chats. The demo is a WinZap with invented people and chats: it doesn't connect to WhatsApp, and keeps to a folder of its own (`%LOCALAPPDATA%\WinZap-Demo`), so your WinZap can stay open beside it. It is in no release.

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1 -Demo
```

Then start `dist-demo\WinZap.exe`. The chats are made anew at each start, with times just before it. What can't be done without a connection, such as calls, isn't in it.

- The people, the chats and what they say are in [`core/src/engine/demo.rs`](../core/src/engine/demo.rs), and the pictures in them, drawn for WinZap, in `core/src/demo`. Keep the people invented and the numbers in 202-555-01xx, which is set aside for fiction.
- WinZap's own language and theme are chosen in its settings, as ever. It starts in English.
- `Alt+Print Screen` copies the window alone.
- The pictures the README shows go in `docs/screenshots`, one of each in the light theme and in the dark, at the same window size. A chat looks best in a window that isn't the whole screen, about 1280 × 860.
