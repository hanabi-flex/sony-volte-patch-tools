using SonyVoLTE.Core.Controls;
using SonyVoLTE.Core.Devices;
using SonyVoLTE.Core.Engine;
using SonyVoLTE.Core.Wizard;

namespace SonyVoLTE.Core.Tests;

/// <summary>3단계 EFS 패치. 커밋과 시리얼은 지어낸 값이다.</summary>
[TestClass]
public class EfsTests
{
    private const string Commit = "1111111aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private const string BackupKey = "common.step.efs.backup";
    private const string OpenKey = "common.step.diag.open";
    private const string UploadKey = "common.step.efs.upload";
    private const string CloseKey = "common.step.diag.close";
    private const string VolteKey = "common.step.volte";
    private const string RebootKey = "common.step.reboot.system";
    private const string WaitKey = "common.step.wait";

    private WizardFixture _wizard = null!;
    private EfsStepPageViewModel _step = null!;

    private WizardSession Session => _wizard.Session;

    private static string SerialArgument => "--serial=" + WizardFixture.Serial;

    [TestInitialize]
    public void Prepare()
    {
        _wizard = new WizardFixture();
        Status("ok");
        Found();
        _wizard.Answer("run efs", session => Upload(session));
        _wizard.Answer("run volte", session => Volte(session));
        Open();
    }

    [TestCleanup]
    public void Clean() => _wizard.Dispose();

    [ScreenTestMethod]
    public async Task Intro_needs_a_usable_profile()
    {
        Assert.AreEqual("V03-04-012", _step.ScreenId);
        await WizardFixture.WaitForAsync(() => _step.NextCommand.CanExecute(null));
        Assert.IsNull(_step.StatusText);

        await _step.LeaveAsync();
        Status("none");
        Open();
        await WizardFixture.WaitForAsync(() => _step.StatusText is not null);
        Assert.AreEqual(Text("efs.intro.needprofile"), _step.StatusText);
        Assert.IsFalse(_step.NextCommand.CanExecute(null));
        Assert.IsTrue(_step.SkipCommand.CanExecute(null));
    }

    [ScreenTestMethod]
    public async Task Profile_update_is_recorded_as_part_of_this_patch_only_while_the_step_is_open()
    {
        var history = _step.Profile.UpdateHistory();
        Assert.AreEqual(("patches.update", "wizard", Session.GroupId), (history.Task, history.Source, history.Group));

        await _step.LeaveAsync();
        Assert.AreEqual("home", _step.Profile.UpdateHistory().Source);
    }

    [ScreenTestMethod]
    public async Task Skipping_opens_the_next_step()
    {
        await _step.SkipCommand.ExecuteAsync(null);

        Assert.AreEqual(WizardStepState.Skipped, Session.Results[2].State);
        CollectionAssert.AreEqual(new[] { 4 }, _wizard.OpenedSteps);
        Assert.IsEmpty(_wizard.Asked);
    }

    [ScreenTestMethod]
    public async Task Skipping_during_a_user_query_is_confirmed()
    {
        await WizardFixture.WaitForAsync(() => _step.NextCommand.CanExecute(null));
        WaitForever("patches list");
        _ = _step.Profile.CheckCommand.ExecuteAsync(null);
        await WizardFixture.WaitForAsync(() => _step.RunningKind == EngineTaskKind.Read);

        _wizard.Confirm = () => Task.FromResult(false);
        await _step.SkipCommand.ExecuteAsync(null);
        Assert.IsEmpty(_wizard.OpenedSteps);
        CollectionAssert.AreEqual(new object[] { LeaveTarget.Step }, _wizard.Asked);

        // 다음 화면으로 갈 때는 묻지 않고 조회를 그만둔다.
        await _step.NextCommand.ExecuteAsync(null);
        Assert.AreEqual(EfsScreen.S013, _step.CurrentScreen);
        Assert.AreEqual(EngineTaskKind.None, _step.RunningKind);
        Assert.HasCount(1, _wizard.Asked);
    }

    [ScreenTestMethod]
    public async Task Carrier_defaults_and_conditions()
    {
        await OpenCarriersAsync();
        Assert.IsFalse(_step.Sim1.IsSelected || _step.Sim2.IsSelected || _step.UseGlobalBandset || _step.Sim1.IsFixed);
        Assert.AreEqual(Text("efs.carrier.hint"), _step.StatusText);
        Assert.IsFalse(_step.NextCommand.CanExecute(null));

        _step.Sim2.Carrier = SimCarrier.Lgu;
        _step.Sim2.IsFixed = true;
        Assert.IsNull(_step.StatusText);
        Assert.IsTrue(_step.NextCommand.CanExecute(null));

        _step.Sim2.Carrier = SimCarrier.None;
        Assert.IsFalse(_step.Sim2.IsFixed);
        Assert.IsFalse(_step.NextCommand.CanExecute(null));
    }

    [ScreenTestMethod]
    public async Task Bandset_is_off_when_every_chosen_profile_already_has_it()
    {
        Status("ok", new { carrier = "SKT", sim = 1, same = true }, new { carrier = "KT", sim = 2, same = false });
        await _step.LeaveAsync();
        Open();
        await OpenCarriersAsync();
        _step.UseGlobalBandset = true;

        _step.Sim1.Carrier = SimCarrier.Skt;
        Assert.IsFalse(_step.CanUseBandset);
        Assert.IsFalse(_step.UseGlobalBandset);
        Assert.AreEqual(Text("common.efs.bandset.same"), _step.BandsetDescription);

        _step.Sim2.Carrier = SimCarrier.Kt;
        Assert.IsTrue(_step.CanUseBandset);
        Assert.AreEqual(Text("common.efs.bandset.desc"), _step.BandsetDescription);
    }

    [ScreenTestMethod]
    public async Task Confirm_shows_the_choices_and_checks_every_sim()
    {
        await OpenConfirmAsync(SimCarrier.Skt, SimCarrier.Lgu, step => step.Sim2.IsFixed = true);

        Assert.AreEqual("SKT → SKT/sim1/", _step.Sim1Text);
        Assert.AreEqual("U+ → LGU/sim2/", _step.Sim2Text);
        Assert.AreEqual("사용 · SIM 슬롯 2", _step.FixedText);
        Assert.AreEqual("261111-0655 (안정) · 커밋 1111111", _step.ProfileText);
        Assert.IsTrue(_step.UseBackup);
        Assert.AreEqual(VerifyState.Ok, _step.VerifyState);
        CollectionAssert.AreEqual(
            new[] { $"patches verify --json --carrier=SKT --sim=1 --commit={Commit}", $"patches verify --json --carrier=LGU --sim=2 --commit={Commit}" },
            _wizard.CallsOf("patches verify").ToArray());

        await _step.PrevCommand.ExecuteAsync(null);
        Assert.AreEqual(EfsScreen.S013, _step.CurrentScreen);
        Assert.IsTrue(_step.Sim2.IsFixed);
    }

    [ScreenTestMethod]
    [DataRow("integrity", "mismatch", VerifyState.Mismatch, "efs.confirm.verify.failed")]
    [DataRow("cache-missing", "missing", VerifyState.Missing, "efs.confirm.verify.missing")]
    public async Task Failed_verification_blocks_the_patch(string reason, string? state, VerifyState expected, string textKey)
    {
        _wizard.Answer("patches verify", session => session.Result(1, reason, new { state }));
        await OpenCarriersAsync();
        _step.Sim1.Carrier = SimCarrier.Kt;
        await _step.NextCommand.ExecuteAsync(null);
        await WizardFixture.WaitForAsync(() => _step.VerifyState != VerifyState.Checking);

        Assert.AreEqual(expected, _step.VerifyState);
        Assert.AreEqual(Text(textKey), _step.VerifyText);
        Assert.AreEqual(Text("efs.confirm.verify.failedhint"), _step.StatusText);
        Assert.AreEqual(Text("common.button.next"), _step.Primary?.Text);
        Assert.IsFalse(_step.NextCommand.CanExecute(null));
        Assert.IsFalse(_step.RetryCommand.CanExecute(null));
    }

