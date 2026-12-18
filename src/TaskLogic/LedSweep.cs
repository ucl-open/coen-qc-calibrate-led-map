using Bonsai;
using CoenRigs.Core;
using CoenRigs.Devices;
using CoenRigs.Rigs;
using OpenCV.Net;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Reactive.Disposables;
using System.Reactive.Linq;

namespace CoenQcCalibrateLedMap
{
    /// <summary>One row of the sweep's raw file: the LED lit (-1 for a dark frame, every LED off) and what the camera saw.</summary>
    public class LedSweepRow
    {
        /// <summary>The LED lit, counted from 0 along the strip; -1 for a dark frame.</summary>
        public int Led { get; set; }

        /// <summary>The spots the camera saw (<see cref="LedSpot"/>).</summary>
        public int Blobs { get; set; }

        /// <summary>The largest spot's pixels.</summary>
        public int Pixels { get; set; }

        /// <summary>The largest spot's brightest grey level.</summary>
        public int Peak { get; set; }

        /// <summary>The largest spot's centre across the image, in pixels; NaN with none.</summary>
        public double X { get; set; }

        /// <summary>The largest spot's centre down the image, in pixels; NaN with none.</summary>
        public double Y { get; set; }

        /// <summary>The second largest spot's pixels.</summary>
        public int SecondPixels { get; set; }

        /// <summary>The image's width in pixels.</summary>
        public int Width { get; set; }

        /// <summary>The image's height in pixels.</summary>
        public int Height { get; set; }

        /// <summary>The arena's brightness the sweep ran at, 1 to 255, found by the search; the same on every row.</summary>
        public int Brightness { get; set; }

        /// <summary>The grey level a spot's pixels exceed, 0 to 254, found by the search; the same on every row.</summary>
        public int Threshold { get; set; }
    }

    /// <summary>One row of the brightness search's file: a probe LED lit alone at one brightness and what the camera saw at the dark level.</summary>
    public class LedSearchRow
    {
        /// <summary>The arena's brightness, 1 to 255.</summary>
        public int Brightness { get; set; }

        /// <summary>The probe LED lit, counted from 0 along the strip.</summary>
        public int Led { get; set; }

        /// <summary>The spots the camera saw above the dark level.</summary>
        public int Blobs { get; set; }

        /// <summary>The largest spot's pixels.</summary>
        public int Pixels { get; set; }

        /// <summary>The largest spot's brightest grey level.</summary>
        public int Peak { get; set; }

        /// <summary>The dark frame's level (<see cref="LedSweepRun.DarkLevel"/>), the threshold these rows were measured at.</summary>
        public int DarkLevel { get; set; }
    }

    /// <summary>One thing the sweep does: a frame for the arena to show, a row measured, the line it is on, Ready, or the end.</summary>
    public class LedSweepStep
    {
        /// <summary>The frame to send into LedArena-Main.Commands; null when none.</summary>
        public LedFrame Frame { get; set; }

        /// <summary>The sweep's row measured; null when none.</summary>
        public LedSweepRow Row { get; set; }

        /// <summary>The brightness search's row measured; null when none.</summary>
        public LedSearchRow SearchRow { get; set; }

        /// <summary>What the run is on now, for the controller's metric ("Step 2 of 402: LED 0 on tile01"); null when unchanged.</summary>
        public string Prompt { get; set; }

        /// <summary>True once, before Go: the arena's entry is read and a camera frame was measured.</summary>
        public bool Ready { get; set; }

        /// <summary>True once, at the end: every row is written and every LED is off.</summary>
        public bool Done { get; set; }

        /// <summary>On the end: the LEDs measured.</summary>
        public int Measured { get; set; }
    }

    /// <summary>
    /// The run as a state machine, with no Rx and no camera, so it is tested on synthetic frames. First the brightness
    /// search: a dark frame, whose dark level is the threshold the search measures at, then a few probe LEDs alone at
    /// each brightness of <see cref="Ladder"/> until the camera sees every one of them. Then the sweep at that brightness
    /// and at a threshold halfway between the dark level and the weakest probe's peak: a dark frame, each LED alone in
    /// turn, a dark frame again. Each frame is sent, the arena's reply that it is shown is waited for, then SettleFrames
    /// camera frames are skipped and the next one is measured.
    /// </summary>
    public class LedSweepRun
    {
        /// <summary>The brightnesses the search tries, dimmest first.</summary>
        public static readonly byte[] Ladder = { 1, 2, 4, 8, 16, 32, 64, 128, 255 };

