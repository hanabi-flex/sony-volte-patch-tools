"""
드라이버를 설치한 적 없는 PC(VM)에서 docs/실기기 확인.md의 I1과 I2를 하는 도구. prepare.py가 만든 폴더에서 start.cmd로 연다.

기기에 EFS, 파티션이나 파일을 기록하지 않는다. 재부팅과 USB 설정 변경, PC의 드라이버 설치와 제거는 물어본 뒤에 한다.
출력은 시리얼과 15자리 숫자를 가려 results 폴더에 남긴다.
"""

from __future__ import annotations

import ctypes
import json
import os
import platform
import re
import shutil
import subprocess
import sys
import threading
import time
from collections.abc import Callable, Sequence
from datetime import datetime
from pathlib import Path

ROOT = Path(__file__).resolve().parent
APP = ROOT / "app"
ENGINE = ROOT / "src" / "engine"
RESULTS = ROOT / "results"
PLATFORM_TOOLS = APP / "data" / "tools" / "platform-tools"
ADB = PLATFORM_TOOLS / "adb.exe"
FASTBOOT = PLATFORM_TOOLS / "fastboot.exe"
EFSTOOLS = APP / "util" / "EfsTools" / "EfsTools.exe"
WINDOWS = Path(os.environ.get("SystemRoot", r"C:\Windows"))
SETUP_LOG = WINDOWS / "INF" / "setupapi.dev.log"

ENVIRONMENT = {
    **os.environ,
    "PATH": f"{sys.base_prefix};{os.environ.get('PATH', '')}",
    "PYTHONPATH": str(ENGINE),
    "SONYVOLTE_APP_DIR": str(APP),
    "PYTHONIOENCODING": "utf-8",
}
# PowerShell 7에서 열었어도 Windows PowerShell이 자기 모듈을 찾게 한다.
ENVIRONMENT.pop("PSModulePath", None)

FLASH_MODE = "VID_0FCE&PID_B00B"

# 장치마다 붙은 드라이버. 인스턴스 ID의 마지막 부분에는 시리얼이 있어 앞의 두 부분만 쓴다.
_DEVICES = r"""
[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
$ProgressPreference = 'SilentlyContinue'
Get-PnpDevice -PresentOnly | Where-Object InstanceId -match 'VID_(0FCE|18D1|05C6)' | ForEach-Object {
    $values = @{}
    Get-PnpDeviceProperty -InstanceId $_.InstanceId -KeyName DEVPKEY_Device_DriverInfPath, DEVPKEY_Device_DriverProvider,
        DEVPKEY_Device_DriverVersion, DEVPKEY_Device_ProblemCode -ErrorAction SilentlyContinue |
        ForEach-Object { $values[$_.KeyName] = $_.Data }
    $id = ($_.InstanceId -split '\\')[0..1] -join '\'
    "$id | $($_.Status) | 문제 $($values['DEVPKEY_Device_ProblemCode']) | $($_.Class) | $($_.FriendlyName) | $($_.Service) | " +
        "$($values['DEVPKEY_Device_DriverInfPath']) | $($values['DEVPKEY_Device_DriverProvider']) | " +
        "$($values['DEVPKEY_Device_DriverVersion'])"
}
"""
_IDS = r"(Get-PnpDevice -PresentOnly | Where-Object InstanceId -match 'VID_(0FCE|18D1|05C6)').InstanceId"


class Masker:
    """출력에서 시리얼과 IMEI를 가린다."""

    _LONG = re.compile(r"(?<!\d)\d{15,20}(?!\d)")
    # USB\VID_0FCE&PID_1234\<시리얼>. 구분 기호는 로그에 따라 \, \\나 #이다.
    _INSTANCE = re.compile(r"(VID_[0-9A-F]{4}&PID_[0-9A-F]{4}(?:&\w+)*(?:\\\\?|#))[^\\#\s\"')\]}]+", re.IGNORECASE)

    # 작업 기록의 시리얼 해시와 일부만 가린 시리얼. 둘을 함께 보면 시리얼을 알아낼 수 있다.
    _RECORDED = re.compile(r'("(?:serialHash|maskedSerial)"\s*:\s*")[^"]*')

    def __init__(self) -> None:
        self._serials: set[str] = set()

    def learn(self, serial: str) -> None:
        if len(serial) >= 4:
            self._serials.add(serial)

    def __call__(self, text: str) -> str:
        for serial in sorted(self._serials, key=len, reverse=True):
            text = re.sub(re.escape(serial), "<시리얼>", text, flags=re.IGNORECASE)
        text = self._RECORDED.sub(r"\1<가림>", self._INSTANCE.sub(r"\1<장치>", text))
        return self._LONG.sub("<긴 숫자>", text)