    [ScreenTestMethod]
    [DataRow("engine-exit")]
    [DataRow("timeout")]
    [DataRow("command-failed")]
    [DataRow("stuck")]
    public async Task Verification_that_could_not_finish_can_be_run_again(string reason)
    {
        await _step.LeaveAsync();
        Open(verifyLimit: reason == "stuck" ? TimeSpan.FromSeconds(0.2) : null);
        if (reason == "stuck")
        {
            WaitForever("patches verify");
        }
        else
        {
            _wizard.Answer("patches verify", session => session.Result(1, reason));
        }

        await OpenCarriersAsync();
        _step.Sim1.Carrier = SimCarrier.Kt;
        _step.UseBackup = false;
        await _step.NextCommand.ExecuteAsync(null);
        await WizardFixture.WaitForAsync(() => _step.VerifyState != VerifyState.Checking);

        Assert.AreEqual(VerifyState.Unknown, _step.VerifyState);
        Assert.AreEqual(StatusLineKind.Failed, _step.VerifyKind);
        Assert.AreEqual("실패 (확인하지 못함)", _step.VerifyText);
        Assert.IsFalse(_step.NextCommand.CanExecute(null));

        // 안내가 가리키는 버튼이 그 자리에 있어야 한다.
        Assert.AreEqual(Text("common.button.retry"), _step.Primary?.Text);
        Assert.Contains(Text("common.button.retry"), _step.StatusText!);
        Assert.AreSame(_step.RetryCommand, _step.Primary?.Command);

        var gate = new TaskCompletionSource();
        _wizard.Script("patches verify", async session =>
        {
            await gate.Task;
            session.Result(0, data: new { state = "ok" });
        });
        await _step.RetryCommand.ExecuteAsync(null);
        Assert.AreEqual(VerifyState.Checking, _step.VerifyState);
        Assert.IsNull(_step.StatusText);
        Assert.AreEqual(Text("common.button.next"), _step.Primary?.Text);

        gate.SetResult();
        await WizardFixture.WaitForAsync(() => _step.VerifyState == VerifyState.Ok);
        Assert.AreEqual(EfsScreen.S014, _step.CurrentScreen);
        Assert.IsTrue(_step.NextCommand.CanExecute(null));
        Assert.IsFalse(_step.RetryCommand.CanExecute(null));
        Assert.AreEqual((SimCarrier.Kt, false), (_step.Sim1.Carrier, _step.UseBackup));
        Assert.IsEmpty(_wizard.CallsOf("devices wait"));
    }

    [ScreenTestMethod]
    public async Task Leaving_the_confirmation_drops_the_verification()
    {
        WaitForever("patches verify");
        await OpenCarriersAsync();
        _step.Sim1.Carrier = SimCarrier.Kt;
        await _step.NextCommand.ExecuteAsync(null);

        Assert.AreEqual(VerifyState.Checking, _step.VerifyState);
        Assert.AreEqual(EngineTaskKind.None, _step.RunningKind);
        Assert.IsNull(_step.StatusText);
        Assert.IsFalse(_step.NextCommand.CanExecute(null));

        await _step.PrevCommand.ExecuteAsync(null);
        Assert.AreEqual(EfsScreen.S013, _step.CurrentScreen);
        Assert.AreEqual(VerifyState.Checking, _step.VerifyState);
        Assert.IsEmpty(_wizard.Asked);
    }

    [ScreenTestMethod]
    public async Task Missing_programs_keep_the_confirmation()
    {
        await OpenConfirmAsync(SimCarrier.Skt);
        MissingAdb();
        Session.StartDependencyCheck(3);
        await Session.DependencyCheck!;
        _wizard.GoesToDependencies = true;
        var shownOn = EfsScreen.S012;
        _wizard.OnMissing = () => shownOn = _step.CurrentScreen;
        await _step.NextCommand.ExecuteAsync(null);

        Assert.AreEqual(EfsScreen.S014, shownOn);
        Assert.AreEqual(VerifyState.Ok, _step.VerifyState);
        Assert.HasCount(1, _wizard.CallsOf("patches verify"));
        Assert.IsEmpty(_wizard.CallsOf("devices wait"));
        Assert.AreEqual((AppPage.Dependencies, (object)new WizardReturnTarget(3, "V03-04-014")), _wizard.Opened.Single());

        // 설치에서 돌아오면 파일을 다시 확인한다.
        _step.Resume();
        await WizardFixture.WaitForAsync(() => _step.VerifyState == VerifyState.Ok);
        Assert.HasCount(2, _wizard.CallsOf("patches verify"));
        Assert.AreEqual(SimCarrier.Skt, _step.Sim1.Carrier);
    }

    [ScreenTestMethod]
    public async Task Root_is_checked_after_the_device()
    {
        await OpenRootAsync();

        Assert.AreEqual(EfsScreen.S016, _step.CurrentScreen);
        Assert.AreEqual(StatusCardKind.Done, _step.RootKind);
        Assert.IsNull(_step.RootLink);
        Assert.AreEqual($"root check --events {SerialArgument} --timeout=60", _wizard.CallsOf("root check").Single());
        Assert.IsNull(Session.OpenHistoryId);

        await _step.PrevCommand.ExecuteAsync(null);
        Assert.AreEqual(EfsScreen.S014, _step.CurrentScreen);
    }

    [ScreenTestMethod]
    [DataRow("root-denied", EfsScreen.S017, null)]
    [DataRow("device-lost", EfsScreen.S026, "common.device.failed.body")]
    [DataRow("device-not-found", EfsScreen.S026, "common.device.notfound.body")]
    [DataRow("unauthorized", EfsScreen.S026, "common.device.failed.body")]
    [DataRow("device-other-serial", EfsScreen.S026, "common.device.changed.body")]
    [DataRow("engine-exit", EfsScreen.S026, "common.run.engine.body")]
    public async Task Failed_root_check_starts_again_from_the_connection(string reason, EfsScreen expected, string? bodyKey)
    {
        _wizard.Answer("root check", session => session.Result(1, reason));
        await OpenRootAsync();

        Assert.AreEqual(expected, _step.CurrentScreen);
        if (bodyKey is null)
        {
            Assert.AreEqual(Text("efs.root.failed.title"), _step.RootTitle);
            Assert.AreEqual("common.link.magiskroot", _step.RootLink?.TextKey);
        }
        else
        {
            Assert.AreEqual(DeviceConnectState.Failed, _step.Connection.State);
            Assert.AreEqual(Text(bodyKey), _step.Connection.StatusBody);
        }

        _wizard.Answer("root check", session => session.Result(0));
        await _step.RetryCommand.ExecuteAsync(null);
        Assert.AreEqual(EfsScreen.S016, _step.CurrentScreen);
        Assert.HasCount(2, _wizard.CallsOf("devices wait"));
    }

    [ScreenTestMethod]
    public async Task Cancelling_the_root_check_returns_to_the_confirmation()
    {
        WaitForever("root check");
        await OpenConfirmAsync(SimCarrier.Skt);
        var work = _step.NextCommand.ExecuteAsync(null);
        await WizardFixture.WaitForAsync(() => _step.CurrentScreen == EfsScreen.S015);
        Assert.AreEqual(Text("efs.root.cancel"), _step.Primary?.Text);
        await _step.CancelCheckCommand.ExecuteAsync(null);
        await work;

        Assert.AreEqual(EfsScreen.S014, _step.CurrentScreen);
        await WizardFixture.WaitForAsync(() => _step.VerifyState == VerifyState.Ok);
    }

