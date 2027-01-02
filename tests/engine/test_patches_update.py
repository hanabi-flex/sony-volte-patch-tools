"""patches update와 patches cache clear. GitHub 대신 127.0.0.1의 임시 서버를 쓴다."""

import _winapi
import hashlib
import io
import json
import os
import threading
import time
import unittest
import zipfile
from collections import deque
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from unittest import mock

from support import CACHE_COMMIT, CacheTest, access, exclusive, ordinary_access

from sonyvolte import github, locks, patches
from sonyvolte.paths import AppFolder

REPOSITORY = "hellojo011/Xperia_KR_EFS_REPO"
STABLE, OLDER, LAB = "261111-1425", "261010-0000", "261206-0159-LAB"
COMMIT, OLDER_COMMIT, LAB_COMMIT = "d" * 40, "e" * 40, "f" * 40
TIME = "2026-11-11T04:48:27Z"
DOWNLOAD, VERIFY = "common.step.profile.download", "common.step.profile.verify"


def git_sha(content):
    return hashlib.sha1(b"blob %d\0" % len(content) + content).hexdigest()


class Answer:
    """상태 코드와 머리글을 정한 답. announced는 실제보다 크게 알리는 크기다."""

    def __init__(self, content=b"", status=200, announced=None, **headers):
        self.content, self.status, self.announced, self.headers = content, status, announced, headers


class Server:
    """주소마다 정해 둔 답을 돌려준다. 답이 함수이면 부를 때마다 실행하고, deque이면 차례로 쓴다."""

    def __init__(self):
        self.pages, self.requests = {}, []
        owner = self

        class Handler(BaseHTTPRequestHandler):
            def do_GET(self):
                owner.requests.append(self.path)
                answer = owner.pages.get(self.path, Answer(status=404))
                if isinstance(answer, deque):
                    answer = answer.popleft()
                if callable(answer):
                    answer(self)
                    return
                if not isinstance(answer, Answer):
                    answer = Answer(answer if isinstance(answer, bytes) else json.dumps(answer).encode())
                self.send_response(answer.status)
                self.send_header("Content-Length", str(answer.announced or len(answer.content)))
                for name, value in answer.headers.items():
                    self.send_header(name.replace("_", "-"), value)
                self.end_headers()
                self.wfile.write(answer.content)

            def log_message(self, *args):
                pass

        self._server = ThreadingHTTPServer(("127.0.0.1", 0), Handler)
        self.url = f"http://127.0.0.1:{self._server.server_port}"
        threading.Thread(target=self._server.serve_forever, args=(0.01,), daemon=True).start()

    def close(self):
        self._server.shutdown()
        self._server.server_close()