class Stopped(Exception):
    """이 단계를 더 진행하지 않는다."""


mask = Masker()


class Log:
    def __init__(self) -> None:
        RESULTS.mkdir(exist_ok=True)
        self.path = RESULTS / f"{datetime.now():%m%d-%H%M%S}.txt"
        self._file = self.path.open("w", encoding="utf-8", newline="\r\n")
        self._start = time.monotonic()

    def __call__(self, text: str = "") -> None:
        text = mask(text)
        print(text, flush=True)
        self._file.write(f"[{time.monotonic() - self._start:8.1f}] {text}\n")
        self._file.flush()

    def ask(self, question: str) -> str:
        print(mask(question), end=" ", flush=True)
        answer = input().strip()
        self._file.write(mask(f"[{time.monotonic() - self._start:8.1f}] 질문: {question} 답: {answer}") + "\n")
        self._file.flush()
        return answer

    def confirm(self, question: str) -> None:
        # ㅛ는 한글 입력 상태에서 누른 y다.
        if self.ask(f"{question} (y를 입력하면 진행)").lower() not in ("y", "yes", "ㅛ"):
            raise Stopped("진행하지 않았습니다.")


log: Log


def run(title: str, command: Sequence[object], timeout: float, cwd: Path = ROOT) -> int | None:
    """출력을 바로 보이며 실행한다. 제한 시간을 넘기면 끝내고 None을 돌려준다."""
    log(f"> {title}")
    start = time.monotonic()
    try:
        process = subprocess.Popen(
            [str(part) for part in command],
            stdin=subprocess.DEVNULL,
            stdout=subprocess.PIPE,
            stderr=subprocess.STDOUT,
            encoding="utf-8",
            errors="replace",
            cwd=cwd,
            env=ENVIRONMENT,
        )
    except OSError as error:
        log(f"  실행하지 못함: {error}")
        return None

    def read() -> None:
        for line in process.stdout:
            log("  " + line.rstrip())

    # 도구가 띄운 ADB 서버가 출력을 붙잡고 있어도 도구가 끝나면 넘어간다.
    reader = threading.Thread(target=read, daemon=True)
    reader.start()
    try:
        code = process.wait(timeout)
    except subprocess.TimeoutExpired:
        process.kill()
        process.wait()
        reader.join(1)
        log(f"  {timeout:.0f}초 안에 끝나지 않아 멈춤")
        return None
    except KeyboardInterrupt:
        # 엔진도 Ctrl+C를 함께 받는다. 하던 기록을 마치게 기다린다.
        log("  Ctrl+C를 받음. 명령이 끝나기를 기다리는 중")
        code = process.wait()
    reader.join(1)
    log(f"  종료 코드 {code} ({code & 0xFFFFFFFF:#x}), {time.monotonic() - start:.1f}초")
    return code


def engine(*arguments: str, timeout: float = 120) -> int | None:
    command = [sys.executable, "-B", "-P", "-m", "sonyvolte", *arguments]
    return run("sonyvolte " + " ".join(arguments), command, timeout)


def quiet(command: Sequence[object], timeout: float = 15) -> str:
    """출력을 화면과 결과에 남기지 않는다. 시리얼을 알아낼 때 쓴다."""
    try:
        done = subprocess.run(
            [str(part) for part in command],
            stdin=subprocess.DEVNULL,
            stdout=subprocess.PIPE,
            stderr=subprocess.DEVNULL,
            encoding="utf-8",
            errors="replace",
            timeout=timeout,
            env=ENVIRONMENT,
        )
    except (OSError, subprocess.TimeoutExpired):
        return ""
    return done.stdout


def powershell(script: str) -> list[object]:
    executable = WINDOWS / "System32" / "WindowsPowerShell" / "v1.0" / "powershell.exe"
    return [executable, "-NoProfile", "-NonInteractive", "-Command", script]


def show_devices() -> None:
    """지금 연결된 Xperia의 장치와 드라이버."""
    run("장치 | 상태 | 문제 코드 | 종류 | 이름 | 서비스 | INF | 제공자 | 버전", powershell(_DEVICES), 90)


def adb_states() -> dict[str, str]:
    if not ADB.is_file():
        raise Stopped("ADB가 설치되지 않았습니다. 4번을 먼저 하세요.")
    states = dict(re.findall(r"^(\S+)\t(\w+)", quiet([ADB, "devices"]), re.MULTILINE))
    for serial in states:
        mask.learn(serial)
    return states


