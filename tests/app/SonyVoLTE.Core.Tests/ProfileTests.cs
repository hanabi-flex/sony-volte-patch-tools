using SonyVoLTE.Core.Engine;
using SonyVoLTE.Core.Profile;

namespace SonyVoLTE.Core.Tests;

/// <summary>태그의 커밋은 지어낸 값이다.</summary>
[TestClass]
public class ProfileTests
{
    private static readonly PatchTag Old = new("261020-0410", "261020-0410", "1111111aaaa");
    private static readonly PatchTag New = new("261111-0655", "261111-0655", "2222222bbbb");
    private static readonly PatchTag Lab = new("261215-LAB", "261215-LAB", "3333333cccc");

    private readonly Dictionary<string, Func<ScriptedSession, Task>> _script = [];
    private string _folder = null!;
    private ScriptedEngine _engine = null!;
    private SettingsStore _settings = null!;
    private PatchTag? _picked;

    [TestInitialize]
    public void Prepare()
    {
        _folder = Directory.CreateTempSubdirectory("sonyvolte-profile-").FullName;
        Answer("config set", session => session.Result(0));
        Status(Old);
        List(New);
    }

    [TestCleanup]
    public void DeleteFolder()
    {
        Directory.Delete(_folder, recursive: true);
        Assert.IsNull(_engine.Error);
    }

    [ScreenTestMethod]
    public async Task Entering_reads_status_and_queries_latest_once()
    {
        var card = Create();

        await card.EnterAsync();
        await card.EnterAsync();

        Assert.AreEqual("261020-0410 (안정)", card.CurrentText);
        Assert.AreEqual("261111-0655 (안정)", card.LatestText);
        Assert.IsTrue(card.UpdateCommand.CanExecute(null));
        Assert.IsNull(card.Status);
        Assert.HasCount(1, _engine.Calls.Where(call => call[1] == "list"));
        Assert.HasCount(2, _engine.Calls.Where(call => call[1] == "status"));
    }

    [ScreenTestMethod]
    public async Task Same_commit_is_up_to_date()
    {
        Status(New);
        var card = Create();

        await card.EnterAsync();

        Assert.AreEqual("common.profile.status.uptodate", card.Status?.Key);
        Assert.IsFalse(card.UpdateCommand.CanExecute(null));
    }

    [ScreenTestMethod]
    [DataRow("network", true, "common.profile.offline")]
    [DataRow("network", false, "common.profile.error.list")]
    [DataRow("ratelimit", true, "common.profile.error.ratelimit")]
    public async Task Failed_query_depends_on_the_saved_profile(string reason, bool hasProfile, string expected)
    {
        Status(hasProfile ? Old : null);
        Answer("patches list", session => session.Result(1, reason));
        var card = Create();

        await card.EnterAsync();

        Assert.AreEqual(expected, card.Status?.Key);
        Assert.IsFalse(card.UpdateCommand.CanExecute(null));
    }

    [ScreenTestMethod]
    public async Task Damaged_profile_can_be_downloaded_again()
    {
        Answer("patches status", session => session.Result(0, data: new { integrity = "damaged" }));
        Answer("patches list", session => session.Result(1, "network"));
        var card = Create();

        await card.EnterAsync();

        Assert.IsTrue(card.IsCurrentDamaged);
        Assert.AreEqual("common.profile.error.integrity.cache", card.Status?.Key);
        Assert.IsTrue(card.UpdateCommand.CanExecute(null));

        // 누른 업데이트가 왜 안 되는지 손상 문구보다 먼저 알린다.
        await card.UpdateCommand.ExecuteAsync(null);
        Assert.AreEqual("common.profile.error.list", card.Status?.Key);
    }

    [ScreenTestMethod]
    [DataRow("notfound", "없음")]
    [DataRow("tag-moved", "확인할 수 없음")]
    public async Task Update_is_blocked_when_the_release_is_gone(string reason, string latest)
    {
        Answer("patches update", session => session.Result(1, reason));
        var card = Create();
        await card.EnterAsync();

        await card.UpdateCommand.ExecuteAsync(null);

        Assert.AreEqual(latest, card.LatestText);
        Assert.IsFalse(card.UpdateCommand.CanExecute(null));
    }

