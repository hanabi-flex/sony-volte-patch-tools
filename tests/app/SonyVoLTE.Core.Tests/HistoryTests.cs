using SonyVoLTE.Core.Controls;
using SonyVoLTE.Core.Engine;
using SonyVoLTE.Core.History;
using SonyVoLTE.Core.Wizard;

namespace SonyVoLTE.Core.Tests;

[TestClass]
public class HistoryTests
{
    private const string Flash = "fastboot flash init_boot_b \"init_boot_X-FLASH-ALL-C93B.img\"";

    // 날짜 묶음은 PC의 시간대로 나누므로 시각도 그 시간대로 만든다.
    private static readonly DateTimeOffset Now = new(new DateTime(2026, 12, 19, 15, 34, 5));

    private readonly PageFixture _app = new();
    private readonly List<(string Source, string Target)> _saved = [];
    private object[] _records =
    [
        Record("root", "root", new DateTime(2026, 12, 18, 21, 5, 0), "done"),
        Record("deps", "deps.install", new DateTime(2026, 12, 16, 9, 0, 0), "action-needed"),
        Record("ok", "unroot", new DateTime(2026, 12, 19, 15, 30, 12), "done"),
        Record("part", "unroot", new DateTime(2026, 12, 19, 15, 12, 40), "partial"),
        Record("run", "unroot", new DateTime(2026, 12, 19, 15, 33, 0), null),
    ];

    private bool _canSave = true;

    [TestInitialize]
    public void Prepare()
    {
        _app.Answer("history list", session => session.Result(0, data: new { records = _records, unreadable = 1 }));
        _app.Answer("history show", session => session.Result(0, data: Entry(session.Arguments[^1])));
        _app.Script("history export", ExportAsync);
    }

    [TestCleanup]
    public void CleanUp() => _app.Dispose();

    [ScreenTestMethod]
    public async Task Entering_lists_records_by_day_and_opens_the_latest()
    {
        var release = _app.Hold("history list");
        var page = Create();
        var entering = page.EnterAsync(null);

        Assert.IsTrue(page.IsListLoading && page.IsRingShown);
        Assert.IsFalse(page.IsEmptyShown || page.IsReadErrorShown || page.HasRecords);
        Assert.AreEqual(EngineTaskKind.None, page.RunningKind);
        Assert.AreEqual(HistoryScreen.S001, page.CurrentScreen);
        AssertBar(page, null, "로그 내보내기", isEnabled: false);

        release.SetResult();
        await entering;

        Assert.IsFalse(page.IsRingShown);
        CollectionAssert.AreEqual(new[] { "오늘", "어제", "2026.12.16" }, page.GroupedRecords.Select(group => group.Key).ToArray());
        CollectionAssert.AreEqual(new[] { true, false, false }, page.GroupedRecords.Select(group => group.IsFirst).ToArray());
        CollectionAssert.AreEqual(new[] { "ok", "part", "root", "deps" }, Items(page).Select(item => item.Id).ToArray());
        Assert.AreEqual("기록 4건", page.CountText);
        var first = Items(page)[0];
        Assert.AreEqual("VoLTE 패치 · 언루팅", first.Name);
        Assert.AreEqual("15:30 · 완료", first.MetaStart + first.Result + first.MetaEnd);
        Assert.AreEqual("VoLTE 패치 · 언루팅, 2026.12.19 15:30, 완료", first.AccessibleName);
        Assert.AreEqual(first, page.SelectedRecord);
        Assert.IsTrue(page.IsDetailShown && page.CanSelectRecord);
        AssertBar(page, null, "로그 내보내기", isEnabled: true);
        Assert.AreEqual("history show --json ok", _app.CallsOf("history show").Single());
    }

