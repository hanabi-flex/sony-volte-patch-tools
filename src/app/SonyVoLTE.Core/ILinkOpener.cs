namespace SonyVoLTE.Core;

/// <summary>기본 브라우저로 주소를 연다.</summary>
public interface ILinkOpener
{
    /// <summary>열지 못했으면 false. 예외를 내지 않는다.</summary>
    Task<bool> OpenAsync(Uri address);
}