        /// <summary>The most probe LEDs the search lights.</summary>
        public const int MaxProbes = 5;

        readonly string[] tiles;
        readonly int[] probes;
        readonly int settleFrames, minPixels, margin;
        readonly byte red, green, blue;
        bool started, searching;
        int rung, probe, weakest, darkLevel = -1, brightness, threshold = -1;
        int step = -1, sent, shown, since;

        /// <summary>
        /// A run over <paramref name="tileOfLed"/>.Length LEDs, each named by its tile ("" for none): a probe must peak at
        /// least <paramref name="peakMargin"/> grey levels above the dark level for the search to take its brightness.
        /// </summary>
        public LedSweepRun(string[] tileOfLed, int settleFrames, int minPixels, int peakMargin, byte red, byte green, byte blue)
        {
            if (tileOfLed == null || tileOfLed.Length == 0) throw new ArgumentException("the sweep needs at least one LED");
            if (settleFrames < 1) throw new ArgumentException("settleFrames is at least 1, not " + settleFrames);
            if (peakMargin < 1) throw new ArgumentException("the peak margin is at least 1 grey level, not " + peakMargin);
            tiles = tileOfLed;
            probes = ProbesOf(tileOfLed);
            this.settleFrames = settleFrames;
            this.minPixels = minPixels;
            margin = peakMargin;
            this.red = red;
            this.green = green;
            this.blue = blue;
        }

        /// <summary>The sweep's steps: a dark frame, each LED, a dark frame.</summary>
        public int Steps { get { return tiles.Length + 2; } }

        /// <summary>The LEDs the search lights.</summary>
        public IList<int> Probes { get { return probes; } }

        /// <summary>Whether the run is finding the brightness.</summary>
        public bool Searching { get { return searching; } }

        /// <summary>Whether the run has started and not ended.</summary>
        public bool Running { get { return searching || (step >= 0 && step < Steps); } }

        /// <summary>The dark frame's level the search found; -1 before.</summary>
        public int DarkLevel { get { return darkLevel; } }

        /// <summary>The brightness the search found, 1 to 255; 0 before.</summary>
        public int Brightness { get { return brightness; } }

        /// <summary>The threshold the search found, 0 to 254; -1 before.</summary>
        public int Threshold { get { return threshold; } }

        /// <summary>The LED a sweep step lights, -1 for the two dark frames.</summary>
        public int LedOf(int index) { return index <= 0 || index > tiles.Length ? -1 : index - 1; }

        /// <summary>Starts the run: the search's dark frame to send. Nothing once started.</summary>
        public IList<LedSweepStep> Start()
        {
            var said = new List<LedSweepStep>();
            if (started) return said;
            started = searching = true;
            shown = sent = 0;
            Send(said, LedFrame.Off, "Finding Brightness: Dark Frame, All LEDs Off");
            return said;
        }

        /// <summary>The arena said it has shown the frame sent.</summary>
        public void Shown()
        {
            if (Running) shown++;
        }

        /// <summary>A camera frame's dark level, whatever the run is doing (the check before Ready).</summary>
        public int Look(byte[] pixels, int width, int height, int stride)
        {
            return DarkLevelOf(pixels, width, height, stride, minPixels);
        }

        /// <summary>
        /// A camera frame: measured once the frame sent is shown and SettleFrames frames have passed since. Throws when
        /// the dark frame is lit at every grey level or no brightness lets the camera see every probe.
        /// </summary>
        public IList<LedSweepStep> Frame(byte[] pixels, int width, int height, int stride)
        {
            var said = new List<LedSweepStep>();
            if (!Running || shown < sent) return said;
            if (++since <= settleFrames) return said;
            if (searching)
            {
                Search(said, pixels, width, height, stride);
                return said;
            }
            var spot = LedSpots.Measure(pixels, width, height, stride, threshold, minPixels);
            said.Add(new LedSweepStep
            {
                Row = new LedSweepRow
                {
                    Led = LedOf(step), Blobs = spot.Blobs, Pixels = spot.Pixels, Peak = spot.Peak, X = spot.X, Y = spot.Y,
                    SecondPixels = spot.SecondPixels, Width = width, Height = height, Brightness = brightness, Threshold = threshold
                }
            });
            Next(said);
            return said;
        }

