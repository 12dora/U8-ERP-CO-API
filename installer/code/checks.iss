{ 本机环境。结果来自 u8co-bridge.exe --probe-host；这里只决定哪些项目与所选组件有关。 }

var
  Probe: String;
  HasBridge, HasApi, HasEvents: Boolean;
  { 连接文件中列出的账套。 }
  ConnectAccounts: String;
  { 从连接文件取出的密钥所在的临时文件。 }
  ConnectionKey: String;
  { 组件页目录框的内容，和当前检查结果对应的内容。没有显示目录框时都为空。 }
  U8HomeField, U8HomeCheckedText: String;

{ 事件推送服务与 API 服务用同一个运行环境，条件相同。 }
function ApiAvailable: Boolean;
begin
  Result := JsonTrue(Probe, 'api_service');
end;

function U8Available: Boolean;
begin
  Result := U8Usable(Probe, U8HomeField, U8HomeCheckedText);
end;

{ 检查程序本身需要 .NET Framework 4.8。它不能运行时由安装程序直接看注册表，一次列全缺少的部分。 }
function MissingRuntime: String;
var
  Version, Missing: String;
begin
  Missing := '';
  if not IsDotNetInstalled(net48, 0) then Missing := '.NET Framework 4.8';
  if not RegQueryStringValue(HKLM64, 'SOFTWARE\Microsoft\PowerShell\3\PowerShellEngine', 'PowerShellVersion', Version) then Version := '';
  if Copy(Version, 1, 3) <> '5.1' then begin
    if Missing <> '' then Missing := Missing + '、';
    Missing := Missing + 'Windows PowerShell 5.1（包含在 Windows Management Framework 5.1 中）';
  end;
  if Missing <> '' then
    Result := '本机缺少 ' + Missing + '。请从 Microsoft 网站下载安装，按提示重新启动计算机后再运行本安装程序。'
  else
    Result := '无法检查本机环境，请查看安装日志。';
end;

{ 已安装的桥实际使用的 U8 安装目录。 }
function InstalledU8Home: String;
var
  Text: AnsiString;
begin
  Result := '';
  if LoadStringFromFile(Opt.BridgeRoot + '\config.json', Text) then Result := ConfiguredU8Home(UTF8Decode(Text));
end;

{ 返回错误说明，成功为空串。 }
function RunProbe: String;
var
  Folder, Params: String;
  R: TToolResult;
begin
  Result := '';
#ifndef Preview
  ExtractTemporaryFile('u8co-bridge.exe');
#endif
  Params := '--probe-host --json';
  { U8HOME 或刚检查的目录优先；否则已安装的桥按它的设置检查。 }
  Folder := Opt.U8Home;
  if Folder = '' then Folder := InstalledU8Home;
  if BadValue(Folder) then RaiseException('U8HOME 含有不能使用的字符');
  if Folder <> '' then Params := '--probe-host --u8-home "' + RemoveBackslash(Folder) + '" --json';
  R := RunTool('probe-host', ExpandConstant('{tmp}\u8co-bridge.exe'), Params);
  Probe := R.Json;
  if JsonRaw(Probe, 'checks') <> '' then Exit;
  { 指定的目录不是带盘符的完整路径时，检查程序以退出码 1 结束，没有结果。 }
  if (Folder <> '') and (R.ExitCode = 1) then
    Result := '不能使用这个 U8 安装目录。请填写带盘符的完整路径，例如 C:\U8SOFT。'
  else
    Result := MissingRuntime;
end;

function BridgeSelected: Boolean;
begin
  Result := WizardIsComponentSelected('bridge');
end;

function ApiSelected: Boolean;
begin
  Result := WizardIsComponentSelected('api');
end;

function EventsSelected: Boolean;
begin
  Result := WizardIsComponentSelected('events');
end;

{ 从连接文件取出的密钥只在安装期间使用。 }
procedure DropConnectionKey;
begin
  if ConnectionKey <> '' then DeleteFile(ConnectionKey);
  ConnectionKey := '';
end;

{ 解开连接文件：地址和账套填入设置，密钥写进受保护的临时文件。返回错误说明。 }
function ReadConnection: String;
var
  R: TToolResult;
  I: Integer;
  Item, Accounts, SecretFile, PasswordFile, Params: String;
