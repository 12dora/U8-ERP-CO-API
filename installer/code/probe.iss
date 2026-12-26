{ 环境检查用到的纯函数：读 --probe-host 的结果和桥的 config.json，以及组件页的取舍。由 tests/logic.iss 测试。 }

{ 桥 config.json 里的 u8Home；没有时为空串。 }
function ConfiguredU8Home(const Config: String): String;
var
  P: Integer;
begin
  Result := '';
  P := Pos('{', Config);
  if P > 0 then Result := JsonText(Copy(Config, P, Length(Config)), 'u8Home');
end;

{ 检查结果只属于检查时的目录：目录框的内容改过以后不算找到 U8。 }
function U8Usable(const Json, Field, Checked: String): Boolean;
begin
  Result := (Field = Checked) and (JsonText(Json, 'u8_home') <> '');
end;

{ 组件页上桥的勾选。因为没有找到 U8 而取消的勾选记在 Restore 里，找到以后恢复一次。 }
function BridgeTick(Ticked, Available: Boolean; var Restore: Boolean): Boolean;
begin
  if Ticked and not Available then Restore := True;
  Result := Available and (Ticked or Restore);
  if Available then Restore := False;
end;

{ 编号为 Id 的检查项的说明。 }
function CheckText(const Json, Id: String): String;
var
  I: Integer;
  Item: String;
begin
  Result := '';
  I := 0;
  while True do begin
    Item := JsonRaw(Json, 'checks.' + IntToStr(I));
    if Item = '' then Exit;
    if JsonText(Item, 'id') = Id then begin
      Result := JsonText(Item, 'text');
      Exit;
    end;
    I := I + 1;
  end;
end;

{ 字符串数组的各项，用顿号连接。 }
function JsonJoined(const Json, Path: String): String;
var
  I: Integer;
  Item: String;
begin
  Result := '';
  I := 0;
  while True do begin
    Item := JsonText(Json, Path + '.' + IntToStr(I));
    if Item = '' then Exit;
    if Result <> '' then Result := Result + '、';
    Result := Result + Item;
    I := I + 1;
  end;
end;

{ 与接口程序不匹配的功能个数。 }
function ProblemCount(const Json: String): Integer;
begin
  Result := 0;
  while JsonRaw(Json, 'signature_problems.' + IntToStr(Result)) <> '' do Result := Result + 1;
end;

{ 逐项列出不匹配的功能、组件和受影响的接口。 }
function ProblemList(const Json: String): String;
var
  I: Integer;
  Item, Routes: String;
begin
  Result := '';
  for I := 0 to ProblemCount(Json) - 1 do begin
    Item := JsonRaw(Json, 'signature_problems.' + IntToStr(I));
    Routes := JsonJoined(Item, 'routes');
    if Routes = '*' then Routes := '全部接口';
    Result := Result + JsonText(Item, 'title') + #13#10 +
      '组件：' + JsonJoined(Item, 'components') + #13#10 +
      '接口：' + Routes + #13#10#13#10;
  end;
end;
