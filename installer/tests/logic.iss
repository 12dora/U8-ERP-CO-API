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
  S := '{"checks":[{"id":"u8_home","text":"目录不存在"},{"id":"u8_version","text":"U8 V18.0"}],"signature_problems":[' +
    '{"title":"销售单据","components":["A.Save","A.Init"],"routes":["/v1/a","/v1/b"]},' +
    '{"title":"U8 登录","components":["B.Login"],"routes":["*"]}]}';
  Line := #13#10;
  Equal('检查项说明', CheckText(S, 'u8_version'), 'U8 V18.0');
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
  Equal('没有认出', YesNo(U8Usable('{"u8_home":null}', '', '')), 'no');
  Restore := False;
  Equal('没有 U8 时不勾', YesNo(BridgeTick(True, False, Restore)), 'no');
  Equal('仍没有 U8', YesNo(BridgeTick(False, False, Restore)), 'no');
  Equal('找到后恢复', YesNo(BridgeTick(False, True, Restore)), 'yes');
  Equal('取消后不再恢复', YesNo(BridgeTick(False, True, Restore)), 'no');
  Equal('本来没勾不代勾', YesNo(BridgeTick(False, False, Restore)) + YesNo(BridgeTick(False, True, Restore)), 'nono');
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
  except
    Equal('意外错误', GetExceptionMessage, '');
  end;
  SaveStringsToUTF8FileWithoutBOM(ExpandConstant('{param:OUT}'), Report, False);
end;
