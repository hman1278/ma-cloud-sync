; Installer for the Windows app. Build with: makensis -DVERSION=1.3.0 -DAPP=dist/MACloudSync.exe -DOUT=dist/Setup.exe installer/setup.nsi
; Installs for the current user, so neither the installer nor the in-app updater needs administrator rights.
Unicode true
ManifestDPIAware true
RequestExecutionLevel user
SetCompressor lzma
!include MUI2.nsh
!include LogicLib.nsh

!define NAME "MA Cloud Sync"
!define UNINST "Software\Microsoft\Windows\CurrentVersion\Uninstall\MACloudSync"
!define RUN "Software\Microsoft\Windows\CurrentVersion\Run"

Name "${NAME}"
OutFile "${OUT}"
InstallDir "$LOCALAPPDATA\Programs\MA Cloud Sync"
InstallDirRegKey HKCU "${UNINST}" "InstallLocation"
BrandingText "${NAME} ${VERSION}"
VIProductVersion "${VERSION}.0"
VIAddVersionKey ProductName "${NAME} Setup"
VIAddVersionKey FileDescription "${NAME} Setup"
VIAddVersionKey FileVersion "${VERSION}"
VIAddVersionKey ProductVersion "${VERSION}"
VIAddVersionKey LegalCopyright ""

!define MUI_ICON "..\src\App\icon.ico"
!define MUI_UNICON "..\src\App\icon.ico"
!define MUI_ABORTWARNING
!define MUI_WELCOMEPAGE_TITLE "Install ${NAME} ${VERSION}"
!define MUI_WELCOMEPAGE_TEXT "Keeps your grandMA3 showfiles, macros, plugins, users and fixture profiles in OneDrive or on a NAS.$\r$\n$\r$\nIf you already use ${NAME}, your settings are kept and the running copy is closed for you."
!define MUI_COMPONENTSPAGE_NODESC
!define MUI_DIRECTORYPAGE_TEXT_TOP "Choose where to install ${NAME}. Folders that need administrator rights, such as Program Files, cannot be used, because the app updates itself."
!define MUI_FINISHPAGE_RUN "$INSTDIR\MACloudSync.exe"
!define MUI_FINISHPAGE_RUN_TEXT "Start ${NAME} now"

!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_COMPONENTS
!define MUI_PAGE_CUSTOMFUNCTION_LEAVE CheckFolder
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE English

Function CheckFolder
  CreateDirectory "$INSTDIR"
  ClearErrors
  FileOpen $0 "$INSTDIR\write-test.tmp" w
  ${If} ${Errors}
    MessageBox MB_OK|MB_ICONEXCLAMATION "You cannot install in this folder. Choose another one."
    Abort
  ${EndIf}
  FileClose $0
  Delete "$INSTDIR\write-test.tmp"
FunctionEnd

; Asks a running copy to close, then waits until its file can be replaced.
!macro CloseApp
  System::Call 'kernel32::OpenEventW(i 2, i 0, w "Local\MACloudSync.Quit") p .r0'
  ${If} $0 P<> 0
    System::Call 'kernel32::SetEvent(p r0)'
    System::Call 'kernel32::CloseHandle(p r0)'
  ${EndIf}
  StrCpy $1 0
  ${Do}
    ClearErrors
    ${IfNot} ${FileExists} "$INSTDIR\MACloudSync.exe"
      ${Break}
    ${EndIf}
    Delete "$INSTDIR\MACloudSync.exe"
    ${IfNot} ${Errors}
      ${Break}
    ${EndIf}
    Sleep 500
    IntOp $1 $1 + 1
    ${If} $1 > 20
      MessageBox MB_RETRYCANCEL|MB_ICONEXCLAMATION "${NAME} is still running. Close it with Quit on its icon next to the clock, then try again." /SD IDCANCEL IDRETRY +2
      Abort "${NAME} is still running."
      StrCpy $1 0
    ${EndIf}
  ${Loop}
!macroend

Section "MA Cloud Sync and Start menu entry"
  SectionIn RO
  !insertmacro CloseApp
  SetOutPath "$INSTDIR"
  File "/oname=MACloudSync.exe" "${APP}"
  WriteUninstaller "$INSTDIR\Uninstall.exe"
  CreateShortcut "$SMPROGRAMS\${NAME}.lnk" "$INSTDIR\MACloudSync.exe"
  WriteRegStr HKCU "${UNINST}" "DisplayName" "${NAME}"
  WriteRegStr HKCU "${UNINST}" "DisplayVersion" "${VERSION}"
  WriteRegStr HKCU "${UNINST}" "Publisher" "${NAME}"
  WriteRegStr HKCU "${UNINST}" "DisplayIcon" "$INSTDIR\MACloudSync.exe"
  WriteRegStr HKCU "${UNINST}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "${UNINST}" "UninstallString" '"$INSTDIR\Uninstall.exe"'
  WriteRegStr HKCU "${UNINST}" "QuietUninstallString" '"$INSTDIR\Uninstall.exe" /S'
  WriteRegDWORD HKCU "${UNINST}" "NoModify" 1
  WriteRegDWORD HKCU "${UNINST}" "NoRepair" 1
  SectionGetSize 0 $0
  WriteRegDWORD HKCU "${UNINST}" "EstimatedSize" $0
SectionEnd

Section "Desktop icon"
  CreateShortcut "$DESKTOP\${NAME}.lnk" "$INSTDIR\MACloudSync.exe"
SectionEnd

Section /o "Start with Windows, in the background"
  WriteRegStr HKCU "${RUN}" "MACloudSync" '"$INSTDIR\MACloudSync.exe" --minimized'
SectionEnd

Section Uninstall
  !insertmacro CloseApp
  ; Only files this installer and the updater made. Never the whole folder: it may hold something else.
  Delete "$INSTDIR\MACloudSync.exe.old"
  Delete "$INSTDIR\MACloudSync.exe.new"
  Delete "$INSTDIR\Uninstall.exe"
  RMDir "$INSTDIR"
  Delete "$SMPROGRAMS\${NAME}.lnk"
  Delete "$DESKTOP\${NAME}.lnk"
  DeleteRegValue HKCU "${RUN}" "MACloudSync"
  DeleteRegKey HKCU "${UNINST}"
  DetailPrint "Your files and settings were not touched."
SectionEnd
