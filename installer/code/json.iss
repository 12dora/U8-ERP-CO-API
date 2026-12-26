{ 读取脚本和程序输出的 JSON。只取值，不校验格式；取不到的一律返回空串。 }

{ 内置的 Trim 会按系统代码页转换，丢掉其中没有的字符；TrimLeft 和 TrimRight 不会。 }
function TrimText(const S: String): String;
begin
  Result := TrimRight(TrimLeft(S));
end;

function JsonSpace(const S: String; P: Integer): Integer;
begin
  while (P <= Length(S)) and (S[P] <= ' ') do P := P + 1;
  Result := P;
end;

{ P 指向值的第一个字符，返回这个值之后的位置。 }
function JsonSkip(const S: String; P: Integer): Integer;
var
  Depth: Integer;
  InText: Boolean;
  C: Char;
begin
  Depth := 0;
  InText := False;
  while P <= Length(S) do begin
    C := S[P];
    if InText then begin
      if C = '\' then P := P + 1
      else if C = '"' then InText := False;
    end else if C = '"' then InText := True
    else if (C = '{') or (C = '[') then Depth := Depth + 1
    else if ((C = '}') or (C = ']') or (C = ',')) and (Depth = 0) then Break
    else if (C = '}') or (C = ']') then Depth := Depth - 1;
    P := P + 1;
    if (Depth = 0) and not InText and ((C = '"') or (C = '}') or (C = ']')) then Break;
  end;
  Result := P;
end;

{ Chr 和 Char 变量只有一个字节，所以先拼成 UTF-8 再解码。不处理增补平面的字符。 }
function CodeToText(Code: Integer): String;
var
  Bytes: AnsiString;
begin
  if Code < $80 then Bytes := Chr(Code)
  else if Code < $800 then Bytes := Chr($C0 or (Code shr 6)) + Chr($80 or (Code and $3F))
  else Bytes := Chr($E0 or (Code shr 12)) + Chr($80 or ((Code shr 6) and $3F)) + Chr($80 or (Code and $3F));
  Result := UTF8Decode(Bytes);
end;

function JsonUnescape(const Raw: String): String;
var
  P: Integer;
  Part: String;
begin
  Result := '';
  P := 2;
  while P < Length(Raw) do begin
    Part := Copy(Raw, P, 1);
    if Part = '\' then begin
      P := P + 1;
      Part := Copy(Raw, P, 1);
      if Part = 'n' then Part := #10
      else if Part = 'r' then Part := #13
      else if Part = 't' then Part := #9
      else if (Part = 'b') or (Part = 'f') then Part := ' '
      else if Part = 'u' then begin
        Part := CodeToText(StrToIntDef('$' + Copy(Raw, P + 1, 4), 63));
        P := P + 4;
      end;
    end;
    Result := Result + Part;
    P := P + 1;
  end;
end;

{ 对象里名为 Name 的成员，或数组里的第 Name 项。Raw 是对象或数组的原文。 }
function JsonMember(const Raw, Name: String): String;
var
  P, Stop, Index: Integer;
  IsArray: Boolean;
  Key: String;
begin
  Result := '';
  IsArray := Copy(Raw, 1, 1) = '[';
  if not IsArray and (Copy(Raw, 1, 1) <> '{') then Exit;
  P := JsonSpace(Raw, 2);
  Index := 0;
  while (P < Length(Raw)) and (Raw[P] <> '}') and (Raw[P] <> ']') do begin
    Key := IntToStr(Index);
    if not IsArray then begin
      Stop := JsonSkip(Raw, P);
      Key := JsonUnescape(Copy(Raw, P, Stop - P));
      P := JsonSpace(Raw, JsonSpace(Raw, Stop) + 1);
    end;
    Stop := JsonSkip(Raw, P);
    if Stop <= P then Exit;
    if Key = Name then begin
      Result := TrimText(Copy(Raw, P, Stop - P));
      Exit;
    end;
    P := JsonSpace(Raw, Stop);
    if (P <= Length(Raw)) and (Raw[P] = ',') then P := JsonSpace(Raw, P + 1);
    Index := Index + 1;
  end;
end;

{ Path 形如 error.message、checks.0.text。返回值的原文。 }
function JsonRaw(const Json, Path: String): String;
var
  Rest: String;
  Dot: Integer;
begin
  Result := TrimText(Json);
  Rest := Path;
  while Rest <> '' do begin
    Dot := Pos('.', Rest);
    if Dot = 0 then Dot := Length(Rest) + 1;
    Result := JsonMember(Result, Copy(Rest, 1, Dot - 1));
    Rest := Copy(Rest, Dot + 1, Length(Rest));
  end;
end;

function JsonText(const Json, Path: String): String;
begin
  Result := JsonRaw(Json, Path);
  if Copy(Result, 1, 1) = '"' then Result := JsonUnescape(Result)
  else if Result = 'null' then Result := '';
end;

function JsonTrue(const Json, Path: String): Boolean;
begin
  Result := JsonRaw(Json, Path) = 'true';
end;

{ 文件里的 JSON，各行接成一行。读不了时为空串。 }
function LoadJson(const Path: String): String;
var
  Lines: TArrayOfString;
  I: Integer;
begin
  Result := '';
  LoadStringsFromFile(Path, Lines);
  for I := 0 to GetArrayLength(Lines) - 1 do Result := Result + Lines[I] + ' ';
  Result := TrimText(Result);
end;
