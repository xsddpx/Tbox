using System.Text.Json;
using System.Text.Json.Serialization;

namespace Tbox.Core.Ssh;

// Wire decoding only. The caller must authenticate the control-plane response,
// then CompleteCheck enforces the receiving scope, source bindings and revision.
public static class SshSnapshotJson
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        AllowDuplicateProperties = false,
        MaxDepth = 8
    };

    public static SshSnapshot Read(string json) =>
        JsonSerializer.Deserialize<SshSnapshot>(json, Options) ?? throw new JsonException("Empty SSH snapshot.");
}
