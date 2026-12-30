import json
import os
import unittest

from support import OTHER_SERIAL, SERIAL, EngineTest, exclusive

from sonyvolte import history, winapi

OPEN, UPLOAD, CLOSE, FLASH = history.STEP_OPEN, history.STEP_UPLOAD, history.STEP_CLOSE, history.STEP_FLASH
BACKUP, ROUND = "common.step.efs.backup", history.STEP_ROUND

GONE = {"pid": 4, "startedAt": "1"}


def at(minute, second=0):
    return f"2026-12-19T15:{minute:02}:{second:02}+09:00"


def step(name, minute, status="done", lost=False, **args):
    return {
        "id": name,
        "nameKey": name,
        "args": args,
        "kind": "write",
        "status": status,
        "startedAt": at(minute),
        "endedAt": None if status == "started" else at(minute, 30),
        "connectionLost": lost,
    }


class HistoryTest(EngineTest):
    def setUp(self):
        super().setUp()
        self.folder = self.app / "data" / "history"
        self.me = {"pid": os.getpid(), "startedAt": winapi.process_start_id(os.getpid())}

    def write(self, number, minute=0, serial=SERIAL, **changes):
        """닫힌 기록 하나. changes로 필드를 바꾸고, open=True이면 두 프로세스가 끝난 열린 기록이다."""
        record_id = f"20261219T06{minute:02}00Z-{number:06x}"
        is_open = changes.pop("open", False)
        content = {
            "formatVersion": 1,
            "id": record_id,
            "group": None,
            "task": "efs",
            "taskArgs": {},
            "source": "wizard",
            "startedAt": at(minute),
            "endedAt": None if is_open else at(minute, 50),
            "savedAt": at(59) if is_open else at(minute, 50),
            "outcome": None if is_open else "done",
            "exitCode": None if is_open else 0,
            "interruptedAt": None,
            "device": {
                "model": "XQ-EC72",
                "maskedSerial": "QV71\u2022\u2022\u2022\u2022A2",
                "build": "69.1.A.2.78",
                "serialHash": history.serial_hash(serial),
            },
            "versions": {"app": "0.1.0", "engine": "0.1.0"},
            "inputs": {},
            "steps": [],
            "error": None,
            "log": [],
            "owner": GONE,
            "engine": GONE,
        } | changes
        self.folder.mkdir(parents=True, exist_ok=True)
        (self.folder / f"{record_id}.json").write_text(json.dumps(content), encoding="utf-8")
        return record_id

    def list(self):
        return self.run_json("history", "list")["data"]

    def problem(self, serial=SERIAL):
        result = self.run_json("history", "efs-status", "--serial", serial)
        self.assertEqual(result["exitCode"], 0)
        record = result["data"]["record"]
        return record and (record["id"], record["reason"])


