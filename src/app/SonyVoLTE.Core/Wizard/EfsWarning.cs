namespace SonyVoLTE.Core.Wizard;

public enum EfsWarningReason
{
    /// <summary>EFS 업로드 중 연결이 끊긴 작업 기록이 있다.</summary>
    Disconnected,

    /// <summary>EFS 업로드 중 앱이나 PC가 꺼진 작업 기록이 있다.</summary>
    Interrupted,

    /// <summary>기록은 없지만 진단 포트를 열 때 바꾼 설정이 기기에 남아 있다.</summary>
    DiagSetting,
}

/// <summary>언루팅하기 전에 알릴 내용(<c>V03-05-008</c>).</summary>
/// <param name="Model">모델 이름. 모르면 null.</param>
/// <param name="StartedAt">작업 기록의 시작 시각. 기록이 없으면 null.</param>
public sealed record EfsWarning(EfsWarningReason Reason, string? Model, string MaskedSerial, DateTimeOffset? StartedAt);

public enum EfsWarningChoice
{
    /// <summary>닫고 그 화면에 머문다.</summary>
    Stay,
    GoToEfs,
    Continue,
}
