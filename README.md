# coen-qc-calibrate-led-map

Maps the open arena's floor LEDs onto the overhead camera's image. The workflow (`src\main.bonsai`) lights each LED alone in turn and measures where the camera sees it. app-rig-control turns the sweep into the arena's LED map: each LED's pixel position and tile, the LEDs it could not find or found twice, and the fit from camera pixels to cm on the floor.

Run it from app-rig-control's Calibrations page (LED Map). It is a lib-coen-rigs project under `ExperimentControl`, which the page launches, watches and stops.

**Not yet run on an arena.** No arena hardware exists yet. The sweep's image maths and its order are tested on synthetic camera frames (`tests\Extensions.Tests`), the workflow builds against the arena pieces in lib-coen-rigs 2.2.0, and app-rig-control's map is tested on synthetic sweeps. The first run needs the arena.

**What it is for today.** No workflow reads the LED map yet: the arena task (ucl-open/coen-arena-localization) maps the tiles itself before Ready at each launch, lighting each tile and fitting the lit regions to rig.yml's tile centres. The calibration is a check of the arena and its camera: that every LED is found once, at a spot of its own (none missing, found twice or shared; two LEDs swapped between tiles are each found once and get no flag, only a larger fit error), and how the camera sits over the floor (the pixel-to-cm fit, its error, `mirrored` and `rotationDeg`).

## Credits

The arena is Hamid Türker's: the LED tile floor, its Arduino and its wiring. The way to map it is Giana Lee's prototype in coen-av-arena (`AVA_LEDSweep`, `AVA_LEDMapper`, `AVA_PixelScale` and `AVA_LEDPicker`): light one LED at a time, find its spot on the overhead camera, and fit the LEDs' known layout to their pixel positions with a homography. This repo ports that method to the lab's pieces; none of her code is copied.

## Bonsai Measures, app-rig-control Computes

