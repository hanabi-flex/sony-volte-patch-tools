"""진단 포트, VoLTE와 EFS 업로드 시험이 함께 쓰는 예시 기기."""

import hashlib
from unittest import mock

from support import GETPROP, SERIAL, CacheTest, adb_devices, failed, write_executable

from sonyvolte import device_work, diag, plans, su, upload
from sonyvolte.winapi import SerialPort

ON = adb_devices((SERIAL, "device"))
GONE = adb_devices()
# 잠깐 끊겼다가 새 연결로 돌아온다.
BACK = [GONE, GONE, adb_devices((SERIAL, "device", 7))]
NOT_FOUND = failed(f"adb.exe: device '{SERIAL}' not found")
PARENT = r"USB\VID_05C6&PID_90F7\1"
PORT = SerialPort("Qualcomm HS-USB MSM Diagnostics 90F7 (COM5)", "COM5", PARENT)
# 모뎀이 아닌 칩의 포트.
MDM = SerialPort("Qualcomm HS-USB MDM Diagnostics 90F7 (COM3)", "COM3", PARENT)
OTHER_PORT = SerialPort("Qualcomm HS-USB Diagnostics 9091 (COM9)", "COM9", r"USB\VID_05C6&PID_9091\2")

SU_ID = f"adb -s {SERIAL} shell su -c id"
SETTING = f"adb -s {SERIAL} shell getprop persist.usb.eng"
STANDARD = f"adb -s {SERIAL} {' '.join(('shell', *plans.OPEN_DIAG[plans.STANDARD]))}"
MARK4 = f"adb -s {SERIAL} {' '.join(('shell', *plans.OPEN_DIAG[plans.MARK4]))}"
RESET = f"adb -s {SERIAL} {' '.join(('shell', *plans.CLOSE_DIAG))}"


class DeviceTest(CacheTest):
    """루팅된 기기 한 대가 ADB로 연결되어 있다."""

    def setUp(self):
        super().setUp()
        self.install_adb()
        write_executable(self.app / "util" / "EfsTools" / "EfsTools.exe")
        self.tools.answers |= {
            "adb devices -l": ON,
            f"adb -s {SERIAL} shell getprop": GETPROP,
            SU_ID: "uid=0(root) gid=0(root)",
            SETTING: "0\n",
            STANDARD: self.open_port,
            MARK4: self.open_port,
            RESET: self.turn_off,
        }
        for owner, name, value in (
            (diag, "_INTERVAL", 0.01),
            (diag, "_DEPARTURE_LIMIT", 0.05),
            (diag, "_MODEM_LIMIT", 0.05),
            (diag, "_MODEM_INTERVAL", 0.01),
            (diag, "_FALLBACK_LIMIT", 0.05),
            # 돌아오는 기기를 세 번 조회한다. PC가 바빠도 그 안에 끝나야 한다.
            (diag, "RECONNECT_LIMIT", 0.5),
            (device_work, "_INTERVAL", 0.01),
            (su, "_GRACE", 0.05),
            (upload, "_OPEN_LIMIT", 0),
            (upload, "_OPEN_INTERVAL", 0.01),
        ):
            patch = mock.patch.object(owner, name, value)
            patch.start()
            self.addCleanup(patch.stop)

    def open_port(self):
        self.ports = [PORT]
        return ""

    def turn_off(self):
        self.tools.answers[SETTING] = "0\n"
        return ""

    def use_mark4(self):
        self.tools.answers[f"adb -s {SERIAL} shell getprop"] = GETPROP.replace("XQ-EC72", "XQ-CT72")

    def sent(self):
        """기기나 EFS를 바꾸는 명령."""
        words = (" setprop ", " reboot", "uploadDirectory")
        return [call for call in self.tools.calls if any(word in call for word in words)]

    def steps(self, events, phase="start"):
        found = [event for event in events if event["type"] == "step" and event["phase"] == phase]
        return [event["id"] if phase == "start" else (event["id"], event["status"]) for event in found]

    def keys(self, events, line=None):
        return [event["key"] for event in events if event.get("key") and line in (None, event["line"])]

    def statuses(self, result):
        return [(item["id"], item["status"]) for item in result["items"]]

    def assert_result(self, result, code, reason=None):
        self.assertEqual((result["exitCode"], result["reason"]), (code, reason), result)


def digest(text: str) -> str:
    return hashlib.sha256(text.encode("latin-1")).hexdigest()
