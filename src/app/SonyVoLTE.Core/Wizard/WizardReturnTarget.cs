namespace SonyVoLTE.Core.Wizard;

/// <summary>필수 프로그램 설치를 마치고 돌아올 VoLTE 패치의 위치.</summary>
/// <param name="Step">1부터 센 단계.</param>
/// <param name="ScreenId"><c>V03-02-007</c> 같은 전체 화면 ID.</param>
public sealed record WizardReturnTarget(int Step, string ScreenId);
