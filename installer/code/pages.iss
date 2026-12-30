{ 向导页面。每页一组问题；已有设置的组件不再询问。 }

var
  ProgressPage: TOutputMarqueeProgressWizardPage;
  ModePage, CheckPage, RemotePage, U8Page, AccessPage, KeyPage: TWizardPage;
  UpdateRadio, ChangeRadio: TNewRadioButton;
  ComponentNote, U8HomeLabel, U8HomeStatus: TNewStaticText;
  U8HomeEdit: TNewEdit;
  U8HomeBrowse, U8HomeButton, ProblemButton: TNewButton;
  U8HomeShown, RestoreBridge: Boolean;
  CheckView: TRichEditViewer;
  ConnectEdit, ConnectPasswordEdit, BridgeUrlEdit, BridgeKeyEdit: TPasswordEdit;
  ConnectRadio, ManualRadio: TNewRadioButton;
  ConnectButton, BridgeKeyButton: TNewButton;
  U8ServerEdit, AccountsEdit, WritableEdit: TPasswordEdit;
  WritableCheck, KeyCheck: TNewCheckBox;
  LocalRadio, NetworkRadio, ReadRadio, WriteRadio, ManageRadio: TNewRadioButton;
  ClientsEdit, PfxEdit, PfxPasswordEdit, BridgeClientsEdit, KeyNameEdit, KeyAccountsEdit: TPasswordEdit;
  PfxButton: TNewButton;
  U8Variant, AccessVariant: Integer;

function Installed: Boolean;
begin
  Result := GetPreviousData('Service', '') <> '';
end;

{ 只读的长文字窗口。 }
procedure ShowText(const Title, Text: String);
var
  Form: TSetupForm;
  Memo: TNewMemo;
  Button: TNewButton;
begin
  Form := CreateCustomForm(ScaleX(560), ScaleY(400), False, False);
  try
    Form.Caption := Title;
    Memo := TNewMemo.Create(Form);
    Memo.Parent := Form;
    Memo.SetBounds(ScaleX(12), ScaleY(12), Form.ClientWidth - ScaleX(24), Form.ClientHeight - ScaleY(60));
    Memo.ReadOnly := True;
    Memo.ScrollBars := ssVertical;
    Memo.Text := Text;
    Button := TNewButton.Create(Form);
    Button.Parent := Form;
    Button.Caption := '关闭';
    Button.SetBounds(Form.ClientWidth - ScaleX(87), Form.ClientHeight - ScaleY(36), ScaleX(75), ScaleY(24));
    Button.ModalResult := mrOk;
    Button.Default := True;
    Button.Cancel := True;
    Form.ActiveControl := Button;
    Form.ShowModal;
  finally
    Form.Free;
  end;
end;

procedure ShowLicense(Sender: TObject);
var
  Text: AnsiString;
begin
  ExtractTemporaryFile('LICENSE.txt');
  LoadStringFromFile(ExpandConstant('{tmp}\LICENSE.txt'), Text);
  ShowText('Apache License 2.0', UTF8Decode(Text));
end;

procedure ShowProblems(Sender: TObject);
begin
  ShowText('组件问题', ProblemList(Probe));
end;

procedure BuildWelcome;
var
  Link: TNewStaticText;
begin
  Link := TNewStaticText.Create(WizardForm);
  Link.Parent := WizardForm.WelcomePage;
  Link.Left := WizardForm.WelcomeLabel2.Left;
  Link.Top := WizardForm.WelcomePage.Height - ScaleY(40);
  Link.Caption := '开源许可：Apache License 2.0';
  Link.Font.Color := $98522A;
  Link.Font.Style := [fsUnderline];
  Link.Cursor := crHand;
  Link.OnClick := @ShowLicense;
  WizardForm.WelcomeLabel2.Height := Link.Top - WizardForm.WelcomeLabel2.Top - ScaleY(8);
end;

procedure BuildModePage;
var
  Top: Integer;
