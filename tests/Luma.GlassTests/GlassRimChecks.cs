using Luma.App;
using System.Diagnostics;

internal static class GlassRimChecks
{
    public static List<object> Run()
    {
        var report = new List<object>();
        foreach (var scale in new[] { 1d, 1.25, 1.5, 2, 3, 4 })
        foreach (var shape in new[] { ((double)NavigationDockGeometry.Width, (double)NavigationDockGeometry.Height, (double)NavigationDockGeometry.Radius, 1d), ((double)NavigationDockGeometry.LensWidth, (double)NavigationDockGeometry.LensHeight, (double)NavigationDockGeometry.LensRadius, .45), (98d, 48d, 24d, 1d) })
        {
            var width = (int)Math.Ceiling(shape.Item1 * scale);
            var height = (int)Math.Ceiling(shape.Item2 * scale);
            var pixels = GlassRimProfile.Rasterize(width, height, shape.Item3, scale, shape.Item4);
            double Alpha(double x, double y)
            {
                x = Math.Clamp(x * scale - .5, 0, width - 1);
                y = Math.Clamp(y * scale - .5, 0, height - 1);
                var x0 = (int)x; var y0 = (int)y;
                var x1 = Math.Min(x0 + 1, width - 1); var y1 = Math.Min(y0 + 1, height - 1);
                var u = x - x0; var v = y - y0;
                return (pixels[(y0 * width + x0) * 4 + 3] * (1 - u) + pixels[(y0 * width + x1) * 4 + 3] * u) * (1 - v)
                    + (pixels[(y1 * width + x0) * 4 + 3] * (1 - u) + pixels[(y1 * width + x1) * 4 + 3] * u) * v;
            }
            // Follow the actual contour. The midpoint must disappear smoothly,
            // with no brighter tips or seams where straight edges turn.
            var radius = shape.Item3; var depth = 1.2;
            var minimum = double.MaxValue; var maximumStep = 0d; var prior = double.NaN;
            for (var i = 0; i <= 360; i++)
            {
                var angle = Math.PI * i / 360;
                var x = radius - (radius - depth) * Math.Sin(angle);
                var y = height / scale / 2 - (radius - depth) * Math.Cos(angle);
                var value = Alpha(x, y);
                minimum = Math.Min(minimum, value);
                if (!double.IsNaN(prior)) maximumStep = Math.Max(maximumStep, Math.Abs(value - prior));
                if (Math.Abs(value - Alpha(width / scale - x, y)) > .01)
                    throw new Exception("Glass bevel left/right reflection is asymmetric");
                prior = value;
            }
            var sideAlpha = Alpha(depth, height / scale / 2);
            if (sideAlpha > .1 || maximumStep > 2)
                throw new Exception($"Glass contour has a lit tip or a hard transition at {scale}x: side={sideAlpha}, step={maximumStep}");
            var maximumEnergyRise = 0d;
            foreach (var direction in new[] { -1, 1 })
            {
                var previousEnergy = double.MaxValue;
                for (var i = 0; i <= 180; i++)
                {
                    var angle = Math.PI / 2 * i / 180;
                    var energy = 0d;
                    for (var d = .75; d <= 6; d += .25)
                    {
                        var x = radius - (radius - d) * Math.Sin(angle);
                        var y = height / scale / 2 + direction * (radius - d) * Math.Cos(angle);
                        energy += Alpha(x, y) * .25;
                    }
                    maximumEnergyRise = Math.Max(maximumEnergyRise, energy - previousEnergy);
                    previousEnergy = energy;
                }
            }
            if (maximumEnergyRise > 1)
                throw new Exception($"Glass side grows brighter than its incoming bend: {maximumEnergyRise}");
            var top = Alpha(width / scale / 2, depth);
            for (var i = 0; i <= 100; i++)
            {
                var x = radius * 1.6 + (width / scale - radius * 3.2) * i / 100;
                if (Math.Abs(Alpha(x, depth) - top) > .01)
                    throw new Exception("Glass bevel long edge contains a seam");
            }
            prior = top;
            for (var i = 1; i <= 40; i++)
            {
                var value = Alpha(width / scale / 2, depth + i * .2);
                if (value > prior + .01) throw new Exception("Glass bevel inward fade contains a bright ridge");
                prior = value;
            }
            if (prior > .1) throw new Exception("Glass bevel inward fade is cut off while still visible");
            var timer = Stopwatch.StartNew();
            for (var i = 0; i < 30; i++) _ = GlassRimProfile.Rasterize(width, height, radius, scale, shape.Item4);
            timer.Stop();
            report.Add(new { width = shape.Item1, height = shape.Item2, scale, sideAlpha, maximumEnergyRise, maximumAdjacentAlphaStep = maximumStep, averageRasterMilliseconds = timer.Elapsed.TotalMilliseconds / 30 });
        }
        foreach (var scale in new[] { 1d, 1.25, 1.5, 1.75, 2, 3, 4 })
        foreach (var shape in new[] { (980,760,28d), (1040,520,28d), (656,843,26d), (379,301,24.5), (91,47,23.5) })
        foreach (var dark in new[] { false, true })
        {
            var width = (int)Math.Ceiling(shape.Item1 * scale);
            var height = (int)Math.Ceiling(shape.Item2 * scale);
            var rows = GlassRimProfile.PackedHeight(height, shape.Item3, scale);
            var full = GlassRimProfile.Rasterize(width, height, shape.Item3, scale, .9, dark);
            var packed = GlassRimProfile.Rasterize(width, height, shape.Item3, scale, .9, dark, packEdges:true);
            var split = width * (rows / 2) * 4;
            var skipped = (height - rows) * width * 4;
            if (packed.Length != rows * width * 4 || packed.Length * 2 > 16*1024*1024 ||
                !full.AsSpan(0,split).SequenceEqual(packed.AsSpan(0,split)) ||
                !full.AsSpan(split+skipped).SequenceEqual(packed.AsSpan(split)) ||
                full.AsSpan(split,skipped).IndexOfAnyExcept((byte)0) >= 0)
                throw new Exception($"Packed rim mismatch at {width}x{height}, {scale}x, dark={dark}");
        }
        return report;
    }
}
