using System;
using System.Collections.Generic;
using System.Linq;
using CoenQcCalibrateLedMap;
using CoenRigs.Devices;
using CoenRigs.Rigs;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Extensions.Tests
{
    // A synthetic overhead camera: a dark floor with a little noise and each lit LED a round spot.
    static class Camera
    {
        public const int Width = 80, Height = 60, Stride = 84;

        public static byte[] Image(IEnumerable<double[]> spots, int floor = 12, double radius = 2.5, int brightness = 240)
        {
            var pixels = new byte[Stride * Height];
            for (var y = 0; y < Height; y++)
            {
                for (var x = 0; x < Width; x++) pixels[y * Stride + x] = (byte)(floor + (x * 7 + y * 13) % 5);
                for (var x = Width; x < Stride; x++) pixels[y * Stride + x] = 255; // row padding: never part of the image
            }
            foreach (var s in spots)
            {
                for (var y = 0; y < Height; y++)
                    for (var x = 0; x < Width; x++)
                    {
                        var d2 = (x - s[0]) * (x - s[0]) + (y - s[1]) * (y - s[1]);
                        var v = brightness * Math.Exp(-d2 / (2 * radius * radius));
                        var at = y * Stride + x;
                        pixels[at] = (byte)Math.Min(255, pixels[at] + v);
                    }
            }
            return pixels;
        }
    }

    [TestClass]
    public class LedSpotsTests
    {
        [TestMethod]
        public void OneSpotIsFoundAtItsCentreToATenthOfAPixel()
        {
            var spot = LedSpots.Measure(Camera.Image(new[] { new[] { 30.3, 20.7 } }), Camera.Width, Camera.Height, Camera.Stride, 60, 3);
            Assert.AreEqual(1, spot.Blobs);
            Assert.AreEqual(30.3, spot.X, 0.1);
            Assert.AreEqual(20.7, spot.Y, 0.1);
            Assert.IsTrue(spot.Pixels >= 40 && spot.Pixels <= 90, "pixels " + spot.Pixels);
            Assert.IsTrue(spot.Peak >= 200, "peak " + spot.Peak);
            Assert.AreEqual(0, spot.SecondPixels);
        }

        [TestMethod]
        public void ADarkFrameHasNoSpotAndNoCentre()
        {
            var spot = LedSpots.Measure(Camera.Image(new double[0][]), Camera.Width, Camera.Height, Camera.Stride, 60, 3);
            Assert.AreEqual(0, spot.Blobs);
            Assert.AreEqual(0, spot.Pixels);
            Assert.IsTrue(double.IsNaN(spot.X) && double.IsNaN(spot.Y));
        }

        [TestMethod]
        public void TwoSpotsAreCountedAndTheLargerIsTheOneMeasured()
        {
            var image = Camera.Image(new[] { new[] { 15.0, 15.0 } }, radius: 1.5);
            var big = Camera.Image(new[] { new[] { 60.0, 40.0 } }, radius: 3.5);
            for (var i = 0; i < image.Length; i++) image[i] = Math.Max(image[i], big[i]);
            var spot = LedSpots.Measure(image, Camera.Width, Camera.Height, Camera.Stride, 60, 3);
            Assert.AreEqual(2, spot.Blobs);
            Assert.AreEqual(60.0, spot.X, 0.1);
            Assert.AreEqual(40.0, spot.Y, 0.1);
            Assert.IsTrue(spot.SecondPixels > 0 && spot.SecondPixels < spot.Pixels);
        }

        [TestMethod]
        public void ASpeckSmallerThanTheSmallestSpotIsNotCounted()
        {
            var image = Camera.Image(new double[0][]);
            image[10 * Camera.Stride + 10] = 250;
            image[10 * Camera.Stride + 11] = 250;
            Assert.AreEqual(0, LedSpots.Measure(image, Camera.Width, Camera.Height, Camera.Stride, 60, 3).Blobs);
            Assert.AreEqual(1, LedSpots.Measure(image, Camera.Width, Camera.Height, Camera.Stride, 60, 2).Blobs);
        }

        [TestMethod]
        public void ASpotAtTheImageEdgeIsFound()
        {
            var spot = LedSpots.Measure(Camera.Image(new[] { new[] { 0.0, 59.0 } }), Camera.Width, Camera.Height, Camera.Stride, 60, 3);
            Assert.AreEqual(1, spot.Blobs);
            Assert.IsTrue(spot.X < 2 && spot.Y > 57);
        }

        [TestMethod]
        public void AShortBufferOrAThresholdOfNoGreyLevelIsRefused()
        {
            Assert.ThrowsException<ArgumentException>(() => LedSpots.Measure(new byte[10], 80, 60, 84, 60, 3));
            Assert.ThrowsException<ArgumentException>(() => LedSpots.Measure(Camera.Image(new double[0][]), Camera.Width, Camera.Height, Camera.Stride, 255, 3));
        }
    }

    [TestClass]
    public class LedSweepRunTests
    {
        // Six LEDs on two tiles, each LED at its own place in the image.
        static readonly double[][] Places = { new[] { 10.0, 10.0 }, new[] { 20.0, 10.0 }, new[] { 30.0, 10.0 },
                                              new[] { 10.0, 40.0 }, new[] { 20.0, 40.0 }, new[] { 30.0, 40.0 } };

        static LedArena Arena(params object[] tiles)
        {
            var arena = new LedArena { LedCount = 6, Tiles = new Dictionary<string, LedTile>() };
            for (var i = 0; i < tiles.Length; i += 3)
                arena.Tiles[(string)tiles[i]] = new LedTile { FirstLed = (int)tiles[i + 1], LedCount = (int)tiles[i + 2] };
            return arena;
        }

        // A camera at a short exposure: a lit LED's spot rises 2 grey levels above the floor per step of the arena's brightness.
        static int Dim(int brightness) { return Math.Min(240, brightness * 2); }

        // Runs the search and the sweep as the rig would: each frame sent is shown at once (the arena's reply), at the
        // brightness in force (rig.yml's 10 until a frame sets its own), and the camera sees each lit LED at glow(brightness).
        static List<LedSweepStep> Sweep(LedSweepRun run, int missing = -1, Func<int, int> glow = null, bool hotPixel = false)
        {
            glow = glow ?? Dim;
            var all = new List<LedSweepStep>(run.Start());
            var count = run.Steps - 2;
            var lit = new bool[count]; // the first frame is every LED off
            var level = 10;
            run.Shown();
            var frames = 0;
            while (run.Running && frames++ < 1000)
            {
                var image = Camera.Image(Enumerable.Range(0, lit.Length).Where(i => lit[i] && i != missing).Select(i => Places[i]), brightness: glow(level));
                if (hotPixel) image[50 * Camera.Stride + 70] = 255;
                var steps = run.Frame(image, Camera.Width, Camera.Height, Camera.Stride);
                all.AddRange(steps);
                var sent = steps.FirstOrDefault(s => s.Frame != null);
                if (sent != null)
                {
                    lit = sent.Frame.On.Count == 0 ? new bool[count] : sent.Frame.On.ToArray();
                    if (sent.Frame.Brightness != 0) level = sent.Frame.Brightness;
                    run.Shown();
                }
            }
            return all;
        }

        // The sweep's own steps, from its first dark frame on.
        static List<LedSweepStep> SweepOnly(List<LedSweepStep> steps)
        {
            return steps.SkipWhile(s => s.Prompt == null || !s.Prompt.StartsWith("Step 1 of")).ToList();
        }

        [TestMethod]
        public void EachTileLedIsNamedAndTheRigModelsRulesAreKept()
        {
            CollectionAssert.AreEqual(new[] { "tile01", "tile01", "tile01", "tile02", "tile02", "" }, LedSweepRun.TilesOf(Arena("tile01", 0, 3, "tile02", 3, 2)));
            Assert.ThrowsException<ArgumentException>(() => LedSweepRun.TilesOf(Arena("tile01", 0, 3, "tile02", 2, 2)));
            Assert.ThrowsException<ArgumentException>(() => LedSweepRun.TilesOf(Arena("tile01", 4, 3)));
        }

        [TestMethod]
        public void ADarkFrameEachLedAloneThenADarkFrameEachMeasuredWhereTheCameraSawIt()
        {
            var run = new LedSweepRun(LedSweepRun.TilesOf(Arena("tile01", 0, 3, "tile02", 3, 3)), 2, 3, 40, 255, 255, 255);
            var steps = SweepOnly(Sweep(run));
            var frames = steps.Where(s => s.Frame != null).ToList();
            Assert.AreEqual(8, frames.Count);
            Assert.AreEqual(0, frames[0].Frame.On.Count, "the first frame is every LED off");
            Assert.AreEqual(0, frames[7].Frame.On.Count, "the last frame is every LED off");
            for (var led = 0; led < 6; led++)
                CollectionAssert.AreEqual(Enumerable.Range(0, 6).Select(i => i == led).ToArray(), frames[led + 1].Frame.On.ToArray());
            Assert.IsTrue(frames.All(f => f.Frame.Brightness == run.Brightness), "every sweep frame at the brightness found");
            var rows = steps.Where(s => s.Row != null).Select(s => s.Row).ToList();
            CollectionAssert.AreEqual(new[] { -1, 0, 1, 2, 3, 4, 5, -1 }, rows.Select(r => r.Led).ToArray());
            Assert.AreEqual(0, rows[0].Blobs);
            Assert.AreEqual(0, rows[7].Blobs);
            for (var led = 0; led < 6; led++)
            {
                Assert.AreEqual(1, rows[led + 1].Blobs);
                Assert.AreEqual(Places[led][0], rows[led + 1].X, 0.1);
                Assert.AreEqual(Places[led][1], rows[led + 1].Y, 0.1);
                Assert.AreEqual(Camera.Width, rows[led + 1].Width);
            }
            Assert.IsTrue(rows.All(r => r.Brightness == 32 && r.Threshold == run.Threshold), "every row carries the brightness and threshold");
            Assert.IsTrue(steps.Last().Done && steps.Last().Measured == 6);
            Assert.AreEqual(1, steps.Count(s => s.Done));
            Assert.AreEqual("Step 5 of 8: LED 3 on tile02", frames[4].Prompt);
            Assert.AreEqual("Step 1 of 8: Dark Frame, All LEDs Off", frames[0].Prompt);
            Assert.AreEqual(string.Format("Done: 6 LEDs Measured at Brightness 32, Threshold {0}", run.Threshold), steps.Last().Prompt);
        }

        [TestMethod]
        public void TheSearchTakesTheFirstBrightnessAtWhichEveryProbeIsSeenAndThresholdsHalfwayToTheWeakest()
        {
            var run = new LedSweepRun(LedSweepRun.TilesOf(Arena("tile01", 0, 3, "tile02", 3, 3)), 2, 3, 40, 255, 255, 255);
            CollectionAssert.AreEqual(new[] { 0, 3 }, run.Probes.ToArray(), "each tile's first LED");
            var steps = Sweep(run);
            var search = steps.TakeWhile(s => s.Prompt == null || !s.Prompt.StartsWith("Step 1 of")).ToList();
            Assert.AreEqual("Finding Brightness: Dark Frame, All LEDs Off", search[0].Prompt);
            Assert.AreEqual(0, search[0].Frame.On.Count);
            // 2 grey levels a step: LED 0 is too dim at 1 to 16 (peak at most 44 against the dark level plus 40), and seen at 32 with LED 3.
            var rows = search.Where(s => s.SearchRow != null).Select(s => s.SearchRow).ToList();
            CollectionAssert.AreEqual(new[] { 1, 2, 4, 8, 16, 32, 32 }, rows.Select(r => r.Brightness).ToArray());
            CollectionAssert.AreEqual(new[] { 0, 0, 0, 0, 0, 0, 3 }, rows.Select(r => r.Led).ToArray());
            Assert.IsTrue(rows.All(r => r.DarkLevel == run.DarkLevel) && run.DarkLevel >= 12 && run.DarkLevel <= 16, "dark level " + run.DarkLevel);
            Assert.IsTrue(rows[4].Peak < run.DarkLevel + 40 && rows[5].Peak >= run.DarkLevel + 40);
            Assert.AreEqual(32, run.Brightness);
            var weakest = Math.Min(rows[5].Peak, rows[6].Peak);
            Assert.AreEqual((int)Math.Round((run.DarkLevel + weakest) / 2.0, MidpointRounding.AwayFromZero), run.Threshold);
            var probe = search.First(s => s.Frame != null && s.Frame.Brightness == 16);
            Assert.AreEqual("Finding Brightness: 16 of 255, LED 0", probe.Prompt);
            CollectionAssert.AreEqual(new[] { true, false, false, false, false, false }, probe.Frame.On.ToArray(), "a probe alone");
        }

        [TestMethod]
        public void AHotPixelInTheDarkFrameIsNotTheDarkLevel()
        {
            var dark = Camera.Image(new double[0][]);
            dark[50 * Camera.Stride + 70] = 255;
            Assert.IsTrue(LedSweepRun.DarkLevelOf(dark, Camera.Width, Camera.Height, Camera.Stride, 3) <= 16);
            for (var dy = 0; dy < 2; dy++) for (var dx = 0; dx < 2; dx++) dark[(50 + dy) * Camera.Stride + 70 + dx] = 200;
            Assert.AreEqual(200, LedSweepRun.DarkLevelOf(dark, Camera.Width, Camera.Height, Camera.Stride, 3), "a spot of 4 pixels is light in the room");

            var run = new LedSweepRun(LedSweepRun.TilesOf(Arena("tile01", 0, 3, "tile02", 3, 3)), 1, 3, 40, 255, 255, 255);
            var rows = SweepOnly(Sweep(run, hotPixel: true)).Where(s => s.Row != null).Select(s => s.Row).ToList();
            Assert.IsTrue(run.DarkLevel <= 16 && run.Brightness == 32, "dark level " + run.DarkLevel + ", brightness " + run.Brightness);
            Assert.IsTrue(rows.Skip(1).Take(6).All(r => r.Blobs == 1));
        }

        [TestMethod]
        public void NoLedSeenAtFullBrightnessStopsTheRun()
        {
            var run = new LedSweepRun(LedSweepRun.TilesOf(Arena("tile01", 0, 3, "tile02", 3, 3)), 1, 3, 40, 255, 255, 255);
            var error = Assert.ThrowsException<InvalidOperationException>(() => Sweep(run, glow: b => 20));
            StringAssert.Contains(error.Message, "no LED even at full brightness");
            StringAssert.Contains(error.Message, "infrared filter");
        }

        [TestMethod]
        public void ProbesAreSpreadAlongTheStripAtMostFive()
        {
            var ten = new string[40];
            for (var i = 0; i < 40; i++) ten[i] = "tile" + (i / 4);
            CollectionAssert.AreEqual(new[] { 0, 8, 20, 28, 36 }, LedSweepRun.ProbesOf(ten), "first LEDs of tiles 0, 2, 5, 7 and 9");
            CollectionAssert.AreEqual(new[] { 0, 1, 3, 4, 5 }, LedSweepRun.ProbesOf(Enumerable.Repeat("", 6).ToArray()), "no tiles: evenly spaced LEDs");
            CollectionAssert.AreEqual(new[] { 0, 1 }, LedSweepRun.ProbesOf(new[] { "", "" }));
        }

        [TestMethod]
        public void SettleFramesAreSkippedAfterTheArenaSaysItShowedTheFrame()
        {
            var run = new LedSweepRun(new[] { "a" }, 3, 3, 40, 255, 255, 255);
            run.Start();
            var image = Camera.Image(new double[0][]);
            // Not shown yet: no frame counts, however many come.
            for (var i = 0; i < 10; i++) Assert.AreEqual(0, run.Frame(image, Camera.Width, Camera.Height, Camera.Stride).Count);
            run.Shown();
            for (var i = 0; i < 3; i++) Assert.AreEqual(0, run.Frame(image, Camera.Width, Camera.Height, Camera.Stride).Count, "settle frame " + i);
            var measured = run.Frame(image, Camera.Width, Camera.Height, Camera.Stride);
            Assert.AreEqual(1, measured[0].Frame.On.Count(on => on), "then the first probe");
            Assert.AreEqual(1, measured[0].Frame.Brightness);
            Assert.AreEqual("Finding Brightness: 1 of 255, LED 0", measured[0].Prompt);
        }

        [TestMethod]
        public void AnLedTheCameraDoesNotSeeIsARowWithNoSpot()
        {
            var run = new LedSweepRun(LedSweepRun.TilesOf(Arena("tile01", 0, 6)), 1, 3, 40, 255, 255, 255);
            var rows = Sweep(run, missing: 4).Where(s => s.Row != null).Select(s => s.Row).ToList();
            Assert.AreEqual(0, rows[5].Blobs);
            Assert.IsTrue(double.IsNaN(rows[5].X));
            Assert.AreEqual(1, rows[4].Blobs);
        }

        [TestMethod]
        public void StartingTwiceStartsOnce()
        {
            var run = new LedSweepRun(new[] { "a" }, 1, 3, 40, 255, 255, 255);
            Assert.AreEqual(1, run.Start().Count);
            Assert.AreEqual(0, run.Start().Count);
        }
    }
}
