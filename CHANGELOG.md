# Changelog

Each `## version` section becomes the notes of that release, and is what the
launcher shows in its "What's new" panel.

## 1.13.1

- The Bug Report add-on (the bug button by the minimap, or `/bug`) has two new categories, **SkyPlates add-on** and **SkyQuest add-on**, for problems with those add-ons. Every report now also says which of them you have on, and their versions.

## 1.13.0

- New **Add-ons** window (next to Settings, and in the ··· menu): tick an add-on to install it in your game folder, untick it to remove it. It starts with SkyPlates, the realm's nameplates. When an add-on you have gets a new version the launcher tells you, and **Update** brings it in; your add-on settings are kept.
- The server's add-ons and patches are now required: **Play without installing** is gone from the ··· menu, so Play installs them before the game starts.
- The realm's bug catcher add-ons and Solo Queue are listed there as required, and are switched back on when the game starts if they were turned off in the game's add-on list.

## 1.12.0

- Nameplate add-ons can now keep stacked nameplates clickable in combat: an add-on can now move the spot where a nameplate is clicked, also while you fight. With the SkyPlates add-on this gives neatly stacked plates that you can click where you see them. Nothing changes if you don't use a nameplate add-on.
- Nameplate add-ons can now tell how far away each nameplate's mob is, how far above or below you it is, and which mob it belongs to. With SkyPlates 1.8 this gives plates that fade out with distance, plates hidden for mobs on another floor, and your debuffs on every plate without targeting the mob first, all set from the add-on's options (`/skyplates`). Nothing changes if you don't use a nameplate add-on.
- Nameplate add-ons can now set how far away a mob still gets a nameplate, from 10 to 60 yards (the game's own is 41), while you play. SkyPlates 1.9 has a "Nameplate range" slider for it in its options (`/skyplates`).
- Choosing the 32-bit game in Settings now really starts the 32-bit game; on 64-bit Windows it used to hand over to the 64-bit one, which then ran without the launcher's patches.

## 1.9.0

- While the game runs, **Play** says **Running**; when you close the game it says **Stopped** for a moment, and the status line says how long you played. A game that's already running when the launcher opens is picked up too.
- A bug report's screenshot is sent while you play again: the launcher also looks every minute, in case it missed the picture being taken.
- Closed the launcher while playing? When you open it again it picks the game up, and sends its bug report screenshots (and, once the game is closed, crash logs and add-on errors) when you come back to its window.
- New **Clear screenshots** next to **Open AddOns folder** (and in the ··· menu): moves the game's screenshots to the Recycle Bin, after asking. Screenshots still waiting to go with a bug report are kept.
- What the bug report uploads did is written to `feedback.log` next to the launcher's settings, to help find problems.

## 1.8.0

- When you send a bug report with the in-game bug button, the launcher sends its screenshot to the realm's developers. Your other screenshots never leave your PC.
- After the game closes, new crash logs and the add-on errors the game hit are sent too, so crashes and broken add-ons get fixed without you having to report them. Crash dumps (.dmp) only if you tick **Include crash dumps** in Settings.
- Settings has a new box to turn all of this off.

## 1.7.0

- New add-on: **Bug Report**. A bug button on the edge of the minimap (drag it to move it; **/bug** opens it too) opens a Report Bug window: pick a category, say what went wrong and click Submit. Where you are, your target and your quests are filled in for you, a screenshot is taken, and you get a report number such as BUG-12. Click **Install add-ons & patches** to get it.
- New add-on: **Error Catcher** keeps a list of the Lua errors your UI hits, for the realm's developers.

## 1.6.1

- Solo Queue add-on: a new **Duo** checkbox, right of Find Group. Two players go in as a pair: the leader of a group of 2 ticks it, or two players tick it on their own and are matched with each other (and nobody else). Click **Install add-ons & patches** to get it.

## 1.6.0

- The **What's new** panel now shows the realm's latest changes, with a link to all of them. What a launcher update brings still shows while the update is waiting.
- Updates come from the launcher's renamed GitHub repository (MoP-5.4.8-Launcher).
- The launcher now checks that the server's add-ons are in your game folder. When one is missing or out of date, **Play** turns into **Install add-ons & patches**; one click installs them. The first one is **Solo Queue**: a **Solo** checkbox next to **Find Group** in the Dungeon Finder. Tick it and click Find Group to go into the dungeon you picked by yourself, right away. It only shows on realms that have solo queue turned on.
- New in the ··· menu: **Remove server add-ons and patches** deletes everything the launcher installed in the game folder (your own add-ons are left alone), and **Play without installing** starts the game without them for that session.

## 1.5.4

- Character creation on ultrawide screens: the customization portraits (faces, hair and so on) are no longer zoomed in so far that the hair clips through the face. Needs "Use the full width of ultrawide screens in the menus" ticked.

## 1.5.3

- The launcher's menu fixes (the character creation screen's black side bars and panel borders) are now applied only when "Use the full width of ultrawide screens in the menus" is ticked. With it off, the game's menus are left exactly as they ship.

## 1.5.2

- Character creation: the class panel's border is now centred on the class icons, and the customization column's border on its portraits (its number badge now overlaps the selected portrait a little).

## 1.5.1

- Character creation: the class panel and the customization column now have a border on their right side. Both run off the right edge of the screen in the original layout, so their right border never showed; the panels themselves are not moved. The customization column's new border sits over the last few pixels of its portraits.

## 1.5.0

- New setting (experimental): "Use the full width of ultrawide screens in the menus". The login, character list and character creation screens then fill a screen wider than 16:9 instead of keeping black bars at the sides. Off by default.
- The character creation fix for ultrawide screens from 1.4.1 now also applies to the 64-bit client (Wow-64.exe), which 1.4.2 skipped.

## 1.4.2

- Fixed a crash (ERROR #134, "Invalid function pointer") when opening the character creation screen, caused by the ultrawide fix in 1.4.1.

## 1.4.1

- Fixed the character creation screen on ultrawide (wider than 16:9) screens: the class panel and the customization column no longer spill a dark strip into the black bar on the right.

## 1.4.0

- Several accounts: every account you save in Settings, or log in with from the game, is remembered. Once there is more than one, the account under Play becomes a drop-down for choosing who to play as.
- Realms work the same way: once the game has been on more than one realm, the realm under Play becomes a drop-down, and the game goes to the one you choose.
- Settings has a "Forget this account" link to remove an account and its password.

## 1.3.0

- Auto-login: enter your account name and password in Settings and tick "Log in automatically". Play then logs you in once the game's login screen is up. The password is saved encrypted for your Windows account on this PC.
- Shows "Last played: ACCOUNT - REALM" under the Play button.
- An account name set in Settings is filled in on the game's login screen, with or without auto-login.

## 1.2.2

- The login music now starts at 10% volume instead of 50%. If you already moved the slider, your setting is kept.

## 1.2.1

- The ♪ button now opens a volume slider for the login music, with the on/off switch under it. The default is 50%.

## 1.2.0

- Plays the Mists of Pandaria login screen music, read from your own game files. The ♪ button turns it on and off.

## 1.1.0

- Blossom petals now drift off the tree and blow across the window in the wind.

## 1.0.0

First release.

- Starts your own Mists of Pandaria 5.4.8 client and patches it in memory to connect to the server. No game files are changed.
- Works with the 32-bit and 64-bit client.
- Updates itself from GitHub: when a new version is out, Play turns into Update.
