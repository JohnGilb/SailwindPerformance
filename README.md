# Sailwind Performance

A [BepInEx](https://github.com/BepInEx/BepInEx) mod that makes [Sailwind](https://store.steampowered.com/app/1764530/Sailwind/) run faster without changing how it plays or looks.

Sailwind is mostly limited by the processor, so that is where the savings are:

- **Processor cores:** on processors whose cores are split into groups (most Ryzen 9, for example), keeps the game on one group.
- **Unused cameras:** skips the item outline and hull painting cameras when they have nothing to show.
- **Distant details:** skips parts of far-off islands that are smaller than a couple of pixels.
- **People:** draws each person as one mesh instead of 13 to 17, and switches the unused pieces off.
- **Lantern shadows:** everything lying still on your ship casts its shadow through a few combined meshes instead of piece by piece.
- **Ropes:** works out a rope's shape only when one of its ends has moved, and less often for ropes out of sight.
- **Items, shops and crates:** lets things that are lying still, on land or aboard, stop checking every frame whether they have moved.
- **Far islands:** moves an island on the horizon only when the difference would show, not with every bob of the ship.
- **Sunken land:** islands beyond the horizon are lowered into the sea; their ground is switched off while it is deep down.
- **Other mods:** the lamps, sounds and people of far islands (Cape Mercy, Tamarack) and the rope search of Breathing Lateens run every few frames.
- **Food:** dries and spoils once a second, by as much as the time that went by, instead of a tiny bit every frame.
- **Hammocks and cargo:** hammocks of Hanging Hammocks stop swinging while out of sight, and EconomyOverhaul's cargo keeps its wetness clocks every fourth frame.
- **Sea floor:** the ocean takes in only the islands near you, not every one in the world.
- **Ocean:** its work goes to the graphics card together with the rest of the picture.
- **Ship weight:** adds up the weight of what is aboard from what has moved, instead of asking everything each time.

Each change has its own setting, in the mod's config file or in game with a BepInEx configuration manager.

AI Tools were used in the development of this mod.

## Installation

Unzip `SailwindPerformance.zip` into `Sailwind/BepInEx/plugins/`.

## License

[MIT](LICENSE)