class ListTest(HistoryTest):
    def test_no_folder_is_an_empty_list(self):
        self.assertEqual(self.list(), {"records": [], "unreadable": 0})
        self.assertFalse(self.folder.exists())
        self.assertEqual(self.run_text("history", "list")[1].strip(), "기록이 없습니다.")

    def test_records_are_newest_first_with_the_listed_fields(self):
        old = self.write(1, 1, startedAt="2026-12-19T06:01:00Z")
        new = self.write(2, 2, task="adv.flash", source="adv", outcome="partial", group="run-1")
        # 시간대가 달라도 실제 시각으로 비교한다.
        middle = self.write(3, 3, startedAt="2026-12-19T01:01:30-05:00", taskArgs={"command": "efs upload"}, task="cli")
        records = self.list()["records"]
        self.assertEqual([record["id"] for record in records], [new, middle, old])
        self.assertEqual(
            records[0],
            {
                "id": new,
                "task": "adv.flash",
                "source": "adv",
                "group": "run-1",
                "startedAt": at(2),
                "endedAt": at(2, 50),
                "outcome": "partial",
                "taskArgs": {},
            },
        )
        _, text = self.run_text("history", "list")
        self.assertIn("일부 적용", text)
        self.assertIn("CLI · efs upload", text)

    def test_open_record_is_interrupted_only_after_both_processes_end(self):
        ended = self.write(1, 1, open=True)
        self.write(2, 2, open=True, owner=self.me)
        running = self.write(3, 3, open=True, engine=self.me)
        self.assertEqual([(r["id"], r["outcome"]) for r in self.list()["records"]], [(ended, "interrupted")])
        self.assertIsNone(self.run_json("history", "show", running)["data"]["outcome"])
        # 같은 번호를 다른 프로세스가 다시 쓰고 있다.
        reused = self.write(4, 4, open=True, owner=self.me | {"startedAt": "1"})
        self.assertEqual(self.run_json("history", "show", reused)["data"]["outcome"], "interrupted")

    def test_unreadable_files_are_counted_and_kept(self):
        good = self.write(1)
        broken = {
            "a.json": "{",
            "b.json": json.dumps({"formatVersion": 2}),
            "c.json": json.dumps({"formatVersion": 1, "id": "c", "task": "efs"}),
            "d.json": json.dumps({"formatVersion": 1, "id": "x", "task": "efs", "startedAt": at(1)}),
            "e.json": json.dumps({"formatVersion": 1, "id": "e", "task": "efs", "startedAt": "2026-12-19T15:00:00"}),
            "f.json": json.dumps({"formatVersion": 1, "id": "f", "task": "efs", "startedAt": at(1), "steps": [1]}),
        }
        for name, text in broken.items():
            (self.folder / name).write_text(text, encoding="utf-8")
        (self.folder / f"{good}.json.12.tmp").write_text("{", encoding="utf-8")
        data = self.list()
        self.assertEqual(([record["id"] for record in data["records"]], data["unreadable"]), ([good], len(broken)))
        for name, text in broken.items():
            self.assertEqual((self.folder / name).read_text(encoding="utf-8"), text)

    def test_file_held_by_another_program_is_unreadable(self):
        record_id = self.write(1)
        with exclusive(self.folder / f"{record_id}.json"):
            self.assertEqual(self.list(), {"records": [], "unreadable": 1})
            self.assertEqual(self.run_json("history", "show", record_id)["reason"], "history-unreadable")

    def test_unreadable_folder_fails(self):
        self.folder.parent.mkdir()
        self.folder.write_text("", encoding="utf-8")
        result = self.run_json("history", "list")
        self.assertEqual((result["exitCode"], result["reason"]), (1, "history-unreadable"))
        self.run_text("history", "list")
        self.assertIn("기록 폴더", self.stderr)


class ShowTest(HistoryTest):
    def test_details_leave_out_processes_and_the_serial_hash(self):
        record_id = self.write(
            1,
            1,
            outcome="failed",
            exitCode=1,
            inputs={"sim1": "SKT/sim1/", "rounds": 2},
            steps=[step(UPLOAD, 1, "failed", slot=1)],
            error={"stepId": "x", "command": "EfsTools", "output": ["boom"], "messageKey": "adv.fail.title"},
            backup={"state": "off"},
        )
        result = self.run_json("history", "show", record_id)
        data = result["data"]
        self.assertEqual((result["exitCode"], result["historyId"], data["outcome"]), (0, None, "failed"))
        self.assertFalse({"owner", "engine"} & data.keys())
        self.assertEqual(list(data["device"]), ["model", "maskedSerial", "build"])
        self.assertEqual((data["backup"], data["steps"][0]["args"]), ({"state": "off"}, {"slot": 1}))
        self.assertNotIn("diagReset", data)
        code, text = self.run_text("history", "show", record_id)
        self.assertEqual(code, 0)
        for expected in ("VoLTE 패치 · EFS 패치", "50초", "SKT/sim1/", "SIM 1 업로드", "마지막 명령: EfsTools", "boom"):
            self.assertIn(expected, text)

    def test_wrong_id_is_rejected_before_any_file_is_read(self):
        self.write(1)
        for values in ((), ("..\\..\\settings",), ("20261219T063012Z-A1B2C3",), ("20261219T063012Z-a1b2c3", "x")):
            result = self.run_json("history", "show", *values)
            self.assertEqual((result["exitCode"], result["args"]), (5, {"name": "id"}), values)

    def test_missing_and_newer_records_are_unreadable(self):
        newer = self.write(1, formatVersion=2)
        for record_id in ("20261219T063012Z-a1b2c3", newer):
            result = self.run_json("history", "show", record_id)
            self.assertEqual((result["exitCode"], result["reason"]), (1, "history-unreadable"))


