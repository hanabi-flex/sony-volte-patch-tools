using SonyVoLTE.Core.Controls;
using SonyVoLTE.Core.Engine;
using SonyVoLTE.Core.Wizard;

namespace SonyVoLTE.Core.Tests;

/// <summary>루팅 6단계의 '기기에서 가져오기'. 파일은 만들지 않고 경로만 쓴다.</summary>
[TestClass]
public class RootFetchTests
{
    private const string Sin = @"D:\Firmware\init_boot_X-FLASH-ALL-C93B.sin";
    private const string Image = @"D:\SonyVoLTE\data\work\init_boot_X-FLASH-ALL-C93B.img";
    private const string ImageName = "init_boot_X-FLASH-ALL-C93B.img";
    private const string FirstName = "magisk_patched-30700_ab12C.img";
    private const string SecondName = "magisk_patched-30700_Xy7Qe.img";
    private const string Fetched = @"D:\SonyVoLTE\data\work\" + FirstName;
    private const string Chosen = @"D:\Firmware\magisk_patched-30700_old.img";
    private const string FetchedSha = "bbbb";
    private const string ChosenSha = "cccc";
    private const string Modified = "2026-12-30T05:32:00Z";
    private const string OtherSerial = "GH78TEST00F6";
    private const string PullArguments = @" --to=data\work --timeout=30";

    private WizardFixture _wizard = null!;
    private RootStepPageViewModel _step = null!;