    [ScreenTestMethod]
    public async Task Leaving_while_reading_keeps_what_was_read()
    {
        var card = Create();
        await card.EnterAsync();
        _script["patches status"] = session => session.Delay(60);

        var enter = card.EnterAsync();
        Assert.IsTrue(card.IsReadingStatus);
        Assert.IsFalse(card.UpdateCommand.CanExecute(null));
        await card.CancelAsync();
        await enter;

        Assert.IsNull(card.Status);
        Assert.AreEqual(Old.Commit, card.Current?.Commit);
        Assert.IsTrue(card.UpdateCommand.CanExecute(null));
    }

    [ScreenTestMethod]
    public async Task Update_shows_progress_and_the_new_version()
    {
        Answer("patches update", session =>
        {
            session.StepStart("download", "read", "common.step.profile.download");
            session.Progress("download", 0.5);
            session.StepEnd("download", "read");
            session.StepStart("verify", "read", "common.step.profile.verify");
            session.Result(0, data: Fields(New));
        });
        var card = Create();
        await card.EnterAsync();
        HashSet<(UpdateStage, double)> seen = [];
        card.PropertyChanged += (_, _) => seen.Add((card.Stage, card.Progress));

        await card.UpdateCommand.ExecuteAsync(null);

        CollectionAssert.IsSubsetOf(
            new[] { (UpdateStage.Resolve, 0.0), (UpdateStage.Download, 0.5), (UpdateStage.Verify, 0.5) }, seen.ToArray());
        Assert.AreEqual("common.profile.status.updated", card.Status?.Key);
        Assert.AreEqual(New.Commit, card.Current?.Commit);
        Assert.IsFalse(card.IsUpdating);
        CollectionAssert.IsSubsetOf(
            new[] { "--tag=261111-0655", "--yes", "--task=patches.update", "--source=home" },
            _engine.Calls.Last(call => call[1] == "update").ToArray());
    }

    /// <summary>프로필을 비운 뒤에는 업데이트를 완료했다는 말이 맞지 않는다. 읽지 못한 것은 비운 것이 아니다.</summary>
    [ScreenTestMethod]
    [DataRow("none", null)]
    [DataRow("ok", "common.profile.status.updated")]
    [DataRow("damaged", "common.profile.error.integrity.cache")]
    public async Task Updated_message_goes_away_with_the_profile(string integrity, string? expected)
    {
        Answer("patches update", session => session.Result(0, data: Fields(New)));
        var card = Create();
        await card.EnterAsync();
        await card.UpdateCommand.ExecuteAsync(null);

        Answer("patches status", session => session.Result(1, "command-failed"));
        await card.EnterAsync();
        Assert.AreEqual("common.profile.error.status", card.Status?.Key);

        Answer("patches status", session => session.Result(0, data: integrity == "ok" ? Fields(New) : new { integrity }));
        await card.EnterAsync();

        Assert.AreEqual(expected, card.Status?.Key);
        Assert.AreEqual(integrity != "ok", card.UpdateCommand.CanExecute(null));
    }

    [ScreenTestMethod]
    public async Task Cancelled_message_stays_without_a_profile()
    {
        Answer("patches update", session => session.Result(4, cancelRequested: true));
        var card = Create();
        await card.EnterAsync();
        await card.UpdateCommand.ExecuteAsync(null);

        Status(null);
        await card.EnterAsync();

        Assert.AreEqual("common.profile.status.cancelled", card.Status?.Key);
    }

    [ScreenTestMethod]
    [DataRow("integrity", "common.profile.error.integrity.download")]
    [DataRow("locked", "common.profile.error.locked")]
    [DataRow("network", "common.profile.offline")]
    [DataRow("disk", "common.profile.error.download")]
    public async Task Failed_update_keeps_the_old_profile(string reason, string expected)
    {
        Answer("patches update", session => session.Result(1, reason));
        var card = Create();
        await card.EnterAsync();

        await card.UpdateCommand.ExecuteAsync(null);

        Assert.AreEqual(expected, card.Status?.Key);
        Assert.AreEqual(Old.Commit, card.Current?.Commit);
        Assert.IsTrue(card.HasValidCache);
    }

