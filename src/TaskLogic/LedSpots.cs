using System;
using System.Collections.Generic;

namespace CoenQcCalibrateLedMap
{
    /// <summary>
    /// What one grey camera frame shows above a threshold: how many separate lit spots, and the largest one's size,
    /// brightest grey level and centre. The raw measurement of one LED (or of the dark frame); app-rig-control's Python
    /// makes the map from it.
    /// </summary>
    public class LedSpot
    {
        /// <summary>Separate lit spots (8-connected pixels above the threshold), each at least the smallest size.</summary>
        public int Blobs { get; set; }

        /// <summary>The largest spot's pixels; 0 with none.</summary>
        public int Pixels { get; set; }

        /// <summary>The largest spot's brightest grey level, 0 to 255; 0 with none.</summary>
        public int Peak { get; set; }

        /// <summary>The largest spot's centre across the image in pixels from its left edge, each pixel weighted by its grey level above the threshold; NaN with none.</summary>
        public double X { get; set; }

        /// <summary>The largest spot's centre down the image in pixels from its top edge, weighted as X; NaN with none.</summary>
        public double Y { get; set; }

        /// <summary>The second largest spot's pixels; 0 with fewer than two.</summary>
        public int SecondPixels { get; set; }
    }

    /// <summary>
    /// The image maths of the sweep: the lit spots in one 8-bit grey image, found with no OpenCV call, so it is tested
    /// on synthetic images (tests\Extensions.Tests).
    /// </summary>
    public static class LedSpots
    {
        /// <summary>
        /// The spots in a grey image given as its bytes, row by row, <paramref name="stride"/> bytes from one row's
        /// start to the next: each run of 8-connected pixels brighter than <paramref name="threshold"/> with at least
        /// <paramref name="minPixels"/> pixels (smaller ones are noise and are not counted).
        /// </summary>
        public static LedSpot Measure(byte[] pixels, int width, int height, int stride, int threshold, int minPixels)
        {
            if (pixels == null) throw new ArgumentNullException("pixels");
            if (width <= 0 || height <= 0 || stride < width || pixels.Length < (long)stride * (height - 1) + width)
                throw new ArgumentException(string.Format("an image of {0} x {1} pixels, {2} bytes a row, needs more than the {3} bytes given", width, height, stride, pixels.Length));
            if (threshold < 0 || threshold > 254) throw new ArgumentException("the threshold is a grey level from 0 to 254, not " + threshold);
            var spot = new LedSpot { X = double.NaN, Y = double.NaN };
            var seen = new bool[width * height];
            var stack = new Stack<int>();
            double bestWeight = -1;
            for (var start = 0; start < width * height; start++)
            {
                if (seen[start] || pixels[start / width * stride + start % width] <= threshold) continue;
                int count = 0, peak = 0;
                double weight = 0, sumX = 0, sumY = 0;
                seen[start] = true;
                stack.Push(start);
                while (stack.Count > 0)
                {
                    var at = stack.Pop();
                    int x = at % width, y = at / width;
                    int value = pixels[y * stride + x];
                    double w = value - threshold;
                    count++;
                    weight += w;
                    sumX += w * x;
                    sumY += w * y;
                    if (value > peak) peak = value;
                    for (var dy = -1; dy <= 1; dy++)
                    {
                        var ny = y + dy;
                        if (ny < 0 || ny >= height) continue;
                        for (var dx = -1; dx <= 1; dx++)
                        {
                            var nx = x + dx;
                            if (nx < 0 || nx >= width) continue;
                            var next = ny * width + nx;
                            if (seen[next] || pixels[ny * stride + nx] <= threshold) continue;
                            seen[next] = true;
                            stack.Push(next);
                        }
                    }
                }
                if (count < minPixels) continue;
                spot.Blobs++;
                if (count > spot.Pixels || (count == spot.Pixels && weight > bestWeight))
                {
                    spot.SecondPixels = spot.Pixels;
                    spot.Pixels = count;
                    spot.Peak = peak;
                    spot.X = sumX / weight;
                    spot.Y = sumY / weight;
                    bestWeight = weight;
                }
                else if (count > spot.SecondPixels)
                {
                    spot.SecondPixels = count;
                }
            }
            return spot;
        }
    }
}