class EfsStatusTest(HistoryTest):
    def lost(self, number=1, minute=1, **changes):
        """SIM 1을 마치고 SIM 2를 올리다 끊긴 기록."""
        steps = [
            step(OPEN, minute),
            step(UPLOAD, minute + 1, slot=1),
            step(UPLOAD, minute + 2, "unknown", lost=True, slot=2),
            step(CLOSE, minute + 3, "failed", lost=True),
        ]
        inputs = {"sim1": "SKT/sim1/", "sim2": "KT/sim2/"}
        return self.write(number, minute, **{"outcome": "partial", "inputs": inputs, "steps": steps} | changes)

    def test_nothing_to_report(self):
        self.assertIsNone(self.problem())
        self.write(1, steps=[step(OPEN, 0), step(UPLOAD, 1, slot=1), step(CLOSE, 2)])
        # 백업 중에 끊긴 것, 끊김이 아닌 되돌리기 실패는 세지 않는다.
        self.write(2, 5, inputs={"sim1": "SKT/sim1/"}, steps=[step(BACKUP, 5, "failed", lost=True)])
        self.write(3, 6, inputs={"sim1": "SKT/sim1/"}, steps=[step(UPLOAD, 6, slot=1), step(CLOSE, 7, "failed")])
        self.assertIsNone(self.problem())
        self.assertEqual(self.tools.calls, [])

    def test_serial_is_required(self):
        result = self.run_json("history", "efs-status")
        self.assertEqual((result["exitCode"], result["args"]), (5, {"name": "--serial"}))

    def test_disconnected_record_of_this_device(self):
        record_id = self.lost()
        result = self.run_json("history", "efs-status", "--serial", SERIAL)
        self.assertEqual(
            result["data"]["record"],
            {
                "id": record_id,
                "model": "XQ-EC72",
                "maskedSerial": "QV71\u2022\u2022\u2022\u2022A2",
                "startedAt": at(1),
                "reason": "disconnected",
            },
        )
        self.assertIsNone(self.problem(OTHER_SERIAL))
        _, text = self.run_text("history", "efs-status", "--serial", SERIAL)
        self.assertIn("연결이 끊긴", text)

    def test_only_the_unfinished_sim_has_to_be_uploaded_again(self):
        record_id = self.lost()
        self.write(2, 10, steps=[step(UPLOAD, 10, slot=1), step(CLOSE, 11)])
        self.assertEqual(self.problem(), (record_id, "disconnected"))
        self.write(3, 20, task="cli", steps=[step(UPLOAD, 20, slot=2)])
        self.assertIsNone(self.problem())

    def test_last_reset_after_the_loss_has_to_succeed(self):
        record_id = self.lost()
        self.write(2, 10, steps=[step(UPLOAD, 10, slot=2), step(CLOSE, 11), step(CLOSE, 12, "failed")])
        self.assertEqual(self.problem(), (record_id, "disconnected"))
        self.write(3, 20, task="cli", steps=[step(CLOSE, 20)])
        self.assertIsNone(self.problem())

    def test_sim_that_never_started_is_unfinished(self):
        steps = [step(OPEN, 1, "failed", lost=True), step(CLOSE, 2)]
        record_id = self.write(1, 1, inputs={"sim1": "SKT/sim1/", "sim2": None}, steps=steps)
        self.assertEqual(self.problem(), (record_id, "disconnected"))
        self.write(2, 10, steps=[step(UPLOAD, 10, slot=1), step(CLOSE, 11)])
        self.assertIsNone(self.problem())

    def test_stopped_sim_is_unfinished(self):
        """v0.29까지의 기록. 회차를 하나라도 올리고 중지했으면 앞에서 마쳤어도 다시 올려야 한다."""
        steps = [
            step(UPLOAD, 1, slot=1),
            step(UPLOAD, 2, "skipped", slot=1),
            step(ROUND, 2),
            step(CLOSE, 3, "failed", lost=True),
            step(CLOSE, 4),
        ]
        record_id = self.write(1, 1, inputs={"sim1": "SKT/sim1/"}, steps=steps)
        self.assertEqual(self.problem(), (record_id, "disconnected"))
        # 회차를 시작하지 않고 건너뛴 것은 앞의 결과를 바꾸지 않는다.
        self.write(1, 1, inputs={"sim1": "SKT/sim1/"}, steps=[*steps[:2], *steps[3:]])
        self.assertIsNone(self.problem())

    def test_retry_in_the_same_record_resolves_the_loss(self):
        steps = [
            step(UPLOAD, 1, "failed", lost=True, slot=1),
            step(CLOSE, 2, "failed", lost=True),
            # 시각이 같은 단계는 적힌 순서로 본다.
            step(UPLOAD, 2, slot=1),
            step(CLOSE, 2),
        ]
        self.write(1, 1, inputs={"sim1": "SKT/sim1/"}, steps=steps)
        self.assertIsNone(self.problem())

    def test_unroot_flash_ends_the_warning(self):
        for status, expected in (("failed", True), ("skipped", True), ("done", False), ("unknown", False)):
            record_id = self.lost()
            self.write(2, 10, task="unroot", steps=[step(FLASH, 10, status, partition="init_boot_a")])
            self.assertEqual(self.problem(), (record_id, "disconnected") if expected else None, status)
        self.write(2, 10, task="adv.flash", steps=[step(FLASH, 10, partition="init_boot_a")])
        self.assertEqual(self.problem(), (record_id, "disconnected"))
        # 언루팅보다 뒤에 끊긴 기록은 다시 알린다.
        self.write(2, 10, task="unroot", steps=[step(FLASH, 10, partition="init_boot_a")])
        latest = self.lost(3, 20)
        self.assertEqual(self.problem(), (latest, "disconnected"))

    def test_interrupted_upload(self):
        inputs = {"sim1": "SKT/sim1/"}
        opened = [step(OPEN, 1), step(UPLOAD, 2, "started", slot=1)]
        record_id = self.write(1, 1, open=True, inputs=inputs, steps=opened)
        self.assertEqual(self.problem(), (record_id, "interrupted"))
        for changes in ({"owner": self.me}, {"engine": self.me}):
            self.write(1, 1, open=True, inputs=inputs, steps=opened, **changes)
            self.assertIsNone(self.problem())
        # 되돌리기를 시작만 했으면 결과가 없다.
        self.write(1, 1, open=True, inputs=inputs, steps=[*opened, step(CLOSE, 3, "started")])
        self.assertEqual(self.problem(), (record_id, "interrupted"))
        self.write(1, 1, open=True, inputs=inputs, steps=[*opened, step(CLOSE, 3, "failed")])
        self.assertIsNone(self.problem())
        self.write(1, 1, open=True, inputs=inputs, steps=[step(BACKUP, 1, "started")])
        self.assertIsNone(self.problem())

    def test_interruption_is_resolved_like_a_loss(self):
        steps = [step(UPLOAD, 1, "started", slot=1)]
        self.write(1, 1, open=True, savedAt=at(1), inputs={"sim1": "SKT/sim1/"}, steps=steps)
        self.write(2, 10, steps=[step(UPLOAD, 10, slot=1), step(CLOSE, 11)])
        self.assertIsNone(self.problem())

    def test_continued_record_keeps_the_interruption(self):
        inputs = {"sim1": "SKT/sim1/"}
        steps = [step(OPEN, 1), step(UPLOAD, 2, "started", slot=1)]
        retry = [step(UPLOAD, 10, "failed", slot=1), step(CLOSE, 11)]
        record_id = self.write(1, 1, interruptedAt=at(2), outcome="failed", inputs=inputs, steps=steps + retry)
        self.assertEqual(self.problem(), (record_id, "interrupted"))
        retry[0]["status"] = "done"
        self.write(1, 1, interruptedAt=at(2), inputs=inputs, steps=steps + retry)
        self.assertIsNone(self.problem())

    def test_interruption_wins_over_a_loss_in_the_same_record(self):
        steps = [step(UPLOAD, 1, "failed", lost=True, slot=1), step(UPLOAD, 5, "started", slot=1)]
        record_id = self.write(1, 1, open=True, inputs={"sim1": "SKT/sim1/"}, steps=steps)
        self.assertEqual(self.problem(), (record_id, "interrupted"))

    def test_opening_the_port_alone_is_not_an_upload(self):
        self.write(1, 1, task="adv.diag", open=True, steps=[step(OPEN, 1, "started")])
        self.write(2, 2, task="adv.diag", outcome="failed", steps=[step(OPEN, 2, "failed", lost=True)])
        self.assertIsNone(self.problem())


if __name__ == "__main__":
    unittest.main()
