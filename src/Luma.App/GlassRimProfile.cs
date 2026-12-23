namespace Luma.App;

// A shallow bevel, lit from above and below. Evaluate its own rounded contour
// instead of clipping a vertical gradient to a constant-width border.
internal static class GlassRimProfile
{
    private static double Smooth(double value)
    {
        value = Math.Clamp(value, 0, 1);
        return value * value * value * (value * (value * 6 - 15) + 10);
    }

    // A compact C2 shoulder blends the flat edge into the curved reflection.
    // Its small pre-roll spreads the change over the incoming straight edge
    // instead of changing the optical width exactly at the circle tangent.
    private static double Shoulder(double angle)
    {
        const double span = .5;
        if (angle <= -span) return 0;
        if (angle >= span) return angle;
        var t = (angle + span) / (2 * span);
        return 2 * span * Math.Pow(t, 4) * (t * t - 3 * t + 2.5);
    }

    // The contour has no samples between its two shoulders. Retain two rows
    // of transparent gutter for linear sampling, even on fractional DPI.
    public static int PackedHeight(int height, double radius, double scale) =>
        Math.Min(height, 2 * ((int)Math.Ceiling((Math.Clamp(radius, 0, height / (2 * scale)) + 10) * scale) + 2));

    public static byte[] Rasterize(int width, int height, double radius, double scale, double strength, bool dark=true, bool packEdges=false)
    {
        var rows = packEdges ? PackedHeight(height, radius, scale) : height;
        var pixels = new byte[checked(width * rows * 4)];
        var halfWidth = width / (2 * scale);
        var halfHeight = height / (2 * scale);
        radius = Math.Clamp(radius, 0, Math.Min(halfWidth, halfHeight));
        for (var row = 0; row < rows; row++)
        {
            var y = row < rows / 2 ? row : row + (height - rows);
            var py = (y + .5) / scale - halfHeight;
            if (Math.Abs(py) < halfHeight - radius - 10) continue;
            for (var x = 0; x < width; x++)
            {
                var px = (x + .5) / scale - halfWidth;
                if (Math.Abs(px) < halfWidth - radius - 10 && Math.Abs(py) < halfHeight - 10) continue;
                var qx = Math.Abs(px) - (halfWidth - radius);
                var qy = Math.Abs(py) - (halfHeight - radius);
                var ox = Math.Max(qx, 0);
                var oy = Math.Max(qy, 0);
                var length = Math.Sqrt(ox * ox + oy * oy);
                var distance = length + Math.Min(Math.Max(qx, qy), 0) - radius;
                if (distance > .5 / scale || distance < -10) continue;
                var nx = length > .0001 ? ox / length : qx > qy ? 1 : 0;
                var ny = length > .0001 ? oy / length : qx > qy ? 0 : 1;
                var depth = Math.Max(0, -distance);
                var turn = qx <= 0 && ny > 0
                    ? qx / Math.Max(1, radius - depth)
                    : Math.Atan2(nx, ny);
                var fade = 1 - Smooth(Shoulder(turn) / (Math.PI / 2));
                // Brightness and width decrease together. In particular, a
                // wider band must never make the two side tips appear brighter
                // than the preceding bend. Both taper to zero with zero slope.
                var spread = 1.75 * (.75 + .25 * fade);
                var bevel = Math.Exp(-depth * depth / (2 * spread * spread));
                var coverage = Math.Clamp(.5 - distance * scale, 0, 1);
                var light = (py < 0 ? .16 : .11) * .63 * fade;
                var white=strength*light*bevel*coverage*GlassMaterialProfile.Highlight;
                var shade=dark?0:strength*.11*Math.Exp(-Math.Pow((depth-.65)/.48,2)/2)*coverage;
                var alpha = (byte)Math.Clamp(Math.Round(255*(white+shade*(1-white))),0,255);
                var offset = (row * width + x) * 4;
                pixels[offset] = pixels[offset + 1] = pixels[offset + 2] = (byte)Math.Clamp(Math.Round(255*white),0,alpha);
                pixels[offset+3]=alpha;
            }
        }
        return pixels;
    }
}