begin
  SecretFile := NewTempName;
  WriteProtected(SecretFile, '');
  Params := Arg('Path', Opt.ConnectFile) + Arg('SecretFile', SecretFile);
  PasswordFile := '';
  if Opt.ConnectPasswordFile <> '' then Params := Params + Arg('PasswordFile', Opt.ConnectPasswordFile)
  else if Opt.ConnectPassword <> '' then begin
    PasswordFile := NewTempName;
    WriteProtected(PasswordFile, Opt.ConnectPassword);
    Params := Params + Arg('PasswordFile', PasswordFile);
  end;
  try
    ExtractScript('read-connection.ps1');
    ExtractScript('ConnectionFile.ps1');
    ExtractScript('InstallCommon.ps1');
    R := RunScriptFile(ExpandConstant('{tmp}\read-connection.ps1'), Params);
  finally
    if PasswordFile <> '' then DeleteFile(PasswordFile);
  end;
  Result := R.Text;
  if not R.Ok then begin
    DeleteFile(SecretFile);
    Exit;
  end;
  Result := '';
  Opt.BridgeUrl := JsonText(R.Json, 'bridge_url');
  DropConnectionKey;
  ConnectionKey := SecretFile;
  Opt.BridgeKeyFile := SecretFile;
  Accounts := '';
  I := 0;
  while True do begin
    Item := JsonText(R.Json, 'accounts.' + IntToStr(I));
    if Item = '' then Break;
    Accounts := Accounts + Item + ',';
    I := I + 1;
  end;
  ConnectAccounts := CommaList(Accounts);
  if Opt.Accounts = '' then Opt.Accounts := ConnectAccounts;
end;

{ 有现成的设置就沿用，不再询问。 }
function BridgeConfigured: Boolean;
begin
  Result := FileExists(Opt.BridgeRoot + '\config.json');
end;

function ApiConfigured: Boolean;
begin
  Result := FileExists(Opt.ApiRoot + '\config\api.env');
end;

function EventsConfigured: Boolean;
begin
  Result := FileExists(Opt.EventsRoot + '\config\config.json');
end;

function NewBridge: Boolean;
begin
  Result := BridgeSelected and not BridgeConfigured;
end;

function NewApi: Boolean;
begin
  Result := ApiSelected and not ApiConfigured;
end;

function NewEvents: Boolean;
begin
  Result := EventsSelected and not EventsConfigured;
end;

{ 本机没有 U8 连接服务，API 服务或事件推送服务要连接另一台计算机。 }
function RemoteBridge: Boolean;
begin
  Result := (NewApi or NewEvents) and not BridgeSelected and not HasBridge;
end;

function NeedAccounts: Boolean;
begin
  Result := NewBridge or (NewApi and RemoteBridge);
end;

{ 本机有别的服务从 127.0.0.1 访问 U8 连接服务。 }
function LocalClients: Boolean;
begin
  Result := ApiSelected or HasApi or EventsSelected or HasEvents;
end;

{ 已安装的桥的设置里一个名单，逗号分隔。 }
function BridgeConfigList(const Name: String): String;
var
  Config: String;
  I: Integer;
begin
  Config := LoadJson(Opt.BridgeRoot + '\config.json');
  Result := '';
  I := 0;
  while JsonText(Config, Name + '.' + IntToStr(I)) <> '' do begin
    if I > 0 then Result := Result + ',';
    Result := Result + JsonText(Config, Name + '.' + IntToStr(I));
    I := I + 1;
  end;
end;

{ U8 连接服务看到的本机地址。 }
function LocalClient: String;
begin
  Result := PrefixClient(JsonText(LoadJson(Opt.BridgeRoot + '\config.json'), 'listenPrefix'));
end;

function LocalClientMissing: Boolean;
begin
  Result := LocalClientDenied(NewApi or NewEvents, BridgeSelected, BridgeConfigured, HasBridge, LocalClient, BridgeConfigList('allowedClients'));
end;

{ U8 连接服务允许访问的账套。Known 为 False 时名单不全，只供预填。 }
function BridgeAccounts(var Known: Boolean): String;
begin
  Known := True;
  if NewBridge then Result := Opt.Accounts
  else if not RemoteBridge then Result := BridgeConfigList('allowedAccounts')
  else if (Opt.ConnectFile <> '') and (ConnectAccounts <> '') then Result := ConnectAccounts
  else begin
    Known := False;
    Result := Opt.Accounts;
  end;
end;

{ 本机 API 服务的一项设置。 }
function ApiSetting(const Name: String): String;
var
  Lines: TArrayOfString;
  I: Integer;
begin
  Result := '';
  LoadStringsFromFile(Opt.ApiRoot + '\config\api.env', Lines);
  for I := 0 to GetArrayLength(Lines) - 1 do
    if Pos(Name + '=', Lines[I]) = 1 then Result := TrimText(Copy(Lines[I], Length(Name) + 2, Length(Lines[I])));
