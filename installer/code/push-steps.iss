{ 调用事件推送服务的安装脚本和登录测试。口令和推送地址只经受保护的临时文件交给脚本，用后即删。 }

var
  { 登录测试只做一次：安装前能测的在页面上测，其余的在 U8 连接服务装好之后测。 }
  LoginsTested: Boolean;
  { 最近一次测试中没有登录成功的账套和原因。 }
  LoginFailures: String;

{ 首次安装的推送设置：页面上填写的，或无人值守时指定的文件。 }
function PushDocument: String;
begin
  if Opt.EventsSettingsFile = '' then Result := PushSettings(Opt.PushUrl)
  else Result := WithPushUrl(LoadJson(Opt.EventsSettingsFile), Opt.PushUrl);
end;

function RunWithPushSettings(const Script, Params: String): TToolResult;
var
  Path: String;
begin
  Path := NewTempName;
  WriteProtected(Path, PushDocument);
  try
    Result := RunScriptFile(Script, Params + Arg('SettingsFile', Path));
  finally
    DeleteFile(Path);
  end;
end;

{ 安装和核对设置用同一组参数。 }
function RunInstallEvents(const Script, Extra: String): TToolResult;
var
  Params: String;
begin
  Params := Arg('Root', Opt.EventsRoot) + Arg('ServiceName', EventsService);
  if not RemoteBridge then Params := Params + Arg('BridgeRoot', Opt.BridgeRoot) + Arg('BridgeServiceName', BridgeService)
  else Params := Params + Arg('BridgeRoot', 'none');
  if not NewEvents then begin
    Result := RunScriptFile(Script, Params + Extra);
    Exit;
  end;
  Params := Params + Arg('HealthPort', Opt.EventsPort);
  if RemoteBridge then
    Params := Params + Arg('BridgeUrl', Opt.BridgeUrl) + Arg('BridgeSecretFile', Opt.BridgeKeyFile);
  Result := RunWithPushSettings(Script, Params + Extra);
end;

{ 用本机已安装的 U8 连接服务逐个账套登录一次，结果写入 LoginFailures，每个账套一行。U8 连接服务还没装或在另一台计算机时不测。 }
procedure TestLogins;
var
  R: TToolResult;
  I: Integer;
  Item: String;
begin
  LoginFailures := '';
  if RemoteBridge or not FileExists(Opt.BridgeRoot + '\bin\u8co-bridge.exe') or not FileExists(Opt.BridgeRoot + '\config.json') then Exit;
  ExtractScript('check-logins.ps1');
  ExtractScript('InstallCommon.ps1');
  R := RunWithPushSettings(ExpandConstant('{tmp}\check-logins.ps1'), Arg('BridgeRoot', Opt.BridgeRoot));
  LoginsTested := True;
  if not R.Ok then LoginFailures := '测试没有完成：' + R.Text + #10;
  I := 0;
  while True do begin
    Item := JsonRaw(R.Json, 'failed.' + IntToStr(I));
    if Item = '' then Break;
    LoginFailures := LoginFailures + '账套 ' + JsonText(Item, 'acc') + '：' + JsonText(Item, 'message') + #10;
    I := I + 1;
  end;
end;
