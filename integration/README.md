# SmithStudio Asset Hub

`SmithStudio.exe`에서 Unity, Unreal 또는 Yuna를 선택해 작업 창을 엽니다.

각 작업 창에서 Spine 입력 리더를 선택할 수 있습니다. 기본값은 자동 감지입니다. Unity는 `Options → Preview and asset display → Spine input version`, Unreal은 `Settings → Spine input version`, Yuna는 창 상단 `Spine 입력`에서 변경합니다. 선택은 작업 창별로 저장하며 원본 파일과 내보내기 버전에는 영향을 주지 않습니다. Unity/Unreal의 JSON·SKEL 프리뷰는 3.8과 4.3 리더를 지원합니다. 수동 선택은 지정한 리더를 사용하고, 화면에는 원본 감지 버전과 사용한 리더를 함께 표시합니다. Yuna SCSP는 현재 자동 감지/3.8을 제공하며 구형 2.1 SCSP는 별도 디코더가 필요합니다.

Unreal 패키지 안의 원본 Spine JSON·SKEL은 같은 폴더의 atlas와 이미지 페이지를 연결해 SmithStudio Spine 프리뷰 창으로 엽니다. 해당 창에서도 입력 리더를 바꿀 수 있습니다. UObject/USkeleton 및 일반 JSON은 기존 FModel 경로를 그대로 사용합니다. 이 프리뷰에는 통합판의 `Unity/AnimeStudio.GUI.exe`가 필요하며 임시 묶음은 프리뷰 창을 닫으면 정리합니다.

