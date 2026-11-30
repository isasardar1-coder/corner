## Corner 1.1.8

Downloads: **Corner-Windows.zip** (Windows 10 and 11) and **Corner-Mac-Swift.zip** (Mac, Apple Silicon and Intel,
macOS 12 or newer). The [README](https://github.com/isasardar1-coder/corner#readme) says how to open them the first time.

### How to update

- **Windows, from 1.1.0 or newer, and Mac, from 1.1.3:** nothing to do; Corner fetches it by itself.
- **Mac, before 1.1.3:** download `Corner-Mac-Swift.zip` once more and replace Corner.app in Applications. Your tasks
  are kept. The first open needs the same step as before (see the README).
- **Windows, from 1.0.0:** download `Corner-Windows.zip`, quit Corner (right-click its tray icon), and put the new
  `Corner.exe` in place of the old one. Keep your other files.

### New on Windows

- **Peak and dip notices say when.** Under the line there is now a second sentence: "Peak starts at 5:15pm." or
  "Dip starts at 2:15pm.", in the clock you chose (24h or am/pm).
- **Notices stay for 15 seconds** (it was 13), and longer while the pointer is on them.
- **"Ready for the next one?" names the task once.** While it asks, the next-task box under it (corner panel) and the
  task's row in the list (Full Mode, and the open list in the corner panel) step aside. They are back as soon as you
  answer.
- **One icon everywhere.** The tray and the taskbar both show the white hot-corner picture, in light mode and in dark
  mode. Before, they could show two different ones.
- **The version is in the file.** Right-click `Corner.exe` > Properties > Details now shows the version number.

### Fixed on the Mac

- **Typing a routine.** The "Add a routine" box, the box for a routine's minutes, a routine being edited and the
  nap's minutes box did not redraw while you typed, so the pale hint could stay behind your words and letters typed
  into a minutes box could stay visible. They now redraw on every keystroke, as the "Add a task" box always did.