begin
  ModePage := CreateCustomPage(wpWelcome, '已安装 {#AppTitle}', '选择要执行的操作。');
  Top := 0;
  UpdateRadio := AddRadio(ModePage, Top, '更新或修复', True);
  Top := Top + AddLabel(ModePage, ScaleX(Indent), Top, '重新安装现有组件的程序文件，版本 {#AppVersion}。设置、密钥和日志保持不变。').Height + ScaleY(GapField);
  ChangeRadio := AddRadio(ModePage, Top, '添加组件', False);
  AddLabel(ModePage, ScaleX(Indent), Top, '在更新的同时安装尚未安装的组件。');
end;

procedure RefreshComponents; forward;
function ProbeWithProgress: Boolean; forward;

procedure BrowseU8Home(Sender: TObject);
var
  Folder: String;
begin
  Folder := U8HomeEdit.Text;
  if BrowseForFolder('选择 U8 安装目录（须包含 EAI 文件夹）', Folder, False) then U8HomeEdit.Text := Folder;
end;

{ 目录改过以后，原来的检查结果不再算数。 }
procedure U8HomeChanged(Sender: TObject);
begin
  U8HomeField := TrimText(U8HomeEdit.Text);
  RefreshComponents;
end;

{ 用指定的目录立即重新检查本机环境。 }
procedure CheckU8Home(Sender: TObject);
var
  Folder, PreviousProbe, PreviousHome: String;
begin
  Folder := TrimText(U8HomeEdit.Text);
  if (Folder = '') or BadValue(Folder) then begin
    ErrorBox('请填写或选择 U8 安装目录。路径不能包含引号，且不能以连字符开头。');
    Exit;
  end;
  PreviousProbe := Probe;
  PreviousHome := Opt.U8Home;
  Opt.U8Home := Folder;
  if not ProbeWithProgress then begin
    Probe := PreviousProbe;
    Opt.U8Home := PreviousHome;
    Exit;
  end;
  { 没有认出时清空，之后的检查仍自动查找。 }
  Opt.U8Home := JsonText(Probe, 'u8_home');
  U8HomeCheckedText := Folder;
  RefreshComponents;
end;

function ComponentText(Top, Height: Integer): TNewStaticText;
begin
  Result := TNewStaticText.Create(WizardForm);
  Result.Parent := WizardForm.SelectComponentsPage;
  Result.SetBounds(WizardForm.ComponentsList.Left, Top, WizardForm.ComponentsList.Width, Height);
  Result.AutoSize := False;
  Result.WordWrap := True;
end;

function ComponentButton(const Caption: String; Left: Integer; Click: TNotifyEvent): TNewButton;
begin
  Result := TNewButton.Create(WizardForm);
  Result.Parent := WizardForm.SelectComponentsPage;
  Result.Caption := Caption;
  Result.SetBounds(Left, U8HomeEdit.Top, ScaleX(75), U8HomeEdit.Height);
  Result.OnClick := Click;
end;

{ 没有找到 U8 时，组件清单下面的一行：安装目录、浏览、检查，结果写在下方。 }
procedure BuildU8HomeRow(Top: Integer);
var
  List: TNewCheckListBox;
  Right: Integer;
begin
  List := WizardForm.ComponentsList;
  Right := List.Left + List.Width;
  U8HomeLabel := ComponentText(Top, ScaleY(17));
  U8HomeLabel.Caption := 'U8 安装目录';
  U8HomeEdit := TNewEdit.Create(WizardForm);
  U8HomeEdit.Parent := WizardForm.SelectComponentsPage;
  U8HomeEdit.SetBounds(List.Left, U8HomeLabel.Top + U8HomeLabel.Height + ScaleY(GapSmall),
    List.Width - 2 * ScaleX(75 + 8), U8HomeEdit.Height);
  U8HomeEdit.OnChange := @U8HomeChanged;
  U8HomeLabel.FocusControl := U8HomeEdit;
  U8HomeBrowse := ComponentButton('浏览', Right - ScaleX(75 + 8 + 75), @BrowseU8Home);
  U8HomeButton := ComponentButton('检查', Right - ScaleX(75), @CheckU8Home);
  U8HomeStatus := ComponentText(U8HomeEdit.Top + U8HomeEdit.Height + ScaleY(GapSmall), ScaleY(34));
