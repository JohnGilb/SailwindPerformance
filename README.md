# Sailwind Performance

A [BepInEx](https://github.com/BepInEx/BepInEx) mod that makes [Sailwind](https://store.steampowered.com/app/1764530/Sailwind/) run faster without changing how it plays or looks.

Sailwind is mostly limited by the processor, so that is where the savings are:

- **Processor cores:** on processors whose cores are split into groups (most Ryzen 9, for example), keeps the game on one group.
- **Worker threads:** when it keeps the game on one group of cores, only as many of Unity's worker threads work as there are cores to spare.
- **Unused cameras:** skips the item outline and hull painting cameras when they have nothing to show.
- **Distant details:** skips parts of far-off islands that are smaller than a couple of pixels.
- **Hidden things:** what is wholly behind a house, a hill or a deck is not got ready for drawing, unless its shadow can be seen. The game itself skips only what is outside your view. It helps most in busy harbours.
- **People:** draws each person as one mesh instead of 13 to 17, and switches the unused pieces off.
- **Crews of your other ships:** shown as they stood within the last second once they are too small to see them breathe, instead of being bent into their pose every frame.
- **Lantern shadows:** everything lying still on your ship casts its shadow through a few combined meshes instead of piece by piece, crates and barrels with a simple box or barrel shape. Optionally, ropes cast none at night (off by default).
- **Many lanterns:** optionally (*Simpler Lights*, off by default), only the 4 lanterns nearest to you cast shadows, and each thing is lit fully by only the 4 strongest lamps on it. Nights look a little duller, and some light shines through walls and decks.
- **Moonlight:** optionally (*No shadows by moonlight*, off by default), the moon casts no shadows, so the ship and all aboard are drawn once less on a moonlit night. The moon then shines below deck too.
- **Small parts of things aboard:** optionally (*Skip item details aboard under pixels*, off by default), knobs, clock gears and the like on your own ship are skipped while they are small on screen. 4 pixels hardly shows; at 10, small marks on things near you go missing.
- **Far lanterns:** optionally, the light of lanterns on ships over 80 m away is worked out in a simpler way (off by default, since it shows: it reaches sails and quays through the decks).
- **Ropes:** works out a rope's shape only when one of its ends has moved, and less often for ropes out of sight.
- **Still ropes:** a rope that keeps its shape is drawn as a plain thing of that shape, and those close together aboard your ship in one go, until one of them is bent again.
- **Things of many parts:** the parts of a clock, compass or dish aboard your ship that lie still and have the same paint are drawn in one go, until one of them moves.
- **Items, shops and crates:** lets things that are lying still, on land or aboard, and the goods of shops shut for the night, stop checking every frame whether they have moved. At sea, those out of reach cannot be touched until you come near.
- **Winches, doors, bollards, ladders:** stop asking every frame whether somebody looks at them, until somebody does.
- **Far islands:** moves an island on the horizon only when the difference would show, not with every bob of the ship.
- **Sunken land:** islands beyond the horizon are lowered into the sea; their ground, rocks and houses are switched off while they are deep down.
- **Far places:** harbours, birds, flames, smoke and sounds kilometres away work a few times a second, or wait until you can see or hear them.
- **Launching:** many mods pack their models and pictures tightly, and the game unpacks them at every launch. Unpacked copies are kept in `BepInEx/cache/SailwindPerformance` (up to a gigabyte with many mods), made in the menu after the first launch and used from the next one on. The folder can be deleted at any time. While the mods start, Windows is kept from looking for files that are never there, and each mod's settings file is written once instead of once per setting.
- **Loading a save:** the islands of Tamarack Island, Cape Mercy and Terra Incognita are built a little at a time in the first minute or so after you have control, instead of all at once before it. Islands near you or your ships are still built first. Expect some short stutters until they are done. Cape Mercy's sounds are loaded once you are within 20 km of it, or asleep.
- **Background loading:** the top right corner of the screen says what is still loading, and when it is done.
- **Other mods:** the lamps, sounds and people of Cape Mercy while it is far away, the rope search of Breathing Lateens and a few other small jobs run less often.
- **Windows of other mods:** mods that draw on the screen are called once a frame instead of twice, where their code shows that they have no use for the first call.
- **Jobs of other mods in every frame:** done less often where it makes no difference: outlines of Firewood Bundle, still and hidden ropes of Performance Tweaks, planets of Realistic Skies, radios of Sailwind Radio that are off, stuck lids of Tobacco Pot and Cigars, and the item check of Custom Item Spawner.
- **Food:** dries and spoils once a second, by as much as the time that went by, instead of a tiny bit every frame.
- **Hammocks and cargo:** hammocks of Hanging Hammocks stop swinging while out of sight, and EconomyOverhaul's cargo keeps its wetness clocks every eighth frame.
- **Sea floor:** the ocean takes in only the islands near you, not every one in the world.
- **Ocean:** its work goes to the graphics card together with the rest of the picture, and what all its patches share is worked out once.
- **Sky:** its colours are mixed in the materials there are, instead of making and destroying new ones each frame.
- **Ships:** kept apart from the rest of the world, so Unity does not go through every island when one of them moves.
- **Far islands and laid-up ships:** also kept apart until you come nearer, so Unity does not go through all of them whenever a storm or an anchor moves.
- **Sails:** how much they take the wind from each other is worked out two or three times a second instead of ten.
- **Camera:** looked up once a frame for the game and all its mods.
- **Memory:** cleaned up less often and preferably while you sleep, and autosaves stop the game for about half as long.
- **Ship weight:** adds up the weight of what is aboard from what has moved, instead of asking everything each time.

## Optional: graphics jobs

For more speed, let Unity spread drawing over several threads. In Steam, right-click Sailwind, choose *Properties*, and under *General* put this in *Launch Options*:

```
-force-gfx-jobs legacy
```

To see whether you got it right, start the game and look at *Graphics jobs* under *Processor and memory* in the mod's settings. It says *Set correctly*, *Not set correctly* and why, or *Off*. The same line is in `BepInEx/LogOutput.log`. It tells how the game was started; Unity does not tell mods whether it then uses them.

Unity calls this experimental in the version Sailwind uses. Take it out again if the game crashes or draws things wrong.

## If something goes wrong

Each change has its own setting, in the mod's config file or in game with a BepInEx configuration manager. They take effect at once unless the description says otherwise, so you can turn one off and see whether the problem goes. The headings tell you where to look:

- **Safe to leave on:** very unlikely to be the cause.
- **If something looks wrong:** people, shadows, ropes, islands, flames, sky and sea.
- **If something acts wrong:** ships, items, shops, harbours, winches, doors, sails and food. If another mod cannot find your ship, try *Ships apart from the world* or *Far islands apart from the world*.
- **Other mods:** changes to the work of Breathing Lateens, Cape Mercy, Custom Item Spawner, EconomyOverhaul, Firewood Bundle, Hanging Hammock, Hooks Hang More, Performance Tweaks, Realistic Skies, Sailwind Radio, and Tobacco Pot and Cigars, and to all that draw windows. Each names its mod.
- **Processor and memory:** whether graphics jobs are set correctly (see above), which cores the game uses, and when memory is cleaned up.
- **Game Load:** what launching and loading a save do faster in general, and the notice about it.
- **Mod Load:** the same for single mods: Cape Mercy, Harun Ship, Swan, Tamarack Island and Terra Incognita, and every mod with unpacked copies of its files. Each names its mod.
- **Behavior changes you will notice:** faster, but it shows. Off until you turn it on.

The likeliest causes come first under each heading, and each description starts with what you would notice. Settings from an older version are carried over.

AI Tools were used in the development of this mod.

## Installation

Unzip `SailwindPerformance.zip` into `Sailwind/BepInEx/plugins/`.

## License

[MIT](LICENSE)
