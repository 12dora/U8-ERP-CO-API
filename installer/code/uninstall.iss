{ 卸载：先由脚本删除服务，再删除程序文件。设置和日志缺省保留，分别询问。 }

var
  RemoveConfig, RemoveLogs: Boolean;

function AddOption(Form: TSetupForm; Top: Integer; const Caption, Hint: String): TNewCheckBox;
var
  Text: TNewStaticText;
begin
  Result := TNewCheckBox.Create(Form);
  Result.Parent := Form;
  Result.SetBounds(ScaleX(16), Top, Form.ClientWidth - ScaleX(32), ScaleY(20));
  Result.Caption := Caption;
  Text := TNewStaticText.Create(Form);
  Text.Parent := Form;
  Text.AutoSize := False;
  Text.WordWrap := True;
  Text.SetBounds(ScaleX(34), Top + ScaleY(22), Form.ClientWidth - ScaleX(50), ScaleY(36));
  Text.Caption := Hint;
end;

function AskRemoval: Boolean;
var
  Form: TSetupForm;
  Title: TNewStaticText;
  Config, Logs: TNewCheckBox;
begin
  Form := CreateCustomForm(ScaleX(460), ScaleY(226), False, False);
  try
    Form.Caption := '卸载 ' + GetPreviousData('Title', '{#AppTitle}');
    Title := TNewStaticText.Create(Form);
    Title.Parent := Form;
    Title.Left := ScaleX(16);
    Title.Top := ScaleY(16);
    Title.Caption := '服务和程序将被删除，U8 不受影响。设置和日志默认保留。';
    Config := AddOption(Form, ScaleY(48), '同时删除设置和密钥', '所有调用方密钥、连接密钥和 HTTPS 证书将被删除，无法恢复。');
    Logs := AddOption(Form, ScaleY(110), '同时删除日志和统计', '操作审计记录将被删除，无法恢复。如需留存，请先另行备份。');
    AddFormButton(Form, 1, mrOk, '继续').Default := True;
    AddFormButton(Form, 0, mrCancel, '取消').Cancel := True;
    Result := Form.ShowModal = mrOk;
    RemoveConfig := Config.Checked;
    RemoveLogs := Logs.Checked;
  finally
    Form.Free;
  end;
end;

function InitializeUninstall: Boolean;
begin
  Result := True;
  RemoveConfig := ExpandConstant('{param:REMOVECONFIG|0}') = '1';
  RemoveLogs := ExpandConstant('{param:REMOVELOGS|0}') = '1';
#ifdef Preview
  StartPreview;
#endif
  if not UninstallSilent then Result := AskRemoval;
end;

{ 服务没有删掉就停下，程序文件留着，处理后可以再次卸载。 }
procedure RemoveService(const Name, Script, Params: String);
var
  R: TToolResult;
begin
  if not FileExists(ExpandConstant('{app}\') + Script) then Exit;
  UninstallProgressForm.StatusLabel.Caption := '正在删除' + Name + '…';
  R := RunScript(Script, Params);
  if R.Ok then Exit;
  SuppressibleMsgBox('没有删除' + Name + '，卸载已停止。' + #13#10#13#10 + R.Text, mbError, MB_OK, IDOK);
  Abort;
end;

procedure RemoveData(const Kind, Root, Service: String);
var
  Params: String;
  R: TToolResult;
begin
  if not DirExists(Root) or not (RemoveConfig or RemoveLogs) then Exit;
  Params := Arg('Kind', Kind) + Arg('Root', Root) + Arg('ServiceName', Service);
  if RemoveConfig then Params := Params + ' -Config';
  if RemoveLogs then Params := Params + ' -Logs';
  R := RunScript('installer\remove-data.ps1', Params);
  if not R.Ok then
    SuppressibleMsgBox('没有删除 ' + Root + ' 中的文件，请手工处理。' + #13#10#13#10 + R.Text, mbError, MB_OK, IDOK);
end;

procedure CurUninstallStepChanged(Step: TUninstallStep);
var
  Service, BridgeRoot, ApiRoot: String;
begin
  if Step <> usUninstall then Exit;
  Service := GetPreviousData('Service', '');
  BridgeRoot := GetPreviousData('BridgeRoot', '');
  ApiRoot := GetPreviousData('ApiRoot', '');
  if (Service = '') or (BridgeRoot = '') or (ApiRoot = '') then Exit;
  UninstallProgressForm.ProgressBar.Style := npbstMarquee;
  if GetPreviousData('Api', '') = '1' then
    RemoveService('API 服务', 'api\windows\uninstall-api.ps1',
      Arg('Root', ApiRoot) + Arg('ServiceName', Service + '-api') + Arg('BridgeRoot', BridgeRoot));
  if GetPreviousData('Bridge', '') = '1' then
    RemoveService('U8 连接服务', 'co\bridge\uninstall.ps1', Arg('Root', BridgeRoot) + Arg('ServiceName', Service));
  RemoveData('Api', ApiRoot, Service + '-api');
  RemoveData('Bridge', BridgeRoot, Service);
  UninstallProgressForm.ProgressBar.Style := npbstNormal;
end;
