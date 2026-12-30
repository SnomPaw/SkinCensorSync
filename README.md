> **Disclaimer:** Skin Censor Sync was coded exclusively by Claude Opus 5.6, an AI model from Anthropic.

<div align="center">
  <img src="SkinCensorSync/images/icon.png" alt="Skin Censor Sync" width="128" />

  <h1>Skin Censor Sync</h1>

  <p><strong>Censors your skin, for you and everyone who is synced with you.</strong></p>
  <p>By Snom &amp; Chocomisu</p>
</div>

A Dalamud plugin for Final Fantasy XIV.

- **Blocks, blur, a color or latex** over your skin, whatever you wear.
- **All of your body or only some parts**: chest, butt, crotch, feet, and your face.
- **Only you need it.** Who is synced with you sees it without the plugin.
- **It stays on** through new clothes until you take it off, and tells you when something is not covered.

Type `/scs`, choose a look, and press the cover button.

> **Before you go live:** look at yourself from all sides, and turn on "No bare moment" behind the cog in the title. Without it, new clothes can show skin for a moment.

<details>
<summary>All commands</summary>

| Command | What it does |
|---|---|
| `/scs` or `/censor` | Opens and closes the window |
| `/scs on` or `/censor on` | Covers your skin, with the look you chose last |
| `/scs off` or `/censor off` | Takes it off |
| `/scs log` or `/censor log` | Copies a report for when something looks wrong, without names of people, mods or folders |

</details>

<details>
<summary>Good to know</summary>

- Right after the game starts you can be bare until the layer is on. In group pose nothing new is covered by itself, so change clothes before.
- It was tried on modded bodies and with PlayerSync. The game's own faces, Lalafell and Lightless were not tried yet, so look twice there.
- **Distance** is how far the layer is in front of your skin. Raise it when skin or piercings come through, and lower it when it covers straps.
- With "No bare moment", others who use the same Penumbra collection as you can get plain skin on your screen. A collection of your own helps.
- The covered skin counts twice for the triangles others see for you, so a low limit in their sync plugin could pause you.
- None of your mods are changed. The files are in a hidden folder in your Penumbra mod folder and have models of your mods in them, so do not pass them on.

</details>

## Installing

You need [Penumbra](https://github.com/xivdev/Penumbra).

1. Open `/xlsettings` in the game and go to the "Experimental" tab.
2. Paste this link into an empty line under "Custom Plugin Repositories", click the plus, and save:

   ```
   https://github.com/SnomPaw/SkinCensorSync/releases/latest/download/repo.json
   ```
3. Look for Skin Censor Sync in `/xlplugins` and install it. Updates show up there too.

## License

[MIT](LICENSE) for the code. The glass shader (`SkinCensorSync/Data/characterglass.shpk`) is by Chocomisu and in here with permission, so ask Chocomisu before you use it somewhere else.
