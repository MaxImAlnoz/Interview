using System.Text.Json;

namespace InterviewForge.Application.Ai;

/// <summary>Serializes user controlled text as data; callers must place this value in a JSON data field, never concatenate it into instructions.</summary>
public static class UntrustedInput
{
    public static string ToJson(string? value) => JsonSerializer.Serialize(new { untrusted_user_data = value ?? string.Empty });

    public static string ToJson(object value) => JsonSerializer.Serialize(new { untrusted_data = value });
}
