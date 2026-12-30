{ 安装参数：命令行优先，其次应答文件，再次上次安装的记录和缺省值。口令和密钥只接受文件路径。 }

type
  TOptions = record
    Service, BridgeRoot, ApiRoot, BridgePort, ApiPort, U8Home: String;
    U8Server, BridgeUrl, BridgeKeyFile, ConnectFile, ConnectPassword, ConnectPasswordFile, Accounts, WritableAccounts: String;
    BridgeClients, ApiClients, Pfx, PfxPassword, PfxPasswordFile: String;
    EventsRoot, EventsPort, PushUrl, EventsSettingsFile: String;
    AllowLocal: Boolean;
    KeyName, KeyPermissions, KeyAccounts, KeyOutFile: String;
  end;

const
  ParamNames = ',SERVICE,BRIDGEROOT,APIROOT,BRIDGEPORT,APIPORT,U8HOME,U8SERVER,BRIDGEURL,BRIDGEKEYFILE,CONNECTFILE,CONNECTPASSWORDFILE,' +
    'ACCOUNTS,WRITABLEACCOUNTS,BRIDGECLIENTS,APICLIENTS,PFX,PFXPASSWORDFILE,KEYNAME,KEYPERMISSIONS,KEYACCOUNTS,KEYOUTFILE,' +
    'EVENTSROOT,EVENTSPORT,PUSHURL,EVENTSSETTINGSFILE,ALLOWLOCAL,';
  DefaultService = 'u8co';
  { 与各安装脚本的缺省端口相同。 }
  DefaultBridgePort = 18089;
  DefaultApiPort = 18090;
  DefaultEventsPort = 8090;

type
  { 一项服务的运行目录和端口。Fresh：这次首次安装。 }
  TServicePlace = record
    Name, Root: String;
    Port: Integer;
    Fresh: Boolean;
  end;
  TServicePlaces = array of TServicePlace;

var
  Opt: TOptions;
  AnswersLoaded: Boolean;
  Answers: TArrayOfString;

procedure LoadAnswers;
var
  Path: String;
begin
  if AnswersLoaded then Exit;
  AnswersLoaded := True;
  Path := ExpandConstant('{param:ANSWERS}');
  if (Path <> '') and not LoadStringsFromFile(Path, Answers) then
    RaiseException('无法读取应答文件：' + Path);
end;

