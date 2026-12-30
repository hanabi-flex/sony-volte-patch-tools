"""스킬(src/skills/sony-volte/SKILL.md)이 지금의 CLI와 맞는지. 명령을 실행하지 않고 인수만 해석한다."""

import re
import shlex
import unittest

from support import REPOSITORY

import sonyvolte
from sonyvolte.cli import COMMANDS
from sonyvolte.commandline import Parsed, parse

SKILL = (REPOSITORY / "src" / "skills" / "sony-volte" / "SKILL.md").read_text(encoding="utf-8")
VALUES = {
    "HISTORY_ID": "20261226T000000Z-0a1b2c",
    "PLAN_HASH": "0" * 64,
    "SHA256": "0" * 64,
    "COMMIT": "0" * 40,
    "SERIAL": "SERIAL01",
}


class SkillTest(unittest.TestCase):
    def test_version(self):
        self.assertEqual(re.search(r'^  version: "(.+)"$', SKILL, re.MULTILINE)[1], sonyvolte.__version__)

    def test_description_fits(self):
        """스킬을 읽는 프로그램이 받는 길이."""
        self.assertLessEqual(len(re.search(r"^description: (.+)$", SKILL, re.MULTILINE)[1]), 1024)

    def test_commands(self):
        lines = re.findall(r"^\s*(sonyvolte .+)$", SKILL, re.MULTILINE) + re.findall(r"`(sonyvolte [a-z][^`]+)`", SKILL)
        self.assertGreater(len(lines), 30)
        syntaxes = {name: command.syntax for name, command in COMMANDS.items()}
        for line in lines:
            with self.subTest(line):
                for name, value in VALUES.items():
                    line = line.replace(name, value)
                parsed = Parsed()
                parse(shlex.split(line.replace("\\", "/"))[1:], syntaxes, parsed)
                if "--yes" in parsed.options:
                    # 승인하기 전에 볼 계획이 있다.
                    self.assertIn(f"plan {parsed.command}", COMMANDS)

    def test_command_names(self):
        """본문에서 sonyvolte 없이 이름만 적은 명령도 있는 것이어야 한다."""
        groups = {name.split()[0] for name in COMMANDS if " " in name}
        names = [name for name in re.findall(r"`([a-z]+ [a-z][a-z-]*)[^`]*`", SKILL) if name.split()[0] in groups]
        self.assertGreater(len(names), 20)
        for name in names:
            with self.subTest(name):
                self.assertIn(name, COMMANDS)

    def test_never_unlocks_or_locks(self):
        """언락 코드를 대화로 받지 않게 하고, 데이터를 지우는 두 작업은 프로그램에서 하게 한다."""
        self.assertNotRegex(SKILL, r"(run|bootloader) (un)?lock|--code-stdin")


if __name__ == "__main__":
    unittest.main()
