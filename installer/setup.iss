; U8 ERP CO API 安装程序（Inno Setup 6.7）。由 build.ps1 调用：先按目录结构准备好 KitDir，再编译本文件。
; 安装程序只做三件事：复制文件、收集设置、调用 co\ 与 api\windows\ 下的脚本。校验规则都在脚本里，这里不重复。
; 编译参数：AppVersion（x.y.z）、KitDir（程序文件目录）、IconFile（管理工具的图标）、OutputDir。
; Preview：只用于生成界面图片，见 tests\preview.iss；这样编译出来的程序不调用任何脚本。
#ifndef AppVersion
  #error 缺少 AppVersion，请用 build.ps1 编译
#endif
#ifndef KitDir
  #error 缺少 KitDir，请用 build.ps1 编译
#endif
#ifndef OutputDir
  #define OutputDir "out"
#endif
#define AppTitle "U8 ERP CO API"
#define ManagerTitle "U8 接口管理工具"

[Setup]
AppId={code:GetAppId}
AppName={#AppTitle}
AppVersion={#AppVersion}
AppVerName={#AppTitle} {#AppVersion}
UninstallDisplayName={code:GetDisplayName}
UninstallDisplayIcon={app}\manager\u8co-manager.exe
VersionInfoVersion={#AppVersion}.0
VersionInfoDescription={#AppTitle} 安装程序
DefaultDirName={code:GetDefaultDir}
DisableDirPage=yes
DisableProgramGroupPage=yes
DisableWelcomePage=no
ShowComponentSizes=no
UsePreviousLanguage=no
ShowLanguageDialog=no
OutputDir={#OutputDir}
OutputBaseFilename=U8-ERP-CO-API-setup-{#AppVersion}
Compression=lzma2/max
SolidCompression=yes
PrivilegesRequired=admin
#ifndef Preview
; 6.3 即 Windows Server 2012 R2、Windows 8.1。本机能装哪些组件由 --probe-host 判断。
MinVersion=6.3
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
#endif
SetupLogging=yes
UninstallLogging=yes
RestartIfNeededByRun=no
CloseApplications=yes
CloseApplicationsFilter=*.exe
RestartApplications=no
SetupMutex=U8CoApiSetup
WizardStyle=modern
WizardSizePercent=120
WizardImageFile=images\side-100.png,images\side-150.png,images\side-200.png
WizardSmallImageFile=images\small-100.png,images\small-125.png,images\small-150.png,images\small-200.png
#ifdef IconFile
SetupIconFile={#IconFile}
#endif

[Languages]
Name: "zh"; MessagesFile: "ChineseSimplified.isl"

[LangOptions]
DialogFontName=Microsoft YaHei UI
WelcomeFontName=Microsoft YaHei UI

[Messages]
WinVersionTooLowError=不支持本机的 Windows 版本。%n%n需要 64 位的 Windows Server 2012 R2、Windows 8.1 或更高版本。
OnlyOnTheseArchitectures=不支持 32 位 Windows。%n%n需要 64 位的 Windows Server 2012 R2、Windows 8.1 或更高版本。
WelcomeLabel1=安装 [name]
WelcomeLabel2=版本 {#AppVersion}%n%n用友 U8+ 的开放接口服务。安装内容包括 U8 连接服务、API 服务、事件推送服务和管理工具。%n%n安装包不含用友软件；U8 及其授权由您自备。
WizardSelectComponents=选择组件
SelectComponentsDesc=选择要安装在本机的组件。
SelectComponentsLabel2=U8 连接服务须安装在 U8 应用服务器上。API 服务和事件推送服务可以安装在同一台计算机，也可以安装在另一台计算机。
WizardReady=确认安装
ReadyLabel1=请核对下列设置。
ReadyLabel2a=点击“安装”开始；如需修改，点击“上一步”。
ReadyLabel2b=点击“安装”开始。
InstallingLabel=正在安装 [name]，请稍候。
ConfirmUninstall=即将卸载 %1。是否继续？

[Types]
Name: "custom"; Description: "自定义"; Flags: iscustom

[Components]
Name: "bridge"; Description: "U8 连接服务"; Types: custom
Name: "api"; Description: "API 服务"; Types: custom
; 不属于任何安装类型，所以缺省不选；更新没有它的旧安装时也不会带上。
Name: "events"; Description: "事件推送服务"
Name: "manager"; Description: "管理工具"; Types: custom

[InstallDelete]
; 离线运行环境的文件名随版本变化，先清空再复制。
Type: filesandordirs; Name: "{app}\api\windows\out"; Components: api events

[Files]
; 检查环境时要先单独取出，放在最前。
Source: "{#KitDir}\co\bridge\out\u8co-bridge.exe"; DestDir: "{app}\co\bridge\out"; Components: bridge; Flags: ignoreversion
Source: "{#KitDir}\co\bridge\out\u8co-bridge.exe.config"; DestDir: "{app}\co\bridge\out"; Components: bridge; Flags: ignoreversion
Source: "{#KitDir}\co\*.ps1"; DestDir: "{app}\co"; Flags: ignoreversion
Source: "{#KitDir}\co\bridge\*.ps1"; DestDir: "{app}\co\bridge"; Components: bridge; Flags: ignoreversion
Source: "{#KitDir}\api\windows\*.ps1"; DestDir: "{app}\api\windows"; Flags: ignoreversion
Source: "{#KitDir}\api\windows\out\payload\*"; DestDir: "{app}\api\windows\out\payload"; Components: api events; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "{#KitDir}\manager\*"; DestDir: "{app}\manager"; Components: manager; Flags: ignoreversion recursesubdirs
; 读连接文件在复制之前，只放临时目录。
Source: "{#KitDir}\installer\read-connection.ps1"; Flags: dontcopy
Source: "{#KitDir}\installer\check-logins.ps1"; Flags: dontcopy
Source: "{#KitDir}\installer\remove-data.ps1"; DestDir: "{app}\installer"; Flags: ignoreversion
Source: "{#KitDir}\LICENSE.txt"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#KitDir}\NOTICE.txt"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#KitDir}\THIRD-PARTY-NOTICES.txt"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\{code:GetManagerTitle}"; Filename: "{app}\manager\u8co-manager.exe"; Parameters: "{code:GetManagerParams}"; Components: manager

[UninstallDelete]
; 各脚本的运行记录。
Type: filesandordirs; Name: "{app}\co\bridge\results"
Type: filesandordirs; Name: "{app}\api\windows\results"
Type: filesandordirs; Name: "{app}\installer\results"

[Code]
#ifdef Preview
#include "tests\preview.iss"
#endif
#include "code\json.iss"
#include "code\options.iss"
#include "code\push-accounts.iss"
#include "code\tools.iss"
#include "code\probe.iss"
#include "code\checks.iss"
#include "code\controls.iss"
#include "code\push-page.iss"
#include "code\pages.iss"
#include "code\push-steps.iss"
#include "code\steps.iss"
#include "code\validate.iss"
#include "code\export.iss"
#include "code\finish.iss"
#include "code\uninstall.iss"
#include "code\events.iss"
