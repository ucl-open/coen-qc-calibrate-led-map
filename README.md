# coen-qc-calibrate-led-map

Maps the open arena's floor LEDs onto the overhead camera's image. The workflow (`src\main.bonsai`) lights each LED alone in turn and measures where the camera sees it. app-rig-control turns the sweep into the arena's LED map: each LED's pixel position and tile, the LEDs it could not find or found twice, and the fit from camera pixels to cm on the floor.

Run it from app-rig-control's Calibrations page (LED Map). It is a lib-coen-rigs project under `ExperimentControl`, which the page launches, watches and stops.

**Mapped on PINK-ACUTE, 18 Dec 2026.** The first run (17 Dec 2026) saw no LED: at rig.yml's brightness 10 and a 5.7 ms exposure no pixel rose above the old fixed threshold 128. So the run now finds its own brightness and threshold first (A Run, step 3); on 18 Dec it found the dark level 110, sweep brightness 64 and threshold 149, and mapped 399 of the 400 LEDs (LED 183 not seen), in `K:\config\machines\PINK-ACUTE\calibration\LedArena-Main-Map.json`. The search, the sweep's image maths and its order are tested on synthetic camera frames (`tests\Extensions.Tests`), and app-rig-control's map is tested on synthetic sweeps.

**What it is for today.** No workflow reads the LED map yet: the arena task (ucl-open/coen-arena-localization) maps the tiles itself before Ready at each launch, lighting each tile and fitting the lit regions to rig.yml's tile centres. The calibration is a check of the arena and its camera: that every LED is found once, at a spot of its own (none missing, found twice or shared; two LEDs swapped between tiles are each found once and get no flag, only a larger fit error), and how the camera sits over the floor (the pixel-to-cm fit, its error, `mirrored` and `rotationDeg`).

## Credits

The arena is Hamid Türker's: the LED tile floor, its Arduino and its wiring. The way to map it is Giana Lee's prototype in coen-av-arena (`AVA_LEDSweep`, `AVA_LEDMapper`, `AVA_PixelScale` and `AVA_LEDPicker`): light one LED at a time, find its spot on the overhead camera, and fit the LEDs' known layout to their pixel positions with a homography. This repo ports that method to the lab's pieces; none of her code is copied.

## Bonsai Measures, app-rig-control Computes