    [ScreenTestMethod]
    public async Task Uploading_passes_the_choices_and_shows_the_backup()
    {
        List<EfsScreen> screens = [];
        await OpenRootAsync(SimCarrier.Skt, SimCarrier.Lgu, step => (step.Sim2.IsFixed, step.UseGlobalBandset) = (true, true));
        _step.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(_step.CurrentScreen))
            {
                screens.Add(_step.CurrentScreen);
            }
        };
        await _step.NextCommand.ExecuteAsync(null);

        CollectionAssert.AreEqual(new[] { EfsScreen.S028, EfsScreen.S018, EfsScreen.S019, EfsScreen.S020 }, screens);
        var call = _wizard.CallsOf("run efs").Single();
        StringAssert.Contains(call, "--task=efs --source=wizard --history=new", StringComparison.Ordinal);
        Assert.EndsWith(
            $"{SerialArgument} --sim1=SKT --sim2=LGU --commit={Commit} --bandset=global --fixed=2 --open-diag=auto --diag-timeout=180 --yes",
            call);
        Assert.AreEqual("h1", Session.OpenHistoryId);
        Assert.IsTrue(_step.UploadRows.All(row => row is { IsDone: true, Value: 1, StateText: "완료" }));
        Assert.AreEqual(StatusLineKind.Done, _step.RunStatusKind);
        Assert.EndsWith(Text("common.efs.backup.keep"), _step.RunText);
        Assert.AreEqual(Text("common.efs.backup.open"), _step.BackupLinkText);

        // 백업 폴더를 지웠으면 상위 폴더를 연다.
        _wizard.OpensFolder = path => !path.EndsWith("XQ-EC72", StringComparison.Ordinal);
        await _step.OpenBackupFolderCommand.ExecuteAsync(null);
        CollectionAssert.AreEqual(new[] { @"C:\data\backup\XQ-EC72", @"C:\data\backup" }, _wizard.OpenedFolders);
    }

    [ScreenTestMethod]
    public async Task Upload_without_a_backup_shows_no_backup_guide()
    {
        _wizard.Answer("run efs", session => Upload(session, backup: "off"));
        await OpenRootAsync(set: step => step.UseBackup = false);
        await _step.NextCommand.ExecuteAsync(null);

        StringAssert.Contains(_wizard.CallsOf("run efs").Single(), "--no-backup", StringComparison.Ordinal);
        Assert.AreEqual(Text("efs.upload.done.body"), _step.RunText);
        Assert.IsNull(_step.BackupLinkText);
        Assert.IsFalse(_step.OpenBackupFolderCommand.CanExecute(null));
    }

    [ScreenTestMethod]
    public async Task Bar_is_filled_only_when_the_sim_is_finished()
    {
        var next = new SemaphoreSlim(0);
        _wizard.Script("run efs", async session =>
        {
            session.StepStart("open", "write", OpenKey, historyId: "h1");
            session.StepEnd("open", "write", nameKey: OpenKey);
            session.StepStart("sim1", "write", UploadKey, new { slot = 1, carrier = "SKT" });
            await next.WaitAsync();
            session.StepEnd("sim1", "write", nameKey: UploadKey);
            session.StepStart("close", "write", CloseKey);
            await next.WaitAsync();
            session.Result(0, data: new { sims = new[] { Sim(1, "SKT", "done"), Sim(2, null, "skipped") } });
        });
        await OpenRootAsync();
        var work = _step.NextCommand.ExecuteAsync(null);

        var row = await RowAsync(value => value.State == SimUploadState.Running);
        Assert.AreEqual("업로드 중", row.StateText);
        Assert.AreEqual(0, row.Value);
        Assert.AreEqual(Text("common.status.skipped"), _step.UploadRows[1].StateText);
        Assert.AreEqual(_wizard.Strings.Format(
            "efs.upload.running.body", new Dictionary<string, object> { ["slot"] = 1, ["carrier"] = "SKT" }), _step.RunText);
        Assert.IsTrue(_step.StopCommand.CanExecute(null));

        // 포트 설정을 되돌리는 동안에는 멈출 수 없고 진행 문구를 그대로 둔다.
        next.Release();
        await WizardFixture.WaitForAsync(() => _step.IsClosingDiag);
        Assert.IsFalse(_step.StopCommand.CanExecute(null));
        Assert.IsNull(_step.StopKind);
        Assert.AreEqual(EngineTaskKind.Write, _step.RunningKind);
        Assert.AreEqual(EfsScreen.S019, _step.CurrentScreen);
        Assert.IsTrue(row is { IsDone: true, Value: 1, StateText: "완료" });

        next.Release();
        await work;
        Assert.AreEqual(EfsScreen.S020, _step.CurrentScreen);
        Assert.IsFalse(_step.IsClosingDiag);
    }

    [ScreenTestMethod]
    public async Task Stop_dialog_is_ignored_once_the_port_is_being_restored()
    {
        var close = new TaskCompletionSource();
        var end = new TaskCompletionSource();
        _wizard.Script("run efs", async session =>
        {
            session.StepStart("sim1", "write", UploadKey, new { slot = 1, carrier = "SKT" });
            await close.Task;
            session.StepEnd("sim1", "write", nameKey: UploadKey);
            session.StepStart("close", "write", CloseKey);
            await end.Task;
            session.Result(0, data: new { sims = new[] { Sim(1, "SKT", "done") } });
        });
        await OpenRootAsync();
        var work = _step.NextCommand.ExecuteAsync(null);
        await WizardFixture.WaitForAsync(() => _step.StopCommand.CanExecute(null));
        _wizard.Confirm = async () =>
        {
            close.SetResult();
            await WizardFixture.WaitForAsync(() => _step.IsClosingDiag);
            return true;
        };
        await _step.StopCommand.ExecuteAsync(null);

        Assert.IsFalse(_step.IsStopping);
        end.SetResult();
        await work;
        Assert.AreEqual(EfsScreen.S020, _step.CurrentScreen);
    }

    [ScreenTestMethod]
    public async Task Partial_upload_keeps_the_finished_sim_and_retries_the_rest()
    {
        _wizard.Answer("run efs", session => Upload(session, exit: 2, reason: "output-error", second: "failed"));
        await OpenRootAsync(SimCarrier.Skt, SimCarrier.Kt, step => (step.Sim1.IsFixed, step.Sim2.IsFixed) = (true, true));
        await _step.NextCommand.ExecuteAsync(null);

        Assert.AreEqual(EfsScreen.S021, _step.CurrentScreen);
        Assert.IsTrue(_step.IsPartialUpload);
        Assert.AreEqual(StatusLineKind.Warning, _step.RunStatusKind);
        StringAssert.StartsWith(_step.RunText, "SIM 슬롯 1의 업로드만 완료하고 SIM 슬롯 2", StringComparison.Ordinal);
        Assert.EndsWith(Text("efs.upload.partial.next"), _step.RunText);
        Assert.AreEqual("오류", _step.UploadRows[1].StateText);
        Assert.IsTrue(_step.UploadRows[1] is { ShowError: true, Value: 1 });
        Assert.IsFalse(_step.Tertiary!.IsAccent);
        Assert.IsTrue(_step.NextCommand.CanExecute(null));

        _wizard.Answer("run efs", session => Upload(session, from: 2));
        await _step.RetryCommand.ExecuteAsync(null);

        var retry = _wizard.CallsOf("run efs")[^1];
        StringAssert.Contains(retry, $"--history=h1", StringComparison.Ordinal);
        StringAssert.Contains(retry, $"{SerialArgument} --sim2=KT --commit={Commit} --fixed=2 --open-diag", StringComparison.Ordinal);
        Assert.IsFalse(retry.Contains("--restart", StringComparison.Ordinal));
        Assert.AreEqual(EfsScreen.S020, _step.CurrentScreen);
        Assert.IsTrue(_step.UploadRows.All(row => row.IsDone));

        // 다시 업로드는 선택한 SIM을 모두 넘긴다.
        await _step.ReuploadCommand.ExecuteAsync(null);
        StringAssert.Contains(_wizard.CallsOf("run efs")[^1], "--sim1=SKT --sim2=KT", StringComparison.Ordinal);
    }

    [ScreenTestMethod]
    [DataRow(1, "backup-failed", "common.efs.backup.failed.body", StatusLineKind.Failed)]
    [DataRow(1, "diag-not-found", "efs.upload.diagfailed.body", StatusLineKind.Failed)]
    [DataRow(1, "diag-multiple", "common.efs.diagmultiple.body", StatusLineKind.Failed)]
    [DataRow(1, "diag-open-failed", "common.efs.diagopen.body", StatusLineKind.Failed)]
    [DataRow(1, "root-denied", "efs.upload.rootfailed.body", StatusLineKind.Failed)]
    [DataRow(1, "command-failed", "efs.upload.failed.body", StatusLineKind.Failed)]
    [DataRow(1, "output-error", "efs.upload.failed.body", StatusLineKind.Failed)]
    [DataRow(1, "timeout", "common.run.timeout.body", StatusLineKind.Failed)]
    [DataRow(1, "device-lost", "common.run.devicelost.body", StatusLineKind.Failed)]
    [DataRow(1, "locked", "common.run.locked.body", StatusLineKind.Failed)]
    [DataRow(1, "history-unwritable", "common.run.history.body", StatusLineKind.Failed)]
    [DataRow(1, "tool-missing", "common.run.toolmissing.body", StatusLineKind.Failed)]
    [DataRow(1, "engine-exit", "common.run.engine.body", StatusLineKind.Failed)]
    [DataRow(5, "invalid-args", "common.run.engine.body", StatusLineKind.Failed)]
    [DataRow(1, "something-new", "common.run.engine.body", StatusLineKind.Failed)]
    public async Task Failed_upload_explains_the_reason(int exit, string reason, string textKey, StatusLineKind kind)
    {
        _wizard.Answer("run efs", session => session.Result(exit, reason, warnings: ["history-unsaved"]));
        await OpenRootAsync();
        await _step.NextCommand.ExecuteAsync(null);

        Assert.AreEqual(EfsScreen.S021, _step.CurrentScreen);
        Assert.AreEqual(Text(textKey), _step.RunText);
        Assert.AreEqual(kind, _step.RunStatusKind);
        Assert.AreEqual(Text("common.run.historyunsaved.body"), _step.RunAppendedText);
        Assert.AreEqual(SimUploadState.Waiting, _step.UploadRows[0].State);
        Assert.IsNull(_step.Tertiary);

        await _step.LeaveAsync();
        Assert.AreEqual(WizardStepState.Todo, Session.Results[2].State);
    }

    /// <summary>한 SIM을 올린 뒤에 포트를 열지 못했다. 이어 붙는 줄의 높이는 다른 업로드 화면에서 비워 두지 않는다.</summary>
    [ScreenTestMethod]
    public async Task Port_that_did_not_open_for_the_second_sim_is_a_partial_upload()
    {
        _wizard.Answer("run efs", session => Upload(session, exit: 2, reason: "diag-open-failed", second: "failed"));
        await OpenRootAsync(SimCarrier.Skt, SimCarrier.Kt);
        await _step.NextCommand.ExecuteAsync(null);

        Assert.AreEqual(EfsScreen.S021, _step.CurrentScreen);
        Assert.AreEqual(StatusLineKind.Warning, _step.RunStatusKind);
        Assert.AreEqual($"{Text("common.efs.diagopen.body")}\n{Text("efs.upload.partial.next")}", _step.RunText);
        CollectionAssert.Contains(_step.RunTexts.ToArray(), Text("common.efs.diagopen.body"));
        CollectionAssert.DoesNotContain(_step.RunTexts.ToArray(), _step.RunText);
    }

    [ScreenTestMethod]
    public async Task Stopped_upload_asks_first_and_leaves_the_next_sim_waiting()
    {
        _wizard.Script("run efs", async session =>
        {
            session.StepStart("open", "write", OpenKey, historyId: "h1");
            session.StepStart("sim1", "write", UploadKey, new { slot = 1, carrier = "SKT" });
            await CancelAsync(session);
            session.StepEnd("sim1", "write", nameKey: UploadKey);
            session.Result(4, data: new { sims = new[] { Sim(1, "SKT", "done"), Sim(2, "KT", "waiting") } }, cancelRequested: true);
        });
        await OpenRootAsync(SimCarrier.Skt, SimCarrier.Kt);
        var work = _step.NextCommand.ExecuteAsync(null);
        await RowAsync(row => row.State == SimUploadState.Running);
        await _step.StopCommand.ExecuteAsync(null);
        await work;

        CollectionAssert.AreEqual(new object[] { StopKind.Task }, _wizard.Asked);
        Assert.AreEqual($"{Text("efs.upload.stopped.body")}\n{Text("efs.upload.partial.next")}", _step.RunText);
        Assert.AreEqual(StatusLineKind.Warning, _step.RunStatusKind);
        Assert.IsTrue(_step.UploadRows[0] is { IsDone: true, Value: 1 });
        Assert.AreEqual(Text("efs.upload.state.waiting"), _step.UploadRows[1].StateText);
        Assert.AreEqual(0, _step.UploadRows[1].Value);

        // 업로드를 시작했으므로 떠나면 단계는 실패다.
        await _step.LeaveAsync();
        Assert.AreEqual(WizardStepState.Failed, Session.Results[2].State);
        Assert.EndsWith("h1 --outcome=partial --message-key=efs.upload.stopped.body", _wizard.CallsOf("history finish").Single());
    }

    [ScreenTestMethod]
    public async Task Guide_to_switch_the_usb_mode_is_shown_until_the_port_opens()
    {
        var next = new SemaphoreSlim(0);
        _wizard.Script("run efs", async session =>
        {
            session.StepStart("open", "write", OpenKey, historyId: "h1");
            await next.WaitAsync();
            session.Action("usb-mode");
            await next.WaitAsync();
            session.StepEnd("open", "write", nameKey: OpenKey);
            session.StepStart("sim1", "write", UploadKey, new { slot = 1, carrier = "SKT" });

            // 업로드를 시작한 뒤에 받으면 안내로 되돌아가지 않는다.
            session.Action("usb-mode");
            session.StepEnd("sim1", "write", nameKey: UploadKey);
            session.StepStart("close", "write", CloseKey);
            await next.WaitAsync();
            session.Result(0, data: new { sims = new[] { Sim(1, "SKT", "done"), Sim(2, null, "skipped") } });
        });
        await OpenRootAsync();
        var work = _step.NextCommand.ExecuteAsync(null);
        await WizardFixture.WaitForAsync(() => _step.CurrentScreen == EfsScreen.S018);
        Assert.AreEqual(Text("efs.diag.body"), _step.RunText);

        next.Release();
        await WizardFixture.WaitForAsync(() => _step.RunText == Text("common.efs.diagguide.body"));
        Assert.AreEqual(EfsScreen.S018, _step.CurrentScreen);
        Assert.AreEqual(StatusLineKind.Running, _step.RunStatusKind);
        Assert.IsTrue(_step.StopCommand.CanExecute(null));
        CollectionAssert.Contains(_step.RunTexts.ToArray(), _step.RunText);

        next.Release();
        await WizardFixture.WaitForAsync(() => _step.IsClosingDiag);
        Assert.AreEqual(EfsScreen.S019, _step.CurrentScreen);
        StringAssert.StartsWith(_step.RunText, "SIM 슬롯 1에 SKT", StringComparison.Ordinal);

        next.Release();
        await work;
        Assert.AreEqual(EfsScreen.S020, _step.CurrentScreen);
    }

    [ScreenTestMethod]
    public async Task Engine_exit_marks_the_running_sim_as_unknown()
    {
        _wizard.Answer("run efs", session =>
        {
            session.StepStart("sim1", "write", UploadKey, new { slot = 1, carrier = "SKT" }, "h1");
            session.StepEnd("sim1", "write", nameKey: UploadKey);
            session.StepStart("sim2", "write", UploadKey, new { slot = 2, carrier = "KT" });
        });
        await OpenRootAsync(SimCarrier.Skt, SimCarrier.Kt);
        await _step.NextCommand.ExecuteAsync(null);

        Assert.AreEqual(SimUploadState.Done, _step.UploadRows[0].State);
        Assert.AreEqual(SimUploadState.Unknown, _step.UploadRows[1].State);
        StringAssert.StartsWith(_step.RunText, Text("common.run.engine.body"), StringComparison.Ordinal);
        Assert.EndsWith(Text("efs.upload.partial.next"), _step.RunText);
        await _step.LeaveAsync();
        StringAssert.Contains(_wizard.CallsOf("history finish").Single(), "--outcome=partial", StringComparison.Ordinal);
    }

    [ScreenTestMethod]
    [DataRow("serial", EfsScreen.S026)]
    [DataRow("file", EfsScreen.S014)]
    [DataRow("commit", EfsScreen.S014)]
    [DataRow("mode", EfsScreen.S016)]
    public async Task Changed_device_or_files_send_the_user_back(string mismatch, EfsScreen expected)
    {
        await OpenRootAsync();
        _wizard.Answer("run efs", session => session.Result(1, "recheck", new { mismatch }));
        await _step.NextCommand.ExecuteAsync(null);

        Assert.AreEqual(expected, _step.CurrentScreen);
        Assert.HasCount(1, _wizard.CallsOf("patches verify"));
        Assert.HasCount(mismatch == "mode" ? 2 : 1, _wizard.CallsOf("devices wait"));
        Assert.IsEmpty(_step.UploadRows);
        if (mismatch == "serial")
        {
            Assert.AreEqual(Text("common.device.changed.body"), _step.Connection.StatusBody);
        }
        else if (expected == EfsScreen.S014)
        {
            Assert.AreEqual(mismatch == "file" ? VerifyState.Mismatch : VerifyState.Missing, _step.VerifyState);
            Assert.IsFalse(_step.NextCommand.CanExecute(null));
        }
    }

    [ScreenTestMethod]
    [DataRow("device-not-found", "common.device.notfound.body")]
    [DataRow("unauthorized", "common.device.failed.body")]
    public async Task Device_missing_at_the_recheck_returns_to_the_connection(string reason, string bodyKey)
    {
        await OpenRootAsync();
        _wizard.Answer("run efs", session => session.Result(1, reason));
        await _step.NextCommand.ExecuteAsync(null);

        Assert.AreEqual(EfsScreen.S026, _step.CurrentScreen);
        Assert.AreEqual(Text(bodyKey), _step.Connection.StatusBody);
        Assert.HasCount(1, _wizard.CallsOf("devices wait"));
    }

    [ScreenTestMethod]
    public async Task Upload_restarts_from_the_beginning_after_the_settings_were_opened_again()
    {
        _wizard.Answer("run efs", session => Upload(session, exit: 1, reason: "command-failed", second: "failed"));
        await OpenRootAsync(SimCarrier.Skt, SimCarrier.Kt);
        await _step.NextCommand.ExecuteAsync(null);
        await _step.PrevCommand.ExecuteAsync(null);
        Assert.AreEqual(EfsScreen.S014, _step.CurrentScreen);
        await WizardFixture.WaitForAsync(() => _step.VerifyState == VerifyState.Ok);
        await _step.NextCommand.ExecuteAsync(null);
        Assert.AreEqual(EfsScreen.S016, _step.CurrentScreen);

        // 재확인에서 끝난 실행은 이어 할 것이 그대로이므로 다음 실행에도 붙인다.
        _wizard.Answer("run efs", session => session.Result(1, "locked"));
        await _step.NextCommand.ExecuteAsync(null);
        _wizard.Answer("run efs", session => Upload(session));
        await _step.RetryCommand.ExecuteAsync(null);
        await _step.ReuploadCommand.ExecuteAsync(null);

        CollectionAssert.AreEqual(
            new[] { false, true, true, false },
            _wizard.CallsOf("run efs").Select(call => call.EndsWith("--restart --yes", StringComparison.Ordinal)).ToArray());
    }

    [ScreenTestMethod]
    public async Task Leaving_during_the_recheck_is_not_asked()
    {
        await OpenRootAsync();
        WaitForever("run efs");
        var work = _step.NextCommand.ExecuteAsync(null);
        await WizardFixture.WaitForAsync(() => _step.IsBusy);

        Assert.AreEqual(EfsScreen.S016, _step.CurrentScreen);
        Assert.AreEqual(EngineTaskKind.None, _step.RunningKind);
        Assert.IsFalse(_step.NextCommand.CanExecute(null));
        await _step.PrevCommand.ExecuteAsync(null);
        await work;

        Assert.AreEqual(EfsScreen.S014, _step.CurrentScreen);
        Assert.IsEmpty(_wizard.Asked);
    }

    [ScreenTestMethod]
    public async Task Writing_that_starts_while_leaving_keeps_the_step_open()
    {
        await OpenRootAsync();
        var release = new TaskCompletionSource();
        _wizard.Script("run efs", async session =>
        {
            await CancelAsync(session);
            session.StepStart("open", "write", OpenKey);
            await release.Task;
            session.Result(4, data: new { sims = new[] { Sim(1, "SKT", "waiting") } }, cancelRequested: true);
        });
        var work = _step.NextCommand.ExecuteAsync(null);
        await WizardFixture.WaitForAsync(() => _step.IsBusy);
        await _step.PrevCommand.ExecuteAsync(null);

        Assert.AreEqual(EfsScreen.S018, _step.CurrentScreen);
        Assert.IsTrue(_step.IsStopping);
        Assert.AreEqual(Text("common.status.stopping"), _step.StatusText);

        release.SetResult();
        await work;
        Assert.AreEqual(EfsScreen.S021, _step.CurrentScreen);
        Assert.AreEqual(Text("efs.upload.stopped.body"), _step.RunText);
    }

    [ScreenTestMethod]
    public async Task Main_button_does_not_leave_once_writing_has_started()
    {
        await OpenRootAsync();
        var page = new WizardPageViewModel(_wizard.Context, _ => _step);
        page.Enter(null);
        var release = new TaskCompletionSource();
        _wizard.Script("run efs", async session =>
        {
            await CancelAsync(session);
            session.StepStart("open", "write", OpenKey);
            await release.Task;
            session.Result(4, cancelRequested: true);
        });
        var work = _step.NextCommand.ExecuteAsync(null);
        await WizardFixture.WaitForAsync(() => _step.IsBusy);
        await page.MainCommand.ExecuteAsync(null);

        Assert.IsEmpty(_wizard.Opened);
        Assert.IsFalse(_step.IsLeaving);
        Assert.IsFalse(page.MainCommand.CanExecute(null));

        release.SetResult();
        await work;
        Assert.AreEqual(EfsScreen.S021, _step.CurrentScreen);
        await page.MainCommand.ExecuteAsync(null);
        Assert.AreEqual(AppPage.Home, _wizard.Opened.Single().Page);
    }

    [ScreenTestMethod]
    public async Task Cancelling_the_backup_returns_to_where_it_started()
    {
        await OpenRootAsync();
        BackupForever();
        await CancelBackupAsync(_step.NextCommand.ExecuteAsync(null));
        Assert.AreEqual(EfsScreen.S016, _step.CurrentScreen);

        _wizard.Answer("run efs", session => Upload(session));
        await _step.NextCommand.ExecuteAsync(null);
        BackupForever();
        await CancelBackupAsync(_step.ReuploadCommand.ExecuteAsync(null));

        Assert.AreEqual(EfsScreen.S020, _step.CurrentScreen);
        Assert.IsTrue(_step.UploadRows[0].IsDone);
        StringAssert.StartsWith(_step.RunText, Text("efs.upload.done.body"), StringComparison.Ordinal);
        Assert.IsEmpty(_wizard.Asked);

        async Task CancelBackupAsync(Task work)
        {
            await WizardFixture.WaitForAsync(() => _step.CurrentScreen == EfsScreen.S028);
            Assert.AreEqual(EngineTaskKind.Read, _step.RunningKind);
            Assert.AreEqual(Text("efs.backup.cancel"), _step.Primary?.Text);
            Assert.AreEqual($"모뎀 데이터를 백업하는 중... (2/4)\n{Text("efs.backup.next")}", _step.RunText);
            await _step.CancelBackupCommand.ExecuteAsync(null);
            await work;
        }
    }

    [ScreenTestMethod]
    [DataRow(false, "failed", WizardStepState.Failed)]
    [DataRow(true, "partial", WizardStepState.Failed)]
    public async Task Leaving_after_an_upload_closes_the_history(bool isDone, string outcome, WizardStepState expected)
    {
        if (!isDone)
        {
            _wizard.Answer("run efs", session => Upload(session, exit: 1, reason: "command-failed", first: "failed"));
        }

        await OpenRootAsync();
        await _step.NextCommand.ExecuteAsync(null);
        await _step.LeaveAsync();

        Assert.AreEqual(expected, Session.Results[2].State);
        StringAssert.Contains(_wizard.CallsOf("history finish").Single(), $"--outcome={outcome}", StringComparison.Ordinal);

        // 다시 들어와 건너뛰어도 실패로 남는다.
        Open();
        await _step.SkipCommand.ExecuteAsync(null);
        Assert.AreEqual(expected, Session.Results[2].State);
        CollectionAssert.AreEqual(new[] { 4 }, _wizard.OpenedSteps);
    }

    [ScreenTestMethod]
    public async Task Leaving_from_the_backup_cancels_the_history()
    {
        await OpenRootAsync();
        BackupForever();
        var work = _step.NextCommand.ExecuteAsync(null);
        await WizardFixture.WaitForAsync(() => _step.CurrentScreen == EfsScreen.S028);
        _step.IsLeaving = true;
        await _step.CancelRunningAsync();
        await work;
        await _step.LeaveAsync();

        Assert.EndsWith("--outcome=cancelled", _wizard.CallsOf("history finish").Single());
        Assert.AreEqual(WizardStepState.Todo, Session.Results[2].State);
    }

    [ScreenTestMethod]
    public async Task Volte_starts_after_the_cable_is_connected_again()
    {
        var next = new SemaphoreSlim(0);
        await OpenUploadedAsync();
        _wizard.Script("devices wait", async session =>
        {
            session.Action("usb-reconnect", new { state = "waiting-detach" });
            await next.WaitAsync();
            session.Action("usb-reconnect", new { state = "other-device" });
            await next.WaitAsync();
            session.Action("usb-reconnect", new { state = "detached" });
            await next.WaitAsync();
            session.Result(0, data: new { device = WizardFixture.Device() });
        });
        var uploadLog = _step.LogLines.ToList();
        var work = _step.NextCommand.ExecuteAsync(null);

        Assert.AreEqual(EfsScreen.S022, _step.CurrentScreen);
        Assert.AreEqual(EngineTaskKind.Read, _step.RunningKind);
        Assert.AreEqual(Text("efs.volte.reconnect.wait"), _step.ReconnectBody);
        Assert.IsFalse(_step.ReconnectSteps[0].IsDone);
        next.Release();
        await WizardFixture.WaitForAsync(() => _step.ReconnectKind == StatusCardKind.Warning);
        Assert.AreEqual(Text("efs.volte.reconnect.otherdevice"), _step.ReconnectBody);
        next.Release();
        await WizardFixture.WaitForAsync(() => _step.ReconnectKind == StatusCardKind.Running);
        Assert.AreEqual(Text("efs.volte.reconnect.detached"), _step.ReconnectBody);
        Assert.IsTrue(_step.ReconnectSteps[0].IsDone);
        next.Release();
        await work;

        Assert.EndsWith($"devices wait --events --mode=adb --reconnect {SerialArgument} --timeout=0", _wizard.CallsOf("devices wait")[^1]);
        var call = _wizard.CallsOf("run volte").Single();
        StringAssert.Contains(call, "--task=efs --source=wizard --history=h1", StringComparison.Ordinal);
        Assert.EndsWith($"{SerialArgument} --close-diag --reboot-after --reconnect-timeout=180 --yes", call);

        Assert.AreEqual(EfsScreen.S025, _step.CurrentScreen);
        Assert.IsNotEmpty(uploadLog);
        CollectionAssert.AreEqual(new[] { "재확인", "volte" }, _step.LogLines.Select(line => line.Text).ToArray());
        Assert.AreEqual(WizardStepState.Done, Session.Results[2].State);
        CollectionAssert.AreEqual(new[] { new SimResult(1, "SKT", "done") }, Session.Results[2].Sims.ToArray());
        Assert.EndsWith("h1 --outcome=done --message-key=efs.result.body", _wizard.CallsOf("history finish").Single());
    }

    [ScreenTestMethod]
    [DataRow(false, EfsScreen.S020)]
    [DataRow(true, EfsScreen.S021)]
    public async Task Stopping_the_reconnect_returns_to_the_upload(bool isPartial, EfsScreen expected)
    {
        await OpenUploadedAsync(isPartial);
        var (text, log) = (_step.RunText, _step.LogLines.ToList());
        WaitForever("devices wait");
        var work = _step.NextCommand.ExecuteAsync(null);
        await WizardFixture.WaitForAsync(() => _step.StopCommand.CanExecute(null));
        await _step.StopCommand.ExecuteAsync(null);
        await work;

        Assert.IsEmpty(_wizard.Asked);
        Assert.AreEqual(expected, _step.CurrentScreen);
        Assert.AreEqual(text, _step.RunText);
        CollectionAssert.AreEqual(log, _step.LogLines);
    }

    [ScreenTestMethod]
    public async Task Another_device_at_the_recheck_waits_for_the_first_one_again()
    {
        await OpenUploadedAsync();
        var runs = 0;
        _wizard.Answer("run volte", session =>
        {
            if (++runs == 1)
            {
                session.Result(1, "recheck", new { mismatch = "serial" });
            }
            else
            {
                Volte(session);
            }
        });
        await _step.NextCommand.ExecuteAsync(null);

        Assert.AreEqual(EfsScreen.S025, _step.CurrentScreen);
        Assert.AreEqual(2, runs);
        Assert.HasCount(3, _wizard.CallsOf("devices wait"));
    }

    [ScreenTestMethod]
    public async Task Volte_failure_can_be_retried_without_reconnecting()
    {
        await OpenUploadedAsync();
        _wizard.Answer("run volte", session => Volte(session, exit: 1, reason: "command-failed"));
        await _step.NextCommand.ExecuteAsync(null);

        Assert.AreEqual(EfsScreen.S024, _step.CurrentScreen);
        Assert.AreEqual(Text("efs.volte.failed.body"), _step.RunText);

        var waits = _wizard.CallsOf("devices wait").Count;
        _wizard.Answer("run volte", session => Volte(session, diagReset: "failed"));
        await _step.RetryCommand.ExecuteAsync(null);

        Assert.AreEqual(EfsScreen.S025, _step.CurrentScreen);
        Assert.HasCount(waits, _wizard.CallsOf("devices wait"));
        Assert.IsTrue(_step.HasDiagResetFailed);
    }

    [ScreenTestMethod]
    [DataRow(1, "root-denied", "efs.volte.rootfailed.body", StatusLineKind.Failed)]
    [DataRow(1, "timeout", "common.run.timeout.body", StatusLineKind.Failed)]
    [DataRow(1, "engine-exit", "common.run.engine.body", StatusLineKind.Failed)]
    [DataRow(4, null, "efs.volte.stopped.body", StatusLineKind.Warning)]
    public async Task Failed_volte_explains_the_reason(int exit, string? reason, string textKey, StatusLineKind kind)
    {
        await OpenUploadedAsync();
        _wizard.Answer("run volte", session => Volte(session, exit, reason));
        await _step.NextCommand.ExecuteAsync(null);

        Assert.AreEqual(EfsScreen.S024, _step.CurrentScreen);
        Assert.AreEqual(Text(textKey), _step.RunText);
        Assert.AreEqual(kind, _step.RunStatusKind);

        // '이전'은 재연결 안내이고, 거기서 멈추면 업로드 결과와 그 로그로 돌아간다.
        WaitForever("devices wait");
        var back = _step.PrevCommand.ExecuteAsync(null);
        await WizardFixture.WaitForAsync(() => _step.CurrentScreen == EfsScreen.S022 && _step.StopCommand.CanExecute(null));
        await _step.StopCommand.ExecuteAsync(null);
        await back;
        Assert.AreEqual(EfsScreen.S020, _step.CurrentScreen);
        CollectionAssert.AreEqual(new[] { "upload" }, _step.LogLines.Select(line => line.Text).ToArray());
        Assert.IsTrue(_step.ReuploadCommand.CanExecute(null));
    }

    [ScreenTestMethod]
    public async Task Waiting_for_the_reboot_can_be_stopped_or_left()
    {
        await OpenUploadedAsync();
        _wizard.Script("run volte", async session =>
        {
            session.StepStart("set", "write", VolteKey);
            session.StepEnd("set", "write", nameKey: VolteKey);
            session.StepStart("reboot", "write", RebootKey);
            session.StepEnd("reboot", "write", nameKey: RebootKey);
            session.StepStart("wait", "read", WaitKey);
            await CancelAsync(session);
            session.Result(
                4,
                items: new[] { WizardFixture.Item(RebootKey, "done"), WizardFixture.Item(WaitKey, "skipped") },
                cancelRequested: true);
        });
        var work = _step.NextCommand.ExecuteAsync(null);
        await WizardFixture.WaitForAsync(() => _step.CurrentScreen == EfsScreen.S023 && _step.RunningKind == EngineTaskKind.Read);
        Assert.AreEqual(Text("efs.volte.rebooting.body"), _step.RunText);
        await _step.StopCommand.ExecuteAsync(null);
        await work;

        Assert.IsEmpty(_wizard.Asked);
        Assert.AreEqual(EfsScreen.S025, _step.CurrentScreen);
        Assert.AreEqual(Text("common.status.skipped"), Row("efs.result.redetect").Value);
        Assert.IsFalse(_step.HasRedetectFailed);
        Assert.AreEqual(WizardStepState.Done, Session.Results[2].State);
    }

    [ScreenTestMethod]
    public async Task Result_shows_a_partial_patch_and_keeps_sims_finished_before()
    {
        Session.UseDevice(WizardFixture.Serial);
        Session.SetResult(3, WizardStepState.Done, sims: [new SimResult(1, "SKT", "done"), new SimResult(2, "KT", "failed")]);
        Session.EfsCheckedItems.Add("Data");
        _wizard.Answer("run volte", session => Volte(session, exit: 2, wait: "failed"));
        await OpenRootAsync(SimCarrier.None, SimCarrier.Lgu);
        await _step.NextCommand.ExecuteAsync(null);
        await _step.NextCommand.ExecuteAsync(null);

        Assert.AreEqual(EfsScreen.S025, _step.CurrentScreen);
        Assert.IsEmpty(Session.EfsCheckedItems);
        CollectionAssert.AreEqual(
            new[] { new SimResult(1, "SKT", "done"), new SimResult(2, "LGU", "done") }, Session.Results[2].Sims.ToArray());
        Assert.AreEqual(new EfsResultRow("SIM 슬롯 1", Text("common.carrier.none"), null), _step.ResultRows[1]);
        Assert.AreEqual(new EfsResultRow("SIM 슬롯 2 · U+ 업로드", Text("common.status.done"), StatusLineKind.Done), _step.ResultRows[2]);
        Assert.AreEqual(StatusLineKind.Warning, Row("efs.result.redetect").Kind);
        Assert.IsTrue(_step.HasRedetectFailed);
        Assert.AreEqual(Text("common.status.usercheck"), Row("efs.result.call").Value);
        Assert.AreEqual(Text("efs.result.body"), _step.ResultText);
    }

    [ScreenTestMethod]
    public async Task Partial_upload_finishes_the_step_partially()
    {
        await OpenUploadedAsync(isPartial: true);
        await _step.NextCommand.ExecuteAsync(null);

        Assert.AreEqual(WizardStepState.Partial, Session.Results[2].State);
        Assert.IsFalse(_step.HasRedetectFailed);
        Assert.AreEqual(Text("efs.result.partial.body"), _step.ResultText);
        Assert.AreEqual(new EfsResultRow("SIM 슬롯 2 · KT 업로드", Text("common.status.failed"), StatusLineKind.Failed), _step.ResultRows[2]);
        StringAssert.Contains(_wizard.CallsOf("history finish").Single(), "--outcome=partial", StringComparison.Ordinal);
    }

    [ScreenTestMethod]
    public async Task Sim_left_by_a_stop_is_shown_as_skipped()
    {
        _wizard.Answer("run efs", session => Upload(session, exit: 4, second: "waiting"));
        await OpenRootAsync(SimCarrier.Skt, SimCarrier.Kt);
        await _step.NextCommand.ExecuteAsync(null);
        await _step.NextCommand.ExecuteAsync(null);

        Assert.AreEqual(EfsScreen.S025, _step.CurrentScreen);
        Assert.AreEqual(new EfsResultRow("SIM 슬롯 2 · KT 업로드", Text("common.status.skipped"), null), _step.ResultRows[2]);
        Assert.AreEqual(
            "일부 적용 · SIM 1 SKT 완료, SIM 2 KT 건너뜀", new WizardDonePageViewModel(_wizard.Context).Rows[2].Value);
    }

    [ScreenTestMethod]
    [DataRow(true, EfsScreen.S014)]
    [DataRow(false, EfsScreen.S025)]
    public async Task Only_the_first_move_runs_while_the_recheck_is_cancelled(bool goesBackFirst, EfsScreen expected)
    {
        await OpenUploadedAsync(isPartial: true);
        var cancelled = new TaskCompletionSource();
        _wizard.Script("run efs", async session =>
        {
            await CancelAsync(session);
            await cancelled.Task;
            session.Result(4, cancelRequested: true);
        });
        var retry = _step.RetryCommand.ExecuteAsync(null);
        await WizardFixture.WaitForAsync(() => _step.IsBusy);
        var (first, second) = goesBackFirst ? (_step.PrevCommand, _step.NextCommand) : (_step.NextCommand, _step.PrevCommand);
        var moves = new[] { first.ExecuteAsync(null), second.ExecuteAsync(null) };
        cancelled.SetResult();
        await Task.WhenAll([retry, .. moves]);

        Assert.AreEqual(expected, _step.CurrentScreen);
        Assert.HasCount(goesBackFirst ? 0 : 1, _wizard.CallsOf("run volte"));
        Assert.AreEqual(goesBackFirst ? WizardStepState.Todo : WizardStepState.Partial, Session.Results[2].State);
    }

    [ScreenTestMethod]
    public async Task Backup_guide_is_kept_when_uploading_again_ends_before_writing()
    {
        await OpenUploadedAsync();
        Assert.IsTrue(_step.HasBackup);
        _wizard.Answer("run efs", session => session.Result(1, "locked"));
        await _step.ReuploadCommand.ExecuteAsync(null);
        Assert.AreEqual(EfsScreen.S021, _step.CurrentScreen);

        WaitForever("devices wait");
        var work = _step.NextCommand.ExecuteAsync(null);
        await WizardFixture.WaitForAsync(() => _step.StopCommand.CanExecute(null));
        await _step.StopCommand.ExecuteAsync(null);
        await work;

        Assert.AreEqual(EfsScreen.S020, _step.CurrentScreen);
        Assert.IsTrue(_step.OpenBackupFolderCommand.CanExecute(null));
        Assert.EndsWith(Text("common.efs.backup.keep"), _step.RunText);

        // 백업 없이 새로 업로드했으면 앞의 백업을 안내하지 않는다.
        _wizard.Answer("run efs", session => Upload(session, backup: "off"));
        await _step.ReuploadCommand.ExecuteAsync(null);
        Assert.IsFalse(_step.HasBackup);
    }

    [ScreenTestMethod]
    public async Task Checked_items_are_kept_until_the_next_patch()
    {
        await OpenUploadedAsync();
        await _step.NextCommand.ExecuteAsync(null);
        await _step.NextCommand.ExecuteAsync(null);
        Assert.AreEqual(EfsScreen.S027, _step.CurrentScreen);
        Assert.HasCount(6, _step.CheckItems);
        CollectionAssert.AreEqual(new[] { 1, 2, 3, 4, 5, 6 }, _step.CheckItems.Select(item => item.Position).ToArray());
        Assert.IsTrue(_step.CheckItems.All(item => item.Count == 6));
        Assert.AreEqual("*#*#4636#*#*", _step.CheckItems[1].Code);
        Assert.IsFalse(_step.CheckItems[1].Text.Contains('{', StringComparison.Ordinal));
        _step.CheckItems[2].IsChecked = true;

        await _step.PrevCommand.ExecuteAsync(null);
        Assert.AreEqual(EfsScreen.S025, _step.CurrentScreen);
        await _step.NextCommand.ExecuteAsync(null);
        CollectionAssert.AreEqual(new[] { false, false, true, false, false, false }, _step.CheckItems.Select(item => item.IsChecked).ToArray());
        await _step.NextCommand.ExecuteAsync(null);

        CollectionAssert.AreEqual(new[] { 4 }, _wizard.OpenedSteps);
        Assert.HasCount(1, _wizard.CallsOf("history finish"));
    }

    [ScreenTestMethod]
    public async Task Language_change_updates_every_text()
    {
        await OpenUploadedAsync(isPartial: true);
        _wizard.Strings.SetLanguage("en-US");

        Assert.EndsWith(Text("efs.upload.partial.next"), _step.RunText);
        StringAssert.StartsWith(_step.UploadRows[0].Name, "SIM", StringComparison.Ordinal);
        Assert.AreEqual(Text("common.button.retry"), _step.Primary?.Text);
    }

    // 기종에 따라 다른 것

    [ScreenTestMethod]
    public async Task Fixed_patch_is_on_for_softbank_models_until_the_user_decides()
    {
        Session.UseDevice(Known(ModelTraits.SoftbankModem));
        await OpenCarriersAsync();
        Assert.IsFalse(_step.Sim1.IsFixed);

        _step.Sim1.Carrier = SimCarrier.Skt;
        Assert.IsTrue(_step.Sim1.IsFixed);

        // 끈 것은 통신사를 바꾸거나 다시 골라도 켜지 않는다.
        _step.Sim1.IsFixed = false;
        _step.Sim1.Carrier = SimCarrier.Kt;
        Assert.IsFalse(_step.Sim1.IsFixed);
        _step.Sim1.Carrier = SimCarrier.None;
        _step.Sim1.Carrier = SimCarrier.Kt;
        Assert.IsFalse(_step.Sim1.IsFixed);

        _step.Sim2.Carrier = SimCarrier.Lgu;
        Assert.IsTrue(_step.Sim2.IsFixed);
    }

    [ScreenTestMethod]
    public async Task Fixed_patch_follows_the_connected_model()
    {
        Found("softbank-modem");
        await OpenConfirmAsync(SimCarrier.Skt, SimCarrier.Kt, step => step.Sim2.IsFixed = false);
        Assert.IsFalse(_step.Sim1.IsFixed);
        Assert.IsFalse(_step.FixedAdjusted);

        await _step.NextCommand.ExecuteAsync(null);
        Assert.AreEqual(EfsScreen.S014, _step.CurrentScreen);
        Assert.IsTrue(_step.FixedAdjusted);
        Assert.IsTrue(_step.Sim1.IsFixed);
        Assert.IsTrue(_step.Sim2.IsFixed);
        Assert.IsEmpty(_wizard.CallsOf("root check"));
        Assert.AreEqual(0, _wizard.ModemQuestions);

        _wizard.ModemAnswer = () => Task.FromResult(ModemChoice.Ready);
        await _step.NextCommand.ExecuteAsync(null);
        Assert.AreEqual(EfsScreen.S016, _step.CurrentScreen);
        Assert.IsFalse(_step.FixedAdjusted);
        Assert.AreEqual(1, _wizard.ModemQuestions);

        // 같은 기기에서는 다시 묻지 않는다.
        await _step.PrevCommand.ExecuteAsync(null);
        await _step.NextCommand.ExecuteAsync(null);
        Assert.AreEqual(EfsScreen.S016, _step.CurrentScreen);
        Assert.AreEqual(1, _wizard.ModemQuestions);

        await _step.NextCommand.ExecuteAsync(null);
        Assert.Contains(" --fixed=1,2", _wizard.CallsOf("run efs").Single());
    }

    [ScreenTestMethod]
    public async Task Fixed_patch_chosen_by_the_user_is_not_adjusted()
    {
        Session.UseDevice(Known(ModelTraits.SoftbankModem));
        Session.ModemCheckedSerials.Add(WizardFixture.Serial);
        Found([]);
        await OpenRootAsync(SimCarrier.Skt, SimCarrier.None, step =>
        {
            step.Sim1.IsFixed = false;
            step.Sim1.IsFixed = true;
        });

        Assert.AreEqual(EfsScreen.S016, _step.CurrentScreen);
        Assert.IsTrue(_step.Sim1.IsFixed);
    }

    [ScreenTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Softbank_modem_is_asked_after_an_unknown_device_is_found(bool isReady)
    {
        Found("softbank-modem");
        List<EfsScreen> screens = [];
        _wizard.ModemAnswer = () =>
        {
            screens.Add(_step.CurrentScreen);
            Assert.AreEqual(DeviceConnectState.Ok, _step.Connection.State);
            Assert.IsFalse(_step.IsBusy);
            return Task.FromResult(isReady ? ModemChoice.Ready : ModemChoice.Cancel);
        };
        await OpenRootAsync(set: step =>
        {
            step.Sim1.IsFixed = true;
        });

        CollectionAssert.AreEqual(new[] { EfsScreen.S026 }, screens);
        Assert.AreEqual(isReady ? EfsScreen.S016 : EfsScreen.S014, _step.CurrentScreen);
        Assert.HasCount(isReady ? 1 : 0, _wizard.CallsOf("root check"));
        Assert.HasCount(isReady ? 1 : 0, Session.ModemCheckedSerials);
    }

    [ScreenTestMethod]
    [DataRow(ModemChoice.Cancel)]
    [DataRow(ModemChoice.OpenTools)]
    public async Task Softbank_modem_that_is_not_ready_keeps_the_confirmation(ModemChoice choice)
    {
        Session.UseDevice(Known(ModelTraits.SoftbankModem));
        Found("softbank-modem");
        _wizard.ModemAnswer = () => Task.FromResult(choice);
        var declined = 0;
        _step.StartDeclined += () => declined++;
        await OpenRootAsync();

        Assert.AreEqual(EfsScreen.S014, _step.CurrentScreen);
        Assert.IsEmpty(_wizard.CallsOf("devices wait"));
        Assert.IsEmpty(Session.ModemCheckedSerials);
        Assert.AreEqual(1, declined);
        Assert.AreEqual(
            choice == ModemChoice.OpenTools ? new ToolsTarget("V05-01-008", StartsKeepOnly: true) : null, _wizard.OpenedTools);
    }

    [ScreenTestMethod]
    public async Task Pixel_ims_models_get_one_more_screen()
    {
        Found("pixel-ims");
        _wizard.Answer("tools pixelims-status", session => session.Result(0, data: new
        {
            device = WizardFixture.KnownDevice("pixel-ims"),
            shizuku = new { installed = true, running = false },
            pixelIms = new { installed = false, expected = "1.3.2", state = "missing" },
        }));
        await OpenResultAsync();
        Assert.AreEqual(Text("efs.result.guide.pixelims"), _step.ResultGuideText);
        Assert.IsFalse(_step.ShowsRoamingNote);

        await _step.NextCommand.ExecuteAsync(null);
        Assert.AreEqual(EfsScreen.S029, _step.CurrentScreen);
        Assert.AreEqual(Text("efs.substep.pixelims"), _step.Subtitle);
        await WizardFixture.WaitForAsync(() => _step.PixelIms.ShizukuApp.Text == "설치됨");
        Assert.IsFalse(_step.PixelIms.IsNotNeeded);

        // 설치하지 않아도 넘어갈 수 있다.
        await _step.NextCommand.ExecuteAsync(null);
        Assert.AreEqual(EfsScreen.S027, _step.CurrentScreen);
        Assert.AreEqual(Text("efs.substep.8"), _step.Subtitle);
        await _step.PrevCommand.ExecuteAsync(null);
        Assert.AreEqual(EfsScreen.S029, _step.CurrentScreen);
        await _step.PrevCommand.ExecuteAsync(null);
        Assert.AreEqual(EfsScreen.S025, _step.CurrentScreen);
    }

    [ScreenTestMethod]
    public async Task Pixel_ims_setup_is_recorded_as_part_of_the_patch()
    {
        Found("pixel-ims");
        var release = new TaskCompletionSource();
        _wizard.Script("tools pixelims-setup", async session =>
        {
            session.StepStart("download-pixelims", "write", historyId: "h9");
            await release.Task;
            session.Result(0, historyId: "h9");
        });
        await OpenResultAsync();
        await _step.NextCommand.ExecuteAsync(null);
        await WizardFixture.WaitForAsync(() => _step.PixelIms.SetupCommand.CanExecute(null));
        var running = _step.PixelIms.SetupCommand.ExecuteAsync(null);
        await WizardFixture.WaitForAsync(() => Session.HistoryIds.Contains("h9"));

        Assert.AreEqual(StopKind.Task, _step.StopKind);
        Assert.IsFalse(_step.NextCommand.CanExecute(null));
        Assert.IsFalse(_step.PrevCommand.CanExecute(null));
        release.SetResult();
        await running;

        Assert.IsTrue(_step.NextCommand.CanExecute(null));
        StringAssert.Contains(
            _wizard.CallsOf("tools pixelims-setup").Single(),
            $"--task=efs.pixelims --source=wizard --history=new --group={Session.GroupId} {SerialArgument} --yes",
            StringComparison.Ordinal);
        await WizardFixture.WaitForAsync(() => _wizard.CallsOf("history finish").Any(call => call.Contains("h9", StringComparison.Ordinal)));
    }

    [ScreenTestMethod]
    [DataRow(SimCarrier.Lgu, "roaming-toggle", true)]
    [DataRow(SimCarrier.Kt, "roaming-toggle", false)]
    [DataRow(SimCarrier.Lgu, "pixel-ims", false)]
    public async Task Roaming_is_explained_only_where_it_helps(SimCarrier carrier, string trait, bool expected)
    {
        Found(trait);
        await OpenResultAsync(carrier);

        Assert.AreEqual(expected, _step.ShowsRoamingNote);
    }

    private static DeviceInfo Known(ModelTraits traits) =>
        new(WizardFixture.Serial, "QV71••••A2", "adb", "device", "Xperia TEST", null, null) { ModelTraits = traits };

    private static object Sim(int slot, string? carrier, string status) => new { slot, carrier, status };

    /// <summary>요청한 SIM을 업로드한다. 두 번째 SIM은 앞서 마쳤을 수 있다.</summary>
    private static void Upload(
        ScriptedSession session,
        int exit = 0,
        string? reason = null,
        string first = "done",
        string second = "done",
        string backup = "saved",
        int from = 1)
    {
        List<object> sims = [];
        if (backup == "saved")
        {
            session.StepStart("backup", "read", BackupKey, historyId: "h1");
            session.StepEnd("backup", "read", nameKey: BackupKey);
        }

        session.StepStart("open", "write", OpenKey, historyId: "h1");
        session.StepEnd("open", "write", nameKey: OpenKey);
        session.Log("command", "upload");
        for (var slot = 1; slot <= 2; slot++)
        {
            var carrier = session.Arguments.FirstOrDefault(argument => argument.StartsWith($"--sim{slot}=", StringComparison.Ordinal))?[7..];
            var status = slot == 1 ? first : second;
            if (carrier is null)
            {
                sims.Add(from > slot ? Sim(slot, "SKT", "done") : Sim(slot, null, "skipped"));
                continue;
            }

            sims.Add(Sim(slot, carrier, status));
            if (status != "waiting")
            {
                session.StepStart($"sim{slot}", "write", UploadKey, new { slot, carrier });
                session.StepEnd($"sim{slot}", "write", status, UploadKey);
            }
        }

        session.StepStart("close", "write", CloseKey);
        session.StepEnd("close", "write", nameKey: CloseKey);
        session.Result(
            exit, reason, new { sims, backup = new { state = backup, path = backup == "saved" ? @"C:\data\backup\XQ-EC72" : null } });
    }

    private static void Volte(
        ScriptedSession session, int exit = 0, string? reason = null, string wait = "done", string diagReset = "unchanged")
    {
        session.Log("command", "재확인");
        session.StepStart("set", "write", VolteKey);
        session.Log("command", "volte");
        var isSet = exit is 0 or 2;
        session.StepEnd("set", "write", isSet ? "done" : "failed", VolteKey);
        session.Result(
            exit,
            reason,
            new { diagReset },
            isSet ? new[] { WizardFixture.Item(RebootKey, "done"), WizardFixture.Item(WaitKey, wait) } : null);
    }

    private static async Task CancelAsync(ScriptedSession session)
    {
        while (!(await session.ReceiveAsync()).Contains("cancel", StringComparison.Ordinal))
        {
        }
    }

    private string Text(string key) => _wizard.Strings.Get(key);

    private EfsResultRow Row(string nameKey) => _step.ResultRows.Single(row => row.Name == Text(nameKey));

    private async Task<SimUploadRowViewModel> RowAsync(Func<SimUploadRowViewModel, bool> condition)
    {
        await WizardFixture.WaitForAsync(() => _step.UploadRows.Count > 0 && condition(_step.UploadRows[0]));
        return _step.UploadRows[0];
    }

    private void Open(TimeSpan? verifyLimit = null) => _step = new EfsStepPageViewModel(_wizard.Context)
    {
        Host = _wizard,
        VerifyLimit = verifyLimit ?? TimeSpan.FromSeconds(30),
    };

    private void Status(string integrity, params object[] bandsetSame) => _wizard.Answer("patches status", session => session.Result(
        0, data: new { integrity, tag = "261111-0655", displayVersion = "261111-0655", commit = Commit, bandsetSame }));

    private void Found() => _wizard.Answer(
        "devices wait", session => session.Result(0, data: new { device = WizardFixture.Device() }));

    private void Found(params string[] modelTraits) => _wizard.Answer(
        "devices wait", session => session.Result(0, data: new { device = WizardFixture.KnownDevice(modelTraits) }));

    private void MissingAdb() => _wizard.Answer("dependencies check", session => session.Result(
        0, items: new[] { new { id = "adb", nameKey = "deps.item.adb.name", state = "missing", required = true } }));

    private void WaitForever(string command) => _wizard.Script(command, async session =>
    {
        await CancelAsync(session);
        session.Result(4, cancelRequested: true);
    });

    private void BackupForever() => _wizard.Script("run efs", async session =>
    {
        session.StepStart("backup", "read", BackupKey, historyId: "h1");
        session.Progress("backup", 0.3, 2, 4);
        await CancelAsync(session);
        session.Result(4, cancelRequested: true);
    });

    private async Task OpenCarriersAsync()
    {
        await WizardFixture.WaitForAsync(() => _step.NextCommand.CanExecute(null));
        await _step.NextCommand.ExecuteAsync(null);
    }

    private async Task OpenConfirmAsync(
        SimCarrier first = SimCarrier.Skt, SimCarrier second = SimCarrier.None, Action<EfsStepPageViewModel>? set = null)
    {
        await OpenCarriersAsync();
        (_step.Sim1.Carrier, _step.Sim2.Carrier) = (first, second);
        set?.Invoke(_step);
        await _step.NextCommand.ExecuteAsync(null);
        await WizardFixture.WaitForAsync(() => _step.VerifyState == VerifyState.Ok);
    }

    private async Task OpenRootAsync(
        SimCarrier first = SimCarrier.Skt, SimCarrier second = SimCarrier.None, Action<EfsStepPageViewModel>? set = null)
    {
        await OpenConfirmAsync(first, second, set);
        await _step.NextCommand.ExecuteAsync(null);
    }

    private async Task OpenResultAsync(SimCarrier carrier = SimCarrier.Skt)
    {
        await OpenRootAsync(carrier);
        await _step.NextCommand.ExecuteAsync(null);
        await _step.NextCommand.ExecuteAsync(null);
        Assert.AreEqual(EfsScreen.S025, _step.CurrentScreen);
    }

    private async Task OpenUploadedAsync(bool isPartial = false)
    {
        if (isPartial)
        {
            _wizard.Answer("run efs", session => Upload(session, exit: 2, reason: "output-error", second: "failed"));
        }

        await OpenRootAsync(SimCarrier.Skt, isPartial ? SimCarrier.Kt : SimCarrier.None);
        await _step.NextCommand.ExecuteAsync(null);
        Assert.AreEqual(isPartial ? EfsScreen.S021 : EfsScreen.S020, _step.CurrentScreen);
    }
}
