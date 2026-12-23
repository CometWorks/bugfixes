# Escape quits without saving at the window-close prompt

In a world that allows saving, Alt+F4 or the window's X opens “Do you want to
save your progress?” Pressing Escape quits the game and discards unsaved work.

`MySandboxGame.Window_OnManualWindowCloseRequest` opens a Yes/No message box.
On Escape, `MyGuiScreenMessageBox.Canceling` closes the box and reports No.
`OnSaveWorldMessageBoxCallback` then ends the session and exits, just as if
the player had clicked No.

`CancelWindowClosePatch` detaches that callback when the box is being cancelled
and the session still exists. The game closes the prompt normally. Both buttons
use `OnClick`, so Yes still saves and exits and No still exits without saving.
If the session has already unloaded, the [existing crash fix](save-progress-box-after-unload.md)
still handles the answer.

## Regression check

1. Load a disposable offline world with saving enabled and autosave off. Place
   a block without saving.
2. Press Alt+F4, then Escape at the save prompt. Check that the prompt closes,
   gameplay resumes and the block is still there.
3. Close the window with X and choose No. Reload the world and check that
   the block is absent.
4. Place another block, cancel a close with Escape, then close again and
   choose Yes. Reload the world and check that the block is present.

## In-game test

On SE1 1.211.019 under Linux and .NET 10, a headless client loaded a disposable
offline world. A test plugin changed the session description in memory and
invoked the window-close handler. Remote sent Escape and clicked the buttons.

Without Bugfixes, Escape delivered No and the client exited with the checkpoint
unchanged. With the fix, two successive close requests cancelled with Escape
left the same session running. Its frame counter advanced, the unsaved description
remained in memory and the checkpoint stayed unchanged. No then exited without
writing the change. In a separate run, Yes after an Escape saved the description
to `Sandbox.sbc` and exited. Escape on an unrelated Yes/No box still delivered No.

The test started at the game's window-close handler. It did not exercise native
window events or run on Windows.
