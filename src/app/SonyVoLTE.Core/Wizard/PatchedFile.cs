using System.Globalization;
using System.Text.Json;
using SonyVoLTE.Core.Engine;

namespace SonyVoLTE.Core.Wizard;

/// <summary>기기의 <c>Download</c> 폴더에 있는 패치한 파일(V03-03 '기기에서 가져오기').</summary>
/// <param name="ModifiedAt">기기에 적힌 수정 시각. 읽지 못했으면 null이다.</param>
public sealed record PatchedFile(string Name, DateTimeOffset? ModifiedAt, long Bytes)
{
    /// <summary>이번에 변환한 이미지를 패치했다. 비교하지 못했으면 null이다.</summary>
    public bool? StockMatch { get; init; }

    /// <summary>폴더에 있던 파일의 수. 마치지 않은 파일은 세지 않는다.</summary>
    public int Count { get; init; }

    /// <summary>사용자가 목록에서 골랐다(<c>V03-03-027</c>).</summary>
    public bool IsSelected { get; init; }

    /// <summary><c>files pull-patched</c>가 가져온 파일.</summary>
    public static PatchedFile FromResult(EngineResult result, string path, bool isSelected) =>
        (FromJson(result.Data) ?? new PatchedFile(Path.GetFileName(path), null, 0)) with
        {
            StockMatch = result.DataFlag("stockMatch"),
            Count = result.DataValue("count") is { ValueKind: JsonValueKind.Number } count && count.TryGetInt32(out var value) ? value : 0,
            IsSelected = isSelected,
        };

    /// <summary>하나로 정하지 못했을 때 고를 파일. 최근 것부터다.</summary>
    public static IReadOnlyList<PatchedFile> ListFromResult(EngineResult result) =>
        result.DataValue("candidates") is { ValueKind: JsonValueKind.Array } files
            ? [.. files.EnumerateArray().Select(FromJson).OfType<PatchedFile>()]
            : [];

    private static PatchedFile? FromJson(JsonElement file)
    {
        if (file.ValueKind != JsonValueKind.Object
            || !file.TryGetProperty("name", out var name)
            || name.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        var time = file.TryGetProperty("modifiedAt", out var modified)
            && modified.ValueKind == JsonValueKind.String
            && DateTimeOffset.TryParse(modified.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed)
                ? parsed
                : (DateTimeOffset?)null;
        var bytes = file.TryGetProperty("bytes", out var size) && size.ValueKind == JsonValueKind.Number && size.TryGetInt64(out var length)
            ? length
            : 0;
        return new PatchedFile(name.GetString()!, time, bytes);
    }
}
