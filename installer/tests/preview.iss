#define At "@"
{ 只用于生成界面图片（tests/preview.sh）：示例数据代替脚本输出，每页等外部截图后自动点“下一步”。
  PREVIEWDIR：示例数据与信号文件所在目录。page.txt 出现表示页面已画好，删除它即继续。 }

var
  PreviewShown: Boolean;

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
  Path := PreviewFile(Name + '-' + ExpandConstant('{param:SCENE}') + '.json');
  if not FileExists(Path) then Path := PreviewFile(Name + '.json');
  if LoadStringsFromFile(Path, Lines) then
    for I := 0 to GetArrayLength(Lines) - 1 do Result := Result + Lines[I] + ' ';
end;

procedure PreviewTick(Wnd, Msg, Id, Time: LongWord);
begin
  if FileExists(PreviewFile('page.txt')) then Exit;
  if not PreviewShown then begin
    PreviewShown := True;
    if IsUninstaller then SaveStringToFile(PreviewFile('page.txt'), 'uninstall', False)
    else SaveStringToFile(PreviewFile('page.txt'), IntToStr(WizardForm.CurPageID), False);
    Exit;
  end;
  PreviewShown := False;
  if not IsUninstaller and WizardForm.NextButton.Enabled then WizardForm.NextButton.OnClick(WizardForm.NextButton);
end;

procedure StartPreview;
begin
  SetTimer(0, 0, 900, CreateCallback(@PreviewTick));
end;