class UpdateTest(CacheTest):
    def setUp(self):
        super().setUp()
        self.server = Server()
        self.addCleanup(self.server.close)
        self.pages = self.server.pages
        for patch in (
            mock.patch.object(github, "_API", f"{self.server.url}/api"),
            mock.patch.object(github, "_RAW", f"{self.server.url}/raw"),
            mock.patch.object(github, "_ARCHIVE", f"{self.server.url}/zip"),
            mock.patch.object(github, "RETRY_DELAY", 0.01),
            # PC의 프록시 설정을 쓰지 않는다.
            mock.patch.dict(os.environ, {"no_proxy": "*"}),
        ):
            patch.start()
            self.addCleanup(patch.stop)
        self.files |= {"SKT/sim1/nv/item_files/empty": b"", "SKT/sim1/nv/a.xml": b"one\ntwo\n"}
        api = f"/api/repos/{REPOSITORY}/"
        self.api = api
        self.pages[f"{api}releases?per_page=100&page=1"] = [
            {"tag_name": LAB, "published_at": "2026-12-06T00:00:00Z", "draft": False},
            {"tag_name": OLDER, "published_at": "2026-10-10T00:00:00Z", "draft": False},
            {"tag_name": STABLE, "published_at": "2026-11-11T05:25:00Z", "draft": False},
            {"tag_name": "261220-0000", "published_at": None, "draft": True},
        ]
        self.pages[f"{api}tags?per_page=100&page=1"] = [
            {"name": LAB, "commit": {"sha": LAB_COMMIT}},
            {"name": "plain", "commit": {"sha": LAB_COMMIT}},
        ]
        self.pages[f"{api}git/commits/{LAB_COMMIT}"] = {"committer": {"date": TIME}}
        for tag, commit in ((STABLE, COMMIT), (OLDER, OLDER_COMMIT)):
            self.pages[f"{api}commits/tags/{tag}?per_page=1"] = {
                "sha": commit,
                "commit": {"committer": {"date": TIME}},
            }
        self.archive = f"/zip/{REPOSITORY}/zip/{COMMIT}"
        for commit in (COMMIT, OLDER_COMMIT, LAB_COMMIT):
            self.publish(commit)

    def publish(self, commit, archived=None):
        """커밋의 트리, ZIP과 원본 파일. archived는 ZIP에만 다르게 넣을 내용이고 None이면 뺀다."""
        content = self.files | {"README.md": b"readme"}
        folders = {"/".join(path.split("/")[:count]) for path in content for count in range(1, path.count("/") + 1)}
        self.tree = [{"path": path, "mode": "040000", "type": "tree", "sha": "0" * 40} for path in sorted(folders)]
        self.tree += [
            {"path": path, "mode": "100644", "type": "blob", "sha": git_sha(data), "size": len(data)}
            for path, data in content.items()
        ]
        self.pages[f"{self.api}git/trees/{commit}?recursive=1"] = {"tree": self.tree, "truncated": False}
        packed = io.BytesIO()
        with zipfile.ZipFile(packed, "w", zipfile.ZIP_DEFLATED) as archive:
            for path in ["", *(f"{folder}/" for folder in sorted(folders))]:
                archive.writestr(f"Xperia_KR_EFS_REPO-{commit}/{path}", b"")
            for path, data in (content | (archived or {})).items():
                if data is not None:
                    archive.writestr(f"Xperia_KR_EFS_REPO-{commit}/{path}", data)
        self.pages[f"/zip/{REPOSITORY}/zip/{commit}"] = packed.getvalue()
        for path, data in content.items():
            self.pages[f"/raw/{REPOSITORY}/{commit}/{path}"] = data

    def update(self, *options):
        return self.run_json("patches", "update", "--yes", *options)

    def snapshot(self):
        return {
            path.relative_to(self.cache).as_posix(): path.read_bytes()
            for path in self.cache.rglob("*")
            if path.is_file()
        }

    def assert_failed(self, result, reason, code=1, **args):
        self.assertEqual((result["exitCode"], result["reason"], result["args"]), (code, reason, args))
        self.assertEqual(self.work_folders(), [])

    def work_folders(self):
        work = self.app / "data" / "work"
        return list(work.iterdir()) if work.exists() else []

    def requested(self, prefix):
        return [path for path in self.server.requests if path.startswith(prefix)]


