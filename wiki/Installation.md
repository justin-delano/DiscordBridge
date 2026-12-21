## Requirements

DiscordBridge needs Playnite 10 on Windows.
It also needs at least one of the following:

- The Discord Desktop app, installed and logged in.
  This is enough to use DiscordBridge without logging in anywhere else.
- The Microsoft Edge WebView2 runtime, which is used for the login to Discord web.
  Windows 11 includes it.
  On Windows 10 you may have to install it from Microsoft.

If you have both, DiscordBridge can use both (see [Modes](https://github.com/justin-delano/DiscordBridge/wiki/Modes)).

## Installing

1. Download the latest `.pext` from the [Releases page](https://github.com/justin-delano/DiscordBridge/releases/latest).
2. Drag it onto the Playnite window and confirm the install.
3. Restart Playnite.

A Discord button is then added to Playnite's sidebar.
The next step is [First Setup](https://github.com/justin-delano/DiscordBridge/wiki/First-Setup).

## Updating and removing

To update, install a newer `.pext` the same way.
Your settings, login and history are kept.

To remove DiscordBridge, uninstall it from Playnite's Add-ons window.
The extension's data folder holds the log, the web login and the message history.
You can open it from the settings page (Support, then Open data folder) and delete it if you want to remove everything.

## Installing from a build

Copy `DiscordBridge\bin\Release\net462\*` to `%AppData%\Playnite\Extensions\DiscordBridge` and restart Playnite.
See [Building](https://github.com/justin-delano/DiscordBridge/wiki/Building) for how to build it.
