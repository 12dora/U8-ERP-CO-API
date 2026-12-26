{ 事件推送的账套、操作员和口令：每个账套一行，操作员和口令都空着的行不推送。 }

type
  TPushRow = record
    Acc, Operator, Password: String;
  end;
  TPushRows = array of TPushRow;

var
  PushRows: TPushRows;

procedure AddPushRow(const Acc, Operator, Password: String);
var
  Count: Integer;
begin
  Count := GetArrayLength(PushRows);
  SetArrayLength(PushRows, Count + 1);
  PushRows[Count].Acc := Acc;
  PushRows[Count].Operator := Operator;
  PushRows[Count].Password := Password;
end;

function RowPushed(Index: Integer): Boolean;
begin
  Result := (PushRows[Index].Operator <> '') or (PushRows[Index].Password <> '');
end;

{ 填了操作员的账套号，逗号分隔。 }
function PushedAccounts: String;
var
  I: Integer;
begin
  Result := '';
  for I := 0 to GetArrayLength(PushRows) - 1 do begin
    if not RowPushed(I) then Continue;
    if Result <> '' then Result := Result + ',';
    Result := Result + PushRows[I].Acc;
  end;
end;

{ 允许访问的账套改变后重排各行：填过的保留，名单中其余的账套各加一行，至少留一行。 }
procedure SyncPushRows(const Accounts: String);
var
  Old: TPushRows;
  Rest, Item: String;
  I, P: Integer;
begin
  Old := PushRows;
  SetArrayLength(PushRows, 0);
  for I := 0 to GetArrayLength(Old) - 1 do
    if (Old[I].Operator <> '') or (Old[I].Password <> '') then
      AddPushRow(Old[I].Acc, Old[I].Operator, Old[I].Password);
  Rest := ListWithout(Accounts, PushedAccounts);
  while Rest <> '' do begin
    P := Pos(',', Rest);
    if P = 0 then P := Length(Rest) + 1;
    Item := Copy(Rest, 1, P - 1);
    Rest := Copy(Rest, P + 1, Length(Rest));
    AddPushRow(Item, '', '');
  end;
  if GetArrayLength(PushRows) = 0 then AddPushRow('', '', '');
end;

{ Known：U8 连接服务允许哪些账套已经知道，不在其中的不能推送。返回错误说明，没有问题为空串。 }
function PushRowsProblem(const Accounts: String; Known: Boolean): String;
var
  I: Integer;
  Seen, Acc: String;
begin
  Result := '';
  Seen := '';
  for I := 0 to GetArrayLength(PushRows) - 1 do begin
    if not RowPushed(I) then Continue;
    Acc := PushRows[I].Acc;
    if Acc = '' then Result := Format('第 %d 行没有填写账套。', [I + 1])
    else if InList(Acc, Seen) then Result := '账套 ' + Acc + ' 填写了两次。'
    else if Known and not InList(Acc, Accounts) then Result := '账套 ' + Acc + ' 不在 U8 连接服务允许访问的账套中。'
    else if PushRows[I].Operator = '' then Result := '请填写账套 ' + Acc + ' 的操作员。'
    else if PushRows[I].Password = '' then Result := '请填写账套 ' + Acc + ' 的口令。';
    if Result <> '' then Exit;
    Seen := Seen + ',' + Acc;
  end;
  if Seen = '' then Result := '请至少填写一个账套的操作员和口令。';
end;

{ JSON 字符串，只含 ASCII。 }
function JsonString(const Text: String): String;
var
  I, Code: Integer;
begin
  Result := '"';
  for I := 1 to Length(Text) do begin
    Code := Ord(Text[I]) and $FFFF;
    if (Code < 32) or (Code > 126) or (Code = 34) or (Code = 92) then Result := Result + '\u' + Format('%.4x', [Code])
    else Result := Result + Text[I];
  end;
  Result := Result + '"';
end;

{ install-events.ps1 的 -SettingsFile。 }
function PushSettings(const Url: String): String;
var
  I: Integer;
  Items: String;
begin
  Items := '';
  for I := 0 to GetArrayLength(PushRows) - 1 do begin
    if not RowPushed(I) then Continue;
    if Items <> '' then Items := Items + ',';
    Items := Items + '{"acc":' + JsonString(PushRows[I].Acc) + ',"operator":' + JsonString(PushRows[I].Operator) +
      ',"password":' + JsonString(PushRows[I].Password) + '}';
  end;
  Result := '{"push_url":' + JsonString(Url) + ',"accounts":[' + Items + ']}';
end;

{ 无人值守时的设置文件：其中没有推送地址时加上 Url。 }
function WithPushUrl(const Doc, Url: String): String;
begin
  Result := Doc;
  if (Url <> '') and (Copy(Doc, 1, 1) = '{') and (JsonRaw(Doc, 'push_url') = '') then
    Result := '{"push_url":' + JsonString(Url) + ',' + Copy(Doc, 2, Length(Doc));
end;

function HasAccountList(const Doc: String): Boolean;
begin
  Result := Copy(JsonRaw(Doc, 'accounts'), 1, 1) = '[';
end;

{ 设置文件里的账套号，逗号分隔。 }
function SettingsAccounts(const Doc: String): String;
var
  I: Integer;
begin
  Result := '';
  I := 0;
  while JsonRaw(Doc, 'accounts.' + IntToStr(I)) <> '' do begin
    if I > 0 then Result := Result + ',';
    Result := Result + JsonText(Doc, 'accounts.' + IntToStr(I) + '.acc');
    I := I + 1;
  end;
end;

{ 路径和问号之后都可能是令牌，只显示主机和端口。 }
function PublicUrl(const Url: String): String;
var
  P: Integer;
begin
  P := Pos('://', Url) + 3;
  while (P <= Length(Url)) and (Url[P] <> '/') and (Url[P] <> '?') do P := P + 1;
  Result := Copy(Url, 1, P - 1) + '/…';
end;
