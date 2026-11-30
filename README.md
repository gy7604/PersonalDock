# PersonalDock

Windows용 데스크톱 Dock입니다. 유리 선반 위에 고정 앱과 실행 중인 앱을 표시하고, 마우스를 올리면 아이콘이 1.8배로 커집니다.

![PersonalDock v1.0.4 실제 화면. 유리 선반에 앱 아이콘이 반사되고 오른쪽에 톱니바퀴와 두 줄 시계가 보입니다.](docs/images/personal-dock-preview.png)

## 실행

Windows 64비트 PC에서 [Dock.exe 다운로드](https://github.com/gy7604/PersonalDock/releases/latest/download/Dock.exe)를 선택한 뒤 파일을 실행하세요. 누구나 다운로드해 사용할 수 있습니다.

처음 실행하면 기본 Windows 작업표시줄을 숨깁니다. 다시 표시하려면 Dock의 빠른 설정 아이콘을 우클릭하고 **화면 아래에서 Windows 작업표시줄 표시 차단**을 해제하세요. 같은 메뉴에서 **Dock 종료**를 선택할 수 있습니다.

## 아이콘 관리

- 앱 실행 파일이나 바로 가기를 Dock으로 끌어와 추가합니다.
- Dock 안에서 아이콘을 끌어 순서를 바꿉니다.
- 바탕화면으로 끌어내면 Dock에서 해당 아이콘을 제거합니다.

## 소스에서 빌드

64비트 Windows에서 .NET Framework의 C# 컴파일러와 WPF가 필요합니다. Dock을 종료한 뒤 프로젝트 폴더에서 PowerShell로 `./build.ps1`을 실행하면 같은 폴더에 `Dock.exe`가 생성됩니다.

버전별 변경 내역, 자동 시작 설정, 미리보기 갱신 방법은 [개발·운영 인수인계 문서](HANDOFF.md)에 정리했습니다.
