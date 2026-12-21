<p align="center">
  <picture>
    <source
      media="(prefers-color-scheme: dark)"
      srcset="BrandingPackage/01-logo/01-horizontal/01-transparent/1024px/db-logo-horizontal-master-white-text.png"
    >
    <source
      media="(prefers-color-scheme: light)"
      srcset="BrandingPackage/01-logo/01-horizontal/01-transparent/1024px/db-logo-horizontal-master-navy-text.png"
    >
    <img
      src="BrandingPackage/01-logo/01-horizontal/01-transparent/1024px/db-logo-horizontal-master-white-text.png"
      alt="DiscordBridge"
      width="520"
    >
  </picture>
</p>

<div align="center">

[![Release](https://img.shields.io/github/v/release/justin-delano/DiscordBridge?style=for-the-badge&logo=github&color=5763EB)](https://github.com/justin-delano/DiscordBridge/releases/latest)
[![License: MIT](https://img.shields.io/badge/License-MIT-A6B1BF?style=for-the-badge)](LICENSE)
[![Playnite SDK](https://img.shields.io/badge/Playnite%20SDK-6.14.0-FC962F?style=for-the-badge)](https://playnite.link/)
[![Discord](https://img.shields.io/badge/Discord-Join-5763EB?style=for-the-badge&logo=discord&logoColor=white)](https://discord.gg/hSFvmN6)
[![Ko-fi](https://img.shields.io/badge/Ko--fi-Support-FF5E5B?style=for-the-badge&logo=kofi&logoColor=white)](https://ko-fi.com/justindelano)

[![Downloads](https://img.shields.io/github/downloads/justin-delano/DiscordBridge/total?style=for-the-badge&label=Total%20Downloads&color=FC962F)](https://github.com/justin-delano/DiscordBridge/releases)
[![Latest Release Downloads](https://img.shields.io/github/downloads/justin-delano/DiscordBridge/latest/total?style=for-the-badge&label=Latest%20Release%20Downloads&color=5763EB&cacheSeconds=3600)](https://github.com/justin-delano/DiscordBridge/releases/latest)

</div>

### DiscordBridge is a Playnite extension that lets you use Discord from inside Playnite. You can read and send messages, join voice channels and take calls in Desktop or Fullscreen mode, and Discord stays in the background while you play.

![DiscordBridge in Playnite](BrandingPackage/03-branding-kit/02-promo-materials/discordbridge-promotional-screenshot.png)

DiscordBridge features include:

* [Servers, channels, DMs, group DMs and friends](https://github.com/justin-delano/DiscordBridge/wiki/Features)
* [Forums, threads and pins](https://github.com/justin-delano/DiscordBridge/wiki/Features#lists)
* [Sending, replying, editing, reactions, polls and file uploads](https://github.com/justin-delano/DiscordBridge/wiki/Features#actions)
* [Voice channels and calls](https://github.com/justin-delano/DiscordBridge/wiki/Voice-And-Calls), with camera, screen share and the soundboard
* [Videos, audio, voice messages and YouTube links](https://github.com/justin-delano/DiscordBridge/wiki/Features#media) played in the chat
* [GIF, emoji and sticker pickers](https://github.com/justin-delano/DiscordBridge/wiki/Features#media)
* [Playnite notifications](https://github.com/justin-delano/DiscordBridge/wiki/Notifications) for DMs, mentions and calls
* [Message history](https://github.com/justin-delano/DiscordBridge/wiki/History-And-Privacy) stored on your PC, with search
* [Theme support](https://github.com/justin-delano/DiscordBridge/wiki/Theme-Integration) for Desktop and Fullscreen themes

## Installation

Download the latest `.pext` from the [Releases page](https://github.com/justin-delano/DiscordBridge/releases/latest) and drag it onto the Playnite window to install it.

DiscordBridge needs Playnite 10.
It works with the Discord Desktop app, with a login to Discord's website, or with both.
The [Installation](https://github.com/justin-delano/DiscordBridge/wiki/Installation) page on the wiki has the full requirements.

## First time setup

After installing, a Discord button appears in Playnite's sidebar.
If you have the Discord Desktop app installed and logged in, clicking the button shows your servers and DMs right away.
You do not have to log in to anything for this.

Logging in to Discord web is optional, but recommended.
It makes sending messages faster, loads images the desktop app does not provide, and puts the message text in notifications.
To log in, open the extension's settings (Add-ons > Extensions settings > Generic > DiscordBridge) and click Log in under Discord web.
A window opens with Discord's login page and closes once you are logged in.

The settings page also has three modes to choose from:

| Mode | Description |
|---|---|
| Auto (default) | Uses the Discord app for voice and for reading, and Discord web for sending and images once you are logged in to the same account. |
| Web | Uses Discord web for everything. This needs the login, and it works with the Discord app closed. |
| Desktop | Uses the Discord app for everything. This needs no login, but some images load slowly and updates can arrive late. |

See the [First Setup](https://github.com/justin-delano/DiscordBridge/wiki/First-Setup) and [Modes](https://github.com/justin-delano/DiscordBridge/wiki/Modes) pages on the wiki for more detail.

## How it works

DiscordBridge works through the normal Discord clients.
It does not use Discord's API, a bot or your account token.

With the Discord Desktop app, it reads the app's window through the Windows accessibility interface, which is the same one screen readers use, and clicks buttons in it in the background.
The app can stay minimized or in the tray.

With Discord web, it loads Discord's website in a hidden browser (WebView2) that you log in to, and it reads and controls that page.

Discord's terms of service do not allow automating user accounts.
DiscordBridge only does something in Discord when you click something in Playnite, and it does not modify Discord, but there is still some risk in using it.
The [How It Works](https://github.com/justin-delano/DiscordBridge/wiki/How-It-Works) page on the wiki explains this in more detail.

## Themes

Themes can place any part of Discord (a list, a button, the message box) as a named element and bind to the extension's data.
For example:

```xml
<Grid Visibility="{PluginStatus Plugin=DiscordBridge, Status=Installed}">
    <ContentControl x:Name="DiscordBridge_Dms"/>
    <ContentControl x:Name="DiscordBridge_Messages"/>
    <ContentControl x:Name="DiscordBridge_ComposeBox"/>
    <ContentControl x:Name="DiscordBridge_Mute"/>
    <TextBlock Text="{PluginSettings Plugin=DiscordBridge, Path=UnreadDms}"/>
</Grid>
```

[`THEME-GUIDE.md`](THEME-GUIDE.md) explains how to build a theme with it, [`ELEMENTS.md`](ELEMENTS.md) lists every element, binding and resource key, and [`ThemeSample.xaml`](DiscordBridge/ThemeSample.xaml) is a complete example layout.

## Help

If something is not working, check the [Troubleshooting](https://github.com/justin-delano/DiscordBridge/wiki/Troubleshooting) page first.

To report a bug, click Save diagnostics on the settings page and attach the zip to an [issue](https://github.com/justin-delano/DiscordBridge/issues).
The zip does not include message text, names or links.

You can also ask in the [Playnite Discord](https://discord.gg/hSFvmN6), in the DiscordBridge post under #extensions-forum.

## Building

```powershell
dotnet build DiscordBridge.sln -c Release
.\build\build.ps1          # Release build + Playnite's Toolbox → dist\*.pext
dotnet test DiscordBridge.sln
```

The [Building](https://github.com/justin-delano/DiscordBridge/wiki/Building) and [Internals](https://github.com/justin-delano/DiscordBridge/wiki/Internals) pages on the wiki cover the project layout, the dev dashboard and the regression run.
The wiki's pages are kept in the [`wiki/`](wiki) folder of this repository.

## Credits

The DiscordBridge logo, icon and brand package were made by Ammz.
The full package is in the [`BrandingPackage/`](BrandingPackage) folder, with the logos and icons as SVG and PNG, the brand guidelines and the promo materials.
The brand colors are Discord Blurple `#5763EB`, Playnite Orange `#FC962F` and Deep Navy `#090D48`, and the typeface is Familjen Grotesk.

If you enjoy DiscordBridge, you can support its development on [Ko-fi](https://ko-fi.com/justindelano).

DiscordBridge is released under the [MIT license](LICENSE).

<p align="center">
  <img
    src="BrandingPackage/03-branding-kit/02-promo-materials/logo-animation/discordbridge-digital-handshake-animation-navy.gif"
    alt="DiscordBridge logo animation"
    width="200"
  >
</p>
