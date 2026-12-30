{ 结果页：各服务的状态和地址、只显示一次的密钥、下一步。 }

var
  KeyEdit, PushSecretEdit: TNewEdit;
  KeyButton, PushSecretButton: TNewButton;

procedure CopySecret(Sender: TObject);
var
  Edit: TNewEdit;
begin
  Edit := KeyEdit;
  if Sender = PushSecretButton then Edit := PushSecretEdit;
  WizardForm.ActiveControl := Edit;
  Edit.SelectAll;
  { WM_COPY }
  SendMessage(Edit.Handle, $0301, 0, 0);
  TNewButton(Sender).Caption := '已复制';
end;

function HasManagerInstalled: Boolean;
begin
  Result := WizardIsComponentSelected('manager') or FileExists(ExpandConstant('{app}\manager\u8co-manager.exe'));
end;

procedure OpenManager(Sender: TObject);
var
  Code: Integer;
  Params: String;
begin
  Params := GetManagerParams('');
  { 有服务没装好时先处理问题，不打开“开始使用”；它也不适用于只有事件推送服务的计算机。 }
  if not StepsFailed and (BridgeSelected or HasBridge or ApiSelected or HasApi) then Params := Params + ' --guide';
  if not ShellExec('open', ExpandConstant('{app}\manager\u8co-manager.exe'), Params, ExpandConstant('{app}\manager'), SW_SHOWNORMAL, ewNoWait, Code) then
    ErrorBox('无法打开管理工具：' + SysErrorMessage(Code));
end;

procedure ConnectLinux(Sender: TObject);
var
  Code: Integer;
  Params, Client: String;
begin
  Params := GetManagerParams('') + ' --connect-linux';
  Client := FirstItem(Opt.BridgeClients);
  if Client <> '' then Params := Params + ' ' + Client;
  if not ShellExec('open', ExpandConstant('{app}\manager\u8co-manager.exe'), Params, ExpandConstant('{app}\manager'), SW_SHOWNORMAL, ewNoWait, Code) then
    ErrorBox('无法打开管理工具：' + SysErrorMessage(Code));
end;

function OutcomeRow(const Name: String; const Outcome: TOutcome): String;
var
  Text: String;
begin
  Result := '';
  if not Outcome.Planned then Exit;
  if Outcome.Done then begin
    Text := Name + '正在运行';
    if Outcome.Address <> '' then Text := Text + #10 + '地址：' + Outcome.Address;
    Result := RtfRow(1, '已安装', Text);
    Exit;
  end;
  Text := Name + #10 + Outcome.Text;
  if Outcome.LogFile <> '' then Text := Text + #10 + '日志：' + Outcome.LogFile;
  Result := RtfRow(3, '未完成', Text);
end;

function NextStepText: String;
begin
  Result := '';
  if StepsFailed then
    Result := '已复制的程序文件和已写入的设置会保留。处理上述问题后重新运行安装程序即可继续。' + #10 + '安装日志：' + ExpandConstant('{log}')
  else if BridgeSelected and not LocalClients then begin
    if HasManagerInstalled then
      Result := '下一步：在 Linux 主机上运行 install.sh，然后单击「连接 Linux 主机」生成授权码并在 Linux 主机上输入；或导出连接文件，用于在其他计算机上安装 API 服务或事件推送服务（文件包含连接密钥，请使用安全方式传送，导入后删除）。'
    else
      Result := '下一步：导出连接文件，用于在其他计算机上安装 API 服务或事件推送服务。文件包含连接密钥，请使用安全方式传送，导入后删除。';
  end
  else if ApiIsNew then begin
    Result := '下一步：打开管理工具，单击「开始使用」测试登录、读取一张单据并复制调用示例。';
    if KeyToken <> '' then Result := Result + '其中须填写上述调用方密钥。';
  end
  else if EventsIsNew then
    Result := '下一步：将签名密钥配置到接收方，然后在管理工具中发送测试事件。';
end;

