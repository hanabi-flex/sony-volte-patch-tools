using System.Text.Json;
using SonyVoLTE.Core.Controls;
using SonyVoLTE.Core.Engine;

namespace SonyVoLTE.Core.Tools;

/// <summary>수동 업데이트 준비를 누른 때의 폴더와 옵션.</summary>
public sealed record PrepareOptions(string Folder)
{
    private static readonly string[] KeepDataPatterns = ["*.ta", "userdata*.sin"];
    private static readonly string[] ModemPatterns = ["modem*.sin"];
    private static readonly string[] DspPatterns = ["dsp*.sin"];

    public bool KeepData { get; init; }

    public bool ExcludeModem { get; init; }

    public bool ExcludeDsp { get; init; }

    public bool Newflasher { get; init; }

    /// <summary>모뎀 정리. 결과 화면의 안내도 이 값으로 고른다.</summary>
    public bool KeepOnly { get; init; }

    /// <summary>앞서 실패한 newflasher 준비만 다시 한다.</summary>
    public bool IsNewflasherRetry { get; init; }

    public string[] ToArguments()
    {
        List<string> arguments = [$"--folder={Folder}"];
        if (!IsNewflasherRetry)
        {
            if (KeepData)
            {
                arguments.Add("--keep-data");
            }

            if (ExcludeModem || ExcludeDsp)
            {
                arguments.Add("--exclude=" + string.Join(',', new[] { ExcludeModem ? "modem" : null, ExcludeDsp ? "dsp" : null }.OfType<string>()));
            }

            if (KeepOnly)
            {
                arguments.Add("--keep-only=modem,dsp");
            }
        }

        if (Newflasher)
        {
            arguments.Add("--newflasher");
        }

        return [.. arguments];
    }

    /// <summary>실행 전 확인의 내용(V05-01 '폴더 검사와 삭제 규칙').</summary>
    /// <param name="plan"><c>plan firmware prepare-update</c>의 결과.</param>
    public ConfirmRequest ToRequest(EngineResult plan)
    {
        List<ConfirmField> fields = [new("tools.update.confirm.folder", Folder)];
        var newflasher = new ConfirmField("tools.update.confirm.newflasher", new Message("tools.update.confirm.newflasher.value"));
        if (Newflasher && !KeepOnly && !Rows(plan, "deletes").Any())
        {
            // 지우는 파일이 없다. 옵션을 체크했어도 맞는 파일이 없으면 같다.
            return new ConfirmRequest("tools.update.confirm.newflasher.title", "tools.update.button.prepare")
            {
                Fields = [.. fields, newflasher],
                IsPrimaryDefault = true,
            };
        }

        if (KeepOnly)
        {
            fields.Add(new("tools.update.confirm.keeponly.keep", Rows(plan, "keeps")
                .Select(object (row) => Count("tools.update.confirm.keeponly.keep.value", Text(row, "pattern"), Number(row, "count")))
                .ToArray()));
            fields.Add(new("tools.update.confirm.keeponly.delete", new Message(
                "tools.update.confirm.keeponly.delete.value",
                new Dictionary<string, object> { ["files"] = Number(plan.Data, "deleteFiles"), ["dirs"] = Number(plan.Data, "deleteDirs") })));
        }
        else
        {
            var deletes = Rows(plan, "deletes").CountBy(row => Text(row, "pattern")).ToDictionary();
            object[] rows =
            [
                .. new[] { (KeepData, KeepDataPatterns), (ExcludeModem, ModemPatterns), (ExcludeDsp, DspPatterns) }
                    .Where(option => option.Item1)
                    .Select(object (option) => option.Item2
                        .Select(object (pattern) => Count("tools.update.confirm.delete.value", pattern, deletes.GetValueOrDefault(pattern)))
                        .ToArray()),
            ];
            if (rows.Length > 0)
            {
                fields.Add(new("tools.update.confirm.delete", rows) { IsList = true });
            }
        }

        if (Newflasher)
        {
            fields.Add(newflasher);
        }

        return KeepOnly
            ? new ConfirmRequest("tools.update.confirm.keeponly.title", "tools.update.confirm.keeponly.ok")
            {
                Fields = fields,
                Notes =
                [
                    new(new Message("tools.update.confirm.keeponly.warn"), IsCaution: true),
                    new(new Message("tools.update.confirm.keeponly.reset")),
                    new(new Message("tools.update.confirm.keeponly.fixed")),
                ],
            }
            : new ConfirmRequest("tools.update.confirm.title", "tools.update.confirm.ok")
            {
                Fields = fields,
                Notes = [new(new Message("tools.update.confirm.warn"), IsCaution: true)],
            };
    }

    internal static Message Count(string key, string pattern, int count) =>
        new(key, new Dictionary<string, object> { ["pattern"] = pattern, ["count"] = count });

    internal static IEnumerable<JsonElement> Rows(EngineResult result, string name) =>
        result.DataValue(name) is { ValueKind: JsonValueKind.Array } rows
            ? rows.EnumerateArray().Where(row => row.ValueKind == JsonValueKind.Object)
            : [];

    internal static string Text(JsonElement row, string name) =>
        row.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : string.Empty;

    internal static int Number(JsonElement row, string name) =>
        row.ValueKind == JsonValueKind.Object && row.TryGetProperty(name, out var value) && value.TryGetInt32(out var number) ? number : 0;
}
