# 변경 사항

**한국어** | [English](CHANGELOG.en.md) | [日本語](CHANGELOG.ja.md)

버전별로 달라진 점을 최신 버전부터 적습니다. 버전에 `-dev`가 붙은 것은 정식 버전을 내기 전의 시험용입니다.

## [1.0-dev2](https://github.com/hanabi-flex/sony-volte-patch-tools/releases/tag/1.0-dev2) - 2026-12-31

프로그램의 기능은 1.0-dev1과 같습니다.

### 추가

- 이전 도구(sony-volte v0.1)가 설치한 드라이버와 프로그램을 찾아 제거하는 정리 도구. 프로그램과 별도의 파일(`SonyVoLTE-1.0-dev2-cleanup.zip`)로 배포합니다. 사용 방법은 [사용 안내](docs/guide/usage.md#이전-도구를-사용했다면)에 있습니다.
- 버전별 변경 사항을 적는 이 문서

## [1.0-dev1](https://github.com/hanabi-flex/sony-volte-patch-tools/releases/tag/1.0-dev1) - 2026-12-31

처음 공개한 시험용 버전입니다.

### 추가

- **필수 프로그램 설치**: 패치에 필요한 드라이버와 ADB 설치, 제거
- **VoLTE 패치**: 부트로더 언락, 루팅, EFS 패치, 언루팅, 부트로더 락을 순서대로 진행
- **고급 모드**: 재부팅, 이미지 플래싱, EFS 업로드, sin → img 변환 등 필요한 과정만 실행
- **기타 도구**: 업데이트 후 최적화, APK 설치, Shizuku 활성화, Pixel IMS 설정, 수동 업데이트 준비, 순정 복구 안내
- **작업 기록**: 실행한 작업의 결과 확인과 지원용 로그 내보내기
- 같은 작업을 명령어로 실행하는 CLI와 AI 에이전트용 스킬
- 한국어, 영어, 일본어 화면과 사용 안내

### 알려진 제한

- 부트로더 언락과 락은 어느 기종에서도 실제로 확인하지 않았습니다.
- Xperia 1 II, 5 II, PRO는 EFS 파일이 맞는 모뎀에 업로드되는지 확인될 때까지 EFS 패치를 권장하지 않습니다.
