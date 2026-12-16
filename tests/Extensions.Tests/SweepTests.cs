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

        // Runs the sweep as the rig would: each frame sent is shown at once (the arena's reply) and the camera sees it.
        static List<LedSweepStep> Sweep(LedSweepRun run, int settle, int missing = -1)
        {
            var all = new List<LedSweepStep>(run.Start());
            var count = run.Steps - 2;
            var lit = new bool[count]; // the first frame is every LED off
            run.Shown();
            var frames = 0;
            while (run.Running && frames++ < 1000)
            {
                var image = Camera.Image(Enumerable.Range(0, lit.Length).Where(i => lit[i] && i != missing).Select(i => Places[i]));
                var steps = run.Frame(image, Camera.Width, Camera.Height, Camera.Stride);
                all.AddRange(steps);
                var sent = steps.FirstOrDefault(s => s.Frame != null);
                if (sent != null)
                {
                    lit = sent.Frame.On.Count == 0 ? new bool[count] : sent.Frame.On.ToArray();
                    run.Shown();
                }
            }
            return all;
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
            var run = new LedSweepRun(LedSweepRun.TilesOf(Arena("tile01", 0, 3, "tile02", 3, 3)), 60, 2, 3, 255, 255, 255);
            var steps = Sweep(run, 2);
            var frames = steps.Where(s => s.Frame != null).ToList();
            Assert.AreEqual(8, frames.Count);
            Assert.AreEqual(0, frames[0].Frame.On.Count, "the first frame is every LED off");
            Assert.AreEqual(0, frames[7].Frame.On.Count, "the last frame is every LED off");
            for (var led = 0; led < 6; led++)
                CollectionAssert.AreEqual(Enumerable.Range(0, 6).Select(i => i == led).ToArray(), frames[led + 1].Frame.On.ToArray());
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
            Assert.IsTrue(steps.Last().Done && steps.Last().Measured == 6);
            Assert.AreEqual(1, steps.Count(s => s.Done));
            Assert.AreEqual("Step 5 of 8: LED 3 on tile02", frames[4].Prompt);
            Assert.AreEqual("Step 1 of 8: Dark Frame, All LEDs Off", frames[0].Prompt);
        }

        [TestMethod]
        public void SettleFramesAreSkippedAfterTheArenaSaysItShowedTheFrame()
        {
            var run = new LedSweepRun(new[] { "a" }, 60, 3, 3, 255, 255, 255);
            run.Start();
            var image = Camera.Image(new double[0][]);
            // Not shown yet: no frame counts, however many come.
            for (var i = 0; i < 10; i++) Assert.AreEqual(0, run.Frame(image, Camera.Width, Camera.Height, Camera.Stride).Count);
            run.Shown();
            for (var i = 0; i < 3; i++) Assert.AreEqual(0, run.Frame(image, Camera.Width, Camera.Height, Camera.Stride).Count, "settle frame " + i);
            var measured = run.Frame(image, Camera.Width, Camera.Height, Camera.Stride);
            Assert.AreEqual(-1, measured[0].Row.Led);
            Assert.AreEqual(1, measured[1].Frame.On.Count(on => on), "then the LED");
        }

        [TestMethod]
        public void AnLedTheCameraDoesNotSeeIsARowWithNoSpot()
        {
            var run = new LedSweepRun(LedSweepRun.TilesOf(Arena("tile01", 0, 6)), 60, 1, 3, 255, 255, 255);
            var rows = Sweep(run, 1, missing: 4).Where(s => s.Row != null).Select(s => s.Row).ToList();
            Assert.AreEqual(0, rows[5].Blobs);
            Assert.IsTrue(double.IsNaN(rows[5].X));
            Assert.AreEqual(1, rows[4].Blobs);
        }

        [TestMethod]
        public void StartingTwiceStartsOnce()
        {
            var run = new LedSweepRun(new[] { "a" }, 60, 1, 3, 255, 255, 255);
            Assert.AreEqual(1, run.Start().Count);
            Assert.AreEqual(0, run.Start().Count);
        }
    }
}
