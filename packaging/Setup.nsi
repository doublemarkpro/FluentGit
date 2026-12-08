Unicode true
ManifestDPIAware true
ManifestDPIAwareness PerMonitorV2
RequestExecutionLevel user
Name "FluentGit"
BrandingText " "
OutFile "${OUTPUT}"
Icon "${APPICON}"
InstallDir "$LOCALAPPDATA\Programs\FluentGit"
InstallDirRegKey HKCU "Software\FluentGit\Installer" "InstallFolder"
SetCompressor zlib
; The MSI already contains a compressed cabinet.
SetCompress off
ShowInstDetails nevershow
VIProductVersion "${FILEVERSION}"
VIAddVersionKey "ProductName" "FluentGit"
VIAddVersionKey "FileDescription" "FluentGit Setup"
VIAddVersionKey "ProductVersion" "${VERSION}"
VIAddVersionKey "FileVersion" "${VERSION}"
VIAddVersionKey "LegalCopyright" "FluentGit contributors"

!include "MUI2.nsh"
!include "nsDialogs.nsh"
!include "LogicLib.nsh"
!include "WordFunc.nsh"
!include "StrFunc.nsh"
${StrStr}

!define MUI_ICON "${APPICON}"
!define MUI_CUSTOMFUNCTION_GUIINIT ShowHeaderIcon
!define MUI_ABORTWARNING
Page custom Options OptionsLeave
!define MUI_PAGE_CUSTOMFUNCTION_SHOW AnimateInstallation
!insertmacro MUI_PAGE_INSTFILES
!define MUI_FINISHPAGE_RUN "$INSTDIR\FluentGit.exe"
!define MUI_FINISHPAGE_RUN_TEXT "$(RunApp)"
!define MUI_PAGE_CUSTOMFUNCTION_SHOW ShowFinishIcon
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_LANGUAGE "English"
!insertmacro MUI_LANGUAGE "SimpChinese"
SetFont /LANG=1033 "Segoe UI" 9
SetFont /LANG=2052 "Microsoft YaHei UI" 9

LangString Install ${LANG_SIMPCHINESE} "立即安装"
LangString Install ${LANG_ENGLISH} "Install now"
LangString Upgrade ${LANG_SIMPCHINESE} "立即升级"
LangString Upgrade ${LANG_ENGLISH} "Upgrade now"
LangString Intro ${LANG_SIMPCHINESE} "确认安装位置和快捷方式后即可开始。"
LangString Intro ${LANG_ENGLISH} "Choose where to install FluentGit and how to open it."
LangString UpgradeFrom ${LANG_SIMPCHINESE} "从 $Previous 升级到 ${VERSION}"
LangString UpgradeFrom ${LANG_ENGLISH} "Upgrade from $Previous to ${VERSION}"
LangString Folder ${LANG_SIMPCHINESE} "安装位置"
LangString Folder ${LANG_ENGLISH} "Installation folder"
LangString Browse ${LANG_SIMPCHINESE} "浏览…"
LangString Browse ${LANG_ENGLISH} "Browse…"
LangString Desktop ${LANG_SIMPCHINESE} "创建桌面快捷方式"
LangString Desktop ${LANG_ENGLISH} "Create a desktop shortcut"
LangString RunApp ${LANG_SIMPCHINESE} "启动 FluentGit"
LangString RunApp ${LANG_ENGLISH} "Launch FluentGit"
LangString InvalidPath ${LANG_SIMPCHINESE} "请选择完整的安装文件夹路径。"
LangString InvalidPath ${LANG_ENGLISH} "Select a full installation folder path."
LangString Failed ${LANG_SIMPCHINESE} "安装失败（Windows Installer 错误 $0）。日志：$TEMP\FluentGit-${VERSION}-setup.log"
LangString Failed ${LANG_ENGLISH} "Installation failed (Windows Installer error $0). Log: $TEMP\FluentGit-${VERSION}-setup.log"
LangString Newer ${LANG_SIMPCHINESE} "此计算机已经安装了更高版本的 FluentGit。"
LangString Newer ${LANG_ENGLISH} "A newer version of FluentGit is already installed."
LangString Copying ${LANG_SIMPCHINESE} "正在安装 FluentGit…"
LangString Copying ${LANG_ENGLISH} "Installing FluentGit…"