function ResultText: String;
begin
  Result := OutcomeRow('U8 连接服务', BridgeOutcome) + OutcomeRow('API 服务', ApiOutcome) + OutcomeRow('事件推送服务', EventsOutcome);
  if (KeyProblem <> '') and (KeyToken = '') then
    Result := Result + RtfRow(2, '注意', '调用方密钥创建失败：' + KeyProblem + #10 + '可在管理工具中创建。')
  else if KeyProblem <> '' then
    Result := Result + RtfRow(2, '注意', KeyProblem);
  if Notes <> '' then Result := Result + RtfRow(2, '注意', Copy(Notes, 1, Length(Notes) - 1));
  if NextStepText <> '' then Result := Result + RtfLine(NextStepText);
end;

{ 标题、只读的密钥和「复制」按钮。Top 返回下一个控件的位置。 }
procedure AddSecretBox(Page: TNewNotebookPage; const Title, Secret: String; Left, Width: Integer; var Top: Integer; var Edit: TNewEdit; var Button: TNewButton);
var
  Caption: TNewStaticText;
begin
  Caption := TNewStaticText.Create(WizardForm);
  Caption.Parent := Page;
  Caption.Left := Left;
  Caption.Top := Top;
  Caption.Caption := Title;
  Caption.Font.Style := [fsBold];
  Top := Top + Caption.Height + ScaleY(GapSmall);
  Button := TNewButton.Create(WizardForm);
  Button.Parent := Page;
  Button.Caption := '复制';
  Edit := TNewEdit.Create(WizardForm);
  Edit.Parent := Page;
  Edit.ReadOnly := True;
  Edit.Text := Secret;
  Edit.SetBounds(Left, Top, Width - ScaleX(83), Edit.Height);
  Button.SetBounds(Left + Width - ScaleX(75), Top, ScaleX(75), Edit.Height);
  Button.OnClick := @CopySecret;
  Top := Top + Edit.Height + ScaleY(GapField);
end;

procedure AddPushSecret(Page: TNewNotebookPage; Left, Width: Integer; var Top: Integer);
var
  Hint: TNewStaticText;
begin
  AddSecretBox(Page, '事件推送的签名密钥，请配置到接收方：', PushSecret, Left, Width, Top, PushSecretEdit, PushSecretButton);
  Hint := TNewStaticText.Create(WizardForm);
  Hint.Parent := Page;
  Hint.AutoSize := False;
  Hint.WordWrap := True;
  Hint.SetBounds(Left, Top - ScaleY(GapField - GapSmall), Width, Hint.Height);
  Hint.Caption := '接收方使用该密钥验证事件来源。后续可由管理员在管理工具中查看。';
  Hint.AdjustHeight;
  Top := Hint.Top + Hint.Height + ScaleY(GapField);
end;

procedure AddPageButton(Page: TNewNotebookPage; Left, Top: Integer; const Caption: String; Click: TNotifyEvent);
var
  Button: TNewButton;
begin
  Button := TNewButton.Create(WizardForm);
  Button.Parent := Page;
  Button.Caption := Caption;
  Button.SetBounds(Left, Top, ScaleX(128), ScaleY(24));
  Button.OnClick := Click;
end;

procedure ShowResult;
var
  Page: TNewNotebookPage;
  View: TRichEditViewer;
  Left, Top, Width, Bottom: Integer;
begin
  Page := WizardForm.FinishedPage;
  Left := ScaleX(24);
  Width := Page.Width - Left * 2;
  WizardForm.WizardBitmapImage2.Visible := False;
  WizardForm.FinishedLabel.Visible := False;
  WizardForm.RunList.Visible := False;
  WizardForm.FinishedHeadingLabel.SetBounds(Left, ScaleY(20), Width, ScaleY(32));
  WizardForm.FinishedHeadingLabel.Caption := '安装完成';
  if StepsFailed then WizardForm.FinishedHeadingLabel.Caption := '安装未全部完成';
  Top := ScaleY(64);
  Bottom := Page.Height - ScaleY(16);
  if KeyToken <> '' then
    AddSecretBox(Page, '调用方密钥「' + Opt.KeyName + '」仅显示一次，请立即保存：', KeyToken, Left, Width, Top, KeyEdit, KeyButton);
  if PushSecret <> '' then AddPushSecret(Page, Left, Width, Top);
  if WizardIsComponentSelected('manager') then begin
    AddPageButton(Page, Left, Bottom - ScaleY(24), '打开管理工具', @OpenManager);
    Left := Left + ScaleX(136);
  end;
  if BridgeOutcome.Done and not ApiSelected and not HasApi then begin
    if HasManagerInstalled then begin
      AddPageButton(Page, Left, Bottom - ScaleY(24), '连接 Linux 主机', @ConnectLinux);
      Left := Left + ScaleX(136);
    end;
    AddPageButton(Page, Left, Bottom - ScaleY(24), '导出连接文件', @ExportConnection);
    Left := Left + ScaleX(136);
  end;
  if Left > ScaleX(24) then Bottom := Bottom - ScaleY(36);
  Left := ScaleX(24);
  View := AddViewer(WizardForm, Page);
  View.SetBounds(Left, Top, Width, Bottom - Top);
  View.Color := Page.Color;
  View.RTFText := RtfDocument(ResultText);
end;
