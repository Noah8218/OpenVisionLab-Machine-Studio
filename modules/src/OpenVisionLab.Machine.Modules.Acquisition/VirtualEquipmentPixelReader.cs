using OpenVisionLab.Machine.Simulation.Camera;

namespace OpenVisionLab.Machine.Modules.Acquisition;

/// <summary>Local virtual-equipment reader: one bright rectangular part, or the disclosed fixed 5x7 marking alphabet.</summary>
internal sealed class VirtualEquipmentPixelReader : ICameraPixelReader
{
    public string SupportedAlphabet => "A-Z 0-9 - (5x7, 1-24)";

    // ponytail: exact virtual glyphs, not general document OCR; use an independently qualified reader for other fonts.
    private static readonly Dictionary<char, string> Glyphs = new()
    {
        ['A'] = "01110/10001/10001/11111/10001/10001/10001",
        ['B'] = "11110/10001/10001/11110/10001/10001/11110",
        ['C'] = "01111/10000/10000/10000/10000/10000/01111",
        ['D'] = "11110/10001/10001/10001/10001/10001/11110",
        ['E'] = "11111/10000/10000/11110/10000/10000/11111",
        ['F'] = "11111/10000/10000/11110/10000/10000/10000",
        ['G'] = "01111/10000/10000/10111/10001/10001/01110",
        ['H'] = "10001/10001/10001/11111/10001/10001/10001",
        ['I'] = "11111/00100/00100/00100/00100/00100/11111",
        ['J'] = "00111/00010/00010/00010/10010/10010/01100",
        ['K'] = "10001/10010/10100/11000/10100/10010/10001",
        ['L'] = "10000/10000/10000/10000/10000/10000/11111",
        ['M'] = "10001/11011/10101/10101/10001/10001/10001",
        ['N'] = "10001/11001/10101/10011/10001/10001/10001",
        ['O'] = "01110/10001/10001/10001/10001/10001/01110",
        ['P'] = "11110/10001/10001/11110/10000/10000/10000",
        ['Q'] = "01110/10001/10001/10001/10101/10010/01101",
        ['R'] = "11110/10001/10001/11110/10100/10010/10001",
        ['S'] = "01111/10000/10000/01110/00001/00001/11110",
        ['T'] = "11111/00100/00100/00100/00100/00100/00100",
        ['U'] = "10001/10001/10001/10001/10001/10001/01110",
        ['V'] = "10001/10001/10001/10001/10001/01010/00100",
        ['W'] = "10001/10001/10001/10101/10101/10101/01010",
        ['X'] = "10001/10001/01010/00100/01010/10001/10001",
        ['Y'] = "10001/10001/01010/00100/00100/00100/00100",
        ['Z'] = "11111/00001/00010/00100/01000/10000/11111",
        ['0'] = "01110/10001/10011/10101/11001/10001/01110",
        ['1'] = "00100/01100/00100/00100/00100/00100/01110",
        ['2'] = "01110/10001/00001/00010/00100/01000/11111",
        ['3'] = "11110/00001/00001/01110/00001/00001/11110",
        ['4'] = "00010/00110/01010/10010/11111/00010/00010",
        ['5'] = "11111/10000/10000/11110/00001/00001/11110",
        ['6'] = "01110/10000/10000/11110/10001/10001/01110",
        ['7'] = "11111/00001/00010/00100/01000/01000/01000",
        ['8'] = "01110/10001/10001/01110/10001/10001/01110",
        ['9'] = "01110/10001/10001/01111/00001/00001/01110",
        ['-'] = "00000/00000/00000/11111/00000/00000/00000"
    };

    public PixelMarkRaster? RenderMark(string text, int blurRadius = 0)
    {
        if (text.Length is < 1 or > 24 || text.Any(character => !Glyphs.ContainsKey(character)) || blurRadius is < 0 or > 4) return null;
        int width = 6 + text.Length * 12, height = 22;
        var pixels = new byte[width * height];
        Array.Fill(pixels, (byte)255);
        for (int index = 0; index < text.Length; index++)
        {
            string glyph = Glyphs[text[index]].Replace("/", "");
            for (int row = 0; row < 7; row++)
            for (int column = 0; column < 5; column++)
            for (int dy = 0; dy < 2; dy++)
            for (int dx = 0; dx < 2; dx++)
                pixels[(4 + row * 2 + dy) * width + 4 + index * 12 + column * 2 + dx] = glyph[row * 5 + column] == '1' ? (byte)0 : (byte)255;
        }
        if (blurRadius > 0)
        {
            var sharp = (byte[])pixels.Clone();
            for (int row = 0; row < height; row++)
            for (int column = 0; column < width; column++)
            {
                int sum = 0, count = 0;
                for (int y = Math.Max(0, row - blurRadius); y <= Math.Min(height - 1, row + blurRadius); y++)
                for (int x = Math.Max(0, column - blurRadius); x <= Math.Min(width - 1, column + blurRadius); x++)
                { sum += sharp[y * width + x]; count++; }
                pixels[row * width + column] = (byte)(sum / count);
            }
        }
        return new(width, height, pixels);
    }