    [ScreenTestMethod]
    public async Task A_finished_record_shows_its_fields_and_steps()
    {
        var page = await EnterAsync();
        var detail = page.Detail!;

        Assert.AreEqual("VoLTE 패치 · 언루팅", detail.TaskName);
        Assert.AreEqual("2026.12.19 15:30", detail.StartedText);
        Assert.IsNull(detail.ErrorKind);
        CollectionAssert.AreEqual(
            new[]
            {
                "결과=완료", "시작=2026.12.19 15:30:12", "소요 시간=1분 42초", "실행 위치=VoLTE 패치",
                "기기=Xperia 1 VI · QV71••••A2 · 69.1.A.2.78", "버전=앱 1.0-beta1 · 엔진 1.0-beta1",
                "파티션=init_boot", "파일=init_boot_X-FLASH-ALL-C93B.img",
            },
            detail.Fields.Select(field => $"{field.Name}={field.Value}").ToArray());
        CollectionAssert.AreEqual(
            new[] { "기기", "버전" }, detail.Fields.Where(field => field.IsWide).Select(field => field.Name).ToArray());
        Assert.AreEqual(HistoryMark.Done, detail.Fields[0].Mark);
        CollectionAssert.AreEqual(
            new[] { "Fastboot 모드로 재부팅 완료 Checked", "init_boot_a 기록 완료 Checked", "init_boot_b 기록 완료 Checked" },
            Steps(detail));
    }

    [ScreenTestMethod]
    [DataRow("failed", 1, StatusCardKind.Failed, "init_boot_b 기록 단계에서 실패했습니다", "1 (실패)")]
    [DataRow("failed", 5, StatusCardKind.Failed, "init_boot_b 기록 단계에서 실패했습니다", "5 (실패)")]
    [DataRow("partial", 2, StatusCardKind.Warning, "일부 항목만 적용되었습니다", "2 (일부 적용)")]
    [DataRow("action-needed", 3, StatusCardKind.Warning, "사용자 조작이 필요해 멈췄습니다", "3 (사용자 조작 필요)")]
    [DataRow("cancelled", 4, StatusCardKind.Neutral, "사용자가 작업을 취소했습니다", "4 (취소)")]
    [DataRow("cancelled", 0, StatusCardKind.Neutral, "사용자가 작업을 취소했습니다", null)]
    [DataRow("interrupted", null, StatusCardKind.Warning, "앱이나 PC가 꺼져 작업이 끝나지 않았습니다", null)]
    public async Task An_unfinished_record_shows_the_error_first(
        string outcome, int? exitCode, StatusCardKind kind, string title, string? exitText)
    {
        _records = [Record("x", "unroot", new DateTime(2026, 12, 19, 15, 0, 0), outcome)];
        _app.Answer("history show", session => session.Result(0, data: Entry("x", exitCode)));
        var page = await EnterAsync();
        var detail = page.Detail!;

        Assert.AreEqual(HistoryScreen.S003, page.CurrentScreen);
        Assert.AreEqual(kind, detail.ErrorKind);
        Assert.AreEqual(title, detail.ErrorTitle);
        Assert.AreEqual("init_boot_a에는 기록했으나 init_boot_b 기록 중 오류가 발생했습니다.", detail.ErrorBody);
        Assert.AreEqual(exitText, detail.ExitCodeText);
        Assert.AreEqual(Flash, detail.Command);
        CollectionAssert.AreEqual(
            new[] { LogLevel.Normal, LogLevel.Error }, detail.OutputLines.Select(line => line.Level).ToArray());
        AssertBar(page, null, "로그 내보내기", isEnabled: true);
    }

