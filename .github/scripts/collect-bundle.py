"""
받은 파일에서 앱에 함께 넣는 것만 골라 앱 폴더에 둔다. 자동 빌드(.github/workflows/build.yml)에서 쓴다.

    build/python/3.12.16/python.exe -B -X utf8 .github/scripts/collect-bundle.py <받은 폴더> build/app

넣을 파일의 위치와 SHA-256은 tools/release.py와 src/engine/sonyvolte/drivers.py에 정한 것을 쓴다. 받은 파일과 ZIP 안의 파일을
SHA-256으로 찾으므로, 정한 것과 다른 파일은 앱에 들어가지 않는다. EfsTools는 소스에서 게시하므로 여기에서 다루지 않는다.
"""

from __future__ import annotations

import hashlib
import sys
import zipfile
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "tools"))
import release  # noqa: E402


def main() -> None:
    if len(sys.argv) != 3:
        sys.exit(__doc__)
    downloads, app = Path(sys.argv[1]), Path(sys.argv[2])
    if not (app / "defaults.json").is_file():
        sys.exit(f"앱 폴더가 아닙니다: {app}")
    expected = release.BUNDLED | {
        release.DRIVER + driver.path.replace("\\", "/"): driver.sha256 for driver in release.drivers.DRIVERS
    }
    found = find(downloads, set(expected.values()))
    missing = [name for name, checksum in expected.items() if checksum not in found]
    if missing:
        sys.exit("받은 파일에 SHA-256이 같은 것이 없습니다.\n" + "\n".join(f"- {name}" for name in missing))
    for name, checksum in expected.items():
        target = app / name
        target.parent.mkdir(parents=True, exist_ok=True)
        target.write_bytes(found[checksum])
    print(f"{len(expected)}개 파일을 넣었습니다: {app}")


def find(folder: Path, wanted: set[str]) -> dict[str, bytes]:
    found = {}

    def look(content: bytes) -> None:
        checksum = hashlib.sha256(content).hexdigest()
        if checksum in wanted:
            found[checksum] = content

    for path in folder.iterdir():
        look(path.read_bytes())
        if path.suffix == ".zip":
            with zipfile.ZipFile(path) as package:
                for entry in package.infolist():
                    look(package.read(entry))
    return found


if __name__ == "__main__":
    main()