def wait_for_adb(seconds: float) -> str:
    """허용된 기기 한 대의 시리얼."""
    until, last = time.monotonic() + seconds, None
    while time.monotonic() < until:
        states = adb_states()
        if states != last:
            log(f"ADB에 보이는 기기: {', '.join(states.values()) or '없음'}")
            last = states
        if len(states) > 1:
            raise Stopped("기기가 둘 이상입니다. 시험할 Xperia 하나만 연결하세요.")
        for serial, state in states.items():
            if state == "device":
                return serial
        time.sleep(1)
    raise Stopped("허용된 기기를 찾지 못했습니다.")


def is_admin() -> bool:
    return bool(ctypes.windll.shell32.IsUserAnAdmin())


def driver_state() -> None:
    """앱의 드라이버가 등록된 이름과 Windows의 추가 드라이버 목록."""
    sys.path.insert(0, str(ENGINE))
    from sonyvolte import drivers

    for driver in drivers.DRIVERS:
        log(f"  {driver.name}: {', '.join(sorted(drivers.registered(driver))) or '등록되지 않음'}")
    others = sorted((WINDOWS / "INF").glob("oem*.inf"), key=lambda path: (len(path.name), path.name))
    names = [f"{path.name}={drivers.original_name(path.name)}" for path in others]
    log(f"  추가 드라이버 {len(names)}개: {', '.join(names)}")


# 단계


def check_pc() -> None:
    log(f"Windows {platform.version()} {platform.win32_edition()}, {platform.machine()}")
    show = (
        "[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false); $c = Get-CimInstance Win32_ComputerSystem; "
        "\"$((Get-CimInstance Win32_OperatingSystem).Caption) | $($c.Manufacturer) $($c.Model)\"; "
        "\"보안 부팅: $((Get-ItemProperty HKLM:\\SYSTEM\\CurrentControlSet\\Control\\SecureBoot\\State -ErrorAction SilentlyContinue).UEFISecureBootEnabled)\"; "
        "\"메모리 무결성: $((Get-ItemProperty HKLM:\\SYSTEM\\CurrentControlSet\\Control\\DeviceGuard\\Scenarios\\HypervisorEnforcedCodeIntegrity -ErrorAction SilentlyContinue).Enabled)\"; "
        "\"표시 언어: $((Get-UICulture).Name)\""
    )
    run("Windows 정보", powershell(show), 60)
    log(f"관리자 권한으로 실행 중: {'예' if is_admin() else '아니요'}")
    path = os.environ.get("PATH", "")
    for name in ("dotnet", "python", "adb"):
        log(f"PC에 설치된 {name}: {shutil.which(name, path=path) or '없음'}")
    folder = Path(os.environ.get("ProgramFiles", r"C:\Program Files")) / "dotnet" / "shared"
    runtimes = [f"{path.parent.name} {path.name}" for path in sorted(folder.glob("*/*"))] if folder.is_dir() else []
    log(f"PC에 설치된 .NET 런타임: {', '.join(runtimes) or '없음'}")
    log("드라이버:")
    driver_state()
    engine("version")
    engine("dependencies", "check")
    # 둘 다 시리얼 포트를 열지 않는다.
    run("EfsTools version", [EFSTOOLS, "version"], 60, EFSTOOLS.parent)
    run("EfsTools help", [EFSTOOLS, "help"], 60, EFSTOOLS.parent)


def open_app() -> None:
    log("앱을 엽니다. 창을 닫으면 이 메뉴로 돌아옵니다.")
    log("- 처음이면 메인과 필수 프로그램 화면이 제대로 보이는지, 드라이버와 ADB가 설치 필요로 나오는지 보세요.")
    log("- 부트로더 언락과 락, 플래싱, EFS 업로드는 실행하지 마세요.")
    run("SonyVoLTE.exe", [APP / "SonyVoLTE.exe"], 24 * 3600, APP)
    log.ask("화면에서 다르거나 이상했던 것(없으면 Enter):")


def install_refused() -> None:
    if is_admin():
        raise Stopped("이미 관리자 권한이라 승인 창이 나오지 않습니다. UAC를 켠 일반 계정으로 로그인해 다시 여세요.")
    log("관리자 권한 승인 창이 나오면 이번에는 '아니요'를 누르세요. 거부했을 때의 결과를 봅니다.")
    log.confirm("시작할까요?")
    engine("dependencies", "install", "driver", "--yes", timeout=600)
    driver_state()


