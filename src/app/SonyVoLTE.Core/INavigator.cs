using SonyVoLTE.Core.Controls;
using SonyVoLTE.Core.Devices;
using SonyVoLTE.Core.Engine;

namespace SonyVoLTE.Core;

/// <summary>창의 <c>RootFrame</c>이 여는 페이지.</summary>
public enum AppPage
{
    Home,
    Dependencies,
    Wizard,
    Advanced,
    Tools,
    History,
    Settings,
}

/// <summary>작업 기록을 지원용 로그 화면(<c>V06-01-004</c>)으로 연다. <c>이전</c>을 누르면 <paramref name="From"/>으로 돌아간다.</summary>
/// <param name="HistoryIds">내보낼 기록의 id.</param>
public sealed record HistoryExportRequest(IReadOnlyList<string> HistoryIds, AppPage From, object? FromParameter = null);

/// <summary>기타 도구에서 먼저 열 기능과 그 기능에 넘길 값.</summary>
/// <param name="ScreenId">기능의 화면 ID.</param>
/// <param name="StartsKeepOnly">수동 업데이트 준비(<c>V05-01-008</c>)를 모뎀 정리를 켠 상태로 시작한다.</param>
public sealed record ToolsTarget(string ScreenId, bool StartsKeepOnly = false);

/// <summary>페이지를 연다. 떠나는 페이지는 부르기 전에 실행 중인 작업을 취소한다.</summary>
public interface INavigator
{
    /// <param name="parameter">
    /// 필수 프로그램 설치와 VoLTE 패치는 <see cref="Wizard.WizardReturnTarget"/>, 메인은 떠난 <see cref="AppPage"/>(이동이 채운다).
    /// 고급 모드와 기타 도구는 먼저 열 기능의 화면 ID(<c>V04-01-007</c>)이고, 기타 도구에 넘길 값이 더 있으면 <see cref="ToolsTarget"/>.
    /// 작업 기록은 <see cref="HistoryExportRequest"/>, 설정은 <see cref="SettingsTarget"/>.
    /// </param>
    void Open(AppPage page, object? parameter = null);
}

/// <summary>뷰 모델이 띄우는 대화상자(V08-01 '대화상자와 계기').</summary>
public interface IDialogs
{
    /// <summary>대화상자가 열려 있다.</summary>
    bool IsOpen { get; }

    /// <summary>지금 열린 대화상자가 닫히면 끝난다.</summary>
    Task Closed { get; }

    /// <summary>새 버전을 알리고 업데이트할지 묻는다.</summary>
    Task<UpdateAnswer> ShowUpdateAsync(AppUpdate update);

    /// <summary>진행 중인 조회를 멈추고 이동해도 되는지 묻는다. 실행 중인 작업이 없으면 묻지 않는다.</summary>
    /// <param name="stepKey"><see cref="LeaveTarget.Step"/>일 때 갈 단계의 문자열 키.</param>
    Task<bool> ConfirmLeaveAsync(IPageTask page, LeaveTarget target, string? stepKey = null);

    /// <summary>기록 중인 작업을 멈출지 묻는다. 답하기 전에 작업이 끝나면 false다.</summary>
    Task<bool> ConfirmStopAsync(IPageTask page);

    /// <summary>작업할 기기를 고른다. 취소하면 null이다.</summary>
    Task<string?> SelectDeviceAsync(DeviceModes allowed, IReadOnlyList<DeviceInfo> devices);

    /// <summary>빠진 프로그램을 알린다. 필수 프로그램 설치로 가려면 true.</summary>
    Task<bool> ShowMissingDependenciesAsync(string stepKey, IReadOnlyList<DependencyItem> items);

    /// <summary>고른 필수 프로그램을 제거할지 묻는다.</summary>
    /// <param name="nameKeys">제거할 항목 이름의 문자열 키.</param>
    /// <param name="hasUnrecorded">이 앱 폴더에 설치 기록이 없는 드라이버도 지운다.</param>
    Task<bool> ConfirmRemoveDependenciesAsync(IReadOnlyList<string> nameKeys, bool hasUnrecorded);

    /// <summary>저장된 EFS 프로필을 모두 삭제할지 묻는다.</summary>
    Task<bool> ConfirmClearCacheAsync(int commitCount, long size);

    /// <summary>지금 Windows를 다시 시작할지 묻는다.</summary>
    Task<bool> ConfirmRebootAsync();

    /// <summary>앱 폴더 경로에 오류를 일으킬 수 있는 문자가 있다고 알린다. 이 경로에서 다시 보이지 않으려면 true.</summary>
    Task<bool> ShowPathWarningAsync(string path);

    /// <summary>순정이 아니어서 락할 수 없다고 알린다(<c>V03-06-007</c>). 언루팅으로 이동하려면 true.</summary>
    /// <param name="offersUnroot">언루팅으로 되돌릴 수 있을 때 언루팅으로 이동하는 버튼을 보인다. 고급 모드는 보이지 않는다.</param>
    Task<bool> ShowLockBlockedAsync(BootCheck check, bool offersUnroot);

    /// <summary>순정인지 확인하지 못한 기기를 락해도 되는지 묻는다(<c>V03-06-008</c>).</summary>
    /// <param name="isOtherMode">Android가 아닌 모드로 연결된 기기라 이유와 관계없이 확인할 수 없다.</param>
    Task<bool> ConfirmLockUnverifiedAsync(BootCheck check, bool isOtherMode = false);

    /// <summary>기기에 Magisk 앱을 설치할지 묻는다(<c>V03-03-014</c>). 건너뛰면 false.</summary>
    /// <param name="name">버전을 붙인 앱 이름.</param>
    Task<bool> ConfirmMagiskInstallAsync(string name);

    /// <summary>기기에서 가져올 패치한 파일을 고른다(<c>V03-03-027</c>). 취소하면 null이다.</summary>
    /// <param name="files">최근 것부터다.</param>
    /// <param name="hasExcluded">원본이 달라 목록에서 뺀 파일이 있다.</param>
    /// <param name="isTimeReliable">수정 시각을 믿을 수 있다. 아니면 미리 고르지 않는다.</param>
    Task<string?> SelectPatchedFileAsync(IReadOnlyList<Wizard.PatchedFile> files, bool hasExcluded, bool isTimeReliable);

    /// <summary>소프트뱅크 모뎀을 준비했는지 묻는다(<c>V03-04-030</c>).</summary>
    Task<Wizard.ModemChoice> ShowSoftbankModemAsync();

    /// <summary>EFS 업로드가 끝나지 않은 기기의 언루팅을 계속할지 묻는다(<c>V03-05-008</c>).</summary>
    Task<Wizard.EfsWarningChoice> ShowEfsWarningAsync(Wizard.EfsWarning warning);

    /// <summary>고른 파티션 말고도 순정이 아닌 파티션이 있는 기기의 언루팅을 계속할지 묻는다(<c>V03-05-009</c>).</summary>
    /// <param name="partition">이번에 되돌릴 파티션.</param>
    /// <param name="others">순정이 아닌 다른 파티션.</param>
    Task<bool> ConfirmUnrootOthersAsync(string partition, IReadOnlyList<string> others);

    /// <summary>실행할 내용을 보이고 실행할지 묻는다.</summary>
    Task<bool> ConfirmRunAsync(ConfirmRequest request);

    /// <summary>앱 폴더에 파일을 저장할 수 없다고 알린다.</summary>
    Task ShowUnwritableFolderAsync(string path);
}