    /// <summary>엔진은 앱이 연 기록을 닫지 않는다. 닫지 않으면 앱을 끝낸 뒤 '중단됨'으로 보인다.</summary>
    [ScreenTestMethod]
    [DataRow(0, null, "done", "common.profile.status.updated")]
    [DataRow(1, "integrity", "failed", "common.profile.error.integrity.download")]
    [DataRow(1, "network", "failed", "common.profile.offline")]
    [DataRow(5, "notfound", "failed", "common.profile.error.nostable")]
    [DataRow(4, null, "cancelled", "common.profile.status.cancelled")]
    [DataRow(null, null, "failed", "common.profile.error.download")]
    public async Task Update_closes_its_history(int? exitCode, string? reason, string outcome, string message)
    {
        const string id = "20261225T000000Z-a1b2c3";
        var isClosed = false;
        Answer("patches update", session =>
        {
            session.StepStart("download", "read", "common.step.profile.download", historyId: id);
            if (exitCode is { } code)
            {
                session.Result(code, reason, data: code == 0 ? Fields(New) : null, historyId: id);
            }
        });
        _script["history finish"] = async session =>
        {
            await session.Delay(0.1);
            isClosed = true;
            session.Result(0);
        };
        var card = Create();
        await card.EnterAsync();

        await card.UpdateCommand.ExecuteAsync(null);
        await card.CancelAsync();

        Assert.IsTrue(isClosed);
        var finish = _engine.Calls.Single(call => call[1] == "finish").ToArray();
        CollectionAssert.IsSubsetOf(new[] { id, $"--outcome={outcome}", $"--message-key={message}" }, finish);
    }

    [ScreenTestMethod]
    public async Task Update_can_be_cancelled_once()
    {
        _script["patches update"] = async session =>
        {
            await session.ReceiveAsync();
            session.Result(4, cancelRequested: true);
        };
        var card = Create();
        await card.EnterAsync();

        var update = card.UpdateCommand.ExecuteAsync(null);
        Assert.IsTrue(card.IsUpdating);
        Assert.IsNull(card.Status);
        Assert.AreEqual(EngineTaskKind.Read, card.RunningKind);
        card.CancelUpdateCommand.Execute(null);
        Assert.IsFalse(card.CancelUpdateCommand.CanExecute(null));
        await update;

        Assert.AreEqual("common.profile.status.cancelled", card.Status?.Key);
        Assert.AreEqual(EngineTaskKind.None, card.RunningKind);
    }

    [ScreenTestMethod]
    public async Task Lab_channel_changes_only_after_a_tag_is_picked()
    {
        Answer("patches update", session => session.Result(0, data: Fields(Lab)));
        var card = Create();
        await card.EnterAsync();

        await card.SelectChannelAsync(PatchChannel.Lab);
        Assert.AreEqual(PatchChannel.Stable, card.Channel);

        _picked = Lab;
        await card.SelectChannelAsync(PatchChannel.Lab);
        Assert.AreEqual(1, card.ChannelIndex);
        Assert.AreEqual("261215-LAB (실험)", card.LatestText);
        Assert.AreEqual("lab", _settings.Get("patches.channel"));
        Assert.AreEqual(Lab.Commit, _settings.Get("patches.labCommit"));

        await card.UpdateCommand.ExecuteAsync(null);
        CollectionAssert.Contains(_engine.Calls.Last(call => call[1] == "update").ToArray(), "--expect-commit=" + Lab.Commit);
        await _settings.Saving;
    }

    [ScreenTestMethod]
    [DataRow("3333333cccc", null)]
    [DataRow("4444444dddd", "common.profile.status.tagmoved")]
    [DataRow(null, "common.profile.error.notag")]
    public async Task Moved_or_missing_lab_tag_is_not_updated(string? commit, string? expected)
    {
        List(commit is null ? [] : [Lab with { Commit = commit }]);
        var card = Create(("patches.channel", "lab"), ("patches.labTag", Lab.Tag), ("patches.labCommit", Lab.Commit));

        await card.EnterAsync();

        Assert.AreEqual(expected, card.Status?.Key);
        Assert.AreEqual(expected is null, card.UpdateCommand.CanExecute(null));
        await _settings.Saving;
    }

