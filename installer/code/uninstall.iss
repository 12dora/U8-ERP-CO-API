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
  Text: String;
begin
  Form := CreateCustomForm(ScaleX(460), ScaleY(226), False, False);
  try
    Form.Caption := '卸载 ' + GetPreviousData('Title', '{#AppTitle}');
    Title := TNewStaticText.Create(Form);
    Title.Parent := Form;
    Title.Left := ScaleX(16);
    Title.Top := ScaleY(16);
    Title.Caption := '服务和程序将被删除，U8 不受影响。设置和日志默认保留。';
    Text := '所有调用方密钥、连接密钥和 HTTPS 证书将被删除，无法恢复。';
    if GetPreviousData('Events', '') = '1' then
      Text := '所有调用方密钥、连接密钥、HTTPS 证书，以及事件推送的设置和进度将被删除，无法恢复。';
    Config := AddOption(Form, ScaleY(48), '同时删除设置和密钥', Text);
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

{ 这一套安装装过的服务。Kind 是安装记录里的名称。 }
function Owned(const Kind: String): Boolean;
begin
  Result := GetPreviousData(Kind, '') = '1';
end;

{ 服务没有删掉就停下，程序文件留着，处理后可以再次卸载。 }
procedure RemoveService(const Kind, Name, Script, Service: String);
var
  R: TToolResult;
  Params: String;
begin
  if not Owned(Kind) or not FileExists(ExpandConstant('{app}\') + Script) then Exit;
  UninstallProgressForm.StatusLabel.Caption := '正在删除' + Name + '…';
  Params := Arg('Root', GetPreviousData(Kind + 'Root', '')) + Arg('ServiceName', Service);
  if Kind <> 'Bridge' then Params := Params + Arg('BridgeRoot', GetPreviousData('BridgeRoot', ''));
  R := RunScript(Script, Params);
  if R.Ok then Exit;
  SuppressibleMsgBox('没有删除' + Name + '，卸载已停止。' + #13#10#13#10 + R.Text, mbError, MB_OK, IDOK);
  Abort;
end;

{ 只删这一套安装装过的服务的文件：别的目录可能属于另一套。 }
procedure RemoveData(const Kind, Service: String);
var
  Root, Params: String;
  R: TToolResult;
begin
  Root := GetPreviousData(Kind + 'Root', '');
  if not Owned(Kind) or not DirExists(Root) or not (RemoveConfig or RemoveLogs) then Exit;
  Params := Arg('Kind', Kind) + Arg('Root', Root) + Arg('ServiceName', Service);
  if RemoveConfig then Params := Params + ' -Config';
  if RemoveLogs then Params := Params + ' -Logs';
  R := RunScript('installer\remove-data.ps1', Params);
  if not R.Ok then
    SuppressibleMsgBox('没有删除 ' + Root + ' 中的文件，请手工处理。' + #13#10#13#10 + R.Text, mbError, MB_OK, IDOK);
end;

procedure CurUninstallStepChanged(Step: TUninstallStep);
var
  Service: String;
begin
  if Step <> usUninstall then Exit;
  Service := GetPreviousData('Service', '');
  if Service = '' then Exit;
  UninstallProgressForm.ProgressBar.Style := npbstMarquee;
  RemoveService('Events', '事件推送服务', 'api\windows\uninstall-events.ps1', Service + '-events');
  RemoveService('Api', 'API 服务', 'api\windows\uninstall-api.ps1', Service + '-api');
  RemoveService('Bridge', 'U8 连接服务', 'co\bridge\uninstall.ps1', Service);
  RemoveData('Events', Service + '-events');
  RemoveData('Api', Service + '-api');
  RemoveData('Bridge', Service);
  UninstallProgressForm.ProgressBar.Style := npbstNormal;
end;
