using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace OpenVisionLab.Specimens;

/// <summary>Reads a local inspection pack. Only the index is loaded until a specimen is requested.</summary>
public sealed class SpecimenCatalog
{
    private const string Prefix = "field:";
    private const string RandomPrefix = "field-random:";
    private const string Manifest = "inspection-hashes.tsv";
    private const string ManifestHeader = "id\tsourceSha256\ttextureSha256\theightSha256\tmodelSha256\tvalidPixels"
        + "\tvertices\ttriangles\tmaximumRegistrationErrorMm";
    private const string Texture = "texture.png";
    private const string GrayRaster = "intensity.gray8";
    private const string HeightRaster = "height.f32";
    public const int RasterWidth = 512;
    public const int RasterHeight = 384;
    private const int PixelCount = RasterWidth * RasterHeight;
    private const string MissingPack = "The local specimen pack directory is unavailable.";
    private const string InvalidManifest = "The specimen list is invalid. Restore the specimen pack and try again.";
    private const string InvalidKey = "The selected specimen is unavailable. Choose a specimen from the library.";
    private const string MissingSpecimen = "The selected specimen files could not be read. Restore the specimen pack and try again.";
    private const string InvalidSpecimen = "The selected specimen data is invalid. Restore the specimen pack and try again.";

    private Dictionary<string, Entry> Entries { get; }
    public string Root { get; }
    public IReadOnlyList<string> Keys { get; }

    public SpecimenCatalog(string root)
    {
        Root = LocalPath(root);
        try
        {
            using var manifest = File.OpenText(CheckedPath(Root, Manifest));
            if (manifest.ReadLine() != ManifestHeader) throw new InvalidDataException(InvalidManifest);

            var entries = new Dictionary<string, Entry>(StringComparer.Ordinal);
            var keys = new List<string>();
            while (manifest.ReadLine() is { } line)
            {
                string[] fields = line.Split('\t');
                if (fields.Length != 9 || !TryGetSector(fields[0], out string sector)
                    || !IsHash(fields[1]) || !IsHash(fields[2]) || !IsHash(fields[3])
                    || !int.TryParse(fields[5], NumberStyles.None, CultureInfo.InvariantCulture, out int valid)
                    || valid <= 0 || valid > PixelCount)
                    throw new InvalidDataException(InvalidManifest);

                string key = Prefix + fields[0];
                if (!entries.TryAdd(key, new Entry(fields[0], sector, fields[1], fields[2], fields[3], valid)))
                    throw new InvalidDataException(InvalidManifest);
                keys.Add(key);
            }
            if (keys.Count == 0) throw new InvalidDataException(InvalidManifest);

            Entries = entries;
            Keys = keys.AsReadOnly();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new IOException(MissingPack);
        }
    }

    public static bool TryParseKey(string? key, out string sector, out int number)
    {
        sector = string.Empty;
        number = 0;
        return key is not null && key.StartsWith(Prefix, StringComparison.Ordinal)
            && TryGetSector(key[Prefix.Length..], out sector)
            && int.TryParse(key.AsSpan(key.IndexOf('-') + 1), NumberStyles.None, CultureInfo.InvariantCulture, out number);
    }

    public static bool TryParseRandom(string? key, out string sector)
    {
        sector = string.Empty;
        return key is not null && key.StartsWith(RandomPrefix, StringComparison.Ordinal)
            && TryGetSector(key[RandomPrefix.Length..] + "-001", out sector);
    }

    public static string RandomKey(string sector) =>
        TryParseRandom(RandomPrefix + sector, out _) ? RandomPrefix + sector : throw new ArgumentException(InvalidKey, nameof(sector));

    /// <summary>Identifies just the requested sample or the available choices for one industry, independent of location.</summary>
    public string FingerprintFor(string selection)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        if (TryParseRandom(selection, out string sector))
        {
            var choices = Entries.Values.Where(entry => entry.Sector == sector).OrderBy(entry => entry.Id, StringComparer.Ordinal).ToArray();
            if (choices.Length == 0) throw new InvalidDataException(InvalidKey);
            foreach (var entry in choices) Append(entry);
        }
        else Append(Resolve(selection));
        return Convert.ToHexString(hash.GetHashAndReset());