end;

{ 组件页：不可用的组件停用并说明原因；已安装的组件保持选中。 }
procedure BuildComponentPage;
var
  List: TNewCheckListBox;
begin
  List := WizardForm.ComponentsList;
  WizardForm.TypesCombo.Visible := False;
  List.Top := WizardForm.TypesCombo.Top;
  List.Height := ScaleY(106);
  BuildU8HomeRow(List.Top + List.Height + ScaleY(GapField));
  ComponentNote := ComponentText(List.Top + List.Height + ScaleY(GapField), ScaleY(80));
end;

{ 安装目录一行的内容。 }
procedure RefreshU8Home;
var
  Reason: String;
begin
  if not HasBridge and not U8Available and not U8HomeShown then begin
    U8HomeShown := True;
    { 第一次显示时填入 U8HOME，现有的检查结果就是它的。 }
    U8HomeCheckedText := Opt.U8Home;
    U8HomeField := Opt.U8Home;
    U8HomeEdit.Text := Opt.U8Home;
  end;
  U8HomeLabel.Visible := U8HomeShown;
  U8HomeEdit.Visible := U8HomeShown;
  U8HomeBrowse.Visible := U8HomeShown;
  U8HomeButton.Visible := U8HomeShown;
  U8HomeStatus.Visible := U8HomeShown;
  if not U8HomeShown then Exit;
  U8HomeStatus.Font.Color := clWindowText;
  if U8HomeField <> U8HomeCheckedText then begin
    U8HomeStatus.Caption := '安装目录已修改，请单击「检查」。';
    Exit;
  end;
  if U8Available then begin
    U8HomeStatus.Font.Color := $107C10;
    U8HomeStatus.Caption := '已找到 U8，可以安装 U8 连接服务。';
    Exit;
  end;
  { 检查过或由 U8HOME 指定了目录时，说明这个目录缺什么。 }
  Reason := '';
  if U8HomeCheckedText <> '' then Reason := CheckText(Probe, 'u8_home');
  if Reason <> '' then
    U8HomeStatus.Font.Color := $1D2BC0
  else begin
    Reason := '本机未找到 U8，无法安装 U8 连接服务。请在 U8 应用服务器上安装；若 U8 安装于本机，请指定安装目录后单击「检查」。';
  end;
  U8HomeStatus.Caption := Reason;
end;

{ 说明文字接在清单或安装目录一行下面，高度随内容，不遮住页面底部的磁盘空间。 }
procedure PlaceComponentNote;
var
  List: TNewCheckListBox;
begin
  List := WizardForm.ComponentsList;
  ComponentNote.Top := List.Top + List.Height + ScaleY(GapField);
  if U8HomeShown then begin
    U8HomeStatus.AdjustHeight;
    ComponentNote.Top := U8HomeStatus.Top + U8HomeStatus.Height + ScaleY(GapSmall);
  end;
  ComponentNote.AdjustHeight;
end;

procedure SetComponent(Index: Integer; Present, Available: Boolean);
var
  List: TNewCheckListBox;
begin
  List := WizardForm.ComponentsList;
  if Present then begin
    List.Checked[Index] := True;
    List.ItemSubItem[Index] := '已安装';
  end else if not Available then begin
    List.Checked[Index] := False;
    List.ItemSubItem[Index] := '不可用';
  end else
    List.ItemSubItem[Index] := '';
  List.ItemEnabled[Index] := Available and not Present;
end;

procedure RefreshComponents;
var
  Note: String;
  Ticked: Boolean;
