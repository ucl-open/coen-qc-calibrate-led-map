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
using System.Runtime.InteropServices;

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
    }

    /// <summary>One thing the sweep does: a frame for the arena to show, a row measured, the line it is on, Ready, or the end.</summary>
    public class LedSweepStep
    {
        /// <summary>The frame to send into LedArena-Main.Commands; null when none.</summary>
        public LedFrame Frame { get; set; }

        /// <summary>The row measured; null when none.</summary>
        public LedSweepRow Row { get; set; }

        /// <summary>What the sweep is on now, for the controller's metric ("Step 2 of 402: LED 0 on tile01"); null when unchanged.</summary>
        public string Prompt { get; set; }

        /// <summary>True once, before Go: the arena's entry is read and a camera frame was measured.</summary>
        public bool Ready { get; set; }

        /// <summary>True once, at the end: every row is written and every LED is off.</summary>
        public bool Done { get; set; }

        /// <summary>On the end: the LEDs measured.</summary>
        public int Measured { get; set; }
    }

    /// <summary>
    /// The sweep as a state machine, with no Rx and no camera, so it is tested on synthetic frames: a dark frame, each
    /// LED alone in turn, a dark frame again. Each step's frame is sent, the arena's reply that it is shown is waited
    /// for, then SettleFrames camera frames are skipped and the next one is measured.
    /// </summary>
    public class LedSweepRun
    {
        readonly string[] tiles;
        readonly int threshold, settleFrames, minPixels;
        readonly byte red, green, blue;
        int step = -1, sent, shown, since;

        /// <summary>A run over <paramref name="tileOfLed"/>.Length LEDs, each named by its tile ("" for none).</summary>
        public LedSweepRun(string[] tileOfLed, int threshold, int settleFrames, int minPixels, byte red, byte green, byte blue)
        {
            if (tileOfLed == null || tileOfLed.Length == 0) throw new ArgumentException("the sweep needs at least one LED");
            if (settleFrames < 1) throw new ArgumentException("settleFrames is at least 1, not " + settleFrames);
            tiles = tileOfLed;
            this.threshold = threshold;
            this.settleFrames = settleFrames;
            this.minPixels = minPixels;
            this.red = red;
            this.green = green;
            this.blue = blue;
        }

        /// <summary>The steps: a dark frame, each LED, a dark frame.</summary>
        public int Steps { get { return tiles.Length + 2; } }

        /// <summary>Whether the run has started and not ended.</summary>
        public bool Running { get { return step >= 0 && step < Steps; } }

        /// <summary>The LED a step lights, -1 for the two dark frames.</summary>
        public int LedOf(int index) { return index <= 0 || index > tiles.Length ? -1 : index - 1; }

        /// <summary>Starts the run: the first dark frame to send. Nothing once started.</summary>
        public IList<LedSweepStep> Start()
        {
            var said = new List<LedSweepStep>();
            if (step >= 0) return said;
            shown = sent = 0;
            Next(said);
            return said;
        }

        /// <summary>The arena said it has shown the frame sent.</summary>
        public void Shown()
        {
            if (Running) shown++;
        }

        /// <summary>A camera frame measured at the run's threshold, whatever the run is doing (the check before Ready).</summary>
        public LedSpot Look(byte[] pixels, int width, int height, int stride)
        {
            return LedSpots.Measure(pixels, width, height, stride, threshold, minPixels);
        }

        /// <summary>A camera frame: measured once the step's frame is shown and SettleFrames frames have passed since.</summary>
        public IList<LedSweepStep> Frame(byte[] pixels, int width, int height, int stride)
        {
            var said = new List<LedSweepStep>();
            if (!Running || shown < sent) return said;
            if (++since <= settleFrames) return said;
            var spot = LedSpots.Measure(pixels, width, height, stride, threshold, minPixels);
            said.Add(new LedSweepStep
            {
                Row = new LedSweepRow
                {
                    Led = LedOf(step), Blobs = spot.Blobs, Pixels = spot.Pixels, Peak = spot.Peak, X = spot.X, Y = spot.Y,
                    SecondPixels = spot.SecondPixels, Width = width, Height = height
                }
            });
            Next(said);
            return said;
        }

        void Next(List<LedSweepStep> said)
        {
            step++;
            since = 0;
            if (step >= Steps)
            {
                said.Add(new LedSweepStep { Done = true, Measured = tiles.Length, Prompt = string.Format("Done: {0} LEDs Measured", tiles.Length) });
                return;
            }
            var led = LedOf(step);
            var on = new bool[tiles.Length];
            if (led >= 0) on[led] = true;
            sent++;
            said.Add(new LedSweepStep
            {
                Frame = led >= 0 ? new LedFrame(on, red, green, blue) : LedFrame.Off,
                Prompt = led < 0 ? string.Format("Step {0} of {1}: Dark Frame, All LEDs Off", step + 1, Steps)
                    : string.Format("Step {0} of {1}: LED {2}{3}", step + 1, Steps, led, tiles[led].Length > 0 ? " on " + tiles[led] : "")
            });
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
    /// The LED arena's sweep: at Go, a dark frame, each LED alone in turn and a dark frame again, each measured on the
    /// overhead camera once the arena has shown it and the entry's tileMapping.settleFrames frames have passed, at its
    /// tileMapping.threshold. Bonsai measures here; app-rig-control's Python makes the map.
    /// </summary>
    [Combinator]
    [WorkflowElementCategory(ElementCategory.Combinator)]
    [Description("The LED arena's sweep. Inputs: the arena's entry (LedArena-Main), the overhead camera's images, the lines its Arduino sends (LedArena-Main.Data) and Go (ExperimentGo). Before Go: Ready once the entry is read and a camera image measured. At Go: a dark frame, each LED alone, a dark frame, each measured once the arena says it is shown and settleFrames camera frames have passed (rig.yml's ledArena tileMapping). Emits each frame to send into LedArena-Main.Commands, each raw row, what it is on, and Done after the last.")]
    public class LedSweep
    {
        /// <summary>Creates the sweep: white LEDs, spots of at least 3 pixels.</summary>
        public LedSweep()
        {
            MinBlobPixels = 3;
            Red = 255;
            Green = 255;
            Blue = 255;
        }

        /// <summary>The smallest spot counted, in pixels.</summary>
        [Description("The smallest lit spot counted, in pixels; smaller ones are noise.")]
        public int MinBlobPixels { get; set; }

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
                byte[] buffer = null;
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
                        if (settings.TileMapping == null) throw new InvalidOperationException(device.Name + " has no tileMapping in rig.yml, whose threshold and settleFrames the sweep uses");
                        var made = new LedSweepRun(LedSweepRun.TilesOf(settings), settings.TileMapping.Threshold, settings.TileMapping.SettleFrames,
                            MinBlobPixels, Red, Green, Blue);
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
                            buffer = Pixels(image, buffer);
                            if (!ready)
                            {
                                run.Look(buffer, image.Width, image.Height, image.WidthStep);
                                ready = true;
                                steps = new[] { new LedSweepStep { Ready = true } };
                            }
                            else steps = run.Frame(buffer, image.Width, image.Height, image.WidthStep);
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

        // The image's bytes, row by row as it holds them (WidthStep a row), into a buffer kept between frames.
        static byte[] Pixels(IplImage image, byte[] buffer)
        {
            if (image.Depth != IplDepth.U8 || image.Channels != 1)
                throw new InvalidOperationException(string.Format("the overhead camera's images are {0}-bit with {1} channels; the sweep reads 8-bit grey (rig.yml's pixelFormat Mono8)",
                    (int)image.Depth & 0xFF, image.Channels));
            var size = image.WidthStep * image.Height;
            if (buffer == null || buffer.Length != size) buffer = new byte[size];
            Marshal.Copy(image.ImageData, buffer, 0, size);
            return buffer;
        }
    }
}
