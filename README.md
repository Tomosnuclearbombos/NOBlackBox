# NOBlackBox

Mission Recorder for [Nuclear Option](https://store.steampowered.com/app/2168680/Nuclear_Option/)

## About this fork

This is my fork of [KopterBuzz/NOBlackBox](https://github.com/KopterBuzz/NOBlackBox), made with
KopterBuzz's OK. It's the build my Nuclear Option servers run, and it's the optional recorder for
the live map in the [Nuclear Option Toolkit](https://github.com/Tomosnuclearbombos/nuclear-option-toolkit).
The recorder is KopterBuzz's and the contributors' work, listed at the bottom of this page, and these
are my changes on top of 0.3.8.5:

* **Pilot names.** Since game 0.34 the official build writes player callsigns as
  "A-19 (NuclearOption.Networking.PlayerName) 431". This build writes the pilot's name, and a Steam ID
  never goes in the callsign. With the toolkit's plugin installed it uses the same name the rest of
  the server shows.
* **Gun rounds.** On a dedicated server every gun round was being written without a position. Each
  round now has where it was fired from and where it ended up, and Tacview draws the line between
  them.
* **Performance.** The writer thread kept a whole CPU core busy whenever it had nothing to write, and
  every recorded object had three Unity calls a frame. The writer now sleeps until there's something
  to write, everything is ticked from one place, and gun rounds and flares no longer make a GameObject
  each.
* **Two memory leak fixes.** Finished gun rounds now leave the record of rounds already seen, and dead
  units, pilots and shockwaves are cleaned up properly, so those lists stop growing over a long
  mission.
* **Explosions.** Each explosion is recorded once, at its real blast radius. The original wrote one more
  size update after removing an explosion, which brought it back in Tacview, and my first leak fix had
  the recorder pick the same explosion up again every half second for about 10 seconds after the blast.
* **Main thread time (build 3).** This is the biggest change so far. The recorder was still searching the
  whole scene for new units every second and for explosions every half second, calling every recorded
  object twice a frame and turning every number into text on the game's main thread, which came to 54 to
  85 ms of every second on my PvE server with 16 or more players on. It now hears about new units,
  destroyed units and explosions from the game, only visits an object when its next update is due, and the
  writer thread builds the text, so it takes about 80% less of the main thread. A check build ran the old
  and new code side by side with 40 AI and they wrote the same 176,000 lines, however, dead missiles are
  no longer recorded two or three times, which my first leak fix had caused.
* **Smaller fixes (build 3).** EngineRPM is no longer written given its average started at NaN and it
  never became a number. A recording is also closed once now, as it could be closed two or three times at
  the end of a mission and make two zips of the same file.
* **Every detonation (build 4).** The recorder only picked up explosions that came with one of the game's
  shockwaves, so a missile or bomb that went off without one had no explosion in the recording. Every
  warhead that goes off is now recorded as a short explosion at the blast point, with the weapon's name, its
  blast radius and whether it was armed.
* **Targets, radar and ranges (build 4).** A pilot's selected targets are now written with one target as
  well as several, and cleared when the list empties or gets shorter, where before only lists of two or more
  were written and they were never cleared. RadarMode now changes when the radar is switched on or off.
  Ships and ground units get their engagement range from their own radar and sight ranges in the game, the
  same values as the game's map range ring, instead of a table typed in by hand that had gaps, so units
  without a radar now show their sight range.
* **Zips (build 4).** A server stopped mid-mission could leave a broken `.zip.acmi`, given the zip ran in
  the background and the game exited before it was done. The zip is now written as `.zip.acmi.part` and
  renamed once it's complete, a game that shuts down normally finishes the zip before it exits, and
  leftover `.part` files are cleared when the recorder loads.
* **Detections (build 5).** Five new properties show who sees whom. RadarDetects lists what each radar picked
  up on its last sweep, and SightDetects what each unit's eyes saw, leaving out anything its radar already
  has. PassiveTracks lists the radars a plane's warning receiver heard in the last 4 seconds, TrackedBy the
  other sides whose data link has the unit, and RadarLockedBy the radars giving a plane a red warning,
  counting a jet whose radar has it and whose weapons are aimed at it. Each is written only when it changes,
  and `RecordDetections = false` turns them all off.
* **Chat and events (build 6).** Public chat, kill lines with the killer, victim and weapon, ejections and
  base captures are written into the recording as events, so a replay viewer can show them. Team chat and
  commands are never recorded. `RecordChat = false` and `RecordEvents = false` turn them off. Missiles and
  bombs now carry Parent, the unit that launched them.
* **Steam IDs off by default (build 6).** `RecordSteamID` is now off unless you turn it on, so a Steam ID
  never goes in a recording by default.
* **Game 0.35 (build 6).** Built for Nuclear Option 0.35 (Unity 6): the new Inverno map, the C-75, the Q-4D
  and the new HLT vehicles are recorded. This build is for 0.35 and later; use build 5 on 0.34.

The plugin GUID, version and config file are the same as the official build, so it drops in over it.
The download on the [releases page](https://github.com/Tomosnuclearbombos/NOBlackBox/releases) is the
whole `NOBlackBox` folder, so it unzips straight into `BepInEx/plugins/`, over an existing install too.
Each player's Steam ID only goes in their aircraft's Registration label if `RecordSteamID = true` is set
in `BepInEx/config/xyz.KopterBuzz.NOBlackBox.cfg`. A config file from an older build keeps the value it has.

The rest of this page is the original README.

---

This is a mod project that makes it possible to record your game sessions and review/analyse them using [Tacview](https://www.tacview.net/).

For Installation and Usage Guide, please see the [installation guide](./INSTALL.md).

For general discussion & chat, please join us on the [Nuclear Option Discord](https://discord.gg/nuclear-option-909034158205059082).

### Issues
To report an Issue with the mod, please use GitHub Issues on this repository.

### Contributing
If you wish to contribute, please fork this repository, implement your change in the fork and create a pull request.

### Authors & Contributors
- 7ep3s: Programming, Tacview customisation

- TunderTunder: Tacview customisation

- RehabRocket: Programming, Tacview customisation

- TYKUHN2: Programming

- CircuitButKerbin: Tacview customisation

- dv-dt-dino: Programming

- Klawifiantix: Tacview customisation

- Special thanks to Tacview developers for continuous support and assistance with this project!
- Special thanks to Shockfront Studios for making this amazing game and letting us mod it!