{ 应答文件的一行。空行和 # 开头的行为注释，Name 返回空串。 }
procedure SplitAnswer(const Line: String; var Name, Value: String);
var
  P: Integer;
begin
  Name := '';
  Value := '';
  P := Pos('=', Line);
  if (TrimText(Line) = '') or (Copy(TrimText(Line), 1, 1) = '#') then Exit;
  if P = 0 then P := Length(Line) + 1;
  Name := Uppercase(TrimText(Copy(Line, 1, P - 1)));
  Value := TrimText(Copy(Line, P + 1, Length(Line)));
end;

function Param(const Name, Default: String): String;
var
  I: Integer;
  Key, Value: String;
begin
  LoadAnswers;
  Result := ExpandConstant('{param:' + Name + '}');
  for I := 0 to GetArrayLength(Answers) - 1 do begin
    if Result <> '' then Exit;
    SplitAnswer(Answers[I], Key, Value);
    if Key = Name then Result := Value;
  end;
  if Result = '' then Result := Default;
end;

{ 应答文件里不认识的名称多半是写错了，当场指出。 }
procedure CheckAnswerNames;
var
  I: Integer;
  Key, Value: String;
begin
  for I := 0 to GetArrayLength(Answers) - 1 do begin
    SplitAnswer(Answers[I], Key, Value);
    if (Key <> '') and (Pos(',' + Key + ',', ParamNames) = 0) then
      RaiseException(Format('应答文件第 %d 行的名称无法识别：%s', [I + 1, Key]));
  end;
end;

{ 服务名会用在目录名和注册表项里。 }
procedure CheckServiceName(const Name: String);
var
  I: Integer;
  C: Char;
begin
  for I := 1 to Length(Name) do begin
    C := Name[I];
    if ((C >= 'a') and (C <= 'z')) or ((C >= 'A') and (C <= 'Z')) or ((C >= '0') and (C <= '9')) then Continue;
    if (I > 1) and ((C = '_') or (C = '-')) then Continue;
    RaiseException('SERVICE 仅可包含字母、数字、下划线和连字符，且须以字母或数字开头：' + Name);
  end;
  if Length(Name) > 40 then RaiseException('SERVICE 最长 40 个字符：' + Name);
end;

function ServiceSuffix(const Before: String): String;
begin
  Result := Param('SERVICE', DefaultService);
  if CompareText(Result, DefaultService) = 0 then Result := ''
  else Result := Before + Result;
end;

{ 每个服务名是一套独立的安装，各有自己的卸载项。 }
function GetAppId(Unused: String): String;
begin
  Result := 'U8-ERP-CO-API' + ServiceSuffix('-');
end;

function GetDisplayName(Unused: String): String;
begin
  Result := '{#AppTitle}';
  if ServiceSuffix('') <> '' then Result := Result + '（' + ServiceSuffix('') + '）';
end;

function GetManagerTitle(Unused: String): String;
begin
  Result := '{#ManagerTitle}';
  if ServiceSuffix('') <> '' then Result := Result + '（' + ServiceSuffix('') + '）';
end;

function GetDefaultDir(Unused: String): String;
begin
  Result := ExpandConstant('{autopf}\U8-ERP-CO-API') + ServiceSuffix('-');
end;

function BridgeService: String;
begin
  Result := Opt.Service;
end;

function ApiService: String;
begin
  Result := Opt.Service + '-api';
end;

function EventsService: String;
begin
  Result := Opt.Service + '-events';
end;

{ 管理工具按服务名选中这一套安装。 }
function GetManagerParams(Unused: String): String;
begin
  Result := '--installation ' + Opt.Service;
end;

{ 装过的服务沿用上次的目录；没有装过的以参数为准。Kind 是上次安装记录里的名称。 }
function ServiceRoot(const Kind, Default: String): String;
begin
  Result := GetPreviousData(Kind + 'Root', Default);
  if GetPreviousData(Kind, '') <> '1' then Result := Param(Uppercase(Kind) + 'ROOT', Result);
  Result := RemoveBackslash(Result);
end;

function Overlap(const A, B: String): Boolean;
var
  First, Second: String;
begin
  First := AddBackslash(AnsiUppercase(ExpandFileName(A)));
  Second := AddBackslash(AnsiUppercase(ExpandFileName(B)));
  Result := (Pos(First, Second) = 1) or (Pos(Second, First) = 1);
end;

{ 首次安装的服务，目录不能与另外两项相同或互相包含，端口不能与同时首次安装的相同。端口 0 表示还没有填写。返回错误说明。 }
function PlacesProblem(const Places: TServicePlaces): String;
var
  I, J: Integer;
begin
  Result := '';
  for I := 0 to GetArrayLength(Places) - 1 do
    for J := 0 to GetArrayLength(Places) - 1 do begin
      if (I = J) or not Places[I].Fresh or (Result <> '') then Continue;
      if Overlap(Places[I].Root, Places[J].Root) then
        Result := Format('%s与%s的运行目录相同或互相包含：%s，%s。请分别指定。', [Places[I].Name, Places[J].Name, Places[I].Root, Places[J].Root])
      else if Places[J].Fresh and (Places[I].Port <> 0) and (Places[I].Port = Places[J].Port) then
        Result := Format('%s与%s的端口相同：%d。请分别指定。', [Places[I].Name, Places[J].Name, Places[I].Port]);
    end;
end;

procedure LoadOptions;
var
  Data, ApiName, EventsName: String;
begin
  Opt.Service := Param('SERVICE', DefaultService);
  ApiName := Opt.Service + '-api';
  EventsName := Opt.Service + '-events';
  if ServiceSuffix('') = '' then begin
    ApiName := 'api';
    EventsName := 'events';
  end;
  Data := ExpandConstant('{commonappdata}\U8Co\');
  Opt.BridgeRoot := ServiceRoot('Bridge', Data + Opt.Service);
  Opt.ApiRoot := ServiceRoot('Api', Data + ApiName);
  Opt.EventsRoot := ServiceRoot('Events', Data + EventsName);
  Opt.BridgePort := Param('BRIDGEPORT', '');
  Opt.ApiPort := Param('APIPORT', '');
  Opt.U8Home := Param('U8HOME', '');
  Opt.U8Server := Param('U8SERVER', '');
  Opt.BridgeUrl := Param('BRIDGEURL', '');
  Opt.BridgeKeyFile := Param('BRIDGEKEYFILE', '');
  Opt.ConnectFile := Param('CONNECTFILE', '');
  Opt.ConnectPasswordFile := Param('CONNECTPASSWORDFILE', '');
  Opt.Accounts := Param('ACCOUNTS', '');
  Opt.WritableAccounts := Param('WRITABLEACCOUNTS', '');
  Opt.BridgeClients := Param('BRIDGECLIENTS', '');
  Opt.ApiClients := Param('APICLIENTS', '');
  Opt.Pfx := Param('PFX', '');
  Opt.PfxPasswordFile := Param('PFXPASSWORDFILE', '');
  Opt.EventsPort := Param('EVENTSPORT', '');
  Opt.PushUrl := Param('PUSHURL', '');
  Opt.AllowLocal := Param('ALLOWLOCAL', '') = '1';
  { 有界面时操作员和口令在页面填写，设置文件只用于无人值守。 }
  Opt.EventsSettingsFile := '';
  if WizardSilent then Opt.EventsSettingsFile := Param('EVENTSSETTINGSFILE', '');
  Opt.KeyName := Param('KEYNAME', '');
  Opt.KeyPermissions := Param('KEYPERMISSIONS', 'read');
  Opt.KeyAccounts := Param('KEYACCOUNTS', 'all');
  Opt.KeyOutFile := Param('KEYOUTFILE', '');
end;

procedure SaveOptions(Key: Integer);
begin
  SetPreviousData(Key, 'Service', Opt.Service);
  SetPreviousData(Key, 'BridgeRoot', Opt.BridgeRoot);
  SetPreviousData(Key, 'ApiRoot', Opt.ApiRoot);
  SetPreviousData(Key, 'EventsRoot', Opt.EventsRoot);
end;

{ 以逗号、空白、顿号、分号分隔的名单，整理成只用逗号分隔。 }
function CommaList(const Text: String): String;
var
  I: Integer;
  C: String;
begin
  Result := '';
  for I := 1 to Length(Text) do begin
    C := Copy(Text, I, 1);
    if Pos(C, ',，;；、 ' + #9#13#10) > 0 then C := ',';
    if (C = ',') and ((Result = '') or (Result[Length(Result)] = ',')) then Continue;
    Result := Result + C;
  end;
  if (Result <> '') and (Result[Length(Result)] = ',') then Delete(Result, Length(Result), 1);
end;

function InList(const Item, List: String): Boolean;
begin
  Result := Pos(',' + Item + ',', ',' + List + ',') > 0;
end;

{ List 中不在 Except 里的各项。 }
function ListWithout(const List, Except_: String): String;
var
  Rest, Item: String;
  P: Integer;
begin
  Result := '';
  Rest := List;
  while Rest <> '' do begin
    P := Pos(',', Rest);
    if P = 0 then P := Length(Rest) + 1;
    Item := Copy(Rest, 1, P - 1);
    Rest := Copy(Rest, P + 1, Length(Rest));
    if InList(Item, Except_) then Continue;
    if Result <> '' then Result := Result + ',';
    Result := Result + Item;
  end;
end;

function ReadOnlyAccounts: String;
begin
  Result := ListWithout(Opt.Accounts, Opt.WritableAccounts);
end;

{ 逗号分隔名单里的第一项；为空时返回空串。 }
function FirstItem(const List: String): String;
var
  P: Integer;
begin
  Result := CommaList(List);
  P := Pos(',', Result);
  if P > 0 then Result := Copy(Result, 1, P - 1);
end;