end;

{ 本机的 API 服务已连接另一台计算机上的 U8 连接服务时，缺省用同一个连接。 }
procedure UseApiConnection;
begin
  if HasBridge or not HasApi or (Opt.BridgeUrl <> '') or (Opt.ConnectFile <> '') then Exit;
  Opt.BridgeUrl := ApiSetting('U8CO_BRIDGE_URL');
  Opt.BridgeKeyFile := ApiSetting('U8CO_BRIDGE_SECRET_FILE');
end;

{ 只与 U8 连接服务有关的检查，在不安装它的计算机上不显示。 }
function CheckApplies(const Id: String): Boolean;
begin
  if InList(Id, 'windows,os64,dotnet,powershell') then Result := True
  else if InList(Id, 'port,existing') then Result := NewBridge
  else Result := BridgeSelected;
end;

{ API 服务自身不需要 .NET Framework 4.8，只安装它时不阻止。 }
function CheckState(const Id, State: String): String;
begin
  Result := State;
  if (Id = 'dotnet') and (State = 'fail') and not BridgeSelected then Result := 'warn';
end;

{ 与所选组件有关的检查里有没有未通过的；Text 为这些项目的说明。 }
function ChecksFailed(var Text: String): Boolean;
var
  I: Integer;
  Id: String;
begin
  Result := PolicyBlocksScripts;
  Text := '';
  if Result then Text := '计算机策略禁止运行 PowerShell 脚本。';
  I := 0;
  while JsonRaw(Probe, 'checks.' + IntToStr(I)) <> '' do begin
    Id := JsonText(Probe, 'checks.' + IntToStr(I) + '.id');
    if CheckApplies(Id) and (CheckState(Id, JsonText(Probe, 'checks.' + IntToStr(I) + '.state')) = 'fail') then begin
      Result := True;
      Text := Text + JsonText(Probe, 'checks.' + IntToStr(I) + '.text') + ' ';
    end;
    I := I + 1;
  end;
end;

{ 已登记的服务属于本套安装时，按更新处理。 }
function FindBridgeHere: Boolean;
var
  I: Integer;
  Item: String;
begin
  Result := False;
  I := 0;
  while True do begin
    Item := JsonRaw(Probe, 'installations.' + IntToStr(I));
    if Item = '' then Exit;
    if CompareText(RemoveBackslash(JsonText(Item, 'root')), Opt.BridgeRoot) = 0 then Result := True;
    I := I + 1;
  end;
end;

{ 未填写的设置用检查结果作缺省值。 }
procedure ApplyProbe;
begin
  HasBridge := FindBridgeHere;
  HasApi := FileExists(Opt.ApiRoot + '\app\u8co-api-service.exe');
  HasEvents := FileExists(Opt.EventsRoot + '\app\u8co-events-service.exe');
  UseApiConnection;
  if Opt.U8Server = '' then Opt.U8Server := JsonText(Probe, 'u8_server');
  if Opt.U8Home = '' then Opt.U8Home := JsonText(Probe, 'u8_home');
  if Opt.BridgePort = '' then Opt.BridgePort := JsonText(Probe, 'port');
end;

{ 各组设置的必填项。格式由脚本校验。返回错误说明，没有问题为空串。 }
function CheckComponents: String;
begin
  Result := '';
  if not BridgeSelected and not HasBridge and not LocalClients then
    Result := '请至少选择一个服务。'
  else if ApiSelected and not ApiAvailable then
    Result := '本机的 Windows 版本不能运行 API 服务。请把它安装在另一台 Windows 计算机上，或使用 Docker。'
  else if EventsSelected and not ApiAvailable then
    Result := '本机的 Windows 版本不能运行事件推送服务。请把它安装在另一台 Windows 计算机上，或使用 Docker。'
  else if BridgeSelected and not U8Available then
    Result := '本机没有找到 U8。U8 连接服务须安装在 U8 应用服务器上。';
end;

function CheckU8Options: String;
begin
  Result := '';
  Opt.Accounts := CommaList(Opt.Accounts);
  Opt.WritableAccounts := CommaList(Opt.WritableAccounts);
  if NewBridge and (Opt.U8Server = '') then Result := '请填写 U8 应用服务器。'
  else if NeedAccounts and (ListWithout(Opt.WritableAccounts, Opt.Accounts) <> '') then
    Result := '可写入的账套须同时列在允许访问的账套中：' + ListWithout(Opt.WritableAccounts, Opt.Accounts);
end;

