# Backlog

History is in `git log`.

## Open

- Pin a lib-coen-rigs release with the arena pieces (`ArenaHardware`, `LedArena`, the `ledArena` rig model) once lib's arena branch is released: until then the released pin does not build (`LedFrame` and `LedArena` are missing from CoenRigs.Devices 2.1.1).
- Run it on the arena: check the run time (about 55 s for 400 LEDs), that the dark frames see nothing, that each LED's spot is one blob at `threshold`, and that Stop mid-sweep turns every LED off.
- A rig.yml key for the map once a workflow reads it (an arena task placing stimuli in cm).

## Decided

- One LED at a time, never several at once: several at once would need the tile positions before the sweep and would hide a miswired LED.
- Bonsai measures, app-rig-control computes: the workflow writes `LedArena-Main-Sweep.csv` and nothing else.
- Her picker and grid inference are not ported: rig.yml's tiles give the layout.
