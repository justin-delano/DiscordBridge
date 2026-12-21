DiscordBridge can reach Discord through the Discord Desktop app on your PC, and through Discord's website, which it loads in a hidden browser that you log in to.
The mode setting decides which of the two it uses.

| Mode | Uses | Login |
|---|---|---|
| Auto (default) | The Discord app for voice and reading, and Discord web for sending and images once you are logged in | Optional |
| Web | Discord web only | Required |
| Desktop | The Discord app only | Not needed |

## Auto

In Auto mode, DiscordBridge reads from the Discord app and uses it for voice whenever the app is running.
If you are logged in to Discord web with the same account, the web session follows whatever conversation is open in the app.
Messages, reactions and edits are sent through it, and it supplies avatars and images that the app does not provide.
The web session is muted while the Discord app is running, so you hear Discord's sounds only once.

If the web session is logged in to a different account, Auto mode does not use it.
If the Discord app is not installed, Auto mode uses the web session for everything.

## Web

Web mode uses the web session for everything, including voice.
It is the more reliable of the three modes, and it works while the Discord app is closed.
You can only select it after logging in.

## Desktop

Desktop mode uses the Discord app for everything and does not start a web session.
You do not need to log in.
The drawbacks are that some images load slowly or stay blank, updates can arrive late, and notifications show where a message arrived without its text.

## What the web session adds

Everything on the [Features](https://github.com/justin-delano/DiscordBridge/wiki/Features) page works with the Discord app alone unless the page says otherwise.
Being logged in to Discord web adds:

- Message text in notifications
- Images and avatars the Discord app does not provide
- Screen share with game and system sound, as a toggle in the share picker
- Use of DiscordBridge while the Discord app is closed

## Memory

The web session is a browser page and uses several hundred MB of memory.
DiscordBridge lets Windows reclaim most of that memory while a game is running, or after Playnite has been in the background for 30 seconds, as long as you are not in a voice call through the web session.
The page still receives messages during that time.
Desktop mode does not start a web session.