{ 连接另一台计算机上的 U8 连接服务。给了连接文件时，地址和密钥都从中读取。 }
function CheckRemoteOptions: String;
begin
  Result := '';
  if not RemoteBridge then Exit;
  if (Opt.ConnectFile <> '') and not FileExists(Opt.ConnectFile) then Result := '找不到连接文件：' + Opt.ConnectFile
  else if Opt.ConnectFile <> '' then Result := ReadConnection
  else if Opt.BridgeUrl = '' then Result := '请填写 U8 连接服务的地址。'
  else if not FileExists(Opt.BridgeKeyFile) then Result := '请选择连接密钥文件。';
end;

function CheckAccessOptions: String;
begin
  Result := '';
  Opt.BridgeClients := CommaList(Opt.BridgeClients);
  Opt.ApiClients := CommaList(Opt.ApiClients);
  if NewBridge and not LocalClients and (Opt.BridgeClients = '') then
    Result := '请填写 API 服务或事件推送服务所在计算机的 IP 地址。'
  else if NewApi and (Opt.ApiClients <> '') and (Opt.Pfx = '') then
    Result := '允许其他计算机访问时，请选择 HTTPS 证书。'
  else if NewApi and (Opt.Pfx <> '') and not FileExists(Opt.Pfx) then
    Result := '找不到证书文件：' + Opt.Pfx
  else if (Opt.PfxPasswordFile <> '') and not FileExists(Opt.PfxPasswordFile) then
    Result := '找不到证书口令文件：' + Opt.PfxPasswordFile;
end;

{ 与 install-api.ps1 的 Assert-KeyParams 相同。 }
function KeyNameOk(const Name: String): Boolean;
var
  I: Integer;
  C: Char;
begin
  Result := (Length(Name) >= 1) and (Length(Name) <= 63);
  for I := 1 to Length(Name) do begin
    C := Name[I];
    if ((C >= 'a') and (C <= 'z')) or ((C >= 'A') and (C <= 'Z')) then Continue;
    if (I = 1) or not (((C >= '0') and (C <= '9')) or (C = '_') or (C = '-')) then Result := False;
  end;
end;

function CheckKeyOptions: String;
begin
  Result := '';
  Opt.KeyAccounts := CommaList(Opt.KeyAccounts);
  if Opt.KeyAccounts = '' then Opt.KeyAccounts := 'all';
  if (Opt.KeyName <> '') and not KeyNameOk(Opt.KeyName) then
    Result := '密钥名称必须以字母开头，只含字母、数字、下划线、连字符，最多 63 个字符。';
end;

{ 推送地址的格式由脚本校验。 }
function CheckEventsOptions: String;
var
  Accounts, Doc: String;
  Port: Integer;
  Known: Boolean;
begin
  Result := '';
  if not NewEvents then Exit;
  Port := StrToIntDef(Opt.EventsPort, 0);
  Accounts := BridgeAccounts(Known);
  if (Opt.EventsPort <> '') and ((Port < 1) or (Port > 65535)) then Result := '状态检查的端口须为 1 到 65535。'
  else if WizardSilent then begin
    if Opt.EventsSettingsFile = '' then Result := '安装事件推送服务须用 EVENTSSETTINGSFILE 指定推送设置文件。'
    else if not FileExists(Opt.EventsSettingsFile) then Result := '找不到推送设置文件：' + Opt.EventsSettingsFile
    else begin
      Doc := LoadJson(Opt.EventsSettingsFile);
      Accounts := ListWithout(SettingsAccounts(Doc), Accounts);
      if not HasAccountList(Doc) then Result := '推送设置文件不是有效的 JSON，或其中的 accounts 不是数组。'
      else if Known and (Accounts <> '') then Result := '推送设置文件中的账套不在 U8 连接服务允许访问的账套中：' + Accounts;
    end;
  end
  else if Opt.PushUrl = '' then Result := '请填写推送地址。'
  else Result := PushRowsProblem(Accounts, Known);
end;

function CheckValues: String;
begin
  Result := '';
  if BadValue(Opt.U8Server) or BadValue(Opt.BridgeUrl) or BadValue(Opt.BridgeKeyFile) or BadValue(Opt.ConnectFile) or BadValue(Opt.Accounts)
    or BadValue(Opt.WritableAccounts) or BadValue(Opt.BridgeClients) or BadValue(Opt.ApiClients) or BadValue(Opt.Pfx)
    or BadValue(Opt.KeyName) or BadValue(Opt.KeyAccounts) then
    Result := '填写的内容不能含引号，也不能以连字符开头。';
end;