def install() -> None:
    log("드라이버 5개와 ADB를 설치합니다. 관리자 권한 승인 창에서 '예'를 누르세요.")
    log("그 뒤에 Windows 보안 창(이 장치 소프트웨어를 설치하시겠습니까?)은 나오지 않는 것이 정상입니다. 나오면 게시자 이름을 봐 두고 '설치'를 누르세요.")
    log.confirm("시작할까요?")
    engine("dependencies", "install", "driver", "adb", "--yes", timeout=1800)
    log.ask("Windows 보안 창이 나왔으면 횟수와 게시자를, 나오지 않았으면 n을 입력하세요:")
    driver_state()
    engine("dependencies", "check")


def install_again() -> None:
    log("이미 설치된 드라이버를 한 번 더 설치해 종료 코드를 봅니다. 승인 창에서 '예'를 누르세요.")
    log.confirm("시작할까요?")
    engine("dependencies", "install", "driver", "--yes", timeout=1800)
    driver_state()


def connect() -> None:
    log("Xperia를 켠 상태로 USB에 연결하세요. USB 디버깅 허용 창이 나오면 '이 컴퓨터에서 항상 허용'을 고르고 허용하세요.")
    serial = wait_for_adb(300)
    show_devices()
    engine("devices", "list")
    engine("devices", "info", "--serial", serial)


def reboots() -> None:
    serial = wait_for_adb(30)
    log("Bootloader, Fastboot, Android 순서로 재부팅하며 모드마다 붙은 드라이버를 봅니다. 데이터는 지워지지 않습니다.")
    log("멈추면 전원 버튼과 볼륨 위 버튼을 길게 눌러 다시 켤 수 있습니다.")
    log.confirm("기기를 재부팅할까요?")
    for mode, wait in (("bootloader", 60), ("fastboot", 60), ("system", 180)):
        code = engine("device", "reboot", "--to", mode, "--wait", str(wait), "--serial", serial, "--yes", timeout=wait + 120)
        for found in re.findall(r"^(\S+)\s+fastboot", quiet([FASTBOOT, "devices"]), re.MULTILINE):
            mask.learn(found)
        show_devices()
        if code != 0:
            log("드라이버가 늦게 붙는지 60초 뒤에 한 번 더 봅니다.")
            time.sleep(60)
            show_devices()
            run("fastboot devices", [FASTBOOT, "devices"], 15)
            raise Stopped(f"{mode}(으)로 재부팅하는 단계에서 멈췄습니다. 다음 재부팅은 하지 않았습니다.")


def diag() -> None:
    serial = wait_for_adb(30)
    log("진단 포트를 엽니다. 루트 권한을 쓰고 USB 설정을 잠시 바꿉니다. 재부팅하면 돌아갑니다. EFS에는 기록하지 않습니다.")
    log("1 IV와 5 IV에서는 하지 마세요. 재부팅해도 남는 설정이 필요한 기종입니다.")
    log.confirm("진단 포트를 열까요?")
    code = engine(
        "efs", "open-diag", "--variant", "standard", "--wait", "--timeout", "180", "--serial", serial, "--yes", timeout=420
    )
    engine("efs", "diag-status")
    show_devices()
    if code == 0:
        # 읽기만 한다. 모뎀의 EFS 크기와 남은 공간이 나온다.
        run("EfsTools efsInfo", [EFSTOOLS, "efsInfo"], 120, EFSTOOLS.parent)
    log.confirm("재부팅해 포트를 닫을까요?")
    code = engine("device", "reboot", "--to", "system", "--wait", "180", "--serial", serial, "--yes", timeout=300)
    show_devices()
    if code != 0:
        raise Stopped("재부팅을 확인하지 못했습니다. 기기에서 직접 다시 시작해 USB 설정을 되돌린 뒤 9번을 하세요.")


def flash_mode() -> None:
    log("플래시 모드의 장치가 어떻게 보이는지만 봅니다. 이 모드의 드라이버는 앱이 설치하지 않습니다. 기기에는 아무것도 보내지 않습니다.")
    log("1. 케이블을 뽑고 Xperia의 전원을 끕니다. 2. 볼륨 아래 버튼을 누른 채 케이블을 연결합니다.")
    log("180초 동안 기다립니다.")
    start = time.monotonic()
    while FLASH_MODE not in quiet(powershell(_IDS), 60).upper():
        if time.monotonic() - start > 180:
            show_devices()
            raise Stopped("플래시 모드의 기기가 보이지 않았습니다.")
        time.sleep(1)
    log(f"플래시 모드의 기기가 보임({time.monotonic() - start:.0f}초)")
    time.sleep(5)
    show_devices()
    log("케이블을 뽑고 전원 버튼을 길게 눌러 켜세요.")