        void Append(Entry entry)
        {
            var line = FormattableString.Invariant($"{entry.Id}\t{entry.SourceHash.ToUpperInvariant()}\t{entry.TextureHash.ToUpperInvariant()}\t{entry.HeightHash.ToUpperInvariant()}\t{entry.ValidPixels}\n");
            hash.AppendData(Encoding.ASCII.GetBytes(line));
        }
    }

    public SpecimenShuffle CreateShuffle(string sector, Random? random = null)
    {
        var choices = Keys.Where(key => Entries[key].Sector == sector).ToArray();
        if (choices.Length == 0) throw new ArgumentException(InvalidKey, nameof(sector));
        return new SpecimenShuffle(choices, random ?? Random.Shared);
    }

    public IndustrialSampleData Load(string key)
    {
        Entry entry = Resolve(key);
        try
        {
            string directory = SpecimenDirectory(Root, entry);
            using var metadataFile = File.OpenRead(CheckedPath(directory, "metadata.json"));
            using var metadata = JsonDocument.Parse(metadataFile);
            JsonElement item = metadata.RootElement;
            if (item.GetProperty("sampleId").GetString() != entry.Id || item.GetProperty("sector").GetString() != entry.Sector
                || item.GetProperty("width").GetInt32() != RasterWidth || item.GetProperty("height").GetInt32() != RasterHeight
                || item.GetProperty("heightUnit").GetString() != "mm" || item.GetProperty("valid").GetInt32() != entry.ValidPixels
                || !SameHash(item.GetProperty("source").GetProperty("sha256").GetString(), entry.SourceHash))
                throw new InvalidDataException(InvalidSpecimen);

            JsonElement rect = item.GetProperty("activeRectangle");
            if (rect.GetArrayLength() != 4) throw new InvalidDataException(InvalidSpecimen);
            int x = rect[0].GetInt32(), y = rect[1].GetInt32(), width = rect[2].GetInt32(), height = rect[3].GetInt32();
            if (x < 0 || y < 0 || width <= 0 || height <= 0 || x > RasterWidth - width || y > RasterHeight - height)
                throw new InvalidDataException(InvalidSpecimen);

            bool measured = item.GetProperty("measured").GetBoolean();
            JsonElement hashes = item.GetProperty("sha256");
            if (!SameHash(hashes.GetProperty(Texture).GetString(), entry.TextureHash)
                || !SameHash(hashes.GetProperty(HeightRaster).GetString(), entry.HeightHash))
                throw new InvalidDataException(InvalidSpecimen);

            using var texture = File.OpenRead(CheckedPath(directory, Texture));
            if (!SameHash(Convert.ToHexString(SHA256.HashData(texture)), entry.TextureHash))
                throw new InvalidDataException(InvalidSpecimen);

            byte[] gray = ReadRaster(directory, GrayRaster, PixelCount, hashes.GetProperty(GrayRaster).GetString());
            byte[] heightBytes = ReadRaster(directory, HeightRaster, PixelCount * sizeof(float), entry.HeightHash);
            var heights = new float[PixelCount];
            int valid = 0;
            for (int i = 0; i < heights.Length; i++)
            {
                float value = BinaryPrimitives.ReadSingleLittleEndian(heightBytes.AsSpan(i * sizeof(float)));
                heights[i] = value;
                if (float.IsNaN(value)) continue;
                int row = i / RasterWidth, column = i % RasterWidth;
                if (!float.IsFinite(value) || row < y || row >= y + height || column < x || column >= x + width)
                    throw new InvalidDataException(InvalidSpecimen);
                valid++;
            }
            if (valid != entry.ValidPixels) throw new InvalidDataException(InvalidSpecimen);

            return new IndustrialSampleData(key, x, y, width, height, gray, heights, measured);
        }
        catch (Exception error) when (error is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            throw new InvalidDataException(InvalidSpecimen);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new IOException(MissingSpecimen);
        }
    }

    public string TexturePath(string key)
    {
        Entry entry = Resolve(key);
        try
        {
            string directory = SpecimenDirectory(Root, entry);
            return CheckedPath(directory, Texture);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new IOException(MissingSpecimen);
        }
    }

    public static string LocalPath(string path)
    {
        if (!Path.IsPathFullyQualified(path) || path.StartsWith("\\\\", StringComparison.Ordinal)
            || path.StartsWith("//", StringComparison.Ordinal) || path.Any(char.IsControl))
            throw new InvalidDataException(MissingPack);
        try
        {
            return Path.GetFullPath(path);
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or IOException)
        {
            throw new InvalidDataException(MissingPack);
        }
    }

    private Entry Resolve(string key) =>
        key is not null && Entries.TryGetValue(key, out var entry) ? entry : throw new InvalidDataException(InvalidKey);

    private static string SpecimenDirectory(string root, Entry entry)
    {
        string data = CheckedPath(root, "data", FileAttributes.Directory);
        string sector = CheckedPath(data, entry.Sector, FileAttributes.Directory);
        return CheckedPath(sector, entry.Id, FileAttributes.Directory);
    }

    private static bool TryGetSector(string id, out string sector)
    {
        sector = string.Empty;
        int separator = id.IndexOf('-');
        if (separator <= 0) return false;
        string candidate = id[..separator];
        if (candidate is "aux" or "con" or "nul" or "prn" || candidate.Any(letter => letter is < 'a' or > 'z')) return false;

        ReadOnlySpan<char> number = id.AsSpan(separator + 1);
        if (!number.SequenceEqual("1000") && (number.Length != 3 || number.SequenceEqual("000")
            || !int.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out _))) return false;
        sector = candidate;
        return true;
    }

    private static string CheckedPath(string directory, string name, FileAttributes type = 0)
    {
        string path = Path.Combine(directory, name);
        FileAttributes attributes = File.GetAttributes(path);
        if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != type)
            throw new InvalidDataException("The specimen pack contains an unsupported path. Restore the specimen pack and try again.");
        return path;
    }

    private static byte[] ReadRaster(string directory, string name, int length, string? expectedHash)
    {
        using var stream = File.OpenRead(CheckedPath(directory, name));
        if (stream.Length != length) throw new InvalidDataException(InvalidSpecimen);
        var bytes = new byte[length];
        stream.ReadExactly(bytes);
        if (!SameHash(Convert.ToHexString(SHA256.HashData(bytes)), expectedHash))
            throw new InvalidDataException(InvalidSpecimen);
        return bytes;
    }

    private static bool IsHash(string hash) => hash.Length == 64 && hash.All(Uri.IsHexDigit);

    private static bool SameHash(string? first, string? second) => string.Equals(first, second, StringComparison.OrdinalIgnoreCase);

    private sealed record Entry(string Id, string Sector, string SourceHash, string TextureHash, string HeightHash, int ValidPixels);

}

/// <summary>Registered 512 by 384 intensity and height rasters with the active area and depth provenance.</summary>
public sealed record IndustrialSampleData(string Key, int X, int Y, int Width, int Height, byte[] Gray, float[] Heights, bool Measured);
