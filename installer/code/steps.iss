{ 复制文件之后依次调用脚本。一个步骤失败，依赖它的后续步骤不再执行；已完成的保留。 }

const
  ExitStepFailed = 10;
  ExitNoKey = 13;
  { 设置按页面顺序填写。组参数时只带到某一页为止填过的设置，安装时带全部。 }
  UptoRemote = 1;
  UptoAccounts = 2;
  UptoAccess = 3;
  UptoKey = 4;
  UptoEvents = 5;

type
  TOutcome = record
    Planned, Done: Boolean;
    Text, LogFile, Address: String;
  end;

var
  BridgeOutcome, ApiOutcome, EventsOutcome: TOutcome;
  PushSecret, KeyToken, KeyProblem, Notes: String;
  ApiIsNew, EventsIsNew: Boolean;

procedure ShowStep(const Text: String);
begin
  WizardForm.StatusLabel.Caption := Text;
  WizardForm.FilenameLabel.Caption := '';
  WizardForm.ProgressGauge.Style := npbstMarquee;
  WizardForm.StatusLabel.Update;
  Log('步骤：' + Text);
end;

procedure AddWarnings(const Json: String);
var
  I: Integer;
  Text: String;
begin
  I := 0;
  while JsonRaw(Json, 'warnings.' + IntToStr(I)) <> '' do begin
    Text := JsonText(Json, 'warnings.' + IntToStr(I));
    Log('提示：' + Text);
    Notes := Notes + Text + #10;
    I := I + 1;
  end;
end;

procedure Finish(var Outcome: TOutcome; const R: TToolResult);
begin
  Outcome.Done := R.Ok;
  Outcome.Text := R.Text;
  Outcome.LogFile := R.LogFile;
end;

function SetAccess(const Params: String): TToolResult;
begin
  Result := RunScript('api\windows\set-access.ps1',
    Arg('BridgeRoot', Opt.BridgeRoot) + Arg('BridgeServiceName', BridgeService) +
    Arg('Root', Opt.ApiRoot) + Arg('ServiceName', ApiService) + Params);
end;

{ 本机的服务从 127.0.0.1 访问；都在另一台计算机时只放行填写的地址。 }
function BridgeClientList: String;
begin
  Result := Opt.BridgeClients;
  if (LocalClients or (Result = '')) and not InList('127.0.0.1', Result) then begin
    if Result <> '' then Result := ',' + Result;
    Result := '127.0.0.1' + Result;
  end;
end;

{ 安装和核对设置用同一组参数。 }
function BridgeParams(Upto: Integer): String;
var
  Clients: String;
begin
  Result := Arg('Root', Opt.BridgeRoot) + Arg('ServiceName', BridgeService);
  if not NewBridge then Exit;
  Clients := '127.0.0.1';
  if Upto >= UptoAccess then Clients := BridgeClientList;
  Result := Result + Arg('U8Server', Opt.U8Server) + Arg('AllowedClients', Clients) +
    Arg('Port', Opt.BridgePort) + Arg('U8Home', RemoveBackslash(Opt.U8Home));
end;

{ 先以空的账套名单安装，再一次写好账套和只读名单，中间没有账套可写的时刻。 }
procedure InstallBridge;
var
  Params: String;
  Fresh: Boolean;
  R: TToolResult;
begin
  Fresh := NewBridge;
  BridgeOutcome.Planned := True;
  ShowStep('正在安装 U8 连接服务…');
  R := RunScript('co\bridge\install.ps1', BridgeParams(UptoKey));
  if R.Ok then begin
    BridgeOutcome.Address := JsonText(R.Json, 'listen_prefix');
    StringChangeEx(BridgeOutcome.Address, '://+', '://' + ExpandConstant('{computername}'), True);
    BridgeOutcome.Address := RemoveBackslash(BridgeOutcome.Address);
    if Copy(BridgeOutcome.Address, Length(BridgeOutcome.Address), 1) = '/' then
      Delete(BridgeOutcome.Address, Length(BridgeOutcome.Address), 1);
    { 账套名单还没有写入，这一步对空名单的提示不必显示。 }
    if not Fresh then AddWarnings(R.Json);
  end;
  if R.Ok and Fresh and (Opt.Accounts <> '') then begin
    ShowStep('正在设置账套…');
    Params := ReadOnlyAccounts;
    if Params = '' then Params := 'none';
    R := SetAccess(Arg('Accounts', Opt.Accounts) + Arg('ReadOnlyAccounts', Params));
    if R.Ok then AddWarnings(R.Json)
    else R.Text := '服务已安装，但账套没有设置成功：' + R.Text;
  end;
  Finish(BridgeOutcome, R);
end;

{ 已有的 U8 连接服务原来只供其他计算机使用时，把本机加进允许的来源。开始安装前已经确认过。 }
function AllowLocalApi: TToolResult;
var
  Clients: String;
begin
  Result.Ok := True;
  if not LocalClientMissing then Exit;
  Clients := BridgeConfigList('allowedClients');
  if Clients <> '' then Clients := ',' + Clients;
  Clients := LocalClient + Clients;
  ShowStep('正在允许本机访问 U8 连接服务…');
  Result := SetAccess(Arg('BridgeClients', Clients));
end;

function ApiAccessParams: String;
begin
  Result := Arg('AllowedClients', Opt.ApiClients) + Arg('TlsPfx', Opt.Pfx);
  if Opt.ApiClients <> '' then Result := Result + Arg('ListenAddress', '0.0.0.0');
end;