- Unity: SmithStudio의 에셋 탐색, 프리뷰, 애니메이션, Spine, 미디어 기능을 사용합니다. 시작 화면에서 게임 프로필을 검색하고 버전·지역을 고르면 Unity 작업 창에 적용합니다. `현재 Unity 프로필 사용`은 작업 창에 저장된 기존 선택을 유지합니다. 프로필 목록은 실제 Unity 게임 목록으로부터 빌드 시 생성하며 키 값은 포함하지 않습니다.
- UnityCN 키 복구: 시작 화면의 `UnityCN 사용자 키` 옆 `키 복구…` 또는 Unity 작업 창의 `Options → Game settings → Manage UnityCN keys… → Recover key…`에서 UnityCN으로 암호화된 번들 파일과 같은 게임의 `global-metadata.dat`를 선택해 16바이트 키를 찾을 수 있습니다. 기본값은 출력 가능한 ASCII 16바이트 조각을 검사하고, `-r`에 해당하는 원시 16바이트 모드도 선택할 수 있습니다. 복구 결과는 키 목록에 추가하거나 시작 화면의 사용자 키 입력란에 채울 수 있으며, 파일은 수정하지 않습니다.
- Unreal: FModel을 사용합니다. 명조는 `Client` 폴더와 `GAME_WutheringWaves` 프로필을 선택합니다. 필요한 AES 키와 매핑 파일은 시작 화면 또는 FModel에서 지정합니다.
- Unity와 Unreal 작업 창은 별도 프로세스입니다. 두 엔진의 메모리와 네이티브 라이브러리는 분리됩니다. Yuna는 Hub의 별도 작업 창에서 관리 코드 기반 로더를 사용합니다.
- Yuna: Chaos Zero Nightmare 설치 폴더 또는 `bin/appdata/cznlive/data.pack`을 선택합니다. `data.pack~N` 분할 파일을 순서대로 읽고, `bundle.unpacked`와 `data.unpacked`의 외부 리소스도 원본 경로로 합칩니다. 파일 검색·형식 필터·정렬·검색 간 복수 선택 유지·선택한 원본 추출을 지원합니다. SCT/SCT2는 단일 클릭 프리뷰와 PNG 저장이 가능합니다. 선택한 파일 변환 버튼은 SCSP를 Spine 3.8 JSON과 대응하는 atlas·PNG로, DB를 JSON으로, SCT/SCT2를 PNG로 저장합니다. atlas의 텍스처 참조도 PNG로 바꿉니다. SCSP를 클릭하면 원본 atlas·SCT를 연결하여 Spine 3.8 애니메이션을 자동 재생합니다. 애니메이션·스킨 선택, 일시정지·정지·반복·배속·재생바 탐색을 지원하며 휠로 확대·축소하고 왼쪽 드래그로 이동합니다. 화면 맞춤은 뷰를 초기화합니다. DB는 JSON 프리뷰를 제공합니다. FMOD 뱅크 재생과 SSRA는 아직 지원하지 않습니다. SCSP 이벤트의 시간·이름·기본값을 Spine JSON에 보존합니다. 텍스처가 없는 카메라·노드 데이터는 본/축과 실시간 좌표로 프리뷰하고 JSON만 저장합니다. 구형 Spine 2.1 SCSP는 현재 지원하지 않으며 버전을 오류에 표시합니다.
- Yuna 작업 창도 시작할 때 에셋을 자동 로드하지 않습니다. `열기`를 눌렀을 때만 읽으며, 캐시에는 파일 이름·오프셋 등 색인만 저장합니다. 게임 패키지와 외부 리소스는 읽기 전용입니다. 기존 출력 파일은 건너뛰고 취소 시 불완전한 출력 파일을 제거합니다.
- 시작 화면은 에셋을 로드하지 않습니다. 작업 창 열기를 누르면 해당 도구만 실행합니다. Unity는 빈 작업 창, Unreal은 명시적으로 선택한 폴더의 패키지 목록을 엽니다.
- 현재 단계는 공통 실행기입니다. 두 엔진이 같은 목록·렌더러를 사용하는 기능은 아직 포함하지 않습니다.
- Unreal 작업 창에서 MP4 또는 CRID USM을 열면 해당 탭 안에서 자동 재생합니다. Play/Pause/Stop, 탐색, 볼륨, 반복 재생을 지원합니다. 재생에는 Windows의 영상 디코더를 사용합니다.
- CRID USM은 @SFV 영상 트랙을 추출해 H.264 MP4로 변환한 뒤 재생합니다. USM 내부에 VP9/IVF나 H.264 원시 스트림이 들어 있어도 Windows 재생기에 맞는 MP4로 변환합니다. USM 내부 오디오 트랙은 현재 미리보기에서 재생하지 않습니다.
- 명조의 `M숫자_숫자_숫자` 및 `M0395` 형식 영상은 같은 영상 ID의 Wwise 이벤트를 찾고, 이벤트가 참조하는 외부 WEM을 연결합니다. 공통 효과음·음악의 언어별 중복과 무음 파일은 제외합니다. 남/여 주인공에 맞는 혼합 대사를 선택하며 설치된 언어 중 시스템 언어(없으면 한국어 우선) 하나를 자동 활성화합니다. Related audio에서 대사 언어를 바꾸거나 보컬을 선택할 수 있습니다. MP4 자체에 소리가 있으면 외부 오디오는 비활성화합니다.
- 영상 아래의 전용 재생바에서 현재/전체 시간을 확인하고 클릭·드래그로 탐색합니다. 방향키는 5초씩 이동합니다.
- 프리뷰의 `Export MP4 with audio…`로 선택된 대사·음악·효과음과 시간 오프셋을 반영한 MP4를 저장합니다. 영상은 재인코딩 없이 유지하고, 소리만 AAC로 믹싱합니다. 프리뷰 청취 볼륨은 저장 파일에 반영하지 않습니다. 기존 오디오가 내장된 MP4는 원본 그대로 저장합니다. 내보내기 중 취소하거나 탭을 닫으면 미완성 출력과 오디오 임시 파일을 정리하며, 기존 출력은 성공했을 때만 교체합니다.
- 외부 오디오는 네이티브 vgmstream으로 작은 버퍼씩 임시 PCM WAV에 디코딩하고, 영상 시간을 기준으로 재생·일시정지·정지·탐색·반복·볼륨을 함께 제어합니다. 탭을 벗어나면 영상/음성 디코더를 닫고, 탭 종료 시 WAV도 정리합니다.
- Wwise 뱅크의 단일 클립 배치 시간은 반영하지만, 게임 스크립트의 이벤트 호출 시점·상태·버스 믹싱·효과 전체를 재현하지는 않습니다. 영상 시작을 이벤트 시각 0으로 두며 Related audio의 Offset (s)에서 트랙별 시작 시점을 조정할 수 있습니다. 양수는 늦게, 음수는 일찍 재생합니다.
- PAK 영상은 1 MiB 단위로 임시 파일에 추출합니다. 다른 탭으로 이동하면 디코더를 해제하고, 탭 닫기·재사용·전체 닫기·종료 시 영상 임시 파일을 정리합니다.

