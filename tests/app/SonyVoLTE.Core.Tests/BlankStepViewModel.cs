using SonyVoLTE.Core.Wizard;

namespace SonyVoLTE.Core.Tests;

/// <summary>마법사의 이동만 시험할 때 쓰는 내용 없는 단계.</summary>
internal sealed class BlankStepViewModel(int number, WizardContext context) : WizardStepViewModel(number, context)
{
    public override string ScreenId => Number == 0 ? "V03-01-002" : $"V03-0{Number + 1}-001";

    protected override void ShowBar()
    {
    }
}
