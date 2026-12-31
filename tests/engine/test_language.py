"""앱의 LanguageTests.cs와 같은 사례로 엔진의 언어 처리가 앱과 같은지 본다."""

import json
import shutil
import tempfile
import unittest
from datetime import datetime
from pathlib import Path

import support  # noqa: F401 - 엔진 폴더를 모듈 경로에 넣는다.

from sonyvolte.language import LanguageCatalog, Strings


class LanguageTest(unittest.TestCase):
    def setUp(self):
        self.folder = Path(tempfile.mkdtemp(prefix="sonyvolte-lang-"))
        self.addCleanup(shutil.rmtree, self.folder)

    def add(self, locale, name, **strings):
        self.write(f"{locale}.json", {"formatVersion": 1, "locale": locale, "displayName": name, "strings": strings})

    def write(self, name, content):
        text = content if isinstance(content, str) else json.dumps(content)
        (self.folder / name).write_text(text, encoding="utf-8")

    def add_built_in(self):
        for locale, name in (("ja-JP", "日本語"), ("en-US", "English"), ("ko-KR", "한국어")):
            self.add(locale, name)

    def resolve(self, system):
        return LanguageCatalog(self.folder).resolve_system([system])

    def test_system_language_uses_closest_match_then_english(self):
        self.add_built_in()
        self.add("fr-FR", "Français")
        self.add("zh-Hans", "简体中文")
        self.add("zh-Hant", "繁體中文")
        for system, expected in (
            ("ko-KR", "ko-KR"),
            ("ko", "ko-KR"),
            ("en-GB", "en-US"),
            ("ja", "ja-JP"),
            ("fr-CA", "fr-FR"),
            ("zh-TW", "zh-Hant"),
            ("de-DE", "en-US"),
        ):
            self.assertEqual(self.resolve(system), expected, system)
        self.assertEqual(LanguageCatalog(self.folder).resolve_system([]), "en-US")

    def test_script_comes_before_file_order(self):
        self.add_built_in()
        self.add("zh-CN", "简体中文")
        self.add("zh-TW", "繁體中文")
        self.assertEqual(self.resolve("zh-HK"), "zh-TW")

    def test_same_language_prefers_built_in_then_name(self):
        self.add_built_in()
        self.add("en-AU", "Australian English")
        self.assertEqual(self.resolve("en-GB"), "en-US")
        self.add("fr-CA", "Z")
        self.add("fr-FR", "A")
        self.assertEqual(self.resolve("fr-BE"), "fr-FR")

    def test_invalid_file_is_left_out(self):
        self.add_built_in()
        valid = {"formatVersion": 1, "locale": "fr-FR", "displayName": "Français", "strings": {}}
        for name, content in (
            ("fr-FR.json", "{ not json"),
            ("fr-FR.json", valid | {"formatVersion": 2}),
            ("fr-FR.json", valid | {"formatVersion": "1"}),
            ("fr-FR.json", valid | {"locale": "fr-CA"}),
            ("fr-FR.json", valid | {"displayName": " "}),
            ("fr-FR.json", valid | {"strings": []}),
            ("my_words.json", valid | {"locale": "my_words"}),
            ("fr-FR.json", "[]"),
        ):
            self.write(name, content)
            catalog = LanguageCatalog(self.folder)
            self.assertEqual([catalog.find(locale) for locale in ("fr-FR", "fr-CA", "my_words")], [None] * 3, content)
        self.write("fr-FR.json", valid)
        self.assertEqual(LanguageCatalog(self.folder).find("FR-fr"), "fr-FR")

    def test_missing_key_and_wrong_placeholder_show_english(self):
        self.add("en-US", "English", a="A", b="Version {version}", c="{current} of {total}")
        self.add("ko-KR", "한국어", b="버전 {0}", c="{total} 중 {current}")
        strings = Strings(LanguageCatalog(self.folder), "ko-KR", ["ko-KR"])
        self.assertEqual(strings("a"), "A")
        self.assertEqual(strings("b"), "Version {version}")
        self.assertEqual(strings("b", version="1.2"), "Version 1.2")
        self.assertEqual(strings("c", current="3", total="9"), "9 중 3")
        self.assertEqual(strings("not.there"), "not.there")

    def test_blank_text_shows_english(self):
        self.add("en-US", "English", a="A", b="B", c="Version {version}")
        self.add("ko-KR", "한국어", a="", b=" \n\u00a0", c="", d="")
        strings = Strings(LanguageCatalog(self.folder), "ko-KR", ["ko-KR"])
        self.assertEqual(strings("a"), "A")
        self.assertEqual(strings("b"), "B")
        self.assertEqual(strings("c", version="1.2"), "Version 1.2")
        self.assertEqual(strings("d"), "d")

    def test_placeholder_value_is_not_expanded_again(self):
        self.add("en-US", "English", a="{name}: {path}")
        strings = Strings(LanguageCatalog(self.folder), "en-US", [])
        self.assertEqual(strings("a", name="{path}", path="C:\\x"), "{path}: C:\\x")

    def test_removed_language_falls_back_to_system(self):
        self.add_built_in()
        self.assertEqual(Strings(LanguageCatalog(self.folder), "fr-FR", ["ko-KR"]).locale, "ko-KR")

    def test_date_follows_the_language(self):
        self.add_built_in()
        moment = datetime(2026, 12, 4, 9, 5).astimezone()
        for locale, expected in (
            ("ko-KR", "2026.12.04 09:05"),
            ("en-US", "12/4/2026 09:05"),
            ("ja-JP", "2026/12/04 09:05"),
        ):
            strings = Strings(LanguageCatalog(self.folder), locale, [])
            self.assertEqual(strings.date_time(moment.isoformat()), expected)
        self.assertEqual(strings.date_time("?"), "?")


if __name__ == "__main__":
    unittest.main()
