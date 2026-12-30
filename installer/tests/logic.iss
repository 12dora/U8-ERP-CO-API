; 安装程序纯逻辑的测试：JSON 读取、应答文件、名单、参数引号。由 logic.sh 在 Wine 上运行，结果写到 /OUT 指定的文件。
#define AppTitle "U8 ERP CO API"
#define ManagerTitle "U8 接口管理工具"

[Setup]
AppId=u8co-installer-logic-test
AppName=logic-test
AppVersion=0.0.1
DefaultDirName={tmp}
Uninstallable=no
OutputBaseFilename=logic-test

[Languages]
Name: "zh"; MessagesFile: "..\ChineseSimplified.isl"

[Code]
#include "..\code\json.iss"
#include "..\code\options.iss"
#include "..\code\push-accounts.iss"
#include "..\code\tools.iss"
#include "..\code\probe.iss"

var
  Report: TArrayOfString;

procedure Equal(const Name, Actual, Expected: String);
var
  Count: Integer;
begin
  Count := GetArrayLength(Report);
  SetArrayLength(Report, Count + 1);
  if Actual = Expected then Report[Count] := 'OK ' + Name
  else Report[Count] := 'FAIL ' + Name + '：[' + Actual + ']，应为 [' + Expected + ']';
end;

function Refused(const Value: String): String;
begin
  Result := 'no';
  try
    Arg('Name', Value);
  except
    Result := 'yes';
  end;
end;

procedure TestJson;
var
  S: String;
begin
  S := '{"ok":true,"a":"\u4e2d\u6587\\\"x\"","n":null,"num":18089,"list":["801", "802"],"o":{"m":"直接写的中文","e":[]},"last":"}],"}';
  Equal('布尔', JsonRaw(S, 'ok'), 'true');
  Equal('转义', JsonText(S, 'a'), '中文\"x"');
  Equal('空值', JsonText(S, 'n'), '');
  Equal('数字', JsonText(S, 'num'), '18089');
  Equal('数组', JsonText(S, 'list.1'), '802');
  Equal('数组越界', JsonText(S, 'list.2'), '');
  Equal('嵌套', JsonText(S, 'o.m'), '直接写的中文');
  Equal('空数组', JsonText(S, 'o.e.0'), '');
  Equal('字符串里的括号', JsonText(S, 'last'), '}],');
  Equal('没有的键', JsonText(S, 'none.x'), '');
  Equal('不是 JSON', JsonText('错误', 'ok'), '');
  Equal('带空白', JsonText('{ "a" : [ { "b" : "1" } , { "b" : "2" } ] }', 'a.1.b'), '2');
end;

procedure TestOptions;
begin
  Equal('名单整理', CommaList(' 801， 802;803、,801 '), '801,802,803,801');
  Equal('名单为空', CommaList(' , '), '');
  Equal('名单差', ListWithout('801,802,803', '802'), '801,803');
  Equal('名单全去掉', ListWithout('801', '801'), '');
  Equal('只按整项比较', ListWithout('801,8011', '801'), '8011');
  Equal('命令行优先', Param('U8SERVER', ''), 'FROMCMD');
  Equal('应答文件', Param('KEYNAME', ''), '示例=名称');
  Equal('缺省值', Param('PFX', 'none'), 'none');
  Equal('缺省服务的 AppId', GetAppId(''), 'U8-ERP-CO-API');
  Equal('首个地址', FirstItem(' 192.0.2.20，192.0.2.21 '), '192.0.2.20');
  Equal('单个地址', FirstItem('192.0.2.20'), '192.0.2.20');
  Equal('空地址', FirstItem(' , '), '');
end;

procedure TestTools;
var
  Path: String;
  Text: AnsiString;
