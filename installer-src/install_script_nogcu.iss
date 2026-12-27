; Created by "innounp" version 2.67.11
; Setup file: pkg-20260919-195709-a076c697.exe
; Inno Setup Version: 6.7.0 (Unicode)

[Setup]
AppName=MROToolkit
AppVerName=MROToolkit 0.1.1alpha11-d
AppId={{8F4E2C71-9B3A-4D6E-A1C2-7E5B9D0F3A64}
AppVersion=0.1.1alpha11-d
AppPublisher=MROToolkit contributors
AppCopyright=Copyright (C) 2026 L-Mechrevo contributors. GPL-3.0-only.
DefaultDirName={autopf}\MROToolkit
DefaultGroupName=MROToolkit
OutputBaseFilename=MRT-0.1.1alpha11-d-setup
OutputDir=..\dist\update
UninstallDisplayIcon={app}\MROToolkit.exe
SetupIconFile=files\favicon.ico
VersionInfoVersion=0.1.1.16
VersionInfoProductVersion=0.1.1.16
VersionInfoProductTextVersion=0.1.1alpha11-d
UninstallDisplayName=MROToolkit 0.1.1alpha11-d
Compression=lzma2
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
DisableDirPage=auto
DisableProgramGroupPage=yes
ChangesAssociations=no
ShowLanguageDialog=auto
AllowNoIcons=yes
WizardStyle=modern light
SetupLogging=yes
[Files]
Source: "files\Fonts\HarmonyOS_Sans_SC_Regular.ttf"; DestDir: "{app}\Fonts"; Flags: ignoreversion
Source: "files\Fonts\HarmonyOS_Sans_SC_Bold.ttf"; DestDir: "{app}\Fonts"; Flags: ignoreversion
Source: "files\BlackSharp.Core.dll"; DestDir: "{app}"; Flags: ignoreversion 
Source: "files\DiskInfoToolkit.dll"; DestDir: "{app}"; Flags: ignoreversion 
Source: "files\favicon.ico"; DestDir: "{app}"; Flags: ignoreversion 
Source: "files\HidSharp.dll"; DestDir: "{app}"; Flags: ignoreversion 
Source: "files\MROToolkit.Core.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "files\MROToolkit.Contracts.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "files\PawnIO\*"; DestDir: "{app}\PawnIO"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "files\UWACPIDriver\*"; DestDir: "{app}\UWACPIDriver"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "files\Install-PawnIO.ps1"; DestDir: "{app}"; Flags: ignoreversion
Source: "files\GCU\Install-Gcu.ps1"; DestDir: "{app}\GCU"; Flags: ignoreversion
Source: "files\GCU\Select-GcuPayload.ps1"; DestDir: "{app}\GCU"; Flags: ignoreversion
Source: "files\GCU\Uninstall-Gcu.ps1"; DestDir: "{app}\GCU"; Flags: ignoreversion
Source: "files\7za.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "files\GCU\logo\Language\*.json"; DestDir: "{app}\GCU\logo\Language"; Flags: ignoreversion
Source: "files\GCU\shared\README.txt"; DestDir: "{app}\GCU"; Flags: ignoreversion
Source: "files\GCU\shared\NOTICE.txt"; DestDir: "{app}\GCU"; Flags: ignoreversion
Source: "files\MROToolkit.deps.json"; DestDir: "{app}"; Flags: ignoreversion 
Source: "files\MROToolkit.dll"; DestDir: "{app}"; Flags: ignoreversion 
Source: "files\MROToolkit.dll.config"; DestDir: "{app}"; Flags: ignoreversion
Source: "files\MROToolkit.exe"; DestDir: "{app}"; Flags: ignoreversion 
Source: "files\MROToolkit.runtimeconfig.json"; DestDir: "{app}"; Flags: ignoreversion 
Source: "files\LibreHardwareMonitorLib.dll"; DestDir: "{app}"; Flags: ignoreversion 
Source: "files\LICENSE,1.txt"; DestDir: "{app}"; DestName: "LICENSE.txt"; Flags: ignoreversion 
Source: "files\Microsoft.Win32.TaskScheduler.dll"; DestDir: "{app}"; Flags: ignoreversion 
Source: "files\Microsoft.Windows.SDK.NET.dll"; DestDir: "{app}"; Flags: ignoreversion 
Source: "files\Microsoft.Web.WebView2.Core.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "files\Microsoft.Web.WebView2.WinForms.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "files\Microsoft.Web.WebView2.Wpf.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "files\runtimes\win-x64\native\WebView2Loader.dll"; DestDir: "{app}\runtimes\win-x64\native"; Flags: ignoreversion
Source: "files\MQTTnet.dll"; DestDir: "{app}"; Flags: ignoreversion 
Source: "files\NAudio.Core.dll"; DestDir: "{app}\TopLapRgb"; Flags: ignoreversion
Source: "files\NAudio.Wasapi.dll"; DestDir: "{app}\TopLapRgb"; Flags: ignoreversion
Source: "files\Newtonsoft.Json.dll"; DestDir: "{app}"; Flags: ignoreversion 
Source: "files\NvAPIWrapper.dll"; DestDir: "{app}"; Flags: ignoreversion 
Source: "files\Probe.dll"; DestDir: "{app}"; Flags: ignoreversion 
Source: "files\RAMSPDToolkit-NDD.dll"; DestDir: "{app}"; Flags: ignoreversion 
Source: "files\SharpGen.Runtime.dll"; DestDir: "{app}\TopLapRgb"; Flags: ignoreversion
Source: "files\SharpGen.Runtime.COM.dll"; DestDir: "{app}\TopLapRgb"; Flags: ignoreversion
Source: "files\System.Management.dll"; DestDir: "{app}"; Flags: ignoreversion 
Source: "files\THIRD_PARTY_NOTICES,1.txt"; DestDir: "{app}"; DestName: "THIRD_PARTY_NOTICES.txt"; Flags: ignoreversion 
Source: "files\TopLapRgb.Core.dll"; DestDir: "{app}\TopLapRgb"; Flags: ignoreversion
Source: "files\TopLapRgb.Drivers.Tongfang.dll"; DestDir: "{app}\TopLapRgb"; Flags: ignoreversion
Source: "files\TopLapRgb.Drivers.Langtu.dll"; DestDir: "{app}\TopLapRgb"; Flags: ignoreversion
Source: "files\TopLapRgb.Host.dll"; DestDir: "{app}\TopLapRgb"; Flags: ignoreversion
Source: "files\TopLapRgb.Platform.Windows.dll"; DestDir: "{app}\TopLapRgb"; Flags: ignoreversion
Source: "files\Vortice.Direct3D11.dll"; DestDir: "{app}\TopLapRgb"; Flags: ignoreversion
Source: "files\Vortice.DirectX.dll"; DestDir: "{app}\TopLapRgb"; Flags: ignoreversion
Source: "files\Vortice.DXGI.dll"; DestDir: "{app}\TopLapRgb"; Flags: ignoreversion
Source: "files\Vortice.Mathematics.dll"; DestDir: "{app}\TopLapRgb"; Flags: ignoreversion
Source: "files\WinRT.Runtime.dll"; DestDir: "{app}"; Flags: ignoreversion 
Source: "files\TopLapRgb\layouts\*.json"; DestDir: "{app}\TopLapRgb\layouts"; Flags: ignoreversion
Source: "files\TopLapRgb\devices.json"; DestDir: "{app}\TopLapRgb"; Flags: ignoreversion
Source: "files\Resources\DefaultCurve_Gaming.json"; DestDir: "{app}\Resources"; Flags: ignoreversion 
Source: "files\Resources\DefaultCurve_Office.json"; DestDir: "{app}\Resources"; Flags: ignoreversion 
Source: "files\Resources\DefaultCurve_Turbo.json"; DestDir: "{app}\Resources"; Flags: ignoreversion 
Source: "files\Assets\Resources\qrcode3.png"; DestDir: "{app}\Assets\Resources"; Flags: ignoreversion 
Source: "files\Assets\Resources\qrcode4.png"; DestDir: "{app}\Assets\Resources"; Flags: ignoreversion 
Source: "files\Language\zh-CN\MROToolkit.resources.dll"; DestDir: "{app}\Language\zh-CN"; Flags: ignoreversion 
Source: "files\Language\en-US\MROToolkit.resources.dll"; DestDir: "{app}\Language\en-US"; Flags: ignoreversion 
Source: "files\Language\zh-CN\MROToolkit.Core.resources.dll"; DestDir: "{app}\Language\zh-CN"; Flags: ignoreversion 
Source: "files\Language\en-US\MROToolkit.Core.resources.dll"; DestDir: "{app}\Language\en-US"; Flags: ignoreversion 
Source: "files\Language\zh-CN\Microsoft.Win32.TaskScheduler.resources.dll"; DestDir: "{app}\Language\zh-CN"; Flags: ignoreversion 
Source: "files\LICENSE,2.txt"; DestDir: "{app}"; DestName: "LICENSE.txt"; Flags: ignoreversion 
Source: "files\THIRD_PARTY_NOTICES,2.txt"; DestDir: "{app}"; DestName: "THIRD_PARTY_NOTICES.txt"; Flags: ignoreversion 
Source: "files\更新日志.txt"; DestDir: "{app}"; Flags: ignoreversion 
Source: "files\用前必看.txt"; DestDir: "{app}"; Flags: ignoreversion 
Source: "files\usbmmidd_v2\*"; DestDir: "{app}\usbmmidd_v2"; Flags: ignoreversion recursesubdirs createallsubdirs 

; ：删除原 [Dirs] 段的三条空目录条目（{app}\ru\ / {app}\sv\ / {app}\zh-Hant\）。
; 原因同上（本包只带 zh-CN 资源，这三条只会产生空文件夹）。

[InstallDelete]
; 清理旧版根目录文化卫星程序集，统一迁移到 Language\{culture}。
Type: filesandordirs; Name: "{app}\zh-CN"
; TopLapRGB 相关 DLL 统一收进 {app}\TopLapRgb：清掉旧版散在根目录的副本。
Type: files; Name: "{app}\TopLapRgb.*.dll"
Type: files; Name: "{app}\NAudio.dll"
Type: files; Name: "{app}\NAudio.*.dll"
Type: files; Name: "{app}\Vortice.*.dll"
Type: files; Name: "{app}\SharpGen.*.dll"
; 灯效布局文件随 TopLapRgb 目录存放：清掉旧版根目录的随包布局，用户自建的文件不动。
Type: files; Name: "{app}\layouts\tongfang-ansi-101.json"
Type: files; Name: "{app}\TopLapRgb\NAudio.dll"
Type: files; Name: "{app}\TopLapRgb\NAudio.Asio.dll"
Type: files; Name: "{app}\TopLapRgb\NAudio.Midi.dll"
Type: files; Name: "{app}\TopLapRgb\NAudio.WinForms.dll"
Type: files; Name: "{app}\TopLapRgb\NAudio.WinMM.dll"
Type: files; Name: "{app}\TopLapRgb\layouts\generic-ansi-102.json"
Type: files; Name: "{app}\layouts\generic-ansi-102.json"
Type: dirifempty; Name: "{app}\layouts"

[Run]
; ：全新安装前清空用户数据（升级时不执行，见 Check）。卸载全删、升级保留。
Filename: "{app}\MROToolkit.exe"; Description: "{cm:LaunchApp}"; Flags: postinstall skipifsilent nowait

[UninstallRun]

[Icons]
Name: "{group}\MROToolkit"; Filename: "{app}\MROToolkit.exe"; WorkingDir: "{app}"; 
Name: "{group}\使用前必看"; Filename: "{app}\用前必看.txt"; 
Name: "{group}\更新日志"; Filename: "{app}\更新日志.txt"; 
Name: "{group}\开源许可 (GPL-3.0)"; Filename: "{app}\LICENSE.txt"; 
Name: "{group}\{cm:UninstallProgram,MROToolkit}"; Filename: "{uninstallexe}"; 
Name: "{autodesktop}\MROToolkit"; Filename: "{app}\MROToolkit.exe"; WorkingDir: "{app}"; Tasks: desktopicon; 

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; 

[UninstallDelete]
Type: filesandordirs; Name: "{commonappdata}\MROToolkit\logs"; 
Type: dirifempty; Name: "{app}"; 
Type: filesandordirs; Name: "{app}"; 

[CustomMessages]
chinesesimplified.NameAndVersion=%1 版本 %2
chinesesimplified.AdditionalIcons=附加快捷方式：
chinesesimplified.CreateDesktopIcon=创建桌面快捷方式(&D)
chinesesimplified.CreateQuickLaunchIcon=创建快速启动栏快捷方式(&Q)
chinesesimplified.ProgramOnTheWeb=%1 网站
chinesesimplified.UninstallProgram=卸载 %1
chinesesimplified.LaunchProgram=运行 %1
chinesesimplified.AssocFileExtension=将 %2 文件扩展名与 %1 建立关联(&A)
chinesesimplified.AssocingFileExtension=正在将 %2 文件扩展名与 %1 建立关联...
chinesesimplified.AutoStartProgramGroupDescription=启动：
chinesesimplified.AutoStartProgram=自动启动 %1
chinesesimplified.AddonHostProgramNotFound=您选择的文件夹中无法找到 %1。%n%n您要继续吗？
english.NameAndVersion=%1 version %2
english.AdditionalIcons=Additional shortcuts:
english.CreateDesktopIcon=Create a &desktop shortcut
english.CreateQuickLaunchIcon=Create a &Quick Launch shortcut
english.ProgramOnTheWeb=%1 on the Web
english.UninstallProgram=Uninstall %1
english.LaunchProgram=Launch %1
english.AssocFileExtension=&Associate %1 with the %2 file extension
english.AssocingFileExtension=Associating %1 with the %2 file extension...
english.AutoStartProgramGroupDescription=Startup:
english.AutoStartProgram=Automatically start %1
english.AddonHostProgramNotFound=%1 could not be located in the folder you selected.%n%nDo you want to continue anyway?
chinesesimplified.LaunchApp=运行 MROToolkit
english.LaunchApp=Launch MROToolkit
chinesesimplified.RuntimeRequired=本程序需要 .NET 桌面运行时 10（x64），当前未安装。{break}{break}是否现在从 Microsoft 官方地址自动下载并安装？
english.RuntimeRequired=This app needs the .NET Desktop Runtime 10 (x64), which is not installed.{break}{break}Download and install it now from Microsoft?
chinesesimplified.RuntimeFailed=自动下载或安装 .NET 桌面运行时失败，无法继续。{break}{break}将打开官方下载页面，请手动安装后重新运行本安装程序。
english.RuntimeFailed=Automatic download/install of the .NET Desktop Runtime failed.{break}{break}The official download page will open; install it manually and run setup again.
chinesesimplified.RuntimeDeclined=缺少 .NET 桌面运行时 10（x64），安装无法继续。{break}{break}将打开官方下载页面。
english.RuntimeDeclined=.NET Desktop Runtime 10 (x64) is missing; setup cannot continue.{break}{break}The official download page will open.

[Languages]
; These files are stubs
; To achieve better results after recompilation, use the real language files
Name: "chinesesimplified"; MessagesFile: "compiler:Languages\ChineseSimplified.isl"; 
Name: "english"; MessagesFile: "compiler:Default.isl";
[Code]
// {cm:} 展开不递归处理 {break}，这里统一替换为真实换行。
function ExpandMsg(Const Name: String): String;
var
  S: String;
begin
  S := ExpandConstant('{cm:' + Name + '}');
  StringChange(S, '{break}', #13#10);
  Result := S;
end;

const
  // 与 [Setup] 的 AppId={{8F4E2C71-9B3A-4D6E-A1C2-7E5B9D0F3A64} 对应（Inno 的 {{ 转义为单个 {），
  // 卸载项键名 = <AppId>_is1。与主 iss install_script.iss 相同。
  LmAppIdKey = '{8F4E2C71-9B3A-4D6E-A1C2-7E5B9D0F3A64}_is1';
  Net10RuntimeUrl = 'https://aka.ms/dotnet/10.0/windowsdesktop-runtime-win-x64.exe';
  Net10DownloadPage = 'https://dotnet.microsoft.com/zh-cn/download/dotnet/10.0';

// .NET Desktop Runtime 10 (x64) presence check. Accept either the sharedfx
// registry key (written by the official installer) OR the shared framework
// directory on disk (manually deployed / zip-extracted runtimes do not write
// the key but still run the app).
function IsNetDesktop10Installed(): Boolean;
begin
  Result := RegKeyExists(HKLM, 'SOFTWARE\dotnet\Setup\InstalledVersions\x64\sharedfx\Microsoft.WindowsDesktop.App');
  if not Result then
    Result := DirExists(ExpandConstant('{commonpf64}\dotnet\shared\Microsoft.WindowsDesktop.App'));
  if not Result then
    Result := DirExists(ExpandConstant('{commonpf}\dotnet\shared\Microsoft.WindowsDesktop.App'));
end;

procedure OpenNet10DownloadPage();
var
  ErrCode: Integer;
begin
  ShellExec('open', Net10DownloadPage, '', '', SW_SHOWNORMAL, ewNoWait, ErrCode);
end;

// Download the latest 10.0.x desktop runtime (aka.ms short link) and install quietly.
function InstallNet10(): Boolean;
var
  TmpPath: String;
  ResultCode: Integer;
begin
  Result := False;
  DownloadTemporaryFile(Net10RuntimeUrl, 'net10-desktop-runtime.exe', '', nil);
  TmpPath := ExpandConstant('{tmp}\net10-desktop-runtime.exe');
  if not FileExists(TmpPath) then
    Exit;
  if not Exec(TmpPath, '/install /quiet /norestart', '', SW_HIDE, ewWaitUntilTerminated, ResultCode) then
    Exit;
  Result := (ResultCode = 0) and IsNetDesktop10Installed();
end;

// 判定"是否已安装过 L-Mechrevo"：读卸载注册项（不依赖任何路径常量）。
// 必须这样判：InitializeSetup 运行时安装目录还没确定，{app} 尚未初始化，
// 展开它会抛 "An attempt was made to expand the "app" constant before it was initialized."
// （ beta21.7 实测报错即由此而来）。AppId 复用上面的 LmAppIdKey。
function IsLmAlreadyInstalled(): Boolean;
begin
  Result :=
    RegKeyExists(HKLM, 'SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\' + LmAppIdKey) or
    RegKeyExists(HKLM, 'SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\' + LmAppIdKey) or
    RegKeyExists(HKCU, 'SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\' + LmAppIdKey);
end;

var
  GFreshInstall: Boolean;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usPostUninstall then
  begin
    // 升级时 Setup 会以静默方式调用旧卸载程序 —— 那种情况必须保留用户数据。
    // 只有用户手动卸载（非静默）才全删。
    if not UninstallSilent() then
    begin
      DelTree(ExpandConstant('{userappdata}\MechrevoLite'), True, True, True);
      DelTree(ExpandConstant('{userappdata}\MROToolkit'), True, True, True);
    end;
  end;
end;

function IsGcuServiceInstalled(): Boolean;
// ：本机是否已装 GCU 服务（只读服务注册表键； 不启动、不探测进程）。
begin
  // 两个服务名都要看：只装了 Bridge 的机器也算「已装 GCU」。
  Result := RegKeyExists(HKLM, 'SYSTEM\CurrentControlSet\Services\GCUService')
    or RegKeyExists(HKLM, 'SYSTEM\CurrentControlSet\Services\GCUBridge');
end;

function IsBaolongdaBoard(): Boolean;
// ：宝龙达模具（板号 MRID6 / MRID6-*）不用 GCU，也不走 EC 直控 —— 不提示、不改配置。
var
  Board: String;
begin
  Result := False;
  Board := '';
  RegQueryStringValue(HKLM, 'HARDWARE\DESCRIPTION\System\BIOS', 'BaseBoardProduct', Board);
  Board := Uppercase(Board);
  Result := (Board = 'MRID6') or (Copy(Board, 1, 6) = 'MRID6-');
end;

function HasExternalGcuPayload(): Boolean;
// 安装包同目录自带 GCU\ 或 GCU.7z ⇒ 安装时本来就会导入，不必再问。
begin
  Result := DirExists(ExpandConstant('{src}\GCU')) or FileExists(ExpandConstant('{src}\GCU.7z'));
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
// （本机）：本包不含 GCU 服务 ⇒ 只如实告知 + 问一句「是否导入 GCU」。
// 选「否」=> 不预写配置；主程序按「无 GCU 服务」自行默认 EC 直控。
// 已装 GCU 服务 / 宝龙达模具 / 同目录自带 GCU 包时，不问也不改配置。
// Result 一律保持 ''，两个选项都继续安装（ 绝不中止）。
var
  ResultCode: Integer;
begin
  Result := '';
  if (not IsGcuServiceInstalled()) and (not IsBaolongdaBoard()) and (not HasExternalGcuPayload()) then
  begin
    if MsgBox('本安装包不含 GCU 服务，主程序功能不受影响。' + #13#10 + #13#10 +
        '是否导入 GCU？' + #13#10 +
        '  · 是：继续安装，装好后打开 MROToolkit，点顶部「GCU」状态即可导入 GCU 包并安装；' + #13#10 +
        '  · 否：继续安装；没装 GCU 服务时主程序自动走 EC 直控（风扇 / 功耗 / 灯光走本机 EC，不依赖 GCU）。',
        mbConfirmation, MB_YESNO) = IDNO then
    begin
      // 这里不预写 config.json：主程序在「没有 GCU 服务 + 用户没选过控制方式」时本来就默认 EC 直控；
      // 预写会把「没选过」变成「选了 EC」，以后用户装回 GCU 也会被这条覆盖。
      Log('LM-GCU-IMPORT: 用户选择不导入 GCU => 由主程序按「无 GCU 服务」默认走 EC 直控');
    end
    else
      Log('LM-GCU-IMPORT: 用户选择导入 GCU => 安装继续，装好后在应用内导入');
  end;
  if not GFreshInstall then
    Exec(ExpandConstant('{sys}\taskkill.exe'), '/f /im L-Mechrevo.exe', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
end;

function InitializeSetup(): Boolean;
begin
  // ：旧版卸载项存在 = 覆盖升级 -> 保留用户数据；不存在 = 全新安装 -> 清残留使首次引导重现
  // 不能用 ExpandConstant('{app}...')：此刻 {app} 还没初始化，会抛内部错误。
  GFreshInstall := not IsLmAlreadyInstalled();
  Result := True;
  // .NET Desktop Runtime 10 (x64) is required; offer automatic install or open the download page.
  if not IsNetDesktop10Installed() then
  begin
    if MsgBox(ExpandMsg('RuntimeRequired'), mbConfirmation, MB_YESNO) = IDYES then
    begin
      if not InstallNet10() then
      begin
        MsgBox(ExpandMsg('RuntimeFailed'), mbError, MB_OK);
        OpenNet10DownloadPage();
        Result := False;
        Exit;
      end;
    end
    else
    begin
      MsgBox(ExpandMsg('RuntimeDeclined'), mbInformation, MB_OK);
      OpenNet10DownloadPage();
      Result := False;
      Exit;
    end;
  end;
end;

function GcuVariantName(Index: Integer): String;
begin
  case Index of
    0: Result := '30.7z';
    1: Result := '40.7z';
    2: Result := '50.7z';
  else
    Result := '';
  end;
end;

// 支持：同目录/GCU/payload、同目录/GCU、同目录/GCU.7z、GCU 内再套 GCU.7z、直接放变体 7z。
function FindGcuStagedFile(Root, Name: String): String;
var
  Candidates: array[0..7] of String;
  I: Integer;
begin
  Result := '';
  if (Root = '') or (Name = '') then Exit;
  Candidates[0] := AddBackslash(Root) + Name;
  Candidates[1] := AddBackslash(Root) + 'payload\' + Name;
  Candidates[2] := AddBackslash(Root) + 'GCU\' + Name;
  Candidates[3] := AddBackslash(Root) + 'GCU\payload\' + Name;
  Candidates[4] := AddBackslash(Root) + 'GCU\GCU\' + Name;
  Candidates[5] := AddBackslash(Root) + 'GCU\GCU\payload\' + Name;
  Candidates[6] := AddBackslash(Root) + 'payload\GCU\' + Name;
  Candidates[7] := AddBackslash(Root) + 'GCU\payload\GCU\' + Name;
  for I := 0 to 7 do
  begin
    if FileExists(Candidates[I]) then
    begin
      Result := Candidates[I];
      Exit;
    end;
  end;
end;

procedure InstallExternalGcuIfPresent();
var
  SourceArchive, SourceFolder, Staging, Root, NestedArchive, ExtractedDir, Src, Dest: String;
  SevenZip, Script, Params: String;
  I, Found, ResultCode: Integer;
begin
  SourceArchive := ExpandConstant('{src}\GCU.7z');
  SourceFolder := ExpandConstant('{src}\GCU');
  if not FileExists(SourceArchive) and not DirExists(SourceFolder) then
  begin
    // 同目录直接放 50.7z / 30.7z 也算外置包。
    Found := 0;
    for I := 0 to 2 do
      if FileExists(ExpandConstant('{src}\') + GcuVariantName(I)) then
        Found := 1;
    if Found = 0 then Exit;
  end;

  Staging := ExpandConstant('{tmp}\lm-external-gcu');
  DelTree(Staging, True, True, True);
  ForceDirectories(Staging + '\payload');
  SevenZip := ExpandConstant('{app}\7za.exe');
  if not FileExists(SevenZip) then
  begin
    Log('LM-GCU: 7za.exe 缺失，跳过外置 GCU 包');
    Exit;
  end;

  Root := '';
  if FileExists(SourceArchive) then
  begin
    ExtractedDir := ExpandConstant('{tmp}\lm-external-gcu-ext');
    DelTree(ExtractedDir, True, True, True);
    if not Exec(SevenZip, 'x -y -o"' + ExtractedDir + '" "' + SourceArchive + '"', '', SW_HIDE, ewWaitUntilTerminated, ResultCode) or (ResultCode <> 0) then
    begin
      Log('LM-GCU: 外置 GCU.7z 解压失败，跳过');
      Exit;
    end;
    Root := ExtractedDir;
  end
  else if DirExists(SourceFolder) then
  begin
    Root := SourceFolder;
    NestedArchive := AddBackslash(SourceFolder) + 'GCU.7z';
    if FileExists(NestedArchive) then
    begin
      ExtractedDir := ExpandConstant('{tmp}\lm-external-gcu-ext');
      DelTree(ExtractedDir, True, True, True);
      if Exec(SevenZip, 'x -y -o"' + ExtractedDir + '" "' + NestedArchive + '"', '', SW_HIDE, ewWaitUntilTerminated, ResultCode) and (ResultCode = 0) then
        Root := ExtractedDir
      else
        Log('LM-GCU: GCU\GCU.7z 解压失败，继续按目录查找');
    end;
  end
  else
    Root := ExpandConstant('{src}');

  Found := 0;
  for I := 0 to 2 do
  begin
    Src := FindGcuStagedFile(Root, GcuVariantName(I));
    if Src = '' then
      Src := FindGcuStagedFile(ExpandConstant('{src}'), GcuVariantName(I));
    if Src <> '' then
    begin
      Dest := Staging + '\payload\' + GcuVariantName(I);
      if CopyFile(Src, Dest, False) then
        Found := Found + 1;
    end;
  end;
  if Found = 0 then
  begin
    Log('LM-GCU: 外置目录没有 payload/变体 7z，跳过');
    Exit;
  end;
  Log('LM-GCU: 外置 GCU 包已识别 ' + IntToStr(Found) + ' 个变体');
  CopyFile(SevenZip, Staging + '\7za.exe', False);

  Script := ExpandConstant('{app}\GCU\Install-Gcu.ps1');
  if not FileExists(Script) then
  begin
    Log('LM-GCU: Install-Gcu.ps1 缺失，跳过');
    Exit;
  end;
  Params := '-NoProfile -ExecutionPolicy Bypass -File "' + Script + '"' +
    ' -StagingRoot "' + Staging + '"' +
    ' -TargetDir "' + ExpandConstant('{app}\GCU') + '"' +
    ' -Variant Auto -InstallerVersion "18.3"' +
    ' -LogDir "' + ExpandConstant('{commonappdata}\MROToolkit\logs') + '"' +
    ' -AppExe "' + ExpandConstant('{app}\MROToolkit.exe') + '"';
  if Exec(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'), Params, '', SW_HIDE, ewWaitUntilTerminated, ResultCode) then
    Log('LM-GCU: 外置 GCU 安装退出码=' + IntToStr(ResultCode))
  else
    Log('LM-GCU: 外置 GCU 安装启动失败');
end;

procedure EnsureUwacpiDriverInstalled(); forward;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then
  begin
    if not GFreshInstall and FileExists(ExpandConstant('{app}\L-Mechrevo.exe')) then
    begin
      DeleteFile(ExpandConstant('{app}\L-Mechrevo.exe'));
      DeleteFile(ExpandConstant('{group}\L-Mechrevo.lnk'));
      DeleteFile(ExpandConstant('{autodesktop}\L-Mechrevo.lnk'));
    end;
    // Keep the full setup log next to the app for troubleshooting.
    if CopyFile(ExpandConstant('{log}'), ExpandConstant('{app}\install.log'), False) then
      Log('LM-UPDATE: 安装日志已保存到 {app}\install.log')
    else
      Log('LM-UPDATE: 安装日志复制失败');
    InstallExternalGcuIfPresent();
    EnsureUwacpiDriverInstalled();
  end;
end;

// UWACPIDriver（EC 通道）确保安装
// 装机目录里带着驱动三件，但系统里可能根本没有这个设备/驱动（重装系统、卸载旧控制台、
// 控制台的卸载脚本会用 devcon 删掉 ACPI\INOU0000）。没驱动时 EC 读写全线失败，
// 所以安装阶段先探一次设备，打不开就导入驱动包，再让 PnP 重新枚举一次把设备节点找回来。
const
  ACPI_DEVICE_PATH   = '\\.\ACPIDriver';
  LM_INVALID_HANDLE  = -1;
  LM_GENERIC_RW      = $C0000000;
  LM_FILE_SHARE_RW   = 3;
  LM_OPEN_EXISTING   = 3;

function LmCreateFileW(FileName: String; DesiredAccess, ShareMode: LongWord;
  SecurityAttributes: Cardinal; CreationDisposition, FlagsAndAttributes: LongWord;
  TemplateFile: Cardinal): THandle;
  external 'CreateFileW@kernel32.dll stdcall';

function LmCloseHandle(Handle: THandle): Boolean;
  external 'CloseHandle@kernel32.dll stdcall';

function AcpiDriverAvailable(): Boolean;
var
  H: THandle;
begin
  H := LmCreateFileW(ACPI_DEVICE_PATH, LM_GENERIC_RW, LM_FILE_SHARE_RW, 0,
                     LM_OPEN_EXISTING, 0, 0);
  Result := (H <> 0) and (Integer(H) <> LM_INVALID_HANDLE);
  if Result then
    LmCloseHandle(H);
end;

procedure EnsureUwacpiDriverInstalled();
var
  InfPath: String;
  Rc: Integer;
begin
  if AcpiDriverAvailable() then
  begin
    Log('LM-DRV: ACPIDriver 已可用，跳过安装');
    Exit;
  end;
  InfPath := ExpandConstant('{app}\UWACPIDriver\UWACPIDriver.inf');
  if not FileExists(InfPath) then
  begin
    Log('LM-DRV: 缺少驱动安装文件，跳过：' + InfPath);
    Exit;
  end;
  if Exec(ExpandConstant('{sys}\pnputil.exe'),
          '/add-driver "' + InfPath + '" /install', '', SW_HIDE,
          ewWaitUntilTerminated, Rc) then
    Log('LM-DRV: pnputil /add-driver 退出码=' + IntToStr(Rc))
  else
    Log('LM-DRV: pnputil /add-driver 启动失败');
  if not AcpiDriverAvailable() then
  begin
    if Exec(ExpandConstant('{sys}\pnputil.exe'), '/scan-devices', '', SW_HIDE,
            ewWaitUntilTerminated, Rc) then
      Log('LM-DRV: pnputil /scan-devices 退出码=' + IntToStr(Rc))
    else
      Log('LM-DRV: pnputil /scan-devices 启动失败');
    Sleep(2000);
  end;
  if AcpiDriverAvailable() then
    Log('LM-DRV: 安装后 ACPIDriver 可用')
  else
    Log('LM-DRV: 安装后仍打不开设备（ACPI\INOU0000 可能未被枚举：重启后由程序自愈再试一次）');
end;
function NeedRestart(): Boolean;
begin
  Result := True;
end;
