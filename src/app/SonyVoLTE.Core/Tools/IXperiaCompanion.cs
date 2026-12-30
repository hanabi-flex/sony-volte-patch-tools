namespace SonyVoLTE.Core.Tools;

/// <summary>PC에 설치된 Xperia Companion을 찾는다.</summary>
public interface IXperiaCompanion
{
    /// <summary>실행 파일의 경로. 설치를 찾지 못했으면 null이다. 예외를 내지 않는다.</summary>
    string? Find();
}
