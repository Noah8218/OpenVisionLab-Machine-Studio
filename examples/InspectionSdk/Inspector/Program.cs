using System.Security.Cryptography;
using System.Text.Json;
using OpenVisionLab.Machine.Examples.MeanInspection;

if (args.Length != 5
    || !Guid.TryParse(args[0], out var transaction) || transaction == Guid.Empty
    || !Guid.TryParse(args[1], out var request) || request == Guid.Empty
    || !int.TryParse(args[2], out var width) || width <= 0
    || !int.TryParse(args[3], out var height) || height <= 0
    || (long)width * height > 16 * 1024 * 1024
    || !byte.TryParse(args[4], out var threshold))
{
    Console.Error.WriteLine("Usage: MeanInspector <transaction> <request> <width> <height> <threshold> < frame.raw");
    return 2;
}

using var input = Console.OpenStandardInput();
byte[] pixels = new byte[width * height];
if (input.ReadAtLeast(pixels, pixels.Length, throwOnEndOfStream: false) != pixels.Length || input.ReadByte() != -1)
{
    Console.Error.WriteLine("Expected exactly width × height Mono8 bytes.");
    return 1;
}

double mean = pixels.Average(pixel => (double)pixel);
var reply = new InspectionReply(
    transaction, request, Guid.NewGuid(), Guid.NewGuid(), Convert.ToHexString(SHA256.HashData(pixels)),
    width, height, threshold, mean, mean >= threshold ? "OK" : "NG");
JsonSerializer.Serialize(Console.OpenStandardOutput(), reply);
return 0;
