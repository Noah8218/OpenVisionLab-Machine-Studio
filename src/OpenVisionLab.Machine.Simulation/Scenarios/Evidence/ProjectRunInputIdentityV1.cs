using System.Security.Cryptography;
using System.Text;

namespace OpenVisionLab.Machine.Simulation.Scenarios;

/// <summary>Binds the producer's effective-input digest to the original run evidence.</summary>
public sealed record ProjectRunInputIdentityV1(string InputSha256, string BindingSha256)
{
    public static ProjectRunInputIdentityV1 Create(string inputSha256, string projectId, string evidenceHash) =>
        new(inputSha256, Bind(inputSha256, projectId, evidenceHash));

    public bool IsValid(string projectId, string evidenceHash) =>
        InputSha256 is { Length: 64 }
        && InputSha256.All(Uri.IsHexDigit)
        && string.Equals(BindingSha256, Bind(InputSha256, projectId, evidenceHash), StringComparison.Ordinal);

    private static string Bind(string inputSha256, string projectId, string evidenceHash) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            $"OpenVisionLab.ProjectRunInput.V1\n{inputSha256}\n{evidenceHash}\n{projectId}")));
}
