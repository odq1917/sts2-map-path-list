# Map Path List (Slay the Spire 2 mod)

지도 화면에서 **현재 위치부터 보스까지 갈 수 있는 모든 경로**를 나열해 주는 슬레이 더 스파이어 2 모드입니다.
추천 경로를 골라 주는 모드가 아니라, 경우의 수를 한눈에 보고 직접 고르기 위한 도구입니다.

Lists **every possible route from your current map position to the boss** in Slay the Spire 2, so you can compare them and pick one yourself.

## 기능 / Features

- 지도 화면 왼쪽 아래 **`경로 목록`** 버튼 → 모든 경로를 인게임 맵 아이콘 + 점선으로 표시
- 경로마다 엘리트 / 휴식 / 상인 / 미지 / 적 / 보물 개수 표시
- **다중 정렬**: 열 아이콘을 누른 순서대로 우선순위 (예: 엘리트 많은순 → 상인 많은순), `정렬 초기화` 버튼
- 묶기 모드: 순서가 같은 경로끼리 / 개수가 같은 경로끼리
- 행 클릭 → 지도에 해당 경로가 **하늘색으로 계속 표시** (창을 닫거나 전투 후에도 유지, 다른 길로 가도 유지)
- `반투명하게` 버튼으로 뒤의 지도를 보면서 비교
- ESC로 닫기, 창 위 마우스 휠은 지도를 움직이지 않음
- 게임플레이에 영향 없음 (`affects_gameplay: false`) — 정보 표시만 합니다

## 설치 / Install

1. [Releases](../../releases)에서 `MapPathList.zip` 다운로드
2. 게임 폴더의 `mods` 폴더에 압축 해제 → 아래처럼 되면 됩니다
   ```
   Slay the Spire 2/
     mods/
       MapPathList/
         MapPathList.dll
         MapPathList.json
   ```
   (Steam → 게임 우클릭 → 관리 → 로컬 파일 보기)
3. 게임 실행 후 모드 활성화

테스트한 게임 버전: v0.115.0

## 직접 빌드 / Build from source

.NET 9 SDK 필요. 게임 DLL(`sts2.dll`, `GodotSharp.dll`, `0Harmony.dll`)을 게임 폴더에서 참조하므로 게임이 설치되어 있어야 합니다.

```
dotnet build -c Release
```

빌드 후 자동으로 게임의 `mods/MapPathList`에 복사됩니다. 게임이 다른 경로에 있으면:

```
dotnet build -c Release -p:GameDir="D:\SteamLibrary\steamapps\common\Slay the Spire 2"
```

## License

MIT