        // The search's next measurement: the dark level from the dark frame, then each probe at the rung's brightness. A
        // probe the camera does not see moves to the next rung; every probe seen sets the brightness and threshold.
        void Search(List<LedSweepStep> said, byte[] pixels, int width, int height, int stride)
        {
            if (darkLevel < 0)
            {
                darkLevel = DarkLevelOf(pixels, width, height, stride, minPixels);
                if (darkLevel > 254)
                    throw new InvalidOperationException(string.Format(
                        "The overhead camera sees a lit spot of {0} pixels or more in the dark frame (every LED off) at every grey level: darken the room and take anything bright out of the camera's view.", minPixels));
                rung = probe = 0;
                weakest = 255;
                SendProbe(said);
                return;
            }
            var spot = LedSpots.Measure(pixels, width, height, stride, darkLevel, minPixels);
            said.Add(new LedSweepStep
            {
                SearchRow = new LedSearchRow
                {
                    Brightness = Ladder[rung], Led = probes[probe], Blobs = spot.Blobs, Pixels = spot.Pixels, Peak = spot.Peak, DarkLevel = darkLevel
                }
            });
            if (spot.Blobs > 0 && spot.Peak >= darkLevel + margin)
            {
                weakest = Math.Min(weakest, spot.Peak);
                if (++probe == probes.Length)
                {
                    brightness = Ladder[rung];
                    threshold = Math.Min(254, (int)Math.Round((darkLevel + weakest) / 2.0, MidpointRounding.AwayFromZero));
                    searching = false;
                    Next(said);
                    return;
                }
            }
            else
            {
                if (++rung == Ladder.Length)
                    throw new InvalidOperationException(string.Format(
                        "The overhead camera sees no LED even at full brightness (255): LED {0} peaked at grey level {1}, and the search needs {2} or more (the dark level {3} plus {4}). Check the camera's infrared filter, its lens cap and exposure, and that the LEDs light.",
                        probes[probe], spot.Peak, darkLevel + margin, darkLevel, margin));
                probe = 0;
                weakest = 255;
            }
            SendProbe(said);
        }

        void SendProbe(List<LedSweepStep> said)
        {
            var led = probes[probe];
            var on = new bool[tiles.Length];
            on[led] = true;
            Send(said, new LedFrame(on, red, green, blue).WithBrightness(Ladder[rung]),
                string.Format("Finding Brightness: {0} of 255, LED {1}", Ladder[rung], led));
        }

        void Next(List<LedSweepStep> said)
        {
            step++;
            if (step >= Steps)
            {
                said.Add(new LedSweepStep
                {
                    Done = true, Measured = tiles.Length,
                    Prompt = string.Format("Done: {0} LEDs Measured at Brightness {1}, Threshold {2}", tiles.Length, brightness, threshold)
                });
                return;
            }
            var led = LedOf(step);
            var on = new bool[tiles.Length];
            if (led >= 0) on[led] = true;
            Send(said, (led >= 0 ? new LedFrame(on, red, green, blue) : LedFrame.Off).WithBrightness((byte)brightness),
                led < 0 ? string.Format("Step {0} of {1}: Dark Frame, All LEDs Off", step + 1, Steps)
                    : string.Format("Step {0} of {1}: LED {2}{3}", step + 1, Steps, led, tiles[led].Length > 0 ? " on " + tiles[led] : ""));
        }

        void Send(List<LedSweepStep> said, LedFrame frame, string prompt)
        {
            since = 0;
            sent++;
            said.Add(new LedSweepStep { Frame = frame, Prompt = prompt });
        }

        /// <summary>
        /// The lowest grey level, 0 to 254, at which the image shows no spot of <paramref name="minPixels"/> or more
        /// (so a few hot pixels do not count); 255 when it shows one at every level.
        /// </summary>
        public static int DarkLevelOf(byte[] pixels, int width, int height, int stride, int minPixels)
        {
            // A spot above a level is inside a spot above any lower level, so the levels with none are one run up to 254.
            if (LedSpots.Measure(pixels, width, height, stride, 254, minPixels).Blobs > 0) return 255;
            int low = 0, high = 254;
            while (low < high)
            {
                var mid = (low + high) / 2;
                if (LedSpots.Measure(pixels, width, height, stride, mid, minPixels).Blobs > 0) low = mid + 1;
                else high = mid;
            }
            return low;
        }

