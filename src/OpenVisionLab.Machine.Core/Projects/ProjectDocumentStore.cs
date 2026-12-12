using System.Text.Json;
using System.Text.Json.Nodes;

namespace OpenVisionLab.Machine.Core.Projects;

public sealed class ProjectDocumentStore
{
    private static readonly Version CurrentSchemaVersion = Version.Parse(MachineProjectDocument.CurrentSchema);

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    };

    public string Save(MachineProjectDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var modifiedAt = DateTimeOffset.UtcNow;
        var json = SerializeForSave(document, modifiedAt);
        ApplySaveMetadata(document, modifiedAt);
        return json;
    }

    public string Serialize(MachineProjectDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return JsonSerializer.Serialize(document, Options);
    }

    public string SerializeForEvidence(MachineProjectDocument document)
    {
        var root = JsonNode.Parse(Serialize(document))?.AsObject()
            ?? throw new InvalidOperationException("Failed to serialize project evidence.");
        root.Remove("modifiedAt");
        return root.ToJsonString(Options);
    }

    /// <summary>
    /// Creates the saved-evidence payload from the same normalized projection
    /// that is written to disk, without mutating the live document.
    /// </summary>
    public string SerializeForSaveEvidence(MachineProjectDocument document)
    {
        var root = JsonNode.Parse(
                SerializeForSave(document, DateTimeOffset.UnixEpoch))?.AsObject()
            ?? throw new InvalidOperationException("Failed to serialize saved project evidence.");
        root.Remove("modifiedAt");
        return root.ToJsonString(Options);
    }

    public MachineProjectDocument Load(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        json = json.TrimStart('\uFEFF');
        RejectUnsupportedSchemaBeforeBinding(json);
        var doc = JsonSerializer.Deserialize<MachineProjectDocument>(json, Options)
                  ?? throw new ProjectDocumentLoadException(
                      ProjectDocumentLoadErrorCode.EmptyDocument,
                      "The project document is empty.");

        if (string.IsNullOrEmpty(doc.Schema))
        {
            doc.Schema = MachineProjectDocument.CurrentSchema;
        }

        if (!IsSupportedSchema(doc.Schema))
        {
            throw CreateUnsupportedSchemaException(doc.Schema);
        }

        doc.Simulation ??= new SimulationDefinition();
        doc.Simulation.TestScenarioAssertions ??= new List<TestScenarioAssertionDefinition>();
        doc.Stations ??= new List<MachineStationDefinition>();
        foreach (MachineStationDefinition? station in doc.Stations)
        {
            if (station is not null)
            {
                station.Units ??= new List<MachineUnitDefinition>();
            }
        }
        doc.Layouts ??= new List<Layouts.MachineLayoutDefinition>();
        doc.Axes ??= new List<Axes.VirtualAxisDefinition>();
        if (doc.MultiAxisCommissioningRecipe is not null)
        {
            doc.MultiAxisCommissioningRecipe.Targets ??= new List<MultiAxisCommissioningTargetDefinition>();
        }
        doc.Devices ??= new List<Devices.DeviceDefinition>();
        doc.Channels ??= new List<Channels.ChannelDefinition>();
        doc.Sequences ??= new List<Sequences.SequenceDefinition>();

        return doc;
    }

    // A newer file can contain enum values this build cannot bind; read its schema first so it is rejected as unsupported, not treated as corrupt.
    private static void RejectUnsupportedSchemaBeforeBinding(string json)
    {
        string? schema;
        try
        {
            using var probe = JsonDocument.Parse(json);
            schema = probe.RootElement.ValueKind == JsonValueKind.Object
                && probe.RootElement.TryGetProperty("schema", out var schemaElement)
                && schemaElement.ValueKind == JsonValueKind.String
                    ? schemaElement.GetString()
                    : null;
        }
        catch (JsonException)
        {
            // Malformed JSON keeps the typed deserializer's existing error below.
            return;
        }

        if (!string.IsNullOrEmpty(schema) && !IsSupportedSchema(schema))
        {
            throw CreateUnsupportedSchemaException(schema);
        }
    }

    private static bool IsSupportedSchema(string schema) =>
        Version.TryParse(schema, out var schemaVersion) && schemaVersion <= CurrentSchemaVersion;

    private static ProjectDocumentLoadException CreateUnsupportedSchemaException(string schema) =>
        new(
            ProjectDocumentLoadErrorCode.UnsupportedSchema,
            $"Unsupported machine project schema '{schema}'. " +
            $"The latest supported schema is '{MachineProjectDocument.CurrentSchema}'.",
            schema);

    /// <summary>
    /// Creates the canonical on-disk JSON payload without mutating the document.
    /// The file adapter applies the returned timestamp only after its atomic commit succeeds.
    /// </summary>
    public string SerializeForSave(MachineProjectDocument document, DateTimeOffset modifiedAt)
    {
        var root = JsonNode.Parse(Serialize(document))?.AsObject()
            ?? throw new InvalidOperationException("Failed to serialize project document.");
        root["schema"] = MachineProjectDocument.CurrentSchema;
        root["modifiedAt"] = modifiedAt;
        return root.ToJsonString(Options);
    }

    private static void ApplySaveMetadata(MachineProjectDocument document, DateTimeOffset modifiedAt)
    {
        document.Schema = MachineProjectDocument.CurrentSchema;
        document.ModifiedAt = modifiedAt;
    }
}