def remove() -> None:
    log("필수 드라이버와 ADB를 제거합니다. 전부터 있던 같은 드라이버도 제거됩니다. 승인 창에서 '예'를 누르세요. 앱 창은 먼저 닫으세요.")
    if log.ask("Xperia를 켜서 다시 연결한 뒤 Enter를 누르세요. 연결하지 않고 하려면 n:").lower() not in ("n", "ㅜ"):
        wait_for_adb(180)
        show_devices()
    log.confirm("시작할까요?")
    engine("dependencies", "remove", "driver", "adb", "--yes", timeout=1800)
    driver_state()
    show_devices()
    engine("dependencies", "check")


STEPS: tuple[tuple[str, Callable[[], None]], ...] = (
    ("PC 점검 (바꾸는 것 없음)", check_pc),
    ("앱 열기", open_app),
    ("설치 - 승인 창에서 '아니요'", install_refused),
    ("설치 - 승인 창에서 '예'", install),
    ("드라이버 다시 설치", install_again),
    ("Xperia 연결", connect),
    ("재부팅하며 모드마다 드라이버 확인", reboots),
    ("진단 포트 (루팅한 기기)", diag),
    ("플래시 모드 장치 확인", flash_mode),
    ("드라이버와 ADB 제거", remove),
)


def save_logs(offset: int) -> None:
    """엔진의 작업 기록과 이번에 늘어난 Windows 장치 설치 로그를 가려서 남긴다."""
    target = RESULTS / log.path.stem
    for name in ("history", "logs"):
        for path in (APP / "data" / name).rglob("*"):
            if path.is_file():
                copy = target / name / path.relative_to(APP / "data" / name)
                copy.parent.mkdir(parents=True, exist_ok=True)
                copy.write_text(mask(path.read_text(encoding="utf-8", errors="replace")), encoding="utf-8")
    try:
        with SETUP_LOG.open("rb") as file:
            # 로그가 새 파일로 바뀌었으면 처음부터 읽는다.
            file.seek(offset if offset <= SETUP_LOG.stat().st_size else 0)
            added = file.read().decode("utf-8", errors="replace")
    except OSError:
        return
    target.mkdir(parents=True, exist_ok=True)
    (target / "setupapi.dev.txt").write_text(mask(added), encoding="utf-8")


def check_place() -> str | None:
    if not (APP / "SonyVoLTE.exe").is_file() or not (ENGINE / "sonyvolte").is_dir():
        return "폴더의 파일이 모자랍니다. 폴더 전체를 복사하세요."
    if str(ROOT).startswith("\\\\") or ctypes.windll.kernel32.GetDriveTypeW(ROOT.anchor) == 4:
        return "네트워크 폴더에서는 관리자 권한으로 설치할 수 없습니다. 폴더 전체를 C:\\SonyVoLTE-Test에 복사한 뒤 거기에서 여세요."
    if not re.fullmatch(r"[A-Za-z0-9\\:._-]+", str(ROOT)):
        return "경로에 공백이나 한글이 있습니다. 폴더 전체를 C:\\SonyVoLTE-Test에 복사하세요."
    return None


def main() -> None:
    global log
    problem = check_place()
    if problem:
        print(problem)
        return
    log = Log()
    try:
        offset = SETUP_LOG.stat().st_size
    except OSError:
        offset = 0
    log(f"시험 폴더 {ROOT}, 묶음 {(ROOT / 'bundle.json').read_text(encoding='utf-8').strip()}")
    while True:
        print()
        for number, (name, _) in enumerate(STEPS, 1):
            print(f" {number:2}. {name}")
        print("  0. 끝내기")
        try:
            choice = input("번호: ").strip()
        except EOFError:
            choice = "0"
        except KeyboardInterrupt:
            continue
        if choice == "0":
            break
        if not choice.isascii() or not choice.isdigit() or int(choice) > len(STEPS):
            continue
        name, step = STEPS[int(choice) - 1]
        log(f"== {choice}. {name}")
        try:
            step()
            log(f"== {choice}번을 마침")
        except Stopped as error:
            log(f"== {choice}번을 멈춤: {error}")
        except (KeyboardInterrupt, EOFError):
            log(f"== {choice}번을 멈춤: 사용자가 멈춤")
        except Exception as error:  # 한 단계의 오류로 나머지 결과를 잃지 않는다.
            log(f"== {choice}번을 멈춤: {type(error).__name__}: {error}")
        save_logs(offset)
    print(f"\n결과: {RESULTS}\n이 results 폴더를 공유 폴더의 Test 안에 복사해 주세요.")


if __name__ == "__main__":
    main()