    [ScreenTestMethod]
    public async Task Cancelling_waits_for_every_query()
    {
        _script["patches list"] = session => session.Delay(60);
        _script["patches status"] = session => session.Delay(60);
        var card = Create();
        var enter = card.EnterAsync();
        Assert.IsTrue(card.IsQuerying);
        Assert.AreEqual(EngineTaskKind.None, card.RunningKind);

        await card.CancelAsync();
        await enter;

        Assert.IsFalse(card.IsQuerying);
        Assert.IsFalse(card.IsReadingStatus);
        Assert.IsFalse(card.IsAutoQueryDone);
    }

    [ScreenTestMethod]
    public async Task Tag_dialog_prefers_the_current_tag()
    {
        List(Lab, Lab with { Tag = "261201-LAB" });
        Create();
        var client = new EngineClient(_engine);

        var current = new LabTagDialogViewModel(client, "261201-LAB");
        await current.LoadAsync();
        Assert.AreEqual("261201-LAB", current.SelectedTag?.Tag);
        Assert.IsTrue(current.CanSelect);

        var gone = new LabTagDialogViewModel(client, "260101-LAB");
        await gone.LoadAsync();
        Assert.AreEqual(Lab.Tag, gone.SelectedTag?.Tag);

        List();
        var empty = new LabTagDialogViewModel(client, null);
        await empty.LoadAsync();
        Assert.AreEqual(LabTagState.Empty, empty.State);

        Answer("patches list", session => session.Result(0, data: new { }));
        var broken = new LabTagDialogViewModel(client, null);
        await broken.LoadAsync();
        Assert.AreEqual(LabTagState.Error, broken.State);
        Assert.IsFalse(broken.CanSelect);
    }

    [ScreenTestMethod]
    public async Task Settings_are_saved_in_order_and_kept_when_saving_fails()
    {
        List<string> saved = [];
        Create();
        _script["config set"] = async session =>
        {
            await Task.Delay(saved.Count == 0 ? 50 : 0);
            saved.Add(session.Arguments[^1]);
            session.Result(1, "locked");
        };

        _settings.Set(("a", "1"));
        _settings.Set(("a", "2"));
        _settings.Set(("a", string.Empty));
        await _settings.Saving;

        CollectionAssert.AreEqual(new[] { "1", "2", string.Empty }, saved);
        Assert.IsNull(_settings.Get("a"));
    }

    private static object Fields(PatchTag tag) => new
    {
        integrity = "ok", tag = tag.Tag, displayVersion = tag.Version, commit = tag.Commit, updatedAt = "2026-11-10T21:55:00Z",
    };

    private void Status(PatchTag? tag) =>
        Answer("patches status", session => session.Result(0, data: tag is null ? new { integrity = "none" } : Fields(tag)));

    private void List(params PatchTag[] tags) => Answer("patches list", session => session.Result(0, data: new
    {
        tags = tags.Select(tag => new { tag = tag.Tag, displayVersion = tag.Version, commit = tag.Commit }),
    }));

    private void Answer(string command, Action<ScriptedSession> answer) => _script[command] = session =>
    {
        answer(session);
        return Task.CompletedTask;
    };

    private ProfileCardViewModel Create(params (string Key, string Value)[] settings)
    {
        _engine = new ScriptedEngine(session => _script[session.Command](session));
        var client = new EngineClient(_engine) { CancelLimit = TimeSpan.FromMilliseconds(100) };
        _settings = new SettingsStore(AppSettings.Load(_folder), client);
        if (settings.Length > 0)
        {
            _settings.Set(settings);
        }

        return new ProfileCardViewModel(client, _settings, Shipped.Strings("ko-KR"), _ => Task.FromResult(_picked));
    }
}
