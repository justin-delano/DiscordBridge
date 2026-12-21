## History

DiscordBridge stores what it has shown you in a local SQLite database (`discord_cache.db`) in the extension's data folder.
This is what lets conversations open quickly, and it is also what you search and read while offline.

- The history only contains conversations you opened.
  DiscordBridge does not download anything in the background to fill it.
- Up to 5,000 of the newest messages are kept per conversation.
- The history is not uploaded or sent anywhere.
- Clear history on the settings page deletes it.
  This does not change anything in Discord.

Avatars and attachments are not copied into the history.
DiscordBridge shows them from the cache that the Discord clients already keep on disk, and loads anything else from Discord's servers.

## Your login

DiscordBridge does not read your password or your token.
The Discord app keeps its own login.
The login for the web session is kept in a browser profile in the extension's data folder, and Log out on the settings page clears it.

## The log

DiscordBridge writes a log file, `discordbridge.log`, in its data folder.
It records each command, which client handled it and the result.
The log does not contain message text.
Messages, searches and status text are recorded as a length and a hash, and attachment names and the contents of links are left out.

## Diagnostics

Save diagnostics creates `diagnostics-<time>.zip` next to the log.
The zip contains:

- The log
- `report.txt`, which lists the mode, versions, capabilities, health check results and memory use
- A copy of the web session's page with text and names anonymized
- The layout of the Discord app's window, with names and values replaced by their lengths

Message text, names and links are not included.
The zip is only saved to your PC, and you decide whether to attach it to a report.

## Network use

DiscordBridge has no server of its own and does not send telemetry.
The Discord clients connect to Discord as usual.
DiscordBridge itself connects to the following:

- Discord's CDN, for images
- jsDelivr, for emoji images (Twemoji)
- YouTube, when you play a YouTube link
- A GIF search site, when you search in the GIF picker