class DownloadTest(UpdateTest):
    def test_stable_release(self):
        events, result = self.run_events("patches", "update", "--yes", "--task=patches.update", "--source=home")
        data = result["data"]
        self.assertEqual((result["exitCode"], data["integrity"]), (0, "ok"))
        self.assertEqual((data["tag"], data["commit"]), (STABLE, COMMIT))
        self.assertEqual((data["displayVersion"], data["cacheCommits"], data["offline"]), ("261111-0655", 1, False))
        self.assertEqual(data, self.run_json("patches", "status")["data"])
        # 요청 한도를 쓰는 API는 릴리스, 태그와 트리만 부른다.
        self.assertEqual((len(self.requested("/api/")), len(self.requested("/raw/"))), (3, 0))

        steps = [event for event in events if event["type"] == "step"]
        self.assertEqual(
            [(step["nameKey"], step["kind"], step["phase"]) for step in steps],
            [(name, "read", phase) for name in (DOWNLOAD, VERIFY) for phase in ("start", "end")],
        )
        values = [event["value"] for event in events if event["type"] == "progress"]
        self.assertEqual((values, values[-1]), (sorted(values), 1.0))

        stored = {path: data for path, data in self.snapshot().items() if "/files/" in path}
        self.assertEqual(stored, {f"{COMMIT}/files/{path}": data for path, data in self.files.items()})
        manifest = json.loads((self.cache / COMMIT / "manifest.json").read_text(encoding="utf-8"))
        self.assertEqual(
            [manifest[name] for name in ("formatVersion", "repository", "commit", "commitTime", "infoVersion")],
            [1, REPOSITORY, COMMIT, TIME, "261111-0655"],
        )
        self.assertEqual(access(self.cache / COMMIT), ordinary_access(self.cache))
        self.assertEqual(self.work_folders(), [])

        record = self.read_record(result["historyId"])
        self.assertEqual((record["task"], record["outcome"]), ("patches.update", "done"))
        self.assertEqual(
            record["inputs"],
            {
                "repository": REPOSITORY,
                "tag": STABLE,
                "commit": COMMIT,
                "source": "Xperia_KR_EFS_REPO \u00b7 261111-1425 \u00b7 ddddddd",
            },
        )

    def test_tags(self):
        for options, commit in (
            ((f"--tag={OLDER}",), OLDER_COMMIT),
            ((f"--tag={LAB}", f"--expect-commit={LAB_COMMIT}"), LAB_COMMIT),
            ((f"--tag={STABLE}",), COMMIT),
        ):
            result = self.update(*options)
            self.assertEqual((result["exitCode"], result["data"]["commit"]), (0, commit))
        # 앞서 받은 커밋은 남긴다.
        self.assertEqual(result["data"]["cacheCommits"], 3)

    def test_unknown_tags(self):
        for tag in ("261220-0000", "plain", "main", COMMIT, "261207-0000-LAB", LAB.lower()):
            self.assert_failed(self.update(f"--tag={tag}"), "notfound", 5)
        self.pages[f"{self.api}releases?per_page=100&page=1"] = []
        self.assert_failed(self.update(), "notfound", 5)
        self.assertEqual(self.requested("/zip/"), [])

    def test_moved_tag(self):
        self.assert_failed(self.update(f"--tag={LAB}", f"--expect-commit={COMMIT}"), "tag-moved")
        self.assertEqual(self.requested("/zip/"), [])
        self.assertFalse(self.cache.exists())

    def test_confirmation(self):
        result = self.run_json("patches", "update")
        self.assertEqual((result["exitCode"], result["reason"]), (3, "confirm-needed"))
        folder = {"path": str(self.cache / COMMIT), "exists": False}
        self.assertEqual(result["data"]["plan"]["outputs"], [folder])
        self.assertEqual(self.run_json("plan", "patches", "update")["data"], result["data"]["plan"])
        self.assertEqual(self.run_json("plan", "patches", "update", "--tag=main")["reason"], "notfound")
        self.assertEqual((self.requested("/zip/"), self.record_ids()), ([], []))

    def test_human_output(self):
        self.assertIn(COMMIT, self.run_text("plan", "patches", "update")[1])
        code, text = self.run_text("patches", "update", "--yes")
        self.assertEqual(code, 0)
        self.assertIn("261111-0655 (안정)", text)
        self.assertIn("EFS 프로필 다운로드", self.stderr)
        self.assertIn("current.json", self.run_text("plan", "patches", "cache", "clear")[1])

    def test_locked(self):
        with locks.hold(AppFolder(self.app), locks.PATCHES, "other"):
            self.assert_failed(self.update(), "locked")
        self.assertEqual(self.server.requests, [])

    def test_files_changed_by_gitattributes_come_from_the_original(self):
        self.publish(COMMIT, {"SKT/sim1/nv/a.xml": b"one\r\ntwo\r\n", "GLOBAL/band_set_01.xml": None})
        self.assertEqual(self.update()["data"]["integrity"], "ok")
        raw = f"/raw/{REPOSITORY}/{COMMIT}/"
        self.assertEqual(sorted(self.requested("/raw/")), [f"{raw}GLOBAL/band_set_01.xml", f"{raw}SKT/sim1/nv/a.xml"])

    def test_a_file_larger_than_the_tree_says_is_not_unpacked(self):
        self.publish(COMMIT, {"SKT/sim1/nv/a.xml": b"0" * 50_000_000})
        self.assertEqual(self.update()["exitCode"], 0)
        self.assertEqual(len(self.requested("/raw/")), 1)

    def test_wrong_files_are_not_used(self):
        self.write_cache()
        before = self.snapshot()
        self.publish(COMMIT, {"SKT/sim1/nv/a.xml": b"zip", "SKT/sim1/nv/item_files/empty": None})
        self.pages[f"/raw/{REPOSITORY}/{COMMIT}/SKT/sim1/nv/a.xml"] = b"raw"
        del self.pages[f"/raw/{REPOSITORY}/{COMMIT}/SKT/sim1/nv/item_files/empty"]
        result = self.update()
        self.assert_failed(result, "integrity")
        self.assertEqual(self.snapshot(), before)
        record = self.read_record(result["historyId"])
        self.assertEqual([step["status"] for step in record["steps"]], ["done", "failed"])
        self.assertEqual(
            [line["text"] for line in record["log"]],
            [
                f"SKT/sim1/nv/a.xml: {git_sha(b'one\ntwo\n')} != {git_sha(b'raw')}",
                f"SKT/sim1/nv/item_files/empty: {git_sha(b'')} != -",
            ],
        )

    def test_unusable_trees(self):
        def entry(path, mode="100644", kind="blob"):
            return {"path": path, "mode": mode, "type": kind, "sha": "1" * 40, "size": 1}

        def replace_tree(tree):
            self.pages[f"{self.api}git/trees/{COMMIT}?recursive=1"] = {"tree": tree, "truncated": False}

        cases = [
            entry("SKT/sim1/link", mode="120000"),
            entry("SKT/sim1/module", mode="160000", kind="commit"),
            entry("SKT/sim1/../x"),
            entry("SKT/sim1/a\\b"),
            entry("SKT/sim1/C:x"),
            entry("SKT/sim1//x"),
            entry("SKT/sim1/Nul.txt"),
            entry("SKT/sim1/end."),
            entry("SKT/sim1/NV/other"),
            entry("SKT/sim1/nv/A.xml"),
            entry("GLOBAL/huge") | {"size": 1 << 40},
        ]
        for extra in cases:
            with self.subTest(extra["path"]):
                replace_tree([*self.tree, extra])
                result = self.update()
                self.assert_failed(result, "integrity")
                self.assertEqual(self.read_record(result["historyId"])["log"][0]["text"], extra["path"])
        replace_tree([item for item in self.tree if item["path"] != patches.GLOBAL_BANDSET])
        self.assert_failed(self.update(), "integrity")
        replace_tree([item for item in self.tree if "/sim" not in item["path"]])
        self.assert_failed(self.update(), "integrity")
        self.assertEqual(self.requested("/zip/"), [])
        # 저장하지 않는 파일은 보지 않는다.
        replace_tree([*self.tree, entry("docs/link", mode="120000"), entry("LGU for V/x")])
        self.assertEqual(self.update()["exitCode"], 0)

    def test_a_missing_sim_folder_leaves_the_others_usable(self):
        del self.files[patches.bandset_path("LGU", 1)]
        self.publish(COMMIT)
        self.assertEqual(self.update()["data"]["integrity"], "ok")
        self.assertEqual(self.run_json("patches", "verify", "--carrier=KT", "--sim=2")["exitCode"], 0)
        self.assertEqual(self.run_json("patches", "verify", "--carrier=LGU", "--sim=1")["reason"], "cache-missing")

    def test_download_errors(self):
        self.write_cache()
        before = self.snapshot()
        good = self.pages[self.archive]
        tree = f"{self.api}git/trees/{COMMIT}?recursive=1"
        cases = (
            (self.archive, Answer(status=404), "http", {"status": 404}),
            (self.archive, Answer(status=503), "http", {"status": 503}),
            (self.archive, b"<html>login</html>", "http", {"cause": "format"}),
            (self.archive, Answer(good[:200], announced=len(good)), "network", {"cause": "connect"}),
            (tree, {"tree": self.tree, "truncated": True}, "http", {"cause": "format"}),
            (tree, {"message": "?"}, "http", {"cause": "format"}),
            (tree, Answer(status=403, x_ratelimit_remaining="0", x_ratelimit_reset="1798092997"), "ratelimit",
             {"resetAt": "2026-12-24T06:16:37Z"}),
        )  # fmt: skip
        for page, answer, reason, args in cases:
            with self.subTest(reason, **args), mock.patch.dict(self.pages, {page: answer}):
                self.assert_failed(self.update(), reason, **args)
        with mock.patch.object(github, "MAX_BODY", 1000), mock.patch.dict(self.pages, {self.archive: b"0" * 2000}):
            with mock.patch.object(patches, "MAX_BODY", 1 << 20), mock.patch.object(github.GitHub, "tree") as fake:
                fake.return_value = self.tree
                self.assert_failed(self.update(), "http", cause="format")
        self.assertEqual(self.snapshot(), before)

    def test_retry_once(self):
        self.pages[self.archive] = deque([Answer(status=502), self.pages[self.archive]])
        self.assertEqual(self.update()["exitCode"], 0)
        self.assertEqual(len(self.requested("/zip/")), 2)

    def test_a_stalled_download_times_out(self):
        released = threading.Event()
        self.addCleanup(released.set)

        def stall(handler):
            handler.send_response(200)
            handler.end_headers()
            handler.wfile.write(b"PK")
            released.wait(10)

        self.pages[self.archive] = stall
        with mock.patch.object(github, "CONNECT_TIMEOUT", 0.2):
            self.assert_failed(self.update(), "network", cause="timeout")
        self.assertEqual(len(self.requested("/zip/")), 2)

    def test_cancel_while_downloading(self):
        self.write_cache()
        before = self.snapshot()
        released = threading.Event()
        self.addCleanup(released.set)
        content = self.pages[self.archive]

        def stall(handler):
            handler.send_response(200)
            handler.end_headers()
            handler.wfile.write(content[:300])
            self.cancel()
            released.wait(10)

        self.pages[self.archive] = stall
        started = time.monotonic()
        result = self.update()
        self.assertLess(time.monotonic() - started, 3)
        self.assertEqual((result["exitCode"], result["reason"], result["cancelRequested"]), (4, None, True))
        self.assertEqual((self.snapshot(), self.work_folders()), (before, []))
        record = self.read_record(result["historyId"])
        self.assertEqual((record["outcome"], record["steps"][0]["status"]), ("cancelled", "skipped"))

    def test_long_paths(self):
        path = f"SKT/sim1/{'a' * 120}/{'b' * 120}"
        self.files[path] = b"long"
        self.publish(COMMIT)
        self.assertEqual(self.update()["data"]["integrity"], "ok")
        self.assertEqual(self.run_json("patches", "verify", "--carrier=SKT", "--sim=1")["exitCode"], 0)
        self.assertEqual(self.work_folders(), [])
        self.assertEqual(self.run_json("patches", "cache", "clear", "--yes")["exitCode"], 0)
        self.assertEqual(list(self.cache.iterdir()), [])


