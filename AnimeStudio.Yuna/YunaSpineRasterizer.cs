using Spine;

namespace AnimeStudio.Yuna;

// Reuses the player's pixel/vertex buffers. No per-triangle images, brushes or GPU readbacks.
internal static class YunaSpineRasterizer
{
    private static float Edge(float ax, float ay, float bx, float by, float x, float y) => (bx - ax) * (y - ay) - (by - ay) * (x - ax);
    private static bool TopLeft(float ax, float ay, float bx, float by) => by < ay || by == ay && bx > ax;
    private static byte Byte(float value) => (byte)Math.Clamp((int)(value * 255 + .5f), 0, 255);

    public static void Triangle(byte[] output, int width, int height, float[] xy, float[] uv, int a, int b, int c, YunaImage image, YunaSpinePlayer.Tint tint, BlendMode blend)
    {
        a *= 2; b *= 2; c *= 2;
        float ax = xy[a], ay = xy[a + 1], bx = xy[b], by = xy[b + 1], cx = xy[c], cy = xy[c + 1];
        float area = Edge(ax, ay, bx, by, cx, cy);
        if (!float.IsFinite(area) || Math.Abs(area) < .00001f) return;
        if (area < 0) { (b, c) = (c, b); (bx, cx) = (cx, bx); (by, cy) = (cy, by); area = -area; }
        int left = (int)Math.Clamp(Math.Ceiling(Math.Min(ax, Math.Min(bx, cx)) - .5f), 0, width);
        int right = (int)Math.Clamp(Math.Floor(Math.Max(ax, Math.Max(bx, cx)) - .5f), -1, width - 1);
        int top = (int)Math.Clamp(Math.Ceiling(Math.Min(ay, Math.Min(by, cy)) - .5f), 0, height);
        int bottom = (int)Math.Clamp(Math.Floor(Math.Max(ay, Math.Max(by, cy)) - .5f), -1, height - 1);
        if (right < left || bottom < top) return;
        bool tl0 = TopLeft(bx, by, cx, cy), tl1 = TopLeft(cx, cy, ax, ay), tl2 = TopLeft(ax, ay, bx, by);
        float inv = 1 / area;
        float e0x = by - cy, e1x = cy - ay, e2x = ay - by;
        float e0y = cx - bx, e1y = ax - cx, e2y = bx - ax;
        float row0 = Edge(bx, by, cx, cy, left + .5f, top + .5f), row1 = Edge(cx, cy, ax, ay, left + .5f, top + .5f), row2 = Edge(ax, ay, bx, by, left + .5f, top + .5f);
        float au = uv[a], av = uv[a + 1], bu = uv[b], bv = uv[b + 1], cu = uv[c], cv = uv[c + 1];
        float du = (e0x * au + e1x * bu + e2x * cu) * inv, dv = (e0x * av + e1x * bv + e2x * cv) * inv;
        var source = image.Bgra; int tw = image.Width, th = image.Height;
        const float unit = 1f / 255;
        for (int y = top; y <= bottom; y++, row0 += e0y, row1 += e1y, row2 += e2y)
        {
            float e0 = row0, e1 = row1, e2 = row2;
            float u = (e0 * au + e1 * bu + e2 * cu) * inv, v = (e0 * av + e1 * bv + e2 * cv) * inv;
            int target = (y * width + left) * 4;
            for (int x = left; x <= right; x++, target += 4, e0 += e0x, e1 += e1x, e2 += e2x, u += du, v += dv)
            {
                if (!(e0 > 0 || e0 == 0 && tl0) || !(e1 > 0 || e1 == 0 && tl1) || !(e2 > 0 || e2 == 0 && tl2)) continue;
                float sx = Math.Clamp(u * tw - .5f, 0, tw - 1), sy = Math.Clamp(v * th - .5f, 0, th - 1);
                if (!float.IsFinite(sx) || !float.IsFinite(sy)) continue;
                int ix = (int)sx, iy = (int)sy, nx = Math.Min(ix + 1, tw - 1), ny = Math.Min(iy + 1, th - 1);
                float fx = sx - ix, fy = sy - iy;
                int p00 = (iy * tw + ix) * 4, p10 = (iy * tw + nx) * 4, p01 = (ny * tw + ix) * 4, p11 = (ny * tw + nx) * 4;
                float w00 = (1 - fx) * (1 - fy) * unit, w10 = fx * (1 - fy) * unit, w01 = (1 - fx) * fy * unit, w11 = fx * fy * unit;
                float alpha = (source[p00 + 3] * w00 + source[p10 + 3] * w10 + source[p01 + 3] * w01 + source[p11 + 3] * w11) * tint.A;
                if (alpha < .0001f) continue;
                float r = source[p00 + 2] * w00 + source[p10 + 2] * w10 + source[p01 + 2] * w01 + source[p11 + 2] * w11;
                float g = source[p00 + 1] * w00 + source[p10 + 1] * w10 + source[p01 + 1] * w01 + source[p11 + 1] * w11;
                float blue = source[p00] * w00 + source[p10] * w10 + source[p01] * w01 + source[p11] * w11;
                r = (r * tint.R + (1 - r) * tint.R2) * alpha; g = (g * tint.G + (1 - g) * tint.G2) * alpha; blue = (blue * tint.B + (1 - blue) * tint.B2) * alpha;
                float dr = output[target + 2] * unit, dg = output[target + 1] * unit, db = output[target] * unit;
                switch (blend)
                {
                    case BlendMode.Additive: r += dr; g += dg; blue += db; break;
                    case BlendMode.Multiply: r = r * dr + dr * (1 - alpha); g = g * dg + dg * (1 - alpha); blue = blue * db + db * (1 - alpha); break;
                    case BlendMode.Screen: r += dr * (1 - r); g += dg * (1 - g); blue += db * (1 - blue); break;
                    default: r += dr * (1 - alpha); g += dg * (1 - alpha); blue += db * (1 - alpha); break;
                }
                output[target] = Byte(blue); output[target + 1] = Byte(g); output[target + 2] = Byte(r);
            }
        }
    }
}
