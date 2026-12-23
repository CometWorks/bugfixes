# Escape quits without saving at the window-close prompt

In a world that allows saving, Alt+F4 or the window's X opens “Do you want to
save your progress?” Pressing Escape quits the game and discards unsaved work.

`MySandboxGame.Window_OnManualWindowCloseRequest` opens a Yes/No message box.
On Escape, `MyGuiScreenMessageBox.Canceling` closes the box and reports No.
`OnSaveWorldMessageBoxCallback` then ends the session and exits, just as if
the player had clicked No.

The game treats Escape as No on every Yes/No box. Everywhere else that answer
only backs out of a dialog. This prompt is the one place where it throws away
the player's unsaved work, so Escape counts as a bug here.

`CancelWindowClosePatch` detaches that callback when the box is being canceled
and the session still exists. The game closes the prompt normally. Both buttons
use `OnClick`, so Yes still saves and exits and No still exits without saving.
If the session has already unloaded, the [existing crash fix](save-progress-box-after-unload.md)
still handles the answer. If a game update renames the callback, the fix logs a
warning at startup and stays off.

## Regression test

Build the client plugin in Release and run `dotnet run --project tests/cancel-window-close`
on Linux. The test loads the game assemblies, binds the save prompt callback the
way the game does and calls the message box's `Canceling` and `OnClick`. It
stubs out the box's style table, sound and screen closing, and records what the callback
receives.

Without the fix, Escape answers No. With the fix, Escape leaves the callback
unanswered and the Yes and No buttons still reach it. Escape still answers No
with no session, for the unload fix, and on another Yes/No box.

## In-game test

On SE1 1.211.019 under Linux and .NET 10, a headless client loaded a disposable
offline world. A test plugin changed the session description in memory and
invoked the window-close handler. Remote sent Escape and clicked the buttons.

Without Bugfixes, Escape delivered No and the client exited with the checkpoint
unchanged. With the fix, two successive close requests canceled with Escape
left the same session running. Its frame counter advanced, the unsaved description
remained in memory and the checkpoint stayed unchanged. No then exited without
writing the change. In a separate run, Yes after an Escape saved the description
to `Sandbox.sbc` and exited. Escape on an unrelated Yes/No box still delivered No.

The test started at the game's window-close handler. It did not exercise native
window events or run on Windows.

To repeat it by hand in a disposable offline world with saving on and autosave
off: place a block, press Alt+F4, then Escape, and check that the world goes on
with the block in place. Close with X and choose No: after a reload the block
is gone. Place another block, cancel a close with Escape, then close again and
choose Yes: after a reload the block is there.