begin
  Equal('参数', Arg('Root', 'C:\Program Files\接口'), ' -Root "C:\Program Files\接口"');
  Equal('末尾反斜杠', Arg('Root', 'C:\a\'), ' -Root "C:\a\\"');
  Equal('空参数', Arg('Root', ''), '');
  Equal('拒绝引号', Refused('a" -Json "'), 'yes');
  Equal('拒绝开头连字符', Refused('-Json'), 'yes');
  Path := NewTempName;
  WriteProtected(Path, '口令1');
  LoadStringFromFile(Path, Text);
  Equal('受保护的文件', UTF8Decode(Text), '口令1' + #13#10);
end;

procedure TestProbe;
var
  S, Line: String;
begin
  S := '{"checks":[{"id":"u8_home","text":"目录不存在"},{"id":"u8_version","text":"U8 V18.0"},{"id":"u8_app_service","text":"U8 应用服务 U8FAGHttpPool 正在运行"}],"signature_problems":[' +
    '{"title":"销售单据","components":["A.Save","A.Init"],"routes":["/v1/a","/v1/b"]},' +
    '{"title":"U8 登录","components":["B.Login"],"routes":["*"]}]}';
  Line := #13#10;
  Equal('检查项说明', CheckText(S, 'u8_version'), 'U8 V18.0');
  Equal('应用服务检查项', CheckText(S, 'u8_app_service'), 'U8 应用服务 U8FAGHttpPool 正在运行');
  Equal('没有的检查项', CheckText(S, 'port'), '');
  Equal('组件问题个数', IntToStr(ProblemCount(S)), '2');
  Equal('没有组件问题', IntToStr(ProblemCount('{"signature_problems":[]}')), '0');
  Equal('组件问题清单', ProblemList(S), '销售单据' + Line + '组件：A.Save、A.Init' + Line + '接口：/v1/a、/v1/b' + Line + Line +
    'U8 登录' + Line + '组件：B.Login' + Line + '接口：全部接口' + Line + Line);
end;

function YesNo(Value: Boolean): String;
begin
  if Value then Result := 'yes' else Result := 'no';
end;

procedure TestU8Folder;
var
  Found: String;
  Restore: Boolean;
begin
  Equal('设置里的 U8 目录', ConfiguredU8Home(#$FEFF + '{"port":1,"u8Home":"D:\\U8SOFT"}'), 'D:\U8SOFT');
  Equal('设置里没有 U8 目录', ConfiguredU8Home('{"port":1}') + ConfiguredU8Home(''), '');
  Found := '{"u8_home":"D:\\U8SOFT"}';
  Equal('检查过的目录', YesNo(U8Usable(Found, 'D:\U8SOFT', 'D:\U8SOFT')), 'yes');
  Equal('目录改过', YesNo(U8Usable(Found, 'D:\Other', 'D:\U8SOFT')), 'no');
  Equal('桥看到的本机地址', PrefixClient('http://+:18089/u8co/') + PrefixClient('http://192.0.2.10:18089/u8co/') + PrefixClient('http://localhost:18089/') + PrefixClient(''),
    '127.0.0.1192.0.2.10127.0.0.1127.0.0.1');
  Equal('已安装的桥不允许本机', YesNo(LocalClientDenied(True, False, True, True, '127.0.0.1', '192.0.2.20')), 'yes');
  Equal('重新安装的桥沿用设置，不允许本机', YesNo(LocalClientDenied(True, True, True, False, '127.0.0.1', '192.0.2.20')), 'yes');
  Equal('重新安装的桥沿用设置，允许本机', YesNo(LocalClientDenied(True, True, True, False, '127.0.0.1', '192.0.2.20,127.0.0.1')), 'no');
  Equal('首次安装的桥不用确认', YesNo(LocalClientDenied(True, True, False, False, '127.0.0.1', '')), 'no');
  Equal('桥不在本机', YesNo(LocalClientDenied(True, False, False, False, '127.0.0.1', '')), 'no');
  Equal('没有新装的服务', YesNo(LocalClientDenied(False, True, True, True, '127.0.0.1', '')), 'no');
  Equal('没有认出', YesNo(U8Usable('{"u8_home":null}', '', '')), 'no');
  Restore := False;
  Equal('没有 U8 时不勾', YesNo(BridgeTick(True, False, Restore)), 'no');
  Equal('仍没有 U8', YesNo(BridgeTick(False, False, Restore)), 'no');
  Equal('找到后恢复', YesNo(BridgeTick(False, True, Restore)), 'yes');
  Equal('取消后不再恢复', YesNo(BridgeTick(False, True, Restore)), 'no');
  Equal('本来没勾不代勾', YesNo(BridgeTick(False, False, Restore)) + YesNo(BridgeTick(False, True, Restore)), 'nono');
end;

procedure SetPushRow(Index: Integer; const Acc, Operator, Password: String);
begin
  PushRows[Index].Acc := Acc;
  PushRows[Index].Operator := Operator;
  PushRows[Index].Password := Password;
end;

procedure TestPushRows;
begin
  SyncPushRows('');
  Equal('没有账套时留一行', IntToStr(GetArrayLength(PushRows)), '1');
  Equal('一行都没填', PushRowsProblem('', False), '请至少填写一个账套的操作员和口令。');
  SyncPushRows('801,802,803');
  Equal('每个账套一行', IntToStr(GetArrayLength(PushRows)) + PushRows[2].Acc, '3803');
  SetPushRow(1, '802', 'op001', '');
  Equal('缺口令', PushRowsProblem('801,802,803', True), '请填写账套 802 的口令。');
  SetPushRow(1, '802', '', 'x');
  Equal('缺操作员', PushRowsProblem('801,802,803', True), '请填写账套 802 的操作员。');
  SetPushRow(1, '802', 'op001', 'x');
  Equal('空着的行不推送', PushRowsProblem('801,802,803', True) + PushedAccounts, '802');
  Equal('不在名单中', PushRowsProblem('801', True), '账套 802 不在 U8 连接服务允许访问的账套中。');
  Equal('名单未知时不核对', PushRowsProblem('801', False), '');
  SyncPushRows('801,803');
  Equal('名单改变后保留填过的行', PushRows[0].Acc + PushRows[0].Password + PushRows[1].Acc + PushRows[2].Acc, '802x801803');
  SetPushRow(1, '802', 'op002', 'y');
  Equal('账套重复', PushRowsProblem('', False), '账套 802 重复填写。');
  SetPushRow(1, '', 'op002', 'y');
  Equal('缺账套', PushRowsProblem('', False), '第 2 行未填写账套。');
end;

procedure TestPushSettings;
var
  S: String;
begin
  SyncPushRows('');
  SetArrayLength(PushRows, 0);
  AddPushRow('801', 'op001', '口"令\ 1');
  AddPushRow('802', '', '');
  AddPushRow('803', 'op002', 'y');
  S := PushSettings('https://receiver.example.com/a?b="c"');
  Equal('推送地址', JsonText(S, 'push_url'), 'https://receiver.example.com/a?b="c"');
  Equal('口令原样写入', JsonText(S, 'accounts.0.password'), '口"令\ 1');
  Equal('账套', JsonText(S, 'accounts.1.acc') + JsonText(S, 'accounts.1.operator'), '803op002');
  Equal('没有多余的账套', JsonRaw(S, 'accounts.2'), '');
  Equal('只含 ASCII', JsonString('口"'), '"\u53E3\u0022"');
  Equal('不显示路径', PublicUrl(Param('PUSHURL', '')), 'https://receiver.example.com/…');
  Equal('不显示问号之后', PublicUrl('http://192.0.2.20:8443?key=example'), 'http://192.0.2.20:8443/…');
  Equal('设置文件中的账套', SettingsAccounts('{"accounts":[{"acc":"801"},{"operator":"op001","acc":"802"}]}'), '801,802');
  Equal('设置文件没有账套', SettingsAccounts('{"push_url":"x"}') + SettingsAccounts('错误'), '');
  Equal('账套是数组', YesNo(HasAccountList('{"accounts" : [ {"acc":"801"} ]}')), 'yes');
  Equal('账套是单个对象', YesNo(HasAccountList('{"accounts":{"acc":"802"}}')), 'no');
  Equal('账套是文本', YesNo(HasAccountList('{"accounts":"[802]"}')), 'no');
  Equal('没有账套或不是 JSON', YesNo(HasAccountList('{}')) + YesNo(HasAccountList('错误')), 'nono');
  S := WithPushUrl('{"accounts":[{"acc":"801"}]}', 'https://receiver.example.com/a?b="c"');
  Equal('合并推送地址', JsonText(S, 'push_url') + JsonText(S, 'accounts.0.acc'), 'https://receiver.example.com/a?b="c"801');
  Equal('以文件中的地址为准', WithPushUrl('{"push_url":"x"}', 'y') + WithPushUrl('{}', '') + WithPushUrl('错误', 'y'), '{"push_url":"x"}{}错误');
  Equal('读设置文件', JsonText(LoadJson(ExpandConstant('{param:PUSHFILE}')), 'accounts.0.password'), '口令 1');
end;

function Places(const ApiRoot, EventsRoot: String; ApiPort, EventsPort: Integer; ApiFresh, EventsFresh: Boolean): String;
var
  List: TServicePlaces;
begin
  SetArrayLength(List, 2);
  List[0].Name := 'A';
  List[0].Root := ApiRoot;
  List[0].Port := ApiPort;
  List[0].Fresh := ApiFresh;
  List[1].Name := 'B';
  List[1].Root := EventsRoot;
  List[1].Port := EventsPort;
  List[1].Fresh := EventsFresh;
  Result := Copy(PlacesProblem(List), 1, 7);
end;

procedure TestPlaces;
begin
  Equal('目录和端口都不同', Places('C:\a\x', 'C:\a\xy', 1, 2, True, True), '');
  Equal('目录相同', Places('C:\a\X', 'c:\A\x\', 1, 2, False, True), 'B与A的运行目');
  Equal('在另一个目录里面', Places('C:\a', 'C:\a\x', 1, 2, True, False), 'A与B的运行目');
  Equal('写法不同的同一目录', YesNo(Overlap('C:\a\..\b', 'C:\b')), 'yes');
  Equal('都已安装时不核对', Places('C:\a', 'C:\a', 1, 1, False, False), '');
  Equal('端口相同', Places('C:\a', 'C:\b', 3, 3, True, True), 'A与B的端口相');
  Equal('端口还没有填写', Places('C:\a', 'C:\b', 0, 0, True, True), '');
end;

function InitializeSetup: Boolean;
begin
  Result := False;
  try
    TestJson;
    TestOptions;
    TestTools;
    TestProbe;
    TestU8Folder;
    TestPushRows;
    TestPushSettings;
    TestPlaces;
  except
    Equal('意外错误', GetExceptionMessage, '');
  end;
  SaveStringsToUTF8FileWithoutBOM(ExpandConstant('{param:OUT}'), Report, False);
end;
