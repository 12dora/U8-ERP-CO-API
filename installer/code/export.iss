{ 只安装 U8 连接服务时，在结果页导出连接文件，供另一台计算机上的 API 服务使用。 }

function AddFormEdit(Form: TSetupForm; var Top: Integer; const Text: String): TPasswordEdit;
var
  Caption: TNewStaticText;
begin
  Caption := TNewStaticText.Create(Form);
  Caption.Parent := Form;
  Caption.Left := ScaleX(16);
  Caption.Top := Top;
  Caption.Caption := Text;
  Top := Top + Caption.Height + ScaleY(GapSmall);
  Result := TPasswordEdit.Create(Form);
  Result.Parent := Form;
  Result.Password := True;
  Result.SetBounds(ScaleX(16), Top, Form.ClientWidth - ScaleX(32), Result.Height);
  Top := Top + Result.Height + ScaleY(GapField);
end;

{ 右下角的按钮，Index 从右往左数。 }
function AddFormButton(Form: TSetupForm; Index, ModalResult: Integer; const Caption: String): TNewButton;
begin
  Result := TNewButton.Create(Form);
  Result.Parent := Form;
  Result.SetBounds(Form.ClientWidth - ScaleX(16 + 88 * Index + 80), Form.ClientHeight - ScaleY(40), ScaleX(80), ScaleY(24));
  Result.Caption := Caption;
  Result.ModalResult := ModalResult;
end;

{ 返回 False 表示取消。口令为空时提醒一次。 }
function AskExportPassword(var Password: String): Boolean;
var
  Form: TSetupForm;
  First, Second: TPasswordEdit;
  Top: Integer;
begin
  Form := CreateCustomForm(ScaleX(400), ScaleY(180), False, False);
  try
    Form.Caption := '设置连接文件口令';
    Top := ScaleY(16);
    First := AddFormEdit(Form, Top, '口令（在其他计算机导入时使用）');
    Second := AddFormEdit(Form, Top, '再次输入口令');
    AddFormButton(Form, 1, mrOk, '确定').Default := True;
    AddFormButton(Form, 0, mrCancel, '取消').Cancel := True;
    Form.ActiveControl := First;
    Result := False;
    while not Result do begin
      if Form.ShowModal <> mrOk then Exit;
      if First.Text <> Second.Text then ErrorBox('两次输入的口令不一致。')
      else if First.Text <> '' then Result := True
      else Result := MsgBox('未设置口令时，任何取得此文件的人员均可访问本服务。是否继续？', mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES;
    end;
    Password := First.Text;
  finally
    Form.Free;
  end;
end;

{ 未填写目标计算机 IP 时询问一次。返回 False 表示取消。 }
function AskExportClient(var Client: String): Boolean;
var
  Form: TSetupForm;
  Edit: TPasswordEdit;
  Top: Integer;
begin
  Form := CreateCustomForm(ScaleX(400), ScaleY(130), False, False);
  try
    Form.Caption := '目标计算机地址';
    Top := ScaleY(16);
    Edit := AddFormEdit(Form, Top, '运行 API 服务或事件推送服务的计算机 IP 地址');
    Edit.Password := False;
    AddFormButton(Form, 1, mrOk, '确定').Default := True;
    AddFormButton(Form, 0, mrCancel, '取消').Cancel := True;
    Form.ActiveControl := Edit;
    Result := False;
    while not Result do begin
      if Form.ShowModal <> mrOk then Exit;
      Client := CommaList(Edit.Text);
      if Client = '' then ErrorBox('请填写目标计算机的 IP 地址。')
      else if BadValue(Client) then ErrorBox('所填内容不能包含引号，且不能以连字符开头。')
      else Result := True;
    end;
  finally
    Form.Free;
  end;
end;

procedure ExportConnection(Sender: TObject);
var
  FileName, Client, Password, PasswordFile, Params: String;
  R: TToolResult;
begin
  FileName := 'u8co.u8co-connect';
  if not GetSaveFileName('保存连接文件', FileName, ExpandConstant('{userdocs}'), '连接文件 (*.u8co-connect)|*.u8co-connect', 'u8co-connect') then Exit;
  Client := Opt.BridgeClients;
  if BadValue(FileName) or ((Client = '') and not AskExportClient(Client)) or not AskExportPassword(Password) then Exit;
  { 覆盖已有文件由保存对话框确认过。 }
  Params := Arg('OutFile', FileName) + Arg('ClientAddress', Client) + Arg('BridgeRoot', Opt.BridgeRoot) +
    Arg('BridgeServiceName', BridgeService) + Arg('Root', Opt.ApiRoot) + Arg('ServiceName', ApiService) + ' -Force';
  PasswordFile := '';
  TNewButton(Sender).Enabled := False;
  try
    if Password <> '' then begin
      PasswordFile := NewTempName;
      WriteProtected(PasswordFile, Password);
      Params := Params + Arg('PasswordFile', PasswordFile);
    end;
    R := RunScript('api\windows\export-connection.ps1', Params);
  finally
    if PasswordFile <> '' then DeleteFile(PasswordFile);
    TNewButton(Sender).Enabled := True;
  end;
  if R.Ok then
    MsgBox('已保存连接文件：' + #13#10 + FileName + #13#10#13#10 + '请使用安全方式传送，导入后删除。口令须另行告知。', mbInformation, MB_OK)
  else
    ErrorBox('连接文件导出失败：' + R.Text);
end;