function ApiKeyParams: String;
begin
  Result := Arg('KeyName', Opt.KeyName);
  if Opt.KeyName <> '' then
    Result := Result + Arg('KeyAccounts', Opt.KeyAccounts) + Arg('KeyPermissions', Opt.KeyPermissions);
end;

function ApiParams(Upto: Integer): String;
begin
  Result := Arg('Root', Opt.ApiRoot) + Arg('ServiceName', ApiService) + Arg('BridgeRoot', Opt.BridgeRoot);
  if not NewApi then Exit;
  Result := Result + Arg('Port', Opt.ApiPort);
  if RemoteBridge then
    Result := Result + Arg('BridgeUrl', Opt.BridgeUrl) + Arg('BridgeSecretFile', Opt.BridgeKeyFile);
  if RemoteBridge and (Upto >= UptoAccounts) then
    Result := Result + Arg('AllowedAccounts', Opt.Accounts) + Arg('ReadOnlyAccounts', ReadOnlyAccounts);
  if Upto >= UptoAccess then Result := Result + ApiAccessParams;
  if Upto >= UptoKey then Result := Result + ApiKeyParams;
end;

{ 证书口令只经受保护的临时文件交给脚本，用后即删。 }
function RunInstallApi(Params: String): TToolResult;
var
  PasswordFile: String;
begin
  PasswordFile := '';
  if NewApi and (Opt.Pfx <> '') then begin
    if Opt.PfxPasswordFile <> '' then Params := Params + Arg('TlsPfxPasswordFile', Opt.PfxPasswordFile)
    else if Opt.PfxPassword <> '' then begin
      PasswordFile := NewTempName;
      WriteProtected(PasswordFile, Opt.PfxPassword);
      Params := Params + Arg('TlsPfxPasswordFile', PasswordFile);
    end;
  end;
  try
    Result := RunScript('api\windows\install-api.ps1', Params);
  finally
    Opt.PfxPassword := '';
    if PasswordFile <> '' then DeleteFile(PasswordFile);
  end;
end;

{ 无人值守安装时密钥只写进指定的文件。 }
procedure TakeKey(const Json: String);
begin
  KeyToken := JsonText(Json, 'token');
  KeyProblem := JsonText(Json, 'key_error.message');
  if (KeyToken = '') or (Opt.KeyOutFile = '') then Exit;
  try
    WriteProtected(Opt.KeyOutFile, KeyToken);
  except
    KeyProblem := '密钥已创建，但没有写入文件。请在管理工具中重新生成。' + GetExceptionMessage;
  end;
end;

procedure InstallApi;
var
  R: TToolResult;
begin
  ApiOutcome.Planned := True;
  ApiIsNew := NewApi;
  if BridgeOutcome.Planned and not BridgeOutcome.Done and NewApi then begin
    ApiOutcome.Text := '未安装：须先完成 U8 连接服务的安装。';
    Exit;
  end;
  R := AllowLocalApi;
  if R.Ok then begin
    ShowStep('正在安装 API 服务，可能需要几分钟…');
    R := RunInstallApi(ApiParams(UptoKey));
    ApiOutcome.Address := JsonText(R.Json, 'url');
    if R.Ok then begin
      AddWarnings(R.Json);
      TakeKey(R.Json);
    end;
  end;
  Finish(ApiOutcome, R);
end;

{ 登录不成功不妨碍安装：可能只是 U8 暂时不能登录，口令以后也能改。 }
procedure NoteLoginProblems;
begin
  if not EventsIsNew then Exit;
  if not LoginsTested then begin
    ShowStep('正在用填写的操作员测试登录…');
    TestLogins;
  end;
  if LoginFailures = '' then Exit;
  Log('事件推送的操作员没有登录成功：' + LoginFailures);
  Notes := Notes + '事件推送的操作员没有登录成功，请在管理工具中修改：' + #10 + LoginFailures;
end;

procedure InstallEvents;
var
  R: TToolResult;
  Extra: String;
begin
  EventsOutcome.Planned := True;
  EventsIsNew := NewEvents;
  if BridgeOutcome.Planned and not BridgeOutcome.Done and EventsIsNew then begin
    EventsOutcome.Text := '未安装：须先完成 U8 连接服务的安装。';
    Exit;
  end;
  NoteLoginProblems;
  ShowStep('正在安装事件推送服务，可能需要几分钟…');
  Extra := '';
  if Opt.AllowLocal then Extra := ' -AllowLocalClient';
  R := RunInstallEvents(ExpandConstant('{app}\api\windows\install-events.ps1'), Extra);
  if R.Ok then begin
    AddWarnings(R.Json);
    PushSecret := JsonText(R.Json, 'push_secret');
  end;
  Finish(EventsOutcome, R);
end;

procedure RunSteps;
begin
  try
    if BridgeSelected then InstallBridge;
    if ApiSelected then InstallApi;
    if EventsSelected then InstallEvents;
  except
    { 复制已完成，意外错误同样在结果页说明，不让安装程序中断。 }
    Notes := Notes + GetExceptionMessage + #10;
    Log('意外错误：' + GetExceptionMessage);
  end;
  DropConnectionKey;
  WizardForm.ProgressGauge.Style := npbstNormal;
end;

function StepsFailed: Boolean;
begin
  Result := (BridgeOutcome.Planned and not BridgeOutcome.Done) or (ApiOutcome.Planned and not ApiOutcome.Done)
    or (ApiSelected and not ApiOutcome.Planned) or (EventsSelected and not EventsOutcome.Done);
end;

function StepsExitCode: Integer;
begin
  Result := 0;
  if StepsFailed then Result := ExitStepFailed
  else if KeyProblem <> '' then Result := ExitNoKey;
end;
