; NowPlaying10 installer (NSIS 3). Per-user: no admin rights, installs under
; %LOCALAPPDATA%\Programs so the app's own updater can keep replacing its files.
;
;   makensis -DVERSION=1.2.3 -DSOURCE=<published app folder> -DOUTFILE=<setup exe> installer/NowPlaying10.nsi
;   (on Windows the switches are /DVERSION=... and so on)

Unicode true
!include "MUI2.nsh"
!include "LogicLib.nsh"

!ifndef VERSION
  !error "Pass the version: -DVERSION=1.2.3"
!endif
!ifndef SOURCE
  !define SOURCE "..\publish\NowPlaying10"
!endif
!ifndef OUTFILE
  !define OUTFILE "..\publish\NowPlaying10-Setup.exe"
!endif

!define APP "NowPlaying10"
!define EXE "NowPlaying10.exe"
!define UNINSTALL_KEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\${APP}"
!define RUN_KEY "Software\Microsoft\Windows\CurrentVersion\Run"
!define DOTNET_URL "https://dotnet.microsoft.com/download/dotnet/8.0"

Name "${APP}"
OutFile "${OUTFILE}"
InstallDir "$LOCALAPPDATA\Programs\${APP}"
RequestExecutionLevel user
ManifestDPIAware true
SetCompressor /SOLID lzma
ShowInstDetails nevershow
ShowUninstDetails nevershow

VIProductVersion "${VERSION}.0"
VIAddVersionKey "ProductName" "${APP}"
VIAddVersionKey "ProductVersion" "${VERSION}"
VIAddVersionKey "FileVersion" "${VERSION}"
VIAddVersionKey "FileDescription" "${APP} Setup"
VIAddVersionKey "LegalCopyright" "MIT License"

!define MUI_ABORTWARNING
!define MUI_COMPONENTSPAGE_NODESC
!define MUI_FINISHPAGE_RUN "$INSTDIR\${EXE}"
!define MUI_FINISHPAGE_RUN_TEXT "Start ${APP} now"

!insertmacro MUI_PAGE_COMPONENTS
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "English"

; Stops a running copy so its files can be replaced. Returns once it is gone.
!macro CloseApp
  nsExec::Exec 'taskkill /F /IM "${EXE}"'
  Pop $0
  ${If} $0 == 0
    Sleep 800
  ${EndIf}
!macroend

; The files a release ships, plus anything an interrupted self-update left behind.
!macro DeleteAppFiles
  Delete "$INSTDIR\*.exe"
  Delete "$INSTDIR\*.dll"
  Delete "$INSTDIR\*.json"
  Delete "$INSTDIR\*.old"
!macroend

Var HasDotNet

; The app needs the .NET 8 Desktop Runtime. Look where its installer puts it
; (the second folder is where an x64 runtime lives on Arm64 Windows).
Function FindDotNet
  StrCpy $HasDotNet 0
  ExpandEnvStrings $0 "%ProgramW6432%"
  ${If} $0 == "%ProgramW6432%"
    StrCpy $0 "$PROGRAMFILES"
  ${EndIf}
  ${If} ${FileExists} "$0\dotnet\shared\Microsoft.WindowsDesktop.App\8.*"
  ${OrIf} ${FileExists} "$0\dotnet\x64\shared\Microsoft.WindowsDesktop.App\8.*"
    StrCpy $HasDotNet 1
  ${EndIf}
FunctionEnd

Function .onInit
  Call FindDotNet
  ${If} $HasDotNet == 0
    MessageBox MB_YESNO|MB_ICONINFORMATION "${APP} needs the .NET 8 Desktop Runtime, which doesn't seem to be installed.$\r$\n$\r$\nOpen Microsoft's download page now? Pick $\".NET Desktop Runtime$\" for x64. Setup will carry on either way." /SD IDNO IDNO +2
      ExecShell "open" "${DOTNET_URL}"
  ${EndIf}
FunctionEnd

Section "${APP}" SecApp
  SectionIn RO
  !insertmacro CloseApp

  SetOutPath "$INSTDIR"
  !insertmacro DeleteAppFiles
  File "${SOURCE}\*.*"
  WriteUninstaller "$INSTDIR\Uninstall.exe"

  WriteRegStr HKCU "${UNINSTALL_KEY}" "DisplayName" "${APP}"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "DisplayVersion" "${VERSION}"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "DisplayIcon" "$INSTDIR\${EXE}"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "UninstallString" '"$INSTDIR\Uninstall.exe"'
  WriteRegStr HKCU "${UNINSTALL_KEY}" "QuietUninstallString" '"$INSTDIR\Uninstall.exe" /S'
  WriteRegStr HKCU "${UNINSTALL_KEY}" "URLInfoAbout" "https://github.com/Blixifyyy/NowPlaying10"
  WriteRegDWORD HKCU "${UNINSTALL_KEY}" "NoModify" 1
  WriteRegDWORD HKCU "${UNINSTALL_KEY}" "NoRepair" 1
  WriteRegDWORD HKCU "${UNINSTALL_KEY}" "EstimatedSize" 26000

  ; An earlier "Start with Windows" may point at a copy somewhere else: keep it on this one.
  ReadRegStr $0 HKCU "${RUN_KEY}" "${APP}"
  ${If} $0 != ""
    WriteRegStr HKCU "${RUN_KEY}" "${APP}" '"$INSTDIR\${EXE}"'
  ${EndIf}
SectionEnd

Section "Start menu shortcut" SecShortcut
  CreateShortcut "$SMPROGRAMS\${APP}.lnk" "$INSTDIR\${EXE}"
SectionEnd

Section "Start with Windows" SecStartup
  ; The same per-user Run entry the tray menu's "Start with Windows" writes.
  WriteRegStr HKCU "${RUN_KEY}" "${APP}" '"$INSTDIR\${EXE}"'
SectionEnd

Section "Uninstall"
  !insertmacro CloseApp

  !insertmacro DeleteAppFiles
  RMDir "$INSTDIR"
  Delete "$SMPROGRAMS\${APP}.lnk"
  DeleteRegValue HKCU "${RUN_KEY}" "${APP}"
  DeleteRegKey HKCU "${UNINSTALL_KEY}"

  MessageBox MB_YESNO|MB_ICONQUESTION|MB_DEFBUTTON2 "Also remove your ${APP} settings?" /SD IDNO IDNO +2
    RMDir /r "$APPDATA\${APP}"
SectionEnd
