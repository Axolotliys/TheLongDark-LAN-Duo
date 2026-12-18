# LAN Duo for The Long Dark

English · [Русский](README.ru.md)

Survive together on Great Bear Island. Share gear, coordinate over proximity voice chat, and pass time together while your partner reads, sleeps, or works.

**Version 1.7.0 · Windows x64 · The Long Dark 2.61 (191146) · 2 players**

[Download LAN Duo 1.7.0](../../releases/download/v1.7.0/LAN-Duo-1.7.0-Windows.zip)

## Installation and multiplayer

1. Close the game on both PCs. Download and extract the release ZIP.
2. Run `Install.cmd` for a first installation or `Fix.cmd` to update LAN Duo. Select the folder that contains `tld.exe`. The first installation downloads the required dependencies.
3. Connect both PCs to the same LAN, Radmin VPN, or Tailscale network. Play on a private network with a trusted partner.
4. The host selects **Survival → Multiplayer → Host**, creates a separate co-op world, and copies the address from the pause menu.
5. The guest selects **Connect** and enters the host's IPv4 address and port, such as `192.168.0.6:27850`. With Radmin VPN, use the host's Radmin address. The default port is UDP 27850.

To continue a session, the host loads the same co-op world. Back up your saves before your first session and use a separate slot for co-op.

## Controls

| Key | Action |
| --- | --- |
| Left Alt | Talk. Change the key or enable toggle mode under Home |
| Home | Configure voice, volume, stereo, and quick pickup |
| Insert / End | Hide the partner panel / mute your partner |
| Middle mouse button | Place a marker. Double-click to request help |
| F6 | Offer a trade or confirm the selected items |
| F7 | Cancel a pending request |
| F8 | Refresh the guest's current area from the host |
| F9 | Agree to pass time while your partner works |

## Co-op features

- **Shared work time.** Start a request for crafting, repairs, chopping wood, or harvesting. Your partner closes their menus and presses F9 in a safe spot. Repeat the action in the same panel within 12 seconds. Time passes for both players and the worker receives the result.
- **Sleep and skill books.** Sleep, wait, or read together. If either player sleeps, the shorter duration applies. For reading alongside waiting, choose the same number of hours.
- **World sync.** LAN Duo checks items and containers, refreshes fire and cooking timers, and sends animal state updates more frequently during attacks. If something looks different on each PC, stand in the same area, close your menus, look away from items, and press F8 once.
- **Voice and reconnect.** Voice fades with distance and reaches up to 40 meters in the same area. A guest can attempt to reconnect up to three times after a network interruption. Press Esc to cancel the countdown.

## Known limitations

Version 1.7.0 passed 338 automated checks using two network sessions on one PC. Full gameplay on two separate PCs still needs testing. A lost trade acknowledgement can leave duplicate items. Compare both inventories before repeating a trade. F8 refreshes the area and leaves personal inventory alone.

If the multiplayer button is missing, put `Check-Duo.cmd` beside `tld.exe` and run it after the main menu loads. When reporting an issue, include your game and mod versions, whether you were the host or guest, your location, and steps to reproduce. Remove personal information and network addresses from shared logs.

## Dependencies and credits

LAN Duo is an unofficial add-on for 13bit Multiplayer 1.1.2 by 13bitdev and uses MelonLoader 0.7.3. The installer downloads those dependencies from their upstream releases and verifies their SHA-256 hashes. This repository contains the LAN Duo source and setup scripts.

[13bit Multiplayer](https://github.com/13bitdev/13bit-Multiplayer/releases/tag/v1.1.2) · [MelonLoader](https://github.com/LavaGang/MelonLoader/releases/tag/v0.7.3)
