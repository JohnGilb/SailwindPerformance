# Sailwind Performance

A [BepInEx](https://github.com/BepInEx/BepInEx) mod that makes [Sailwind](https://store.steampowered.com/app/1764530/Sailwind/) run faster without changing how it plays or looks.

Sailwind is mostly limited by the processor, so that is where the savings are:

- **Processor cores:** on processors whose cores are split into groups (most Ryzen 9, for example), keeps the game on one group.
- **Unused cameras:** skips the item outline and hull painting cameras when they have nothing to show.
- **Distant details:** skips parts of far-off islands that are smaller than a couple of pixels.
- **People:** draws each person as one mesh instead of 13 to 17.
- **Ropes:** works out a rope's shape only when one of its ends has moved.
- **Items, shops and crates:** lets things that are lying still stop checking every frame whether they have moved.

Each change has its own setting, in the mod's config file or in game with a BepInEx configuration manager.

## Installation

Put `SailwindPerformance.dll` in `Sailwind/BepInEx/plugins/SailwindPerformance/`.

## License

AI Tools were used in the development of this mod.

[MIT](LICENSE)
