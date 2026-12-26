{ 「事件推送」页：推送地址、每个账套的操作员和口令、状态检查的端口。 }

const
  { 页面上同时显示的行数，账套更多时翻页。 }
  PushVisible = 4;

var
  EventsPage: TWizardPage;
  PushUrlEdit, EventsPortEdit: TPasswordEdit;
  PushAccEdits, PushOperatorEdits, PushPasswordEdits: array of TPasswordEdit;
  PushFirst: Integer;
  PushAddButton, PushBackButton, PushMoreButton: TNewButton;
  EventsPortCheck: TNewCheckBox;

procedure ShowPushRows;
var
  I, Row, Count: Integer;
  Used: Boolean;
begin
  Count := GetArrayLength(PushRows);
  for I := 0 to PushVisible - 1 do begin
    Row := PushFirst + I;
    Used := Row < Count;
    PushAccEdits[I].Visible := Used;
    PushOperatorEdits[I].Visible := Used;
    PushPasswordEdits[I].Visible := Used;
    if not Used then Continue;
    PushAccEdits[I].Text := PushRows[Row].Acc;
    PushOperatorEdits[I].Text := PushRows[Row].Operator;
    PushPasswordEdits[I].Text := PushRows[Row].Password;
  end;
  PushBackButton.Visible := Count > PushVisible;
  PushMoreButton.Visible := Count > PushVisible;
  PushBackButton.Enabled := PushFirst > 0;
  PushMoreButton.Enabled := PushFirst + PushVisible < Count;
end;

procedure StorePushRows;
var
  I, Row: Integer;
begin
  for I := 0 to PushVisible - 1 do begin
    Row := PushFirst + I;
    if Row >= GetArrayLength(PushRows) then Break;
    PushRows[Row].Acc := TrimText(PushAccEdits[I].Text);
    PushRows[Row].Operator := TrimText(PushOperatorEdits[I].Text);
    PushRows[Row].Password := PushPasswordEdits[I].Text;
  end;
end;

procedure MovePushRows(Sender: TObject);
begin
  StorePushRows;
  if Sender = PushBackButton then PushFirst := PushFirst - PushVisible
  else PushFirst := PushFirst + PushVisible;
  if PushFirst < 0 then PushFirst := 0;
  ShowPushRows;
end;

{ 新的一行加在最后，翻到能看见它的位置。 }
procedure NewPushRow(Sender: TObject);
var
  Last: Integer;
begin
  StorePushRows;
  AddPushRow('', '', '');
  Last := GetArrayLength(PushRows) - 1;
  PushFirst := (Last div PushVisible) * PushVisible;
  ShowPushRows;
  WizardForm.ActiveControl := PushAccEdits[Last - PushFirst];
end;

procedure EventsPortClick(Sender: TObject);
begin
  EventsPortEdit.Enabled := EventsPortCheck.Checked;
end;

{ 表格中的一格。每列的左边界和宽度在各行相同。 }
function PushCell(Column, Top: Integer; Password: Boolean): TPasswordEdit;
var
  Width: Integer;
begin
  Width := (EventsPage.SurfaceWidth - 2 * ScaleX(8)) div 3;
  Result := TPasswordEdit.Create(EventsPage);
  Result.Parent := EventsPage.Surface;
  Result.Password := Password;
  Result.SetBounds(Column * (Width + ScaleX(8)), Top, Width, Result.Height);
end;

function PushButton(const Caption: String; Left, Top, Width: Integer; Click: TNotifyEvent): TNewButton;
begin
  Result := TNewButton.Create(EventsPage);
  Result.Parent := EventsPage.Surface;
  Result.Caption := Caption;
  Result.SetBounds(Left, Top, Width, ScaleY(24));
  Result.OnClick := Click;
end;

procedure BuildPushTable(var Top: Integer);
var
  I, Step: Integer;
begin
  Step := (EventsPage.SurfaceWidth - 2 * ScaleX(8)) div 3 + ScaleX(8);
  AddLabel(EventsPage, 0, Top, '账套');
  AddLabel(EventsPage, Step, Top, '操作员');
  Top := Top + AddLabel(EventsPage, 2 * Step, Top, '口令').Height + ScaleY(GapSmall);
  SetArrayLength(PushAccEdits, PushVisible);
  SetArrayLength(PushOperatorEdits, PushVisible);
  SetArrayLength(PushPasswordEdits, PushVisible);
  for I := 0 to PushVisible - 1 do begin
    PushAccEdits[I] := PushCell(0, Top, False);
    PushOperatorEdits[I] := PushCell(1, Top, False);
    PushPasswordEdits[I] := PushCell(2, Top, True);
    Top := Top + PushAccEdits[I].Height + ScaleY(GapSmall);
  end;
  PushAddButton := PushButton('添加账套', 0, Top, ScaleX(90), @NewPushRow);
  PushMoreButton := PushButton('下一页', EventsPage.SurfaceWidth - ScaleX(75), Top, ScaleX(75), @MovePushRows);
  PushBackButton := PushButton('上一页', PushMoreButton.Left - ScaleX(83), Top, ScaleX(75), @MovePushRows);
  Top := Top + PushAddButton.Height + ScaleY(GapField);
end;

procedure BuildEventsPage(After: Integer);
var
  Top: Integer;
begin
  EventsPage := CreateCustomPage(After, '事件推送', 'U8 单据有变化时，向指定的地址发送通知。');
  Top := 0;
  PushUrlEdit := AddEdit(EventsPage, 0, Top, '推送地址（例如 https://receiver.example.com/u8co-events）', False);
  PushUrlEdit.Text := Opt.PushUrl;
  Top := Top + AddLabel(EventsPage, 0, Top, '读取各账套所用的 U8 操作员。操作员和口令留空的账套不推送。').Height + ScaleY(GapSmall);
  BuildPushTable(Top);
  EventsPortCheck := AddCheck(EventsPage, Top, '高级：指定状态检查的端口（只监听本机，缺省 8090）', Opt.EventsPort <> '');
  EventsPortCheck.OnClick := @EventsPortClick;
  EventsPortEdit := TPasswordEdit.Create(EventsPage);
  EventsPortEdit.Parent := EventsPage.Surface;
  EventsPortEdit.Password := False;
  EventsPortEdit.SetBounds(EventsPage.SurfaceWidth - ScaleX(75), EventsPortCheck.Top, ScaleX(75), EventsPortEdit.Height);
  EventsPortEdit.Text := Opt.EventsPort;
  EventsPortCheck.Width := EventsPortEdit.Left - ScaleX(8);
  EventsPortClick(nil);
end;

procedure ShowEventsPage;
var
  Known: Boolean;
begin
  SyncPushRows(BridgeAccounts(Known));
#ifdef Preview
  if PushRows[0].Acc = '' then PushRows[0].Acc := '801';
  PushRows[0].Operator := 'op001';
  PushRows[0].Password := 'example';
#endif
  PushFirst := 0;
  ShowPushRows;
end;

function LeaveEventsPage: Boolean;
begin
  StorePushRows;
  Opt.PushUrl := TrimText(PushUrlEdit.Text);
  Opt.EventsPort := '';
  if EventsPortCheck.Checked then Opt.EventsPort := TrimText(EventsPortEdit.Text);
  Result := ErrorBox(CheckEventsOptions) and ErrorBox(CheckValues);
end;
