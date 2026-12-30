import hashlib
import io
import json
import shutil
import unittest
import urllib.error
from email.message import Message
from unittest import mock

from support import CACHE_COMMIT, CACHE_INFO, CacheTest, EngineTest

from sonyvolte import github, patches

STABLE_COMMIT, LAB_COMMIT, OLD_COMMIT = CACHE_COMMIT, "b" * 40, "c" * 40
API = "https://api.github.com/repos/hellojo011/Xperia_KR_EFS_REPO/"
RAW = "https://raw.githubusercontent.com/hellojo011/Xperia_KR_EFS_REPO/"
RELEASES = API + "releases?per_page=100&page=1"


def release(tag, published, draft=False):
    return {"tag_name": tag, "published_at": published, "draft": draft, "prerelease": True}


def commit(sha, date):
    return {"sha": sha, "commit": {"committer": {"date": date}}}


def http_error(status, **headers):
    message = Message()
    for name, value in headers.items():
        message[name.replace("_", "-")] = value
    return urllib.error.HTTPError("https://api.github.com", status, "", message, io.BytesIO())


class ListTest(EngineTest):
    def setUp(self):
        super().setUp()
        self.requests = []
        # 값이 함수이면 부를 때마다 실행한다.
        self.pages = {
            RELEASES: [
                release("261206-0159-LAB", "2026-12-06T00:00:00Z"),
                release("261010-0000", "2026-10-10T00:00:00Z"),
                release("261111-1425", "2026-11-11T05:25:00Z"),
                # 이름은 뒤지만 먼저 게시했다.
                release("261130-0000", "2026-11-01T00:00:00Z"),
                release("261220-0000", None, draft=True),
            ],
            API + "commits/tags/261111-1425?per_page=1": commit(STABLE_COMMIT, "2026-11-11T04:48:27Z"),
            RAW + f"{STABLE_COMMIT}/info.json": CACHE_INFO,
            API + "tags?per_page=100&page=1": [
                {"name": "261203-2129-LAB", "commit": {"sha": OLD_COMMIT}},
                {"name": "261206-0159-LAB", "commit": {"sha": LAB_COMMIT}},
                {"name": "261207-0000-lab", "commit": {"sha": LAB_COMMIT}},
                {"name": "261111-1425", "commit": {"sha": STABLE_COMMIT}},
            ],
            API + "commits?per_page=100": [commit(LAB_COMMIT, "2026-12-05T17:14:02Z")],
            API + f"git/commits/{OLD_COMMIT}": {"committer": {"date": "2026-12-03T21:29:00+09:00"}},
        }

        def send(request, timeout, context):
            self.requests.append(request)
            answer = self.pages.get(request.full_url, http_error(404))
            if callable(answer):
                answer = answer()
            if isinstance(answer, Exception):
                raise answer
            return io.BytesIO((answer if isinstance(answer, str) else json.dumps(answer)).encode())

        for patch in (
            mock.patch.object(github, "_send", send),
            mock.patch.object(github, "RETRY_DELAY", 0.01),
        ):
            patch.start()
            self.addCleanup(patch.stop)

    def list(self, *options):
        return self.run_json("patches", "list", *options)

    def test_stable_is_the_latest_published_release(self):
        self.assertEqual(
            self.list()["data"]["tags"],
            [
                {
                    "tag": "261111-1425",
                    "displayVersion": "261111-0655",
                    "commit": STABLE_COMMIT,
                    "commitTime": "2026-11-11T04:48:27Z",
                }
            ],
        )

    def test_version_falls_back_to_commit_time(self):
        url = RAW + f"{STABLE_COMMIT}/info.json"
        for info in (http_error(404), "{}", '{\n\tversion: "next"\n}'):
            self.pages[url] = info
            self.assertEqual(self.list()["data"]["tags"][0]["displayVersion"], "261111-1348")
        # 잠깐의 오류로 표시 버전이 달라지지 않게 전체를 실패로 끝낸다.
        self.pages[url] = http_error(500)
        self.assertEqual(self.list()["reason"], "http")

    def test_lab_tags_are_sorted_by_commit_time(self):
        tags = self.list("--channel", "lab")["data"]["tags"]
        self.assertEqual(
            [(tag["tag"], tag["displayVersion"], tag["commitTime"]) for tag in tags],
            [
                ("261206-0159-LAB", "261206-0159-LAB", "2026-12-05T17:14:02Z"),
                ("261203-2129-LAB", "261203-2129-LAB", "2026-12-03T12:29:00Z"),
            ],
        )

    def test_every_page_is_read(self):
        self.pages[RELEASES] = [release(f"{index:06}-0000-LAB", "2026-12-06T00:00:00Z") for index in range(100)]
        self.pages[RELEASES.replace("&page=1", "&page=2")] = [release("261111-1425", "2026-11-11T05:25:00Z")]
        self.assertEqual([tag["tag"] for tag in self.list()["data"]["tags"]], ["261111-1425"])

    def test_human_output_uses_the_language_date(self):
        for locale, date in (("ko-KR", "2026.11.11"), ("ja-JP", "2026/11/11")):
            self.assertIn(date, self.run_text("patches", "list", "--lang", locale)[1])

    def test_empty_channel(self):
        self.pages[RELEASES] = [release("261206-0159-LAB", "2026-12-06T00:00:00Z")]
        self.pages[API + "tags?per_page=100&page=1"] = []
        for channel in ("stable", "lab"):
            result = self.list("--channel", channel)
            self.assertEqual((result["exitCode"], result["data"]["tags"]), (0, []))

    def test_errors(self):
        for answer, reason, args in (
            (urllib.error.URLError(OSError("down")), "network", {"cause": "connect"}),
            (TimeoutError(), "network", {"cause": "timeout"}),
            (http_error(503), "http", {"status": 503}),
            (http_error(404), "http", {"status": 404}),
            (http_error(403), "http", {"status": 403}),
            (
                http_error(403, x_ratelimit_remaining="0", x_ratelimit_reset="1798092997"),
                "ratelimit",
                {"resetAt": "2026-12-24T06:16:37Z"},
            ),
            (http_error(429, retry_after="60"), "ratelimit", {}),
            ("<html>login</html>", "http", {"cause": "format"}),
            ({"message": "?"}, "http", {"cause": "format"}),
        ):
            self.pages[RELEASES] = answer
            result = self.list()
            self.assertEqual((result["exitCode"], result["reason"], result["args"]), (1, reason, args))

    def test_retry_once(self):
        good = self.pages[RELEASES]
        for errors, expected in (
            ([http_error(502)], 0),
            ([TimeoutError()], 0),
            ([http_error(502), http_error(502)], 1),
            ([http_error(404)], 1),
        ):
            self.pages[RELEASES] = lambda errors=errors: errors.pop(0) if errors else good
            self.assertEqual(self.list()["exitCode"], expected)

    def test_time_limit_is_a_network_failure(self):
        self.pages[RELEASES] = TimeoutError()
        with mock.patch.object(github, "RETRY_DELAY", 5):
            result = self.list("--timeout", "0.1")
        self.assertEqual((result["reason"], result["args"]), ("network", {"cause": "timeout"}))

    def test_repository_setting(self):
        self.run_json("config", "set", "patches.repository", "someone/fork")
        self.assertEqual(self.list()["args"], {"status": 404})
        self.assertIn("/repos/someone/fork/", self.requests[-1].full_url)

    def test_requests_carry_no_personal_data(self):
        self.list()
        for request in self.requests:
            self.assertEqual(dict(request.header_items()).keys(), {"User-agent", "Accept"})
            self.assertEqual(request.get_header("User-agent"), "sonyvolte")