Var DesktopChoice
Var DesktopControl
Var FolderEdit
Var Previous
Var SameVersion
Var HeaderIcon
Var FinishIcon
; The standard header already uses a native icon. Give the finish page a
; native icon control too, avoiding MUI's font-dependent bitmap stretching.
!macro LoadWizardIcon size result
  System::Call 'user32::GetDpiForWindow(p $HWNDPARENT) i.r0'
  System::Call 'kernel32::MulDiv(i ${size}, i r0, i 96) i.r0'
  System::Call 'kernel32::GetModuleHandleW(p 0) p.r1'
  ; NSIS embeds MUI_ICON as RT_GROUP_ICON 103.
  System::Call 'comctl32::LoadIconWithScaleDown(p r1, p 103, i r0, i r0, *p .r2) i.r3'
  ${If} $3 != 0
    System::Call 'user32::LoadImageW(p r1, p 103, i ${IMAGE_ICON}, i r0, i r0, i 0) p.r2'
  ${EndIf}
  StrCpy ${result} $2
!macroend

Function ShowHeaderIcon
  !insertmacro LoadWizardIcon 32 $HeaderIcon
  ${If} $HeaderIcon != 0
    SendMessage $mui.Header.Image ${STM_SETICON} $HeaderIcon 0
  ${EndIf}
FunctionEnd

Function ShowFinishIcon
  !insertmacro LoadWizardIcon 48 $FinishIcon
  ${If} $FinishIcon != 0
    ShowWindow $mui.FinishPage.Image ${SW_HIDE}
    nsDialogs::CreateControl "STATIC" ${DEFAULT_STYLES}|${SS_ICON}|${SS_CENTERIMAGE}|${SS_REALSIZEIMAGE} 0 0u 0u 109u 193u ""
    Pop $0
    SetCtlColors $0 "" E6EFF4
    SendMessage $0 ${STM_SETICON} $FinishIcon 0
  ${EndIf}
FunctionEnd

Function .onGUIEnd
  System::Call 'user32::DestroyIcon(p $HeaderIcon)'
  System::Call 'user32::DestroyIcon(p $FinishIcon)'
FunctionEnd

Function .onInit
  SetRegView 64
  ReadRegDWORD $DesktopChoice HKCU "Software\FluentGit\Installer" "DesktopShortcut"
  System::Call 'msi::MsiEnumRelatedProductsW(w "{AE29F703-BF77-46D4-B350-FE24A0A500CE}", i 0, i 0, w .r0) i.r1'
  ${If} $1 = 0
    StrCpy $2 ${NSIS_MAX_STRLEN}
    System::Call 'msi::MsiGetProductInfoW(w r0, w "VersionString", w .r1, *i r2) i.r3'
    ${If} $3 = 0
      ${VersionCompare} "$1" "${MSIVERSION}" $3
      ${If} $3 = 1
        MessageBox MB_OK|MB_ICONINFORMATION "$(Newer)" /SD IDOK
        SetErrorLevel 1638
        Abort
      ${ElseIf} $3 = 0
        StrCpy $SameVersion 1
      ${EndIf}
      ReadRegStr $Previous HKCU "Software\FluentGit\Installer" "VersionLabel"
      ${If} $Previous == ""
        ; Earlier MSIs encode the patch and preview number in the third version field.
        ${WordFind} "$1" "." "+1" $2
        ${WordFind} "$1" "." "+2" $3
        ${WordFind} "$1" "." "+3" $4
        IntOp $5 $4 - 1
        IntOp $5 $5 / 100
        IntOp $6 $4 % 100
        StrCpy $Previous "$2.$3.$5"
        ${If} $6 != 0
          StrCpy $Previous "$Previous-preview.$6"
        ${EndIf}
      ${EndIf}
    ${EndIf}
  ${EndIf}
FunctionEnd

; A single-line EDIT paints its line at the top of the client area. Fit its
; native frame to the dialog font and center that frame on the browse-button row.
Function SizeFolderEdit
  System::Alloc 16
  Pop $3
  SendMessage $FolderEdit ${WM_GETFONT} 0 0 $0
  System::Call 'user32::GetDC(p $FolderEdit) p.r1'
  System::Call 'gdi32::SelectObject(p r1,p r0) p.r2'
  System::Call 'gdi32::GetTextExtentPoint32W(p r1,w "Mg",i 2,p r3) i.r0'
  System::Call 'gdi32::SelectObject(p r1,p r2)'
  System::Call 'user32::ReleaseDC(p $FolderEdit,p r1)'
  ${If} $0 != 0
    System::Call '*$3(i,i.r4)'
    System::Call 'user32::GetClientRect(p $FolderEdit,p r3)'
    System::Call '*$3(i,i,i,i.r5)'
    IntOp $5 $5 - $4
    System::Call 'user32::GetWindowRect(p $FolderEdit,p r3)'
    System::Call 'user32::GetParent(p $FolderEdit) p.r1'
    System::Call 'user32::MapWindowPoints(p 0,p r1,p r3,i 2)'
    System::Call '*$3(i.r0,i.r1,i.r2,i.r4)'
    IntOp $2 $2 - $0
    IntOp $4 $4 - $1
    IntOp $4 $4 - $5
    IntOp $5 $5 / 2
    IntOp $1 $1 + $5
    System::Call 'user32::SetWindowPos(p $FolderEdit,p 0,i r0,i r1,i r2,i r4,i 0x14)'
  ${EndIf}
  System::Free $3
