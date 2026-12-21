DiscordBridge shows Discord notifications as Playnite notifications.
They are also listed under the bell icon in the Discord view.

## What triggers a notification

- A new direct message
- A mention in a server
- An incoming call
- A new message in the conversation you have open, if Playnite is in the background

Server channels follow their notification settings in Discord.
By default a channel only notifies for mentions.
A channel set to all messages notifies for every message, and a channel that is muted or set to nothing does not notify for ordinary messages.

You get one notification per message.
If a call comes in from a DM, the call notification replaces the one for that DM.
Messages that were already unread when Playnite started do not trigger notifications.

## Message text

If the web session is logged in to your account, a notification shows who wrote the message and what it says.
If it is not logged in, DiscordBridge can only see Discord's unread marks, so the notification tells you where the message arrived without its text.

## Clicking a notification

Clicking a notification opens that conversation in the Discord view.
For a server mention, it opens the server and the channel that has the mention.

## Sounds

Notification sounds are played by Discord, and DiscordBridge does not add any of its own.
The web session is muted while the Discord app is running, so you hear each sound only once.
DiscordBridge also turns off the web session's New Message sound.
The hidden page is never focused, so Discord would otherwise play that sound for every message.

## Settings

The Notifications section of the settings page has two options:

- New direct messages and mentions
- When Discord changed and something stopped working, which tells you when a Discord update has broken something in DiscordBridge

To silence a single channel, server or DM, right-click it and mute it or change its notification settings, the same way you would in Discord.