    /// <summary>이전 버전의 기록에만 있는 회차, .NET SDK 5.0과 UnSIN도 그대로 읽는다.</summary>
    [ScreenTestMethod]
    public async Task Missing_values_of_an_interrupted_record_are_left_out()
    {
        _records = [Record("x", "adv.efs", new DateTime(2026, 12, 19, 15, 0, 0), "interrupted")];
        _app.Answer("history show", session => session.Result(0, data: new
        {
            formatVersion = 1, id = "x", task = "adv.efs", source = "adv", startedAt = Now, endedAt = (string?)null,
            outcome = "interrupted", exitCode = (int?)null, device = (object?)null, error = (object?)null,
            inputs = new { sim1 = "SKT/sim1/", sim2 = (string?)null, round = 2, items = new[] { "deps.item.adb.name", "deps.item.dotnet.name", "deps.item.unsin.name" } },
            backup = new { state = "off" },
            steps = new object[]
            {
                new { id = "1", nameKey = "common.step.diag.open", status = "done" },
                new { id = "2", nameKey = "common.step.efs.upload", args = new { slot = 1 }, status = "started" },
                new { id = "3", nameKey = "common.step.efs.upload", args = new { slot = 2 }, status = "unknown" },
                new { id = "4", nameKey = "common.step.diag.close", status = "usercheck" },
            },
        }));
        var detail = (await EnterAsync()).Detail!;

        Assert.AreEqual(string.Empty, detail.ErrorBody);
        Assert.IsNull(detail.ExitCodeText);
        Assert.IsNull(detail.Command);
        Assert.IsEmpty(detail.OutputLines);
        CollectionAssert.AreEqual(
            new[] { "결과", "시작", "실행 위치", "SIM 1", "설치 항목" }, detail.Fields.Select(field => field.Name).ToArray());
        Assert.AreEqual("ADB (Android Debug Bridge), .NET SDK 5.0, UnSIN", detail.Fields[^1].Value);
        CollectionAssert.AreEqual(
            new[]
            {
                "모뎀 데이터 백업 건너뜀 None", "진단 포트 개방 완료 Checked", "SIM 1 업로드 미확인 Unknown",
                "SIM 2 업로드 적용 여부 알 수 없음 Warning", "진단 포트 설정 되돌리기 사용자 확인 필요 Info",
            },
            Steps(detail));
    }

    [ScreenTestMethod]
    public async Task Pixel_ims_tasks_are_named_by_where_they_ran()
    {
        _records =
        [
            Record("a", "efs.pixelims", new DateTime(2026, 12, 19, 15, 0, 0), "done"),
            Record("b", "tools.pixelims", new DateTime(2026, 12, 19, 14, 0, 0), "done"),
        ];
        var page = await EnterAsync();

        CollectionAssert.AreEqual(
            new[] { "VoLTE 패치 · Pixel IMS 설정", "기타 도구 · Pixel IMS 설정" }, Items(page).Select(item => item.Name).ToArray());
    }

    [ScreenTestMethod]
    public async Task Names_from_a_newer_engine_are_shown_as_saved()
    {
        _records =
        [
            Record("a", "future.task", new DateTime(2026, 12, 19, 15, 0, 0), "done"),
            Record("b", "cli", new DateTime(2026, 12, 19, 14, 0, 0), "done", new { command = "device reboot" }),
        ];
        var page = await EnterAsync();

        CollectionAssert.AreEqual(new[] { "future.task", "CLI · device reboot" }, Items(page).Select(item => item.Name).ToArray());
    }

