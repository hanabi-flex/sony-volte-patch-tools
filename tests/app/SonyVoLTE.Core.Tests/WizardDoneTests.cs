using SonyVoLTE.Core.Controls;
using SonyVoLTE.Core.Devices;
using SonyVoLTE.Core.Wizard;

namespace SonyVoLTE.Core.Tests;

/// <summary>VoLTE 패치의 결과 화면.</summary>
[TestClass]
public class WizardDoneTests
{
    private WizardFixture _wizard = null!;

    [TestInitialize]
    public void Prepare() => _wizard = new WizardFixture();

    [TestCleanup]
    public void Clean() => _wizard.Dispose();

    [TestMethod]
    public void Results_show_their_details()
    {
        _wizard.Session.SetResult(1, WizardStepState.Skipped, "done.result.skipped.unlocked");
        _wizard.Session.SetResult(2, WizardStepState.Done, partition: "init_boot");
        _wizard.Session.SetResult(
            3, WizardStepState.Done, sims: [new SimResult(1, "SKT", "done"), new SimResult(2, "KT", "skipped")]);
        _wizard.Session.SetResult(4, WizardStepState.Failed);
        var page = Open();

        Assert.AreEqual("VoLTE 패치 완료", page.Title);
        Assert.AreEqual("결과", page.Subtitle);
        CollectionAssert.AreEqual(
            new[] { "건너뜀 (이미 언락됨)", "완료 · init_boot", "완료 · SIM 1 SKT", "실패", "진행 안 함" },
            page.Rows.Select(row => row.Value).ToArray());
        Assert.AreEqual("1 부트로더 언락, 건너뜀 (이미 언락됨)", page.Rows[0].AccessibleName);
    }

    [TestMethod]
    public void Unroot_that_did_not_restore_the_device_is_shown_as_failed()
    {
        _wizard.Session.SetResult(4, WizardStepState.Done);
        _wizard.Session.FailFinished(4);
        _wizard.Session.Skip(4);

        Assert.AreEqual("실패", Open().Rows[3].Value);
    }

    [TestMethod]
    public void Partial_patch_changes_the_title_and_lists_each_sim()
    {
        _wizard.Session.SetResult(
            3,
            WizardStepState.Partial,
            sims: [new SimResult(1, "LGU", "done"), new SimResult(2, "KT", "waiting")]);
        var page = Open();

        Assert.AreEqual(_wizard.Strings.Get("done.result.title.partial"), page.Title);
        Assert.AreEqual(_wizard.Strings.Get("done.result.subtitle"), page.Subtitle);
        Assert.AreEqual(_wizard.Strings.Get("done.result.body.partial"), page.Body);
        Assert.AreEqual("일부 적용 · SIM 1 U+ 완료, SIM 2 KT 건너뜀", page.Rows[2].Value);
        Assert.AreEqual(WizardStepState.Partial, page.Rows[2].State);
    }

    [TestMethod]
    [DataRow(WizardStepState.Failed)]
    [DataRow(WizardStepState.Skipped)]
    [DataRow(WizardStepState.Todo)]
    public void Title_does_not_say_completed_without_the_patch(WizardStepState efs)
    {
        _wizard.Session.SetResult(1, WizardStepState.Done);
        _wizard.Session.SetResult(3, efs);
        var page = Open();

        Assert.AreEqual("VoLTE 패치 결과", page.Title);
        Assert.IsEmpty(page.Subtitle);
        Assert.AreEqual(_wizard.Strings.Get("done.result.body"), page.Body);
    }

    [TestMethod]
    public void Log_export_covers_every_record_of_the_patch()
    {
        Assert.IsFalse(Open().ExportLogCommand.CanExecute(null));

        _wizard.Session.KeepHistory("h1");
        _wizard.Session.KeepHistory("h2");
        Open().ExportLogCommand.Execute(null);

        var (page, parameter) = _wizard.Opened.Single();
        var request = (HistoryExportRequest)parameter!;
        Assert.AreEqual(AppPage.History, page);
        CollectionAssert.AreEqual(new[] { "h1", "h2" }, request.HistoryIds.ToArray());
        Assert.AreEqual(AppPage.Wizard, request.From);
        Assert.AreEqual(new WizardReturnTarget(0, "V03-01-002"), request.FromParameter);
    }

    [TestMethod]
    [DataRow(ModelTraits.PixelIms, WizardStepState.Done, WizardStepState.Done, true)]
    [DataRow(ModelTraits.PixelIms, WizardStepState.Partial, WizardStepState.Done, true)]
    [DataRow(ModelTraits.PixelIms, WizardStepState.Done, WizardStepState.Skipped, false)]
    [DataRow(ModelTraits.PixelIms, WizardStepState.Skipped, WizardStepState.Done, false)]
    [DataRow(ModelTraits.SoftbankModem, WizardStepState.Done, WizardStepState.Done, false)]
    public void Pixel_ims_is_set_up_again_after_the_lock(ModelTraits traits, WizardStepState efs, WizardStepState locked, bool expected)
    {
        _wizard.Session.UseDevice(
            new DeviceInfo(WizardFixture.Serial, "QV71••••A2", "adb", "device", "Xperia TEST", null, null) { ModelTraits = traits });
        _wizard.Session.SetResult(3, efs);
        _wizard.Session.SetResult(5, locked);
        var page = Open();

        Assert.AreEqual(expected, page.ShowsPixelIms);
        Assert.AreEqual(expected ? "V03-01-004" : "V03-01-002", page.ScreenId);

        page.OpenPixelImsCommand.Execute(null);
        Assert.AreEqual((AppPage.Tools, "V05-01-012"), _wizard.Opened.Single());
    }

    private WizardDonePageViewModel Open() => new(_wizard.Context) { Host = _wizard };
}