class CacheChangeTest(UpdateTest):
    def test_a_cached_commit_is_not_downloaded_again(self):
        self.update()
        self.update(f"--tag={LAB}")
        self.server.requests.clear()
        events, result = self.run_events("patches", "update", "--yes", f"--tag={STABLE}")
        self.assertEqual((result["exitCode"], result["data"]["tag"], result["data"]["commit"]), (0, STABLE, COMMIT))
        self.assertEqual({event["nameKey"] for event in events}, {VERIFY})
        self.assertEqual((self.requested("/zip/"), self.requested("/raw/")), ([], []))

    def test_a_damaged_commit_is_replaced(self):
        self.update()
        folder = self.cache / COMMIT / "files"
        (folder / "SKT" / "extra").write_bytes(b"")
        (folder / "info.json").unlink()
        self.assertEqual(self.run_json("patches", "status")["data"]["integrity"], "damaged")
        result = self.update()
        self.assertEqual((result["exitCode"], result["data"]["integrity"]), (0, "ok"))
        self.assertFalse((folder / "SKT" / "extra").exists())
        self.assertEqual(self.work_folders(), [])

    def test_a_failed_change_keeps_the_previous_cache(self):
        self.write_cache()
        broken = self.cache / COMMIT
        real = patches.files.write_json

        def write_json(path, value, *args):
            if path.name == "current.json":
                raise OSError(28, "full")
            real(path, value, *args)

        for has_broken in (False, True):
            if has_broken:
                broken.mkdir()
                (broken / "manifest.json").write_text("{", encoding="utf-8")
            before = self.snapshot()
            with self.subTest(has_broken), mock.patch.object(patches.files, "write_json", write_json):
                self.assert_failed(self.update(), "save-failed")
            self.assertEqual((self.snapshot(), broken.exists()), (before, has_broken))

    def test_a_folder_held_by_another_program(self):
        self.update()
        held = self.cache / COMMIT / "files" / "info.json"
        held.write_bytes(b"damaged")
        with exclusive(held), mock.patch.object(patches, "_BUSY_LIMIT", 0.1):
            self.assert_failed(self.update(), "save-failed")
        self.assertEqual(self.run_json("patches", "status")["data"]["integrity"], "damaged")
        holder = exclusive(held)
        holder.__enter__()
        timer = threading.Timer(0.6, holder.__exit__, (None, None, None))
        timer.start()
        self.assertEqual(self.update()["exitCode"], 0)
        timer.join()

    def test_cancel_after_the_change_is_done(self):
        real = patches.PatchCache.use

        def use(cache, *args):
            self.cancel()
            real(cache, *args)

        with mock.patch.object(patches.PatchCache, "use", use):
            result = self.update()
        self.assertEqual((result["exitCode"], result["cancelRequested"]), (0, True))
        self.assertEqual(result["data"]["integrity"], "ok")
        self.assertEqual(self.read_record(result["historyId"])["outcome"], "done")

    def test_cancel_before_the_change(self):
        real = patches.write_manifest

        def write_manifest(*args):
            real(*args)
            self.cancel()

        with mock.patch.object(patches, "write_manifest", write_manifest):
            self.assertEqual(self.update()["exitCode"], 4)
        self.assertEqual((self.cache.exists(), self.work_folders()), (False, []))


