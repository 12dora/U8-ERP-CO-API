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
  if ApiSelected then begin
    StageFile('api\windows', 'ApiCommon.ps1');
    StageFile('api\windows', 'install-api.ps1');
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

{ 返回错误说明，没有问题为空串。 }
function SettingsProblem(Upto: Integer): String;
begin
  Result := '';
#ifndef Preview
  try
    StageKit;
    if BridgeSelected then Result := BridgeProblem(Upto);
    if (Result = '') and ApiSelected then Result := ApiProblem(Upto);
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