begin
  Ticked := False;
  if not HasBridge then Ticked := BridgeTick(WizardForm.ComponentsList.Checked[0], U8Available, RestoreBridge);
  SetComponent(0, HasBridge, U8Available);
  if Ticked then WizardForm.ComponentsList.Checked[0] := True;
  SetComponent(1, HasApi, ApiAvailable);
  SetComponent(2, HasEvents, ApiAvailable);
  SetComponent(3, FileExists(WizardDirValue + '\manager\u8co-manager.exe'), True);
  RefreshU8Home;
  Note := '';
  if not HasApi and not ApiAvailable then
    Note := '当前 Windows 版本不支持运行 API 服务和事件推送服务。请安装于其他 Windows 计算机，或使用 Docker。';
  ComponentNote.Caption := Note;
  PlaceComponentNote;
end;

procedure FillChecks;
var
  I, Color: Integer;
  Item, Id, State, Body, Name, Text: String;
begin
  Body := '';
  if PolicyBlocksScripts then
    Body := RtfRow(3, '未通过', '计算机策略禁止运行 PowerShell 脚本。请联系管理员调整组策略「启用脚本执行」。');
  I := 0;
  while True do begin
    Item := JsonRaw(Probe, 'checks.' + IntToStr(I));
    if Item = '' then Break;
    I := I + 1;
    Id := JsonText(Item, 'id');
    if not CheckApplies(Id) then Continue;
    State := CheckState(Id, JsonText(Item, 'state'));
    Color := 1;
    Name := '通过';
    if State = 'warn' then begin
      Color := 2;
      Name := '注意';
    end else if State <> 'ok' then begin
      Color := 3;
      Name := '未通过';
    end;
    Text := JsonText(Item, 'text');
    if (Id = 'signatures') and (ProblemCount(Probe) > 0) then
      Text := IntToStr(ProblemCount(Probe)) + ' 个功能的 U8 组件与接口程序不匹配，相关接口可能不可用。单击「查看」列出详情。';
    Body := Body + RtfRow(Color, Name, Text);
  end;
  CheckView.RTFText := RtfDocument(Body);
  ProblemButton.Visible := CheckApplies('signatures') and (ProblemCount(Probe) > 0);
end;

{ 在后台检查期间显示进度页。 }
function ProbeWithProgress: Boolean;
var
  Problem: String;
begin
  ProgressPage.SetText('正在检查本机环境', '');
  ProgressPage.Show;
  try
    Problem := RunProbe;
    if Problem = '' then ApplyProbe;
  finally
    ProgressPage.Hide;
  end;
  Result := ErrorBox(Problem);
end;

procedure RetryChecks(Sender: TObject);
begin
  if ProbeWithProgress then FillChecks;
end;

procedure BuildCheckPage;
var
  Button: TNewButton;
begin
  CheckPage := CreateCustomPage(wpSelectComponents, '环境检查', '未通过的项目须先处理；标为「注意」的项目不影响安装。');
  Button := TNewButton.Create(CheckPage);
  Button.Parent := CheckPage.Surface;
  Button.Caption := '重新检查';
  Button.SetBounds(0, CheckPage.SurfaceHeight - ScaleY(26), ScaleX(90), ScaleY(24));
  Button.OnClick := @RetryChecks;
  ProblemButton := TNewButton.Create(CheckPage);
  ProblemButton.Parent := CheckPage.Surface;
  ProblemButton.Caption := '查看';
  ProblemButton.SetBounds(Button.Width + ScaleX(8), Button.Top, ScaleX(75), Button.Height);
  ProblemButton.OnClick := @ShowProblems;
  CheckView := AddViewer(CheckPage, CheckPage.Surface);
  CheckView.SetBounds(0, 0, CheckPage.SurfaceWidth, Button.Top - ScaleY(8));
  CheckView.Color := CheckPage.SurfaceColor;
end;

procedure WritableClick(Sender: TObject);
begin
  WritableEdit.Enabled := WritableCheck.Checked;
end;

procedure BrowseBridgeKey(Sender: TObject);
var
  Name: String;