    [ScreenTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task An_unreadable_record_can_not_be_exported(bool isNewer)
    {
        _app.Answer("history show", session =>
        {
            if (isNewer)
            {
                session.Result(0, data: Entry("ok", format: 2));
            }
            else
            {
                session.Result(1, "history-unreadable");
            }
        });
        var page = await EnterAsync();

        Assert.AreEqual(HistoryScreen.S001, page.CurrentScreen);
        Assert.IsTrue(page.IsDetailErrorShown);
        Assert.IsFalse(page.IsDetailShown || page.IsRingShown);
        AssertBar(page, null, "로그 내보내기", isEnabled: false);

        Prepare();
        await page.SelectAsync(Items(page)[1]);
        Assert.IsFalse(page.IsDetailErrorShown);
        Assert.AreEqual(HistoryScreen.S003, page.CurrentScreen);
    }

    [ScreenTestMethod]
    public async Task Only_the_last_choice_is_shown()
    {
        var page = await EnterAsync();
        _app.Hold("history show");
        var first = page.SelectAsync(Items(page)[1]);
        Assert.IsTrue(page.IsDetailLoading);
        Assert.IsNull(page.Detail);
        Assert.IsFalse(page.OpenExportCommand.CanExecute(null));
        Prepare();
        await page.SelectAsync(Items(page)[2]);
        await first;

        Assert.AreEqual("VoLTE 패치 · 루팅", page.Detail!.TaskName);
        Assert.AreEqual("root", page.SelectedRecord!.Id);
        Assert.IsFalse(page.IsDetailLoading);
        Assert.IsEmpty(_app.Asked);
    }

    [ScreenTestMethod]
    public async Task No_records_leaves_only_main()
    {
        _records = [];
        var page = await EnterAsync();

        Assert.AreEqual(HistoryScreen.S002, page.CurrentScreen);
        Assert.IsTrue(page.IsEmptyShown);
        Assert.IsFalse(page.IsReadErrorShown);
        AssertBar(page, null, "로그 내보내기", isEnabled: false);
        await page.MainCommand.ExecuteAsync(null);
        Assert.IsEmpty(_app.Asked);
        Assert.AreEqual((AppPage.Home, null), _app.Opened.Single());
    }

    [ScreenTestMethod]
    public async Task An_unreadable_folder_can_be_tried_again()
    {
        _app.Answer("history list", session => session.Result(1, "history-unreadable", args: new { cause = "folder" }));
        var page = await EnterAsync();
        Assert.AreEqual(HistoryScreen.S002, page.CurrentScreen);
        Assert.IsTrue(page.IsReadErrorShown);
        Assert.IsFalse(page.IsEmptyShown);
        AssertBar(page, null, "다시 시도", isEnabled: true);

        Prepare();
        var release = _app.Hold("history list");
        var retrying = page.RetryCommand.ExecuteAsync(null);
        Assert.AreEqual(EngineTaskKind.Read, page.RunningKind);
        Assert.IsTrue(page.IsRingShown && page.IsRetrying);
        Assert.IsFalse(page.RetryCommand.CanExecute(null));

        _app.Confirm = () => Task.FromResult(false);
        await page.MainCommand.ExecuteAsync(null);
        Assert.AreEqual(LeaveTarget.Home, _app.Asked.Single());
        Assert.IsEmpty(_app.Opened);

        release.SetResult();
        await retrying;
        Assert.AreEqual(HistoryScreen.S001, page.CurrentScreen);
        Assert.IsTrue(page.IsDetailShown);
    }

    [ScreenTestMethod]
    [DataRow("history list")]
    [DataRow("history show")]
    public async Task Leaving_cancels_automatic_queries_without_asking(string command)
    {
        _app.Hold(command);
        var page = Create();
        var entering = page.EnterAsync(null);
        await PageFixture.WaitForAsync(() => _app.CallsOf(command).Count == 1);
        await page.MainCommand.ExecuteAsync(null);
        await entering;

        Assert.IsEmpty(_app.Asked);
        Assert.AreEqual((AppPage.Home, null), _app.Opened.Single());
        Assert.IsFalse(page.MainCommand.CanExecute(null));
    }

    [ScreenTestMethod]
    public async Task Coming_back_to_the_window_reads_again_and_keeps_the_choice()
    {
        var page = await EnterAsync();
        await page.SelectAsync(Items(page)[1]);
        _records = [Record("new", "efs", new DateTime(2026, 12, 19, 15, 33, 0), "done"), .. _records];
        var release = _app.Hold("history list");
        _app.Return();

        Assert.IsTrue(page.IsDetailShown);
        Assert.IsFalse(page.IsRingShown);
        Assert.IsTrue(page.OpenExportCommand.CanExecute(null));
        release.SetResult();
        await PageFixture.WaitForAsync(() => Items(page).Length == 5);

        Assert.AreEqual("part", page.SelectedRecord!.Id);
        Assert.AreEqual(HistoryScreen.S003, page.CurrentScreen);
        Assert.HasCount(2, _app.CallsOf("history show"));
    }

    [ScreenTestMethod]
    public async Task Exporting_shows_the_file_of_the_engine_and_copies_it()
    {
        var page = await EnterAsync();
        await page.SelectAsync(Items(page)[1]);
        var release = _app.Hold("history export");
        var opening = page.OpenExportCommand.ExecuteAsync(null);

        Assert.AreEqual(HistoryScreen.S004, page.CurrentScreen);
        Assert.AreEqual(HistoryScreen.S003, page.ExportOrigin);
        Assert.IsTrue(page.IncludeEnv && page.IsPreviewLoading);
        Assert.IsFalse(page.CanSelectRecord);
        Assert.AreEqual("VoLTE 패치 · 언루팅", page.ExportSubtitle);
        Assert.AreEqual(EngineTaskKind.Read, page.RunningKind);
        Assert.IsFalse(page.CopyCommand.CanExecute(null));
        AssertBar(page, "이전", "내보내기", isEnabled: false);
        release.SetResult();
        await opening;

        AssertBar(page, "이전", "내보내기", isEnabled: true);
        var path = page.PreviewPath!;
        Assert.AreEqual(Path.Combine(_app.Folder, "data", "work"), Path.GetDirectoryName(path));
        Assert.AreEqual($"history export --json part --output={path} --include-env --lang=ko-KR", _app.CallsOf("history export").Single());
        CollectionAssert.AreEqual(new[] { "머리말", string.Empty, "part" }, page.PreviewLines.Select(line => line.Text).ToArray());
        page.CopyCommand.Execute(null);
        Assert.AreEqual("머리말\n\npart\n", _app.Copied.Single());
        Assert.AreEqual("복사했습니다", page.CopyText);
        await PageFixture.WaitForAsync(() => page.CopyText == "클립보드에 복사");

        _app.Picked = @"D:\로그.txt";
        await page.ExportCommand.ExecuteAsync(null);
        Assert.AreEqual("Sony VoLTE 로그 20261219-1534.txt", _app.PickRequests.Single());
        Assert.AreEqual((path, @"D:\로그.txt"), _saved.Single());
        var status = (HistorySaveStatus)page.StatusContent!;
        Assert.AreEqual(@"저장했습니다: D:\로그.txt", status.Text);
        Assert.IsTrue(status.IsSaved);
        page.OpenFolderCommand.Execute(null);
        Assert.AreEqual(@"파일 D:\로그.txt", _app.Shown.Single());

        await page.PreviousCommand.ExecuteAsync(null);
        Assert.IsEmpty(_app.Asked);
        Assert.AreEqual(HistoryScreen.S003, page.CurrentScreen);
        Assert.AreEqual("part", page.SelectedRecord!.Id);
        Assert.IsFalse(File.Exists(path));
        Assert.IsNull(page.StatusContent);
        AssertBar(page, null, "로그 내보내기", isEnabled: true);
    }

    [ScreenTestMethod]
    [DataRow("en-US", "Sony VoLTE log 20261219-1534.txt")]
    [DataRow("ja-JP", "Sony VoLTEログ 20261219-1534.txt")]
    public async Task The_suggested_file_name_follows_the_language(string locale, string expected)
    {
        var page = await ExportPageAsync();
        _app.Strings.SetLanguage(locale);
        await page.ExportCommand.ExecuteAsync(null);
        Assert.AreEqual(expected, _app.PickRequests.Single());
        // 언어를 바꾸면 미리 보기를 다시 만든다. 쓰는 중인 파일이 있으면 시험 폴더를 지우지 못한다.
        await PageFixture.WaitForAsync(() => !page.IsPreviewLoading);
    }

    [TestMethod]
    [DataRow(" a/b\\c:d*e?f<g>h|i\"j\tk\n", "a_b_c_d_e_f_g_h_i_j_k_ 20261219-1534")]
    [DataRow(" ", "20261219-1534")]
    public void A_translation_that_is_not_a_file_name_still_makes_one(string label, string expected) =>
        Assert.AreEqual(expected, HistoryPageViewModel.ToFileName(label, "20261219-1534"));

    [TestMethod]
    public void A_long_translation_is_cut_in_the_file_name() =>
        Assert.AreEqual(new string('가', 80) + " 20261219-1534", HistoryPageViewModel.ToFileName(new string('가', 300), "20261219-1534"));

    [ScreenTestMethod]
    public async Task A_failed_save_can_be_repeated_and_cancelling_changes_nothing()
    {
        var page = await ExportPageAsync();
        await page.ExportCommand.ExecuteAsync(null);
        Assert.AreEqual(ExportSaveState.None, page.SaveState);
        Assert.IsEmpty(_saved);

        _app.Picked = @"D:\로그.txt";
        _canSave = false;
        await page.ExportCommand.ExecuteAsync(null);
        var status = (HistorySaveStatus)page.StatusContent!;
        Assert.AreEqual(StatusLineKind.Failed, status.Kind);
        Assert.AreEqual("파일을 저장하지 못했습니다. 다른 폴더를 선택해 주세요.", status.Text);
        Assert.IsFalse(status.IsSaved || page.OpenFolderCommand.CanExecute(null));

        _canSave = true;
        await page.ExportCommand.ExecuteAsync(null);
        Assert.AreEqual(ExportSaveState.Saved, page.SaveState);
    }

    [ScreenTestMethod]
    public async Task Changing_the_option_or_the_language_makes_the_preview_again()
    {
        var page = await ExportPageAsync();
        var first = page.PreviewPath!;
        _app.Picked = @"D:\로그.txt";
        await page.ExportCommand.ExecuteAsync(null);

        page.IncludeEnv = false;
        Assert.AreEqual(ExportSaveState.None, page.SaveState);
        await PageFixture.WaitForAsync(() => page.PreviewPath is not null);
        Assert.IsFalse(File.Exists(first));
        Assert.DoesNotContain("--include-env", _app.CallsOf("history export")[^1]);

        var second = page.PreviewPath;
        _app.Strings.SetLanguage("en-US");
        await PageFixture.WaitForAsync(() => page.PreviewPath is { } path && path != second);
        Assert.EndsWith("--lang=en-US", _app.CallsOf("history export")[^1]);
        Assert.AreEqual("VoLTE patch · Unroot", page.ExportSubtitle);
    }

    [ScreenTestMethod]
    public async Task Changing_the_option_while_making_stops_the_first_preview()
    {
        var page = await EnterAsync();
        _app.Hold("history export");
        var opening = page.OpenExportCommand.ExecuteAsync(null);
        await PageFixture.WaitForAsync(() => _app.CallsOf("history export").Count == 1);
        Prepare();
        page.IncludeEnv = false;
        await opening;
        await PageFixture.WaitForAsync(() => page.PreviewPath is not null);

        Assert.HasCount(2, _app.CallsOf("history export"));
        Assert.IsFalse(page.HasPreviewError || page.IsPreviewLoading);
        Assert.HasCount(1, Directory.GetFiles(Path.Combine(_app.Folder, "data", "work")));
        Assert.IsEmpty(_app.Asked);
    }

    [ScreenTestMethod]
    public async Task A_failed_preview_can_be_made_again()
    {
        _app.Answer("history export", session => session.Result(1, "save-failed"));
        var page = await ExportPageAsync();
        Assert.IsTrue(page.HasPreviewError);
        Assert.IsFalse(page.CopyCommand.CanExecute(null));
        AssertBar(page, "이전", "다시 시도", isEnabled: true);

        Prepare();
        await page.RetryCommand.ExecuteAsync(null);
        Assert.IsFalse(page.HasPreviewError);
        AssertBar(page, "이전", "내보내기", isEnabled: true);
    }

    [ScreenTestMethod]
    public async Task Leaving_while_making_the_preview_asks_first()
    {
        var page = await EnterAsync();
        _app.Hold("history export");
        var opening = page.OpenExportCommand.ExecuteAsync(null);
        _app.Confirm = () => Task.FromResult(false);
        await page.PreviousCommand.ExecuteAsync(null);
        Assert.AreEqual(LeaveTarget.Previous, _app.Asked.Single());
        Assert.AreEqual(HistoryScreen.S004, page.CurrentScreen);
        Assert.IsTrue(page.IsPreviewLoading);

        _app.Confirm = () => Task.FromResult(true);
        await page.PreviousCommand.ExecuteAsync(null);
        await opening;
        Assert.AreEqual(HistoryScreen.S001, page.CurrentScreen);
        Assert.AreEqual(EngineTaskKind.None, page.RunningKind);
        Assert.IsNull(page.PreviewPath);

        opening = page.OpenExportCommand.ExecuteAsync(null);
        await page.MainCommand.ExecuteAsync(null);
        await opening;
        Assert.AreEqual((AppPage.Home, null), _app.Opened.Single());
    }

    [ScreenTestMethod]
    public async Task The_whole_patch_opens_the_preview_and_returns_to_the_result()
    {
        var back = new WizardReturnTarget(0, string.Empty);
        var page = Create();
        await page.EnterAsync(new HistoryExportRequest(["root", "ok"], AppPage.Wizard, back));

        Assert.AreEqual(HistoryScreen.S004, page.CurrentScreen);
        Assert.AreEqual("VoLTE 패치 전체", page.ExportSubtitle);
        Assert.AreEqual("기록 2건", page.CountText);
        CollectionAssert.AreEqual(new[] { "ok", "root" }, Items(page).Select(item => item.Id).ToArray());
        Assert.IsNull(page.SelectedRecord);
        Assert.IsFalse(page.CanSelectRecord);
        Assert.StartsWith("history export --json root ok --output=", _app.CallsOf("history export").Single());
        Assert.IsEmpty(_app.CallsOf("history show"));
        await page.ExportCommand.ExecuteAsync(null);
        Assert.AreEqual("VoLTE 패치 로그 20261219-1534.txt", _app.PickRequests.Single());

        await page.PreviousCommand.ExecuteAsync(null);
        Assert.AreEqual((AppPage.Wizard, back), _app.Opened.Single());
    }

    [ScreenTestMethod]
    public async Task The_whole_patch_is_previewed_without_the_list()
    {
        _app.Answer("history list", session => session.Result(1, "history-unreadable"));
        var page = Create();
        await page.EnterAsync(new HistoryExportRequest(["ok"], AppPage.Wizard, null));

        Assert.AreEqual(HistoryScreen.S004, page.CurrentScreen);
        Assert.IsFalse(page.HasRecords || page.IsReadErrorShown || page.IsEmptyShown);
        Assert.IsNotNull(page.PreviewPath);
        AssertBar(page, "이전", "내보내기", isEnabled: true);
    }

    [ScreenTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task The_preview_file_is_deleted_when_the_page_or_the_window_closes(bool isWindow)
    {
        var page = await ExportPageAsync();
        var path = page.PreviewPath!;
        Assert.IsTrue(File.Exists(path));
        if (isWindow)
        {
            await page.CloseHistoryAsync();
        }
        else
        {
            page.Close();
        }

        Assert.IsFalse(File.Exists(path));
    }

    [ScreenTestMethod]
    [DataRow("en-US", "Today", "12/16/2026")]
    [DataRow("ja-JP", "今日", "2026/12/16")]
    public async Task The_language_changes_everything_at_once(string locale, string today, string day)
    {
        var page = await EnterAsync();
        _app.Strings.SetLanguage(locale);

        Assert.AreEqual(today, page.GroupedRecords[0].Key);
        Assert.AreEqual(day, page.GroupedRecords[2].Key);
        Assert.AreEqual(_app.Strings.Get("common.task.unroot"), page.Detail!.TaskName);
        Assert.AreEqual(_app.Strings.Get("common.button.exportlog"), page.Primary!.Text);
        Assert.HasCount(1, _app.CallsOf("history show"));
    }

    private static object Record(string id, string task, DateTime start, string? outcome, object? taskArgs = null) => new
    {
        id, task, taskArgs, source = "wizard", startedAt = new DateTimeOffset(start),
        endedAt = outcome == "interrupted" ? (DateTimeOffset?)null : new DateTimeOffset(start).AddSeconds(102), outcome,
    };

    private static HistoryRecordItem[] Items(HistoryPageViewModel page) => [.. page.GroupedRecords.SelectMany(group => group.Items)];

    private static string[] Steps(HistoryDetail detail) => [.. detail.Steps.Select(step => $"{step.Name} {step.Status} {step.Mark}")];

    private static void AssertBar(HistoryPageViewModel page, string? secondary, string primary, bool isEnabled)
    {
        Assert.IsTrue(page.ShowMain);
        Assert.AreEqual(secondary, page.Secondary?.Text);
        Assert.AreEqual(primary, page.Primary!.Text);
        Assert.IsTrue(page.Primary.IsAccent);
        Assert.AreEqual(isEnabled, page.Primary.Command.CanExecute(null));
        Assert.IsTrue(page.Tertiary is null && page.StatusText is null);
    }

    /// <summary><c>history show</c>의 답. 목록에 있는 기록의 시각과 결과를 쓴다.</summary>
    private object Entry(string id, int? exitCode = 0, int format = 1)
    {
        dynamic record = _records.First(record => ((dynamic)record).id == id);
        var isDone = record.outcome == "done";
        return new
        {
            formatVersion = format, id, record.task, record.source, record.startedAt, record.endedAt, record.outcome, exitCode,
            device = new { model = "Xperia 1 VI", maskedSerial = "QV71••••A2", build = "69.1.A.2.78" },
            versions = new { app = "1.0-beta1", engine = "1.0-beta1" },
            inputs = new { partition = "init_boot", file = "init_boot_X-FLASH-ALL-C93B.img", slot = "all" },
            steps = new object[]
            {
                new { id = "1", nameKey = "common.step.reboot.fastboot", status = "done" },
                new { id = "2", nameKey = "common.step.flash", args = new { partition = "init_boot_a" }, status = "done" },
                new { id = "3", nameKey = "common.step.flash", args = new { partition = "init_boot_b" }, status = isDone ? "done" : "failed" },
            },
            error = isDone
                ? null
                : new
                {
                    stepId = "3", command = Flash, output = new[] { "Sending 'init_boot_b'", "FAILED (remote: 'Flashing failed')" },
                    messageKey = "common.flash.partial.body", messageArgs = new { partition = "init_boot" },
                },
        };
    }

    /// <summary>받은 기록 id를 한 줄에 하나씩 쓴다.</summary>
    private static async Task ExportAsync(ScriptedSession session)
    {
        const string output = "--output=";
        var path = session.Arguments.Single(argument => argument.StartsWith(output, StringComparison.Ordinal))[output.Length..];
        var ids = session.Arguments.Skip(3).TakeWhile(argument => !argument.StartsWith("--", StringComparison.Ordinal));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, $"머리말\n\n{string.Join('\n', ids)}\n");
        session.Result(0);
    }

    private HistoryPageViewModel Create() => new(_app.Context, _app.Folder, Save, new FixedClock())
    {
        CopiedTime = TimeSpan.FromMilliseconds(50),
    };

    private void Save(string source, string target)
    {
        if (!_canSave)
        {
            throw new UnauthorizedAccessException();
        }

        _saved.Add((source, target));
    }

    private async Task<HistoryPageViewModel> EnterAsync()
    {
        var page = Create();
        await page.EnterAsync(null);
        return page;
    }

    private async Task<HistoryPageViewModel> ExportPageAsync()
    {
        var page = await EnterAsync();
        await page.OpenExportCommand.ExecuteAsync(null);
        return page;
    }

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now.ToUniversalTime();
    }
}
