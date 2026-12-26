{ 结果页：各服务的状态和地址、只显示一次的密钥、下一步。 }

var
  KeyEdit: TNewEdit;
  CopyButton: TNewButton;

procedure CopyKey(Sender: TObject);
begin
  WizardForm.ActiveControl := KeyEdit;
  KeyEdit.SelectAll;
  { WM_COPY }
  SendMessage(KeyEdit.Handle, $0301, 0, 0);
  CopyButton.Caption := '已复制';
end;

procedure OpenManager(Sender: TObject);
var
  Code: Integer;
  Params: String;
begin
  { 有服务没装好时先处理问题，不打开“开始使用”。 }
  if not StepsFailed then Params := '--guide ' + Opt.Service;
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
  else if BridgeSelected and not ApiSelected and not HasApi then
    Result := '下一步：导出连接文件，在另一台计算机上安装 API 服务时使用。文件含有连接密钥，请用安全的方式传送，导入后删除。'
  else if ApiIsNew then begin
    Result := '下一步：打开管理工具，按“开始使用”测试登录、读取一张单据并复制调用示例。';
    if KeyToken <> '' then Result := Result + '其中要填写上面的密钥。';
  end;
end;

function ResultText: String;
begin
  Result := OutcomeRow('U8 连接服务', BridgeOutcome) + OutcomeRow('API 服务', ApiOutcome);
  if KeyProblem <> '' then
    Result := Result + RtfRow(2, '注意', '没有创建调用方密钥：' + KeyProblem + #10 + '可以在管理工具中创建。');
  if Notes <> '' then Result := Result + RtfRow(2, '注意', Copy(Notes, 1, Length(Notes) - 1));
  if NextStepText <> '' then Result := Result + RtfLine(NextStepText);
end;

function AddKeyBox(Page: TNewNotebookPage; Left, Top, Width: Integer): Integer;
var
  Caption: TNewStaticText;
begin
  Caption := TNewStaticText.Create(WizardForm);
  Caption.Parent := Page;
  Caption.Left := Left;
  Caption.Top := Top;
  Caption.Caption := '调用方密钥“' + Opt.KeyName + '”只显示这一次，请立即保存：';
  Caption.Font.Style := [fsBold];
  Top := Top + Caption.Height + ScaleY(GapSmall);
  CopyButton := TNewButton.Create(WizardForm);
  CopyButton.Parent := Page;
  CopyButton.Caption := '复制';
  KeyEdit := TNewEdit.Create(WizardForm);
  KeyEdit.Parent := Page;
  KeyEdit.ReadOnly := True;
  KeyEdit.Text := KeyToken;
  KeyEdit.SetBounds(Left, Top, Width - ScaleX(83), KeyEdit.Height);
  CopyButton.SetBounds(Left + Width - ScaleX(75), Top, ScaleX(75), KeyEdit.Height);
  CopyButton.OnClick := @CopyKey;
  Result := Top + KeyEdit.Height + ScaleY(GapField);
end;

procedure AddPageButton(Page: TNewNotebookPage; Left, Top: Integer; const Caption: String; Click: TNotifyEvent);
var
  Button: TNewButton;
begin
  Button := TNewButton.Create(WizardForm);
  Button.Parent := Page;
  Button.Caption := Caption;
  Button.SetBounds(Left, Top, ScaleX(120), ScaleY(24));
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
  if KeyToken <> '' then Top := AddKeyBox(Page, Left, Top, Width);
  if WizardIsComponentSelected('manager') then begin
    AddPageButton(Page, Left, Bottom - ScaleY(24), '打开管理工具', @OpenManager);
    Left := Left + ScaleX(128);
  end;
  if BridgeOutcome.Done and not ApiSelected and not HasApi then begin
    AddPageButton(Page, Left, Bottom - ScaleY(24), '导出连接文件…', @ExportConnection);
    Left := Left + ScaleX(128);
  end;
  if Left > ScaleX(24) then Bottom := Bottom - ScaleY(36);
  Left := ScaleX(24);
  View := AddViewer(WizardForm, Page);
  View.SetBounds(Left, Top, Width, Bottom - Top);
  View.Color := Page.Color;
  View.RTFText := RtfDocument(ResultText);
end;
