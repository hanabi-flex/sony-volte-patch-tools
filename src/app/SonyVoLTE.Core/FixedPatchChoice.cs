namespace SonyVoLTE.Core;

/// <summary>
/// SIM 하나에 고정 패치를 함께 넣을지 정한다(<c>V03-04-013</c>, <c>V04-01-010</c>). 사용자가 정하지 않았으면 기종의 기본값이다.
/// </summary>
/// <param name="show">정한 값을 토글에 보인다.</param>
internal sealed class FixedPatchChoice(Action<bool> show)
{
    private bool _isDeciding;

    /// <summary>사용자가 정한 값. 정하지 않았으면 null이다.</summary>
    private bool? _byUser;

    /// <summary>토글이 바뀌었다. 사용자가 바꾼 것만 기억한다.</summary>
    public void Remember(bool value)
    {
        if (!_isDeciding)
        {
            _byUser = value;
        }
    }

    /// <summary>통신사나 기종이 바뀌어 다시 정한다. 사용자가 끈 것은 통신사를 바꿔도 다시 켜지 않는다.</summary>
    public void Decide(bool hasCarrier, bool isFixedPatchModel)
    {
        if (!hasCarrier && _byUser == true)
        {
            _byUser = null;
        }

        _isDeciding = true;
        show(hasCarrier && (_byUser ?? isFixedPatchModel));
        _isDeciding = false;
    }
}