FunctionEnd

Function Options
  nsDialogs::Create 1018
  Pop $0
  StrCpy $1 "$(Install)"
  StrCpy $2 "$(Intro)"
  ${If} $Previous != ""
  ${AndIf} $SameVersion != 1
    StrCpy $1 "$(Upgrade)"
    StrCpy $2 "$(UpgradeFrom)"
  ${EndIf}
  !insertmacro MUI_HEADER_TEXT "FluentGit  ${VERSION}" "$2"
  GetDlgItem $0 $HWNDPARENT 1
  SendMessage $0 ${WM_SETTEXT} 0 "STR:$1"
  ${NSD_CreateLabel} 0 16u 100% 12u "$(Folder)"
  Pop $0
  ${NSD_CreateDirRequest} 0 32u 76% 15u "$INSTDIR"
  Pop $FolderEdit
  Call SizeFolderEdit
  ${NSD_CreateBrowseButton} 78% 32u 22% 15u "$(Browse)"
  Pop $0
  ${NSD_OnClick} $0 ChooseFolder
  ${If} $SameVersion = 1
    EnableWindow $FolderEdit 0
    EnableWindow $0 0
  ${EndIf}
  ${NSD_CreateCheckbox} 0 62u 100% 15u "$(Desktop)"
  Pop $DesktopControl
  ${If} $DesktopChoice = 1
    ${NSD_Check} $DesktopControl
  ${EndIf}
  nsDialogs::Show
FunctionEnd

Function ChooseFolder
  Pop $0
  ${NSD_GetText} $FolderEdit $1
  nsDialogs::SelectFolderDialog "$(Folder)" "$1"
  Pop $0
  ${If} $0 != "error"
    ${NSD_SetText} $FolderEdit "$0"
  ${EndIf}
FunctionEnd

Function OptionsLeave
  ${NSD_GetText} $FolderEdit $1
  ${StrStr} $2 $1 '"'
  System::Call 'shlwapi::PathIsRelativeW(w r1) i.r0'
  ${If} $0 <> 0
  ${OrIf} $2 != ""
  ${OrIf} $1 == ""
    MessageBox MB_OK|MB_ICONEXCLAMATION "$(InvalidPath)"
    Abort
  ${EndIf}
  StrCpy $INSTDIR "$1"
  ${NSD_GetState} $DesktopControl $DesktopChoice
FunctionEnd

Function AnimateInstallation
  ${NSD_AddStyle} $mui.InstFilesPage.ProgressBar 0x8 ; PBS_MARQUEE
  SendMessage $mui.InstFilesPage.ProgressBar 0x40A 1 40 ; PBM_SETMARQUEE
FunctionEnd

Section
  StrCpy $1 "$LOCALAPPDATA\FluentGit\InstallerCache"
  SetOutPath "$1"
  ClearErrors
  File /oname=FluentGit-${MSIVERSION}-x64.msi "${MSI}"
  IfErrors 0 extracted
    StrCpy $0 1603
    Goto failed
  extracted:
  DetailPrint "$(Copying)"
  StrCpy $2 "ADDLOCAL=FluentGit REMOVE=DesktopShortcut"
  ${If} $DesktopChoice = 1
    StrCpy $2 "ADDLOCAL=FluentGit,DesktopShortcut"
  ${EndIf}
  ; Run in the existing product family so rollback, shortcuts and uninstall have one owner.
  StrCpy $3 "$INSTDIR"
  StrCpy $4 $3 1 -1
  ${If} $4 == "\"
    ; Double a final backslash before the closing command-line quote.
    StrCpy $3 "$3\"
  ${EndIf}
  ClearErrors
  ExecWait '"$SYSDIR\msiexec.exe" /i "$1\FluentGit-${MSIVERSION}-x64.msi" /qn /norestart INSTALLFOLDER="$3" $2 /L*v "$TEMP\FluentGit-${VERSION}-setup.log"' $0
  IfErrors 0 +3
    StrCpy $0 1603
    Goto failed
  ${If} $0 = 3010
    SetRebootFlag true
  ${ElseIf} $0 != 0
    failed:
    SetErrorLevel $0
    MessageBox MB_OK|MB_ICONSTOP "$(Failed)" /SD IDOK
    Abort
  ${EndIf}
SectionEnd