        /// <summary>
        /// The search's probe LEDs, at most <see cref="MaxProbes"/> spread along the strip: the first LED of the first
        /// tile, the last, the middle one and two between (tiles in strip order); evenly spaced LEDs with no tiles.
        /// </summary>
        public static int[] ProbesOf(string[] tileOfLed)
        {
            var starts = new List<int>();
            for (var i = 0; i < tileOfLed.Length; i++)
                if (tileOfLed[i].Length > 0 && (i == 0 || tileOfLed[i - 1] != tileOfLed[i])) starts.Add(i);
            if (starts.Count == 0)
                for (var i = 0; i < tileOfLed.Length; i++) starts.Add(i);
            var picked = new List<int>();
            for (var k = 0; k < MaxProbes; k++)
            {
                var led = starts[(int)Math.Round(k * (starts.Count - 1) / (double)(MaxProbes - 1), MidpointRounding.AwayFromZero)];
                if (!picked.Contains(led)) picked.Add(led);
            }
            return picked.ToArray();
        }

        /// <summary>
        /// Each LED's tile from the arena's rig.yml entry ("" for an LED no tile has), refusing a tile past ledCount or
        /// two tiles sharing an LED (the rig model's rules, which the generated C# does not keep).
        /// </summary>
        public static string[] TilesOf(LedArena arena)
        {
            if (arena == null) throw new ArgumentNullException("arena");
            if (arena.LedCount <= 0) throw new ArgumentException("the LED arena's ledCount is " + arena.LedCount + ", and the sweep needs at least one LED");
            var names = new string[arena.LedCount];
            for (var i = 0; i < names.Length; i++) names[i] = "";
            if (arena.Tiles == null) return names;
            foreach (var tile in arena.Tiles)
            {
                var first = tile.Value.FirstLed;
                var last = first + tile.Value.LedCount - 1;
                if (first < 0 || last >= names.Length)
                    throw new ArgumentException(string.Format("the LED arena's tile {0} has LEDs {1} to {2}, outside its ledCount {3}", tile.Key, first, last, names.Length));
                for (var i = first; i <= last; i++)
                {
                    if (names[i].Length > 0)
                        throw new ArgumentException(string.Format("the LED arena's tiles {0} and {1} both have LED {2}", names[i], tile.Key, i));
                    names[i] = tile.Key;
                }
            }
            return names;
        }
    }

    /// <summary>
    /// The LED arena's calibration run: at Go, the brightness search (<see cref="LedSweepRun"/>), then a dark frame, each
    /// LED alone in turn and a dark frame again at the brightness and threshold found, each measured on the overhead
    /// camera once the arena has shown it and the entry's tileMapping.settleFrames frames have passed. Bonsai measures
    /// here; app-rig-control's Python makes the map.
    /// </summary>
    [Combinator]
    [WorkflowElementCategory(ElementCategory.Combinator)]
    [Description("The LED arena's sweep. Inputs: the arena's entry (LedArena-Main), the overhead camera's images, the lines its Arduino sends (LedArena-Main.Data) and Go (ExperimentGo). Before Go: Ready once the entry is read and a camera image measured. At Go, the brightness search: a dark frame, whose dark level (the lowest grey level with no spot of MinBlobPixels) is its threshold, then up to 5 probe LEDs spread along the strip, each alone at brightness 1, 2, 4 ... 128, 255 until every probe peaks PeakMargin above the dark level; the sweep's threshold is halfway between the dark level and the weakest probe's peak. Stops the workflow when no brightness lets the camera see every probe. Then the sweep at that brightness and threshold: a dark frame, each LED alone, a dark frame. Each frame is measured once the arena says it is shown and settleFrames camera frames have passed (rig.yml's ledArena tileMapping). Emits each frame to send into LedArena-Main.Commands, each search and sweep row, what it is on, and Done after the last. rig.yml's brightness is not changed.")]
    public class LedSweep
    {
        /// <summary>Creates the sweep: white LEDs, spots of at least 3 pixels, probes peaking 40 grey levels above the dark level.</summary>
        public LedSweep()
        {
            MinBlobPixels = 3;
            PeakMargin = 40;
            Red = 255;
            Green = 255;
            Blue = 255;
        }