class ClearTest(CacheTest):
    def clear(self, *options):
        return self.run_json("patches", "cache", "clear", "--yes", *options)

    def integrity(self):
        return self.run_json("patches", "status")["data"]["integrity"]

    def test_everything_is_removed(self):
        self.write_cache()
        (self.cache / ("b" * 40)).mkdir()
        self.write("current.json.12.tmp", "")
        keep = self.app / "data" / "backup" / "x.img"
        keep.parent.mkdir()
        keep.write_bytes(b"backup")
        events, result = self.run_events("patches", "cache", "clear", "--yes")
        self.assertEqual((events, result["exitCode"], result["historyId"]), ([], 0, None))
        self.assertEqual((list(self.cache.iterdir()), self.integrity(), self.record_ids()), ([], "none", []))
        self.assertTrue(keep.exists())

    def test_nothing_to_remove(self):
        self.assertEqual(self.clear()["exitCode"], 0)

    def test_confirmation(self):
        self.write_cache()
        result = self.run_json("patches", "cache", "clear")
        self.assertEqual((result["exitCode"], result["reason"]), (3, "confirm-needed"))
        found = result["data"]["plan"]
        self.assertEqual([item["path"] for item in found["deletes"]], ["current.json", CACHE_COMMIT])
        self.assertEqual((found["deleteFiles"], found["deleteDirs"]), (1, 1))
        self.assertEqual(self.integrity(), "ok")

    def test_locked(self):
        self.write_cache()
        with locks.hold(AppFolder(self.app), locks.PATCHES, "other"):
            self.assertEqual(self.clear()["reason"], "locked")
        self.assertEqual(self.integrity(), "ok")

    def test_links_are_not_followed(self):
        self.write_cache()
        outside = self.app / "outside"
        outside.mkdir()
        (outside / "keep.txt").write_bytes(b"keep")
        _winapi.CreateJunction(str(outside), str(self.cache / CACHE_COMMIT / "files" / "junction"))
        _winapi.CreateJunction(str(outside), str(self.cache / ("b" * 40)))
        self.assertEqual(self.clear()["exitCode"], 0)
        self.assertEqual((list(self.cache.iterdir()), (outside / "keep.txt").read_bytes()), ([], b"keep"))

    def test_a_file_in_use(self):
        self.write_cache()
        with mock.patch.object(patches, "_BUSY_LIMIT", 0.1):
            with exclusive(self.cache / "current.json"):
                result = self.clear()
            self.assertEqual((result["exitCode"], result["reason"]), (1, "command-failed"))
            # 아무것도 지우지 못했으면 그대로 쓸 수 있다.
            self.assertEqual(self.integrity(), "ok")
            with exclusive(self.cache / CACHE_COMMIT / "files" / "info.json"):
                self.assertEqual(self.clear()["reason"], "command-failed")
        self.assertEqual(self.integrity(), "damaged")
        self.assertEqual(self.clear()["exitCode"], 0)
        self.assertEqual(self.integrity(), "none")

    def test_no_progress_times_out(self):
        self.write_cache()
        released = threading.Event()
        self.addCleanup(released.set)
        with mock.patch.object(patches, "_remove", lambda path: released.wait(10)):
            result = self.clear("--timeout=0.1")
        self.assertEqual((result["exitCode"], result["reason"]), (1, "timeout"))

    def test_a_cancel_does_not_leave_half_a_cache(self):
        self.write_cache()
        real = patches._remove

        def remove(path):
            self.cancel()
            real(path)

        with mock.patch.object(patches, "_remove", remove):
            result = self.clear()
        self.assertEqual((result["exitCode"], result["cancelRequested"], self.integrity()), (0, True, "none"))


if __name__ == "__main__":
    unittest.main()
