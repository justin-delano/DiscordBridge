DiscordBridge does not connect to Discord's servers itself.
It controls the normal Discord clients on your PC and shows what they show in Playnite.
There are two clients it can use.

## The Discord app

Windows has an accessibility interface called UI Automation, which lets software such as screen readers read what an app is showing and press its buttons.
DiscordBridge uses this interface with the Discord Desktop app.

Reading the app this way does not need a login, because the app is already logged in to your account.

To press something, DiscordBridge posts mouse and keyboard messages directly to Discord's window.
Discord does not come to the front when this happens, and your real keyboard and mouse are not used, so a running game is not interrupted.

Discord can stay minimized or in the tray.
Discord is built on Chromium, and Chromium stops updating a window that is hidden or covered.
To work around this, DiscordBridge keeps Discord's window invisible while it is minimized, and starts Discord with a Chromium option that keeps covered windows updating.
Discord's files and code are not changed.

## Discord web

The second client is Discord's website, loaded in a WebView2 browser that is kept off-screen.
You log in to it yourself, one time.
DiscordBridge reads the page, and clicks and types in it using the browser's developer tools.
The page is the regular Discord web app and is not modified.

Compared to the Discord app, the web session is faster at sending and editing, provides every image, and supplies notifications with their message text.

## Both clients

- DiscordBridge finds things in Discord by their ids and layout, so it works with Discord set to any language.
- Lists load more rows as you scroll, the same way they do in Discord.
- What you have seen is stored on your PC so it can be shown quickly next time (see [History and Privacy](https://github.com/justin-delano/DiscordBridge/wiki/History-And-Privacy)).
- When Discord changes its layout, parts of DiscordBridge can stop working until the extension is updated.
  A health check detects this and notifies you.

## Discord's rules

Discord's terms of service do not allow automating user accounts, and DiscordBridge does automate the Discord clients on your behalf.
This means there is some risk in using it.
DiscordBridge is built to keep that risk low:

- It uses the official Discord app and website, unmodified.
- It does not use your token, Discord's API, a bot or a developer application.
- It only does something in Discord when you click something in Playnite, and it waits at least 0.7 seconds between actions.
- It does not collect servers, members or messages in bulk, and it does not send messages by itself.

Other tools work in a similar way.
Ferdium and Rambox show Discord's website inside their own window, and screen readers read and press buttons in the Discord app.
There are no known reports of bans for using these.

## More detail

The [Internals](https://github.com/justin-delano/DiscordBridge/wiki/Internals) page describes the window handling, lists, cache and limits in more detail.
