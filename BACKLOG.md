# Backlog

History is in `git log`.

## Open

- Run it on the arena: check the brightness and threshold the search finds (`LedArena-Main-Brightness.csv`), the run time (about 55 s for 400 LEDs), that the dark frames see nothing, that each LED's spot is one blob at the threshold found, and that Stop mid-sweep turns every LED off.
- Pin the lib-coen-rigs release carrying `LedFrame.WithBrightness` (Coen-Lab/lib-coen-rigs#88) once Pip releases it; the workflow does not build against 2.3.0.
- A rig.yml key for the map once a workflow reads it (an arena task placing stimuli in cm). Today none does: coen-arena-localization maps the tiles itself at each launch.

## Decided

- One LED at a time, never several at once: several at once would need the tile positions before the sweep and would hide a miswired LED.
- Bonsai measures, app-rig-control computes: the workflow writes `LedArena-Main-Sweep.csv` and the search's `LedArena-Main-Brightness.csv`, nothing else.
- Her picker and grid inference are not ported: rig.yml's tiles give the layout.
- Brightness found per run, for the calibration only (Pip, 18 Dec 2026): a dark frame, then up to 5 probe LEDs at brightness 1, 2, 4 ... 255 until each peaks 40 grey levels above the dark level; the threshold is halfway to the weakest peak. rig.yml's `brightness` stays the task's stimulus setting and is never written; `tileMapping.threshold` is not read. Single LEDs only, so it does not depend on tile orientation or LED order within a tile.