    public PixelTextReading ReadText(ReadOnlySpan<byte> gray8, int width, int height)
    {
        if (height != 22 || width < 18 || (width - 6) % 12 != 0 || (width - 6) / 12 > 24 || gray8.Length != width * height)
            return new(null, "UnsupportedMarkGeometry");
        int count = (width - 6) / 12;
        var result = new char[count];
        for (int index = 0; index < count; index++)
        {
            var bits = new char[35];
            for (int row = 0; row < 7; row++)
            for (int column = 0; column < 5; column++)
            {
                int start = (4 + row * 2) * width + 4 + index * 12 + column * 2;
                byte pixel = gray8[start];
                if (pixel is not (0 or 255) || gray8[start + 1] != pixel || gray8[start + width] != pixel || gray8[start + width + 1] != pixel)
                    return new(null, "DamagedOrBlurredMark");
                bits[row * 5 + column] = pixel == 0 ? '1' : '0';
            }
            string pattern = new(bits);
            char character = Glyphs.FirstOrDefault(pair => pair.Value.Replace("/", "") == pattern).Key;
            if (character == '\0') return new(null, "UnrecognizedGlyph");
            result[index] = character;
        }
        // Reject extra ink in margins/gaps rather than silently dropping it.
        for (int row = 0; row < height; row++)
        for (int column = 0; column < width; column++)
        {
            int relative = column - 4;
            bool cell = row is >= 4 and < 18 && relative >= 0 && relative / 12 < count && relative % 12 < 10;
            if (!cell && gray8[row * width + column] != 255) return new(null, "MarkOutsideReadArea");
        }
        return new(new string(result));
    }

    public PixelPoseReading ReadPose(ReadOnlySpan<byte> gray8, int width, int height, double pitchX, double pitchY)
    {
        if (width < 5 || height < 5 || width > 4096 || height > 4096 || gray8.Length != width * height
            || !double.IsFinite(pitchX) || pitchX <= 0 || !double.IsFinite(pitchY) || pitchY <= 0)
            return new(null, null, "InvalidGray8Calibration");
        byte minimum = 255, maximum = 0;
        foreach (byte value in gray8) { minimum = Math.Min(minimum, value); maximum = Math.Max(maximum, value); }
        if (maximum - minimum < 40) return new(null, null, "InsufficientContrast");
        double threshold = minimum + (maximum - minimum) * .15;
        double sumX = 0, sumY = 0, xx = 0, yy = 0, xy = 0;
        int count = 0;
        for (int row = 0; row < height; row++)
        for (int column = 0; column < width; column++)
        {
            if (gray8[row * width + column] <= threshold) continue;
            if (row == 0 || column == 0 || row == height - 1 || column == width - 1) return new(null, null, "ClippedProduct");
            double x = (column + .5 - width * .5) * pitchX, y = (row + .5 - height * .5) * pitchY;
            sumX += x; sumY += y; xx += x * x; yy += y * y; xy += x * y; count++;
        }
        if (count < 25) return new(null, null, "InsufficientProductPixels");
        double centerX = sumX / count, centerY = sumY / count;
        xx = xx / count - centerX * centerX; yy = yy / count - centerY * centerY; xy = xy / count - centerX * centerY;
        double anisotropy = Math.Sqrt((xx - yy) * (xx - yy) + 4 * xy * xy);
        if (anisotropy < (xx + yy) * .2) return new(null, null, "AmbiguousProductOrientation");
        double angle = .5 * Math.Atan2(2 * xy, xx - yy);
        double cos = Math.Cos(angle), sin = Math.Sin(angle), minU = double.PositiveInfinity, minV = minU, maxU = -minU, maxV = -minU;
        for (int row = 0; row < height; row++)
        for (int column = 0; column < width; column++)
        {
            if (gray8[row * width + column] <= threshold) continue;
            double x = (column + .5 - width * .5) * pitchX - centerX, y = (row + .5 - height * .5) * pitchY - centerY;
            double u = x * cos + y * sin, v = -x * sin + y * cos;
            minU = Math.Min(minU, u); maxU = Math.Max(maxU, u); minV = Math.Min(minV, v); maxV = Math.Max(maxV, v);
        }
        double fill = count * pitchX * pitchY / ((maxU - minU + pitchX) * (maxV - minV + pitchY));
        if (fill < .85 || fill > 1.05) return new(null, null, "UnsupportedProductShape");
        return new(centerX, angle * 180 / Math.PI);
    }
}