    [TestInitialize]
    public void Prepare()
    {
        _wizard = new WizardFixture();
        _wizard.Answer("devices wait", session => session.Result(0, data: new { device = WizardFixture.KnownDevice() }));
        _wizard.Answer("dependencies check", session => session.Result(0));
        _wizard.Answer("firmware convert-sin", session => session.Result(0, data: new { path = Image, sha256 = "aaaa" }, historyId: "h1"));
        _wizard.Answer("files push", session => session.Result(0, historyId: "h1"));
        _wizard.InstallsMagisk = () => Task.FromResult(false);
        Inspect();
        Pull();
        _step = new RootStepPageViewModel(_wizard.Context) { Host = _wizard };

        // 페이지는 알림이 오면 화면이 아직 바뀌지 않았어도 바로 카드를 읽는다.
        _step.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(_step.Card) or "")
            {
                _ = _step.Card;
            }
        };
    }

    [TestCleanup]
    public void Clean() => _wizard.Dispose();

    [ScreenTestMethod]
    [DataRow(true, 3, "root.fetch.done.latest")]
    [DataRow(true, 1, "root.fetch.done.match")]
    [DataRow(null, 1, "root.fetch.unverified.body")]
    public async Task Fetched_file_is_inspected_and_selected(bool? stockMatch, int count, string firstKey)
    {
        Pull(stockMatch, count);
        await OpenConvertedAsync();
        await FetchAsync(RootScreen.S028);

        var isDone = stockMatch == true;
        Assert.AreEqual("V03-03-028", _step.ScreenId);
        Assert.AreEqual(Fetched, _step.PatchedPath);
        Assert.AreEqual(FetchedSha, _step.PatchedSha256);
        Assert.IsNull(_step.PatchedCheckText);
        ExpectCard(
            isDone ? StatusCardKind.Done : StatusCardKind.Warning,
            isDone ? "root.fetch.done.title" : "root.fetch.unverified.title",
            Lines(Format(firstKey, ("count", count)), isDone ? "root.fetch.done.next" : "root.fetch.unverified.next"));

        // 변환한 이미지, 확인한 기기와 열린 작업 기록을 이어 쓴다.
        var pull = _wizard.CallsOf("files pull-patched").Single();
        Assert.EndsWith($"{PullArguments} --stock={Image} --serial={WizardFixture.Serial}", pull);
        Assert.StartsWith("files pull-patched --events --task=root --source=wizard --history=h1 ", pull);
        Assert.DoesNotContain("--yes", pull);
        Assert.AreEqual($"image inspect --json --file={Fetched} --stock={Image}", _wizard.CallsOf("image inspect").Single());

        await NextAsync(RootScreen.S018);
        Assert.Contains(FirstName, _step.Card!.Body);
    }

    [ScreenTestMethod]
    public async Task Without_the_conversion_nothing_is_compared_or_recorded()
    {
        Pull(stockMatch: null, count: 1);
        await OpenSkippedAsync();
        await FetchAsync(RootScreen.S028);

        var pull = _wizard.CallsOf("files pull-patched").Single();
        Assert.DoesNotContain("--stock", pull);
        Assert.DoesNotContain("--serial", pull);
        Assert.Contains("--history=none", pull);
        Assert.AreEqual($"image inspect --json --file={Fetched}", _wizard.CallsOf("image inspect").Single());
        Assert.IsNull(_wizard.Session.OpenHistoryId);

        // 가져오는 데 성공한 기기를 이번 단계의 기기로 쓴다.
        Assert.AreEqual(WizardFixture.Serial, _wizard.Session.TargetSerial);
        Assert.AreEqual("Xperia TEST", _step.Device?.ModelName);
        await NextAsync(RootScreen.S018);
        Assert.EndsWith($"--serial={WizardFixture.Serial}", _wizard.CallsOf("devices wait").Single());
        await BackAsync(RootScreen.S006);
    }

    [ScreenTestMethod]
    public async Task Unreadable_conversion_is_not_compared()
    {
        await OpenConvertedAsync();
        _wizard.IsReadable = path => path != Image;
        await FetchAsync(RootScreen.S028);

        Assert.DoesNotContain("--stock", _wizard.CallsOf("files pull-patched").Single());
        Assert.DoesNotContain("--stock", _wizard.CallsOf("image inspect").Single());
    }

    [ScreenTestMethod]
    [DataRow(null, true)]
    [DataRow(true, true)]
    [DataRow(false, false)]
    public async Task One_of_several_files_is_chosen_by_the_user(bool? stockMatch, bool isTimeReliable)
    {
        PullMultiple(isTimeReliable, excluded: 1, stockMatch);
        Inspect(stockMatch);
        await OpenSkippedAsync();
        _wizard.PicksPatchedFile = files =>
        {
            // 뒤 화면은 그대로이고 엔진은 실행 중이 아니다.
            Assert.AreEqual(RootScreen.S026, _step.CurrentScreen);
            Assert.AreEqual(EngineTaskKind.None, _step.RunningKind);
            Assert.IsFalse(_step.IsFileEditable);
            Assert.IsFalse(_step.FetchPatchedCommand.CanExecute(null));
            Assert.IsNull(_wizard.Session.TargetSerial);
            return Task.FromResult<string?>(files[1].Name);
        };
        await FetchAsync(RootScreen.S028);

        var (offered, hasExcluded, isReliable) = _wizard.OfferedFiles.Single();
        CollectionAssert.AreEqual(new[] { FirstName, SecondName }, offered.Select(file => file.Name).ToList());
        Assert.AreEqual(DateTimeOffset.Parse(Modified, System.Globalization.CultureInfo.InvariantCulture), offered[0].ModifiedAt);
        Assert.AreEqual(8388608, offered[0].Bytes);
        Assert.IsTrue(hasExcluded);
        Assert.AreEqual(isTimeReliable, isReliable);

        // 목록을 읽은 기기에서 고른 파일만 받는다.
        var pulls = _wizard.CallsOf("files pull-patched");
        Assert.HasCount(2, pulls);
        Assert.EndsWith($"{PullArguments} --name={SecondName} --serial={WizardFixture.Serial}", pulls[1]);
        var isWarned = stockMatch == false;
        Assert.AreEqual(isWarned ? StatusCardKind.Warning : StatusCardKind.Done, _step.Card!.Kind);
        Assert.StartsWith(Text(isWarned ? "root.patched.check.mismatch" : "root.fetch.done.selected") + "\n" + SecondName, _step.Card.Body);
    }

    [ScreenTestMethod]
    public async Task Cancelled_file_selection_keeps_the_chosen_file()
    {
        PullMultiple(isTimeReliable: true, excluded: 0);
        await OpenConvertedAsync();
        await ChooseAsync();
        _wizard.PicksPatchedFile = _ => Task.FromResult<string?>(null);
        await FetchAsync(RootScreen.S016);

        Assert.IsFalse(_wizard.OfferedFiles.Single().HasExcluded);
        Assert.HasCount(1, _wizard.CallsOf("files pull-patched"));
        ExpectChosen();
        Assert.IsTrue(_step.IsFileEditable);
        Assert.IsTrue(_step.NextCommand.CanExecute(null));
    }

    [ScreenTestMethod]
    public async Task Selected_device_is_used_and_kept_only_when_the_file_was_fetched()
    {
        var devices = new[] { WizardFixture.Device(), WizardFixture.Device(serial: OtherSerial) };
        _wizard.Script("files pull-patched", session =>
        {
            var isSelected = session.Arguments.Contains($"--serial={OtherSerial}");
            if (isSelected)
            {
                session.Result(1, "file-missing", new { device = devices[1] });
            }
            else
            {
                session.Result(5, "device-multiple", new { devices });
            }

            return Task.CompletedTask;
        });
        await OpenSkippedAsync();
        await FetchAsync(RootScreen.S016);
        Assert.HasCount(2, _wizard.OfferedDevices!);
        Assert.HasCount(1, _wizard.CallsOf("files pull-patched"));

        _wizard.PickedSerial = OtherSerial;
        await FetchAsync(RootScreen.S029);
        Assert.HasCount(3, _wizard.CallsOf("files pull-patched"));
        Assert.IsNull(_wizard.Session.TargetSerial);

        Pull(serial: OtherSerial);
        await FetchAsync(RootScreen.S028);
        Assert.AreEqual(OtherSerial, _wizard.Session.TargetSerial);
        await FetchAsync(RootScreen.S028);
        Assert.Contains($"--serial={OtherSerial}", _wizard.CallsOf("files pull-patched")[^1]);
    }

    [ScreenTestMethod]
    [DataRow("file-missing", 1, StatusCardKind.Warning, "root.fetch.none.title", "root.fetch.none.body")]
    [DataRow("file-missing", 5, StatusCardKind.Failed, "root.fetch.failed.title", "root.fetch.failed.body")]
    [DataRow("stock-mismatch", 1, StatusCardKind.Warning, "root.fetch.none.title", "root.fetch.mismatch.body")]
    [DataRow("patch-unfinished", 1, StatusCardKind.Warning, "root.fetch.unfinished.title", "root.fetch.unfinished.body")]
    [DataRow("device-other-mode", 1, StatusCardKind.Warning, "common.device.othermode.title", "root.fetch.othermode.body")]
    [DataRow("storage-locked", 1, StatusCardKind.Warning, "root.fetch.failed.title", "root.fetch.locked.body")]
    [DataRow("device-not-found", 1, StatusCardKind.Failed, "common.device.failed.title", "common.device.notfound.body")]
    [DataRow("unauthorized", 1, StatusCardKind.Failed, "common.device.failed.title", "common.device.failed.body")]
    [DataRow("device-other-serial", 1, StatusCardKind.Failed, "common.device.failed.title", "common.device.changed.body")]
    [DataRow("device-lost", 1, StatusCardKind.Failed, "root.fetch.failed.title", "root.fetch.failed.body")]
    [DataRow("command-failed", 1, StatusCardKind.Failed, "root.fetch.failed.title", "root.fetch.failed.body")]
    [DataRow("timeout", 1, StatusCardKind.Failed, "root.fetch.failed.title", "root.fetch.failed.body")]
    [DataRow("locked", 1, StatusCardKind.Failed, "root.fetch.failed.title", "root.fetch.failed.body")]
    [DataRow("save-failed", 1, StatusCardKind.Failed, "root.fetch.failed.title", "common.run.savefailed.body")]
    [DataRow("tool-missing", 1, StatusCardKind.Failed, "root.fetch.failed.title", "common.run.toolmissing.body")]
    [DataRow(EngineResult.EngineExitReason, 1, StatusCardKind.Failed, "root.fetch.failed.title", "common.run.engine.body")]
    public async Task Failed_fetch_explains_the_reason(string reason, int exit, StatusCardKind kind, string titleKey, string bodyKey)
    {
        await OpenConvertedAsync();
        _wizard.Answer("files pull-patched", session =>
        {
            if (reason != EngineResult.EngineExitReason)
            {
                session.Result(exit, reason, new { device = WizardFixture.Device("fastbootd") });
            }
        });
        await FetchAsync(RootScreen.S029);

        ExpectCard(kind, titleKey, Format(bodyKey, ("file", ImageName), ("mode", "Fastboot")));
        Assert.IsFalse(_step.NextCommand.CanExecute(null));
        Assert.IsTrue(_step.FetchPatchedCommand.CanExecute(null));
        Assert.IsEmpty(_wizard.CallsOf("image inspect"));

        // 앞서 고른 파일이 있으면 그대로 두고 이어 갈 수 있다.
        await ChooseAsync();
        await FetchAsync(RootScreen.S029);
        ExpectChosen();
        await NextAsync(RootScreen.S018);
    }

    [ScreenTestMethod]
    public async Task Other_mode_of_several_devices_does_not_name_a_mode()
    {
        _wizard.Answer("files pull-patched", session => session.Result(1, "device-other-mode", new
        {
            device = (object?)null,
            devices = new[] { WizardFixture.Device("fastbootd"), WizardFixture.Device("bootloader", OtherSerial) },
        }));
        await OpenSkippedAsync();
        await FetchAsync(RootScreen.S029);
        ExpectCard(StatusCardKind.Failed, "common.device.failed.title", Text("common.device.failed.body"));
    }

    [ScreenTestMethod]
    public async Task Chosen_file_that_disappeared_is_a_failure()
    {
        _wizard.Answer("files pull-patched", session =>
        {
            if (session.Arguments.Contains($"--name={FirstName}"))
            {
                session.Result(1, "file-missing");
            }
            else
            {
                AnswerMultiple(session, isTimeReliable: true, excluded: 0);
            }
        });
        await OpenSkippedAsync();
        await FetchAsync(RootScreen.S029);
        ExpectCard(StatusCardKind.Failed, "root.fetch.failed.title", Text("root.fetch.failed.body"));
        Assert.IsNull(_wizard.Session.TargetSerial);
    }

    [ScreenTestMethod]
    public async Task Blocked_file_is_not_selected()
    {
        await OpenSkippedAsync();
        await ChooseAsync();
        _wizard.Answer("image inspect", session => session.Result(0, data: new { isBootImage = false, sha256 = FetchedSha }));
        await FetchAsync(RootScreen.S029);

        ExpectCard(StatusCardKind.Failed, "root.fetch.failed.title", Text("root.patched.check.header"));
        ExpectChosen();
        Assert.IsNull(_wizard.Session.TargetSerial);

        // 앞서 고른 파일을 덮어썼으면 그 파일도 쓸 수 없다.
        Inspect();
        await FetchAsync(RootScreen.S028);
        _wizard.Answer("image inspect", session => session.Result(0, data: new { isBootImage = false, sha256 = FetchedSha }));
        await FetchAsync(RootScreen.S029);
        Assert.IsNull(_step.PatchedPath);
        Assert.IsNull(_step.PatchedSha256);
        Assert.IsFalse(_step.NextCommand.CanExecute(null));
    }

    [ScreenTestMethod]
    public async Task Fetching_can_be_cancelled()
    {
        await OpenConvertedAsync();
        await ChooseAsync();
        _wizard.Script("files pull-patched", async session =>
        {
            session.StepStart("wait", "read", "common.step.wait");
            await session.ReceiveAsync();
            session.Result(4, cancelRequested: true);
        });
        var work = _step.FetchPatchedCommand.ExecuteAsync(null);

        Assert.AreEqual(RootScreen.S026, _step.CurrentScreen);
        Assert.AreEqual(Text("root.fetch.cancel"), _step.Primary?.Text);
        Assert.IsFalse(_step.Primary!.IsAccent);
        Assert.AreEqual(Text("common.button.prev"), _step.Secondary?.Text);
        ExpectCard(StatusCardKind.Running, "root.fetch.running.title", Text("root.fetch.running.body"));
        Assert.IsFalse(_step.IsFileEditable);
        Assert.IsFalse(_step.BrowsePatchedCommand.CanExecute(null));
        Assert.AreEqual(Chosen, _step.PatchedPath);
        await WizardFixture.WaitForAsync(() => _step.CancelFetchCommand.CanExecute(null));

        await _step.CancelFetchCommand.ExecuteAsync(null);
        await work;
        Assert.AreEqual(RootScreen.S016, _step.CurrentScreen);
        Assert.IsEmpty(_wizard.Asked);
        ExpectChosen();
        Assert.IsTrue(_step.NextCommand.CanExecute(null));
    }

    [ScreenTestMethod]
    public async Task Cancelling_after_the_file_was_saved_completes()
    {
        await OpenSkippedAsync();
        _wizard.Script("files pull-patched", async session =>
        {
            session.StepStart("pull", "read", "common.step.push");
            await session.ReceiveAsync();
            AnswerFetched(session, stockMatch: true, count: 1, WizardFixture.Serial);
        });
        var work = _step.FetchPatchedCommand.ExecuteAsync(null);
        await WizardFixture.WaitForAsync(() => _step.CancelFetchCommand.CanExecute(null));
        await _step.CancelFetchCommand.ExecuteAsync(null);
        await work;
        Assert.AreEqual(RootScreen.S028, _step.CurrentScreen);
        Assert.AreEqual(Fetched, _step.PatchedPath);

        // 저장한 파일을 검사하는 동안 취소해도 같다.
        Pull();
        var release = new TaskCompletionSource();
        _wizard.Script("image inspect", async session =>
        {
            await release.Task;
            AnswerInspected(session, stockMatch: null);
        });
        work = _step.FetchPatchedCommand.ExecuteAsync(null);
        await WizardFixture.WaitForAsync(() => _wizard.CallsOf("image inspect").Count == 2);
        var cancel = _step.CancelFetchCommand.ExecuteAsync(null);
        Assert.IsFalse(_step.CancelFetchCommand.CanExecute(null));
        release.SetResult();
        await Task.WhenAll(work, cancel);
        Assert.AreEqual(RootScreen.S028, _step.CurrentScreen);
    }

    /// <summary>떠난 뒤에 온 결과는 저장을 마쳤어도 쓰지 않는다.</summary>
    [ScreenTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Late_result_after_going_back_is_ignored(bool isInspecting)
    {
        await OpenSkippedAsync();
        Func<ScriptedSession, Task> wait = async session =>
        {
            session.StepStart("pull", "read", "common.step.push");
            await session.ReceiveAsync();
            if (isInspecting)
            {
                AnswerInspected(session, stockMatch: null);
            }
            else
            {
                AnswerFetched(session, stockMatch: null, count: 1, WizardFixture.Serial);
            }
        };
        _wizard.Script(isInspecting ? "image inspect" : "files pull-patched", wait);
        var work = _step.FetchPatchedCommand.ExecuteAsync(null);
        var waiting = isInspecting ? "image inspect" : "files pull-patched";
        await WizardFixture.WaitForAsync(() => _wizard.CallsOf(waiting).Count == 1 && _step.RunningKind == EngineTaskKind.Read);
        await BackAsync(RootScreen.S006);
        await work;

        Assert.AreEqual(RootScreen.S006, _step.CurrentScreen);
        CollectionAssert.AreEqual(new object[] { LeaveTarget.Previous }, _wizard.Asked);
        Assert.IsNull(_step.PatchedPath);
        Assert.IsNull(_step.FetchedFile);
        Assert.IsNull(_wizard.Session.TargetSerial);
        Assert.HasCount(isInspecting ? 1 : 0, _wizard.CallsOf("image inspect"));
    }

    /// <summary>이동할지 묻는 동안 온 목록은 머물기로 한 뒤에 보인다.</summary>
    [ScreenTestMethod]
    public async Task File_selection_waits_for_the_leave_question()
    {
        PullMultiple(isTimeReliable: true, excluded: 0);
        await OpenSkippedAsync();
        var release = new TaskCompletionSource();
        _wizard.Script("files pull-patched", async session =>
        {
            if (session.Arguments.Any(argument => argument.StartsWith("--name", StringComparison.Ordinal)))
            {
                AnswerFetched(session, stockMatch: null, count: 2, WizardFixture.Serial);
                return;
            }

            session.StepStart("pull", "read", "common.step.push");
            await release.Task;
            AnswerMultiple(session, isTimeReliable: true, excluded: 0);
        });
        var answer = new TaskCompletionSource<bool>();
        _wizard.Confirm = () => answer.Task;
        var work = _step.FetchPatchedCommand.ExecuteAsync(null);
        await WizardFixture.WaitForAsync(() => _step.RunningKind == EngineTaskKind.Read);
        var back = _step.PreviousCommand.ExecuteAsync(null);
        release.SetResult();
        await Task.Delay(100);
        Assert.IsEmpty(_wizard.OfferedFiles);

        answer.SetResult(false);
        await Task.WhenAll(back, work);
        Assert.HasCount(1, _wizard.OfferedFiles);
        Assert.AreEqual(RootScreen.S028, _step.CurrentScreen);
    }

    [ScreenTestMethod]
    public async Task Missing_programs_are_told_before_fetching()
    {
        _wizard.Answer("dependencies check", session => session.Result(0, items: new[]
        {
            new { id = "adb", nameKey = "deps.item.adb.name", state = "missing", required = true },
        }));
        _wizard.Session.StartDependencyCheck(2);
        await OpenSkippedAsync();
        _wizard.OnMissing = () => Assert.AreEqual(RootScreen.S016, _step.CurrentScreen);
        var declined = 0;
        _step.StartDeclined += () => declined++;
        await FetchAsync(RootScreen.S016);
        Assert.HasCount(1, _wizard.MissingItems!);
        Assert.AreEqual(1, declined);
        Assert.IsEmpty(_wizard.CallsOf("files pull-patched"));

        _wizard.GoesToDependencies = true;
        await FetchAsync(RootScreen.S016);
        Assert.AreEqual((AppPage.Dependencies, (object)new WizardReturnTarget(2, "V03-03-016")), _wizard.Opened.Single());
    }

    /// <summary>받는 파일의 번호만 바뀌면 다시 읽지 않는다. 마지막 번호는 파일 검사까지 남는다.</summary>
    [ScreenTestMethod]
    public async Task Progress_is_shown_and_read_once()
    {
        List<(string Body, bool IsRead)> cards = [];
        await OpenSkippedAsync();
        _step.PropertyChanged += (_, e) =>
        {
            if (_step.CurrentScreen == RootScreen.S026
                && e.PropertyName == nameof(_step.Card)
                && _step.Card is { } card
                && cards.All(shown => shown.Body != card.Body))
            {
                cards.Add((card.Body, _step.AnnouncesCard));
            }
        };
        _wizard.Answer("files pull-patched", session =>
        {
            session.StepStart("pull", "read", "common.step.push");
            session.Progress("pull", null, 1, 3);
            session.Progress("pull", null, 2, 3);
            AnswerFetched(session, stockMatch: true, count: 3, WizardFixture.Serial);
        });
        string? inspecting = null;
        _wizard.Answer("image inspect", session =>
        {
            inspecting = _step.Card?.Body;
            AnswerInspected(session, stockMatch: true);
        });
        await FetchAsync(RootScreen.S028);

        CollectionAssert.AreEqual(new[] { (Copy(1), true), (Copy(2), false) }, cards);
        Assert.AreEqual(Copy(2), inspecting);
        Assert.IsTrue(_step.AnnouncesCard);

        string Copy(int current) => Format("root.fetch.running.copy", ("current", current), ("total", 3));
    }

    /// <summary>번호만 바뀌는 동안 끈 낭독은 가져오기를 멈춘 뒤의 카드에 남지 않는다.</summary>
    [ScreenTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Cards_are_read_again_after_stopping(bool isSelecting)
    {
        await OpenConvertedAsync();
        await ChooseAsync();
        _wizard.Script("files pull-patched", async session =>
        {
            session.StepStart("pull", "read", "common.step.push");
            session.Progress("pull", null, 1, 3);
            session.Progress("pull", null, 2, 3);
            if (isSelecting)
            {
                AnswerMultiple(session, isTimeReliable: true, excluded: 0);
                return;
            }

            await session.ReceiveAsync();
            session.Result(4, cancelRequested: true);
        });
        _wizard.PicksPatchedFile = _ => Task.FromResult<string?>(null);
        var work = _step.FetchPatchedCommand.ExecuteAsync(null);
        if (!isSelecting)
        {
            await WizardFixture.WaitForAsync(() => !_step.AnnouncesCard);
            await _step.CancelFetchCommand.ExecuteAsync(null);
        }

        await work;
        Assert.AreEqual(RootScreen.S016, _step.CurrentScreen);

        var cards = ReadCards();
        await NextAsync(RootScreen.S018);
        CollectionAssert.AreEqual(
            new[] { (Text("common.device.checking.title"), true), (Text("common.device.ok.title"), true) }, cards);
    }

    /// <summary>고른 파일을 받기 시작하면 처음 문구로 돌아가며, 이것은 다시 읽는다.</summary>
    [ScreenTestMethod]
    public async Task Fetching_the_chosen_file_is_read_from_the_start()
    {
        await OpenSkippedAsync();
        _wizard.Answer("files pull-patched", session =>
        {
            if (session.Arguments.Any(argument => argument.StartsWith("--name=", StringComparison.Ordinal)))
            {
                AnswerFetched(session, stockMatch: null, count: 2, WizardFixture.Serial);
                return;
            }

            session.StepStart("pull", "read", "common.step.push");
            session.Progress("pull", null, 1, 2);
            session.Progress("pull", null, 2, 2);
            AnswerMultiple(session, isTimeReliable: true, excluded: 0);
        });
        List<(string Body, bool IsRead)>? cards = null;
        _wizard.PicksPatchedFile = files =>
        {
            cards = ReadCards(card => card.Body);
            return Task.FromResult<string?>(files[0].Name);
        };
        await FetchAsync(RootScreen.S028);

        Assert.AreEqual((Text("root.fetch.running.body"), true), cards![0]);
        Assert.HasCount(2, cards);
    }

    [ScreenTestMethod]
    public async Task Fetching_again_clears_the_connection()
    {
        await OpenConvertedAsync();
        await ChooseAsync();
        await NextAsync(RootScreen.S018);
        await FetchAsync(RootScreen.S028);
        Assert.AreEqual(DeviceConnectState.None, _step.Connection.State);

        // 다른 파일을 고르면 가져온 파일의 카드는 없어진다.
        await _step.SetPatchedFileCommand.ExecuteAsync(Chosen);
        Assert.AreEqual(RootScreen.S016, _step.CurrentScreen);
        Assert.IsNull(_step.Card);
        Assert.IsNull(_step.FetchedFile);
        await BackAsync(RootScreen.S015);
    }

    [ScreenTestMethod]
    [DataRow(false, FileCheckState.Warning)]
    [DataRow(true, FileCheckState.Ok)]
    [DataRow(null, FileCheckState.Ok)]
    public async Task File_patched_from_another_image_is_told(bool? stockMatch, FileCheckState expected)
    {
        Inspect(stockMatch);
        await OpenConvertedAsync();
        await _step.SetPatchedFileCommand.ExecuteAsync(Chosen);

        Assert.AreEqual(expected, _step.PatchedCheck);
        Assert.AreEqual(stockMatch == false ? Text("root.patched.check.mismatch") : null, _step.PatchedCheckText);
        Assert.IsTrue(_step.NextCommand.CanExecute(null));
        Assert.AreEqual($"image inspect --json --file={Chosen} --stock={Image}", _wizard.CallsOf("image inspect").Single());
    }

    [ScreenTestMethod]
    public async Task Leaving_a_failed_fetch_records_the_card_title()
    {
        await OpenConvertedAsync();
        _wizard.Answer("files pull-patched", session => session.Result(1, "patch-unfinished", historyId: "h1"));
        await FetchAsync(RootScreen.S029);
        await _step.LeaveAsync();

        var finish = _wizard.CallsOf("history finish").Single();
        Assert.Contains("failed", finish);
        Assert.Contains("root.fetch.unfinished.title", finish);
    }

    private static void AnswerInspected(ScriptedSession session, bool? stockMatch) => session.Result(0, data: new
    {
        isBootImage = true,
        stockMatch,
        sha256 = session.Arguments.Contains($"--file={Chosen}") ? ChosenSha : FetchedSha,
    });

    private static void AnswerFetched(ScriptedSession session, bool? stockMatch, int count, string serial)
    {
        var name = session.Arguments.FirstOrDefault(argument => argument.StartsWith("--name=", StringComparison.Ordinal))?[7..] ?? FirstName;
        session.Result(
            0,
            data: new
            {
                device = serial == WizardFixture.Serial ? WizardFixture.KnownDevice() : WizardFixture.Device(serial: serial),
                path = $@"D:\SonyVoLTE\data\work\{name}",
                name,
                bytes = 8388608,
                sha256 = FetchedSha,
                modifiedAt = Modified,
                stockMatch,
                count,
                candidates = Array.Empty<object>(),
                excluded = 0,
                isTimeReliable = true,
            },
            historyId: session.Arguments.Contains("--history=none") ? null : "h1");
    }

    private static void AnswerMultiple(ScriptedSession session, bool isTimeReliable, int excluded) => session.Result(5, "file-multiple", new
    {
        device = WizardFixture.KnownDevice(),
        candidates = new[]
        {
            new { name = FirstName, bytes = 8388608, modifiedAt = Modified },
            new { name = SecondName, bytes = 8388608, modifiedAt = "2026-12-30T05:05:00Z" },
        },
        count = 2 + excluded,
        excluded,
        isTimeReliable,
    });

    private string Text(string key) => _wizard.Strings.Get(key);

    private string Format(string key, params (string Name, object Value)[] args) =>
        _wizard.Strings.Format(key, args.ToDictionary(arg => arg.Name, arg => arg.Value));

    private string Lines(string first, string nextKey)
    {
        var time = _wizard.Strings.DateTime(DateTimeOffset.Parse(Modified, System.Globalization.CultureInfo.InvariantCulture));
        return $"{first}\n{Format("root.fetch.done.file", ("file", FirstName), ("time", time))}\n{Text(nextKey)}";
    }

    private void Inspect(bool? stockMatch = null) => _wizard.Answer("image inspect", session => AnswerInspected(session, stockMatch));

    private void Pull(bool? stockMatch = true, int count = 1, string serial = WizardFixture.Serial) =>
        _wizard.Answer("files pull-patched", session => AnswerFetched(session, stockMatch, count, serial));

    private void PullMultiple(bool isTimeReliable, int excluded, bool? stockMatch = null) => _wizard.Answer("files pull-patched", session =>
    {
        if (session.Arguments.Any(argument => argument.StartsWith("--name=", StringComparison.Ordinal)))
        {
            AnswerFetched(session, stockMatch, count: 2, WizardFixture.Serial);
        }
        else
        {
            AnswerMultiple(session, isTimeReliable, excluded);
        }
    });

    /// <summary>지금부터 바뀌는 카드의 문구(제목이 기본)와 그것을 읽는지. 같은 문구가 이어지면 하나로 센다.</summary>
    private List<(string Text, bool IsRead)> ReadCards(Func<StatusCardState, string>? textOf = null)
    {
        textOf ??= card => card.Title;
        List<(string Text, bool IsRead)> cards = [];
        var last = _step.Card is { } shown ? textOf(shown) : null;
        _step.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(_step.Card) or "" && _step.Card is { } card && textOf(card) is { Length: > 0 } text && text != last)
            {
                last = text;
                cards.Add((text, _step.AnnouncesCard));
            }
        };
        return cards;
    }

    private void ExpectCard(StatusCardKind kind, string titleKey, string body)
    {
        Assert.AreEqual(kind, _step.Card?.Kind);
        Assert.AreEqual(Text(titleKey), _step.Card?.Title);
        Assert.AreEqual(body, _step.Card?.Body);
    }

    private void ExpectChosen()
    {
        Assert.AreEqual(Chosen, _step.PatchedPath);
        Assert.AreEqual(ChosenSha, _step.PatchedSha256);
        Assert.AreEqual(FileCheckState.Ok, _step.PatchedCheck);
    }

    private async Task NextAsync(RootScreen expected)
    {
        await _step.NextCommand.ExecuteAsync(null);
        Assert.AreEqual(expected, _step.CurrentScreen);
    }

    private async Task BackAsync(RootScreen expected)
    {
        await _step.PreviousCommand.ExecuteAsync(null);
        Assert.AreEqual(expected, _step.CurrentScreen);
    }

    private async Task FetchAsync(RootScreen expected)
    {
        await _step.FetchPatchedCommand.ExecuteAsync(null);
        Assert.AreEqual(expected, _step.CurrentScreen);
    }

    private async Task ChooseAsync()
    {
        await _step.SetPatchedFileCommand.ExecuteAsync(Chosen);
        ExpectChosen();
        _wizard.Engine.Calls.Clear();
    }

    private async Task OpenSkippedAsync()
    {
        await NextAsync(RootScreen.S005);
        _step.SelectedPartition = BootPartition.InitBoot;
        await NextAsync(RootScreen.S006);
        await _step.SkipCommand.ExecuteAsync(null);
        Assert.AreEqual(RootScreen.S016, _step.CurrentScreen);
    }

    /// <summary>변환하고 기기에 복사한 뒤의 6단계.</summary>
    private async Task OpenConvertedAsync()
    {
        await NextAsync(RootScreen.S005);
        _step.SelectedPartition = BootPartition.InitBoot;
        await NextAsync(RootScreen.S006);
        _step.SetSinFileCommand.Execute(Sin);
        await NextAsync(RootScreen.S008);
        await NextAsync(RootScreen.S009);
        await NextAsync(RootScreen.S011);
        await NextAsync(RootScreen.S015);
        await NextAsync(RootScreen.S016);
    }
}
