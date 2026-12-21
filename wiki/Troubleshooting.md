## The Discord view is empty

In Desktop or Auto mode, the Discord Desktop app has to be installed and logged in.
Open Discord yourself once and check that it works.

In Web mode, check that the Discord web section of the settings page says you are logged in.

Discord can also take a few seconds to start in the background after Playnite starts.

## Web mode cannot be selected

Web mode needs the login.
Click Log in in the Discord web section of the settings page first.

## Images or avatars are blank or load slowly

The Discord app does not provide every image to DiscordBridge.
Log in to Discord web with the same account.
In Auto mode, the web session then supplies the images that are missing.

## Lists or messages update late

Desktop mode reads from the Discord app's window and can fall behind it.
Web mode, or Auto mode with the web session logged in, is more reliable.
DiscordBridge also checks Discord less often while a game is running.

## Discord restarted by itself

DiscordBridge restarts the Discord app one time if it finds that Discord has stopped updating in the background.
It does not do this during a call.
Discord comes back in the same state it was in (shown, minimized or in the tray).
This is not needed when DiscordBridge started Discord itself.

## Discord's window is missing or opens off-screen

While Discord is minimized or in the tray, DiscordBridge keeps its window invisible so that it continues to update.
Clicking Discord's taskbar button or tray icon brings it back as usual.
If Playnite was force-closed and Discord stayed invisible, start Playnite again or restart Discord.

## A message turned red

Discord refused the message, or DiscordBridge could not confirm that it was sent.
Your text is kept, so you can send it again.

If Discord is showing a different conversation than the one you typed in, DiscordBridge does not send the message.
In that case there is no red message, and your text stays in the message box.

## Notifications have no message text

The text comes from the web session.
Log in to Discord web with the same account as the Discord app.
See [Notifications](https://github.com/justin-delano/DiscordBridge/wiki/Notifications).

## Discord's sounds play twice, or not at all

Outside of Web mode, the web session is muted while the Discord app is running.
In Web mode with the Discord app also running, both can play sounds.
Close the Discord app or switch to Auto mode.

## The web session is stuck

Discord sometimes shows a dialog on its website, such as a terms update, an offer or a captcha.
The dialog covers the hidden page and blocks DiscordBridge.
DiscordBridge shows a Playnite notification and a warning in its sidebar view when it finds one.
Click the notification, or Open Discord in the warning, to open the web session in a window.
Close the dialog there, and then close the window.
The warning goes away once the dialog is gone.

## A voice call in the Discord app ends by itself

In Auto mode with the same account in the Discord app and in the web session, the web session follows the conversation that the app shows.
If the app shows a voice channel, the web session can join that channel.
Discord then ends the call in the app, because an account can be in voice on only one client at a time.
DiscordBridge prevents this for the voice channel you are in and for channels it already lists as voice channels.
It can still happen with a voice channel that DiscordBridge has not listed yet.
If it happens, switch to Desktop mode while you are in voice, and join the channel again.

## Something stopped working after a Discord update

Discord changes its layout from time to time, which can break parts of DiscordBridge.
DiscordBridge notifies you when its health check detects this.
Check whether a newer version of DiscordBridge is available.

## Reporting a problem

1. Click Save diagnostics in the Support section of the settings page.
2. Attach the zip to an [issue](https://github.com/justin-delano/DiscordBridge/issues), or post it in the DiscordBridge post under #extensions-forum in the [Playnite Discord](https://discord.gg/hSFvmN6).
3. Include which mode you use and what you did right before the problem.

The zip does not include message text, names or links (see [History and Privacy](https://github.com/justin-delano/DiscordBridge/wiki/History-And-Privacy)).
