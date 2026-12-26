{ 页面控件。同一页的标签、输入框和按钮共用一套尺寸。 }

const
  GapSmall = 4;
  GapField = 12;
  Indent = 20;

function ErrorBox(const Text: String): Boolean;
begin
  Result := Text = '';
  if Result then Exit;
  Log('设置有误：' + Text);
  SuppressibleMsgBox(Text, mbError, MB_OK, IDOK);
end;

function AddLabel(Page: TWizardPage; Left, Top: Integer; const Text: String): TNewStaticText;
begin
  Result := TNewStaticText.Create(Page);
  Result.Parent := Page.Surface;
  Result.Left := Left;
  Result.Top := Top;
  Result.AutoSize := False;
  Result.WordWrap := True;
  Result.Width := Page.SurfaceWidth - Left;
  Result.Caption := Text;
  Result.AdjustHeight;
end;

{ 标签在上，输入框在下；Top 返回下一个控件的位置。 }
function AddEdit(Page: TWizardPage; Left: Integer; var Top: Integer; const Text: String; Password: Boolean): TPasswordEdit;
var
  Caption: TNewStaticText;
begin
  Caption := AddLabel(Page, Left, Top, Text);
  Top := Top + Caption.Height + ScaleY(GapSmall);
  Result := TPasswordEdit.Create(Page);
  Result.Parent := Page.Surface;
  Result.Password := Password;
  Result.Left := Left;
  Result.Top := Top;
  Result.Width := Page.SurfaceWidth - Left;
  Caption.FocusControl := Result;
  Top := Top + Result.Height + ScaleY(GapField);
end;

function AddRadio(Page: TWizardPage; var Top: Integer; const Text: String; Checked: Boolean): TNewRadioButton;
begin
  Result := TNewRadioButton.Create(Page);
  Result.Parent := Page.Surface;
  Result.Top := Top;
  Result.Width := Page.SurfaceWidth;
  Result.Height := ScaleY(20);
  Result.Caption := Text;
  Result.Checked := Checked;
  Top := Top + Result.Height + ScaleY(GapSmall);
end;

function AddCheck(Page: TWizardPage; var Top: Integer; const Text: String; Checked: Boolean): TNewCheckBox;
begin
  Result := TNewCheckBox.Create(Page);
  Result.Parent := Page.Surface;
  Result.Top := Top;
  Result.Width := Page.SurfaceWidth;
  Result.Height := ScaleY(20);
  Result.Caption := Text;
  Result.Checked := Checked;
  Top := Top + Result.Height + ScaleY(GapSmall);
end;

{ 输入框右侧的「浏览」按钮。 }
function AddBrowse(Page: TWizardPage; Edit: TPasswordEdit; Click: TNotifyEvent): TNewButton;
begin
  Result := TNewButton.Create(Page);
  Result.Parent := Page.Surface;
  Result.Caption := '浏览…';
  Result.Width := ScaleX(75);
  Result.Height := Edit.Height;
  Result.Left := Page.SurfaceWidth - Result.Width;
  Result.Top := Edit.Top;
  Result.OnClick := Click;
  Edit.Width := Result.Left - Edit.Left - ScaleX(8);
end;

function AddViewer(Owner: TComponent; Parent: TWinControl): TRichEditViewer;
begin
  Result := TRichEditViewer.Create(Owner);
  Result.Parent := Parent;
  Result.ReadOnly := True;
  Result.BorderStyle := bsNone;
  Result.ScrollBars := ssVertical;
  Result.UseRichEdit := True;
  Result.TabStop := False;
end;

{ ---- 带颜色的文字（RTF） ---- }

function RtfText(const S: String): String;
var
  I, Code: Integer;
begin
  Result := '';
  for I := 1 to Length(S) do begin
    Code := Ord(S[I]);
    if Code > 32767 then Code := Code - 65536;
    if S[I] = #10 then Result := Result + '\line '
    else if (S[I] = '\') or (S[I] = '{') or (S[I] = '}') then Result := Result + '\' + S[I]
    else if (Code > 127) or (Code < 0) then Result := Result + '\u' + IntToStr(Code) + '?'
    else if Code >= 32 then Result := Result + S[I];
  end;
end;

{ 颜色 1 通过，2 注意，3 未通过，4 次要文字。 }
function RtfDocument(const Body: String): AnsiString;
begin
  Result := '{\rtf1\ansi\deff0{\fonttbl{\f0 Microsoft YaHei UI;}}' +
    '{\colortbl;\red16\green124\blue16;\red154\green91\blue0;\red192\green43\blue29;\red92\green92\blue92;}' +
    '\f0\fs18 ' + Body + '}';
end;

{ 一行：左列为状态，右列为说明，说明换行后对齐右列。 }
function RtfRow(Color: Integer; const State, Text: String): String;
begin
  Result := '\pard\sa100\fi-1100\li1100\tx1100\cf' + IntToStr(Color) + '\b ' + RtfText(State) + '\b0\tab\cf0 ' + RtfText(Text) + '\par ';
end;

function RtfLine(const Text: String): String;
begin
  Result := '\pard\sa100 ' + RtfText(Text) + '\par ';
end;
