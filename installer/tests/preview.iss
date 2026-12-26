#define At "@"
{ 只用于生成界面图片（tests/preview.sh）：示例数据代替脚本输出，每页等外部截图后自动点“下一步”。
  PREVIEWDIR：示例数据与信号文件所在目录。page.txt 出现表示页面已画好，删除它即继续。
  CHECKFOLDER：组件页截图后填入这个安装目录并点“检查”，再截一张；之后优先取名称带 -checked 的示例数据。
  EDITFOLDER：检查后把目录框改成它（不点“检查”），再截一张。 }

var
  PreviewShown, PreviewChecked, PreviewEdited: Boolean;

function SetTimer(Wnd, Id, Elapse, Callback: LongWord): LongWord; external 'SetTimer{#At}user32.dll stdcall';

function PreviewFile(const Name: String): String;
begin
  Result := ExpandConstant('{param:PREVIEWDIR}\') + Name;
end;

{ 有与场景同名的数据时优先，例如 probe-host-old.json。 }
function PreviewJson(const Name: String): String;
var
  Lines: TArrayOfString;
  Path: String;
  I: Integer;
begin
  Result := '';
  Path := PreviewFile(Name + '-' + ExpandConstant('{param:SCENE}') + '-checked.json');
  if not PreviewChecked or not FileExists(Path) then Path := PreviewFile(Name + '-' + ExpandConstant('{param:SCENE}') + '.json');
  if not FileExists(Path) then Path := PreviewFile(Name + '.json');
  if LoadStringsFromFile(Path, Lines) then
    for I := 0 to GetArrayLength(Lines) - 1 do Result := Result + Lines[I] + ' ';
end;

{ 组件页的控件定义在本文件之后，按类型和文字查找。 }
procedure PreviewFillFolder(const Folder: String);
var
  I: Integer;
  Page: TWinControl;
begin
  Page := WizardForm.SelectComponentsPage;
  for I := 0 to Page.ControlCount - 1 do
    if Page.Controls[I] is TNewEdit then TNewEdit(Page.Controls[I]).Text := Folder;
end;

procedure PreviewPressCheck;
var
  I: Integer;
  Page: TWinControl;
  Button: TNewButton;
begin
  Page := WizardForm.SelectComponentsPage;
  Button := nil;
  for I := 0 to Page.ControlCount - 1 do
    if Page.Controls[I] is TNewButton then
      if TNewButton(Page.Controls[I]).Caption = '检查' then Button := TNewButton(Page.Controls[I]);
  Button.OnClick(Button);
end;

{ 组件页上还没做的一步：先检查目录，再改目录框。返回是否做了一步。 }
function PreviewFolderStep: Boolean;
begin
  Result := False;
  if (WizardForm.CurPageID <> wpSelectComponents) or (ExpandConstant('{param:CHECKFOLDER}') = '') then Exit;
  if not PreviewChecked then begin
    PreviewChecked := True;
    PreviewFillFolder(ExpandConstant('{param:CHECKFOLDER}'));
    PreviewPressCheck;
  end else if not PreviewEdited and (ExpandConstant('{param:EDITFOLDER}') <> '') then begin
    PreviewEdited := True;
    PreviewFillFolder(ExpandConstant('{param:EDITFOLDER}'));
  end else
    Exit;
  Result := True;
end;

procedure PreviewTick(Wnd, Msg, Id, Time: LongWord);
var
  Name: String;
begin
  if FileExists(PreviewFile('page.txt')) then Exit;
  if not PreviewShown then begin
    PreviewShown := True;
    if IsUninstaller then SaveStringToFile(PreviewFile('page.txt'), 'uninstall', False)
    else begin
      Name := IntToStr(WizardForm.CurPageID);
      if PreviewEdited and (WizardForm.CurPageID = wpSelectComponents) then Name := Name + '-edited'
      else if PreviewChecked and (WizardForm.CurPageID = wpSelectComponents) then Name := Name + '-checked';
      SaveStringToFile(PreviewFile('page.txt'), Name, False);
    end;
    Exit;
  end;
  PreviewShown := False;
  if not IsUninstaller then
    if PreviewFolderStep then Exit;
  if not IsUninstaller and WizardForm.NextButton.Enabled then WizardForm.NextButton.OnClick(WizardForm.NextButton);
end;

procedure StartPreview;
begin
  SetTimer(0, 0, 900, CreateCallback(@PreviewTick));
end;
