; TorrentWatch — установщик NSIS (Windows x64).
; Сборка: installer\build-installer.ps1 (нужны dist\TorrentWatch.exe и makensis.exe).
; Результат: dist\TorrentWatch-Setup-<версия>.exe

Unicode True
!include "MUI2.nsh"
!include "LogicLib.nsh"
!include "Sections.nsh"
!include "FileFunc.nsh"

!define APPNAME "TorrentWatch"
!define APPEXE "TorrentWatch.exe"
!define VERSION "1.2.0"
!define PUBLISHER "TorrentWatch (personal build)"
!define REGUNINST "Software\Microsoft\Windows\CurrentVersion\Uninstall\TorrentWatch"
!define REGAPP "Software\TorrentWatch"

Name "${APPNAME} ${VERSION}"
OutFile "..\dist\${APPNAME}-Setup-${VERSION}.exe"
InstallDir "$PROGRAMFILES64\${APPNAME}"
InstallDirRegKey HKLM "${REGAPP}" "InstallDir"
RequestExecutionLevel admin
SetCompressor /SOLID lzma
SetCompressorDictSize 32

VIProductVersion "1.2.0.0"
VIAddVersionKey "ProductName" "${APPNAME}"
VIAddVersionKey "FileDescription" "Установщик ${APPNAME}"
VIAddVersionKey "FileVersion" "${VERSION}"
VIAddVersionKey "ProductVersion" "${VERSION}"
VIAddVersionKey "LegalCopyright" "${PUBLISHER}"

!define MUI_ICON "..\src\app.ico"
!define MUI_UNICON "..\src\app.ico"
!define MUI_ABORTWARNING

!define MUI_FINISHPAGE_RUN "$INSTDIR\${APPEXE}"
!define MUI_FINISHPAGE_RUN_TEXT "Запустить ${APPNAME} сейчас"

!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_COMPONENTS
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH

!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES

!insertmacro MUI_LANGUAGE "Russian"

Section "TorrentWatch (обязательно)" SecMain
    SectionIn RO

    ; Останавливаем работающую копию, чтобы заменить файлы.
    nsExec::Exec 'taskkill /IM ${APPEXE} /F'
    Pop $0
    Sleep 400

    SetOutPath "$INSTDIR"
    File "..\dist\${APPEXE}"
    File "..\README.md"
    SetOutPath "$INSTDIR\amd64"
    File "..\dist\amd64\KernelTraceControl.dll"
    SetOutPath "$INSTDIR"

    WriteUninstaller "$INSTDIR\uninstall.exe"

    ; Меню Пуск: группа «TorrentWatch» с ярлыками программы и удаления (для всех пользователей).
    SetShellVarContext all
    CreateDirectory "$SMPROGRAMS\TorrentWatch"
    CreateShortCut "$SMPROGRAMS\TorrentWatch\TorrentWatch.lnk" "$INSTDIR\${APPEXE}" "" "$INSTDIR\${APPEXE}" 0
    CreateShortCut "$SMPROGRAMS\TorrentWatch\Удалить TorrentWatch.lnk" "$INSTDIR\uninstall.exe" "" "$INSTDIR\uninstall.exe" 0

    WriteRegStr HKLM "${REGAPP}" "InstallDir" "$INSTDIR"

    WriteRegStr HKLM "${REGUNINST}" "DisplayName" "${APPNAME}"
    WriteRegStr HKLM "${REGUNINST}" "DisplayVersion" "${VERSION}"
    WriteRegStr HKLM "${REGUNINST}" "Publisher" "${PUBLISHER}"
    WriteRegStr HKLM "${REGUNINST}" "InstallLocation" "$INSTDIR"
    WriteRegStr HKLM "${REGUNINST}" "DisplayIcon" "$INSTDIR\${APPEXE},0"
    WriteRegStr HKLM "${REGUNINST}" "UninstallString" '"$INSTDIR\uninstall.exe"'
    WriteRegStr HKLM "${REGUNINST}" "QuietUninstallString" '"$INSTDIR\uninstall.exe" /S'
    WriteRegDWORD HKLM "${REGUNINST}" "NoModify" 1
    WriteRegDWORD HKLM "${REGUNINST}" "NoRepair" 1
    ${GetSize} "$INSTDIR" "/S=0K" $0 $1 $2
    WriteRegDWORD HKLM "${REGUNINST}" "EstimatedSize" "$0"

    ; Обновление поверх старой версии со снятой галкой автозапуска: убираем старую задачу.
    ; Индекс 1 — секция SecAutostart (0 — SecMain, единственные две секции установщика).
    SectionGetFlags 1 $1
    IntOp $1 $1 & ${SF_SELECTED}
    ${If} $1 == 0
        nsExec::ExecToLog '"$INSTDIR\${APPEXE}" --remove-autostart'
        Pop $0
    ${EndIf}
SectionEnd

Section "Автозапуск при входе в систему (права администратора)" SecAutostart
    nsExec::ExecToLog '"$INSTDIR\${APPEXE}" --install-autostart'
    Pop $0
    ${If} $0 != 0
        MessageBox MB_ICONEXCLAMATION|MB_OK "Не удалось зарегистрировать автозапуск (код $0).$\r$\nПриложение можно запускать вручную от имени администратора."
    ${EndIf}
SectionEnd

!insertmacro MUI_FUNCTION_DESCRIPTION_BEGIN
    !insertmacro MUI_DESCRIPTION_TEXT ${SecMain} "Программа TorrentWatch и библиотека ETW (TraceEvent)."
    !insertmacro MUI_DESCRIPTION_TEXT ${SecAutostart} "Задача планировщика TorrentWatch: запуск при входе в систему с правами администратора (нужно для ETW-режима)."
!insertmacro MUI_FUNCTION_DESCRIPTION_END

Function .onInstSuccess
    IfSilent 0 done
        nsExec::Exec 'schtasks /Run /TN "TorrentWatch"'
        Pop $0
    done:
FunctionEnd

Section "Uninstall"
    MessageBox MB_YESNO|MB_ICONQUESTION "Удалить также настройки и журнал TorrentWatch ($LOCALAPPDATA\TorrentWatch)?" IDNO skipCfg
        StrCpy $R0 "1"
    skipCfg:

    ; Снимает задачу TorrentWatch и останавливает запущенные экземпляры.
    nsExec::ExecToLog '"$INSTDIR\${APPEXE}" --remove-autostart'
    Pop $0
    nsExec::Exec 'taskkill /IM ${APPEXE} /F'
    Pop $0
    Sleep 400

    Delete "$INSTDIR\amd64\KernelTraceControl.dll"
    RMDir "$INSTDIR\amd64"
    Delete "$INSTDIR\${APPEXE}"
    Delete "$INSTDIR\README.md"
    Delete "$INSTDIR\uninstall.exe"
    RMDir "$INSTDIR"

    ; Ярлыки в меню Пуск
    SetShellVarContext all
    Delete "$SMPROGRAMS\TorrentWatch\TorrentWatch.lnk"
    Delete "$SMPROGRAMS\TorrentWatch\Удалить TorrentWatch.lnk"
    RMDir "$SMPROGRAMS\TorrentWatch"

    DeleteRegKey HKLM "${REGUNINST}"
    DeleteRegKey HKLM "${REGAPP}"
    DeleteRegKey HKCU "Software\Classes\torrentwatch"

    ${If} $R0 == "1"
        RMDir /r "$LOCALAPPDATA\TorrentWatch"
    ${EndIf}
SectionEnd
