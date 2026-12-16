# Chat crash while waiting to respawn

A Windows Legacy client crashed when a player submitted `!info` on the respawn screen.
The client log reported a missing session or local player before the crash in
`AnimationCommands.GetAnimationCommands`.

For text that matches no registered command, `MyChatCommandSystem.CanHandle` asks
the animation handler to look for a match. The handler checks inventory emote
ownership using `LocalHumanPlayer.Id.SteamId` before comparing the command text.
Even an ordinary message can reach that read.

`RespawnChatPatch` skips this handler until the session has a local player.
Once the player exists, normal lookup resumes even if the character hasn't spawned.
Registered commands such as `/help` bypass this handler. Their separate display-name
lookup in `MyGuiScreenChat.OnInputFieldActivated` still requires a local player.

## Regression test

Build the client plugin in Release and run `dotnet run --project tests/respawn-chat`
on Linux. The test loads the game assemblies and applies the Harmony patch.
It checks that `!info` and ordinary text pass through command lookup with no
session and with a session missing its local player. It also checks that `/help`
stays registered. With a simulated player, the test verifies that the prefix
allows the original handler to run.

The test runs outside Steam. It does not exercise a live inventory or the respawn UI.
