using SonyVoLTE.Core.Engine;

namespace SonyVoLTE.Core.Wizard;

/// <summary>여러 단계의 실행 화면이 함께 쓰는 실패 문구(V08-01 '작업 공통 실패').</summary>
public static class RunFailure
{
    /// <returns>이유에 맞는 문자열 키. 단계의 문구를 써야 하면 null.</returns>
    public static string? BodyKey(string? reason) => reason switch
    {
        "timeout" => "common.run.timeout.body",
        "device-lost" => "common.run.devicelost.body",
        "locked" => "common.run.locked.body",
        "history-unwritable" => "common.run.history.body",
        "save-failed" => "common.run.savefailed.body",
        "tool-missing" => "common.run.toolmissing.body",
        "uac" => "common.run.uac.body",
        "driver-failed" or "driver-missing" => "common.run.driver.body",
        "boot-modified" => "common.run.bootmodified.body",
        EngineResult.EngineExitReason => "common.run.engine.body",
        _ => null,
    };

    /// <summary>
    /// 앞에서 확인한 기기를 다시 찾지 못한 때의 문자열 키. 다른 버전의 ADB 서버가 실행 중이면 재부팅한 기기를 찾지 못하는 일이
    /// 있고 케이블을 다시 연결하면 보인다. 처음 연결할 때는 쓰지 않는다.
    /// </summary>
    public static string DeviceBodyKey(string? reason) =>
        reason == "device-not-found" ? "common.device.notfound.body" : "common.device.failed.body";
}
