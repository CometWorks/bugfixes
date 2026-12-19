# Message of the Day drawn twice after a resize

A player who joins a server while their character is still in the world gets the
Message of the Day dialog (`MyGuiScreenMotD`) instead of the respawn screen. This
happens, for example, after a reconnect. If the game window changes size while
that dialog is open, its text is drawn a second time on top of itself, slightly
shifted. The title and the Continue button look normal. Each further resize adds
another copy. Closing the dialog clears all of them.

`MyGuiScreenMotD.RecreateControls` builds its caption, text box and button
without calling `MyGuiScreenBase.RecreateControls`, which is the method that
clears a screen's controls. Every other screen calls it first.
`MySandboxGame.UpdateScreenSize` recreates the controls of every open screen when
the screen size changes. For this dialog, that adds a new set of controls on top
of the old one. The old caption and button sit exactly under the new ones. The
old text box keeps the line layout from the old screen size, so its text shows up
shifted.

On Linux, LinuxCompat resizes the backbuffer whenever the window size changes, so
the window manager can trigger this too. One client was resized from 3840x2224
to 3840x2160 while it was idle in the dialog.

## The fix

`MotdResizePatch` adds a prefix to `MyGuiScreenMotD.RecreateControls` that calls
the base method first, as every other screen does. This clears the old controls
before the dialog adds new ones. The constructor's own call has nothing to clear
and is skipped.

## Testing

`tests/motd-resize/rig.py control|fix` starts a local Magnetar server with a
Message of the Day and one rendering headless client. The client joins and
respawns, its game closes, and it joins again while its character is still in
the world, so the server shows it `MyGuiScreenMotD`. With the dialog open, the
probe in `tests/motd-resize/probe` switches the backbuffer to 640x544 and back to
640x480 with `MySandboxGame.SwitchSettings`, the call LinuxCompat makes. The rig
counts the dialog's text boxes through the Remote plugin and takes a screenshot
after each step.

On Linux (msi, game 1.211.019, Pulsar Interim, Magnetar dedicated server, 2026-12-19):

| run | text boxes at 640x480, after 640x544, after 640x480 again | screenshot at the end |
|---|---|---|
| control (no Bugfixes) | 1, 2, 3 | ![three copies of the text](motd-resize/before.png) |
| fix | 1, 1, 1 | ![one copy of the text](motd-resize/after.png) |

Not tested on Windows, where the dialog runs the same game code.