        /// <summary>The smallest spot counted, in pixels.</summary>
        [Description("The smallest lit spot counted, in pixels; smaller ones are noise.")]
        public int MinBlobPixels { get; set; }

        /// <summary>How far above the dark level a probe's peak must be for the search to take its brightness.</summary>
        [Description("How many grey levels above the dark frame's level each probe LED's spot must peak for the brightness search to take that brightness.")]
        public int PeakMargin { get; set; }

        /// <summary>The lit LED's red.</summary>
        [Description("The lit LED's red, 0 to 255.")]
        public byte Red { get; set; }

        /// <summary>The lit LED's green.</summary>
        [Description("The lit LED's green, 0 to 255.")]
        public byte Green { get; set; }

        /// <summary>The lit LED's blue.</summary>
        [Description("The lit LED's blue, 0 to 255.")]
        public byte Blue { get; set; }

        /// <summary>The camera the sweep's images come from: the arena's entry must name it.</summary>
        public const string Camera = "Camera-Overhead";

        /// <summary>The sweep's steps.</summary>
        public IObservable<LedSweepStep> Process<TGo>(IObservable<NamedDevice<LedArena>> arena, IObservable<IplImage> images,
            IObservable<string> lines, IObservable<TGo> go)
        {
            return Observable.Create<LedSweepStep>(observer =>
            {
                var gate = new object();
                var said = new object();
                LedSweepRun run = null;
                var ready = false;
                Action<IList<LedSweepStep>> emit = steps =>
                {
                    lock (said) foreach (var s in steps) observer.OnNext(s);
                };
                var entry = arena.Take(1).Subscribe(device =>
                {
                    try
                    {
                        var settings = device.Settings;
                        if (settings.Camera != Camera)
                            throw new InvalidOperationException(string.Format("{0}'s camera in rig.yml is {1}, but the sweep reads {2}: set ledArena's camera to {2}",
                                device.Name, string.IsNullOrEmpty(settings.Camera) ? "not given" : settings.Camera, Camera));
                        if (settings.TileMapping == null) throw new InvalidOperationException(device.Name + " has no tileMapping in rig.yml, whose settleFrames the sweep uses");
                        var made = new LedSweepRun(LedSweepRun.TilesOf(settings), settings.TileMapping.SettleFrames, MinBlobPixels, PeakMargin, Red, Green, Blue);
                        lock (gate) run = made;
                    }
                    catch (Exception e) { observer.OnError(e); }
                }, observer.OnError);
                var frames = images.Subscribe(image =>
                {
                    IList<LedSweepStep> steps;
                    try
                    {
                        lock (gate)
                        {
                            if (run == null) return;
                            if (ready && !run.Running) return;
                            int width, height, stride;
                            var gray = LitRegion.Gray(image, out width, out height, out stride);
                            if (!ready)
                            {
                                run.Look(gray, width, height, stride);
                                ready = true;
                                steps = new[] { new LedSweepStep { Ready = true } };
                            }
                            else steps = run.Frame(gray, width, height, stride);
                        }
                    }
                    catch (Exception e)
                    {
                        observer.OnError(e);
                        return;
                    }
                    emit(steps);
                }, observer.OnError);
                var replies = lines.Subscribe(line =>
                {
                    if (line == null || !line.StartsWith(LedArenaLink.FrameShown, StringComparison.Ordinal)) return;
                    lock (gate) if (run != null) run.Shown();
                }, observer.OnError);
                var started = go.Take(1).Subscribe(_ =>
                {
                    IList<LedSweepStep> steps;
                    lock (gate)
                    {
                        if (run == null)
                        {
                            observer.OnError(new InvalidOperationException("Go came before the LED arena's entry was read, so there is nothing to sweep"));
                            return;
                        }
                        steps = run.Start();
                    }
                    emit(steps);
                }, observer.OnError);
                return new CompositeDisposable(entry, frames, replies, started);
            });
        }
    }
}
