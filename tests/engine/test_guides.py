"""README와 사용 안내(docs/guide)의 명령, 링크와 그림이 맞는지. 명령을 실행하지 않고 인수만 해석한다."""

import json
import re
import shlex
import shutil
import tempfile
import unittest
from pathlib import Path
from urllib.parse import unquote

from support import REPOSITORY

from sonyvolte.cli import COMMANDS
from sonyvolte.commandline import Parsed, parse
from sonyvolte.language import LanguageCatalog

NAMES = ["README", "docs/guide/usage", "docs/guide/cli", "docs/guide/skill", "docs/guide/translate"]
SUFFIXES = {"ko": ".md", "en": ".en.md", "ja": ".ja.md"}
# 읽는 사람이 바꿔 넣는 말. 언어의 순서는 SUFFIXES와 같다.
PLACEHOLDERS = [
    (("기록ID", "HISTORY_ID", "履歴ID"), "20261226T000000Z-0a1b2c"),
    (("커밋", "COMMIT", "コミット"), "0" * 40),
]
PROJECT = "https://github.com/hanabi-flex/sony-volte-patch-tools/"
SITE = f"{PROJECT}blob/main/"


def read(name: str) -> str:
    return (REPOSITORY / name).read_text(encoding="utf-8")


def commands(text: str) -> list[str]:
    lines = re.findall(r"^\s*(sonyvolte .+)$", text, re.MULTILINE) + re.findall(r"`(sonyvolte [a-z-][^`]+)`", text)
    for words, value in PLACEHOLDERS:
        for word in words:
            lines = [line.replace(word, value) for line in lines]
    return lines


def anchors(text: str) -> set[str]:
    """GitHub가 제목에 붙이는 이름."""
    text = re.sub(r"^\s*```.*?^\s*```", "", text, flags=re.MULTILINE | re.DOTALL)
    titles = re.findall(r"^#+ (.+)$", text, re.MULTILINE)
    return {re.sub(r"[^\w\- ]", "", title.strip().lower()).replace(" ", "-") for title in titles}


class GuidesTest(unittest.TestCase):
    def documents(self):
        for name in NAMES:
            for language, suffix in SUFFIXES.items():
                with self.subTest(name + suffix):
                    yield name, language, name + suffix, read(name + suffix)

    def test_commands(self):
        syntaxes = {name: command.syntax for name, command in COMMANDS.items()}
        for name, _, _, text in self.documents():
            lines = commands(text)
            if name.endswith("cli"):
                self.assertGreater(len(lines), 25)
            for line in lines:
                with self.subTest(line):
                    if line == "sonyvolte --help":
                        continue
                    parsed = Parsed()
                    parse(shlex.split(line.replace("\\", "/"))[1:], syntaxes, parsed)

    def test_same_commands_in_every_language(self):
        for name, _, _, text in self.documents():
            self.assertEqual(commands(text), commands(read(name + SUFFIXES["ko"])))

    def test_links(self):
        for _, language, path, text in self.documents():
            folder = (REPOSITORY / path).parent
            for link in re.findall(r"\]\(([^)]+)\)", text):
                if link.startswith("https://"):
                    continue
                with self.subTest(link):
                    file, _, anchor = unquote(link).partition("#")
                    target = (folder / file).resolve() if file else REPOSITORY / path
                    self.assertTrue(target.is_file())
                    if anchor:
                        self.assertIn(anchor, anchors(target.read_text(encoding="utf-8")))
                    if target.suffix == ".png":
                        self.assertEqual(target.parent.name, language)

    def test_links_stay_in_the_language(self):
        """맨 위의 언어 줄을 빼면 같은 언어의 문서로만 간다."""
        for _, language, _, text in self.documents():
            body = text.split("\n", 3)[3]
            for link in re.findall(r"\]\(([^)#]+\.md)", body):
                if link.startswith("https://") or "%20" in link:
                    continue
                other = re.search(r"\.(en|ja)\.md$", link)
                self.assertEqual(other[1] if other else "ko", language, link)

    def test_translation_templates(self):
        """템플릿은 이 버전의 릴리스에 올린 파일을 받는다."""
        version = re.search(r"<Version>(.+)</Version>", read("src/app/Directory.Build.props"))[1]
        expected = [f"{PROJECT}releases/download/{version}/{name}.json" for name in ("ko-KR", "en-US", "ja-JP")]
        for suffix in SUFFIXES.values():
            with self.subTest(suffix):
                text = read(f"docs/guide/translate{suffix}")
                links = re.findall(r"\]\((https://[^)]+/releases/download/[^)]+)\)", text)
                self.assertEqual(links, expected)

    def test_translation_example(self):
        """번역 파일의 예를 엔진이 읽고, 예에 나온 문구가 프로그램에 있다."""
        english = json.loads(read("src/lang/en-US.json"))["strings"]
        for suffix in SUFFIXES.values():
            with self.subTest(suffix):
                (example,) = re.findall(r"```json\n(.*?)```", read(f"docs/guide/translate{suffix}"), re.DOTALL)
                folder = Path(tempfile.mkdtemp(prefix="sonyvolte-guide-"))
                self.addCleanup(shutil.rmtree, folder)
                (folder / "fr-FR.json").write_text(example, encoding="utf-8")
                strings = LanguageCatalog(folder).strings("fr-FR")
                self.assertTrue(strings)
                self.assertLessEqual(strings.keys(), english.keys())

    def test_button_names(self):
        """새로 안내한 버튼과 항목은 그 언어의 화면에 나오는 이름으로 적는다."""
        locales = {"ko": "ko-KR", "en": "en-US", "ja": "ja-JP"}
        keys = [
            *("root.fetch.button", "root.fetch.select.ok", "root.fetch.unverified.title", "common.button.browse"),
            *("common.device.slot.label", "adv.list.reboot"),
        ]
        for language, suffix in SUFFIXES.items():
            text = read(f"docs/guide/usage{suffix}")
            strings = json.loads(read(f"src/lang/{locales[language]}.json"))["strings"]
            for key in keys:
                with self.subTest(suffix, key=key):
                    self.assertIn(f"**{strings[key]}**", text)

    def test_urls_of_the_app(self):
        settings = json.loads(read("src/defaults.json"))
        settings = settings.get("settings", settings)
        for key, name in [("urls.guide", "usage"), ("urls.cliGuide", "cli"), ("urls.skillGuide", "skill")]:
            self.assertEqual(settings[key], f"{SITE}docs/guide/{name}.md")


if __name__ == "__main__":
    unittest.main()