class StatusTest(CacheTest):
    def status(self):
        result = self.run_json("patches", "status")
        self.assertEqual(result["exitCode"], 0)
        return result["data"]

    def assert_damaged(self, version="261111-0655"):
        data = self.status()
        self.assertEqual((data["integrity"], data["displayVersion"], data["bandsetSame"]), ("damaged", version, []))

    def test_no_cache(self):
        data = self.status()
        self.assertEqual(
            (data["integrity"], data["tag"], data["cacheCommits"], data["cacheBytes"]), ("none", None, 0, 0)
        )

    def test_valid_cache(self):
        self.write_cache()
        data = self.status()
        self.assertEqual(
            (data["integrity"], data["tag"], data["displayVersion"], data["commit"], data["offline"]),
            ("ok", "261111-1425", "261111-0655", STABLE_COMMIT, False),
        )
        self.assertEqual(
            [(item["carrier"], item["sim"]) for item in data["bandsetSame"] if not item["same"]], [("KT", 2)]
        )
        self.assertEqual(len(data["bandsetSame"]), 6)
        self.assertEqual(data["cacheBytes"], sum(p.stat().st_size for p in self.cache.rglob("*") if p.is_file()))

    def test_display_version(self):
        self.write_cache(version=None)
        self.assertEqual(self.status()["displayVersion"], "261111-1348")
        self.write_cache(tag="261206-0159-LAB")
        self.assertEqual(self.status()["displayVersion"], "261206-0159-LAB")

    def test_changed_missing_and_extra_files(self):
        files = self.cache / STABLE_COMMIT / "files"
        self.write_cache()
        (files / "GLOBAL" / "band_set_01.xml").write_bytes(b"GLOBAL")
        self.assert_damaged()
        (files / "GLOBAL" / "band_set_01.xml").unlink()
        self.assert_damaged()
        self.write_cache()
        self.assertEqual(self.status()["integrity"], "ok")
        (files / "SKT" / "extra.xml").write_bytes(b"")
        self.assert_damaged()

    def test_broken_records(self):
        self.write_cache()
        self.write(f"{STABLE_COMMIT}/manifest.json", "{")
        self.assert_damaged(version=None)
        for path in ("../../settings.json", "C:/x", "/x", "a\\b", ""):
            entry = {"path": path, "size": 0, "sha256": "0" * 64}
            self.write(f"{STABLE_COMMIT}/manifest.json", self.manifest | {"files": [entry]})
            self.assert_damaged(version=None)
        self.write("current.json", "{")
        self.assert_damaged(version=None)
        (self.cache / "current.json").unlink()
        self.assert_damaged(version=None)
        self.assertEqual(self.status()["cacheCommits"], 1)

    def test_missing_commit_folder(self):
        self.write_cache()
        shutil.rmtree(self.cache / STABLE_COMMIT)
        self.assert_damaged(version=None)

    def verify(self, carrier="SKT", sim="1", *options):
        result = self.run_json("patches", "verify", "--carrier", carrier, "--sim", sim, *options)
        self.assertEqual(result["exitCode"], 0 if result["data"]["state"] == "ok" else 1)
        return result["reason"], result["data"]["state"], result["data"]["files"]

    def test_verify_checks_the_sim_folder_and_the_global_bandset(self):
        self.write_cache()
        files = self.cache / STABLE_COMMIT / "files"
        self.assertEqual(self.verify(), (None, "ok", []))
        self.assertEqual(self.verify("SKT", "1", "--commit", STABLE_COMMIT.upper()), (None, "ok", []))
        (files / "KT" / "sim1" / "policyman" / "band_set_01.xml").unlink()
        (files / "KT" / "sim1" / "extra").write_bytes(b"")
        self.assertEqual(self.verify(), (None, "ok", []))
        self.assertEqual(
            self.verify("KT"), ("integrity", "mismatch", ["KT/sim1/extra", "KT/sim1/policyman/band_set_01.xml"])
        )
        (files / "GLOBAL" / "band_set_01.xml").write_bytes(b"GLOBAL")
        self.assertEqual(self.verify(), ("integrity", "mismatch", ["GLOBAL/band_set_01.xml"]))

    def test_verify_without_the_commit_or_the_sim_folder(self):
        missing = ("cache-missing", "missing", [])
        self.assertEqual(self.verify(), missing)
        del self.files[patches.bandset_path("LGU", 1)]
        self.write_cache()
        self.assertEqual(self.verify("LGU"), missing)
        self.assertEqual(self.verify("SKT", "1", "--commit", LAB_COMMIT), missing)
        self.write(f"{STABLE_COMMIT}/manifest.json", "{")
        self.assertEqual(self.verify(), missing)

    def test_verify_tells_an_unreadable_file_from_a_damaged_one(self):
        self.write_cache()
        real = open

        def locked(name):
            def fake(path, *args, **kwargs):
                if str(path).endswith(name):
                    raise PermissionError(13, "locked")
                return real(path, *args, **kwargs)

            return fake

        with mock.patch.object(patches, "open", locked("band_set_01.xml"), create=True):
            result = self.run_json("patches", "verify", "--carrier", "SKT", "--sim", "1")
        self.assertEqual((result["exitCode"], result["reason"]), (1, "command-failed"))
        real_json = patches.files.read_json

        def locked_manifest(path):
            if path.name == "manifest.json":
                raise PermissionError(13, "locked")
            return real_json(path)

        with mock.patch.object(patches.files, "read_json", locked_manifest):
            result = self.run_json("patches", "verify", "--carrier", "SKT", "--sim", "1")
        self.assertEqual((result["exitCode"], result["reason"]), (1, "command-failed"))

    def test_verify_arguments_and_events(self):
        self.write_cache()
        for name, *options in (
            ("--sim", "--carrier", "SKT"),
            ("--carrier", "--sim", "1"),
            ("--carrier", "--sim", "1", "--carrier", "skt"),
            ("--sim", "--sim", "3", "--carrier", "SKT"),
            ("--commit", "--sim", "1", "--carrier", "SKT", "--commit", "abc"),
        ):
            result = self.run_json("patches", "verify", *options)
            self.assertEqual((result["exitCode"], result["args"]), (5, {"name": name}), options)
        events, _ = self.run_events("patches", "verify", "--carrier", "SKT", "--sim", "1")
        self.assertEqual([event["nameKey"] for event in events], ["common.step.profile.verify"] * 2)
        self.assertIn("완료 (SHA-256 일치)", self.run_text("patches", "verify", "--carrier", "SKT", "--sim", "1")[1])

    def test_human_output(self):
        self.write_cache()
        code, text = self.run_text("patches", "status")
        self.assertEqual(code, 0)
        self.assertIn("261111-0655 (안정)", text)
        (self.cache / STABLE_COMMIT / "files" / "info.json").unlink()
        self.assertIn("261111-0655 (안정) · 손상됨", self.run_text("patches", "status")[1])


if __name__ == "__main__":
    unittest.main()
