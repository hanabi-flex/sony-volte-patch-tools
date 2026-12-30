using System.Globalization;
using System.Text.Json;

namespace SonyVoLTE.Core.Profile;

public enum PatchChannel
{
    Stable,
    Lab,
}

/// <summary><c>patches list</c>의 태그 하나.</summary>
public sealed record PatchTag(string Tag, string Version, string Commit)
{
    /// <summary>태그 이름이 채널을 정한다. 설정의 채널과 받아 둔 프로필의 채널은 다를 수 있다.</summary>
    public PatchChannel Channel => ChannelOf(Tag);

    public string ShortCommit => Shorten(Commit);

    public static PatchChannel ChannelOf(string tag) =>
        tag.EndsWith("-LAB", StringComparison.Ordinal) ? PatchChannel.Lab : PatchChannel.Stable;

    public static string Shorten(string commit) => commit[..Math.Min(7, commit.Length)];

    /// <summary>목록이 약속한 형식이 아니면 null.</summary>
    public static IReadOnlyList<PatchTag>? ListFromJson(JsonElement data)
    {
        if (data.ValueKind != JsonValueKind.Object
            || !data.TryGetProperty("tags", out var tags)
            || tags.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        return
        [
            .. from tag in tags.EnumerateArray()
               let name = tag.Text("tag")
               let commit = tag.Text("commit")
               where name is not null && commit is not null
               select new PatchTag(name, tag.Text("displayVersion") ?? name, commit),
        ];
    }
}

internal static class JsonValues
{
    public static string? Text(this JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object
            && parent.TryGetProperty(name, out var value)
            && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    public static int? Number(this JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object
            && parent.TryGetProperty(name, out var value)
            && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number)
            ? number
            : null;

    public static bool? Flag(this JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var value)
            ? value.ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                _ => null,
            }
            : null;

    public static DateTimeOffset? Time(this JsonElement parent, string name) =>
        DateTimeOffset.TryParse(parent.Text(name), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var time)
            ? time
            : null;
}
