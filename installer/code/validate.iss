{ 复制文件之前用安装脚本的 -ValidateOnly 核对设置，规则只在脚本里。脚本先解到临时目录，按安装目录的结构摆放。 }

var
  ValidatePage: TOutputMarqueeProgressWizardPage;

procedure BuildValidatePage;
begin
  ValidatePage := CreateOutputMarqueeProgressPage('核对设置', '确认填写的内容可以用于安装。');
end;

function KitPath(const Name: String): String;
begin
  Result := ExpandConstant('{tmp}\kit\') + Name;
end;

procedure StageFile(const Dir, Name: String);
begin
  ExtractTemporaryFile(Name);
  ForceDirectories(KitPath(Dir));
  if not FileCopy(ExpandConstant('{tmp}\') + Name, KitPath(Dir + '\' + Name), False) then
    RaiseException('无法准备核对设置所需的文件：' + Name);
end;

procedure StageKit;
begin
  StageFile('co', 'SafePath.ps1');
  StageFile('co', 'InstallCommon.ps1');
  if BridgeSelected then begin
    StageFile('co\bridge', 'install.ps1');
    StageFile('co\bridge\out', 'u8co-bridge.exe');
    StageFile('co\bridge\out', 'u8co-bridge.exe.config');
  end;
  if ApiSelected or EventsSelected then StageFile('api\windows', 'ServiceCommon.ps1');
  if ApiSelected then begin
    StageFile('api\windows', 'ApiCommon.ps1');
    StageFile('api\windows', 'install-api.ps1');
  end;
  if EventsSelected then begin
    StageFile('api\windows', 'EventsCommon.ps1');
    StageFile('api\windows', 'EventsSettings.ps1');
    StageFile('api\windows', 'install-events.ps1');
  end;
end;

{ 脚本的提示里是参数名，换成页面上的叫法。 }
function PageWords(const Text: String): String;
begin
  Result := Text;
  StringChangeEx(Result, '-U8Server', 'U8 应用服务器', True);
  StringChangeEx(Result, '-AllowedClients', '允许访问的计算机', True);
  StringChangeEx(Result, '-AllowedAccounts', '允许访问的账套', True);
  StringChangeEx(Result, '-ReadOnlyAccounts', '只读账套', True);
  StringChangeEx(Result, '-KeyAccounts', '密钥的账套', True);
  StringChangeEx(Result, '-PushUrl', '推送地址', True);
  StringChangeEx(Result, '-HealthPort', '状态检查的端口', True);
  StringChangeEx(Result, '-BridgeUrl', 'U8 连接服务的地址', True);
  StringChangeEx(Result, '-BridgeSecretFile', '连接密钥文件', True);
end;

function CheckByScript(const Service, Script, Params: String): String;
var
  R: TToolResult;
begin
  Result := '';
  R := RunScriptFile(KitPath(Script), Params + ' -ValidateOnly');
  if not R.Ok then Result := Service + '：' + PageWords(R.Text);
end;

function BridgeProblem(Upto: Integer): String;
var
  Params: String;
begin
  Params := BridgeParams(Upto);
  { 安装时账套另由 set-access.ps1 写入，这里一并核对。 }
  if NewBridge then Params := Params + Arg('AllowedAccounts', Opt.Accounts);
  Result := CheckByScript('U8 连接服务', 'co\bridge\install.ps1', Params);
end;

function ApiProblem(Upto: Integer): String;
var
  Params: String;
begin
  Params := ApiParams(Upto);
  if NewApi and NewBridge then Params := Params + ' -BridgeLater';
  Result := CheckByScript('API 服务', 'api\windows\install-api.ps1', Params);
end;

function EventsProblem: String;
var
  R: TToolResult;
  Extra: String;
begin
  Result := '';
  Extra := ' -ValidateOnly';
  if NewEvents and NewBridge then Extra := Extra + ' -BridgeLater';
  R := RunInstallEvents(KitPath('api\windows\install-events.ps1'), Extra);
  if not R.Ok then Result := '事件推送服务：' + PageWords(R.Text);
end;

function ServicePlace(const Name, Root, Port: String; DefaultPort: Integer; Fresh: Boolean): TServicePlace;
begin
  Result.Name := Name;
  Result.Root := Root;
  Result.Port := StrToIntDef(Port, DefaultPort);
  Result.Fresh := Fresh;
end;

{ 三项服务之间的目录和端口；端口被其他程序占用由脚本核对。 }
function ServicesProblem(Upto: Integer): String;
var
  Places: TServicePlaces;
begin
  SetArrayLength(Places, 3);
  Places[0] := ServicePlace('U8 连接服务', Opt.BridgeRoot, Opt.BridgePort, DefaultBridgePort, NewBridge);
  Places[1] := ServicePlace('API 服务', Opt.ApiRoot, Opt.ApiPort, DefaultApiPort, NewApi);
  Places[2] := ServicePlace('事件推送服务', Opt.EventsRoot, Opt.EventsPort, DefaultEventsPort, NewEvents);
  if Upto < UptoEvents then Places[2].Port := 0;
  Result := PlacesProblem(Places);
end;

{ 返回错误说明，没有问题为空串。 }
function SettingsProblem(Upto: Integer): String;
begin
  Result := '';
#ifndef Preview
  try
    StageKit;
    Result := ServicesProblem(Upto);
    if (Result = '') and BridgeSelected then Result := BridgeProblem(Upto);
    if (Result = '') and ApiSelected then Result := ApiProblem(Upto);
    if (Result = '') and EventsSelected and ((Upto >= UptoEvents) or not NewEvents) then Result := EventsProblem;
  except
    Result := GetExceptionMessage;
  end;
#endif
end;

{ 页面自身的检查通过后再交给脚本核对，期间显示进度页。 }
function ValidateAfter(PageOk: Boolean; Upto: Integer): Boolean;
var
  Problem: String;
begin
  Result := PageOk;
  if not Result then Exit;
  ValidatePage.SetText('正在核对设置…', '');
  ValidatePage.Show;
  try
    Problem := SettingsProblem(Upto);
  finally
    ValidatePage.Hide;
  end;
  Result := ErrorBox(Problem);
end;

{ API 服务或事件推送服务需要本机访问 U8 连接服务时确认一次。返回 False 时留在本页。 }
function ConfirmLocalClient: Boolean;
begin
  if LocalClientMissing and not Opt.AllowLocal then
    Opt.AllowLocal := MsgBox('U8 连接服务目前不允许本机访问。安装时将把本机加入允许访问的计算机，并重新启动 U8 连接服务。是否继续？',
      mbConfirmation, MB_YESNO) = IDYES;
  Result := Opt.AllowLocal or not LocalClientMissing;
end;

{ 测试登录，有账套没有成功时确认是否继续。返回 False 时留在本页。 }
function ConfirmLogins: Boolean;
begin
  ValidatePage.SetText('正在用填写的操作员测试登录…', '');
  ValidatePage.Show;
  try
    TestLogins;
  finally
    ValidatePage.Hide;
  end;
  Result := LoginFailures = '';
  if not Result then
    Result := MsgBox('下列账套没有登录成功：' + #13#10#13#10 + LoginFailures + #13#10 + '仍要继续吗？', mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES;
end;
