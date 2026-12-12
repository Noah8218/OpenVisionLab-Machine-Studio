using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using OpenVisionLab.Machine.Core.Projects;

namespace OpenVisionLab.MachineStudio.ViewModel;

internal static class ProjectRunInput
{
    internal static string Compute(string producer, MachineProjectDocument document)
    {
        var json = JsonNode.Parse(new ProjectDocumentStore().Serialize(document))!.AsObject();
        json.Remove("revision");
        json.Remove("history");
        json.Remove("modifiedAt");
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{producer}\n{json.ToJsonString()}")));
    }
}