The workflow drives the arena and the camera and writes the raw sweep, nothing more. The spot finding is the task's own C# (`src\TaskLogic\LedSpots.cs`, `LedSweep.cs`, C# 5), since it runs on every camera frame; the map, the fit, the record and the backups are app-rig-control's Python (`led_map.py`, called by `calibrations.py`'s `fit_run`), with tests, once the run has completed. The lab's rule (Pip, 7 Nov 2026) is that fits and derived files are tested Python, never C# in a workflow.

## What It Takes

- **The arena's rig list**: lib-coen-rigs' `ArenaHardware` (CoenRigs.Blocks), as in an arena task, after `ReadLabRig`. Every device in it must be in rig.yml and working, the lick detectors included, since the list opens them all. A calibration has no experiment folder (`NoExperimentFolder`), so no piece logs.
- **rig.yml's `ledArena: { main: ... }`** with `camera: Camera-Overhead`, `ledCount`, its `tiles` (each `firstLed`, `ledCount`, `xCm`, `yCm`, the tile's centre in cm on the floor as the overhead camera sees it: `xCm` grows to the right and `yCm` down the image, tile01 (`xCm` 5, `yCm` 5) at the top left, the tiles numbered left to right, row by row, the strip running back along every second row, as app-rig-control's `led_map.py` states; the lib-coen-rigs 2.2.0 template and schema still say lower left with `yCm` up, corrected in Coen-Lab/lib-coen-rigs#83, and `led_map.py` is the one that counts) and `tileMapping: { threshold, settleFrames }`. The sweep refuses an entry naming another camera, with no `tileMapping`, or with tiles that overlap or run past `ledCount`.
- **The arena's Arduino running the LedArena sketch** in Coen-Lab/hw-av-arena, firmware/LedArena (lib-coen-rigs keeps only the piece's side of the protocol). The LedArena piece refuses a sketch whose ready line's protocol number differs from its own (the line is `ARDUINO :: Ready! 400 LEDs, protocol 1`), or whose LED count is not the entry's `ledCount`, and stops the run at Start naming the arena.
- **The overhead camera in Mono8**, seeing the whole floor (a BGR camera is read as grey by lib-coen-rigs' `LitRegion.Gray`, which turns each frame into grey bytes for the sweep). `threshold` is the grey level a lit LED's spot must exceed; `settleFrames` is how many camera frames to skip after the arena says a frame is shown.
- **A dark room**: the dark frames at the start and end must see no spot, or app-rig-control refuses the sweep.

## A Run

1. On the Calibrations page, press LED Map's **Calibrate** and give your Lab PIN.
2. **Ready** once every piece is ready and the first camera image after the arena's entry is read has been measured (`CalibrationReady`, this workflow's stage in ArenaHardware's `WorkflowStages`). Press **Start Calibration** (Go). The workflow declares no commands of its own.
3. The sweep: a dark frame (every LED off), each LED alone in white, then a dark frame again. Each frame is sent on `LedArena-Main.Commands`; the sweep waits for the arena's Arduino to say it is shown (`ARDUINO :: MSG - Bitmask shown, frame N` on `LedArena-Main.Data`), skips `settleFrames` camera frames and measures the next. The `led` metric names each step, such as `Step 5 of 402: LED 3 on tile01`.
4. **Finished** once every row is written and every LED is off; the `points` metric says how many LEDs were measured. app-rig-control then makes the map and the page shows it. A Stop turns every LED off as the workflow ends (the LedArena piece).

**Run time.** About 6 to 7 camera frames a step at 50 frames a second with `settleFrames` 5 (one or two for the arena's reply, 5 skipped, 1 measured): 402 steps take about 50 to 55 s, against 40 s for 400 x 5 frames alone. Lighting several far-apart LEDs at once (one per tile, about 42 steps, about 5 s) was left out: it needs to know where each tile is before the sweep, so a miswired LED or a spot bleeding into a neighbouring tile would be put on the wrong LED with nothing said, which is what the map is for catching. A minute per calibration does not need it.

## What It Writes

The workflow writes `calibration\LedArena-Main-Sweep.csv` beside rig.yml with CoenRigs.Logging's `CsvWriter`, replaced each run, one row per step:

| Column | Meaning |
| --- | --- |
| `led` | The LED lit, from 0 along the strip; -1 for a dark frame |
| `blobs` | How many lit spots the camera saw (at least `MinBlobPixels`, 3) |
| `pixels` | The largest spot's pixels above `threshold` |
| `peak` | The largest spot's brightest grey level |
| `x`, `y` | The largest spot's centre in image pixels, weighted by brightness above `threshold` (pixel 0's centre is 0); NaN with none |
| `secondPixels` | The second largest spot's pixels, 0 with one spot |
| `width`, `height` | The image's size |

Once the run completes, app-rig-control writes `calibration\LedArena-Main-Map.json`: when, who, the machine, the raw file's name, the image size, each LED's pixel position, tile, pixels, peak and flag (`missing`, `twice` or `shared`), each tile's pixel centre, LEDs found and fit residual, and the pixel-to-cm fit (`model`, both 3 x 3 matrices, `rmsCm`, `maxCm`, `cmPerPixel` at the image's centre, `mirrored`, `rotationDeg`). The fit is a homography from the complete tiles' pixel centres to their `xCm`, `yCm` (an overhead camera seeing a flat floor is projective, which an affine fit is not, and her `AVA_LEDMapper` fitted one too), affine with only 4 complete tiles, none with fewer (`noFit` says why). The run's sweep moves to `runs\led-map\<start>_LEDMAP\`, and the map being replaced to `_backups\`. With `yCm` down the image, an unmirrored camera's fit reads `mirrored` false. No rig.yml key points at the map yet: no workflow reads it.

## What Replaced Her Picker

Her `AVA_LEDPicker` was a WinForms window for lighting tiles and LEDs by hand, and her `AVA_LEDMapper` inferred the LED grid from the spots themselves. Neither is ported. rig.yml's `tiles` now say which LEDs make each tile and where each tile sits, so the map needs no grid inference, and app-rig-control's Calibrations page shows the result in place of the picker. Lighting tiles by hand to check them is the arena preflight's job (its `LedArenaTiles` lights each tile in turn). Also left out: her refusal to start when something bright is in view (the dark frames are recorded and checked afterwards instead), her averaging of several frames per LED (one settled frame is measured; `MinSamples` could come back if the camera proves noisy), her stop after three misses in a row (every LED is measured, so a dead run is a map of missing LEDs), and her full-frame serial packets (the LedArena piece owns the arena's protocol).

## Setup

`scripts\deploy.ps1` (or `.bonsai\Setup.ps1`) installs Bonsai and the packages: it syncs the `.venv` from `uv.lock` (uv must be on PATH), then runs the lab's one Bonsai setup from the coen-rigs it pins. The lab's packages come from lib-coen-rigs; never bump them here by hand. It pins lib-coen-rigs 2.2.0 (17 Dec 2026), the first release with the arena pieces (`ArenaHardware`, `LedArena`, the `ledArena` rig model).

Check a change without launching Bonsai: `uv run pytest` (`tests\test_workflow.py`, the lab's `workflow_lint` rules) and `scripts\check-workflow.ps1` (lib-coen-rigs' check-workflow, from the coen-rigs this repo pins: it compiles the C# as C# 5, runs `tests\Extensions.Tests` and builds the workflow; run `.bonsai\Setup.ps1` first).