begin
  Name := BridgeKeyEdit.Text;
  if GetOpenFileName('选择连接密钥文件', Name, '', '密钥文件 (*.hex)|*.hex|所有文件 (*.*)|*.*', 'hex') then BridgeKeyEdit.Text := Name;
end;

{ 页面内容取决于所选组件。组件改变后清空重建，否则保留已填写的内容。返回是否需要重建。 }
function NeedRebuild(Page: TWizardPage; var Built: Integer; Variant: Integer): Boolean;
begin
  Result := Built <> Variant;
  if not Result then Exit;
  Built := Variant;
  while Page.Surface.ControlCount > 0 do Page.Surface.Controls[0].Free;
end;

procedure RemoteClick(Sender: TObject);
begin
  ConnectEdit.Enabled := ConnectRadio.Checked;
  ConnectButton.Enabled := ConnectRadio.Checked;
  ConnectPasswordEdit.Enabled := ConnectRadio.Checked;
  BridgeUrlEdit.Enabled := ManualRadio.Checked;
  BridgeKeyEdit.Enabled := ManualRadio.Checked;
  BridgeKeyButton.Enabled := ManualRadio.Checked;
end;

procedure BrowseConnect(Sender: TObject);
var
  Name: String;
begin
  Name := ConnectEdit.Text;
  if GetOpenFileName('选择连接文件', Name, '', '连接文件 (*.u8co-connect)|*.u8co-connect|所有文件 (*.*)|*.*', 'u8co-connect') then ConnectEdit.Text := Name;
end;

procedure BuildRemotePage;
var
  Top: Integer;
begin
  RemotePage := CreateCustomPage(CheckPage.ID, '连接 U8 连接服务', '本机服务须连接其他计算机上的 U8 连接服务。');
  Top := 0;
  ConnectRadio := AddRadio(RemotePage, Top, '使用连接文件（在 U8 连接服务所在的计算机上导出）', Opt.BridgeUrl = '');
  ConnectRadio.OnClick := @RemoteClick;
  ConnectEdit := AddEdit(RemotePage, ScaleX(Indent), Top, '连接文件', False);
  ConnectEdit.Text := Opt.ConnectFile;
  ConnectButton := AddBrowse(RemotePage, ConnectEdit, @BrowseConnect);
  ConnectPasswordEdit := AddEdit(RemotePage, ScaleX(Indent), Top, '连接文件口令（未设置口令时留空）', True);
  ManualRadio := AddRadio(RemotePage, Top, '手工填写', Opt.BridgeUrl <> '');
  ManualRadio.OnClick := @RemoteClick;
  BridgeUrlEdit := AddEdit(RemotePage, ScaleX(Indent), Top, '地址（例如 http://192.0.2.10:18089/u8co）', False);
  BridgeUrlEdit.Text := Opt.BridgeUrl;
  BridgeKeyEdit := AddEdit(RemotePage, ScaleX(Indent), Top, '连接密钥文件（secret.hex）', False);
  BridgeKeyEdit.Text := Opt.BridgeKeyFile;
  BridgeKeyButton := AddBrowse(RemotePage, BridgeKeyEdit, @BrowseBridgeKey);
  RemoteClick(nil);
end;

{ 本机的 API 服务已有连接时预先填好。 }
procedure ShowRemotePage;
begin
  if (Opt.BridgeUrl = '') or (BridgeUrlEdit.Text <> '') or (ConnectEdit.Text <> '') then Exit;
  BridgeUrlEdit.Text := Opt.BridgeUrl;
  BridgeKeyEdit.Text := Opt.BridgeKeyFile;
  ManualRadio.Checked := True;
end;

procedure BuildU8Page;
var
  Top, Variant: Integer;