## 설정

이름 변경 전 설정·라이브러리·캐시와의 호환을 위해 기존 `%LOCALAPPDATA%\AnimeStudio\Hub` 경로를 계속 사용합니다.
FModel의 기존 `%APPDATA%\FModel` 설정을 덮어쓰지 않습니다.
같은 게임 폴더의 기존 FModel 프로필이 있으면 Debug/Release 중 최신 설정을 우선 가져옵니다.
이전에 통합판 설정을 저장했더라도 기존 FModel 설정에 추가된 키는 다음 연결 때 합칩니다.
통합판에 이미 있는 같은 GUID의 키와 사용자 설정은 유지합니다.
시작 화면은 AES 키를 저장하지 않으며, FModel의 키 관리 기능은 자체 설정에 저장할 수 있습니다.
매핑 입력을 비우면 FModel에 이미 저장된 매핑 설정을 사용합니다.

## 빌드

PowerShell에서 `./build-hub.ps1 -FModelSource C:\P4\Tool\FModel`을 실행합니다.
결과는 `dist/StudioHub`에 생성됩니다. .NET 10 Desktop Runtime이 필요합니다.
FModel 소스는 수정하지 않고 `AnimeStudio.Hub/obj/FModelSource`에 작업 사본을 생성합니다.
동일한 로컬 FModel에서 빌드된 `CUE4Parse-Natives.dll`이 필요합니다.

통합 변경은 `integration/FModel/StudioBootstrap.cs`와 `build-hub.ps1`의 명시적인 소스 삽입 지점에 있습니다.
FModel과 Snooper, CUE4Parse의 원본 라이선스와 NOTICE는 Unreal/Licenses에 포함합니다.
수정된 FModel을 배포할 때는 해당 소스와 변경 내역도 함께 제공하는 배포 구성을 사용하세요.

Yuna 변환기를 개별 빌드하려면 `./AnimeStudio.Yuna.Native/build.ps1`을 실행하세요. `build-hub.ps1`에도 포함되어 있습니다. CMake와 Visual Studio 2022 C++ Build Tools가 필요합니다.

Yuna의 공유 atlas 참조 파일은 실제 atlas까지 따라가며, PNG 묶음 내보내기에도 실제 페이지를 포함합니다. atlas의 논리 크기와 SCT 해상도가 달라도 정규화 UV를 유지합니다. 첫 프레임이 투명한 이펙트는 처음 보이는 시점에 화면 맞춤을 적용합니다.

Yuna는 SCSP의 실제 attachment 구성으로 이미지 유무를 구분합니다. 카메라·노드 전용 데이터에 atlas를 요구하지 않습니다. 일부 atlas 영역이나 atlas 자체가 빠진 파일은 동일 경로 SCT와 SCSP에 남아 있는 컴파일 UV·좌표로 복구하며 프리뷰 정보의 툴팁에 복구 내역을 표시합니다. 대응 텍스처가 없거나 복구할 좌표가 부족하면 해당 경로를 오류에 표시합니다.

Yuna Spine 프리뷰는 공식 Spine C# 3.8 런타임을 사용합니다. 제품 사용·배포 조건은 `Licenses/Spine38-LICENSE.txt`를 확인하세요. Spine 런타임 통합은 Spine Editor 라이선스 약관에 따르며, 대체 통합 조건에서는 각 사용자가 Spine Editor 라이선스를 보유해야 합니다.