The workflow drives the arena and the camera and writes the raw sweep, nothing more. The spot finding is the task's own C# (`src\TaskLogic\LedSpots.cs`, `LedSweep.cs`, C# 5), since it runs on every camera frame; the map, the fit, the record and the backups are app-rig-control's Python (`led_map.py`, called by `calibrations.py`'s `fit_run`), with tests, once the run has completed. The brightness search is C# too: it decides, frame by frame, what the arena shows next, and fits nothing. The lab's rule (Pip, 7 Nov 2026) is that fits and derived files are tested Python, never C# in a workflow.

## What It Takes

- **The arena's rig list**: lib-coen-rigs' `ArenaHardware` (CoenRigs.Blocks), as in an arena task, after `ReadLabRig`. Every device in it must be in rig.yml and working, the lick detectors included, since the list opens them all. A calibration has no experiment folder (`NoExperimentFolder`), so no piece logs.
- **rig.yml's `ledArena: { main: ... }`** with `camera: Camera-Overhead`, `ledCount`, `brightness` (1 to 255, sent to the board at connect: the task's stimulus setting, which the calibration neither uses for its sweep nor changes), its `tiles` (each `firstLed`, `ledCount`, `xCm`, `yCm`, the tile's centre in cm on the floor as the overhead camera sees it: `xCm` grows to the right and `yCm` down the image, tile01 (`xCm` 5, `yCm` 5) at the top left, the tiles numbered left to right, row by row, the strip running back along every second row, as app-rig-control's `led_map.py` states) and `tileMapping: { settleFrames }` (its `threshold` is not read: the run finds its own). The sweep refuses an entry naming another camera, with no `tileMapping`, or with tiles that overlap or run past `ledCount`.
- **The arena's Arduino running the LedArena sketch** in Coen-Lab/hw-av-arena, firmware/LedArena (lib-coen-rigs keeps only the piece's side of the protocol). The LedArena piece refuses a sketch whose ready line's protocol number differs from its own (the line is `ARDUINO :: Ready! 400 LEDs, protocol 2`), or whose LED count is not the entry's `ledCount`, and stops the run at Start naming the arena.
- **The overhead camera in Mono8**, seeing the whole floor (a BGR camera is read as grey by lib-coen-rigs' `LitRegion.Gray`, which turns each frame into grey bytes for the sweep). `settleFrames` is how many camera frames to skip after the arena says a frame is shown. The camera's exposure can stay short: the run raises the LEDs' brightness until the camera sees them.
- **lib-coen-rigs with `LedFrame.WithBrightness`** (Coen-Lab/lib-coen-rigs#88): the LedArena piece sends a frame's own brightness and waits for the board to confirm it before showing the frame.
- **A dark room**: the search's dark frame sets the level the probes must rise above (a lit spot at every grey level stops the run), and the sweep's dark frames at the start and end must see no spot at the threshold found, or app-rig-control refuses the sweep.

## A Run

1. On the Calibrations page, press LED Map's **Calibrate** and give your Lab PIN.
2. **Ready** once every piece is ready and the first camera image after the arena's entry is read has been measured (`CalibrationReady`, this workflow's stage in ArenaHardware's `WorkflowStages`). Press **Start Calibration** (Go). The workflow declares no commands of its own.
3. The brightness search (`LedSweepRun`), which uses only single LEDs, so it does not depend on how each tile is turned or the order of the LEDs inside it:
   - A dark frame (every LED off). Its dark level D is the lowest grey level at which it shows no spot of `MinBlobPixels` (3) or more, so a few hot pixels do not count.
   - Up to 5 probe LEDs spread along the strip: the first LED of the first, last and middle tiles and of two between (evenly spaced LEDs with no tiles).
   - At brightness 1, 2, 4, 8, 16, 32, 64, 128 and 255 in turn, each probe alone, measured at threshold D. The first brightness B at which every probe's spot peaks at least `PeakMargin` (40) grey levels above D is taken; the threshold T is halfway between D and the weakest probe's peak (at most 254).
   - None at 255 stops the run: the camera sees no LED even at full brightness, so check its infrared filter, lens cap and exposure, and that the LEDs light.
   - The `led` metric says what it is on, such as `Finding Brightness: 16 of 255, LED 112`. B is the calibration's only: rig.yml's `brightness` stays the task's and is not written, and the next launch starts at rig.yml's again.
4. The sweep, at B and T: a dark frame (every LED off), each LED alone in white, then a dark frame again. Each frame is sent on `LedArena-Main.Commands`; the sweep waits for the arena's Arduino to say it is shown (`ARDUINO :: MSG - Bitmask shown, frame N` on `LedArena-Main.Data`), skips `settleFrames` camera frames and measures the next. The `led` metric names each step, such as `Step 5 of 402: LED 3 on tile01`.
5. **Finished** once every row is written and every LED is off; the `points` metric says how many LEDs were measured. app-rig-control then makes the map and the page shows it. A Stop turns every LED off as the workflow ends (the LedArena piece).

**Run time.** On PINK-ACUTE (150 frames a second, `settleFrames` 15: its rig.yml's values since 18 Dec 2026, when `settleFrames` went up from 5; both are per rig, so read the rig's own rig.yml for another arena) about 21 camera frames a step (about 5 for the arena's reply, 27 to 107 ms after the send, median 33 ms, 15 skipped, 1 measured): 402 steps take about 55 s, more when the arena replies late, against 40 s for 400 x 15 frames alone. The search adds the dark frame, the probes measured at each brightness too dim (its first unseen probe ends it, so usually one) and the 5 probes at B: usually under 15 steps, about 2 s, and at most 46. Lighting several far-apart LEDs at once (one per tile, about 42 steps, about 5 s) was left out: it needs to know where each tile is before the sweep, so a miswired LED or a spot bleeding into a neighbouring tile would be put on the wrong LED with nothing said, which is what the map is for catching. A minute per calibration does not need it.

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
| `brightness` | The arena's brightness the sweep ran at, 1 to 255, found by the search; the same on every row |
| `threshold` | The grey level a spot's pixels exceed, 0 to 254, found by the search; the same on every row |

The search's own measurements go to `calibration\LedArena-Main-Brightness.csv` beside it, replaced each run, one row per probe measured:

| Column | Meaning |
| --- | --- |
| `brightness` | The arena's brightness, 1 to 255 |
| `led` | The probe LED lit alone |
| `blobs`, `pixels`, `peak` | As in the sweep, measured at the dark level |
| `darkLevel` | The dark frame's level D, the same on every row |

Once the run completes, app-rig-control writes `calibration\LedArena-Main-Map.json`: when, who, the machine, the raw file's name, the image size, each LED's pixel position, tile, pixels, peak and flag (`missing`, `twice` or `shared`), each tile's pixel centre, LEDs found and fit residual, and the pixel-to-cm fit (`model`, both 3 x 3 matrices, `rmsCm`, `maxCm`, `cmPerPixel` at the image's centre, `mirrored`, `rotationDeg`). The fit is a homography from the complete tiles' pixel centres to their `xCm`, `yCm` (an overhead camera seeing a flat floor is projective, which an affine fit is not, and her `AVA_LEDMapper` fitted one too), affine with only 4 complete tiles, none with fewer (`noFit` says why). The run's sweep moves to `runs\led-map\<start>_LEDMAP\`, and the map being replaced to `_backups\`. With `yCm` down the image, an unmirrored camera's fit reads `mirrored` false. No rig.yml key points at the map yet: no workflow reads it.

## What Replaced Her Picker

Her `AVA_LEDPicker` was a WinForms window for lighting tiles and LEDs by hand, and her `AVA_LEDMapper` inferred the LED grid from the spots themselves. Neither is ported. rig.yml's `tiles` now say which LEDs make each tile and where each tile sits, so the map needs no grid inference, and app-rig-control's Calibrations page shows the result in place of the picker. Lighting tiles by hand to check them is the arena preflight's job (its `LedArenaTiles` lights each tile in turn). Also left out: her refusal to start when something bright is in view (the dark frames are recorded and checked afterwards instead), her averaging of several frames per LED (one settled frame is measured; `MinSamples` could come back if the camera proves noisy), her stop after three misses in a row (every LED is measured, so a dead run is a map of missing LEDs), and her full-frame serial packets (the LedArena piece owns the arena's protocol).

## Setup

`scripts\deploy.ps1` (or `.bonsai\Setup.ps1`) installs Bonsai and the packages: it syncs the `.venv` from `uv.lock` (uv must be on PATH), then runs the lab's one Bonsai setup from the coen-rigs it pins. The lab's packages come from lib-coen-rigs; never bump them here by hand. The brightness search needs `LedFrame.WithBrightness`, in lib-coen-rigs since 2.4.0 (Coen-Lab/lib-coen-rigs#88).

Check a change without launching Bonsai: `uv run pytest` (`tests\test_workflow.py`, the lab's `workflow_lint` rules) and `scripts\check-workflow.ps1` (lib-coen-rigs' check-workflow, from the coen-rigs this repo pins: it compiles the C# as C# 5, runs `tests\Extensions.Tests` and builds the workflow; run `.bonsai\Setup.ps1` first).