begin
  Variant := 1;
  if RemoteBridge then Variant := 2;
  if not NeedRebuild(U8Page, U8Variant, Variant) then Exit;
  Top := 0;
  if not RemoteBridge then begin
    U8ServerEdit := AddEdit(U8Page, 0, Top, 'U8 应用服务器（计算机名或 IP 地址，与 U8 登录界面一致）', False);
    U8ServerEdit.Text := Opt.U8Server;
  end;
  AccountsEdit := AddEdit(U8Page, 0, Top, '允许访问的账套（账套号，多个用逗号分隔）', False);
  AccountsEdit.Text := Opt.Accounts;
  WritableCheck := AddCheck(U8Page, Top, '允许向部分账套写入数据（未选中时全部只读）', Opt.WritableAccounts <> '');
  WritableCheck.OnClick := @WritableClick;
  WritableEdit := AddEdit(U8Page, ScaleX(Indent), Top, '可写入的账套（建议先使用测试账套）', False);
  WritableEdit.Text := Opt.WritableAccounts;
  WritableClick(nil);
end;

procedure NetworkClick(Sender: TObject);
begin
  ClientsEdit.Enabled := NetworkRadio.Checked;
  PfxEdit.Enabled := NetworkRadio.Checked;
  PfxButton.Enabled := NetworkRadio.Checked;
  PfxPasswordEdit.Enabled := NetworkRadio.Checked;
end;

procedure BrowsePfx(Sender: TObject);
var
  Name: String;
begin
  Name := PfxEdit.Text;
  if GetOpenFileName('选择 HTTPS 证书', Name, '', 'PFX 证书 (*.pfx;*.p12)|*.pfx;*.p12|所有文件 (*.*)|*.*', 'pfx') then PfxEdit.Text := Name;
end;

procedure BuildAccessPage;
var
  Top, Variant: Integer;
  Text: String;
begin
  Variant := 1;
  if NewApi then Variant := 2
  else if LocalClients then Variant := 3;
  if not NeedRebuild(AccessPage, AccessVariant, Variant) then Exit;
  Top := 0;
  if not NewApi then begin
    Text := 'API 服务或事件推送服务所在计算机的 IP 地址（多个用逗号分隔；安装后连接 Linux 主机时可留空）';
    if LocalClients then Text := '其他需访问 U8 连接服务的计算机 IP 地址（多个用逗号分隔，无则留空）';
    BridgeClientsEdit := AddEdit(AccessPage, 0, Top, Text, False);
    BridgeClientsEdit.Text := Opt.BridgeClients;
    Exit;
  end;
  LocalRadio := AddRadio(AccessPage, Top, '仅允许本机访问', Opt.ApiClients = '');
  NetworkRadio := AddRadio(AccessPage, Top, '允许指定的计算机访问', Opt.ApiClients <> '');
  LocalRadio.OnClick := @NetworkClick;
  NetworkRadio.OnClick := @NetworkClick;
  Top := Top + ScaleY(GapSmall);
  ClientsEdit := AddEdit(AccessPage, ScaleX(Indent), Top, '允许访问的计算机（IP 地址，多个用逗号分隔）', False);
  ClientsEdit.Text := Opt.ApiClients;
  PfxEdit := AddEdit(AccessPage, ScaleX(Indent), Top, 'HTTPS 证书（PFX 文件）', False);
  PfxEdit.Text := Opt.Pfx;
  PfxButton := AddBrowse(AccessPage, PfxEdit, @BrowsePfx);
  PfxPasswordEdit := AddEdit(AccessPage, ScaleX(Indent), Top, '证书口令', True);
  NetworkClick(nil);
end;

procedure KeyClick(Sender: TObject);
begin
  KeyNameEdit.Enabled := KeyCheck.Checked;
  ReadRadio.Enabled := KeyCheck.Checked;
  WriteRadio.Enabled := KeyCheck.Checked;
  ManageRadio.Enabled := KeyCheck.Checked;
  KeyAccountsEdit.Enabled := KeyCheck.Checked;
end;

procedure BuildKeyPage;
var
  Top: Integer;
