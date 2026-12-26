Unicode true
RequestExecutionLevel user
!include "MUI2.nsh"
!ifndef PUBLISH_DIR
!error "Define PUBLISH_DIR as the absolute path to the Personal publish folder"
!endif
Name "TofuRace Engineer Personal"
OutFile "TofuRace-Engineer-Personal-1.5.1-Setup.exe"
InstallDir "$LOCALAPPDATA\Programs\TofuRace Engineer Personal"
Icon "..\TofuRace.ico"
UninstallIcon "..\TofuRace.ico"
!define MUI_ICON "..\TofuRace.ico"
!define MUI_UNICON "..\TofuRace.ico"
VIProductVersion "1.5.1.0"
VIAddVersionKey ProductName "TofuRace Engineer Personal"
VIAddVersionKey FileDescription "TofuRace Engineer Personal Setup"
VIAddVersionKey FileVersion "1.5.1.0"
VIAddVersionKey LegalCopyright "TofuCheers"
!define KEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\TofuRaceEngineerPersonal"
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "Indonesian"
Section
 SetShellVarContext current
 SetOutPath "$INSTDIR"
 File "${PUBLISH_DIR}\TofuRace.exe"
 File "${PUBLISH_DIR}\TofuRace.dll"
 File "${PUBLISH_DIR}\TofuRace.deps.json"
 File "${PUBLISH_DIR}\TofuRace.runtimeconfig.json"
 File "..\TofuRace.ico"
 File "..\LICENSE"
 WriteUninstaller "$INSTDIR\Uninstall.exe"
 CreateShortCut "$SMPROGRAMS\TofuRace Engineer Personal.lnk" "$INSTDIR\TofuRace.exe" "" "$INSTDIR\TofuRace.ico"
 WriteRegStr HKCU "${KEY}" "DisplayName" "TofuRace Engineer Personal"
 WriteRegStr HKCU "${KEY}" "DisplayVersion" "1.5.1"
 WriteRegStr HKCU "${KEY}" "DisplayIcon" "$INSTDIR\TofuRace.ico"
 WriteRegStr HKCU "${KEY}" "InstallLocation" "$INSTDIR"
 WriteRegStr HKCU "${KEY}" "UninstallString" '"$INSTDIR\Uninstall.exe"'
SectionEnd
Section "Uninstall"
 SetShellVarContext current
 Delete "$SMPROGRAMS\TofuRace Engineer Personal.lnk"
 Delete "$INSTDIR\TofuRace.exe"
 Delete "$INSTDIR\TofuRace.dll"
 Delete "$INSTDIR\TofuRace.deps.json"
 Delete "$INSTDIR\TofuRace.runtimeconfig.json"
 Delete "$INSTDIR\TofuRace.ico"
 Delete "$INSTDIR\LICENSE"
 Delete "$INSTDIR\Uninstall.exe"
 RMDir "$INSTDIR"
 DeleteRegKey HKCU "${KEY}"
SectionEnd
