namespace SonyVoLTE.Core.Controls;

/// <summary>기기 연결 확인의 상태. 자세한 이유는 상태로 나누지 않고 문구로 넘긴다.</summary>
public enum DeviceConnectState
{
    /// <summary>확인 전. 카드 자리만 비워 둔다.</summary>
    None,
    Checking,
    Ok,
    Failed,
    OtherMode,
}