begin
  KeyPage := CreateCustomPage(AccessPage.ID, '调用方密钥', '业务系统凭密钥调用接口。每个系统使用各自的密钥。');
  Top := 0;
  KeyCheck := AddCheck(KeyPage, Top, '安装后创建第一个密钥', True);
  KeyCheck.OnClick := @KeyClick;
  Top := Top + ScaleY(GapSmall);
  KeyNameEdit := AddEdit(KeyPage, ScaleX(Indent), Top, '名称（调用系统的英文名：字母开头，可含数字、_、-）', False);
  KeyNameEdit.Text := Opt.KeyName;
  Top := Top + AddLabel(KeyPage, ScaleX(Indent), Top, '权限').Height + ScaleY(GapSmall);
  ReadRadio := AddRadio(KeyPage, Top, '只读', Opt.KeyPermissions = 'read');
  WriteRadio := AddRadio(KeyPage, Top, '读取和写入', InList('write', Opt.KeyPermissions) and not InList('mgmt', Opt.KeyPermissions));
  ManageRadio := AddRadio(KeyPage, Top, '读取、写入和管理', InList('mgmt', Opt.KeyPermissions));
  ReadRadio.Left := ScaleX(Indent);
  WriteRadio.Left := ScaleX(Indent);
  ManageRadio.Left := ScaleX(Indent);
  Top := Top + ScaleY(GapSmall);
  KeyAccountsEdit := AddEdit(KeyPage, ScaleX(Indent), Top, '账套（留空表示全部允许访问的账套）', False);
  if Opt.KeyAccounts <> 'all' then KeyAccountsEdit.Text := Opt.KeyAccounts;
end;

procedure BuildPages;
begin
  ProgressPage := CreateOutputMarqueeProgressPage('环境检查', '读取 Windows 和 U8 的信息。');
  BuildWelcome;
  BuildModePage;
  BuildComponentPage;
  BuildCheckPage;
  BuildRemotePage;
  U8Page := CreateCustomPage(RemotePage.ID, 'U8 与账套', '指定要连接的 U8 和允许访问的账套。');
  AccessPage := CreateCustomPage(U8Page.ID, '访问范围', '指定允许访问本机服务的计算机。');
  BuildKeyPage;
  BuildEventsPage(KeyPage.ID);
end;

{ ---- 各页「下一步」：把控件的值放进 Opt，再检查 ---- }

function LeaveRemotePage: Boolean;
begin
  Opt.ConnectFile := '';
  Opt.ConnectPassword := '';
  Opt.BridgeUrl := '';
  if ConnectRadio.Checked then begin
    Opt.ConnectFile := TrimText(ConnectEdit.Text);
    Opt.ConnectPassword := ConnectPasswordEdit.Text;
    if Opt.ConnectFile = '' then begin
      Result := ErrorBox('请选择连接文件。');
      Exit;
    end;
  end else begin
    Opt.BridgeUrl := RemoveBackslash(TrimText(BridgeUrlEdit.Text));
    Opt.BridgeKeyFile := TrimText(BridgeKeyEdit.Text);
  end;
  Result := ErrorBox(CheckValues) and ErrorBox(CheckRemoteOptions);
end;

function LeaveU8Page: Boolean;
begin
  if NewBridge then Opt.U8Server := TrimText(U8ServerEdit.Text);
  Opt.Accounts := AccountsEdit.Text;
  Opt.WritableAccounts := '';
  if WritableCheck.Checked then Opt.WritableAccounts := WritableEdit.Text;
  Result := ErrorBox(CheckU8Options) and ErrorBox(CheckValues);
end;

function LeaveAccessPage: Boolean;
begin
  if not NewApi then
    Opt.BridgeClients := BridgeClientsEdit.Text
  else begin
    Opt.ApiClients := '';
    Opt.Pfx := '';
    Opt.PfxPassword := '';
    if NetworkRadio.Checked then begin
      Opt.ApiClients := ClientsEdit.Text;
      Opt.Pfx := TrimText(PfxEdit.Text);
      Opt.PfxPassword := PfxPasswordEdit.Text;
      if CommaList(Opt.ApiClients) = '' then begin
        Result := ErrorBox('请填写允许访问的计算机。');
        Exit;
      end;
    end;
  end;
  Result := ErrorBox(CheckAccessOptions) and ErrorBox(CheckValues);
end;

function LeaveKeyPage: Boolean;
begin
  Opt.KeyName := '';
  Opt.KeyAccounts := KeyAccountsEdit.Text;
  Opt.KeyPermissions := 'read';
  if WriteRadio.Checked then Opt.KeyPermissions := 'read,write';
  if ManageRadio.Checked then Opt.KeyPermissions := 'read,write,mgmt';
  Result := True;
  if KeyCheck.Checked then begin
    Opt.KeyName := TrimText(KeyNameEdit.Text);
    if Opt.KeyName = '' then Result := ErrorBox('请填写密钥名称。');
  end;
  if Result then Result := ErrorBox(CheckKeyOptions) and ErrorBox(CheckValues);
end;

function LeaveCheckPage: Boolean;
var
  Text: String;
begin
  Result := not ChecksFailed(Text);
  if not Result then ErrorBox('请先处理未通过的项目，然后单击「重新检查」。');
end;

{ ---- 确认页 ---- }

function PermissionText: String;
begin
  Result := '只读';
  if InList('write', Opt.KeyPermissions) then Result := '读取和写入';
  if InList('mgmt', Opt.KeyPermissions) then Result := '读取、写入和管理';
end;

function KeepText(Fresh: Boolean): String;
begin
  if Fresh then Result := '新安装' else Result := '更新，保留现有设置';
end;

function AccountText: String;
begin
  Result := '未设置，安装后在管理工具中添加';
  if Opt.Accounts = '' then Exit;
  Result := Opt.Accounts + '（全部只读）';
  if Opt.WritableAccounts <> '' then begin
    Result := '可写入 ' + Opt.WritableAccounts;
    if ReadOnlyAccounts <> '' then Result := Result + '；只读 ' + ReadOnlyAccounts;
  end;
end;

function SummaryText(const Space, NewLine: String): String;
begin
  Result := '安装内容' + NewLine;
  if BridgeSelected then Result := Result + Space + 'U8 连接服务：' + KeepText(NewBridge) + NewLine;
  if ApiSelected then Result := Result + Space + 'API 服务：' + KeepText(NewApi) + NewLine;
  if EventsSelected then Result := Result + Space + '事件推送服务：' + KeepText(NewEvents) + NewLine;
  if WizardIsComponentSelected('manager') then Result := Result + Space + '管理工具' + NewLine;
  if NewBridge then Result := Result + NewLine + 'U8 应用服务器' + NewLine + Space + Opt.U8Server + NewLine;
  if RemoteBridge then Result := Result + NewLine + 'U8 连接服务的地址' + NewLine + Space + Opt.BridgeUrl + NewLine;
  if NeedAccounts then Result := Result + NewLine + '允许访问的账套' + NewLine + Space + AccountText + NewLine;
  if NewApi or NewBridge then begin
    Result := Result + NewLine + '允许访问的计算机' + NewLine + Space;
    if NewApi and (Opt.ApiClients <> '') then Result := Result + Opt.ApiClients + '（HTTPS）' + NewLine
    else if NewApi or (Opt.BridgeClients = '') then Result := Result + '仅允许本机' + NewLine
    else Result := Result + Opt.BridgeClients + NewLine;
  end;
  if NewApi and (Opt.KeyName <> '') then
    Result := Result + NewLine + '调用方密钥' + NewLine + Space + Opt.KeyName + '（' + PermissionText + '）' + NewLine;
  if NewEvents then
    Result := Result + NewLine + '事件推送' + NewLine + Space + '推送地址：' + PublicUrl(Opt.PushUrl) + NewLine +
      Space + '账套：' + PushedAccounts + NewLine;
end;
